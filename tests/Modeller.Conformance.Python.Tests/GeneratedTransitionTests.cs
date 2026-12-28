using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Modeller.Conformance.Python.Tests;

/// <summary>
/// Compiles the generated EveryService domain project. An active member has three transitions with the
/// same source stage and the same guard, so only the caller can select one of them.
/// </summary>
public sealed class GeneratedTransitionTests
{
    [Theory]
    [InlineData("SuspendMember", "MemberSuspended")]
    [InlineData("DeactivateMember", "MemberDeactivated")]
    [InlineData("BanMember", "MemberBanned")]
    public async Task Each_transition_from_a_shared_source_stage_reaches_its_target(string transition, string target)
    {
        var assembly = await CompileEveryServiceAsync(TestContext.Current.CancellationToken);

        var result = Invoke(assembly, transition, current: "MemberActive", guard: true);

        Assert.Equal(target, result);
    }

    [Theory]
    [InlineData("MemberSuspended", true)]
    [InlineData("MemberActive", false)]
    public async Task A_transition_keeps_the_stage_when_the_source_or_the_guard_does_not_agree(string current, bool guard)
    {
        var assembly = await CompileEveryServiceAsync(TestContext.Current.CancellationToken);

        var result = Invoke(assembly, "BanMember", current, guard);

        Assert.Equal(current, result);
    }

    private static string Invoke(Assembly assembly, string transition, string current, bool guard)
    {
        var method = assembly.GetType("EveryService.ManageMemberLifetime", throwOnError: true)!.GetMethod(transition)!;
        var parameters = method.GetParameters();
        var stage = Enum.Parse(parameters[0].ParameterType, current);
        var facts = Activator.CreateInstance(parameters[1].ParameterType, [guard]);
        return method.Invoke(null, [stage, facts])!.ToString()!;
    }

    private static async Task<Assembly> CompileEveryServiceAsync(CancellationToken cancellationToken)
    {
        var generated = await GeneratedSourceTreeHarness.GenerateAsync(
            "templates/csharp/domain-project", "EveryService",
            new Dictionary<string, string> { ["namespace"] = "EveryService", ["targetFramework"] = "net10.0" },
            "samples/everyservice", cancellationToken: cancellationToken);
        Assert.True(generated.Success, string.Join(", ", generated.Diagnostics));
        var sources = generated.Files.Where(file => file.Key.EndsWith(".cs", StringComparison.Ordinal))
            .Select(file => CSharpSyntaxTree.ParseText(file.Value, path: file.Key, cancellationToken: cancellationToken))
            .Append(CSharpSyntaxTree.ParseText(
                "global using System; global using System.Collections.Generic;", cancellationToken: cancellationToken));
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal))
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("EveryService.Generated", sources, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: cancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        image.Position = 0;
        return new AssemblyLoadContext("EveryService.Generated").LoadFromStream(image);
    }
}
