using System.Collections.Immutable;
using Modeller.Parsing;

namespace Modeller.Workspace;

/// <summary>A definition in one document, for example "entity Order / field Total".</summary>
public sealed record IdentifiedDefinition(LogicalPath Document, string Definition);

/// <summary>The author's statement that a definition got a different name and must keep its identity.</summary>
public sealed record DefinitionRename(string From, string To);

/// <summary>A definition that is now in a different document.</summary>
public sealed record MovedDefinition(string Definition, LogicalPath From, LogicalPath To);

/// <summary>A registry that agrees with the sources, and what changed to make it agree.</summary>
public sealed record IdentityReconciliation(
    WorkspaceIdentityRegistry Registry,
    bool HasChanges,
    ImmutableArray<IdentifiedDefinition> Added,
    ImmutableArray<IdentifiedDefinition> Removed,
    ImmutableArray<MovedDefinition> Moved,
    ImmutableArray<DefinitionRename> Renamed)
{
    /// <summary>Gives each definition in <paramref name="documents"/> its identity. An existing definition keeps the identity
    /// that it has in <paramref name="current"/>, and a new one gets a new identity. It never guesses: when a definition
    /// could be renamed or deleted, the result is a diagnostic that asks the author.</summary>
    /// <param name="current">The existing registry, or null to create one.</param>
    /// <param name="documents">Valid RML sources.</param>
    public static WorkspaceOutcome<IdentityReconciliation> Reconcile(
        WorkspaceIdentityRegistry? current,
        ImmutableArray<WorkspaceDocument> documents,
        ImmutableArray<DefinitionRename> renames,
        ImmutableArray<string> removals)
    {
        var declared = documents.SelectMany(Declarations).ToArray();
        if (Repeated(declared.Select(Place)) is [var repeated, ..])
            return Failed("identities.definition.duplicate", $"'{repeated.Definition}' occurs more than once in '{repeated.Document.Value}'. Give each definition a different name.");
        if (Recorded(current, declared) is not { } recorded)
            return Failed("identities.registry.no-names",
                "The identity registry has version 1.0, which has no names, and it does not agree with the sources. Modeller cannot know which identity belongs to which definition. " +
                "Restore the sources that the registry agrees with, run 'modeller identities' to add the names, and then make your change again.");
        if (Repeated(recorded.Select(Place)) is [var ambiguous, ..])
            return Failed("identities.registry.duplicate", $"The identity registry has '{ambiguous.Definition}' more than once in '{ambiguous.Document.Value}'.");

        foreach (var rename in renames)
        {
            if (!CanRename(rename, recorded, declared))
                return Failed("identities.rename.invalid", $"Cannot rename '{rename.From}' to '{rename.To}'. The first name must be only in the registry, and the second name must be only in the sources.");
            recorded = [.. recorded.Select(item => item with { Definition = ApplyRename(item.Definition, rename) })];
        }

        var matches = Match(recorded, declared);
        var missing = recorded.Except(matches.Values).ToArray();
        var added = declared.Where(item => !matches.ContainsKey(item)).ToArray();
        if (RemovalProblem(missing, added, removals) is { } problem) return problem;

        var identities = declared.Select(item => matches.TryGetValue(item, out var match) ? item with { Id = match.Id } : item).ToArray();
        if (Repeated(identities.Select(item => item.Id)) is [var shared, ..])
            return Failed("identities.registry.duplicate", $"The identity registry has the identity '{shared}' for more than one definition.");

        var registry = CreateRegistry(documents, identities);
        return WorkspaceOutcome.Success(new IdentityReconciliation(
            registry, current is null || !SameContent(current, registry), Definitions(added), Definitions(missing),
            [.. matches.Where(match => match.Key.Document != match.Value.Document).Select(match => new MovedDefinition(match.Key.Definition, match.Value.Document, match.Key.Document))],
            renames));
    }

    private sealed record Entry(LogicalPath Document, string Definition, string Id)
    {
        /// <summary>The keyword of the definition itself, without its parents.</summary>
        public string Kind => Definition[(Definition.LastIndexOf(Separator, StringComparison.Ordinal) is var index and >= 0 ? index + Separator.Length : 0)..].Split(' ')[0];
    }

    private const string Separator = " / ";

    private static IEnumerable<Entry> Declarations(WorkspaceDocument document)
    {
        var minted = RmlCompiler.HarvestIdentities(RmlCompiler.EnsureIdentities(document.Content).Updated);
        return RmlCompiler.DeclarationPaths(document.Content).Zip(minted, (definition, id) => new Entry(document.Path, definition, id));
    }

    /// <summary>The definitions in the registry. A version 1.0 registry has no names, so it can use the names of the sources
    /// only when it has an identity for each definition. The result is null when it does not.</summary>
    private static Entry[]? Recorded(WorkspaceIdentityRegistry? current, Entry[] declared)
    {
        if (current is null) return [];
        var names = current.Definitions;
        if (current.Version == "1.0")
        {
            names = declared.GroupBy(item => item.Document).ToImmutableDictionary(group => group.Key, group => group.Select(item => item.Definition).ToImmutableArray());
            if (names.Count != current.Documents.Count) return null;
        }
        if (current.Documents.Any(document => names.GetValueOrDefault(document.Key, []).Length != document.Value.Length)) return null;
        return [.. current.Documents.OrderBy(document => document.Key.Value, StringComparer.Ordinal)
            .SelectMany(document => names[document.Key].Zip(document.Value, (definition, id) => new Entry(document.Key, definition, id)))];
    }

    /// <summary>The same name in the same document is the same definition. A name that is missing from one document and new
    /// in only one other document is a definition that moved.</summary>
    private static Dictionary<Entry, Entry> Match(Entry[] recorded, Entry[] declared)
    {
        var byPlace = recorded.ToDictionary(item => (item.Document, item.Definition));
        var matches = declared.Where(item => byPlace.ContainsKey((item.Document, item.Definition)))
            .ToDictionary(item => item, item => byPlace[(item.Document, item.Definition)]);
        var missing = recorded.Except(matches.Values).ToLookup(item => item.Definition);
        foreach (var added in declared.Where(item => !matches.ContainsKey(item)).GroupBy(item => item.Definition).ToArray())
            if (added.Count() == 1 && missing[added.Key].Count() == 1) matches[added.Single()] = missing[added.Key].Single();
        return matches;
    }

    private static WorkspaceOutcome<IdentityReconciliation>? RemovalProblem(Entry[] missing, Entry[] added, ImmutableArray<string> removals)
    {
        if (removals.FirstOrDefault(removal => missing.All(item => item.Definition != removal)) is { } unknown)
            return Failed("identities.remove.invalid", $"Cannot remove '{unknown}'. It must be in the registry and not in the sources.");
        var unexplained = missing.Where(item => !removals.Any(removal => IsPartOf(item.Definition, removal)));
        return Question([.. unexplained], added) is { } question ? Failed("identities.rename.unclear", question) : null;
    }

    /// <summary>A missing and a new definition of the same kind can be one renamed definition. Only the author knows.</summary>
    private static string? Question(Entry[] missing, Entry[] added)
    {
        var kinds = missing.Select(item => item.Kind).Intersect(added.Select(item => item.Kind)).ToHashSet(StringComparer.Ordinal);
        if (kinds.Count == 0) return null;
        var before = Outermost([.. missing.Where(item => kinds.Contains(item.Kind))]);
        var after = Outermost([.. added.Where(item => kinds.Contains(item.Kind))]);
        return $"The registry has {Quoted(before)}, but the sources do not. The sources have {Quoted(after)}, but the registry does not. " +
            $"For a renamed definition, add --rename \"{before[0]}={after.FirstOrDefault(item => KindOf(item) == KindOf(before[0])) ?? after[0]}\". " +
            $"For a deleted definition, add --remove \"{before[0]}\".";
    }

    private static string KindOf(string definition) => new Entry(default!, definition, string.Empty).Kind;

    private static string[] Outermost(Entry[] entries) =>
        [.. entries.Where(item => !entries.Any(other => other.Definition != item.Definition && IsPartOf(item.Definition, other.Definition))).Select(item => item.Definition).Distinct()];

    private static string Quoted(string[] definitions) => string.Join(", ", definitions.Select(item => $"'{item}'"));

    private static bool IsPartOf(string definition, string parent) =>
        definition == parent || definition.StartsWith(parent + Separator, StringComparison.Ordinal);

    private static bool CanRename(DefinitionRename rename, Entry[] recorded, Entry[] declared) =>
        recorded.Count(item => item.Definition == rename.From) == 1 && declared.All(item => item.Definition != rename.From) &&
        declared.Count(item => item.Definition == rename.To) == 1 && recorded.All(item => item.Definition != rename.To) &&
        KindOf(rename.From) == KindOf(rename.To);

    private static string ApplyRename(string definition, DefinitionRename rename) =>
        IsPartOf(definition, rename.From) ? rename.To + definition[rename.From.Length..] : definition;

    private static WorkspaceIdentityRegistry CreateRegistry(ImmutableArray<WorkspaceDocument> documents, Entry[] identities)
    {
        var byDocument = identities.ToLookup(item => item.Document);
        return new("1.1", documents.ToImmutableDictionary(document => document.Path, document => byDocument[document.Path].Select(item => item.Id).ToImmutableArray()))
        {
            Definitions = documents.ToImmutableDictionary(document => document.Path, document => byDocument[document.Path].Select(item => item.Definition).ToImmutableArray())
        };
    }

    private static bool SameContent(WorkspaceIdentityRegistry left, WorkspaceIdentityRegistry right) =>
        left.Version == right.Version && Same(left.Documents, right.Documents) && Same(left.Definitions, right.Definitions);

    private static bool Same(ImmutableDictionary<LogicalPath, ImmutableArray<string>> left, ImmutableDictionary<LogicalPath, ImmutableArray<string>> right) =>
        left.Count == right.Count && left.All(item => right.TryGetValue(item.Key, out var other) && item.Value.SequenceEqual(other));

    private static ImmutableArray<IdentifiedDefinition> Definitions(Entry[] entries) => [.. entries.Select(Place)];

    private static IdentifiedDefinition Place(Entry entry) => new(entry.Document, entry.Definition);

    private static T[] Repeated<T>(IEnumerable<T> items) => [.. items.GroupBy(item => item).Where(group => group.Skip(1).Any()).Select(group => group.Key)];

    private static WorkspaceOutcome<IdentityReconciliation> Failed(string code, string message) => WorkspaceOutcome.Failed<IdentityReconciliation>(code, message);
}
