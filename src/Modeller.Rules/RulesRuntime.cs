using System.Collections.Immutable;
using Modeller.Contexts;
using Modeller.Model;
using Modeller.Validation;

namespace Modeller.Rules;

public static class RulesRuntime
{
    public const string RuntimeVersion = "reference/1.0";

    public static RuntimeBindingResult Bind(
        FederationSnapshot snapshot,
        IEnumerable<LoadedContextPackage> packages,
        FunctionCatalogue functions,
        RuntimeLimits limits,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();
        var supplied = packages.ToImmutableArray();
        var validation = SemanticValidation.Validate(
            ValidationRequest.For(snapshot, supplied, ValidationProfile.Canonical),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = validation.Diagnostics.Select(item => new RuntimeDiagnostic(
            item.Code,
            RuntimeDiagnosticStage.Binding,
            item.Message,
            item.SubjectId)).ToImmutableArray().ToBuilder();
        var rules = supplied.SelectMany(package => package.AuthoredRevision.Definitions.OfType<RuleDefinition>())
            .OrderBy(rule => rule.Id.ToString(), StringComparer.Ordinal)
            .ToImmutableDictionary(rule => rule.Id);
        var decisions = supplied.SelectMany(package => package.AuthoredRevision.Definitions.OfType<DecisionDefinition>())
            .OrderBy(decision => decision.Id.ToString(), StringComparer.Ordinal)
            .ToImmutableDictionary(decision => decision.Id);
        foreach (var package in supplied)
        {
            RequireCompiledRules(package, diagnostics);
        }
        foreach (var rule in rules.Values.Where(rule => rule.Expression is null))
        {
            diagnostics.Add(new RuntimeDiagnostic(
                "runtime.binding.expression-required",
                RuntimeDiagnosticStage.Binding,
                "A bound rule requires a canonical expression.",
                rule.Id.ToString()));
        }
        foreach (var rule in rules.Values.Where(rule => rule.Expression is not null && ExpressionDepth(rule.Expression) > limits.MaximumExpressionDepth))
        {
            diagnostics.Add(new RuntimeDiagnostic(
                "runtime.binding.expression-depth-exceeded",
                RuntimeDiagnosticStage.Binding,
                "A rule expression exceeds the configured deterministic depth limit.",
                rule.Id.ToString()));
        }
        foreach (var rule in rules.Values.Where(rule => rule.Expression is not null && ExpressionSize(rule.Expression) > limits.MaximumSteps))
        {
            diagnostics.Add(new RuntimeDiagnostic(
                "runtime.binding.expression-size-exceeded",
                RuntimeDiagnosticStage.Binding,
                "A rule expression exceeds the configured deterministic size limit.",
                rule.Id.ToString()));
        }
        foreach (var decision in decisions.Values)
        {
            ValidateDecisionSize(decision, limits, diagnostics);
        }

        var ordered = diagnostics.OrderBy(item => item.SemanticId, StringComparer.Ordinal)
            .ThenBy(item => item.Code, StringComparer.Ordinal).ToImmutableArray();
        return ordered.Length > 0
            ? new RuntimeBindingResult(null, ordered)
            : new RuntimeBindingResult(new RuntimePlan(
                snapshot, supplied.SelectMany(BindTargets).ToImmutableDictionary(), functions, limits), []);
    }

    private static void RequireCompiledRules(LoadedContextPackage package, ImmutableArray<RuntimeDiagnostic>.Builder diagnostics)
    {
        foreach (var definition in package.AuthoredRevision.Definitions
            .Where(item => item is RuleDefinition or DecisionDefinition && !package.CompiledRules.ContainsKey(item.Id)))
        {
            diagnostics.Add(new RuntimeDiagnostic(
                "runtime.binding.compiled-rule-required",
                RuntimeDiagnosticStage.Binding,
                $"The package has schema '{package.SchemaVersion}' and no compiled form of this definition. Migrate the package to schema '{ContextPackageSystem.CurrentSchemaVersion}'.",
                definition.Id.ToString()));
        }
    }

    private static IEnumerable<KeyValuePair<SemanticId, IBoundTarget>> BindTargets(LoadedContextPackage package)
    {
        foreach (var definition in package.AuthoredRevision.Definitions)
        {
            if (definition is RuleDefinition rule)
                yield return new(rule.Id, new BoundRule(rule, package.CompiledRules[rule.Id]));
            else if (definition is DecisionDefinition decision)
                yield return new(decision.Id, new BoundDecision(decision, package.CompiledRules[decision.Id]));
        }
    }

    // The size check comes first, because the other checks compare each row with all the others.
    private static void ValidateDecisionSize(DecisionDefinition decision, RuntimeLimits limits, ImmutableArray<RuntimeDiagnostic>.Builder diagnostics)
    {
        if (decision.Table.Rows.Sum(row => (long)row.Conditions.Length) <= limits.MaximumSteps)
        {
            ValidateDecision(decision, diagnostics);
            return;
        }
        diagnostics.Add(new RuntimeDiagnostic(
            "runtime.binding.decision-size-exceeded",
            RuntimeDiagnosticStage.Binding,
            "A decision table exceeds the configured deterministic size limit.",
            decision.Id.ToString()));
    }

    private static void ValidateDecision(DecisionDefinition decision, ImmutableArray<RuntimeDiagnostic>.Builder diagnostics)
    {
        var inputs = decision.InputFacts.Select(item => item.TargetId).ToHashSet();
        var conclusions = decision.Conclusions.Select(item => item.Id).ToHashSet();
        var invalidRow = false;
        foreach (var row in decision.Table.Rows)
        {
            if (row.Conditions.Length != inputs.Count ||
                row.Conditions.Select(item => item.Fact.TargetId).ToHashSet().SetEquals(inputs) is false ||
                !conclusions.Contains(row.Conclusion.TargetId))
            {
                invalidRow = true;
                diagnostics.Add(new RuntimeDiagnostic(
                    "runtime.binding.decision-row-invalid", RuntimeDiagnosticStage.Binding,
                    "Every decision row must cover the declared inputs and select a declared conclusion.", row.Id.ToString()));
            }
        }
        if (invalidRow) return;

        for (var left = 0; left < decision.Table.Rows.Length; left++)
            for (var right = left + 1; right < decision.Table.Rows.Length; right++)
            {
                if (RowsOverlap(decision.Table.Rows[left], decision.Table.Rows[right]))
                {
                    diagnostics.Add(new RuntimeDiagnostic(
                        "runtime.binding.decision-rows-overlap", RuntimeDiagnosticStage.Binding,
                        "Unique decision-table rows must not overlap.", decision.Id.ToString()));
                }
            }

        if (inputs.Count > 16)
        {
            diagnostics.Add(new RuntimeDiagnostic(
                "runtime.binding.decision-table-limit", RuntimeDiagnosticStage.Binding,
                "Truth decision tables may declare at most 16 inputs.", decision.Id.ToString()));
        }
        else if (!IsExhaustive(decision, inputs.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray()))
        {
            diagnostics.Add(new RuntimeDiagnostic(
                "runtime.binding.decision-table-incomplete", RuntimeDiagnosticStage.Binding,
                "A Unique decision table must match every complete typed input combination.", decision.Id.ToString()));
        }
    }

    private static bool IsExhaustive(DecisionDefinition decision, SemanticId[] inputs)
    {
        for (var combination = 0; combination < 1 << inputs.Length; combination++)
        {
            var matching = decision.Table.Rows.Count(row => row.Conditions.All(condition =>
            {
                if (condition.Expected is null) return true;
                var index = Array.IndexOf(inputs, condition.Fact.TargetId);
                return condition.Expected == ((combination & 1 << index) != 0);
            }));
            if (matching != 1) return false;
        }
        return true;
    }

    private static bool RowsOverlap(DecisionRow left, DecisionRow right)
    {
        var rightConditions = right.Conditions.ToDictionary(item => item.Fact.TargetId);
        return left.Conditions.All(condition =>
        {
            var other = rightConditions[condition.Fact.TargetId];
            return condition.Expected is null || other.Expected is null || condition.Expected == other.Expected;
        });
    }

    private static int ExpressionDepth(RuleExpression expression) => expression switch
    {
        FactExpression => 1,
        AndExpression group when group.Operands.IsEmpty => 1,
        AndExpression group => 1 + group.Operands.Max(ExpressionDepth),
        _ => int.MaxValue
    };

    private static int ExpressionSize(RuleExpression expression) => expression is AndExpression group
        ? 1 + group.Operands.Sum(ExpressionSize)
        : 1;
}

public sealed class RuntimePlan
{
    private readonly ImmutableDictionary<SemanticId, IBoundTarget> targets;
    private readonly FunctionCatalogue functions;
    private readonly RuntimeLimits limits;

