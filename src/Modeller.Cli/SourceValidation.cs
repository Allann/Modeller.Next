using System.Collections.Immutable;
using System.Text.Json;
using Modeller.Parsing;
using Modeller.Workspace;

namespace Modeller.Cli;

/// <summary>
/// The <c>validate</c> workflow. It checks every source that a workspace declares, or one standalone
/// document. Identities are owned by tooling, so an author never sees a missing identity as a model error:
/// the model is checked first with in-memory identities, and an existing identity registry is checked after that.
/// </summary>
internal static class SourceValidation
{
    private static readonly JsonSerializerOptions MachineJson = new(JsonSerializerDefaults.Web);

    public static async ValueTask<CliExitCode> ValidateWorkspaceAsync(string workspace, bool machine, ICliHost host, CancellationToken cancellationToken)
    {
        // The current folder is the empty root, so that paths have no "./" prefix.
        var root = workspace == "." ? string.Empty : WorkspaceLoader.Normalize(workspace);
        if (root is null)
        {
            await host.Error.WriteLineAsync("The workspace path must be relative and confined.");
            return CliExitCode.Usage;
        }

        switch (await ReadModelAsync(root, host, cancellationToken))
        {
            case WorkspaceOutcome<(WorkspaceInput Input, WorkspaceLoader.WorkspaceConfiguration Configuration)>.Success read:
                return await ValidateModelAsync(root, read.Value.Input, read.Value.Configuration, machine, host, cancellationToken);
            case WorkspaceOutcome<(WorkspaceInput Input, WorkspaceLoader.WorkspaceConfiguration Configuration)>.Failed failed:
                await ReportAsync(failed.Diagnostics, string.Empty, machine, host);
                return CliExitCode.Configuration;
            default:
                return CliExitCode.Cancelled;
        }
    }

