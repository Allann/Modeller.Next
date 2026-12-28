using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modeller.Model;

namespace Modeller.Contexts;

/// <summary>
/// The compiled rules of a package. JDM is derived from the rule definitions in the same package, so a
/// package is accepted only when it contains exactly the JDM that this version of Modeller compiles.
/// </summary>
public static partial class ContextPackageSystem
{
    /// <summary>The schema that stores compiled rules. A package with an earlier schema has none.</summary>
    public const string CurrentSchemaVersion = "1.1";

    /// <summary>
    /// The exact Zen version that the compiled rules were reviewed with. The rules runtime uses the
    /// same version, and a test compares the two.
    /// </summary>
    internal const string RequiredEngine = "zen/2.1.9";

    private const string UncompiledSchemaVersion = "1.0";
    private const string ExecutableProperty = "executable";
    private const string DocumentsProperty = "documents";

    // Increase the compiler version when the compiler gives a different document for the same rule.
    private static readonly ImmutableArray<KeyValuePair<string, string>> ExecutableHeader =
        [new("format", "jdm"), new("compiler", "modeller-jdm/1"), new("engine", RequiredEngine)];

    /// <summary>The explicit migration that adds compiled rules to a package of schema 1.0.</summary>
    public static IContextPackageMigration CompiledRulesMigration { get; } = new AddCompiledRules();

    /// <summary>
    /// Compiles the rules and decisions of a package document, stores them in the document, and loads
    /// the result. Compiled rules that the document already contains are replaced.
    /// </summary>
    public static ContextPackageLoadResult Compile(ReadOnlyMemory<byte> document)
    {
        try
        {
            return Load(StoreCompiledRules(document));
        }
        catch (Exception exception) when (IsMalformedDocument(exception))
        {
            return new ContextPackageLoadResult(null, [new ContextDiagnostic("package.document.invalid", exception.Message)]);
        }
    }

    private static byte[] StoreCompiledRules(ReadOnlyMemory<byte> document)
    {
        var root = JsonNode.Parse(document.Span)!.AsObject();
        root["schemaVersion"] = CurrentSchemaVersion;
        SetCompiledRules(root);
        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    private static void SetCompiledRules(JsonObject root)
    {
        root.Remove(ExecutableProperty);
        if (CompileRules(JsonSerializer.SerializeToElement(root)) is { } executable)
            root[ExecutableProperty] = executable;
    }

    /// <summary>Gives null when the package has no rule and no decision.</summary>
    private static JsonObject? CompileRules(JsonElement root)
    {
        var documents = root.GetProperty("definitions").EnumerateArray()
            .Where(definition => definition.GetProperty("kind").GetString() is "Rule" or "Decision")
            .Select(ReadDefinition)
            .OrderBy(definition => definition.Id.ToString(), StringComparer.Ordinal)
            .Select(definition => KeyValuePair.Create(definition.Id.ToString(), (JsonNode?)CompileDefinition(definition)))
            .ToArray();
        if (documents.Length == 0) return null;
        return new JsonObject(ExecutableHeader.Select(item => KeyValuePair.Create(item.Key, (JsonNode?)item.Value)))
        {
            [DocumentsProperty] = new JsonObject(documents)
        };
    }

    private static JsonObject CompileDefinition(SemanticDefinition definition) => definition is RuleDefinition rule
        ? RuleJdmCompiler.Compile(rule)
        : DecisionJdmCompiler.Compile((DecisionDefinition)definition);

    /// <summary>Gives null when the compiled rules of the package agree with its definitions.</summary>
    private static ContextDiagnostic? CheckCompiledRules(JsonElement root)
    {
        var isStored = root.TryGetProperty(ExecutableProperty, out var stored);
        if (!root.GetProperty("schemaVersion").ValueEquals(CurrentSchemaVersion))
            return isStored
                ? new ContextDiagnostic("package.executable.unsupported", $"Only a package of schema '{CurrentSchemaVersion}' can contain compiled rules.")
                : null;

        var compiled = CompileRules(root);
        if (compiled is null && !isStored) return null;
        if (!isStored)
            return new ContextDiagnostic("package.executable.required", "The package has rules but does not contain their compiled form.");
        if (!ExecutableHeader.All(item => HasText(stored, item.Key, item.Value)))
            return new ContextDiagnostic("package.executable.unsupported", "The rules were compiled for another format, compiler or engine version. Compile the package again.");
        return compiled is not null && Canonicalize(stored, semantic: false).AsSpan().SequenceEqual(Canonicalize(JsonSerializer.SerializeToElement(compiled), semantic: false))
            ? null
            : new ContextDiagnostic("package.executable.mismatch", "The compiled rules do not agree with the rule definitions of the package.");
    }

    private static bool HasText(JsonElement element, string property, string expected) =>
        element.ValueKind is JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind is JsonValueKind.String
        && value.ValueEquals(expected);

    private static ImmutableDictionary<SemanticId, string> ReadCompiledRules(JsonElement root) =>
        root.TryGetProperty(ExecutableProperty, out var executable)
            ? executable.GetProperty(DocumentsProperty).EnumerateObject().ToImmutableDictionary(
                document => SemanticId.Parse(document.Name),
                document => Encoding.UTF8.GetString(Canonicalize(document.Value, semantic: false)))
            : ImmutableDictionary<SemanticId, string>.Empty;

    private sealed class AddCompiledRules : IContextPackageMigration
    {
        public string SourceSchemaVersion => UncompiledSchemaVersion;
        public string TargetSchemaVersion => CurrentSchemaVersion;

        public ReadOnlyMemory<byte> Transform(ReadOnlyMemory<byte> sourceDocument, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return StoreCompiledRules(sourceDocument);
        }
    }
}
