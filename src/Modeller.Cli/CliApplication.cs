using System.Text.Json;
using System.CommandLine;
using Modeller.Generation;
using Modeller.Rendering;
using Modeller.Output;
using System.Collections.Immutable;
using Modeller.GenerationWorkflow;
using Modeller.Workspace;

namespace Modeller.Cli;

public enum CliExitCode
{
    Success = 0,
    ValidationFailed = 2,
    Usage = 64,
    InputUnavailable = 66,
    Configuration = 78,
    Cancelled = 130
}

public interface ICliHost
{
    TextWriter Output { get; }
    TextWriter Error { get; }
    bool Exists(string path);
    bool IsSymbolicLink(string path);
    ValueTask<string> ReadTextAsync(string path, CancellationToken cancellationToken);
    ValueTask WriteTextAsync(string path, string content, bool overwrite, CancellationToken cancellationToken);
    ValueTask ApplyOutputAsync(string root, ImmutableArray<FileOperation> operations, string recoveryToken, CancellationToken cancellationToken);
}

public static class CliApplication
{
    private static readonly JsonSerializerOptions MachineJson = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public static async ValueTask<CliExitCode> RunAsync(
        IReadOnlyList<string> arguments,
        ICliHost host,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(host);
        if (cancellationToken.IsCancellationRequested) return CliExitCode.Cancelled;
        var command = CommandLine(host);
        var parsed = command.Parse(arguments);
        var configuration = new InvocationConfiguration
        {
            Output = host.Output,
            Error = host.Error,
            EnableDefaultExceptionHandler = false
        };
        var exitCode = await parsed.InvokeAsync(configuration, cancellationToken);
        return parsed.Errors.Count > 0 ? CliExitCode.Usage : (CliExitCode)exitCode;
    }

    private static RootCommand CommandLine(ICliHost host)
    {
        var root = new RootCommand("Model durable domain meaning through stable workflows.");
        root.Subcommands.Add(ValidateCommand(host));
        root.Subcommands.Add(PlanCommand(host));
        root.Subcommands.Add(GenerateCommand(host));
        root.Subcommands.Add(InitCommand(host));
        root.Subcommands.Add(ProjectCommand(host));
        root.Subcommands.Add(IdentitiesCommand(host));
        return root;
    }

    private static Command ProjectCommand(ICliHost host)
    {
        var workspace = new Option<string>("--workspace") { Description = "Workspace containing a declared .modeller/config.json.", Required = true };
        var view = new Option<string>("--view") { Description = "Diagram view kind (e.g. Lifecycle, RuleDecision).", Required = true };
        var rootOption = new Option<string?>("--root") { Description = "Semantic id to root the projection at. Omit to list available roots for --view." };
        var format = FormatOption();
        var command = new Command("project", "List projection roots, or project a diagram for one, from a workspace's canonical model.");
        command.Options.Add(workspace); command.Options.Add(view); command.Options.Add(rootOption); command.Options.Add(format);
        command.SetAction(async (parse, cancellation) => (int)await WorkspaceProjection.ExecuteAsync(
            parse.GetRequiredValue(workspace), parse.GetRequiredValue(view), parse.GetValue(rootOption),
            parse.GetValue(format) == "json", host, cancellation));
        return command;
    }

    private static Command GenerateCommand(ICliHost host)
    {
        var request = new Argument<string?>("request") { Description = "Optional package-relative generation workflow request.", Arity = ArgumentArity.ZeroOrOne };
        var workspace = new Option<string?>("--workspace") { Description = "Workspace containing a declared .modeller/config.json." };
        var dryRun = new Option<bool>("--dry-run") { Description = "Preview output without writing files." };
        var format = FormatOption();
        var command = new Command("generate", "Plan, render, and safely preview or apply generated output.");
        command.Arguments.Add(request); command.Options.Add(workspace); command.Options.Add(dryRun); command.Options.Add(format);
        command.Validators.Add(result =>
        {
            if ((result.GetValue(request) is null) == (result.GetValue(workspace) is null))
                result.AddError("Specify either a generation request or --workspace, but not both.");
        });
        command.SetAction(async (parse, cancellation) =>
        {
            var workspacePath = parse.GetValue(workspace);
            return workspacePath is not null
                ? (int)await WorkspaceGeneration.ExecuteAsync(workspacePath, parse.GetValue(dryRun), parse.GetValue(format) == "json", host, cancellation)
                : (int)await Generate(parse.GetValue(request)!, parse.GetValue(dryRun), parse.GetValue(format) == "json", host, cancellation);
        });
        return command;
    }

    private static Command InitCommand(ICliHost host)
    {
        var path = new Option<string>("--path") { DefaultValueFactory = _ => ".modeller/config.json", Description = "Workspace-relative configuration path." };
        var force = new Option<bool>("--force") { Description = "Replace an existing configuration file." };
        var command = new Command("init", "Create a minimal versioned Modeller configuration.");
        command.Options.Add(path); command.Options.Add(force);
        command.SetAction(async (parse, cancellation) => (int)await Init(parse.GetValue(path)!, parse.GetValue(force), host, cancellation));
        return command;
    }

