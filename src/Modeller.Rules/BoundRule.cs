using System.Collections.Immutable;
using System.Text.Json;
using Modeller.Contexts;
using Modeller.Model;

namespace Modeller.Rules;

/// <summary>
/// A rule that is ready to run. Zen supplies the answer. This type explains it: it reports each fact
/// that was supplied, and the missing facts only when they prevent a conclusion.
/// </summary>
internal sealed class BoundRule : IBoundTarget
{
    private readonly RuleDefinition definition;
    private readonly ZenModel zen;
    private readonly ImmutableArray<FactTerm> terms;

    public BoundRule(RuleDefinition definition, string jdm)
    {
        this.definition = definition;
        zen = ZenModel.Load(jdm);
        terms = [.. Terms(definition.Expression!, "rule/and")];
        InputFacts = [.. definition.InputFacts.Select(fact => fact.TargetId)];
    }

    public ImmutableHashSet<SemanticId> InputFacts { get; }

    public async Task<EvaluationResult> EvaluateAsync(
        FederationSnapshot snapshot,
        EvaluationRequest request,
        RuntimeLimits limits,
        CancellationToken cancellationToken)
    {
        var facts = BoundTarget.TruthFacts(request);
        var answer = ReadAnswer(await zen.EvaluateAsync(facts).ConfigureAwait(false));
        cancellationToken.ThrowIfCancellationRequested();

        var missing = terms.Select(term => term.FactId).Where(id => !facts.ContainsKey(id)).Distinct()
            .OrderBy(id => id.ToString(), StringComparer.Ordinal).ToImmutableArray();
        if (answer is RuleAnswer.EngineFailed || (answer is RuleAnswer.Undetermined && missing.IsEmpty))
            return Failed(snapshot, request, "runtime.engine.failed", "The rules engine could not evaluate the rule.", []);

        var reported = terms.Where(term => answer is RuleAnswer.Undetermined || facts.ContainsKey(term.FactId)).ToImmutableArray();
        var steps = TraceSteps(request, reported, facts, answer);
        if (steps.Length > limits.MaximumTraceNodes)
            return Failed(snapshot, request, "runtime.limit.trace-exceeded", "Evaluation exceeded a deterministic runtime limit.", steps[..limits.MaximumTraceNodes]);

        var evidence = BoundTarget.PermittedEvidence(request, [.. reported.Select(term => term.FactId)]);
        var findings = Findings(reported, facts, evidence, answer);
        if (answer is RuleAnswer.Undetermined)
            return new IndeterminateResult(snapshot, request.RequestId, request.Target, missing, findings, evidence, Trace(request, TraceNodeStatus.Missing, steps));

        var conclusion = new EvaluationConclusion(definition.Conclusions[0].Id, new TruthFactValue(answer is RuleAnswer.True));
        return new DeterminedResult(snapshot, request.RequestId, request.Target, conclusion, findings, evidence, Trace(request, TraceNodeStatus.Determined, steps));
    }

    private FailedResult Failed(FederationSnapshot snapshot, EvaluationRequest request, string code, string message, ImmutableArray<TraceNode> steps) =>
        BoundTarget.Failed(snapshot, request, definition.Id, code, message, Trace(request, TraceNodeStatus.Failed, steps));

    private static RuleAnswer ReadAnswer(JsonElement? output) =>
        (ReadBoolean(output, RuleJdmCompiler.TrueKey), ReadBoolean(output, RuleJdmCompiler.FalseKey)) switch
        {
            (true, false) => RuleAnswer.True,
            (false, true) => RuleAnswer.False,
            (false, false) => RuleAnswer.Undetermined,
            _ => RuleAnswer.EngineFailed
        };

    private static bool? ReadBoolean(JsonElement? output, string key) =>
        output is { } answer
        && answer.TryGetProperty(key, out var value)
        && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private ImmutableArray<Finding> Findings(
        ImmutableArray<FactTerm> reported,
        ImmutableDictionary<SemanticId, bool> facts,
        ImmutableArray<EvidenceRecord> evidence,
        RuleAnswer answer)
    {
        var findings = reported.Select((term, index) =>
        {
            var (code, disposition) = term.Explain(facts.TryGetValue(term.FactId, out var value) ? value : null);
            return new Finding(BoundTarget.FindingId(index), code, disposition, definition.Id, [term.FactId],
                [.. evidence.Where(item => item.FactIds.Contains(term.FactId)).Select(item => item.Id)]);
        });
        var summary = answer is RuleAnswer.Undetermined
            ? new Finding(BoundTarget.FindingId(reported.Length), "evaluation.rule.indeterminate", FindingDisposition.Preventing, definition.Id, [], [])
            : new Finding(BoundTarget.FindingId(reported.Length), "evaluation.rule.determined", FindingDisposition.Supporting, definition.Id, [], []);
        return [.. findings, summary];
    }

    private ImmutableArray<TraceNode> TraceSteps(
        EvaluationRequest request,
        ImmutableArray<FactTerm> reported,
        ImmutableDictionary<SemanticId, bool> facts,
        RuleAnswer answer)
    {
        if (request.TraceLevel != TraceLevel.Full) return [];
        var factSteps = reported.Select(term => facts.TryGetValue(term.FactId, out var value)
            ? new TraceNode(term.Path, term.FactId, TraceNodeStatus.Determined, Disclosed(value))
            : new TraceNode(term.Path, term.FactId, TraceNodeStatus.Missing, null));
        var last = answer is RuleAnswer.Undetermined
            ? new TraceNode("rule/information-required", definition.Id, TraceNodeStatus.Missing, null)
            : new TraceNode("rule/conclusion", definition.Conclusions[0].Id, TraceNodeStatus.Determined, Disclosed(answer is RuleAnswer.True));
        return [.. factSteps, last];

        TruthFactValue? Disclosed(bool value) => request.Disclosure == DisclosurePolicy.Audit ? new TruthFactValue(value) : null;
    }

    private CanonicalTrace? Trace(EvaluationRequest request, TraceNodeStatus status, ImmutableArray<TraceNode> steps) =>
        BoundTarget.Trace(request, new TraceNode("rule", definition.Id, status, null), steps);

    private static IEnumerable<FactTerm> Terms(RuleExpression expression, string path) => expression switch
    {
        FactExpression fact => [new FactTerm(path, fact)],
        AndExpression and => and.Operands.SelectMany((operand, index) => Terms(operand, $"{path}/{index}")),
        _ => throw new NotSupportedException($"The rule expression '{expression.GetType().Name}' is not supported.")
    };

    private enum RuleAnswer
    {
        True,
        False,

        /// <summary>The supplied facts do not decide the rule.</summary>
        Undetermined,

        /// <summary>Zen reported an error, or an answer that does not follow the compiled document.</summary>
        EngineFailed
    }

    /// <summary>One use of a fact in the rule, with its stable trace path.</summary>
    private sealed record FactTerm(string Path, FactExpression Expression)
    {
        public SemanticId FactId => Expression.Fact.TargetId;

        public (string Code, FindingDisposition Disposition) Explain(bool? value) => value switch
        {
            true => (Expression.TrueFindingCode ?? "evaluation.fact.true", FindingDisposition.Supporting),
            false => (Expression.FalseFindingCode ?? "evaluation.fact.false", FindingDisposition.Preventing),
            null => (Expression.MissingFindingCode ?? "evaluation.fact.missing", FindingDisposition.Preventing)
        };
    }
}
