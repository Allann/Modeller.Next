using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Modeller.Api.Tests;

/// <summary>
/// Keeps the website's Initiative contract (issue #147) in step with this API. The website generates
/// its types and response validators from the checked-in file, so a change to an Initiative response
/// DTO fails here until the contract is generated again: <c>npm run generate:contract</c> in
/// <c>apps/website</c>, which runs this test with <c>UPDATE_INITIATIVE_CONTRACT=1</c>.
/// </summary>
public sealed class InitiativeContractTests
{
    private const string SchemaReferencePrefix = "#/components/schemas/";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Only the parts of a schema that the website validates. 'format' is not included: the website
    // treats an ID or a timestamp as plain text, so a stricter check could only reject good data.
    private static readonly string[] AnnotationKeywords = ["example", "description", "format"];

    [Fact]
    public async Task Website_contract_matches_the_Initiative_responses_of_this_API()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken))!;

        var actual = InitiativeResponseSchemas(document).ToJsonString(Indented) + "\n";

        if (Environment.GetEnvironmentVariable("UPDATE_INITIATIVE_CONTRACT") == "1")
            await File.WriteAllTextAsync(ContractPath(), actual, TestContext.Current.CancellationToken);
        var expected = (await File.ReadAllTextAsync(ContractPath(), TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
        Assert.True(expected == actual,
            "The Initiative responses of the API and the website contract are different. Run 'npm run generate:contract' in apps/website, then correct any type errors there.");
    }

    private static JsonObject InitiativeResponseSchemas(JsonNode document)
    {
        var schemas = document["components"]!["schemas"]!.AsObject();
        var found = new SortedDictionary<string, JsonNode>(StringComparer.Ordinal);
        var pending = new Queue<string>(document["paths"]!.AsObject()
            .Where(path => path.Key.StartsWith("/v1/initiative", StringComparison.Ordinal))
            .SelectMany(path => path.Value!.AsObject())
            .SelectMany(operation => SchemaReferences(operation.Value!["responses"])));
        while (pending.TryDequeue(out var name))
        {
            if (found.ContainsKey(name)) continue;
            found[name] = WithoutAnnotations(schemas[name]!);
            foreach (var reference in SchemaReferences(found[name])) pending.Enqueue(reference);
        }
        return new JsonObject(found.Select(schema => KeyValuePair.Create(schema.Key, (JsonNode?)schema.Value)));
    }

    private static IEnumerable<string> SchemaReferences(JsonNode? node) => node switch
    {
        JsonObject item when item["$ref"] is { } reference => [reference.GetValue<string>()[SchemaReferencePrefix.Length..]],
        JsonObject item => item.SelectMany(property => SchemaReferences(property.Value)),
        JsonArray items => items.SelectMany(SchemaReferences),
        _ => [],
    };

    private static JsonNode WithoutAnnotations(JsonNode schema)
    {
        var copy = schema.DeepClone().AsObject();
        foreach (var keyword in AnnotationKeywords) copy.Remove(keyword);
        // The keys of 'properties' are names, not keywords, so a property called 'description' stays.
        if (copy["properties"] is JsonObject properties)
            copy["properties"] = new JsonObject(properties.Select(property => KeyValuePair.Create(property.Key, (JsonNode?)WithoutAnnotations(property.Value!))));
        if (copy["items"] is JsonObject items) copy["items"] = WithoutAnnotations(items);
        return copy;
    }

    private static string ContractPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modeller.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "apps", "website", "src", "lib", "contract", "initiative.schemas.json");
    }
}
