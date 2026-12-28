using System.Text.Json.Nodes;
using Modeller.Model;

namespace Modeller.Rules;

/// <summary>
/// Compiles a decision table to a GoRules JSON Decision Model (JDM) document. The document has two
/// tables with the same rows, because Zen gives the same empty answer for a missing fact and for no
/// match. The first table gives the row that matches. The second gives each row that the supplied facts
/// do not exclude. Each JDM row has the semantic ID of its Modeller row and gives only that ID.
/// </summary>
internal static class DecisionJdmCompiler
{
    public const string MatchedKey = "matched";
    public const string PossibleKey = "possible";
    public const string RowKey = "row";

    public static string Compile(DecisionDefinition decision) => Jdm.Document(
        // Binding has already proved that the rows do not overlap, so "first" can find only one row.
        Table(decision, MatchedKey, "first", expected => expected ? "true" : "false"),
        // A missing fact is not equal to true or false in Zen, so it excludes no row.
        Table(decision, PossibleKey, "collect", expected => expected ? "$ != false" : "$ != true"));

    private static JsonObject Table(DecisionDefinition decision, string key, string hitPolicy, Func<bool, string> cell) =>
        Jdm.Node(key, "decisionTableNode", new JsonObject
        {
            ["hitPolicy"] = hitPolicy,
            ["outputPath"] = key,
            ["inputs"] = new JsonArray([.. decision.InputFacts.Select(fact => Jdm.FactName(fact.TargetId)).Distinct().Select(Column)]),
            ["outputs"] = new JsonArray(Column(RowKey)),
            ["rules"] = new JsonArray([.. decision.Table.Rows.Select(row => Row(row, cell))])
        });

    private static JsonObject Column(string name) => new() { ["id"] = name, ["name"] = name, ["field"] = name };

    private static JsonObject Row(DecisionRow row, Func<bool, string> cell)
    {
        var result = new JsonObject { ["_id"] = row.Id.ToString() };
        // Zen accepts each value in an empty cell, and also a missing fact.
        foreach (var condition in row.Conditions)
            result[Jdm.FactName(condition.Fact.TargetId)] = condition.Expected is { } expected ? cell(expected) : "";
        result[RowKey] = $"'{row.Id}'";
        return result;
    }
}