    internal RuntimePlan(
        FederationSnapshot snapshot,
        ImmutableDictionary<SemanticId, IBoundTarget> targets,
        FunctionCatalogue functions,
        RuntimeLimits limits)
    {
        Snapshot = snapshot;
        this.targets = targets;
        this.functions = functions;
        this.limits = limits;
    }

    public FederationSnapshot Snapshot { get; }
    public string RuntimeVersion => RulesRuntime.RuntimeVersion;
    public string RulesEngineVersion => ZenModel.EngineVersion;
    public string FunctionCatalogueVersion => functions.Version;

    public async Task<EvaluationResult> EvaluateAsync(EvaluationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!targets.TryGetValue(request.Target, out var target))
        {
            return new InvalidResult(Snapshot, request.RequestId, request.Target,
                [new RuntimeDiagnostic("runtime.request.target-unresolved", RuntimeDiagnosticStage.Request, "The requested rule is not present in the bound snapshot.", request.Target.ToString())]);
        }
        if (request.Facts.Count > limits.MaximumCollectionSize || request.Evidence.Length > limits.MaximumCollectionSize)
        {
            return new InvalidResult(Snapshot, request.RequestId, request.Target,
                [new RuntimeDiagnostic("runtime.request.collection-limit", RuntimeDiagnosticStage.Request, "The request exceeds the configured deterministic collection limit.", request.Target.ToString())]);
        }

