using System.Collections.Immutable;
using System.Text.Json;
using Modeller.Configuration;
using Modeller.Contexts;
using Modeller.Workspace;

namespace Modeller.Cli;

/// <summary>
/// Loads a workspace's declared sources into one parsed <see cref="LoadedContextPackage"/>. Reads
/// config.json, the identity registry, and each declared source off disk (via <see cref="ICliHost"/>)
/// exactly as before, then delegates identity application and parsing to
/// <see cref="ModellerWorkspace.Analyze"/> — the transport-neutral seam shared with any other host
/// (local Studio, a future hosted API, tests). This is the CLI's adapter over that seam: it owns
/// file I/O and CLI-specific diagnostics/exit codes, and none of that leaks into
/// <see cref="Modeller.Workspace"/> itself.
/// </summary>
internal static class WorkspaceLoader
{
    private const string ConfigurationPath = ".modeller/config.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true, WriteIndented = true };

    public static async ValueTask<Outcome<LoadedWorkspace>> LoadAsync(string workspace, ICliHost host, bool machine, CancellationToken cancellationToken)
    {
        var root = Normalize(workspace);
        if (root is null) return await Outcome.FailAsync<LoadedWorkspace>(host, machine, "workspace.path.invalid", "The workspace path must be relative and confined.");

        var configured = await LoadConfigurationAsync(root, host, machine, cancellationToken);
        if (configured.Error is not null) return new(configured.Error, default!);
        var (configuration, configurationText) = configured.Value;

        var registry = await ReportFailureAsync(await ReadIdentityRegistryAsync(root, configuration, host, cancellationToken), host, machine);
        if (registry.Error is not null) return new(registry.Error, default!);

        var documents = await ReportFailureAsync(await ReadSourceDocumentsAsync(root, configuration, host, cancellationToken), host, machine);
        if (documents.Error is not null) return new(documents.Error, default!);

        var input = new WorkspaceInput(documents.Value, new IdentityStrategy.Durable(registry.Value),
            new WorkspaceConfigurationInput(configuration.GenerationContractVersion, configuration.LogicalOutputRoot, configuration.Profile));
        var analyzed = ModellerWorkspace.Analyze(input, cancellationToken);
        return analyzed switch
        {
            WorkspaceOutcome<AnalyzedWorkspace>.Cancelled => new(CliExitCode.Cancelled, default!),
            WorkspaceOutcome<AnalyzedWorkspace>.Failed failed =>
                new(await Failure(host, machine, failed.Diagnostics[0].Code, failed.Diagnostics[0].Message), default!),
            WorkspaceOutcome<AnalyzedWorkspace>.Success success =>
                new(null, new(root, success.Value.Package, configuration, configurationText, success.Value.Configuration)),
            _ => throw new InvalidOperationException("Unreachable."),
        };
    }

    private static async ValueTask<Outcome<(WorkspaceConfiguration Configuration, string ConfigurationText)>> LoadConfigurationAsync(
        string root, ICliHost host, bool machine, CancellationToken cancellationToken)
    {
        var read = await ReportFailureAsync(await ReadConfigurationAsync(root, host, cancellationToken), host, machine);
        if (read.Error is null && !IsValidConfiguration(read.Value.Configuration))
            return await Outcome.FailAsync<(WorkspaceConfiguration, string)>(host, machine, "workspace.configuration.invalid", "The workspace configuration is invalid.");
        return read;
    }

    /// <summary>Reads config.json without the generation-only checks, so that validation can use a workspace
    /// that has no template pack yet.</summary>
    public static async ValueTask<WorkspaceOutcome<(WorkspaceConfiguration Configuration, string ConfigurationText)>> ReadConfigurationAsync(
        string root, ICliHost host, CancellationToken cancellationToken)
    {
        var configPath = Join(root, ConfigurationPath);
        if (!host.Exists(configPath))
            return WorkspaceOutcome.Failed<(WorkspaceConfiguration, string)>("workspace.configuration.missing",
                $"The workspace configuration '{ConfigurationPath}' could not be read. Run 'modeller init' to create it.");
        try
        {
            var configurationText = await host.ReadTextAsync(configPath, cancellationToken);
            var configuration = JsonSerializer.Deserialize<WorkspaceConfiguration>(configurationText, Json);
            return configuration is null ? ConfigurationInvalid() : WorkspaceOutcome.Success((configuration, configurationText));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return WorkspaceOutcome.Cancelled<(WorkspaceConfiguration, string)>(); }
        catch (Exception exception) when (exception is IOException or JsonException or NotSupportedException) { return ConfigurationInvalid(); }
    }

