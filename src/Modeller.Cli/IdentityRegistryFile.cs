using System.Collections.Immutable;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Modeller.Workspace;

namespace Modeller.Cli;

/// <summary>The text of <c>.modeller/identities.json</c>. Version 1.0 has only identities, in the order of the
/// declarations. Version 1.1 also has the name of each definition.</summary>
internal static class IdentityRegistryFile
{
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Reads a registry. The result is null when the content is not a registry that this version supports.</summary>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    public static WorkspaceIdentityRegistry? Read(string text)
    {
        using var json = JsonDocument.Parse(text, new() { AllowTrailingCommas = false });
        if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
        var version = Text(json.RootElement, "version");
        if (version is not ("1.0" or "1.1")) return null;
        if (!json.RootElement.TryGetProperty("documents", out var documents) || documents.ValueKind != JsonValueKind.Object) return null;

        var identities = ImmutableDictionary.CreateBuilder<LogicalPath, ImmutableArray<string>>();
        var definitions = ImmutableDictionary.CreateBuilder<LogicalPath, ImmutableArray<string>>();
        foreach (var document in documents.EnumerateObject())
        {
            if (!LogicalPath.TryCreate(document.Name, out var path)) continue;
            if (document.Value.ValueKind != JsonValueKind.Array) return null;
            var entries = document.Value.EnumerateArray().Select(entry => ReadEntry(entry, version)).ToArray();
            if (entries.Any(entry => entry.Id is null || (version == "1.1" && string.IsNullOrWhiteSpace(entry.Definition)))) return null;
            identities[path] = [.. entries.Select(entry => entry.Id!)];
            if (version == "1.1") definitions[path] = [.. entries.Select(entry => entry.Definition!)];
        }
        return new(version, identities.ToImmutable()) { Definitions = definitions.ToImmutable() };
    }

    /// <summary>Writes one identity on each line, in a stable order, so that a change is easy to review and to merge.</summary>
    public static string Write(WorkspaceIdentityRegistry registry)
    {
        var text = new StringBuilder($"{{\n  \"version\": \"{registry.Version}\",\n  \"documents\": {{");
        var separator = "\n";
        foreach (var (path, identities) in registry.Documents.OrderBy(item => item.Key.Value, StringComparer.Ordinal))
        {
            var entries = identities.Zip(registry.Definitions[path], (id, definition) => $"      {{ \"id\": {Json(id)}, \"definition\": {Json(definition)} }}");
            text.Append(separator).Append($"    {Json(path.Value)}: [\n{string.Join(",\n", entries)}\n    ]");
            separator = ",\n";
        }
        return text.Append("\n  }\n}\n").ToString();
    }

    private static (string? Id, string? Definition) ReadEntry(JsonElement entry, string version) => (version, entry.ValueKind) switch
    {
        ("1.0", JsonValueKind.String) => (entry.GetString(), null),
        ("1.1", JsonValueKind.Object) => (Text(entry, "id"), Text(entry, "definition")),
        _ => (null, null),
    };

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Json(string value) => JsonSerializer.Serialize(value, Readable);
}