        var invalidFact = request.Facts.Keys.OrderBy(id => id.ToString(), StringComparer.Ordinal)
            .FirstOrDefault(id => !target.InputFacts.Contains(id));
        if (invalidFact != default)
        {
            return new InvalidResult(Snapshot, request.RequestId, request.Target,
                [new RuntimeDiagnostic("runtime.request.fact-undeclared", RuntimeDiagnosticStage.Request, "The request supplied a Fact not declared by the target rule.", invalidFact.ToString())]);
        }

        if (request.Facts.FirstOrDefault(pair => pair.Value is not TruthFactValue) is var invalid && invalid.Key != default)
        {
            return new InvalidResult(Snapshot, request.RequestId, request.Target,
                [new RuntimeDiagnostic("runtime.request.fact-type-mismatch", RuntimeDiagnosticStage.Request, "A supplied Fact value does not match its declared type.", invalid.Key.ToString())]);
        }

        return await target.EvaluateAsync(Snapshot, request, limits, cancellationToken).ConfigureAwait(false);
    }
}

public sealed record RuntimeBindingResult(RuntimePlan? Plan, ImmutableArray<RuntimeDiagnostic> Diagnostics)
{
    public bool IsSuccess => Plan is not null && Diagnostics.IsEmpty;
}

/// <summary>
/// Limits that do not depend on the speed of the computer. <see cref="MaximumSteps"/> limits the size of
/// a rule expression and the number of cells in a decision table. It applies at binding, because Zen
/// does not count steps.
/// </summary>
public sealed record RuntimeLimits
{
    public RuntimeLimits(int maximumSteps, int maximumExpressionDepth, int maximumCollectionSize, int maximumTraceNodes)
    {
        MaximumSteps = Positive(maximumSteps, nameof(maximumSteps));
        MaximumExpressionDepth = Positive(maximumExpressionDepth, nameof(maximumExpressionDepth));
        MaximumCollectionSize = Positive(maximumCollectionSize, nameof(maximumCollectionSize));
        MaximumTraceNodes = Positive(maximumTraceNodes, nameof(maximumTraceNodes));
    }
    public int MaximumSteps { get; }
    public int MaximumExpressionDepth { get; }
    public int MaximumCollectionSize { get; }
    public int MaximumTraceNodes { get; }
    public static RuntimeLimits Default { get; } = new(100_000, 64, 10_000, 10_000);
    private static int Positive(int value, string name) => value > 0 ? value : throw new ArgumentOutOfRangeException(name);
}

