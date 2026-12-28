using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Modeller.Conformance.Python.Tests;

/// <summary>
/// Generates each C# template pack of each sample workspace and expects source without syntax errors.
/// The EveryService sample has behaviours with no transitions and transitions with no guard.
/// </summary>
public sealed class GeneratedCSharpSyntaxTests
{
    public static TheoryData<string, string> CSharpPacks()
    {
        var samples = Path.Combine(GeneratedSourceTreeHarness.RepositoryRoot(), "samples");
        var packs = new TheoryData<string, string>();
        foreach (var sample in Directory.EnumerateDirectories(samples).Order(StringComparer.Ordinal))
        {
            var templates = Path.Combine(sample, "templates", "csharp");
            if (!Directory.Exists(templates)) continue;
            foreach (var pack in Directory.EnumerateDirectories(templates).Order(StringComparer.Ordinal))
                packs.Add($"samples/{Path.GetFileName(sample)}", $"templates/csharp/{Path.GetFileName(pack)}");
        }
        return packs;
    }

    [Theory]
    [MemberData(nameof(CSharpPacks))]
    public async Task Generated_csharp_has_no_syntax_errors(string sample, string pack)
    {
        var generated = await GeneratedSourceTreeHarness.GenerateAsync(
            pack, "Sample", new Dictionary<string, string> { ["namespace"] = "Sample", ["targetFramework"] = "net10.0" },
            sample, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(generated.Success, string.Join(", ", generated.Diagnostics));

        var sources = generated.Files.Where(file => file.Key.EndsWith(".cs", StringComparison.Ordinal)).ToArray();
        var errors = sources.SelectMany(file => CSharpSyntaxTree.ParseText(
            file.Value, path: file.Key, cancellationToken: TestContext.Current.CancellationToken)
            .GetDiagnostics(TestContext.Current.CancellationToken));

        Assert.NotEmpty(sources);
        Assert.Empty(errors);
    }
}
