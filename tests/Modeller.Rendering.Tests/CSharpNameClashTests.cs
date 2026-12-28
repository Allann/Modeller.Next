using System.Collections.Immutable;
using Modeller.Generation;
using Xunit;

namespace Modeller.Rendering.Tests;

public sealed class CSharpNameClashTests
{
    [Fact]
    public async Task Two_definitions_that_become_the_same_type_are_reported_and_nothing_is_rendered()
    {
        var result = await RenderAsync(
            ("entity:community-membership", "Entities/CommunityMembership.cs", "namespace Sample;\n\npublic sealed record CommunityMembership(Guid Id);\n"),
            ("rule:determine-community-membership", "Rules/DetermineCommunityMembership.cs", "namespace Sample;\n\npublic static class CommunityMembership\n{\n}\n"));

        Assert.Empty(result.Artifacts);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("rendering.csharp.type-name-clash", diagnostic.Code);
        Assert.Equal("The C# type 'Sample.CommunityMembership' is generated more than once, by 'entity:community-membership' and " +
            "'rule:determine-community-membership'. Rename one of the definitions, or change the template pack.", diagnostic.Message);
    }

    [Fact]
    public async Task A_method_that_hides_the_type_of_its_guard_rule_is_reported()
    {
        var result = await RenderAsync(("behaviour:manage-member", "ManageMember.cs", """
            namespace Sample;

            public static class ManageMember
            {
                public static MemberStage MemberActivation(MemberStage current, MemberActivationFacts facts) =>
                    current == MemberStage.Pending && MemberActivation.Determine(facts) ? MemberStage.Active : current;
            }
            """));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("rendering.csharp.method-name-clash", diagnostic.Code);
        Assert.Contains("'MemberActivation' in 'behaviour:manage-member' has the same name as a type that the class uses", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_method_with_the_name_of_its_class_is_reported()
    {
        var result = await RenderAsync(("behaviour:place-order", "PlaceOrder.cs",
            "namespace Sample;\n\npublic static class PlaceOrder\n{\n    public static OrderStage PlaceOrder(OrderStage current) => current;\n}\n"));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("rendering.csharp.method-name-clash", diagnostic.Code);
        Assert.Contains("has the same name as its class", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a different namespace", "namespace Sample.Rules;\npublic static class Order { }\n")]
    [InlineData("a nested type", "namespace Sample;\npublic static class Other\n{\n    public sealed record Order(int Id);\n}\n")]
    [InlineData("a generic type", "namespace Sample;\npublic sealed record Order<T>(T Id);\n")]
    [InlineData("a partial type", "namespace Sample;\npublic partial class Order { }\n")]
    [InlineData("a file-local type", "namespace Sample;\nfile sealed class Order { }\n")]
    [InlineData("a comment", "namespace Sample;\n/*\npublic class Order { }\n*/\n// class Order\n")]
    [InlineData("a constructor", "namespace Sample;\npublic sealed class Other\n{\n    public Other(int id) { }\n}\n")]
    [InlineData("a string", "namespace Sample;\npublic sealed class Other\n{\n    public string Name() => \"Name.Of { \" + Text;\n}\n")]
    public async Task Valid_csharp_is_not_reported(string reason, string content)
    {
        var result = await RenderAsync(
            ("entity:order", "Order.cs", "namespace Sample;\npublic partial record Order(int Id);\n".Replace("partial", reason == "a partial type" ? "partial" : "sealed", StringComparison.Ordinal)),
            ("other:order", "Other.cs", content));

        Assert.Empty(result.Diagnostics);
        Assert.Equal(2, result.Artifacts.Length);
    }

    [Fact]
    public async Task Other_languages_are_not_checked()
    {
        const string content = "namespace Sample;\nclass Order { }\n";

        var result = await RenderAsync(("entity:order", "a.py", content), ("rule:order", "b.py", content));

        Assert.True(result.IsSuccess);
    }

    private static ValueTask<RenderingResult> RenderAsync(params (string Id, string Path, string Content)[] files)
    {
        var artifacts = files.Select((file, index) => new ProposedArtifact(index, file.Id, file.Path,
            new ArtifactOwnership("test", "test", "1.0.0", file.Id), [], "sha256:template", "sha256:input")).ToImmutableArray();
        return TemplateRenderer.RenderAsync(new RenderingRequest(new GenerationPlan("1.0", "generated", artifacts, "sha256:plan")),
            new FixedContentAdapter(files.ToDictionary(file => file.Id, file => file.Content)), TestContext.Current.CancellationToken);
    }

    private sealed class FixedContentAdapter(IReadOnlyDictionary<string, string> contents) : IRendererAdapter
    {
        public string RendererId => "fixed";
        public string ContractVersion => "1.0";

        public ValueTask<AdapterRenderResult> RenderAsync(ArtifactRenderingContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new AdapterRenderResult(contents[context.Artifact.ArtifactId], []));
    }
}
