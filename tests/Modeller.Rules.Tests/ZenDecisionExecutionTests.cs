using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Modeller.Contexts;
using Modeller.Model;
using Xunit;

namespace Modeller.Rules.Tests;

/// <summary>Decision tables that run through GoRules Zen, on the native library of the current platform.</summary>
public sealed class ZenDecisionExecutionTests
{
    private static readonly SemanticId Decision = Id(0x10);
    private static readonly SemanticId Enrolment = Id(0x06);
    private static readonly SemanticId Evidence = Id(0x07);
    private static readonly SemanticId Eligible = Id(0x11);
    private static readonly SemanticId Ineligible = Id(0x12);

    [Theory]
    [InlineData(true, true, 0, "accs.eligibility-confirmed")]
    [InlineData(true, false, 2, "accs.supporting-evidence-not-confirmed")]
    [InlineData(false, true, 1, "accs.active-enrolment-not-confirmed")]
    [InlineData(false, false, 1, "accs.active-enrolment-not-confirmed")]
    [InlineData(false, null, 1, "accs.active-enrolment-not-confirmed")]
    public async Task Each_decided_combination_gives_the_reviewed_row(bool? enrolment, bool? evidence, int row, string findingCode)
    {
        var plan = Bind();

        var result = await plan.EvaluateAsync(Request(enrolment, evidence), TestContext.Current.CancellationToken);

        var determined = Assert.IsType<DeterminedResult>(result);
        var conclusion = row == 0 ? Eligible : Ineligible;
        Assert.Equal(new EvaluationConclusion(conclusion, new ClassificationFactValue(conclusion)), determined.Conclusion);
        var finding = Assert.Single(determined.Findings);
        Assert.Equal(("finding-0001", findingCode, FindingDisposition.Supporting, Decision), (finding.LocalId, finding.Code, finding.Disposition, finding.Rule));
        Assert.Equal(row == 1 ? [Enrolment] : [Enrolment, Evidence], finding.Facts);
        Assert.Equal(
            [
                new TraceNode("decision", Decision, TraceNodeStatus.Determined, null),
                new TraceNode($"decision/row/{row}", Id(0x13 + row), TraceNodeStatus.Determined, null),
                new TraceNode("decision/conclusion", conclusion, TraceNodeStatus.Determined, null)
            ],
            determined.Trace!.Nodes);
    }

    [Theory]
    [InlineData(true, null, "accs.supporting-evidence-required")]
    [InlineData(null, true, "accs.active-enrolment-required")]
    [InlineData(null, false, "evaluation.fact.missing")]
    [InlineData(null, null, "accs.active-enrolment-required", "accs.supporting-evidence-required")]
    public async Task A_missing_fact_that_can_change_the_row_is_reported(bool? enrolment, bool? evidence, params string[] findingCodes)
    {
        var plan = Bind();
        var missing = new[] { (Enrolment, enrolment), (Evidence, evidence) }.Where(item => item.Item2 is null).Select(item => item.Item1);

        var result = await plan.EvaluateAsync(Request(enrolment, evidence), TestContext.Current.CancellationToken);

        var indeterminate = Assert.IsType<IndeterminateResult>(result);
        Assert.Equal(missing, indeterminate.MissingFacts);
        Assert.Equal(missing, indeterminate.Findings.Select(finding => Assert.Single(finding.Facts)));
        Assert.Equal(findingCodes, indeterminate.Findings.Select(finding => finding.Code));
        Assert.Equal(["decision", "decision/information-required"], indeterminate.Trace!.Nodes.Select(node => node.Path));
        Assert.All(indeterminate.Trace.Nodes, node => Assert.Equal(TraceNodeStatus.Missing, node.Status));
    }

    [Theory]
    [InlineData(DisclosurePolicy.Public, "public-1")]
    [InlineData(DisclosurePolicy.Audit, "protected-1", "public-1")]
    public async Task Only_the_audit_policy_discloses_protected_evidence(DisclosurePolicy disclosure, params string[] expected)
    {
        var plan = Bind();
        var request = Request(true, true) with
        {
            Disclosure = disclosure,
            Evidence =
            [
                new EvidenceRecord("public-1", "Document", "case/1", null, [Evidence], EvidenceSensitivity.Public),
                new EvidenceRecord("protected-1", "Document", "case/2", null, [Evidence], EvidenceSensitivity.Protected)
            ]
        };

        var result = await plan.EvaluateAsync(request, TestContext.Current.CancellationToken);

        var determined = Assert.IsType<DeterminedResult>(result);
        Assert.Equal(expected, determined.Evidence.Select(item => item.Id));
        Assert.Equal(expected, Assert.Single(determined.Findings).EvidenceIds);
    }

