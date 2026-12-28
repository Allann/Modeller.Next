using System.Text.Json.Nodes;
using Modeller.Model;

namespace Modeller.Contexts;

/// <summary>
/// Compiles a rule to a GoRules JSON Decision Model (JDM) document. The document asks two questions,
/// because Zen's own <c>and</c> does not report a missing fact: is the rule certainly true, and is it
/// certainly false? When Zen answers no to both, a fact that can change the conclusion is missing.
/// </summary>
internal static class RuleJdmCompiler
{
    public const string TrueKey = "isTrue";
    public const string FalseKey = "isFalse";

    public static JsonObject Compile(RuleDefinition rule)
    {
        var expression = rule.Expression
            ?? throw new ArgumentException("A rule without an expression cannot be compiled.", nameof(rule));
        return Jdm.Document(Jdm.Node("rule", "expressionNode", new JsonObject
        {
            ["expressions"] = new JsonArray(
                Output(TrueKey, CertainlyTrue(expression)),
                Output(FalseKey, CertainlyFalse(expression)))
        }));
    }

    // A missing fact equals neither true nor false in Zen.
    private static string CertainlyTrue(RuleExpression expression) => expression switch
    {
        FactExpression fact => $"{Jdm.FactName(fact.Fact.TargetId)} == true",
        AndExpression { Operands.IsEmpty: true } => "true",
        AndExpression and => $"({string.Join(" and ", and.Operands.Select(CertainlyTrue))})",
        _ => throw Unsupported(expression)
    };

    private static string CertainlyFalse(RuleExpression expression) => expression switch
    {
        FactExpression fact => $"{Jdm.FactName(fact.Fact.TargetId)} == false",
        AndExpression { Operands.IsEmpty: true } => "false",
        AndExpression and => $"({string.Join(" or ", and.Operands.Select(CertainlyFalse))})",
        _ => throw Unsupported(expression)
    };

    private static NotSupportedException Unsupported(RuleExpression expression) =>
        new($"The rule expression '{expression.GetType().Name}' has no JDM form.");

    private static JsonObject Output(string key, string expression) =>
        new() { ["id"] = key, ["key"] = key, ["value"] = expression };
}