public sealed record FunctionCatalogue
{
    public FunctionCatalogue(string version, ImmutableArray<IDeclaredFunctionAdapter> adapters)
    {
        Version = string.IsNullOrWhiteSpace(version) ? throw new ArgumentException("A function catalogue version is required.", nameof(version)) : version;
        Adapters = adapters.IsDefault ? [] : adapters;
        if (Adapters.GroupBy(item => item.Id, StringComparer.Ordinal).Any(group => group.Skip(1).Any()))
            throw new ArgumentException("Declared function IDs must be unique within a catalogue.", nameof(adapters));
    }
    public string Version { get; }
    public ImmutableArray<IDeclaredFunctionAdapter> Adapters { get; }
    public static FunctionCatalogue Empty { get; } = new("none/1.0", []);
}

public interface IDeclaredFunctionAdapter
{
    string Id { get; }
    string Version { get; }
    ValueTask<DeclaredFunctionResult> InvokeAsync(ImmutableArray<FactValue> arguments, CancellationToken cancellationToken);
}

public abstract record DeclaredFunctionResult;
public sealed record DeclaredFunctionValue(FactValue Value) : DeclaredFunctionResult;
public sealed record DeclaredFunctionFailure(string Code, string SafeCauseCategory) : DeclaredFunctionResult;

public abstract record FactValue;
public sealed record TruthFactValue(bool Value) : FactValue;
public sealed record TextFactValue(string Value) : FactValue;
public sealed record ClassificationFactValue(SemanticId Value) : FactValue;
public sealed record EvaluationRequest(string RequestId, SemanticId Target, ImmutableDictionary<SemanticId, FactValue> Facts, ImmutableArray<EvidenceRecord> Evidence, TraceLevel TraceLevel, DisclosurePolicy Disclosure);
public sealed record EvidenceRecord(string Id, string Kind, string SourceReference, string? ContentDigest, ImmutableArray<SemanticId> FactIds, EvidenceSensitivity Sensitivity);
public enum EvidenceSensitivity { Public, Protected }
public enum DisclosurePolicy { Public, Audit }
public enum TraceLevel { None, Summary, Full }
public enum FindingDisposition { Supporting, Qualifying, Preventing }
public sealed record Finding(string LocalId, string Code, FindingDisposition Disposition, SemanticId Rule, ImmutableArray<SemanticId> Facts, ImmutableArray<string> EvidenceIds);
public sealed record EvaluationConclusion(SemanticId Id, FactValue Value);
public enum TraceNodeStatus { Determined, Missing, Failed, Skipped }
public sealed record TraceNode(string Path, SemanticId SemanticId, TraceNodeStatus Status, FactValue? Result);
public sealed record CanonicalTrace(ImmutableArray<TraceNode> Nodes);
public enum RuntimeDiagnosticStage { Binding, Request, Evaluation, Function }
public sealed record RuntimeDiagnostic(string Code, RuntimeDiagnosticStage Stage, string Message, string? SemanticId = null);

public abstract record EvaluationResult(FederationSnapshot Snapshot, string RequestId, SemanticId Target);
public sealed record DeterminedResult(FederationSnapshot Snapshot, string RequestId, SemanticId Target, EvaluationConclusion Conclusion, ImmutableArray<Finding> Findings, ImmutableArray<EvidenceRecord> Evidence, CanonicalTrace? Trace) : EvaluationResult(Snapshot, RequestId, Target);
public sealed record IndeterminateResult(FederationSnapshot Snapshot, string RequestId, SemanticId Target, ImmutableArray<SemanticId> MissingFacts, ImmutableArray<Finding> Findings, ImmutableArray<EvidenceRecord> Evidence, CanonicalTrace? Trace) : EvaluationResult(Snapshot, RequestId, Target);
public sealed record InvalidResult(FederationSnapshot Snapshot, string RequestId, SemanticId Target, ImmutableArray<RuntimeDiagnostic> Diagnostics) : EvaluationResult(Snapshot, RequestId, Target);
public sealed record FailedResult(FederationSnapshot Snapshot, string RequestId, SemanticId Target, ImmutableArray<RuntimeDiagnostic> Diagnostics, CanonicalTrace? Trace) : EvaluationResult(Snapshot, RequestId, Target);