    private static WorkspaceOutcome<(WorkspaceConfiguration, string)> ConfigurationInvalid() =>
        WorkspaceOutcome.Failed<(WorkspaceConfiguration, string)>("workspace.configuration.invalid", "The workspace configuration is invalid.");

    private static bool IsValidConfiguration(WorkspaceConfiguration? configuration) =>
        configuration is not null && configuration.Version == "1.0" && HasSources(configuration) && HasValidParameters(configuration) &&
        !Unsafe(configuration.LogicalOutputRoot) && !Unsafe(configuration.TemplatePack) && !Unsafe(configuration.OwnershipManifest);

    public static bool HasSources(WorkspaceConfiguration configuration) => configuration.Sources is { Count: > 0 };

    private static bool HasValidParameters(WorkspaceConfiguration configuration) =>
        configuration.Parameters is not null && !string.IsNullOrWhiteSpace(configuration.Parameters.ProjectName);

    /// <summary>Reads the tooling-owned identity registry. A declared source that it does not cover is
    /// reported by <see cref="ModellerWorkspace.Analyze"/>.</summary>
    public static async ValueTask<WorkspaceOutcome<WorkspaceIdentityRegistry>> ReadIdentityRegistryAsync(
        string root, WorkspaceConfiguration configuration, ICliHost host, CancellationToken cancellationToken)
    {
        if (Unsafe(configuration.IdentityRegistry))
            return WorkspaceOutcome.Failed<WorkspaceIdentityRegistry>("workspace.identity-registry.path-invalid", "The identity-registry path is unsafe.");
        var identityPath = Join(root, configuration.IdentityRegistry);
        if (!host.Exists(identityPath))
            return WorkspaceOutcome.Failed<WorkspaceIdentityRegistry>("workspace.identity-registry.missing", "The tooling-owned identity registry could not be read.");
        try
        {
            var registry = JsonSerializer.Deserialize<IdentityRegistry>(await host.ReadTextAsync(identityPath, cancellationToken), Json);
            if (registry is not { Version: "1.0", Documents: not null }) return IdentityRegistryInvalid();
            var identities = ImmutableDictionary.CreateBuilder<LogicalPath, ImmutableArray<string>>();
            foreach (var (declared, documentIdentities) in registry.Documents)
            {
                if (LogicalPath.TryCreate(declared, out var documentPath)) identities[documentPath] = [.. documentIdentities];
            }
            return WorkspaceOutcome.Success(new WorkspaceIdentityRegistry("1.0", identities.ToImmutable()));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return WorkspaceOutcome.Cancelled<WorkspaceIdentityRegistry>(); }
        catch (Exception exception) when (exception is IOException or JsonException or NotSupportedException) { return IdentityRegistryInvalid(); }
    }

    private static WorkspaceOutcome<WorkspaceIdentityRegistry> IdentityRegistryInvalid() =>
        WorkspaceOutcome.Failed<WorkspaceIdentityRegistry>("workspace.identity-registry.invalid", "The tooling-owned identity registry is invalid.");

    /// <summary>Reads every source that the configuration declares, in a stable order.</summary>
    public static async ValueTask<WorkspaceOutcome<ImmutableArray<WorkspaceDocument>>> ReadSourceDocumentsAsync(
        string root, WorkspaceConfiguration configuration, ICliHost host, CancellationToken cancellationToken)
    {
        var documents = ImmutableArray.CreateBuilder<WorkspaceDocument>();
        foreach (var declared in configuration.Sources.Order(StringComparer.Ordinal))
        {
            if (!LogicalPath.TryCreate(declared, out var documentPath))
                return WorkspaceOutcome.Failed<ImmutableArray<WorkspaceDocument>>("workspace.source.path-invalid", "A declared source path is unsafe.");
            var path = Join(root, declared);
            if (!host.Exists(path)) return SourceMissing(documentPath);
            try { documents.Add(new(documentPath, await host.ReadTextAsync(path, cancellationToken))); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return WorkspaceOutcome.Cancelled<ImmutableArray<WorkspaceDocument>>(); }
            catch (IOException) { return SourceMissing(documentPath); }
        }
        return WorkspaceOutcome.Success(documents.ToImmutable());
    }