    [Fact]
    public async Task Evidence_for_a_fact_that_the_row_does_not_use_is_not_reported()
    {
        var plan = Bind();
        var request = Request(false, true) with
        {
            Evidence = [new EvidenceRecord("public-1", "Document", "case/1", null, [Evidence], EvidenceSensitivity.Public)]
        };

        var result = await plan.EvaluateAsync(request, TestContext.Current.CancellationToken);

        Assert.Empty(Assert.IsType<DeterminedResult>(result).Evidence);
    }

    [Fact]
    public async Task Every_partial_input_of_a_three_fact_table_gives_the_row_that_all_its_completions_select()
    {
        var decision = ThreeFactTable();
        var target = new BoundDecision(decision, DecisionJdmCompiler.Compile(decision));
        var inputs = decision.InputFacts.Select(fact => fact.TargetId).ToArray();
        bool?[] values = [true, false, null];
        var cases = (from a in values from b in values from c in values select new[] { a, b, c }).ToArray();

        var results = await Task.WhenAll(cases.Select(item => target.EvaluateAsync(
            LoadChildCare().Snapshot, Request(decision.Id, inputs.Zip(item)), RuntimeLimits.Default, TestContext.Current.CancellationToken)));

        Assert.All(cases.Zip(results), item =>
        {
            var rows = Completions(item.First).Select(complete => decision.Table.Rows.Single(row => Matches(row, complete))).Distinct().ToArray();
            if (rows.Length == 1)
            {
                Assert.Equal(rows[0].Conclusion.TargetId, Assert.IsType<DeterminedResult>(item.Second).Conclusion.Id);
                return;
            }
            var used = rows.SelectMany(row => row.Conditions).Where(condition => condition.Expected is not null).Select(condition => condition.Fact.TargetId);
            var missing = inputs.Zip(item.First).Where(input => input.Second is null && used.Contains(input.First)).Select(input => input.First);
            Assert.Equal(missing, Assert.IsType<IndeterminateResult>(item.Second).MissingFacts);
        });
    }

    [Theory]
    [InlineData("'not-a-row'", "[]")]
    [InlineData("null", "[]")]
    [InlineData("null", "1")]
    [InlineData("this is not ( an expression", "[]")]
    public async Task An_engine_failure_gives_a_failed_result_and_no_classification(string matchedRow, string possible)
    {
        var plan = Bind(_ => ExpressionJdm(matchedRow, possible));

        var result = await plan.EvaluateAsync(Request(true, true), TestContext.Current.CancellationToken);

        var failed = Assert.IsType<FailedResult>(result);
        Assert.Equal("runtime.engine.failed", Assert.Single(failed.Diagnostics).Code);
        Assert.Equal(TraceNodeStatus.Failed, Assert.Single(failed.Trace!.Nodes).Status);
    }

    [Fact]
    public async Task Cancellation_during_a_zen_call_publishes_no_result()
    {
        var plan = Bind(_ => SlowJdm);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var evaluation = plan.EvaluateAsync(Request(true, true), cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => evaluation);
    }

    [Fact]
    public void Binding_rejects_a_table_larger_than_the_deterministic_limit()
    {
        var (snapshot, package) = LoadChildCare();

        var binding = RulesRuntime.Bind(
            snapshot, [package], FunctionCatalogue.Empty, new RuntimeLimits(5, 64, 100, 100), TestContext.Current.CancellationToken);

        Assert.Equal("runtime.binding.decision-size-exceeded", Assert.Single(binding.Diagnostics).Code);
        Assert.Null(binding.Plan);
    }

    [Fact]
    public void Each_compiled_row_has_the_semantic_id_of_its_modeller_row()
    {
        var decision = LoadChildCare().Package.AuthoredRevision.Definitions.OfType<DecisionDefinition>().Single();

        var document = JsonNode.Parse(DecisionJdmCompiler.Compile(decision))!;

        var tables = document["nodes"]!.AsArray().Where(node => node!["type"]!.GetValue<string>() == "decisionTableNode").ToArray();
        Assert.Equal(2, tables.Length);
        Assert.All(tables, table => Assert.Equal(
            decision.Table.Rows.Select(row => row.Id.ToString()),
            table!["content"]!["rules"]!.AsArray().Select(row => row!["_id"]!.GetValue<string>())));
    }

