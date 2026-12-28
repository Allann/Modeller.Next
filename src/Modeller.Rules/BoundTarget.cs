using System.Collections.Immutable;
using Modeller.Contexts;
using Modeller.Model;

namespace Modeller.Rules;

/// <summary>A rule or a decision table that is ready to run.</summary>
internal interface IBoundTarget
{
    ImmutableHashSet<SemanticId> InputFacts { get; }

    Task<EvaluationResult> EvaluateAsync(
        FederationSnapshot snapshot,
        EvaluationRequest request,
        RuntimeLimits limits,
        CancellationToken cancellationToken);
}

/// <summary>The result parts that rules and decision tables make in the same way.</summary>
internal static class BoundTarget
{
    /// <summary>The supplied facts. The plan has already rejected each fact that is not a truth value.</summary>
    public static ImmutableDictionary<SemanticId, bool> TruthFacts(EvaluationRequest request) =>
        request.Facts.ToImmutableDictionary(fact => fact.Key, fact => ((TruthFactValue)fact.Value).Value);

    public static string FindingId(int index) => $"finding-{index + 1:D4}";

    public static ImmutableArray<EvidenceRecord> PermittedEvidence(EvaluationRequest request, IReadOnlyCollection<SemanticId> facts) =>
        [.. request.Evidence
            .Where(item => item.FactIds.Any(facts.Contains))
            .Where(item => request.Disclosure == DisclosurePolicy.Audit || item.Sensitivity == EvidenceSensitivity.Public)
            .OrderBy(item => item.Id, StringComparer.Ordinal)];

    public static CanonicalTrace? Trace(EvaluationRequest request, TraceNode root, ImmutableArray<TraceNode> steps) =>
        request.TraceLevel == TraceLevel.None ? null : new CanonicalTrace([root, .. steps]);

    public static FailedResult Failed(
        FederationSnapshot snapshot, EvaluationRequest request, SemanticId subject, string code, string message, CanonicalTrace? trace) =>
        new(snapshot, request.RequestId, request.Target,
            [new RuntimeDiagnostic(code, RuntimeDiagnosticStage.Evaluation, message, subject.ToString())], trace);
}
