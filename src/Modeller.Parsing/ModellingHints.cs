using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Modeller.Contexts;
using Modeller.Model;

namespace Modeller.Parsing;

/// <summary>A question about a valid model that possibly is not complete. A hint is not a <see cref="ParseDiagnostic"/>:
/// it never makes a model invalid, and it never blocks generation.</summary>
public sealed record ModellingHint(string Code, string Message, SourceSpan Location);

/// <summary>Finds the hints in a valid RML model.</summary>
public static partial class ModellingHints
{
    public const string StageUnreached = "hint.stage.unreached";
    public const string FactUnused = "hint.fact.unused";
    public const string HelpLink = "https://modeller.wiki/docs/reference/modelling-hints";

    private const int MaximumHints = 100;

    /// <param name="contexts">Every context of the workspace, because one context can use a definition of another.</param>
    /// <param name="provenance">The location of each definition in <paramref name="documents"/>.</param>
    public static ImmutableArray<ModellingHint> Find(
        IReadOnlyCollection<LoadedContextPackage> contexts,
        IEnumerable<SourceProvenance> provenance,
        IReadOnlyCollection<SourceDocument> documents)
    {
        if (!RmlCompiler.IsRml(documents)) return [];
        var locations = provenance.Where(item => item.SemanticPath is null)
            .DistinctBy(item => item.SemanticId).ToDictionary(item => item.SemanticId, item => item.Span, StringComparer.Ordinal);
        var lines = documents.DistinctBy(item => item.Name).ToDictionary(
            item => item.Name, item => item.Content.ReplaceLineEndings("\n").Split('\n'), StringComparer.Ordinal);

        return [.. UnreachedStages(contexts).Concat(UnusedFacts(contexts))
            .Where(item => locations.ContainsKey(item.Subject.ToString()))
            .Select(item => new ModellingHint(item.Code, item.Message, locations[item.Subject.ToString()]))
            .Where(hint => !IsTurnedOff(hint, lines.GetValueOrDefault(hint.Location.Document, [])))
            .OrderBy(hint => hint.Location.Document, StringComparer.Ordinal).ThenBy(hint => hint.Location.Line)
            .Take(MaximumHints)];
    }

    private static IEnumerable<(string Code, string Message, SemanticId Subject)> UnreachedStages(IReadOnlyCollection<LoadedContextPackage> contexts)
    {
        var transitions = Definitions<BehaviourDefinition>(contexts).SelectMany(behaviour => behaviour.Transitions).ToArray();
        var reached = transitions.Select(transition => transition.TargetStage.TargetId).ToHashSet();
        var moved = transitions.Select(transition => transition.Lifecycle.TargetId).ToHashSet();

        foreach (var entity in Definitions<EntityDefinition>(contexts))
        {
            if (entity.Lifecycle is not { Stages.Length: > 1 } lifecycle) continue;
            var name = entity.Name.Value;
            if (!moved.Contains(lifecycle.Id))
            {
                // One question for the full lifecycle. A question for each stage would repeat the same thing.
                yield return (StageUnreached, $"'{name}' has {lifecycle.Stages.Length} stages, but no behaviour moves it from one to the next. What do people do to it?", lifecycle.Id);
                continue;
            }
            // An entity starts in its first stage, so nothing has to move it there.
            foreach (var stage in lifecycle.Stages.Skip(1).Where(stage => !reached.Contains(stage.Id)))
                yield return (StageUnreached, $"No behaviour moves '{name}' to '{stage.Name.Value}'. What must a person or a system do to cause that?", stage.Id);
        }
    }

    private static IEnumerable<(string Code, string Message, SemanticId Subject)> UnusedFacts(IReadOnlyCollection<LoadedContextPackage> contexts)
    {
        var used = Definitions<RuleDefinition>(contexts).SelectMany(rule => rule.InputFacts)
            .Concat(Definitions<DecisionDefinition>(contexts).SelectMany(decision => decision.InputFacts))
            .Select(fact => fact.TargetId).ToHashSet();
        // A different workspace can use an exported fact, and this workspace cannot see that.
        var exported = contexts.SelectMany(context => context.Exports).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);

        return Definitions<FactDefinition>(contexts)
            .Where(fact => !used.Contains(fact.Id) && !exported.Contains(fact.Id.ToString()))
            .Select(fact => (FactUnused, $"No rule uses the fact '{fact.Name.Value}'. Which decision needs this information?", fact.Id));
    }

    private static IEnumerable<T> Definitions<T>(IEnumerable<LoadedContextPackage> contexts) =>
        contexts.SelectMany(context => context.AuthoredRevision.Definitions).OfType<T>();

    /// <summary>An author turns a hint off with a comment above the statement, or above the 'rml' line for the full document.</summary>
    private static bool IsTurnedOff(ModellingHint hint, string[] lines) =>
        CommentsAbove(lines, hint.Location.Line - 1)
            .Concat(CommentsAbove(lines, Array.FindIndex(lines, line => line.TrimStart().StartsWith("rml ", StringComparison.Ordinal))))
            .Any(comment => TurnedOffCode().Match(comment) is { Success: true } match && match.Groups["code"].Value == hint.Code);

    private static IEnumerable<string> CommentsAbove(string[] lines, int index) =>
        lines.Take(Math.Max(0, index)).Reverse().Select(line => line.Trim()).TakeWhile(line => line.StartsWith('#'));

    [GeneratedRegex(@"^#\s*@hint-off\s+(?<code>\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex TurnedOffCode();
}
