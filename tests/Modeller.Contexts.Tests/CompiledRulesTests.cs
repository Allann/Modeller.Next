using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Modeller.Contexts.Tests;

/// <summary>The compiled rules (JDM) that a package of schema 1.1 stores with its rule definitions.</summary>
public sealed class CompiledRulesTests
{
    private const string Rule = "0191f6d4-4ea0-7000-8000-000000000008";
    private const string Decision = "0191f6d4-4ea0-7000-8000-000000000010";
    private const string Current = "child-care-accs-decision-table.context-package.v1.json";
    private const string Schema10 = "child-care-accs-decision-table.schema-1.0.context-package.json";

    [Fact]
    public void A_package_contains_the_compiled_form_of_each_rule_and_decision()
    {
        var result = ContextPackageSystem.Load(Bytes(Read(Current)));

        Assert.Empty(result.Diagnostics);
        Assert.Equal([Rule, Decision], result.Package!.CompiledRules.Keys.Select(id => id.ToString()).Order(StringComparer.Ordinal));
    }

    public static TheoryData<string, Action<JsonObject>> InconsistentPackages => new()
    {
        { "changed expression", root => Expressions(root)[0]!["value"] = "true" },
        { "changed row", root => Documents(root)[Decision]!["nodes"]![1]!["content"]!["rules"]![0]!["row"] = "'other'" },
        { "changed row order", root => Reverse(Documents(root)[Decision]!["nodes"]![1]!["content"]!["rules"]!.AsArray()) },
        { "function node", root => Documents(root)[Rule]!["nodes"]!.AsArray().Add(JsonNode.Parse("""{"id":"js","type":"functionNode","name":"js","content":{"source":"export const handler = () => ({});"}}""")) },
        { "removed document", root => Documents(root).Remove(Rule) },
        { "additional document", root => Documents(root)["0191f6d4-4ea0-7000-8000-0000000000ff"] = Documents(root)[Rule]!.DeepClone() },
        { "removed documents", root => root["executable"]!.AsObject().Remove("documents") },
        { "changed rule source", root => Definition(root, Rule)["expression"]!["operands"]!.AsArray().RemoveAt(1) },
        { "changed decision source", root => Definition(root, Decision)["table"]!["rows"]![0]!["conditions"]![0]!["expected"] = false },
        { "no rule source", root => root["definitions"] = new JsonArray(root["definitions"]!.AsArray().Where(item => item!["kind"]!.GetValue<string>() == "Fact").Select(item => item!.DeepClone()).ToArray()) }
    };

