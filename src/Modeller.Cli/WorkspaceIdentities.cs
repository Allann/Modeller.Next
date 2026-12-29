using System.Collections.Immutable;
using System.Text.Encodings.Web;
using System.Text.Json;
using Modeller.Workspace;

namespace Modeller.Cli;

/// <summary>The <c>identities</c> command: creates the identity registry, or updates it after a change to the sources.</summary>
internal static class WorkspaceIdentities
{
    private static readonly JsonSerializerOptions MachineJson = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal sealed record Request(string Workspace, ImmutableArray<DefinitionRename> Renames, ImmutableArray<string> Removals, bool Check, bool Machine);

    public static async ValueTask<CliExitCode> ExecuteAsync(Request request, ICliHost host, CancellationToken cancellationToken)
    {
        if (WorkspaceLoader.Root(request.Workspace) is not { } root)
        {
            await host.Error.WriteLineAsync("The workspace path must be relative and confined.");
            return CliExitCode.Usage;
        }
        var model = await SourceValidation.ReadModelAsync(root, host, cancellationToken);
        if (model is not WorkspaceOutcome<(WorkspaceInput Input, WorkspaceLoader.WorkspaceConfiguration Configuration)>.Success { Value: var (input, configuration) })
            return await ReportAsync(model, request, host);

        // The names of the definitions are only reliable in a model that has no errors.
        var analyzed = ModellerWorkspace.Analyze(input, cancellationToken);
        if (analyzed is not WorkspaceOutcome<AnalyzedWorkspace>.Success)
            return await SourceValidation.ReportModelFailureAsync(analyzed, request.Machine, host);

        var path = WorkspaceLoader.Join(root, configuration.IdentityRegistry);
        WorkspaceIdentityRegistry? registry = null;
        if (WorkspaceLoader.Unsafe(configuration.IdentityRegistry) || host.Exists(path))
        {
            var current = await WorkspaceLoader.ReadIdentityRegistryAsync(root, configuration, host, cancellationToken);
            if (current is not WorkspaceOutcome<WorkspaceIdentityRegistry>.Success existing) return await ReportAsync(current, request, host);
            registry = existing.Value;
        }
        return await UpdateAsync(input, registry, path, configuration.IdentityRegistry, request, host, cancellationToken);
    }

    private static async ValueTask<CliExitCode> UpdateAsync(
        WorkspaceInput input, WorkspaceIdentityRegistry? registry, string path, string displayPath, Request request, ICliHost host, CancellationToken cancellationToken)
    {
        var reconciled = IdentityReconciliation.Reconcile(registry, input.Documents, request.Renames, request.Removals);
        if (reconciled is not WorkspaceOutcome<IdentityReconciliation>.Success { Value: var result }) return await ReportAsync(reconciled, request, host);

        // The registry must work before it replaces the file.
        var proof = ModellerWorkspace.Analyze(input with { Identity = new IdentityStrategy.Durable(result.Registry) }, cancellationToken);
        if (proof is not WorkspaceOutcome<AnalyzedWorkspace>.Success) return await ReportAsync(proof, request, host);

        if (result.HasChanges && !request.Check)
        {
            try { await host.WriteTextAsync(path, IdentityRegistryFile.Write(result.Registry), overwrite: registry is not null, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return CliExitCode.Cancelled; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return await WorkspaceLoader.Failure(host, request.Machine, "workspace.identity-registry.not-written", $"'{displayPath}' could not be written.");
            }
        }
        await ReportResultAsync(result, displayPath, registry?.Version, request, host);
        return result.HasChanges && request.Check ? CliExitCode.Configuration : CliExitCode.Success;
    }

    private static async ValueTask<CliExitCode> ReportAsync<T>(WorkspaceOutcome<T> outcome, Request request, ICliHost host) =>
        outcome is WorkspaceOutcome<T>.Failed failed
            ? await WorkspaceLoader.Failure(host, request.Machine, failed.Diagnostics[0].Code, failed.Diagnostics[0].Message)
            : CliExitCode.Cancelled;

    private static async ValueTask ReportResultAsync(IdentityReconciliation result, string path, string? previousVersion, Request request, ICliHost host)
    {
        if (request.Machine)
        {
            await host.Output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                outputVersion = "1.0",
                changed = result.HasChanges,
                written = result.HasChanges && !request.Check,
                added = result.Added.Select(item => new { document = item.Document.Value, definition = item.Definition }),
                removed = result.Removed.Select(item => new { document = item.Document.Value, definition = item.Definition }),
                moved = result.Moved.Select(item => new { definition = item.Definition, from = item.From.Value, to = item.To.Value }),
                renamed = result.Renamed.Select(item => new { from = item.From, to = item.To }),
                diagnostics = Array.Empty<object>(),
            }, MachineJson));
            return;
        }

        await host.Output.WriteLineAsync(Summary(result, path, previousVersion, request.Check));
        // A new registry contains every definition, so a list of them says nothing.
        if (previousVersion is null) return;
        foreach (var item in result.Added) await host.Output.WriteLineAsync($"Added: {item.Definition} ({item.Document.Value})");
        foreach (var item in result.Removed) await host.Output.WriteLineAsync($"Removed: {item.Definition} ({item.Document.Value})");
        foreach (var item in result.Moved) await host.Output.WriteLineAsync($"Moved: {item.Definition} ({item.From.Value} -> {item.To.Value})");
        foreach (var item in result.Renamed) await host.Output.WriteLineAsync($"Renamed: {item.From} -> {item.To}");
    }

    private static string Summary(IdentityReconciliation result, string path, string? previousVersion, bool check) => (result.HasChanges, check, previousVersion) switch
    {
        (false, _, _) => $"'{path}' agrees with the sources.",
        (true, true, null) => $"'{path}' does not exist. Run 'modeller identities' to create it.",
        (true, true, "1.0") => $"'{path}' has version 1.0, which has no names. Run 'modeller identities' to add them.",
        (true, true, _) => $"'{path}' does not agree with the sources. Run 'modeller identities' to update it.",
        (true, false, null) => $"Created '{path}' with {result.Added.Length} identities. Keep it in source control.",
        (true, false, "1.0") => $"Added the names of the definitions to '{path}'. All identities are the same.",
        (true, false, _) => $"Updated '{path}'.",
    };
}
