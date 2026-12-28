using System.Collections.Immutable;
using System.Text.Json;
using Modeller.Contexts;
using Modeller.Model;

namespace Modeller.Rules;

/// <summary>
/// A decision table that is ready to run. Zen selects the row. This type explains it: it reports the
/// facts that the selected row uses, or the missing facts of each row that is still possible.
/// </summary>
internal sealed class BoundDecision : IBoundTarget
{
    private readonly DecisionDefinition definition;
    private readonly ZenModel zen;
    private readonly ImmutableDictionary<string, int> rowIndexes;

    public BoundDecision(DecisionDefinition definition, string jdm)
    {
        this.definition = definition;
        zen = ZenModel.Load(jdm);
        InputFacts = [.. definition.InputFacts.Select(fact => fact.TargetId)];
        rowIndexes = definition.Table.Rows.Select((row, index) => (row, index))
            .ToImmutableDictionary(item => item.row.Id.ToString(), item => item.index, StringComparer.Ordinal);
    }

    public ImmutableHashSet<SemanticId> InputFacts { get; }

    public async Task<EvaluationResult> EvaluateAsync(
        FederationSnapshot snapshot,
        EvaluationRequest request,
        RuntimeLimits limits,
        CancellationToken cancellationToken)
    {
        var answer = await zen.EvaluateAsync(BoundTarget.TruthFacts(request)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (answer is { } output && MatchedRow(output) is { } matched)
            return Determined(snapshot, request, limits, matched);

        var missing = answer is { } unmatched ? MissingConditions(request, PossibleRows(unmatched)) : [];
        // A complete table always has a matching row, so no match and no missing fact is an engine fault.
        return missing.IsEmpty
            ? Failed(snapshot, request, "runtime.engine.failed", "The rules engine could not evaluate the decision table.", [])
            : Indeterminate(snapshot, request, PossibleRows(answer!.Value), missing);
    }

    private EvaluationResult Determined(FederationSnapshot snapshot, EvaluationRequest request, RuntimeLimits limits, int rowIndex)
    {
        var row = definition.Table.Rows[rowIndex];
        var steps = Steps(request,
            new TraceNode($"decision/row/{rowIndex}", row.Id, TraceNodeStatus.Determined, null),
            new TraceNode("decision/conclusion", row.Conclusion.TargetId, TraceNodeStatus.Determined, null));
        if (steps.Length > limits.MaximumTraceNodes)
            return Failed(snapshot, request, "runtime.limit.trace-exceeded", "Evaluation exceeded a deterministic runtime limit.", steps[..limits.MaximumTraceNodes]);

        var facts = UsedFacts([row]);
        var evidence = BoundTarget.PermittedEvidence(request, facts);
        var finding = new Finding(BoundTarget.FindingId(0), row.FindingCode, FindingDisposition.Supporting, definition.Id,
            facts, [.. evidence.Select(item => item.Id)]);
        var conclusion = new EvaluationConclusion(row.Conclusion.TargetId, new ClassificationFactValue(row.Conclusion.TargetId));
        return new DeterminedResult(snapshot, request.RequestId, request.Target, conclusion, [finding], evidence,
            Trace(request, TraceNodeStatus.Determined, steps));
    }

    private IndeterminateResult Indeterminate(
        FederationSnapshot snapshot,
        EvaluationRequest request,
        ImmutableArray<DecisionRow> possibleRows,
        ImmutableArray<TruthDecisionCondition> missing)
    {
        var findings = missing.Select((condition, index) => new Finding(
            BoundTarget.FindingId(index), condition.MissingFindingCode ?? "evaluation.fact.missing",
            FindingDisposition.Preventing, definition.Id, [condition.Fact.TargetId], []));
        var steps = Steps(request, new TraceNode("decision/information-required", definition.Id, TraceNodeStatus.Missing, null));
        return new IndeterminateResult(snapshot, request.RequestId, request.Target,
            [.. missing.Select(condition => condition.Fact.TargetId)], [.. findings],
            BoundTarget.PermittedEvidence(request, UsedFacts(possibleRows)),
            Trace(request, TraceNodeStatus.Missing, steps));
    }

    private FailedResult Failed(FederationSnapshot snapshot, EvaluationRequest request, string code, string message, ImmutableArray<TraceNode> steps) =>
        BoundTarget.Failed(snapshot, request, definition.Id, code, message, Trace(request, TraceNodeStatus.Failed, steps));

    private int? MatchedRow(JsonElement output) =>
        output.TryGetProperty(DecisionJdmCompiler.MatchedKey, out var matched) ? RowIndex(matched) : null;

    private ImmutableArray<DecisionRow> PossibleRows(JsonElement output) =>
        output.TryGetProperty(DecisionJdmCompiler.PossibleKey, out var possible) && possible.ValueKind is JsonValueKind.Array
            ? [.. possible.EnumerateArray().Select(RowIndex).OfType<int>().Order().Select(index => definition.Table.Rows[index])]
            : [];

    private int? RowIndex(JsonElement row) =>
        row.ValueKind is JsonValueKind.Object
        && row.TryGetProperty(DecisionJdmCompiler.RowKey, out var id)
        && id.ValueKind is JsonValueKind.String
        && rowIndexes.TryGetValue(id.GetString()!, out var index)
            ? index
            : null;

    /// <summary>One condition for each missing fact. The first possible row supplies the finding code.</summary>
    private static ImmutableArray<TruthDecisionCondition> MissingConditions(EvaluationRequest request, ImmutableArray<DecisionRow> possibleRows) =>
        [.. possibleRows.SelectMany(UsedConditions)
            .Where(condition => !request.Facts.ContainsKey(condition.Fact.TargetId))
            .DistinctBy(condition => condition.Fact.TargetId)
            .OrderBy(condition => condition.Fact.TargetId.ToString(), StringComparer.Ordinal)];

    private static ImmutableArray<SemanticId> UsedFacts(ImmutableArray<DecisionRow> rows) =>
        [.. rows.SelectMany(UsedConditions).Select(condition => condition.Fact.TargetId).Distinct()
            .OrderBy(id => id.ToString(), StringComparer.Ordinal)];

    private static IEnumerable<TruthDecisionCondition> UsedConditions(DecisionRow row) =>
        row.Conditions.Where(condition => condition.Expected is not null);

    private static ImmutableArray<TraceNode> Steps(EvaluationRequest request, params ImmutableArray<TraceNode> steps) =>
        request.TraceLevel == TraceLevel.Full ? steps : [];

    private CanonicalTrace? Trace(EvaluationRequest request, TraceNodeStatus status, ImmutableArray<TraceNode> steps) =>
        BoundTarget.Trace(request, new TraceNode("decision", definition.Id, status, null), steps);
}
