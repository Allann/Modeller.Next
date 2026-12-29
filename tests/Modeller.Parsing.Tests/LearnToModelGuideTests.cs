using System.Buffers.Text;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Modeller.Parsing.Tests;

/// <summary>Reads the "Learn to model" pages, so that the guide and the compiler must agree.</summary>
public sealed partial class LearnToModelGuideTests
{
    private static readonly string GuideRoot =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs/guides/learn-to-model"));

    public static TheoryData<string> StepPages =>
        [.. Directory.EnumerateFiles(GuideRoot, "*.mdx").Select(path => Path.GetFileName(path)).Where(name => char.IsAsciiDigit(name[0])).Order()];

    [Fact]
    public void The_guide_has_seven_steps() => Assert.Equal(7, StepPages.Count);

    [Theory]
    [MemberData(nameof(StepPages))]
    public async Task The_model_at_the_end_of_each_step_compiles(string page)
    {
        var model = Model(await ReadPage(page));

        var result = RmlCompiler.Compile([new(model.Path, model.Content)], ParseOptions.EditorLanguage1, TestContext.Current.CancellationToken);

        Assert.Empty(result.Diagnostics);
        Assert.True(result.IsSuccess);
    }

    [Theory]
    [MemberData(nameof(StepPages))]
    public async Task Only_step_two_causes_a_hint_because_its_stages_wait_for_step_three(string page)
    {
        var model = Model(await ReadPage(page));
        SourceDocument[] documents = [new(model.Path, model.Content)];

        var parsed = DefinitionParser.Parse(documents, ParseOptions.EditorLanguage1, TestContext.Current.CancellationToken);
        var hints = ModellingHints.Find([parsed.Package!], parsed.Provenance, documents);

        Assert.Equal(page.StartsWith('2') ? [ModellingHints.StageUnreached] : [], hints.Select(hint => hint.Code));
    }

    [Theory]
    [MemberData(nameof(StepPages))]
    public async Task The_playground_link_opens_the_model_that_the_page_shows(string page)
    {
        var text = await ReadPage(page);

        var document = Assert.Single(SharedDocuments(Assert.Single(PlaygroundLink().Matches(text))));

        Assert.Equal(Model(text), document);
    }

    [Fact]
    public async Task Step_seven_starts_with_an_empty_model_that_the_sample_answer_continues()
    {
        var text = await ReadPage("7-your-own-model.mdx");

        var (path, content) = Assert.Single(SharedDocuments(Assert.Single(EmptyModelLink().Matches(text))));

        var answer = Model(text);
        Assert.Equal(answer.Path, path);
        Assert.StartsWith(content, answer.Content, StringComparison.Ordinal);
        Assert.True(RmlCompiler.Compile([new(path, content)], ParseOptions.EditorLanguage1, TestContext.Current.CancellationToken).IsSuccess);
    }

    [Theory]
    [MemberData(nameof(StepPages))]
    public async Task Each_example_is_part_of_the_model_unless_it_shows_a_mistake(string page)
    {
        var text = await ReadPage(page);
        var model = WithoutIndentation(Model(text).Content);

        var examples = Example().Matches(text).Select(match => WithoutIndentation(match.Groups["rml"].Value));

        Assert.All(examples, example => Assert.Contains(example, model, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(StepPages))]
    public async Task Each_step_shows_one_common_mistake_and_its_correction(string page)
    {
        var text = await ReadPage(page);

        Assert.Single(CommonMistake().Matches(text));
        Assert.Contains("**Correction:**", text, StringComparison.Ordinal);
    }

    private static async Task<string> ReadPage(string page) =>
        (await File.ReadAllTextAsync(Path.Combine(GuideRoot, page), TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");

    private static (string Path, string Content) Model(string page)
    {
        var match = Assert.Single(FullModel().Matches(page));
        return (match.Groups["path"].Value, match.Groups["rml"].Value);
    }

    /// <summary>Decodes a playground share link: the base64url form of a compressed JSON envelope.</summary>
    private static IEnumerable<(string Path, string Content)> SharedDocuments(Match link)
    {
        using var compressed = new MemoryStream(Base64Url.DecodeFromChars(link.Groups["envelope"].Value));
        using var json = new GZipStream(compressed, CompressionMode.Decompress);
        using var envelope = JsonDocument.Parse(json);
        return [.. envelope.RootElement.GetProperty("documents").EnumerateArray()
            .Select(item => (item.GetProperty("path").GetString()!, item.GetProperty("content").GetString()!))];
    }

    private static string WithoutIndentation(string rml) =>
        string.Join('\n', rml.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) + "\n";

    [GeneratedRegex("^```text title=\"(?<path>model/[^\"]+)\"\\n(?<rml>.*?)^```$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex FullModel();

    [GeneratedRegex("^```text\\n(?<rml>.*?)^```$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Example();

    [GeneratedRegex("^```text title=\"Common mistake\"$", RegexOptions.Multiline)]
    private static partial Regex CommonMistake();

    [GeneratedRegex("\\[Open this model in the playground\\]\\(https://modeller\\.website/playground#s=(?<envelope>[A-Za-z0-9_-]+)\\)")]
    private static partial Regex PlaygroundLink();

    [GeneratedRegex("\\[Start with an empty model in the playground\\]\\(https://modeller\\.website/playground#s=(?<envelope>[A-Za-z0-9_-]+)\\)")]
    private static partial Regex EmptyModelLink();
}
