using System.Text.Json.Nodes;
using Modeller.Model;

namespace Modeller.Rules;

/// <summary>
/// Compiles a rule to a GoRules JSON Decision Model (JDM) document. The document asks two questions,
/// because Zen's own <c>and</c> does not report a missing fact: is the rule certainly true, and is it
/// certainly false? When Zen answers no to both, a fact that can change the conclusion is missing.
/// </summary>
internal static class RuleJdmCompiler
{
    public const string TrueKey = "isTrue";
    public const string FalseKey = "isFalse";

    public static string Compile(RuleDefinition rule)
    {
        var expression = rule.Expression
            ?? throw new ArgumentException("A rule without an expression cannot be compiled.", nameof(rule));
        var document = new JsonObject
        {
            ["nodes"] = new JsonArray(
                Node("input", "inputNode"),
                Node("rule", "expressionNode", new JsonObject
                {
                    ["expressions"] = new JsonArray(
                        Output(TrueKey, CertainlyTrue(expression)),
                        Output(FalseKey, CertainlyFalse(expression)))
                }),
                Node("output", "outputNode")),
            ["edges"] = new JsonArray(Edge("input", "rule"), Edge("rule", "output"))
        };
        return document.ToJsonString();
    }

    /// <summary>The name of a fact inside JDM. Zen names cannot contain the dashes of a semantic ID.</summary>
    public static string FactName(SemanticId id) => $"fact_{id.Value:N}";

    // A missing fact equals neither true nor false in Zen.
    private static string CertainlyTrue(RuleExpression expression) => expression switch
    {
        FactExpression fact => $"{FactName(fact.Fact.TargetId)} == true",
        AndExpression { Operands.IsEmpty: true } => "true",
        AndExpression and => $"({string.Join(" and ", and.Operands.Select(CertainlyTrue))})",
        _ => throw Unsupported(expression)
    };

    private static string CertainlyFalse(RuleExpression expression) => expression switch
    {
        FactExpression fact => $"{FactName(fact.Fact.TargetId)} == false",
        AndExpression { Operands.IsEmpty: true } => "false",
        AndExpression and => $"({string.Join(" or ", and.Operands.Select(CertainlyFalse))})",
        _ => throw Unsupported(expression)
    };

    private static NotSupportedException Unsupported(RuleExpression expression) =>
        new($"The rule expression '{expression.GetType().Name}' has no JDM form.");

    private static JsonObject Node(string id, string type, JsonObject? content = null)
    {
        var node = new JsonObject { ["id"] = id, ["type"] = type, ["name"] = id };
        if (content is not null) node["content"] = content;
        return node;
    }

    private static JsonObject Output(string key, string expression) =>
        new() { ["id"] = key, ["key"] = key, ["value"] = expression };

    private static JsonObject Edge(string source, string target) =>
        new() { ["id"] = $"{source}-{target}", ["type"] = "edge", ["sourceId"] = source, ["targetId"] = target };
}
