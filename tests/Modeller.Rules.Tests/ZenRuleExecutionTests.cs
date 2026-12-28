using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modeller.Contexts;
using Modeller.Model;
using Xunit;

namespace Modeller.Rules.Tests;

/// <summary>Rules that run through GoRules Zen, on the native library of the current platform.</summary>
public sealed class ZenRuleExecutionTests
{
    private const string RuleId = "0191f6d4-4ea0-7000-8000-000000000008";
    private const string EnrolmentFactId = "0191f6d4-4ea0-7000-8000-000000000006";
    private const string EvidenceFactId = "0191f6d4-4ea0-7000-8000-000000000007";

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, null, false)]
    [InlineData(null, false, false)]
    [InlineData(true, null, null)]
    [InlineData(null, true, null)]
    [InlineData(null, null, null)]
    public async Task Each_combination_of_facts_gives_the_reviewed_result(bool? enrolment, bool? evidence, bool? expected)
    {
        var plan = Bind(LoadChildCare());

        var result = await plan.EvaluateAsync(Request(enrolment, evidence), TestContext.Current.CancellationToken);

        AssertConclusion(expected, result);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(null, false, false)]
    [InlineData(true, null, null)]
    public async Task A_nested_group_gives_the_same_result_as_a_flat_one(bool? enrolment, bool? evidence, bool? expected)
    {
        var plan = Bind(LoadChildCare(expression =>
        {
            var operands = expression["operands"]!.AsArray();
            var nested = operands[1]!.DeepClone();
            operands[1] = new JsonObject { ["kind"] = "And", ["operands"] = new JsonArray(nested) };
        }));

        var result = await plan.EvaluateAsync(Request(enrolment, evidence), TestContext.Current.CancellationToken);

        AssertConclusion(expected, result);
    }

    [Fact]
    public async Task An_indeterminate_result_names_every_missing_fact()
    {
        var plan = Bind(LoadChildCare());

        var result = await plan.EvaluateAsync(Request(null, null), TestContext.Current.CancellationToken);

        var indeterminate = Assert.IsType<IndeterminateResult>(result);
        Assert.Equal([SemanticId.Parse(EnrolmentFactId), SemanticId.Parse(EvidenceFactId)], indeterminate.MissingFacts);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(null, false)]
    public async Task A_missing_fact_that_cannot_change_the_conclusion_is_not_reported(bool? enrolment, bool? evidence)
    {
        var plan = Bind(LoadChildCare());

        var result = await plan.EvaluateAsync(Request(enrolment, evidence), TestContext.Current.CancellationToken);

        var determined = Assert.IsType<DeterminedResult>(result);
        Assert.Equal(2, determined.Findings.Length);
        Assert.DoesNotContain(determined.Trace!.Nodes, node => node.Status == TraceNodeStatus.Missing);
    }

    [Theory]
    [InlineData("this is not ( an expression", "false")]
    [InlineData("true", "true")]
    [InlineData("1", "false")]
    [InlineData("false", "false")]
    public async Task An_engine_failure_gives_a_failed_result_and_no_conclusion(string isTrue, string isFalse)
    {
        var plan = Bind(LoadChildCare(), _ => ExpressionJdm(isTrue, isFalse));

        var result = await plan.EvaluateAsync(Request(true, true), TestContext.Current.CancellationToken);

        var failed = Assert.IsType<FailedResult>(result);
        Assert.Equal("runtime.engine.failed", Assert.Single(failed.Diagnostics).Code);
        Assert.Equal(TraceNodeStatus.Failed, Assert.Single(failed.Trace!.Nodes).Status);
    }

    [Fact]
    public async Task Cancellation_during_a_zen_call_publishes_no_result()
    {
        var plan = Bind(LoadChildCare(), _ => SlowJdm);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var evaluation = plan.EvaluateAsync(Request(true, true), cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => evaluation);
    }

    [Fact]
    public async Task One_plan_gives_correct_results_to_many_concurrent_callers()
    {
        var plan = Bind(LoadChildCare());
        bool?[] values = [true, false, null];
        var cases = Enumerable.Range(0, 900).Select(index => (Enrolment: values[index % 3], Evidence: values[index / 3 % 3])).ToArray();

        var results = await Task.WhenAll(cases.Select(item => Task.Run(
            () => plan.EvaluateAsync(Request(item.Enrolment, item.Evidence), TestContext.Current.CancellationToken))));

        Assert.All(cases.Zip(results), item => AssertConclusion(
            item.First.Enrolment == false || item.First.Evidence == false ? false
                : item.First.Enrolment == true && item.First.Evidence == true ? true : null,
            item.Second));
    }

    [Fact]
    public void The_same_rule_always_compiles_to_the_same_document()
    {
        var rule = LoadChildCare().Package.AuthoredRevision.Definitions.OfType<RuleDefinition>().Single();

        var documents = Enumerable.Range(0, 3).Select(_ => RuleJdmCompiler.Compile(rule)).Distinct();

        Assert.Single(documents);
    }

    [Fact]
    public void The_plan_names_the_pinned_engine_version()
    {
        var plan = Bind(LoadChildCare());

        Assert.Equal("zen/2.1.9", plan.RulesEngineVersion);
    }

    [Fact]
    public void No_public_member_exposes_a_zen_type()
    {
        var members = typeof(RulesRuntime).Assembly.GetExportedTypes().SelectMany(type => type.GetMembers());

        Assert.DoesNotContain(members, member => member.ToString()!.Contains("GoRules", StringComparison.Ordinal));
    }

    private const string SlowJdm = """
        {"nodes":[{"id":"input","type":"inputNode","name":"input"},
          {"id":"rule","type":"functionNode","name":"rule","content":{"source":"export const handler = async () => { const start = Date.now(); while (Date.now() - start < 300) {} return { isTrue: true, isFalse: false }; }"}},
          {"id":"output","type":"outputNode","name":"output"}],
         "edges":[{"id":"a","type":"edge","sourceId":"input","targetId":"rule"},{"id":"b","type":"edge","sourceId":"rule","targetId":"output"}]}
        """;

    private static string ExpressionJdm(string isTrue, string isFalse) => $$"""
        {"nodes":[{"id":"input","type":"inputNode","name":"input"},
          {"id":"rule","type":"expressionNode","name":"rule","content":{"expressions":[{"id":"t","key":"isTrue","value":"{{isTrue}}"},{"id":"f","key":"isFalse","value":"{{isFalse}}"}]} },
          {"id":"output","type":"outputNode","name":"output"}],
         "edges":[{"id":"a","type":"edge","sourceId":"input","targetId":"rule"},{"id":"b","type":"edge","sourceId":"rule","targetId":"output"}]}
        """;

    private static void AssertConclusion(bool? expected, EvaluationResult result)
    {
        if (expected is { } value)
            Assert.Equal(new TruthFactValue(value), Assert.IsType<DeterminedResult>(result).Conclusion.Value);
        else
            Assert.IsType<IndeterminateResult>(result);
    }

    private static EvaluationRequest Request(bool? enrolment, bool? evidence)
    {
        var facts = ImmutableDictionary<SemanticId, FactValue>.Empty;
        if (enrolment is { } first) facts = facts.Add(SemanticId.Parse(EnrolmentFactId), new TruthFactValue(first));
        if (evidence is { } second) facts = facts.Add(SemanticId.Parse(EvidenceFactId), new TruthFactValue(second));
        return new EvaluationRequest("application-test", SemanticId.Parse(RuleId), facts, [], TraceLevel.Full, DisclosurePolicy.Public);
    }

    private static RuntimePlan Bind((FederationSnapshot Snapshot, LoadedContextPackage Package) source, Func<RuleDefinition, string>? compileRule = null)
    {
        var binding = RulesRuntime.Bind(
            source.Snapshot, [source.Package], FunctionCatalogue.Empty, RuntimeLimits.Default,
            JdmCompilers.Default with { Rule = compileRule ?? RuleJdmCompiler.Compile }, TestContext.Current.CancellationToken);
        Assert.Empty(binding.Diagnostics);
        return binding.Plan!;
    }

    private static (FederationSnapshot Snapshot, LoadedContextPackage Package) LoadChildCare(Action<JsonNode>? changeExpression = null)
    {
        var document = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "child-care-accs.context-package.v1.json")))!;
        changeExpression?.Invoke(document["definitions"]!.AsArray().Single(item => item!["kind"]!.GetValue<string>() == "Rule")!["expression"]!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document);
        var package = ContextPackageSystem.Load(bytes).Package!;
        var identity = new ContextPackageIdentity(package.AuthoredRevision.Id.ToString(), package.AuthoredRevision.ContextVersion);
        return (ContextPackageSystem.Resolve([bytes], identity).Snapshot!, package);
    }
}