    private const string SlowJdm = """
        {"nodes":[{"id":"input","type":"inputNode","name":"input"},
          {"id":"rule","type":"functionNode","name":"rule","content":{"source":"export const handler = async () => { const start = Date.now(); while (Date.now() - start < 300) {} return { matched: null, possible: [] }; }"}},
          {"id":"output","type":"outputNode","name":"output"}],
         "edges":[{"id":"a","type":"edge","sourceId":"input","targetId":"rule"},{"id":"b","type":"edge","sourceId":"rule","targetId":"output"}]}
        """;

    private static string ExpressionJdm(string matchedRow, string possible) => $$"""
        {"nodes":[{"id":"input","type":"inputNode","name":"input"},
          {"id":"rule","type":"expressionNode","name":"rule","content":{"expressions":[{"id":"m","key":"matched.row","value":"{{matchedRow}}"},{"id":"p","key":"possible","value":"{{possible}}"}]} },
          {"id":"output","type":"outputNode","name":"output"}],
         "edges":[{"id":"a","type":"edge","sourceId":"input","targetId":"rule"},{"id":"b","type":"edge","sourceId":"rule","targetId":"output"}]}
        """;

    /// <summary>The rows are a; not a and b; not a, not b and c; not a, not b and not c.</summary>
    private static DecisionDefinition ThreeFactTable()
    {
        SemanticId[] facts = [Id(0xa1), Id(0xa2), Id(0xa3)];
        bool?[][] cells = [[true, null, null], [false, true, null], [false, false, true], [false, false, false]];
        var conclusions = cells.Select((_, index) =>
            new ConclusionDefinition(Id(0xb0 + index), new SemanticName($"Conclusion {index}"), new SemanticSlug($"conclusion-{index}"))).ToImmutableArray();
        var rows = cells.Select((row, index) => new DecisionRow(
            Id(0xc0 + index), new SemanticName($"Row {index}"), new SemanticSlug($"row-{index}"),
            [.. facts.Zip(row, (fact, expected) => new TruthDecisionCondition(new FactReference(fact), expected))],
            new ConclusionReference(conclusions[index].Id), $"test.row-{index}"));
        return new DecisionDefinition(
            Id(0xd0), new SemanticName("Three facts"), new SemanticSlug("three-facts"),
            [.. facts.Select(fact => new FactReference(fact))], conclusions, new DecisionTable(DecisionHitPolicy.Unique, [.. rows]));
    }

    private static bool Matches(DecisionRow row, bool[] complete) =>
        row.Conditions.Zip(complete).All(cell => cell.First.Expected is null || cell.First.Expected == cell.Second);

    private static IEnumerable<bool[]> Completions(bool?[] partial) =>
        Enumerable.Range(0, 1 << partial.Length)
            .Select(bits => partial.Select((_, index) => (bits & 1 << index) != 0).ToArray())
            .Where(complete => partial.Zip(complete).All(cell => cell.First is null || cell.First == cell.Second));

    private static SemanticId Id(int suffix) => SemanticId.Parse($"0191f6d4-4ea0-7000-8000-0000000000{suffix:x2}");

    private static EvaluationRequest Request(bool? enrolment, bool? evidence) =>
        Request(Decision, [(Enrolment, enrolment), (Evidence, evidence)]);

    private static EvaluationRequest Request(SemanticId target, IEnumerable<(SemanticId Id, bool? Value)> facts) =>
        new("application-test", target,
            facts.Where(fact => fact.Value is not null).ToImmutableDictionary(fact => fact.Id, fact => (FactValue)new TruthFactValue(fact.Value!.Value)),
            [], TraceLevel.Full, DisclosurePolicy.Public);

    private static RuntimePlan Bind(Func<DecisionDefinition, string>? compileDecision = null)
    {
        var (snapshot, package) = LoadChildCare();
        var binding = RulesRuntime.Bind(
            snapshot, [package], FunctionCatalogue.Empty, RuntimeLimits.Default,
            JdmCompilers.Default with { Decision = compileDecision ?? DecisionJdmCompiler.Compile }, TestContext.Current.CancellationToken);
        Assert.Empty(binding.Diagnostics);
        return binding.Plan!;
    }

    private static (FederationSnapshot Snapshot, LoadedContextPackage Package) LoadChildCare()
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "child-care-accs-decision-table.context-package.v1.json"));
        var package = ContextPackageSystem.Load(bytes).Package!;
        var identity = new ContextPackageIdentity(package.AuthoredRevision.Id.ToString(), package.AuthoredRevision.ContextVersion);
        return (ContextPackageSystem.Resolve([bytes], identity).Snapshot!, package);
    }
}
