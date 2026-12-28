using System.Text.Json.Nodes;
using Modeller.Model;

namespace Modeller.Rules;

/// <summary>The parts that every compiled GoRules JSON Decision Model (JDM) document has.</summary>
internal static class Jdm
{
    /// <summary>The name of a fact inside JDM. Zen names cannot contain the dashes of a semantic ID.</summary>
    public static string FactName(SemanticId id) => $"fact_{id.Value:N}";

    /// <summary>A document that sends the input to each step and merges the results of the steps.</summary>
    public static string Document(params JsonObject[] steps)
    {
        var ids = steps.Select(step => step["id"]!.GetValue<string>()).ToArray();
        return new JsonObject
        {
            ["nodes"] = new JsonArray([Node("input", "inputNode"), .. steps, Node("output", "outputNode")]),
            ["edges"] = new JsonArray([.. ids.Select(id => Edge("input", id)), .. ids.Select(id => Edge(id, "output"))])
        }.ToJsonString();
    }

    public static JsonObject Node(string id, string type, JsonObject? content = null)
    {
        var node = new JsonObject { ["id"] = id, ["type"] = type, ["name"] = id };
        if (content is not null) node["content"] = content;
        return node;
    }

    private static JsonObject Edge(string source, string target) =>
        new() { ["id"] = $"{source}-{target}", ["type"] = "edge", ["sourceId"] = source, ["targetId"] = target };
}
