using Modeller.Parsing;
using Xunit;

namespace Modeller.Parsing.Tests;

/// <summary>A hint asks a question about a valid model. It must be certain, and the author must be able to turn it off.</summary>
public sealed class ModellingHintsTests
{
    private const string Header = "rml 1.0\ncontext Library\n  version 1.0.0\nend\n";

    private const string Loan = """
        entity Loan
          lifecycle Loan lifecycle
            stage Requested
            stage Active
            stage Returned
          end
        end

        """;

    private const string Lend = """
        behaviour Lend copy
          for "Loan"
          outcome Lent
          end
          transition Lend
            lifecycle "Loan lifecycle"
            from "Requested"
            to "Active"
            outcome "Lent"
          end
        end

        """;

    private const string Return = """
        behaviour Return copy
          for "Loan"
          outcome Accepted
          end
          transition Return
            lifecycle "Loan lifecycle"
            from "Active"
            to "Returned"
            outcome "Accepted"
          end
        end

        """;

    private const string Fact = "fact Member is active\n  type truth\nend\n";

    private const string Rule = """
        rule Can borrow
          input "Member is active"
          when all
            fact "Member is active"
          end
          conclusion Allowed
          end
          finding "Member is active" true library.member-active
        end

        """;

    [Fact]
    public void A_stage_that_no_behaviour_reaches_causes_a_hint_at_the_stage()
    {
        var hint = Assert.Single(Hints(Header + Loan + Lend));

        Assert.Equal(ModellingHints.StageUnreached, hint.Code);
        Assert.Equal(9, hint.Location.Line);
        Assert.Contains("'Loan' to 'Returned'", hint.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Stages_that_behaviours_reach_cause_no_hint_and_the_first_stage_needs_no_behaviour() =>
        Assert.Empty(Hints(Header + Loan + Lend + Return));

    [Fact]
    public void A_lifecycle_without_transitions_causes_one_hint_at_the_lifecycle()
    {
        var hint = Assert.Single(Hints(Header + Loan));

        Assert.Equal(ModellingHints.StageUnreached, hint.Code);
        Assert.Equal(6, hint.Location.Line);
        Assert.Contains("'Loan' has 3 stages", hint.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_lifecycle_with_one_stage_causes_no_hint() =>
        Assert.Empty(Hints(Header + "entity Member\n  lifecycle Member lifecycle\n    stage Active\n  end\nend\n"));

    [Fact]
    public void A_fact_that_no_rule_uses_causes_a_hint_at_the_fact()
    {
        var hint = Assert.Single(Hints(Header + Fact));

        Assert.Equal(ModellingHints.FactUnused, hint.Code);
        Assert.Equal(5, hint.Location.Line);
        Assert.Contains("'Member is active'", hint.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fact_that_a_rule_uses_causes_no_hint() => Assert.Empty(Hints(Header + Fact + Rule));

    [Fact]
    public void An_exported_fact_causes_no_hint_because_a_different_workspace_can_use_it() =>
        Assert.Empty(Hints(Header + "fact Member is active\n  type truth\n  export\nend\n"));

    [Theory]
    [InlineData("# @hint-off hint.fact.unused\n")]
    [InlineData("# @hint-off hint.fact.unused A later rule will use it.\n# The desk checks this.\n")]
    public void A_comment_above_the_statement_turns_the_hint_off(string comment) =>
        Assert.Empty(Hints(Header + comment + Fact));

    [Fact]
    public void A_comment_above_one_statement_does_not_turn_off_the_hint_for_a_different_statement()
    {
        var hint = Assert.Single(Hints(Header + "# @hint-off hint.fact.unused\n" + Fact + "fact Copy is available\n  type truth\nend\n"));

        Assert.Contains("'Copy is available'", hint.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_comment_above_the_rml_line_turns_off_only_that_hint_for_the_document()
    {
        var hint = Assert.Single(Hints("# @hint-off hint.fact.unused\n" + Header + Loan + Fact));

        Assert.Equal(ModellingHints.StageUnreached, hint.Code);
    }

    [Fact]
    public void Hints_are_in_document_order() =>
        Assert.Equal([5, 10], Hints(Header + Fact + "\n" + Loan).Select(hint => hint.Location.Line));

    [Fact]
    public void A_document_that_is_not_RML_causes_no_hint() =>
        Assert.Empty(ModellingHints.Find([], [], [new("model/library.saf", "saf 1.0\n")]));

    private static IReadOnlyList<ModellingHint> Hints(string model)
    {
        SourceDocument[] documents = [new("model/library.modeller", model)];
        var parsed = DefinitionParser.Parse(documents, ParseOptions.EditorLanguage1, TestContext.Current.CancellationToken);
        Assert.True(parsed.IsSuccess, string.Join('\n', parsed.Diagnostics.Select(item => $"{item.Location?.Line}: {item.Message}")));
        return ModellingHints.Find([parsed.Package!], parsed.Provenance, documents);
    }
}
