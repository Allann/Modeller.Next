using System.Text.Json;
using System.Text.Json.Nodes;
using Modeller.Cli;
using Xunit;

namespace Modeller.Cli.Tests;

public sealed partial class CliApplicationTests
{
    private const string Registry = ".modeller/identities.json";
    private const string Orderline = "entity Orderline\n  field Quantity\n    type int32\n  end\nend\n";
    private const string StockFact = "fact Stock is known\n  type truth\nend\n";
    private const string PaidFact = "fact Paid\n  type truth\nend\n";
    private const string ShippedFact = "fact Shipped\n  type truth\nend\n";

    [Fact]
    public async Task Identities_creates_a_registry_that_validate_and_check_accept()
    {
        var host = new RecordingCliHost(TwoFileWorkspace(Orderline));

        var created = await RunIdentities(host);

        Assert.Equal(CliExitCode.Success, created);
        Assert.Contains("Created '.modeller/identities.json' with 4 identities.", host.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("\"definition\": \"entity Orderline / field Quantity\"", host.Files[Registry], StringComparison.Ordinal);
        Assert.Equal(CliExitCode.Success, await CliApplication.RunAsync(["validate"], host, TestContext.Current.CancellationToken));
        Assert.Equal(CliExitCode.Success, await RunIdentities(host, "--check"));
    }

    [Fact]
    public async Task Identities_does_not_write_when_the_registry_agrees_with_the_sources()
    {
        var host = await HostWithRegistry(Orderline);

        var exit = await RunIdentities(host);

        Assert.Equal(CliExitCode.Success, exit);
        Assert.Equal(0, host.WriteCount);
        Assert.Contains("agrees with the sources", host.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identities_adds_only_the_new_definition_when_it_is_first_in_the_file()
    {
        var host = await HostWithRegistry(Orderline, changed: StockFact + Orderline);
        var before = Entries(host);

        var exit = await RunIdentities(host);

        Assert.Equal(CliExitCode.Success, exit);
        Assert.Contains("Added: fact Stock is known (model/orderline.modeller)", host.StandardOutput, StringComparison.Ordinal);
        Assert.Equal(before.Count + 1, Entries(host).Count);
        Assert.Empty(before.Except(Entries(host)));
    }

    [Fact]
    public async Task Identities_writes_nothing_when_a_definition_can_be_renamed_or_deleted()
    {
        var host = await HostWithRegistry(Orderline, changed: Orderline.Replace("Quantity", "Amount", StringComparison.Ordinal));

        var exit = await RunIdentities(host);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Equal(0, host.WriteCount);
        Assert.Contains("identities.rename.unclear", host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identities_keeps_the_identity_when_the_author_names_the_rename()
    {
        var host = await HostWithRegistry(Orderline, changed: Orderline.Replace("Quantity", "Amount", StringComparison.Ordinal));
        var before = Entries(host);

        var exit = await RunIdentities(host, "--rename", "entity Orderline / field Quantity=entity Orderline / field Amount");

        Assert.Equal(CliExitCode.Success, exit);
        Assert.Contains("Renamed: entity Orderline / field Quantity -> entity Orderline / field Amount", host.StandardOutput, StringComparison.Ordinal);
        Assert.Equal(before["entity Orderline / field Quantity"], Entries(host)["entity Orderline / field Amount"]);
    }

    [Fact]
    public async Task Identities_replaces_the_identity_when_the_author_confirms_the_removal()
    {
        var host = await HostWithRegistry(Orderline, changed: Orderline.Replace("Quantity", "Amount", StringComparison.Ordinal));
        var before = Entries(host);

        var exit = await RunIdentities(host, "--remove", "entity Orderline / field Quantity");

        Assert.Equal(CliExitCode.Success, exit);
        Assert.Contains("Removed: entity Orderline / field Quantity (model/orderline.modeller)", host.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain(before["entity Orderline / field Quantity"], Entries(host).Values);
    }

    [Theory]
    [InlineData("no equals sign")]
    [InlineData("entity Order=")]
    public async Task Identities_rejects_a_rename_without_two_names(string rename)
    {
        var host = await HostWithRegistry(Orderline);

        var exit = await RunIdentities(host, "--rename", rename);

        Assert.Equal(CliExitCode.Usage, exit);
        Assert.Contains("old name=new name", host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identities_reports_definitions_that_moved_to_a_different_file()
    {
        var host = await HostWithRegistry(Orderline + StockFact, changed: Orderline, context: StockFact);
        var before = Entries(host);

        var exit = await RunIdentities(host);

        Assert.Equal(CliExitCode.Success, exit);
        Assert.Contains("Moved: fact Stock is known (model/orderline.modeller -> model/context.modeller)", host.StandardOutput, StringComparison.Ordinal);
        Assert.Equal(before["fact Stock is known"], Entries(host)["fact Stock is known"]);
    }

    [Theory]
    [InlineData(false, "does not exist")]
    [InlineData(true, "does not agree with the sources")]
    public async Task Identities_check_fails_and_writes_nothing_when_an_update_is_necessary(bool hasRegistry, string message)
    {
        var host = hasRegistry
            ? await HostWithRegistry(Orderline, changed: Orderline + StockFact)
            : new RecordingCliHost(TwoFileWorkspace(Orderline));

        var exit = await RunIdentities(host, "--check");

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Equal(0, host.WriteCount);
        Assert.Contains(message, host.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identities_reports_model_errors_and_writes_nothing()
    {
        var host = new RecordingCliHost(TwoFileWorkspace("entity Orderline\n  owner \"Missing\"\nend\n"));

        var exit = await RunIdentities(host);

        Assert.Equal(CliExitCode.ValidationFailed, exit);
        Assert.Equal(0, host.WriteCount);
        Assert.Contains("rml.reference.unresolved", host.StandardError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "version":"2.0", "documents":{} }""")]
    [InlineData("""{ "version":"1.1", "documents":{ "model/context.modeller":["019fc751-bdf3-790d-922e-0e7707f66bab"] } }""")]
    [InlineData("""{ "version":"1.0", "documents":{ "model/context.modeller":"text" } }""")]
    [InlineData("""{ "version":"1.0" }""")]
    [InlineData("[]")]
    [InlineData("not json")]
    public async Task Identities_does_not_replace_a_registry_that_it_cannot_read(string registry)
    {
        var files = TwoFileWorkspace(Orderline);
        files[Registry] = registry;
        var host = new RecordingCliHost(files);

        var exit = await RunIdentities(host);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Equal(registry, host.Files[Registry]);
        Assert.Contains("workspace.identity-registry.invalid", host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identities_rejects_a_workspace_outside_the_current_folder()
    {
        var host = new RecordingCliHost(TwoFileWorkspace(Orderline));

        var exit = await RunIdentities(host, "--workspace", "../other");

        Assert.Equal(CliExitCode.Usage, exit);
        Assert.Equal(0, host.ReadCount);
    }

    [Fact]
    public async Task Identities_reports_changes_as_json()
    {
        var host = await HostWithRegistry(Orderline, changed: Orderline + StockFact);

        var exit = await RunIdentities(host, "--format", "json");

        Assert.Equal(CliExitCode.Success, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        Assert.True(json.RootElement.GetProperty("written").GetBoolean());
        Assert.Equal("fact Stock is known", Assert.Single(json.RootElement.GetProperty("added").EnumerateArray()).GetProperty("definition").GetString());
    }

    [Theory]
    [InlineData("ordering")]
    [InlineData("child-care")]
    [InlineData("everyservice")]
    public async Task Identities_adds_names_to_a_sample_registry_and_keeps_every_identity(string sample)
    {
        var files = await RepositorySampleFiles(sample);
        var registry = $"samples/{sample}/{Registry}";
        var before = JsonNode.Parse(files[registry])!["documents"]!.AsObject();
        var host = new RecordingCliHost(files);

        var exit = await RunIdentities(host, "--workspace", $"samples/{sample}");

        Assert.Equal(CliExitCode.Success, exit);
        var after = JsonNode.Parse(host.Files[registry])!;
        Assert.Equal("1.1", after["version"]!.GetValue<string>());
        Assert.All(before, document => Assert.Equal(
            document.Value!.AsArray().Select(id => id!.GetValue<string>()),
            after["documents"]![document.Key]!.AsArray().Select(entry => entry!["id"]!.GetValue<string>())));
    }

    [Fact]
    public async Task Validate_names_the_identities_command_when_the_order_changed()
    {
        var host = await HostWithRegistry(PaidFact + ShippedFact, changed: ShippedFact + PaidFact);

        var exit = await CliApplication.RunAsync(["validate"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("Run 'modeller identities' to update it.", host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identities_works_directly_after_init_for_the_quick_start_model()
    {
        var host = new RecordingCliHost(new Dictionary<string, string> { ["model/context.modeller"] = await QuickStartModel() });
        await CliApplication.RunAsync(["init"], host, TestContext.Current.CancellationToken);
        var configuration = JsonNode.Parse(host.Files[".modeller/config.json"])!;
        configuration["sources"]!.AsArray().Add("model/context.modeller");
        await host.WriteTextAsync(".modeller/config.json", configuration.ToJsonString(), overwrite: true, TestContext.Current.CancellationToken);

        var exit = await RunIdentities(host);

        Assert.Equal(CliExitCode.Success, exit);
        Assert.Equal(CliExitCode.Success, await CliApplication.RunAsync(["validate"], host, TestContext.Current.CancellationToken));
    }

    private static ValueTask<CliExitCode> RunIdentities(RecordingCliHost host, params string[] options) =>
        CliApplication.RunAsync(["identities", .. options], host, TestContext.Current.CancellationToken);

    /// <summary>Creates the registry for the first source, and then changes the source.</summary>
    private static async Task<RecordingCliHost> HostWithRegistry(string orderline, string? changed = null, string context = "")
    {
        var original = new RecordingCliHost(TwoFileWorkspace(orderline));
        Assert.Equal(CliExitCode.Success, await RunIdentities(original));
        var files = new Dictionary<string, string>(original.Files, StringComparer.Ordinal) { ["model/orderline.modeller"] = changed ?? orderline };
        files["model/context.modeller"] += context;
        return new RecordingCliHost(files);
    }

    private static Dictionary<string, string> Entries(RecordingCliHost host) => JsonNode.Parse(host.Files[Registry])!["documents"]!.AsObject()
        .SelectMany(document => document.Value!.AsArray())
        .ToDictionary(entry => entry!["definition"]!.GetValue<string>(), entry => entry!["id"]!.GetValue<string>(), StringComparer.Ordinal);
}
