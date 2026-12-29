using System.Text.RegularExpressions;
using Xunit;

namespace Modeller.Parsing.Tests;

public sealed partial class RmlKeywordHelpTests
{
    private static readonly string[] Parents =
        ["", "context", "import", "entity", "lifecycle", "field", "relationship", "enumeration", "member", "fact", "rule", "when", "behaviour", "transition"];

    private static readonly string BlockPages =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs/reference/rml-blocks"));

    /// <summary>A correct block around each kind of nested statement. {0} is the place of the statement.</summary>
    private static readonly Dictionary<string, string> Surroundings = new(StringComparer.Ordinal)
    {
        [""] = "{0}",
        ["context"] = "context Sample\n{0}\nend",
        ["import"] = "context Sample\nimport \"Fact\"\n{0}\nend\nend",
        ["entity"] = "entity Sample\n{0}\nend",
        ["lifecycle"] = "entity Sample\nlifecycle Steps\n{0}\nend\nend",
        ["field"] = "entity Sample\nfield Name\n{0}\nend\nend",
        ["relationship"] = "entity Sample\nlifecycle Steps\nstage Requested\nend\nrelationship Name\n{0}\nend\nend",
        ["enumeration"] = "enumeration Sample\n{0}\nend",
        ["member"] = "enumeration Sample\nmember One\n{0}\nend\nend",
        ["fact"] = "fact Sample\n{0}\nend",
        ["rule"] = "rule Sample\n{0}\nend",
        ["when"] = "rule Sample\nwhen all\n{0}\nend\nend",
        ["behaviour"] = "behaviour Sample\n{0}\nend",
        ["transition"] = "behaviour Sample\ntransition Move\n{0}\nend\nend",
    };

    public static TheoryData<string, string> Statements =>
        [.. Parents.SelectMany(parent => RmlGrammar.AllowedStatements(parent).Select(keyword => (parent, keyword)))];

    public static TheoryData<string, string> Blocks =>
        [.. Statements.Select(row => row.Data).Where(item => RmlGrammar.OpensBlock(item.Item2, item.Item1))];

    [Theory]
    [MemberData(nameof(Statements))]
    public void Every_statement_has_help_with_a_correct_example(string parent, string keyword)
    {
        var help = RmlKeywordCatalog.Find(parent, keyword);

        Assert.NotNull(help);
        Assert.StartsWith(keyword, help.Example, StringComparison.Ordinal);
        Assert.Empty(Mistakes(parent, keyword, help.Example));
    }

    [Theory]
    [MemberData(nameof(Blocks))]
    public void Every_block_has_a_snippet_that_inserts_a_complete_block(string parent, string keyword)
    {
        var snippet = RmlKeywordCatalog.Find(parent, keyword)!.Snippet;

        Assert.NotNull(snippet);
        Assert.EndsWith("\nend", snippet, StringComparison.Ordinal);
        Assert.Empty(Mistakes(parent, keyword, Placeholder().Replace(snippet, "$1")));
    }

    [Theory]
    [MemberData(nameof(Blocks))]
    public async Task The_reference_page_of_a_block_uses_the_same_words(string parent, string keyword)
    {
        var help = RmlKeywordCatalog.Find(parent, keyword)!;

        var page = await File.ReadAllTextAsync(Path.Combine(BlockPages, $"{keyword}.mdx"), TestContext.Current.CancellationToken);

        Assert.Equal(keyword, help.Page);
        Assert.Contains($"\ndescription: {help.Purpose}\n", page.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains(help.UseWhen!, page, StringComparison.Ordinal);
        Assert.Contains(help.AvoidWhen!, page, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Statements))]
    public void Every_link_opens_an_existing_reference_page(string parent, string keyword)
    {
        var page = RmlKeywordCatalog.Find(parent, keyword)!.Page;

        Assert.True(File.Exists(Path.Combine(BlockPages, $"{(page.Length == 0 ? "index" : page)}.mdx")), page);
    }

