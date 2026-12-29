using System.Collections.Immutable;
using Modeller.Workspace;
using Xunit;

namespace Modeller.Workspace.Tests;

public sealed class IdentityReconciliationTests
{
    private const string Orders = "model/orders.modeller";
    private const string Facts = "model/facts.modeller";
    private const string Order = "entity Order\n  lifecycle Order lifecycle\n    stage Draft\n    stage Placed\n  end\nend\n";

    [Fact]
    public void Creates_an_identity_for_every_definition_when_there_is_no_registry()
    {
        var result = Success(null, (Orders, Order));

        Assert.True(result.HasChanges);
        Assert.Equal("1.1", result.Registry.Version);
        Assert.Equal(4, result.Added.Length);
        Assert.Equal(4, Identities(result).Values.Distinct().Count());
    }

    [Fact]
    public void Keeps_an_identity_that_is_embedded_in_the_source()
    {
        var result = Success(null, (Facts, "# @id=019fc751-bdf3-790d-922e-0e7707f66bab\nfact Paid\nend\n"));

        Assert.Equal("019fc751-bdf3-790d-922e-0e7707f66bab", Identities(result)["fact Paid"]);
    }

    [Fact]
    public void Reports_no_changes_when_the_registry_agrees_with_the_sources()
    {
        var before = Success(null, (Orders, Order));

        var after = Success(before.Registry, (Orders, Order));

        Assert.False(after.HasChanges);
        Assert.Equal(Identities(before), Identities(after));
    }

    [Theory]
    [InlineData("entity Customer\nend\n" + Order)]
    [InlineData(Order + "entity Customer\nend\n")]
    [InlineData("entity Order\n  field Total\n    type money\n  end\n  lifecycle Order lifecycle\n    stage Draft\n    stage Paid\n    stage Placed\n  end\nend\n")]
    public void Keeps_every_existing_identity_when_a_definition_is_added_in_any_position(string changed)
    {
        var before = Success(null, (Orders, Order));

        var after = Success(before.Registry, (Orders, changed));

        Assert.True(after.HasChanges);
        Assert.NotEmpty(after.Added);
        AssertKept(before, after);
    }

    [Fact]
    public void Keeps_the_identity_of_each_definition_when_the_order_changes()
    {
        var before = Success(null, (Orders, Order));

        var after = Success(before.Registry, (Orders, "entity Order\n  lifecycle Order lifecycle\n    stage Placed\n    stage Draft\n  end\nend\n"));

        Assert.True(after.HasChanges);
        Assert.Empty(after.Added);
        AssertKept(before, after);
    }

    [Fact]
    public void Keeps_the_identities_of_definitions_that_move_to_a_different_document()
    {
        var before = Success(null, (Orders, Order + "fact Paid\nend\n"));

        var after = Success(before.Registry, (Orders, Order), (Facts, "fact Paid\nend\n"));

        var moved = Assert.Single(after.Moved);
        Assert.Equal(("fact Paid", Orders, Facts), (moved.Definition, moved.From.Value, moved.To.Value));
        Assert.Empty(after.Added);
        Assert.Empty(after.Removed);
        AssertKept(before, after);
    }

    [Fact]
    public void Removes_and_reports_a_deleted_definition_when_nothing_was_added()
    {
        var before = Success(null, (Orders, Order), (Facts, "fact Paid\nend\nfact Shipped\nend\n"));

        var after = Success(before.Registry, (Orders, Order), (Facts, "fact Shipped\nend\n"));

        Assert.Equal("fact Paid", Assert.Single(after.Removed).Definition);
        Assert.Equal(Identities(before)["fact Shipped"], Identities(after)["fact Shipped"]);
    }

