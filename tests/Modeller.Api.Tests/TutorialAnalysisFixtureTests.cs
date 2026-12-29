using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Modeller.Api.Contracts;
using Xunit;

namespace Modeller.Api.Tests;

/// <summary>The checks of the playground tutorial read the analysis of the API. This test keeps a record of the
/// real analysis for each step of the guide, and the Studio tests run the checks on that record. To write a new
/// record after an intended change, set MODELLER_UPDATE_FIXTURES to 1 and run this test.</summary>
public sealed partial class TutorialAnalysisFixtureTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly string RepositoryRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
    private static readonly string RecordPath = Path.Combine(RepositoryRoot, "apps/studio/tests/fixtures/tutorial-analysis.json");

    [Fact]
    public async Task The_record_for_the_Studio_tests_agrees_with_the_analysis_of_each_guide_step()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        var steps = new List<string>();
        foreach (var page in Directory.EnumerateFiles(Path.Combine(RepositoryRoot, "docs/guides/learn-to-model"), "?-*.mdx").Order(StringComparer.Ordinal))
            steps.Add(await AnalyzeStep(client, page, cancellationToken));
        var actual = $"[\n{string.Join(",\n", steps)}\n]\n";

        if (Environment.GetEnvironmentVariable("MODELLER_UPDATE_FIXTURES") == "1")
            await File.WriteAllTextAsync(RecordPath, actual, cancellationToken);

        Assert.Equal(7, steps.Count);
        Assert.Equal((await File.ReadAllTextAsync(RecordPath, cancellationToken)).ReplaceLineEndings("\n"), actual);
    }

    private static async Task<string> AnalyzeStep(HttpClient client, string page, CancellationToken cancellationToken)
    {
        var model = FullModel().Match((await File.ReadAllTextAsync(page, cancellationToken)).ReplaceLineEndings("\n"));
        var request = new WorkspaceAnalyzeRequest([new(model.Groups["path"].Value, model.Groups["rml"].Value)],
            new EphemeralIdentityDto(), new ConfigurationDto("1.0", "generated"), null);

        using var response = await client.PostAsJsonAsync("/v1/workspace/analyze", request, ApiJson.Options, cancellationToken);
        var body = (await response.Content.ReadFromJsonAsync<WorkspaceAnalyzeResponse>(ApiJson.Options, cancellationToken))!;
        Assert.Empty(body.Diagnostics);

        // The identities are different for each analysis, so the line of the definition takes their place.
        var lines = body.Outline.ToDictionary(item => item.Id, item => $"line-{item.Location.Line}");
        var outline = body.Outline.OrderBy(item => item.Location.Line).Select(item => JsonSerializer.Serialize(
            new { id = lines[item.Id], kind = item.Kind, name = item.Name, ownerId = item.OwnerId is null ? null : lines[item.OwnerId], location = item.Location }, ApiJson.Options));
        var hints = JsonSerializer.Serialize(body.Hints.Select(hint => new { code = hint.Code, message = hint.Message, location = hint.Location }), Readable);
        return $"  {{ \"outline\": [\n    {string.Join(",\n    ", outline)}\n  ], \"hints\": {hints} }}";
    }

    private static readonly JsonSerializerOptions Readable = new(ApiJson.Options) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex("^```text title=\"(?<path>model/[^\"]+)\"\\n(?<rml>.*?)^```$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex FullModel();
}