    private static WorkspaceOutcome<ImmutableArray<WorkspaceDocument>> SourceMissing(LogicalPath documentPath) =>
        WorkspaceOutcome.Failed<ImmutableArray<WorkspaceDocument>>("workspace.source.missing", $"The declared source '{documentPath.Value}' could not be read.");

    /// <summary>Reports a failed read to the host, or passes the produced value through.</summary>
    private static async ValueTask<Outcome<T>> ReportFailureAsync<T>(WorkspaceOutcome<T> outcome, ICliHost host, bool machine) => outcome switch
    {
        WorkspaceOutcome<T>.Cancelled => new(CliExitCode.Cancelled, default!),
        WorkspaceOutcome<T>.Failed failed => await Outcome.FailAsync<T>(host, machine, failed.Diagnostics[0].Code, failed.Diagnostics[0].Message),
        WorkspaceOutcome<T>.Success success => new(null, success.Value),
        _ => throw new InvalidOperationException("Unreachable."),
    };

    public static async ValueTask<CliExitCode> Failure(ICliHost host, bool machine, string code, string message)
    {
        if (machine) await host.Output.WriteLineAsync(JsonSerializer.Serialize(new { outputVersion = "1.0", diagnostics = new[] { new { code, message } } }, Json));
        else await host.Error.WriteLineAsync($"{code}: {message}");
        return CliExitCode.Configuration;
    }

    public static string Join(string left, string right) => string.IsNullOrEmpty(left) ? right.Replace('\\', '/') : $"{left.TrimEnd('/', '\\')}/{right.Replace('\\', '/')}";
    public static string? Normalize(string path) => LogicalPath.TryCreate(path, out var logical) ? logical.Value.TrimEnd('/') : null;

    /// <summary>Confined to the workspace per <see cref="LogicalPath"/> — kept as a boolean predicate since most
    /// call sites only need a validity check, not the normalized value itself.</summary>
    public static bool Unsafe(string path) => !LogicalPath.TryCreate(path, out _);

    /// <summary>A stage's outcome: either a <see cref="CliExitCode"/> already reported to the host, or a produced value.</summary>
    public readonly record struct Outcome<T>(CliExitCode? Error, T Value);

    public static class Outcome
    {
        public static async ValueTask<Outcome<T>> FailAsync<T>(ICliHost host, bool machine, string code, string message) =>
            new(await Failure(host, machine, code, message), default!);
    }

    internal sealed record WorkspaceConfiguration(string Version, string GenerationContractVersion, string LogicalOutputRoot, string Profile,
        IReadOnlyList<string> Sources, string TemplatePack, PackParameters Parameters,
        string IdentityRegistry = ".modeller/identities.json", string OwnershipManifest = ".modeller/generated-manifest.json");

    internal sealed record IdentityRegistry(string Version, IReadOnlyDictionary<string, IReadOnlyList<string>> Documents);

    /// <summary>
    /// <c>projectName</c> plus an open-ended set of language-keyed parameter blocks (e.g. <c>csharp</c>,
    /// <c>python</c>). Unrecognized top-level properties fall into <see cref="Languages"/> rather than requiring
    /// a dedicated record per language.
    /// </summary>
    internal sealed record PackParameters(string ProjectName)
    {
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, JsonElement>? Languages { get; init; }
    }
}

internal sealed record LoadedWorkspace(
    string Root,
    LoadedContextPackage Package,
    WorkspaceLoader.WorkspaceConfiguration Configuration,
    string ConfigurationText,
    RuntimeConfiguration Runtime);