    private static Command IdentitiesCommand(ICliHost host)
    {
        var workspace = new Option<string>("--workspace") { DefaultValueFactory = _ => ".", Description = "Workspace containing a declared .modeller/config.json. Defaults to the current folder." };
        var rename = new Option<string[]>("--rename") { Description = "A renamed definition that keeps its identity, as \"old name=new name\". Repeat it for each one." };
        var remove = new Option<string[]>("--remove") { Description = "Confirm that a definition was deleted, not renamed. Repeat it for each one." };
        var check = new Option<bool>("--check") { Description = "Write nothing. Fail when the registry does not agree with the sources." };
        var format = FormatOption();
        rename.Validators.Add(result =>
        {
            if (result.Tokens.Any(token => token.Value.Split('=') is not [var from, var to] || string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)))
                result.AddError("Option '--rename' needs \"old name=new name\".");
        });
        var command = new Command("identities", "Create the identity registry, or update it after a change to the sources.");
        command.Options.Add(workspace); command.Options.Add(rename); command.Options.Add(remove); command.Options.Add(check); command.Options.Add(format);
        command.SetAction(async (parse, cancellation) => (int)await WorkspaceIdentities.ExecuteAsync(
            new(parse.GetValue(workspace)!,
                [.. (parse.GetValue(rename) ?? []).Select(item => item.Split('=')).Select(names => new DefinitionRename(names[0].Trim(), names[1].Trim()))],
                [.. (parse.GetValue(remove) ?? []).Select(item => item.Trim())],
                parse.GetValue(check), parse.GetValue(format) == "json"), host, cancellation));
        return command;
    }

    private static Command ValidateCommand(ICliHost host)
    {
        var source = new Argument<string?>("source") { Description = "Optional standalone source to validate instead of the workspace.", Arity = ArgumentArity.ZeroOrOne };
        var workspace = new Option<string?>("--workspace") { Description = "Workspace containing a declared .modeller/config.json. Defaults to the current folder." };
        var format = FormatOption();
        var command = new Command("validate", "Validate every source that the workspace declares, or one standalone source.");
        command.Arguments.Add(source); command.Options.Add(workspace); command.Options.Add(format);
        command.Validators.Add(result =>
        {
            if (result.GetValue(source) is not null && result.GetValue(workspace) is not null)
                result.AddError("Specify either a source or --workspace, but not both.");
        });
        command.SetAction(async (parse, cancellation) =>
        {
            var machine = parse.GetValue(format) == "json";
            return parse.GetValue(source) is { } sourcePath
                ? (int)await SourceValidation.ValidateDocumentAsync(sourcePath, machine, host, cancellation)
                : (int)await SourceValidation.ValidateWorkspaceAsync(parse.GetValue(workspace) ?? ".", machine, host, cancellation);
        });
        return command;
    }

    private static Command PlanCommand(ICliHost host)
    {
        var request = new Argument<string>("request") { Description = "Package-relative generation request path." };
        var format = FormatOption();
        var command = new Command("plan", "Create a deterministic generation plan without writing files.");
        command.Arguments.Add(request); command.Options.Add(format);
        command.SetAction(async (parse, cancellation) =>
            (int)await Plan(parse.GetRequiredValue(request), parse.GetValue(format) == "json", host, cancellation));
        return command;
    }

    private static Option<string> FormatOption()
    {
        var format = new Option<string>("--format")
        {
            Description = "Output format: human or json.",
            DefaultValueFactory = _ => "human"
        };
        format.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<string>() is not ("human" or "json"))
                result.AddError("Option '--format' accepts only 'human' or 'json'.");
        });
        return format;
    }

    private static async ValueTask<CliExitCode> Init(string path, bool force, ICliHost host, CancellationToken cancellationToken)
    {
        if (!IsWorkspaceRelative(path)) return CliExitCode.Usage;
        if (host.Exists(path) && !force) { await host.Error.WriteLineAsync("Configuration already exists; use --force to replace it."); return CliExitCode.Configuration; }
        const string content = "{\n  \"version\": \"1.0\",\n  \"generationContractVersion\": \"1.0\",\n  \"logicalOutputRoot\": \"generated\",\n  \"profile\": \"default\",\n  \"sources\": []\n}\n";
        try { await host.WriteTextAsync(path, content, force, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return CliExitCode.Cancelled; }
        await host.Output.WriteLineAsync($"Created {path}.");
        return CliExitCode.Success;
    }

    private static async ValueTask<CliExitCode> Generate(string path, bool dryRun, bool machine, ICliHost host, CancellationToken cancellationToken)
    {
        if (!IsWorkspaceRelative(path) || !host.Exists(path)) return CliExitCode.InputUnavailable;
        GenerationWorkflowRequest? request;
        try { request = JsonSerializer.Deserialize<GenerationWorkflowRequest>(await host.ReadTextAsync(path, cancellationToken), MachineJson); }
        catch (Exception exception) when (exception is IOException or JsonException or NotSupportedException) { return CliExitCode.Configuration; }
        if (request is null) return CliExitCode.Configuration;
        var templates = request.Templates.ToImmutableDictionary(x => x.Key, x => new ScribanTemplateSource(x.Value.Digest, x.Value.Content), StringComparer.Ordinal);
        var execution = await GenerationExecution.ExecuteAsync(new(request.Planning, request.Manifest ?? OwnershipManifest.Empty,
            dryRun ? OutputMode.Preview : OutputMode.Apply),
            new ScribanRendererAdapter("scriban/reference", "1.0", templates),
            new CliOutputFileSystem(host, request.Planning.Configuration.LogicalOutputRoot), cancellationToken);
        if (execution.Output is null) return CliExitCode.Configuration;
        var output = execution.Output;
        if (machine) await host.Output.WriteLineAsync(JsonSerializer.Serialize(new { outputVersion = "1.0", dryRun,
            changes = output.Changes.Select(change => new { change.Path, status = change.Status.ToString().ToLowerInvariant(), change.ArtifactId }),
            diagnostics = output.Diagnostics, manifest = output.Manifest }, MachineJson));
        else foreach (var change in output.Changes) await host.Output.WriteLineAsync($"{change.Status}: {change.Path}");
        return output.IsSuccess ? CliExitCode.Success : CliExitCode.Configuration;
    }

    private static async ValueTask<CliExitCode> Plan(
        string requestPath,
        bool machine,
        ICliHost host,
        CancellationToken cancellationToken)
    {
        if (!IsWorkspaceRelative(requestPath))
        {
            await host.Error.WriteLineAsync("The requested path must remain within the workspace.");
            return CliExitCode.Usage;
        }
        if (!host.Exists(requestPath))
        {
            await host.Error.WriteLineAsync("The requested input could not be read.");
            return CliExitCode.InputUnavailable;
        }

        GenerationPlanningRequest? request;
        try
        {
            var json = await host.ReadTextAsync(requestPath, cancellationToken);
            request = JsonSerializer.Deserialize<GenerationPlanningRequest>(json, MachineJson);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CliExitCode.Cancelled;
        }
        catch (Exception exception) when (exception is IOException or JsonException or NotSupportedException)
        {
            await host.Error.WriteLineAsync("The generation planning request is invalid.");
            return CliExitCode.Configuration;
        }

        if (request is null)
        {
            await host.Error.WriteLineAsync("The generation planning request is invalid.");
            return CliExitCode.Configuration;
        }

        var result = GenerationPlanner.Plan(request, cancellationToken);
        if (result.Diagnostics.Any(item => item.Code == "generation.plan.cancelled")) return CliExitCode.Cancelled;
        if (machine)
            await host.Output.WriteLineAsync(JsonSerializer.Serialize(new { outputVersion = "1.0", plan = result.Plan, diagnostics = result.Diagnostics }, MachineJson));
        else if (result.IsSuccess)
            await host.Output.WriteLineAsync($"Plan: {result.Plan!.Artifacts.Length} artifact(s), no files written.");
        else
            foreach (var diagnostic in result.Diagnostics) await host.Error.WriteLineAsync($"{diagnostic.Code}: {diagnostic.Message}");
        return result.IsSuccess ? CliExitCode.Success : CliExitCode.Configuration;
    }

    /// <summary>Confined to the workspace per <see cref="LogicalPath"/> — the shared path-confinement primitive; see docs/architecture/decisions/workspace-application-service.mdx.</summary>
    private static bool IsWorkspaceRelative(string path) => LogicalPath.TryCreate(path, out _);
}

public sealed record GenerationTemplateInput(string Digest, string Content);
public sealed record GenerationWorkflowRequest(
    GenerationPlanningRequest Planning,
    IReadOnlyDictionary<string, GenerationTemplateInput> Templates,
    OwnershipManifest? Manifest = null);

internal sealed class CliOutputFileSystem(ICliHost host, string root) : IOutputFileSystem
{
    public async ValueTask<FileObservation> InspectAsync(string path, CancellationToken cancellationToken)
    {
        var target = Target(path);
        return host.Exists(target)
            ? new(true, await host.ReadTextAsync(target, cancellationToken), host.IsSymbolicLink(target))
            : new(false, null, false);
    }

    public async ValueTask ApplyAtomicallyAsync(ImmutableArray<FileOperation> operations, string recoveryToken, CancellationToken cancellationToken)
        => await host.ApplyOutputAsync(root, operations, recoveryToken, cancellationToken);

    private string Target(string path) => $"{root.TrimEnd('/', '\\')}/{path.Replace('\\', '/')}";
}
