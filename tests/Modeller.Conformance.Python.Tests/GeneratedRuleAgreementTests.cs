using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Modeller.Contexts;
using Modeller.Model;
using Modeller.Rules;
using Xunit;

namespace Modeller.Conformance.Python.Tests;

/// <summary>
/// The rules runtime and the generated code come from the same rules but run different code. These tests
/// give every complete input of every Child Care rule to both, and expect the same conclusion.
/// </summary>
public sealed class GeneratedRuleAgreementTests
{
    [Theory]
    [InlineData("templates/csharp/domain-project")]
    [InlineData("templates/csharp/api-project")]
    public async Task Generated_csharp_agrees_with_the_runtime_for_every_complete_input(string pack)
    {
        var expected = await EvaluateWithRuntimeAsync(TestContext.Current.CancellationToken);
        var generated = await GeneratedSourceTreeHarness.GenerateAsync(
            pack, "ChildCare", new Dictionary<string, string> { ["namespace"] = "ChildCare", ["targetFramework"] = "net10.0" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(generated.Success, string.Join(", ", generated.Diagnostics));

        var rules = CompileCSharpRules(generated.Files);

        Assert.All(expected, item => Assert.Equal(item.Conclusion, EvaluateCSharp(rules, item)));
    }

    [Fact]
    public async Task Generated_python_agrees_with_the_runtime_for_every_complete_input()
    {
        var interpreter = PythonInterpreter.Resolve();
        PythonToolchainTests.RequireToolchainOrSkip(interpreter is not null, "No Python interpreter (py/python3/python) was found on PATH.");
        var (pydanticExitCode, _) = await PythonToolchainTests.RunPythonAsync(interpreter!, ["-c", "import pydantic"], TestContext.Current.CancellationToken);
        PythonToolchainTests.RequireToolchainOrSkip(pydanticExitCode == 0, "pydantic is not importable in the resolved interpreter. Run: pip install -r requirements-conformance.txt");
        var expected = await EvaluateWithRuntimeAsync(TestContext.Current.CancellationToken);
        var generated = await GeneratedSourceTreeHarness.GenerateAsync(
            "templates/python/api-project", "child_care", new Dictionary<string, string> { ["packageName"] = "child_care", ["pythonVersion"] = "3.13" },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(generated.Success, string.Join(", ", generated.Diagnostics));

        var actual = await EvaluateWithPythonAsync(interpreter!, generated.Files, expected, TestContext.Current.CancellationToken);

        Assert.Equal(expected.Select(item => item.Conclusion), actual);
    }

    private static async Task<ImmutableArray<RuleCase>> EvaluateWithRuntimeAsync(CancellationToken cancellationToken)
    {
        var package = GeneratedSourceTreeHarness.ParseSample("samples/child-care", cancellationToken).Package!;
        var revision = package.AuthoredRevision;
        var snapshot = new FederationSnapshot([new(revision.Id.ToString(), revision.Slug.Value, revision.ContextVersion, package.PackageDigest, package.SemanticDigest)]);
        var binding = RulesRuntime.Bind(snapshot, [package], FunctionCatalogue.Empty, RuntimeLimits.Default, cancellationToken);
        Assert.Empty(binding.Diagnostics);
        var factNames = revision.Definitions.OfType<FactDefinition>().ToDictionary(fact => fact.Id, fact => Key(fact.Name.Value));
        var cases = ImmutableArray.CreateBuilder<RuleCase>();
        foreach (var rule in revision.Definitions.OfType<RuleDefinition>())
        {
            foreach (var facts in CompleteInputs(rule))
            {
                var request = new EvaluationRequest(
                    rule.Slug.Value, rule.Id, facts.ToImmutableDictionary(fact => fact.Key, fact => (FactValue)new TruthFactValue(fact.Value)),
                    [], TraceLevel.None, DisclosurePolicy.Public);
                var result = Assert.IsType<DeterminedResult>(await binding.Plan!.EvaluateAsync(request, cancellationToken));
                cases.Add(new RuleCase(
                    Key(rule.Name.Value),
                    facts.ToDictionary(fact => factNames[fact.Key], fact => fact.Value),
                    Assert.IsType<TruthFactValue>(result.Conclusion.Value).Value));
            }
        }
        Assert.Contains(cases, item => item.Conclusion);
        Assert.Contains(cases, item => !item.Conclusion);
        return cases.ToImmutable();
    }

    private static IEnumerable<Dictionary<SemanticId, bool>> CompleteInputs(RuleDefinition rule) =>
        Enumerable.Range(0, 1 << rule.InputFacts.Length).Select(bits => rule.InputFacts
            .Select((fact, index) => (fact.TargetId, Value: (bits & 1 << index) != 0))
            .ToDictionary(fact => fact.TargetId, fact => fact.Value));

    private static Dictionary<string, MethodInfo> CompileCSharpRules(IReadOnlyDictionary<string, string> files)
    {
        var sources = files.Where(file => file.Key.Contains("/Rules/", StringComparison.Ordinal) && !file.Key.EndsWith("Api.cs", StringComparison.Ordinal)).ToArray();
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal))
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "ChildCare.Generated", sources.Select(file => CSharpSyntaxTree.ParseText(file.Value, path: file.Key)),
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        image.Position = 0;
        return new AssemblyLoadContext("ChildCare.Generated").LoadFromStream(image).GetTypes()
            .Select(type => type.GetMethod("Determine")).OfType<MethodInfo>()
            .ToDictionary(method => Key("determine" + method.DeclaringType!.Name));
    }

    private static bool EvaluateCSharp(Dictionary<string, MethodInfo> rules, RuleCase item)
    {
        var determine = rules[item.Rule];
        var constructor = determine.GetParameters().Single().ParameterType.GetConstructors().Single();
        var facts = constructor.Invoke([.. constructor.GetParameters().Select(parameter => (object)item.Facts[Key(parameter.Name!)])]);
        return (bool)determine.Invoke(null, [facts])!;
    }

    private static async Task<bool[]> EvaluateWithPythonAsync(
        string interpreter, IReadOnlyDictionary<string, string> files, ImmutableArray<RuleCase> cases, CancellationToken cancellationToken)
    {
        var root = PythonToolchainTests.WriteToTempDirectory(files);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "cases.json"), JsonSerializer.Serialize(cases), cancellationToken);
            var driver = Path.Combine(root, "evaluate_rules.py");
            await File.WriteAllTextAsync(driver, PythonDriver, cancellationToken);
            var (exitCode, output) = await PythonToolchainTests.RunPythonAsync(interpreter, [driver], cancellationToken);
            Assert.True(exitCode == 0, $"The generated Python rules failed:\n{output}");
            return JsonSerializer.Deserialize<bool[]>(output)!;
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private const string PythonDriver = """
        import importlib, json, pathlib, sys
        root = pathlib.Path(__file__).parent
        sys.path.insert(0, str(root / "child_care" / "src"))
        key = lambda name: name.replace("_", "").lower()
        rules = {}
        for path in (root / "child_care" / "src" / "child_care" / "rules").glob("determine_*.py"):
            module = importlib.import_module("child_care.rules." + path.stem)
            facts = next(value for name, value in vars(module).items() if name.endswith("Facts"))
            rules[key(path.stem)] = (getattr(module, path.stem), facts)
        results = []
        for case in json.loads((root / "cases.json").read_text(encoding="utf-8")):
            determine, facts = rules[case["Rule"]]
            results.append(determine(facts(**{name: case["Facts"][key(name)] for name in facts.model_fields})))
        print(json.dumps(results))
        """;

    /// <summary>One spelling for a name that .modeller, C# and Python write differently.</summary>
    private static string Key(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private sealed record RuleCase(string Rule, Dictionary<string, bool> Facts, bool Conclusion);
}
