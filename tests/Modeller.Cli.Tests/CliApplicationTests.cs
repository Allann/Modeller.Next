using System.Text.Json;
using System.Text.Json.Nodes;
using Modeller.Cli;
using Modeller.Output;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Modeller.Cli.Tests;

public sealed partial class CliApplicationTests
{
    [Fact]
    public async Task Validate_emits_stable_machine_readable_success_for_child_care_source()
    {
        var source = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "child-care-accs.modeller"),
            TestContext.Current.CancellationToken);
        var host = new RecordingCliHost(new Dictionary<string, string> { ["child-care.modeller"] = source });

        var exitCode = await CliApplication.RunAsync(
            ["validate", "child-care.modeller", "--format", "json"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exitCode);
        Assert.Equal("", host.StandardError);
        using var json = JsonDocument.Parse(host.StandardOutput);
        Assert.Equal("1.0", json.RootElement.GetProperty("outputVersion").GetString());
        Assert.True(json.RootElement.GetProperty("valid").GetBoolean());
        Assert.Empty(json.RootElement.GetProperty("diagnostics").EnumerateArray());
    }

    [Fact]
    public async Task Validate_reports_located_semantic_diagnostics_and_a_validation_exit_code()
    {
        var source = await ChildCareSource();
        const string unknown = "Unknown eligibility fact";
        source = source.Replace("fact \"Active enrolment exists\"", $"fact \"{unknown}\"", StringComparison.Ordinal);
        var host = new RecordingCliHost(new Dictionary<string, string> { ["child-care.modeller"] = source });

        var exitCode = await CliApplication.RunAsync(["validate", "child-care.modeller", "--format", "json"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.ValidationFailed, exitCode);
        using var json = JsonDocument.Parse(host.StandardOutput);
        var diagnostic = Assert.Single(json.RootElement.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal("rml.reference.unresolved", diagnostic.GetProperty("code").GetString());
        Assert.Equal(31, diagnostic.GetProperty("line").GetInt32());
        Assert.Equal("child-care.modeller", diagnostic.GetProperty("document").GetString());
    }

    [Fact]
    public async Task Pre_cancelled_command_returns_documented_exit_code_without_output_or_reads()
    {
        var host = new RecordingCliHost(new Dictionary<string, string>());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var exitCode = await CliApplication.RunAsync(["validate", "private.modeller"], host, cancellation.Token);

        Assert.Equal(CliExitCode.Cancelled, exitCode);
        Assert.Equal(0, host.ReadCount);
        Assert.Equal("", host.StandardOutput + host.StandardError);
    }

    [Theory]
    [InlineData("../private.modeller")]
    [InlineData("C:/private.modeller")]
    public async Task Validate_rejects_sources_outside_the_workspace_without_disclosing_the_path(string path)
    {
        var host = new RecordingCliHost(new Dictionary<string, string> { [path] = "secret" });

        var exitCode = await CliApplication.RunAsync(["validate", path], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Usage, exitCode);
        Assert.Equal(0, host.ReadCount);
        Assert.DoesNotContain(path, host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_accepts_the_quick_start_model_in_a_newly_initialized_workspace()
    {
        // Arrange
        var host = new RecordingCliHost(new Dictionary<string, string> { ["model/context.modeller"] = await QuickStartModel() });
        await CliApplication.RunAsync(["init"], host, TestContext.Current.CancellationToken);
        var configuration = JsonNode.Parse(host.Files[".modeller/config.json"])!;
        configuration["sources"]!.AsArray().Add("model/context.modeller");
        await host.WriteTextAsync(".modeller/config.json", configuration.ToJsonString(), overwrite: true, TestContext.Current.CancellationToken);

        // Act
        var exit = await CliApplication.RunAsync(["validate"], host, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("", host.StandardError);
        Assert.Equal(CliExitCode.Success, exit);
        Assert.Contains("Valid: no diagnostics in 1 source file.", host.StandardOutput, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(SampleWorkspaces))]
    public async Task Validate_workspace_accepts_each_repository_sample(string sample)
    {
        var host = new RecordingCliHost(await RepositorySampleFiles(sample));

        var exit = await CliApplication.RunAsync(
            ["validate", "--workspace", $"samples/{sample}"], host, TestContext.Current.CancellationToken);

        Assert.Equal("", host.StandardError);
        Assert.Equal(CliExitCode.Success, exit);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Validate_source_accepts_a_standalone_document_without_identities()
    {
        var host = new RecordingCliHost(new Dictionary<string, string> { ["model/context.modeller"] = await QuickStartModel() });

        var exit = await CliApplication.RunAsync(["validate", "model/context.modeller"], host, TestContext.Current.CancellationToken);

        Assert.Equal("", host.StandardError);
        Assert.Equal(CliExitCode.Success, exit);
    }

    [Fact]
    public async Task Validate_workspace_resolves_references_between_files()
    {
        var host = new RecordingCliHost(TwoFileWorkspace("entity Orderline\n  owner \"Order\"\nend\n"));

        var exit = await CliApplication.RunAsync(["validate"], host, TestContext.Current.CancellationToken);

        Assert.Equal("", host.StandardError);
        Assert.Equal(CliExitCode.Success, exit);
    }

    [Fact]
    public async Task Validate_workspace_prints_a_hint_but_the_model_stays_valid()
    {
        var host = new RecordingCliHost(TwoFileWorkspace("fact Payment is confirmed\n  type truth\nend\n"));

        var exit = await CliApplication.RunAsync(["validate"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        Assert.Equal("", host.StandardError);
        Assert.Contains("Valid: no diagnostics in 2 source files.", host.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("model/orderline.modeller:1:1: hint.fact.unused: ", host.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_workspace_puts_hints_in_their_own_list_in_the_json_output()
    {
        var host = new RecordingCliHost(TwoFileWorkspace("fact Payment is confirmed\n  type truth\nend\n"));

        var exit = await CliApplication.RunAsync(["validate", "--format", "json"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        Assert.True(json.RootElement.GetProperty("valid").GetBoolean());
        Assert.Empty(json.RootElement.GetProperty("diagnostics").EnumerateArray());
        var hint = Assert.Single(json.RootElement.GetProperty("hints").EnumerateArray());
        Assert.Equal("hint.fact.unused", hint.GetProperty("code").GetString());
        Assert.Equal("model/orderline.modeller", hint.GetProperty("document").GetString());
        Assert.Equal(1, hint.GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task Validate_workspace_locates_a_model_error_in_its_file()
    {
        var host = new RecordingCliHost(TwoFileWorkspace("entity Orderline\n  owner \"Missing\"\nend\n"));

        var exit = await CliApplication.RunAsync(["validate"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.ValidationFailed, exit);
        Assert.StartsWith("model/orderline.modeller:2:", host.StandardError, StringComparison.Ordinal);
        Assert.Contains("rml.reference.unresolved", host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_workspace_reports_a_model_error_before_an_out_of_sync_identity_registry()
    {
        var files = TwoFileWorkspace("entity Orderline\n  owner \"Missing\"\nend\n");
        files[".modeller/identities.json"] = """{ "version":"1.0", "documents":{} }""";
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(["validate"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.ValidationFailed, exit);
        Assert.Contains("rml.reference.unresolved", host.StandardError, StringComparison.Ordinal);
        Assert.DoesNotContain("identity-registry", host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_workspace_reports_an_out_of_sync_identity_registry_as_a_configuration_failure()
    {
        var files = await WorkspaceFiles();
        files["samples/child-care/model/accs.modeller"] += "\nentity Added later\nend\n";
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["validate", "--workspace", "samples/child-care", "--format", "json"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        Assert.False(json.RootElement.GetProperty("valid").GetBoolean());
        var diagnostic = Assert.Single(json.RootElement.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal("workspace.identity-registry.out-of-sync", diagnostic.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(null, "workspace.configuration.missing")]
    [InlineData("not json", "workspace.configuration.invalid")]
    [InlineData("""{ "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated", "sources":[] }""", "workspace.sources.empty")]
    [InlineData("""{ "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated", "sources":["model/absent.modeller"] }""", "workspace.source.missing")]
    [InlineData("""{ "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated", "sources":["../private.modeller"] }""", "workspace.source.path-invalid")]
    [InlineData("""{ "version":"1.0", "sources":["model/absent.modeller"] }""", "workspace.configuration.invalid")]
    public async Task Validate_workspace_rejects_unusable_configuration(string? configuration, string expectedCode)
    {
        var files = new Dictionary<string, string>();
        if (configuration is not null) files[".modeller/config.json"] = configuration;
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(["validate"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.StartsWith($"{expectedCode}:", host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_rejects_a_source_combined_with_a_workspace()
    {
        var host = new RecordingCliHost(new Dictionary<string, string>());

        var exit = await CliApplication.RunAsync(
            ["validate", "model/context.modeller", "--workspace", "."], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Usage, exit);
        Assert.Equal(0, host.ReadCount);
    }

    [Fact]
    public async Task Plan_emits_the_stable_child_care_plan_without_writing_files()
    {
        var host = new RecordingCliHost(new Dictionary<string, string> { ["plan.json"] = ChildCarePlanRequest });

        var exitCode = await CliApplication.RunAsync(
            ["plan", "plan.json", "--format", "json"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exitCode);
        Assert.Equal(0, host.WriteCount);
        using var json = JsonDocument.Parse(host.StandardOutput);
        Assert.Equal("1.0", json.RootElement.GetProperty("outputVersion").GetString());
        var plan = json.RootElement.GetProperty("plan");
        Assert.Equal("generated", plan.GetProperty("logicalOutputRoot").GetString());
        Assert.Equal(
            ["application/submit-application.cs", "domain/accs-eligibility.cs"],
            plan.GetProperty("artifacts").EnumerateArray().Select(item => item.GetProperty("logicalPath").GetString()));
    }

    [Fact]
    public async Task Root_help_is_generated_without_reading_workspace_files()
    {
        var host = new RecordingCliHost(new Dictionary<string, string>());

        var exitCode = await CliApplication.RunAsync(["--help"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exitCode);
        Assert.Contains("validate", host.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("plan", host.StandardOutput, StringComparison.Ordinal);
        Assert.Equal(0, host.ReadCount);
    }

    [Fact]
    public async Task Unknown_options_are_rejected_by_the_command_parser_before_workflow_execution()
    {
        var host = new RecordingCliHost(new Dictionary<string, string> { ["child-care.modeller"] = await ChildCareSource() });

        var exitCode = await CliApplication.RunAsync(
            ["validate", "child-care.modeller", "--unknown"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Usage, exitCode);
        Assert.Equal(0, host.ReadCount);
        Assert.Contains("--unknown", host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_creates_versioned_configuration_and_does_not_overwrite_without_force()
    {
        var host = new RecordingCliHost(new Dictionary<string, string>());
        Assert.Equal(CliExitCode.Success, await CliApplication.RunAsync(["init"], host, TestContext.Current.CancellationToken));
        Assert.Contains("\"generationContractVersion\": \"1.0\"", host.Files[".modeller/config.json"], StringComparison.Ordinal);
        Assert.Equal(CliExitCode.Configuration, await CliApplication.RunAsync(["init"], host, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Generate_dry_run_previews_child_care_output_without_writes()
    {
        var host = new RecordingCliHost(new Dictionary<string, string> { ["generate.json"] = GenerationRequest() });
        var exit = await CliApplication.RunAsync(["generate", "generate.json", "--dry-run", "--format", "json"], host, TestContext.Current.CancellationToken);
        Assert.Equal(CliExitCode.Success, exit);
        Assert.Equal(0, host.WriteCount);
        using var json = JsonDocument.Parse(host.StandardOutput);
        Assert.True(json.RootElement.GetProperty("dryRun").GetBoolean());
        Assert.All(json.RootElement.GetProperty("changes").EnumerateArray(), item => Assert.Equal("create", item.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Generate_apply_preserves_a_handwritten_collision()
    {
        var host = new RecordingCliHost(new Dictionary<string, string>
        {
            ["generate.json"] = GenerationRequest(),
            ["generated/domain/accs-eligibility.cs"] = "handwritten"
        });
        var exit = await CliApplication.RunAsync(["generate", "generate.json"], host, TestContext.Current.CancellationToken);
        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Equal("handwritten", host.Files["generated/domain/accs-eligibility.cs"]);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Generate_workspace_discovers_declared_inputs_and_is_deterministic()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var preview = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care", "--dry-run", "--format", "json"],
            host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, preview);
        Assert.Equal(0, host.WriteCount);
        using (var json = JsonDocument.Parse(host.StandardOutput))
        {
            Assert.All(json.RootElement.GetProperty("changes").EnumerateArray(), change =>
                Assert.Equal("create", change.GetProperty("status").GetString()));

            var artifacts = json.RootElement.GetProperty("artifacts").EnumerateArray().ToArray();
            Assert.NotEmpty(artifacts);
            Assert.All(artifacts, artifact =>
            {
                Assert.False(string.IsNullOrEmpty(artifact.GetProperty("path").GetString()));
                Assert.False(string.IsNullOrEmpty(artifact.GetProperty("owner").GetString()));
                Assert.False(string.IsNullOrEmpty(artifact.GetProperty("packId").GetString()));
                Assert.False(string.IsNullOrEmpty(artifact.GetProperty("templateId").GetString()));
                Assert.False(string.IsNullOrEmpty(artifact.GetProperty("content").GetString()));
            });
            var eligibilityArtifact = artifacts.Single(artifact => artifact.GetProperty("path").GetString() == "Eligibility.cs");
            Assert.Contains("public sealed record ACCSEligibilityFacts", eligibilityArtifact.GetProperty("content").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(CliExitCode.Success, await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken));
        Assert.Contains("public sealed record ACCSEligibilityFacts", host.Files["samples/child-care/generated/Eligibility.cs"], StringComparison.Ordinal);
        Assert.Contains("bool SupportingEvidenceIsHeld", host.Files["samples/child-care/generated/Eligibility.cs"], StringComparison.Ordinal);
        Assert.Contains("public sealed record ACCSDeterminationApplication", host.Files["samples/child-care/generated/Entities/ACCSDeterminationApplication.cs"], StringComparison.Ordinal);
        Assert.Contains("generated-manifest.json", host.Files.Keys.Single(path => path.EndsWith("generated-manifest.json", StringComparison.Ordinal)));

        var second = new RecordingCliHost(host.Files);
        Assert.Equal(CliExitCode.Success, await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care", "--dry-run", "--format", "json"], second, TestContext.Current.CancellationToken));
        using var repeated = JsonDocument.Parse(second.StandardOutput);
        Assert.All(repeated.RootElement.GetProperty("changes").EnumerateArray(), change =>
            Assert.Equal("unchanged", change.GetProperty("status").GetString()));
        Assert.Equal(0, second.WriteCount);
    }

    public static TheoryData<string> SampleWorkspaces() => new(
        Directory.EnumerateDirectories(SamplesRoot)
            .Where(sample => File.Exists(Path.Combine(sample, ".modeller", "config.json")))
            .Select(sample => Path.GetFileName(sample)));

    [Theory]
    [MemberData(nameof(SampleWorkspaces))]
    public async Task Generate_workspace_accepts_each_repository_sample(string sample)
    {
        var host = new RecordingCliHost(await RepositorySampleFiles(sample));

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", $"samples/{sample}", "--dry-run"], host, TestContext.Current.CancellationToken);

        Assert.Equal("", host.StandardError);
        Assert.Equal(CliExitCode.Success, exit);
    }

    [Fact]
    public async Task Generate_workspace_names_both_definitions_when_they_become_the_same_csharp_type()
    {
        var files = await RepositorySampleFiles("everyservice");
        foreach (var path in new[] { "samples/everyservice/model/rules.modeller", "samples/everyservice/model/behaviours.modeller" })
            files[path] = files[path].Replace("Determine community membership eligibility", "Determine community membership", StringComparison.Ordinal);
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/everyservice"], host, TestContext.Current.CancellationToken);

        Assert.NotEqual(CliExitCode.Success, exit);
        Assert.Contains("rendering.csharp.type-name-clash", host.StandardError, StringComparison.Ordinal);
        Assert.Contains("'entity:community-membership' and 'rule:determine-community-membership'", host.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Generate_ordering_workspace_writes_one_stage_type_for_two_behaviours_of_one_entity()
    {
        var files = await RepositorySampleFiles("ordering");
        const string behaviours = "samples/ordering/model/behaviours/place-order.modeller";
        files[behaviours] += """

            behaviour Cancel order
              for "Order"
              outcome Order cancelled
              end
              transition Order cancellation
                lifecycle "Order lifecycle"
                from "Placed"
                to "Draft"
                outcome "Order cancelled"
              end
            end
            """;
        const string registry = "samples/ordering/.modeller/identities.json";
        var identities = JsonNode.Parse(files[registry])!;
        var ids = identities["documents"]!["model/behaviours/place-order.modeller"]!.AsArray();
        for (var index = 0; index < 3; index++) ids.Add(Guid.CreateVersion7().ToString());
        files[registry] = identities.ToJsonString();
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/ordering"], host, TestContext.Current.CancellationToken);

        Assert.Equal("", host.StandardError);
        Assert.Equal(CliExitCode.Success, exit);
        var declaration = Assert.Single(host.Files, file => file.Key.EndsWith(".cs", StringComparison.Ordinal) && file.Value.Contains("public enum OrderStage", StringComparison.Ordinal));
        Assert.EndsWith("Entities/Order.cs", declaration.Key, StringComparison.Ordinal);
        Assert.Contains(host.Files.Keys, path => path.EndsWith("Behaviours/CancelOrder.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Generate_workspace_projects_changed_semantics_through_the_same_template()
    {
        var originalFiles = await WorkspaceFiles();
        var changedFiles = await WorkspaceFiles();
        changedFiles["samples/child-care/model/accs.modeller"] = changedFiles["samples/child-care/model/accs.modeller"]
            .Replace("Supporting evidence is held", "Residency evidence is held", StringComparison.Ordinal);

        var original = new RecordingCliHost(originalFiles);
        var changed = new RecordingCliHost(changedFiles);
        Assert.Equal(CliExitCode.Success, await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], original, TestContext.Current.CancellationToken));
        Assert.Equal(CliExitCode.Success, await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], changed, TestContext.Current.CancellationToken));

        Assert.Equal(
            originalFiles["samples/child-care/templates/Rule.cs.sbn"],
            changedFiles["samples/child-care/templates/Rule.cs.sbn"]);
        Assert.Contains("bool SupportingEvidenceIsHeld", original.Files["samples/child-care/generated/Eligibility.cs"], StringComparison.Ordinal);
        Assert.Contains("bool ResidencyEvidenceIsHeld", changed.Files["samples/child-care/generated/Eligibility.cs"], StringComparison.Ordinal);
        Assert.NotEqual(original.Files["samples/child-care/generated/Eligibility.cs"], changed.Files["samples/child-care/generated/Eligibility.cs"]);
    }

    [Fact]
    public async Task Generate_workspace_rejects_an_unpinned_template()
    {
        var files = await WorkspaceFiles();
        files["samples/child-care/templates/Rule.cs.sbn"] = "tampered";
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("workspace.template.digest-mismatch", host.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Generate_workspace_rejects_a_configuration_missing_the_parameters_block()
    {
        var files = await WorkspaceFiles();
        files["samples/child-care/.modeller/config.json"] = """
            { "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated",
              "profile":"test", "sources":["model/accs.modeller"], "templatePack":"templates/pack.json" }
            """;
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("workspace.configuration.invalid", host.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Generate_workspace_rejects_a_configuration_missing_the_matching_language_parameters()
    {
        var files = await WorkspaceFiles();
        files["samples/child-care/.modeller/config.json"] = """
            { "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated",
              "profile":"test", "sources":["model/accs.modeller"], "templatePack":"templates/pack.json",
              "parameters":{"projectName":"ChildCare"} }
            """;
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("workspace.configuration.parameters-invalid", host.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Generate_workspace_rejects_a_language_parameter_block_with_a_non_string_value()
    {
        var files = await WorkspaceFiles();
        files["samples/child-care/.modeller/config.json"] = """
            { "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated",
              "profile":"test", "sources":["model/accs.modeller"], "templatePack":"templates/pack.json",
              "parameters":{"projectName":"ChildCare","csharp":{"namespace":"ChildCare","targetFramework":10.0}} }
            """;
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("workspace.configuration.parameters-invalid", host.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Generate_workspace_rejects_an_unsupported_renderer_version()
    {
        var files = await WorkspaceFiles();
        files["samples/child-care/templates/pack.json"] = files["samples/child-care/templates/pack.json"]
            .Replace("\"rendererVersion\":\"1.0\"", "\"rendererVersion\":\"9.9\"", StringComparison.Ordinal);
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("template-pack.renderer.incompatible", host.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Generate_workspace_rejects_an_invalid_ownership_manifest()
    {
        var first = new RecordingCliHost(await WorkspaceFiles());
        Assert.Equal(CliExitCode.Success, await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], first, TestContext.Current.CancellationToken));
        var manifestFiles = new Dictionary<string, string>(first.Files, StringComparer.Ordinal);
        var manifestPath = manifestFiles.Keys.Single(path => path.EndsWith("generated-manifest.json", StringComparison.Ordinal));
        manifestFiles[manifestPath] = "not json";
        var host = new RecordingCliHost(manifestFiles);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("workspace.manifest.invalid", host.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_workspace_rejects_an_identity_registry_that_is_out_of_sync()
    {
        var files = await WorkspaceFiles();
        files["samples/child-care/.modeller/identities.json"] = System.Text.RegularExpressions.Regex.Replace(
            files["samples/child-care/.modeller/identities.json"],
            ",\\s*\"0191f6d4-4ea0-7000-8000-00000000000d\"", string.Empty);
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("workspace.identity-registry.out-of-sync", host.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Generate_workspace_preserves_a_handwritten_output_collision()
    {
        var files = await WorkspaceFiles();
        files["samples/child-care/generated/Eligibility.cs"] = "handwritten";
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Equal("handwritten", host.Files["samples/child-care/generated/Eligibility.cs"]);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Generate_workspace_rejects_a_declared_path_that_leaves_the_workspace()
    {
        var files = await WorkspaceFiles();
        files["samples/child-care/.modeller/config.json"] = """
            { "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated",
              "profile":"test", "sources":["../private.modeller"], "templatePack":"templates/pack.json",
              "parameters":{"projectName":"ChildCare","csharp":{"namespace":"ChildCare","targetFramework":"net10.0"}} }
            """;
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("workspace.source.path-invalid", host.StandardError, StringComparison.Ordinal);
        Assert.Equal(1, host.ReadCount - 1);
    }

    [Fact]
    public async Task Generate_workspace_selects_the_python_globals_provider_for_a_python_language_pack()
    {
        var host = new RecordingCliHost(await PythonWorkspaceFiles());

        Assert.Equal(CliExitCode.Success, await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken));

        Assert.Contains("class ACCSEligibilityFacts", host.Files["samples/child-care/generated/eligibility.py"], StringComparison.Ordinal);
        Assert.Contains("supporting_evidence_is_held: bool", host.Files["samples/child-care/generated/eligibility.py"], StringComparison.Ordinal);
        Assert.Contains("class ACCSDeterminationApplication",
            host.Files["samples/child-care/generated/entities/accs_determination_application.py"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_workspace_rejects_a_template_pack_targeting_an_unsupported_language()
    {
        var files = await PythonWorkspaceFiles();
        files["samples/child-care/templates/pack.json"] = files["samples/child-care/templates/pack.json"]
            .Replace("\"language\":\"python\"", "\"language\":\"cobol\"", StringComparison.Ordinal);
        var host = new RecordingCliHost(files);

        var exit = await CliApplication.RunAsync(
            ["generate", "--workspace", "samples/child-care"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        Assert.Contains("workspace.template-pack.renderer-unsupported", host.StandardError, StringComparison.Ordinal);
        Assert.Equal(0, host.WriteCount);
    }

    [Fact]
    public async Task Project_lists_lifecycle_roots_when_no_root_is_given()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "Lifecycle", "--format", "json"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        var roots = json.RootElement.GetProperty("roots").EnumerateArray().ToArray();
        Assert.Single(roots);
        Assert.Equal("ACCS determination application", roots[0].GetProperty("name").GetString());
        Assert.Equal("0191f6d4-4ea0-7000-8000-000000000002", roots[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Project_lists_rule_decision_roots_when_no_root_is_given()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "RuleDecision", "--format", "json"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        var roots = json.RootElement.GetProperty("roots").EnumerateArray().ToArray();
        Assert.Single(roots);
        Assert.Equal("Determine ACCS eligibility", roots[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Project_lists_behaviour_map_roots_when_no_root_is_given()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "BehaviourMap", "--format", "json"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        var roots = json.RootElement.GetProperty("roots").EnumerateArray().ToArray();
        Assert.Single(roots);
        Assert.Equal("ACCS determination application", roots[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Project_lists_the_context_as_the_single_root_for_context_scoped_views()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "ContextMap", "--format", "json"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        var roots = json.RootElement.GetProperty("roots").EnumerateArray().ToArray();
        Assert.Single(roots);
        Assert.Equal("Child Care", roots[0].GetProperty("name").GetString());
        Assert.Equal("0191f6d4-4ea0-7000-8000-000000000001", roots[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Project_lists_roots_as_human_readable_lines_without_the_format_flag()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "Lifecycle"], host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        Assert.Contains("ACCS determination application (0191f6d4-4ea0-7000-8000-000000000002)", host.StandardOutput);
    }

    [Fact]
    public async Task Project_projects_a_lifecycle_graph_for_a_given_root()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "Lifecycle",
                "--root", "0191f6d4-4ea0-7000-8000-000000000002", "--format", "json"],
            host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        var graph = json.RootElement.GetProperty("graph");
        Assert.Equal("Lifecycle", graph.GetProperty("kind").GetString());
        var nodes = graph.GetProperty("nodes").EnumerateArray().Select(node => node.GetProperty("label").GetString()).ToArray();
        Assert.Contains("Draft", nodes);
        Assert.Contains("Submitted", nodes);
        Assert.Single(graph.GetProperty("edges").EnumerateArray());
    }

    [Fact]
    public async Task Project_renders_a_context_map_view_from_the_context_root()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "ContextMap",
                "--root", "0191f6d4-4ea0-7000-8000-000000000001", "--format", "json"],
            host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        var graph = json.RootElement.GetProperty("graph");
        Assert.Equal("ContextMap", graph.GetProperty("kind").GetString());
        Assert.Contains(graph.GetProperty("nodes").EnumerateArray(),
            node => node.GetProperty("role").GetString() == "context");
    }

    [Fact]
    public async Task Project_renders_a_structural_view_from_the_context_root()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "Structural",
                "--root", "0191f6d4-4ea0-7000-8000-000000000001", "--format", "json"],
            host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Success, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        var graph = json.RootElement.GetProperty("graph");
        Assert.Equal("Structural", graph.GetProperty("kind").GetString());
        Assert.Contains(graph.GetProperty("nodes").EnumerateArray(),
            node => node.GetProperty("role").GetString() == "entity");
    }

    [Fact]
    public async Task Project_rejects_a_view_kind_that_does_not_exist()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "NotARealView", "--format", "json"],
            host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        Assert.Equal("project.view.invalid", json.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
    }

    [Fact]
    public async Task Project_rejects_a_numeric_view_value_outside_the_defined_enum_range()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "99", "--format", "json"],
            host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        Assert.Equal("project.view.invalid", json.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
    }

    [Fact]
    public async Task Project_rejects_a_malformed_root_identifier()
    {
        var host = new RecordingCliHost(await WorkspaceFiles());

        var exit = await CliApplication.RunAsync(
            ["project", "--workspace", "samples/child-care", "--view", "Lifecycle", "--root", "not-a-guid", "--format", "json"],
            host, TestContext.Current.CancellationToken);

        Assert.Equal(CliExitCode.Configuration, exit);
        using var json = JsonDocument.Parse(host.StandardOutput);
        Assert.Equal("project.root.invalid", json.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
    }

    private static async Task<string> ChildCareSource() => await File.ReadAllTextAsync(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "child-care-accs.modeller"), TestContext.Current.CancellationToken);

    private static readonly string SamplesRoot =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples"));

    /// <summary>Reads the model from the Quick start page, so that the page and the CLI must agree.</summary>
    private static async Task<string> QuickStartModel()
    {
        var page = await File.ReadAllTextAsync(
            Path.Combine(SamplesRoot, "../docs/getting-started/quick-start.md"), TestContext.Current.CancellationToken);
        var model = System.Text.RegularExpressions.Regex.Match(page, "```text\\r?\\n(?<model>rml 1\\.0.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(model.Success, "The Quick start page has no RML example.");
        return model.Groups["model"].Value;
    }

    private static Dictionary<string, string> TwoFileWorkspace(string orderline) => new(StringComparer.Ordinal)
    {
        [".modeller/config.json"] = """
            { "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated",
              "sources":["model/context.modeller","model/orderline.modeller"] }
            """,
        ["model/context.modeller"] = "rml 1.0\ncontext Ordering\n  version 1.0.0\nend\nentity Order\nend\n",
        ["model/orderline.modeller"] = orderline
    };

    /// <summary>Reads the committed inputs of a sample workspace. It ignores generated output.</summary>
    private static async Task<Dictionary<string, string>> RepositorySampleFiles(string sample)
    {
        var root = Path.Combine(SamplesRoot, sample);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in new[] { ".modeller", "model", "templates" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, folder), "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file) == "generated-manifest.json") continue;
                var path = $"samples/{sample}/{Path.GetRelativePath(root, file).Replace('\\', '/')}";
                files[path] = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            }
        }
        return files;
    }

    private static async Task<Dictionary<string, string>> WorkspaceFiles()
    {
        const string template = "namespace {{ csharp_namespace }};\npublic sealed record {{ definition.subject_name }}Facts(\n{{ for fact in definition.facts }}    {{ fact.type }} {{ fact.name }}{{ if !for.last }},{{ end }}\n{{ end }});\n";
        const string entityTemplate = "namespace {{ csharp_namespace }};\npublic sealed record {{ definition.name }};\n";
        var digest = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(template)))}";
        var entityDigest = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entityTemplate)))}";
        return new(StringComparer.Ordinal)
        {
            ["samples/child-care/.modeller/config.json"] = """
                { "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated",
                  "profile":"test", "sources":["model/accs.modeller"], "templatePack":"templates/pack.json",
                  "parameters":{"projectName":"ChildCare","csharp":{"namespace":"ChildCare","targetFramework":"net10.0"}} }
                """,
            ["samples/child-care/model/accs.modeller"] = System.Text.RegularExpressions.Regex.Replace(
                await ChildCareSource(), "(?m)^\\s*# @id=[0-9a-fA-F-]{36}\\r?\\n", string.Empty),
            ["samples/child-care/.modeller/identities.json"] = """
                { "version":"1.0", "documents": { "model/accs.modeller": [
                  "0191f6d4-4ea0-7000-8000-000000000001", "0191f6d4-4ea0-7000-8000-000000000002",
                  "0191f6d4-4ea0-7000-8000-000000000003", "0191f6d4-4ea0-7000-8000-000000000004",
                  "0191f6d4-4ea0-7000-8000-000000000005", "0191f6d4-4ea0-7000-8000-000000000006",
                  "0191f6d4-4ea0-7000-8000-000000000007", "0191f6d4-4ea0-7000-8000-000000000008",
                  "0191f6d4-4ea0-7000-8000-000000000009", "0191f6d4-4ea0-7000-8000-00000000000a",
                  "0191f6d4-4ea0-7000-8000-00000000000b", "0191f6d4-4ea0-7000-8000-00000000000c",
                  "0191f6d4-4ea0-7000-8000-00000000000d" ] } }
                """,
            ["samples/child-care/templates/pack.json"] = $$"""
                { "version":"1.0", "id":"test", "packVersion":"1.0.0", "generationContractVersion":"1.0",
                  "rendererId":"scriban", "rendererVersion":"1.0", "language":"csharp",
                  "templates":[
                    { "id":"rule", "path":"Rule.cs.sbn", "digest":"{{digest}}" },
                    { "id":"entity", "path":"Entity.cs.sbn", "digest":"{{entityDigest}}" }
                  ],
                  "outputs":[
                    { "id":"rule", "scope":"rule", "templateId":"rule", "logicalPath":"Eligibility.cs", "owner":"test" },
                    { "id":"entity", "scope":"entity", "templateId":"entity", "logicalPath":"Entities/{definitionName}.cs", "owner":"test" }
                  ] }
                """,
            ["samples/child-care/templates/Rule.cs.sbn"] = template,
            ["samples/child-care/templates/Entity.cs.sbn"] = entityTemplate
        };
    }

    private static async Task<Dictionary<string, string>> PythonWorkspaceFiles()
    {
        const string template = "class {{ definition.subject_name }}Facts:\n{{ for fact in definition.facts }}    {{ fact.name }}: {{ fact.type }}\n{{ end }}\n";
        const string entityTemplate = "class {{ definition.name }}:\n    pass\n";
        var digest = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(template)))}";
        var entityDigest = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entityTemplate)))}";
        return new(StringComparer.Ordinal)
        {
            ["samples/child-care/.modeller/config.json"] = """
                { "version":"1.0", "generationContractVersion":"1.0", "logicalOutputRoot":"generated",
                  "profile":"test", "sources":["model/accs.modeller"], "templatePack":"templates/pack.json",
                  "parameters":{"projectName":"child_care","python":{"packageName":"child_care_api","pythonVersion":"3.13"}} }
                """,
            ["samples/child-care/model/accs.modeller"] = System.Text.RegularExpressions.Regex.Replace(
                await ChildCareSource(), "(?m)^\\s*# @id=[0-9a-fA-F-]{36}\\r?\\n", string.Empty),
            ["samples/child-care/.modeller/identities.json"] = """
                { "version":"1.0", "documents": { "model/accs.modeller": [
                  "0191f6d4-4ea0-7000-8000-000000000001", "0191f6d4-4ea0-7000-8000-000000000002",
                  "0191f6d4-4ea0-7000-8000-000000000003", "0191f6d4-4ea0-7000-8000-000000000004",
                  "0191f6d4-4ea0-7000-8000-000000000005", "0191f6d4-4ea0-7000-8000-000000000006",
                  "0191f6d4-4ea0-7000-8000-000000000007", "0191f6d4-4ea0-7000-8000-000000000008",
                  "0191f6d4-4ea0-7000-8000-000000000009", "0191f6d4-4ea0-7000-8000-00000000000a",
                  "0191f6d4-4ea0-7000-8000-00000000000b", "0191f6d4-4ea0-7000-8000-00000000000c",
                  "0191f6d4-4ea0-7000-8000-00000000000d" ] } }
                """,
            ["samples/child-care/templates/pack.json"] = $$"""
                { "version":"1.0", "id":"test", "packVersion":"1.0.0", "generationContractVersion":"1.0",
                  "rendererId":"scriban", "rendererVersion":"1.0", "language":"python",
                  "templates":[
                    { "id":"rule", "path":"rule.py.sbn", "digest":"{{digest}}" },
                    { "id":"entity", "path":"entity.py.sbn", "digest":"{{entityDigest}}" }
                  ],
                  "outputs":[
                    { "id":"rule", "scope":"rule", "templateId":"rule", "logicalPath":"eligibility.py", "owner":"test" },
                    { "id":"entity", "scope":"entity", "templateId":"entity", "logicalPath":"entities/{definitionName}.py", "owner":"test" }
                  ] }
                """,
            ["samples/child-care/templates/rule.py.sbn"] = template,
            ["samples/child-care/templates/entity.py.sbn"] = entityTemplate
        };
    }

    private sealed class RecordingCliHost(IReadOnlyDictionary<string, string> files) : ICliHost
    {
        private readonly Dictionary<string, string> _files = new(files, StringComparer.Ordinal);
        private readonly StringWriter _output = new();
        private readonly StringWriter _error = new();
        public string StandardOutput => _output.ToString();
        public string StandardError => _error.ToString();
        public int ReadCount { get; private set; }
        public int WriteCount { get; private set; }
        public IReadOnlyDictionary<string, string> Files => _files;
        public TextWriter Output => _output;
        public TextWriter Error => _error;
        public ValueTask<string> ReadTextAsync(string path, CancellationToken cancellationToken)
        {
            ReadCount++;
            return _files.TryGetValue(path, out var content)
                ? ValueTask.FromResult(content)
                : ValueTask.FromException<string>(new FileNotFoundException("Source not found."));
        }
        public ValueTask WriteTextAsync(string path, string content, bool overwrite, CancellationToken cancellationToken)
        {
            WriteCount++;
            if (!overwrite && _files.ContainsKey(path)) return ValueTask.FromException(new IOException("Target exists."));
            _files[path] = content;
            return ValueTask.CompletedTask;
        }
        public ValueTask ApplyOutputAsync(string root, ImmutableArray<FileOperation> operations, string recoveryToken, CancellationToken cancellationToken)
        {
            var snapshot = new Dictionary<string, string>(_files, StringComparer.Ordinal);
            foreach (var operation in operations)
            {
                var target = $"{root.TrimEnd('/', '\\')}/{operation.Path}";
                if (operation.Kind == FileOperationKind.Delete) snapshot.Remove(target); else snapshot[target] = operation.Content!;
            }
            _files.Clear(); foreach (var item in snapshot) _files[item.Key] = item.Value;
            WriteCount += operations.Length;
            return ValueTask.CompletedTask;
        }
        public bool Exists(string path) => _files.ContainsKey(path);
        public bool IsSymbolicLink(string path) => false;
    }

    private static string GenerationRequest()
    {
        var planning = JsonNode.Parse(ChildCarePlanRequest)!;
        return new JsonObject
        {
            ["planning"] = planning,
            ["templates"] = new JsonObject
            {
                ["rule.cs"] = new JsonObject { ["digest"] = "sha256:rule-template", ["content"] = "public static class {{ artifact_id }};" },
                ["behaviour.cs"] = new JsonObject { ["digest"] = "sha256:behaviour-template", ["content"] = "public static class {{ artifact_id }};" }
            }
        }.ToJsonString();
    }

    private const string ChildCarePlanRequest = """
        {
          "snapshot": {
            "federation": { "packages": [ {
              "contextId": "0191f6d4-4ea0-7000-8000-000000000001", "slug": "child-care", "contextVersion": "1.0.0",
              "packageDigest": "sha256:package", "semanticDigest": "sha256:context"
            } ] },
            "semanticInputs": [
              { "id": "accs-eligibility", "contextId": "0191f6d4-4ea0-7000-8000-000000000001", "semanticDigest": "sha256:eligibility" },
              { "id": "submit-application", "contextId": "0191f6d4-4ea0-7000-8000-000000000001", "semanticDigest": "sha256:submit" }
            ]
          },
          "configuration": { "profileId": "child-care-csharp", "generationContractVersion": "1.0", "logicalOutputRoot": "generated", "digest": "sha256:configuration" },
          "templatePack": {
            "packId": "csharp-child-care", "packVersion": "1.0.0", "generationContractVersion": "1.0", "digest": "sha256:pack",
            "artifacts": [
              { "artifactId": "submit-application", "templateId": "behaviour.cs", "logicalPath": "application/submit-application.cs", "owner": "child-care", "templateDigest": "sha256:behaviour-template", "semanticInputIds": ["submit-application"] },
              { "artifactId": "accs-eligibility", "templateId": "rule.cs", "logicalPath": "domain/accs-eligibility.cs", "owner": "child-care", "templateDigest": "sha256:rule-template", "semanticInputIds": ["accs-eligibility"] }
            ]
          }
        }
        """;
}