    [Theory]
    [InlineData(1, 1, "Describe a thing that the business tracks one by one.")]
    [InlineData(1, 7, "Describe a thing that the business tracks one by one.")]
    [InlineData(2, 4, "Describe one thing that you must know about an entity.")]
    [InlineData(3, 6, "Say what kind of value the field contains.")]
    [InlineData(4, 3, "Close the block that is open.")]
    public void At_explains_the_keyword_under_the_cursor(int line, int column, string purpose)
    {
        var hover = RmlKeywordCatalog.At("entity Order\r\n  field Total\r\n    type text\r\n  end\r\nend\r\n", line, column);

        Assert.Equal(purpose, hover!.Help.Purpose);
    }

    [Theory]
    [InlineData(1, 9)]
    [InlineData(2, 1)]
    [InlineData(3, 4)]
    [InlineData(9, 1)]
    public void At_returns_nothing_when_the_cursor_is_not_on_a_keyword(int line, int column) =>
        Assert.Null(RmlKeywordCatalog.At("entity Order\n  field Total\n  colour red\nend\n", line, column));

    [Fact]
    public void At_explains_a_word_by_its_parent_block()
    {
        const string source = "behaviour Approve\n  outcome Approved\n  end\n  transition Move\n    outcome \"Approved\"\n";

        Assert.Contains("one way that the behaviour can end", RmlKeywordCatalog.At(source, 2, 3)!.Help.Purpose, StringComparison.Ordinal);
        Assert.Contains("causes this move", RmlKeywordCatalog.At(source, 5, 5)!.Help.Purpose, StringComparison.Ordinal);
    }

    [Fact]
    public void Completion_shows_the_purpose_and_inserts_a_block()
    {
        var item = Complete("entity Order\n  fie", 2, 6);

        Assert.Equal(RmlKeywordCatalog.Find("entity", "field")!.Purpose, item.Detail);
        Assert.Contains("Use it for information that the business writes down", item.Documentation, StringComparison.Ordinal);
        Assert.StartsWith("field ${1:Name}", item.Snippet, StringComparison.Ordinal);
        Assert.Equal("field", item.InsertText);
    }

    [Fact]
    public void Completion_does_not_insert_a_second_block_before_existing_text() =>
        Assert.Null(Complete("entity Order\n  fie Total\n", 2, 6).Snippet);

    [Fact]
    public void Markdown_contains_the_advice_the_example_and_the_link()
    {
        var help = RmlKeywordCatalog.Find("", "entity")!;

        var markdown = help.ToMarkdown();

        Assert.Contains(help.UseWhen!, markdown, StringComparison.Ordinal);
        Assert.Contains(help.AvoidWhen!, markdown, StringComparison.Ordinal);
        Assert.Contains(help.Example, markdown, StringComparison.Ordinal);
        Assert.EndsWith("(https://modeller.wiki/docs/reference/rml-blocks/entity)", markdown, StringComparison.Ordinal);
    }

    private static RmlCompletionCandidate Complete(string source, int line, int column) =>
        Assert.Single(RmlGrammar.Complete([new("model.modeller", source)], "model.modeller", line, column, TestContext.Current.CancellationToken));

    /// <summary>The mistakes in the statement itself. The surrounding block is incomplete, and the names do not exist.</summary>
    private static string[] Mistakes(string parent, string keyword, string statement)
    {
        var header = keyword is "rml" ? "context Test\n  version 1.0.0\nend\n" : "rml 1.0\ncontext Test\n  version 1.0.0\nend\n";
        var source = header + Surroundings[parent].Replace("{0}", statement, StringComparison.Ordinal) + "\n";
        return [.. RmlCompiler.CompileWorkspace([new("model.modeller", source)], ParseOptions.EditorLanguage1, TestContext.Current.CancellationToken).Diagnostics
            .Where(item => !item.Code.EndsWith("unresolved", StringComparison.Ordinal))
            .Where(item => item.Code != "rml.statement.required" || item.Message.StartsWith($"'{keyword}' requires", StringComparison.Ordinal))
            .Select(item => $"{item.Code}: {item.Message}")];
    }

    [GeneratedRegex(@"\$\{\d+:([^}]*)\}")]
    private static partial Regex Placeholder();
}