    [Fact]
    public void Asks_the_author_when_a_definition_can_be_renamed_or_deleted()
    {
        var before = Success(null, (Orders, Order));

        var diagnostic = Failure(before.Registry, [], [], (Orders, Order.Replace("entity Order", "entity Purchase", StringComparison.Ordinal)));

        Assert.Equal("identities.rename.unclear", diagnostic.Code);
        Assert.Contains("--rename \"entity Order=entity Purchase\"", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("--remove \"entity Order\"", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("stage Draft", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Keeps_the_identities_of_a_renamed_definition_and_of_its_children()
    {
        var before = Success(null, (Orders, Order));

        var after = Success(before.Registry, [new("entity Order", "entity Purchase")], [], (Orders, Order.Replace("entity Order", "entity Purchase", StringComparison.Ordinal)));

        Assert.Empty(after.Added);
        Assert.Equal(before.Registry.Documents[LogicalPath.Create(Orders)], after.Registry.Documents[LogicalPath.Create(Orders)]);
    }

    [Fact]
    public void Gives_a_new_identity_when_the_author_confirms_that_the_old_definition_was_deleted()
    {
        var before = Success(null, (Facts, "fact Paid\nend\n"));

        var after = Success(before.Registry, [], ["fact Paid"], (Facts, "fact Settled\nend\n"));

        Assert.Equal("fact Paid", Assert.Single(after.Removed).Definition);
        Assert.NotEqual(Identities(before)["fact Paid"], Identities(after)["fact Settled"]);
    }

    [Theory]
    [InlineData("fact Unknown", "fact Settled")]
    [InlineData("fact Paid", "fact Unknown")]
    [InlineData("fact Shipped", "fact Settled")]
    [InlineData("fact Paid", "entity Invoice")]
    public void Rejects_a_rename_that_does_not_describe_the_change(string from, string to)
    {
        var before = Success(null, (Facts, "fact Paid\nend\nfact Shipped\nend\n"));

        var diagnostic = Failure(before.Registry, [new(from, to)], [], (Facts, "fact Settled\nend\nfact Shipped\nend\nentity Invoice\nend\n"));

        Assert.Equal("identities.rename.invalid", diagnostic.Code);
    }

    [Theory]
    [InlineData("fact Unknown")]
    [InlineData("fact Shipped")]
    public void Rejects_the_removal_of_a_definition_that_is_not_missing(string removal)
    {
        var before = Success(null, (Facts, "fact Paid\nend\nfact Shipped\nend\n"));

        var diagnostic = Failure(before.Registry, [], [removal], (Facts, "fact Shipped\nend\n"));

        Assert.Equal("identities.remove.invalid", diagnostic.Code);
    }

    [Fact]
    public void Adds_names_to_a_version_1_0_registry_that_agrees_with_the_sources()
    {
        var before = Success(null, (Orders, Order));

        var after = Success(WithoutNames(before.Registry), (Orders, Order));

        Assert.True(after.HasChanges);
        Assert.Equal("1.1", after.Registry.Version);
        Assert.Empty(after.Added);
        Assert.Equal(Identities(before), Identities(after));
    }

    [Theory]
    [InlineData(Facts, "fact Paid\nend\nfact Shipped\nend\n")]
    [InlineData("model/other.modeller", "fact Paid\nend\n")]
    public void Refuses_to_guess_when_a_version_1_0_registry_does_not_agree_with_the_sources(string document, string source)
    {
        var before = Success(null, (Facts, "fact Paid\nend\n"));

        var diagnostic = Failure(WithoutNames(before.Registry), [], [], (document, source));

        Assert.Equal("identities.registry.no-names", diagnostic.Code);
    }

    [Fact]
    public void Reports_a_definition_that_occurs_twice()
    {
        var diagnostic = Failure(null, [], [], (Facts, "fact Paid\nend\nfact Paid\nend\n"));

        Assert.Equal("identities.definition.duplicate", diagnostic.Code);
        Assert.Contains("'fact Paid'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fact Paid", "019fc751-bdf3-7d51-b0af-c995faf3d288")]
    [InlineData("fact Shipped", "019fc751-bdf3-790d-922e-0e7707f66bab")]
    public void Reports_a_registry_that_has_a_name_or_an_identity_twice(string secondName, string secondIdentity)
    {
        var path = LogicalPath.Create(Facts);
        var registry = new WorkspaceIdentityRegistry("1.1", ImmutableDictionary<LogicalPath, ImmutableArray<string>>.Empty.Add(path, ["019fc751-bdf3-790d-922e-0e7707f66bab", secondIdentity]))
        {
            Definitions = ImmutableDictionary<LogicalPath, ImmutableArray<string>>.Empty.Add(path, ["fact Paid", secondName])
        };

        var diagnostic = Failure(registry, [], [], (Facts, "fact Paid\nend\nfact Shipped\nend\n"));

        Assert.Equal("identities.registry.duplicate", diagnostic.Code);
    }

    [Fact]
    public void Analyze_reports_a_changed_order_when_the_registry_has_names()
    {
        const string context = "rml 1.0\ncontext Ordering\n  version 1.0.0\nend\n";
        var registry = Success(null, (Orders, context + Order)).Registry;
        var reordered = context + "entity Order\n  lifecycle Order lifecycle\n    stage Placed\n    stage Draft\n  end\nend\n";

        var outcome = ModellerWorkspace.Analyze(
            new([new(LogicalPath.Create(Orders), reordered)], new IdentityStrategy.Durable(registry), new("1.0", "generated/")), TestContext.Current.CancellationToken);

        var diagnostic = Assert.Single(Assert.IsType<WorkspaceOutcome<AnalyzedWorkspace>.Failed>(outcome).Diagnostics);
        Assert.Equal("workspace.identity-registry.out-of-sync", diagnostic.Code);
        Assert.Contains("modeller identities", diagnostic.Message, StringComparison.Ordinal);
    }

    private static void AssertKept(IdentityReconciliation before, IdentityReconciliation after)
    {
        var identities = Identities(after);
        Assert.All(Identities(before), item => Assert.Equal(item.Value, identities[item.Key]));
    }

    private static Dictionary<string, string> Identities(IdentityReconciliation result) => result.Registry.Documents
        .SelectMany(document => result.Registry.Definitions[document.Key].Zip(document.Value))
        .ToDictionary(item => item.First, item => item.Second, StringComparer.Ordinal);

    private static WorkspaceIdentityRegistry WithoutNames(WorkspaceIdentityRegistry registry) => new("1.0", registry.Documents);

    private static IdentityReconciliation Success(WorkspaceIdentityRegistry? registry, params (string Path, string Source)[] documents) => Success(registry, [], [], documents);

    private static IdentityReconciliation Success(
        WorkspaceIdentityRegistry? registry, ImmutableArray<DefinitionRename> renames, ImmutableArray<string> removals, params (string Path, string Source)[] documents) =>
        Assert.IsType<WorkspaceOutcome<IdentityReconciliation>.Success>(IdentityReconciliation.Reconcile(registry, Documents(documents), renames, removals)).Value;

    private static WorkspaceDiagnostic Failure(
        WorkspaceIdentityRegistry? registry, ImmutableArray<DefinitionRename> renames, ImmutableArray<string> removals, params (string Path, string Source)[] documents) =>
        Assert.Single(Assert.IsType<WorkspaceOutcome<IdentityReconciliation>.Failed>(IdentityReconciliation.Reconcile(registry, Documents(documents), renames, removals)).Diagnostics);

    private static ImmutableArray<WorkspaceDocument> Documents((string Path, string Source)[] documents) =>
        [.. documents.Select(item => new WorkspaceDocument(LogicalPath.Create(item.Path), item.Source))];
}
