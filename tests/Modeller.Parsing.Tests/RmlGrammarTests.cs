using Modeller.Parsing;
using Xunit;

namespace Modeller.Parsing.Tests;

public sealed class RmlGrammarTests
{
    [Theory]
    [InlineData("rml 1.0\n", 2, "entity", true)]
    [InlineData("rml 1.0\nentity Order\n  \nend\n", 3, "relationship", true)]
    [InlineData("rml 1.0\nentity Order\n  rel\nend\n", 3, "relationship", true)]
    [InlineData("rml 1.0\nentity Order\n  rel\nend\n", 3, "context", false)]
    [InlineData("rml 1.0\nrule Decide\n  \nend\n", 3, "finding", true)]
    [InlineData("rml 1.0\nbehaviour Place\n  transition Place\n    \n  end\nend\n", 4, "from", true)]
    public void Complete_returns_only_statements_allowed_in_the_cursor_block(string source, int line, string label, bool expected)
    {
        var column = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')[line - 1].Length + 1;
        var items = RmlGrammar.Complete([new("model.modeller", source)], "model.modeller", line, column, TestContext.Current.CancellationToken);

        Assert.Equal(expected, items.Any(item => item.Label == label));
    }

    [Fact]
    public void Complete_filters_compatible_references_and_supplies_valid_quoted_insertion()
    {
        var documents = new SourceDocument[]
        {
            new("entities.modeller", "entity Order\nentity Orderline\n"),
            new("rules.modeller", "rule Determine readiness\n"),
            new("behaviour.modeller", "behaviour Place order\n  requires \n"),
        };

        var items = RmlGrammar.Complete(documents, "behaviour.modeller", 2, 12, TestContext.Current.CancellationToken);

        var rule = Assert.Single(items);
        Assert.Equal("Determine readiness", rule.Label);
        Assert.Equal("Rule", rule.Kind);
        Assert.Equal("\"Determine readiness\"", rule.InsertText);
        Assert.DoesNotContain(items, item => item.Kind == "Entity");
    }

    [Fact]
    public void Complete_suggests_declared_bounded_contexts_after_import_from()
    {
        var documents = new SourceDocument[]
        {
            new("contexts.modeller", "context Child Care\nend\ncontext Centre Operations\n  import \"Active enrolment exists\"\n    from \n  end\nend\n"),
        };

        var items = RmlGrammar.Complete(documents, "contexts.modeller", 5, 10, TestContext.Current.CancellationToken);

        Assert.Contains(items, item => item.Kind == "Context" && item.Label == "Child Care");
        Assert.All(items, item => Assert.Equal("Context", item.Kind));
    }

    [Fact]
    public void Complete_uses_the_prefix_inside_an_open_quote_across_an_invalid_workspace()
    {
        var documents = new SourceDocument[]
        {
            new("rules.modeller", "rule Determine readiness\nrule Reject order\n"),
            new("behaviour.modeller", "behaviour Place order\n  requires \"Det"),
        };

        var items = RmlGrammar.Complete(documents, "behaviour.modeller", 2, 16, TestContext.Current.CancellationToken);

        var rule = Assert.Single(items);
        Assert.Equal("Determine readiness", rule.Label);
        Assert.Equal("Determine readiness", rule.InsertText);
        Assert.Equal(13, rule.ReplacementStartColumn);
    }

    [Theory]
    [InlineData("behaviour Work\n  for ", 2, "Entity")]
    [InlineData("behaviour Work\n  requires ", 2, "Rule")]
    [InlineData("behaviour Work\n  transition Move\n    lifecycle ", 3, "Lifecycle")]
    [InlineData("behaviour Work\n  transition Move\n    from ", 3, "LifecycleStage")]
    [InlineData("behaviour Work\n  transition Move\n    to ", 3, "LifecycleStage")]
    [InlineData("behaviour Work\n  transition Move\n    outcome ", 3, "Outcome")]
    [InlineData("entity Order\n  relationship Lines\n    target ", 3, "Entity")]
    [InlineData("rule Decide\n  input ", 2, "Fact")]
    [InlineData("rule Decide\n  finding ", 2, "Fact")]
    [InlineData("rule Decide\n  when All\n    fact ", 3, "Fact")]
    [InlineData("entity Widget\n  field Kind\n    type enumeration ", 3, "Enumeration")]
    [InlineData("entity Widget\n  field Kind\n    type entity ", 3, "Entity")]
    public void Complete_returns_only_the_compatible_reference_kind(string activeSource, int line, string expectedKind)
    {
        const string declarations = """
            entity Order
              lifecycle Order lifecycle
                stage Draft
              end
            end
            enumeration Status
              member Open
            end
            fact Payment confirmed
            rule Determine readiness
            behaviour Place
              outcome Placed
            end
            """;
        var column = activeSource.Split('\n')[line - 1].Length + 1;

        var items = RmlGrammar.Complete(
            [new("declarations.modeller", declarations), new("active.modeller", activeSource)],
            "active.modeller", line, column, TestContext.Current.CancellationToken);

        Assert.NotEmpty(items);
        Assert.All(items, item => Assert.Equal(expectedKind, item.Kind));
    }