    public static async ValueTask<CliExitCode> ValidateDocumentAsync(string source, bool machine, ICliHost host, CancellationToken cancellationToken)
    {
        if (WorkspaceLoader.Unsafe(source))
        {
            await host.Error.WriteLineAsync("The requested path must remain within the workspace.");
            return CliExitCode.Usage;
        }

        string content;
        try
        {
            if (!host.Exists(source)) return await SourceUnavailableAsync(host);
            content = await host.ReadTextAsync(source, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return CliExitCode.Cancelled; }
        catch (IOException) { return await SourceUnavailableAsync(host); }

        var parsed = DefinitionParser.Parse([new SourceDocument(Path.GetFileName(source), content)], ParseOptions.EditorLanguage1, cancellationToken);
        if (parsed.IsCancelled) return CliExitCode.Cancelled;
        await ReportAsync([.. parsed.Diagnostics.Select(item => new WorkspaceDiagnostic(item.Code, item.Message, item.Location))],
            "Valid: no diagnostics.", machine, host);
        return parsed.IsSuccess ? CliExitCode.Success : CliExitCode.ValidationFailed;
    }

    private static async ValueTask<CliExitCode> SourceUnavailableAsync(ICliHost host)
    {
        await host.Error.WriteLineAsync("The requested source could not be read.");
        return CliExitCode.InputUnavailable;
    }

    private static async ValueTask<WorkspaceOutcome<(WorkspaceInput Input, WorkspaceLoader.WorkspaceConfiguration Configuration)>> ReadModelAsync(
        string root, ICliHost host, CancellationToken cancellationToken)
    {
        var configured = await WorkspaceLoader.ReadConfigurationAsync(root, host, cancellationToken);
        if (configured is not WorkspaceOutcome<(WorkspaceLoader.WorkspaceConfiguration Configuration, string ConfigurationText)>.Success { Value.Configuration: var configuration })
            return Unsuccessful(configured);
        if (configuration.Version != "1.0" || string.IsNullOrWhiteSpace(configuration.GenerationContractVersion) || string.IsNullOrWhiteSpace(configuration.LogicalOutputRoot))
            return Failed("workspace.configuration.invalid", "The workspace configuration is invalid.");
        if (!WorkspaceLoader.HasSources(configuration))
            return Failed("workspace.sources.empty", "The workspace configuration declares no sources. Add each .modeller file to 'sources' in '.modeller/config.json'.");

        var documents = await WorkspaceLoader.ReadSourceDocumentsAsync(root, configuration, host, cancellationToken);
        if (documents is not WorkspaceOutcome<ImmutableArray<WorkspaceDocument>>.Success { Value: var sources })
            return Unsuccessful(documents);

        return WorkspaceOutcome.Success((
            new WorkspaceInput(sources, IdentityStrategy.Ephemeral.Instance,
                new(configuration.GenerationContractVersion, configuration.LogicalOutputRoot, configuration.Profile)),
            configuration));
    }

    private static async ValueTask<CliExitCode> ValidateModelAsync(
        string root, WorkspaceInput input, WorkspaceLoader.WorkspaceConfiguration configuration, bool machine, ICliHost host, CancellationToken cancellationToken)
    {
        ImmutableArray<ModellingHint> hints = [];
        switch (ModellerWorkspace.Analyze(input, cancellationToken))
        {
            case WorkspaceOutcome<AnalyzedWorkspace>.Success analyzed:
                hints = analyzed.Value.Hints;
                break;
            case WorkspaceOutcome<AnalyzedWorkspace>.Cancelled:
                return CliExitCode.Cancelled;
            case WorkspaceOutcome<AnalyzedWorkspace>.Failed failed:
                await ReportAsync(failed.Diagnostics, string.Empty, machine, host);
                return failed.Diagnostics.Any(item => item.Code.StartsWith("configuration.", StringComparison.Ordinal))
                    ? CliExitCode.Configuration
                    : CliExitCode.ValidationFailed;
        }

        switch (await CheckIdentityRegistryAsync(root, input, configuration, host, cancellationToken))
        {
            case WorkspaceOutcome<AnalyzedWorkspace>.Cancelled:
                return CliExitCode.Cancelled;
            case WorkspaceOutcome<AnalyzedWorkspace>.Failed failed:
                await ReportAsync(failed.Diagnostics, string.Empty, machine, host);
                return CliExitCode.Configuration;
        }

        var files = input.Documents.Length == 1 ? "file" : "files";
        await ReportAsync([], $"Valid: no diagnostics in {input.Documents.Length} source {files}.", machine, host, hints);
        return CliExitCode.Success;
    }

    /// <summary>Applies the identity registry when the workspace has one. Returns null when it does not:
    /// a new workspace has no registry, and that is not a fault in the model.</summary>
    private static async ValueTask<WorkspaceOutcome<AnalyzedWorkspace>?> CheckIdentityRegistryAsync(
        string root, WorkspaceInput input, WorkspaceLoader.WorkspaceConfiguration configuration, ICliHost host, CancellationToken cancellationToken)
    {
        if (!WorkspaceLoader.Unsafe(configuration.IdentityRegistry) && !host.Exists(WorkspaceLoader.Join(root, configuration.IdentityRegistry))) return null;
        return await WorkspaceLoader.ReadIdentityRegistryAsync(root, configuration, host, cancellationToken) switch
        {
            WorkspaceOutcome<WorkspaceIdentityRegistry>.Success registry =>
                ModellerWorkspace.Analyze(input with { Identity = new IdentityStrategy.Durable(registry.Value) }, cancellationToken),
            WorkspaceOutcome<WorkspaceIdentityRegistry>.Failed failed => WorkspaceOutcome.Failed<AnalyzedWorkspace>(failed.Diagnostics),
            _ => WorkspaceOutcome.Cancelled<AnalyzedWorkspace>(),
        };
    }

    private static WorkspaceOutcome<(WorkspaceInput, WorkspaceLoader.WorkspaceConfiguration)> Unsuccessful<T>(WorkspaceOutcome<T> outcome) =>
        outcome is WorkspaceOutcome<T>.Failed failed
            ? WorkspaceOutcome.Failed<(WorkspaceInput, WorkspaceLoader.WorkspaceConfiguration)>(failed.Diagnostics)
            : WorkspaceOutcome.Cancelled<(WorkspaceInput, WorkspaceLoader.WorkspaceConfiguration)>();

    private static WorkspaceOutcome<(WorkspaceInput, WorkspaceLoader.WorkspaceConfiguration)> Failed(string code, string message) =>
        WorkspaceOutcome.Failed<(WorkspaceInput, WorkspaceLoader.WorkspaceConfiguration)>(code, message);

    private static async ValueTask ReportAsync(ImmutableArray<WorkspaceDiagnostic> diagnostics, string successMessage, bool machine, ICliHost host, ImmutableArray<ModellingHint> hints = default)
    {
        var questions = hints.IsDefault ? [] : hints;
        if (machine)
        {
            var payload = new
            {
                outputVersion = "1.0",
                valid = diagnostics.IsEmpty,
                diagnostics = diagnostics.Select(item => new
                {
                    code = item.Code,
                    message = item.Message,
                    document = item.Location?.Document,
                    line = item.Location?.Line,
                    column = item.Location?.Column,
                    length = item.Location?.Length
                }),
                hints = questions.Select(item => new
                {
                    code = item.Code,
                    message = item.Message,
                    document = item.Location.Document,
                    line = item.Location.Line,
                    column = item.Location.Column,
                    length = item.Location.Length
                })
            };
            await host.Output.WriteLineAsync(JsonSerializer.Serialize(payload, MachineJson));
            return;
        }

        if (diagnostics.IsEmpty) await host.Output.WriteLineAsync(successMessage);
        foreach (var diagnostic in diagnostics)
        {
            var location = diagnostic.Location is { } span ? $"{span.Document}:{span.Line}:{span.Column}: " : string.Empty;
            await host.Error.WriteLineAsync($"{location}{diagnostic.Code}: {diagnostic.Message}");
        }
        // Hints go to the standard output, because a script can read the error output as a failure.
        foreach (var hint in questions)
            await host.Output.WriteLineAsync($"{hint.Location.Document}:{hint.Location.Line}:{hint.Location.Column}: {hint.Code}: {hint.Message}");
    }
}
