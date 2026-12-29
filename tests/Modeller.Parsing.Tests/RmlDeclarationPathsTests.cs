using Modeller.Parsing;
using Xunit;

namespace Modeller.Parsing.Tests;

public sealed class RmlDeclarationPathsTests
{
    [Fact]
    public void DeclarationPaths_names_nested_declarations_with_their_parents_in_source_order()
    {
        const string source = """
            rml 1.0
            # entity Comment
            entity Order
              lifecycle Order lifecycle
                stage Draft
              end
              # @id=019fc751-bdf3-790d-922e-0e7707f66bab
              field Total amount
                type money
              end
            end
            fact Payment is confirmed
            """;

        var paths = RmlCompiler.DeclarationPaths(source);

        Assert.Equal(
            ["entity Order", "entity Order / lifecycle Order lifecycle", "entity Order / lifecycle Order lifecycle / stage Draft", "entity Order / field Total amount", "fact Payment is confirmed"],
            paths);
    }

    [Theory]
    [InlineData("ordering")]
    [InlineData("child-care")]
    [InlineData("everyservice")]
    public async Task DeclarationPaths_has_one_name_for_each_identity_in_the_samples(string sample)
    {
        var model = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples", sample, "model"));

        foreach (var file in Directory.EnumerateFiles(model, "*.modeller", SearchOption.AllDirectories))
        {
            var source = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            var identities = RmlCompiler.HarvestIdentities(RmlCompiler.EnsureIdentities(source, TestContext.Current.CancellationToken).Updated);

            Assert.Equal(identities.Length, RmlCompiler.DeclarationPaths(source).Length);
        }
    }
}