    [Theory]
    [MemberData(nameof(InconsistentPackages), DisableDiscoveryEnumeration = true)]
    public void A_package_with_changed_or_inconsistent_compiled_rules_is_rejected(string change, Action<JsonObject> apply)
    {
        var root = Read(Current);
        root["exports"] = new JsonArray();
        apply(root);

        var result = ContextPackageSystem.Load(Bytes(root));

        Assert.True(result.Package is null, change);
        Assert.Equal("package.executable.mismatch", Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("engine", "zen/2.1.8")]
    [InlineData("compiler", "modeller-jdm/0")]
    [InlineData("format", "other")]
    public void Rules_compiled_for_another_version_are_rejected_and_can_be_compiled_again(string property, string value)
    {
        var root = Read(Current);
        root["executable"]![property] = value;

        var loaded = ContextPackageSystem.Load(Bytes(root));

        Assert.Equal("package.executable.unsupported", Assert.Single(loaded.Diagnostics).Code);
        Assert.Empty(ContextPackageSystem.Compile(Bytes(root)).Diagnostics);
    }

    [Fact]
    public void A_current_package_without_compiled_rules_is_rejected()
    {
        var root = Read(Current);
        root.Remove("executable");

        var result = ContextPackageSystem.Load(Bytes(root));

        Assert.Equal("package.executable.required", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void A_schema_1_0_package_that_contains_compiled_rules_is_rejected()
    {
        var root = Read(Current);
        root["schemaVersion"] = "1.0";

        var result = ContextPackageSystem.Load(Bytes(root));

        Assert.Equal("package.executable.unsupported", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void A_schema_1_0_package_loads_without_compiled_rules()
    {
        var result = ContextPackageSystem.Load(Bytes(Read(Schema10)));

        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.Package!.CompiledRules);
    }

    [Fact]
    public void The_migration_gives_the_reviewed_current_package_with_the_same_meaning()
    {
        var expected = ContextPackageSystem.Load(Bytes(Read(Current))).Package!;

        var result = ContextPackageSystem.Migrate(
            Bytes(Read(Schema10)), "1.1", [ContextPackageSystem.CompiledRulesMigration], TestContext.Current.CancellationToken);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(expected.SemanticDigest, result.Report!.BeforeSemanticDigest);
        var migrated = ContextPackageSystem.Load(result.Document).Package!;
        Assert.Equal(Persisted(expected), Persisted(migrated));
    }

    [Fact]
    public void Compiled_rules_change_the_package_digest_but_not_the_semantic_digest()
    {
        var uncompiled = ContextPackageSystem.Load(Bytes(Read(Schema10))).Package!;

        var compiled = ContextPackageSystem.Compile(Bytes(Read(Schema10))).Package!;

        Assert.Equal(uncompiled.SemanticDigest, compiled.SemanticDigest);
        Assert.NotEqual(uncompiled.PackageDigest, compiled.PackageDigest);
    }

    [Fact]
    public void The_same_document_always_compiles_to_the_same_bytes()
    {
        var packages = Enumerable.Range(0, 3).Select(_ => ContextPackageSystem.Compile(Bytes(Read(Schema10))).Package!);

        Assert.Single(packages.Select(package => (package.PackageDigest, package.SemanticDigest)).Distinct());
    }

    [Fact]
    public void Persistence_that_reorders_definitions_and_inputs_keeps_the_compiled_rules_consistent()
    {
        var root = Read(Schema10);
        Reverse(root["definitions"]!.AsArray());
        Reverse(Definition(root, Decision)["inputFacts"]!.AsArray());
        var compiled = ContextPackageSystem.Compile(Bytes(root)).Package!;

        var reloaded = ContextPackageSystem.Load(ContextPackageSystem.Persist(compiled).Document);

        Assert.Empty(reloaded.Diagnostics);
        Assert.Equal(Persisted(compiled), Persisted(reloaded.Package!));
    }

    [Fact]
    public void A_fragment_with_changed_compiled_rules_is_rejected()
    {
        var root = Read(Current);
        Expressions(root)[0]!["value"] = "true";

        var result = ContextPackageSystem.Load([new ContextPackageDocument("rules.json", Bytes(root))]);

        Assert.Equal("package.executable.mismatch", Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("""{"schemaVersion":"1.0"}""")]
    [InlineData("""[]""")]
    [InlineData("""{"schemaVersion":"1.0","definitions":[{"kind":"Rule","id":"not-an-id"}]}""")]
    public void A_malformed_document_gives_a_diagnostic_and_no_package(string document)
    {
        var bytes = Encoding.UTF8.GetBytes(document);

        var compiled = ContextPackageSystem.Compile(bytes);
        var loaded = ContextPackageSystem.Load(bytes);
        var migrated = ContextPackageSystem.Migrate(
            bytes, "1.1", [ContextPackageSystem.CompiledRulesMigration], TestContext.Current.CancellationToken);

        Assert.Equal("package.document.invalid", Assert.Single(compiled.Diagnostics).Code);
        Assert.Equal("package.document.invalid", Assert.Single(loaded.Diagnostics).Code);
        Assert.Equal("package.migration.failed", Assert.Single(migrated.Diagnostics).Code);
    }

    public static TheoryData<string, Func<JsonObject, string?>?> FailingMigrations => new()
    {
        { "package.migration.required", null },
        { "package.migration.target-mismatch", root => "2.0" },
        { "package.migration.meaning-changed", root => { Definition(root, Rule)["name"] = "Other"; return null; } },
        { "package.migration.cancelled", _ => throw new OperationCanceledException() },
        { "package.migration.failed", _ => throw new JsonException() },
        { "package.executable.required", root => { root.Remove("executable"); return null; } }
    };

    [Theory]
    [MemberData(nameof(FailingMigrations), DisableDiscoveryEnumeration = true)]
    public void A_failed_migration_gives_a_diagnostic_and_no_document(string code, Func<JsonObject, string?>? change)
    {
        IContextPackageMigration[] migrations = change is null ? [] : [new ChangingMigration(change)];

        var result = ContextPackageSystem.Migrate(Bytes(Read(Schema10)), "1.1", migrations, TestContext.Current.CancellationToken);

        Assert.Equal(code, Assert.Single(result.Diagnostics).Code);
        Assert.True(result.Document.IsEmpty);
    }

    [Fact]
    public void Two_migrations_from_the_same_schema_are_ambiguous()
    {
        var migration = ContextPackageSystem.CompiledRulesMigration;

        var result = ContextPackageSystem.Migrate(Bytes(Read(Schema10)), "1.1", [migration, migration], TestContext.Current.CancellationToken);

        Assert.Equal("package.migration.ambiguous", Assert.Single(result.Diagnostics).Code);
    }

    /// <summary>The usual migration, and then a change that returns another schema version or null.</summary>
    private sealed class ChangingMigration(Func<JsonObject, string?> change) : IContextPackageMigration
    {
        public string SourceSchemaVersion => "1.0";
        public string TargetSchemaVersion => "1.1";

        public ReadOnlyMemory<byte> Transform(ReadOnlyMemory<byte> sourceDocument, CancellationToken cancellationToken)
        {
            var migrated = ContextPackageSystem.CompiledRulesMigration.Transform(sourceDocument, cancellationToken);
            var root = JsonNode.Parse(migrated.Span)!.AsObject();
            if (change(root) is { } schemaVersion) root["schemaVersion"] = schemaVersion;
            return Bytes(root);
        }
    }

    private static JsonObject Read(string fixture) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture)))!.AsObject();

    private static byte[] Bytes(JsonObject root) => JsonSerializer.SerializeToUtf8Bytes(root);

    private static string Persisted(LoadedContextPackage package) =>
        Encoding.UTF8.GetString(ContextPackageSystem.Persist(package).Document.Span);

    private static JsonObject Documents(JsonObject root) => root["executable"]!["documents"]!.AsObject();

    private static JsonArray Expressions(JsonObject root) =>
        Documents(root)[Rule]!["nodes"]![1]!["content"]!["expressions"]!.AsArray();

    private static JsonNode Definition(JsonObject root, string id) =>
        root["definitions"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == id)!;

    private static void Reverse(JsonArray array)
    {
        var items = array.Select(item => item!.DeepClone()).Reverse().ToArray();
        array.Clear();
        foreach (var item in items) array.Add(item);
    }
}