    [Fact]
    public void Complete_observes_a_cancelled_request()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => RmlGrammar.Complete(
            [new("model.modeller", "rule Decide\nbehaviour Work\n  requires ")],
            "model.modeller", 3, 12, cancellation.Token));
    }

    [Fact]
    public void ParentAt_skips_blank_and_comment_lines_when_finding_the_enclosing_block()
    {
        const string source = "entity Order\n\n  # a comment about the next field\n  field Total\n";

        Assert.Equal("entity", RmlGrammar.ParentAt(source, 4));
    }

    [Fact]
    public void ParentAt_returns_null_outside_any_block()
    {
        Assert.Null(RmlGrammar.ParentAt("entity Order\nend\n", 3));
    }

    [Theory]
    [InlineData("behaviour Place order\n  outcome Order placed\n  end\n  ", "effect,event,for,outcome,requires,transition")]
    [InlineData("rule Ready\n  conclusion Ready\n  end\n  ", "conclusion,export,finding,input,when")]
    [InlineData("rule Ready\n  when all\n    fact \"Paid\"\n    ", "fact")]
    [InlineData("entity Order\n  field Total\n    ", "optional,stage,type")]
    [InlineData("entity Order\n  relationship Lines\n    cardinality ", "many,one")]
    [InlineData("fact Paid\n  type ", "date,number,text,truth")]
    [InlineData("rule Ready\n  when ", "all")]
    [InlineData("entity Order\n  field Total\n    type da", "date,datetime,datetimeoffset")]
    [InlineData("entity Order\n  field Total\n    type enum", "enumeration")]
    [InlineData("entity Order", "")]
    [InlineData("entity Order\n  field Notes\n    optional ", "")]
    public void Complete_at_the_end_of_the_source_suggests_only_what_is_valid_there(string source, string expectedLabels)
    {
        var items = CompleteAtEnd(source);

        Assert.Equal(expectedLabels, string.Join(',', items.Select(item => item.Label)));
    }

    [Fact]
    public void Complete_suggests_lifecycle_stages_after_the_lifecycle_line_of_a_transition()
    {
        const string source = "entity Order\n  lifecycle Order lifecycle\n    stage Draft\n    stage Placed\n  end\nend\n" +
            "behaviour Place order\n  transition Place\n    lifecycle \"Order lifecycle\"\n    from \"";

        var items = CompleteAtEnd(source);

        Assert.Equal(["Draft", "Placed"], items.Select(item => item.Label));
        Assert.All(items, item => Assert.Equal("LifecycleStage", item.Kind));
    }

    [Fact]
    public void Complete_replaces_only_the_value_when_it_suggests_a_type()
    {
        var item = Assert.Single(CompleteAtEnd("entity Order\n  field Total\n    type dec"));

        Assert.Equal("decimal(12,2)", item.InsertText);
        Assert.Equal("    type ".Length + 1, item.ReplacementStartColumn);
    }

    [Fact]
    public void Every_suggested_field_type_compiles()
    {
        var types = CompleteAtEnd("entity Order\n  field Total\n    type ").Select(item => item.InsertText)
            .Select(type => type is "enumeration" or "entity" ? $"{type} \"Status\"" : type).ToArray();

        Assert.Equal(15, types.Length);
        Assert.All(types, type => Assert.True(Compiles($"entity Order\n  field Total\n    type {type}\n  end\nend\n" +
            (type.StartsWith("entity", StringComparison.Ordinal) ? "entity Status\nend\n" : "enumeration Status\n  member Paid\n    value 1\n  end\nend\n")), type));
    }

    [Fact]
    public void Every_suggested_fact_type_and_cardinality_compiles()
    {
        var facts = CompleteAtEnd("fact Paid\n  type ").Select(item => $"fact Paid\n  type {item.InsertText}\nend\n");
        var relationships = CompleteAtEnd("entity Order\n  relationship Lines\n    cardinality ")
            .Select(item => $"entity Order\n  relationship Lines\n    target \"Order\"\n    cardinality {item.InsertText}\n  end\nend\n");

        Assert.All(facts.Concat(relationships), source => Assert.True(Compiles(source), source));
    }

    [Fact]
    public void ParentAt_agrees_with_the_grammar_for_every_statement_in_the_repository_samples()
    {
        var samples = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples"));
        var files = Directory.EnumerateDirectories(samples)
            .SelectMany(sample => Directory.EnumerateFiles(Path.Combine(sample, "model"), "*.modeller", SearchOption.AllDirectories)).ToArray();

        var disagreements = files.SelectMany(file =>
        {
            var source = File.ReadAllText(file);
            return source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
                .Select((line, index) => (Text: line.Trim(), Line: index + 1))
                .Where(item => item.Text.Length > 0 && item.Text != "end" && !item.Text.StartsWith('#'))
                .Where(item => !RmlGrammar.IsAllowedStatement(item.Text.Split(' ')[0], RmlGrammar.ParentAt(source, item.Line)))
                .Select(item => $"{Path.GetFileName(file)}:{item.Line} {item.Text}");
        });

        Assert.NotEmpty(files);
        Assert.Empty(disagreements);
    }

    [Fact]
    public void ParentAt_recovers_when_an_earlier_block_has_no_end()
    {
        const string source = "entity Order\n  field Total\n    type text\nbehaviour Place order\n  ";

        Assert.Equal("behaviour", RmlGrammar.ParentAt(source, 5));
    }

    private static RmlCompletionCandidate[] CompleteAtEnd(string source)
    {
        var lines = source.Split('\n');
        return [.. RmlGrammar.Complete([new("model.modeller", source)], "model.modeller", lines.Length, lines[^1].Length + 1, TestContext.Current.CancellationToken)];
    }

    private static bool Compiles(string definitions) => RmlCompiler.Compile(
        [new("model.modeller", $"rml 1.0\ncontext Ordering\n  version 1.0.0\nend\n{definitions}")],
        ParseOptions.EditorLanguage1, TestContext.Current.CancellationToken).IsSuccess;
}
