using System.Collections.Immutable;
using Modeller.Contexts;
using Modeller.Model;

namespace Modeller.Rules;

/// <summary>
/// A rule that is ready to run. Zen supplies the answer. This type explains it: it reports each fact
/// that was supplied, and the missing facts only when they prevent a conclusion.
/// </summary>
internal sealed class BoundRule
{
    private readonly RuleDefinition definition;
    private readonly ZenRule zen;
    private readonly ImmutableArray<FactTerm> terms;

    public BoundRule(RuleDefinition definition, string jdm)
    {
        this.definition = definition;
        zen = ZenRule.Load(jdm);
        terms = [.. Terms(definition.Expression!, "rule/and")];
    }

    public async Task<EvaluationResult> EvaluateAsync(
        FederationSnapshot snapshot,
        EvaluationRequest request,
        RuntimeLimits limits,
        CancellationToken cancellationToken)
    {
        var facts = request.Facts.ToImmutableDictionary(fact => fact.Key, fact => ((TruthFactValue)fact.Value).Value);
        var answer = await zen.EvaluateAsync(facts).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var missing = terms.Select(term => term.FactId).Where(id => !facts.ContainsKey(id)).Distinct()
            .OrderBy(id => id.ToString(), StringComparer.Ordinal).ToImmutableArray();
        if (answer is RuleAnswer.EngineFailed || (answer is RuleAnswer.Undetermined && missing.IsEmpty))
            return Failed(snapshot, request, "runtime.engine.failed", "The rules engine could not evaluate the rule.", []);

        var reported = terms.Where(term => answer is RuleAnswer.Undetermined || facts.ContainsKey(term.FactId)).ToImmutableArray();
        var steps = TraceSteps(request, reported, facts, answer);
        if (steps.Length > limits.MaximumTraceNodes)
            return Failed(snapshot, request, "runtime.limit.trace-exceeded", "Evaluation exceeded a deterministic runtime limit.", steps[..limits.MaximumTraceNodes]);

        var evidence = PermittedEvidence(request, reported);
        var findings = Findings(reported, facts, evidence, answer);
        if (answer is RuleAnswer.Undetermined)
            return new IndeterminateResult(snapshot, request.RequestId, request.Target, missing, findings, evidence, Trace(request, TraceNodeStatus.Missing, steps));

        var conclusion = new EvaluationConclusion(definition.Conclusions[0].Id, new TruthFactValue(answer is RuleAnswer.True));
        return new DeterminedResult(snapshot, request.RequestId, request.Target, conclusion, findings, evidence, Trace(request, TraceNodeStatus.Determined, steps));
    }

    private FailedResult Failed(FederationSnapshot snapshot, EvaluationRequest request, string code, string message, ImmutableArray<TraceNode> steps) =>
        new(snapshot, request.RequestId, request.Target,
            [new RuntimeDiagnostic(code, RuntimeDiagnosticStage.Evaluation, message, definition.Id.ToString())],
            Trace(request, TraceNodeStatus.Failed, steps));

    private ImmutableArray<Finding> Findings(
        ImmutableArray<FactTerm> reported,
        ImmutableDictionary<SemanticId, bool> facts,
        ImmutableArray<EvidenceRecord> evidence,
        RuleAnswer answer)
    {
        var findings = reported.Select((term, index) =>
        {
            var (code, disposition) = term.Explain(facts.TryGetValue(term.FactId, out var value) ? value : null);
            return new Finding(FindingId(index), code, disposition, definition.Id, [term.FactId],
                [.. evidence.Where(item => item.FactIds.Contains(term.FactId)).Select(item => item.Id)]);
        });
        var summary = answer is RuleAnswer.Undetermined
            ? new Finding(FindingId(reported.Length), "evaluation.rule.indeterminate", FindingDisposition.Preventing, definition.Id, [], [])
            : new Finding(FindingId(reported.Length), "evaluation.rule.determined", FindingDisposition.Supporting, definition.Id, [], []);
        return [.. findings, summary];
    }

    private static string FindingId(int index) => $"finding-{index + 1:D4}";

    private static ImmutableArray<EvidenceRecord> PermittedEvidence(EvaluationRequest request, ImmutableArray<FactTerm> reported) =>
        [.. request.Evidence
            .Where(item => reported.Any(term => item.FactIds.Contains(term.FactId)))
            .Where(item => request.Disclosure == DisclosurePolicy.Audit || item.Sensitivity == EvidenceSensitivity.Public)
            .OrderBy(item => item.Id, StringComparer.Ordinal)];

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
        request.TraceLevel == TraceLevel.None
            ? null
            : new CanonicalTrace([new TraceNode("rule", definition.Id, status, null), .. steps]);

    private static IEnumerable<FactTerm> Terms(RuleExpression expression, string path) => expression switch
    {
        FactExpression fact => [new FactTerm(path, fact)],
        AndExpression and => and.Operands.SelectMany((operand, index) => Terms(operand, $"{path}/{index}")),
        _ => throw new NotSupportedException($"The rule expression '{expression.GetType().Name}' is not supported.")
    };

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
