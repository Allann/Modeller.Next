using Modeller.Contexts;
using Xunit;

namespace Modeller.Rules.Tests;

/// <summary>The runtime executes the JDM that the package stores, and never compiles a rule itself.</summary>
public sealed class StoredRulesTests
{
    private const string Schema10 = "child-care-accs-decision-table.schema-1.0.context-package.json";

    [Fact]
    public void Binding_rejects_an_old_package_that_has_no_compiled_rules()
    {
        var binding = Bind(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", Schema10)));

        Assert.Null(binding.Plan);
        Assert.Equal(
            ["0191f6d4-4ea0-7000-8000-000000000008", "0191f6d4-4ea0-7000-8000-000000000010"],
            binding.Diagnostics.Select(diagnostic => diagnostic.SemanticId));
        Assert.All(binding.Diagnostics, diagnostic => Assert.Equal("runtime.binding.compiled-rule-required", diagnostic.Code));
    }

    [Fact]
    public void Binding_accepts_an_old_package_after_its_migration()
    {
        var migrated = ContextPackageSystem.Migrate(
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", Schema10)),
            "1.1", [ContextPackageSystem.CompiledRulesMigration], TestContext.Current.CancellationToken);

        var binding = Bind(migrated.Document);

        Assert.Empty(binding.Diagnostics);
    }

    [Fact]
    public void Packages_require_the_engine_version_that_the_runtime_uses()
    {
        Assert.Equal(ContextPackageSystem.RequiredEngine, ZenModel.EngineVersion);
    }

    private static RuntimeBindingResult Bind(ReadOnlyMemory<byte> document)
    {
        var package = ContextPackageSystem.Load(document).Package!;
        var identity = new ContextPackageIdentity(package.AuthoredRevision.Id.ToString(), package.AuthoredRevision.ContextVersion);
        var snapshot = ContextPackageSystem.Resolve([document], identity, TestContext.Current.CancellationToken).Snapshot!;
        return RulesRuntime.Bind(snapshot, [package], FunctionCatalogue.Empty, RuntimeLimits.Default, TestContext.Current.CancellationToken);
    }
}
