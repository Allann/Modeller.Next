using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GoRules.ZenEngine;
using Modeller.Model;

namespace Modeller.Rules;

internal enum RuleAnswer
{
    True,
    False,

    /// <summary>The supplied facts do not decide the rule.</summary>
    Undetermined,

    /// <summary>Zen reported an error, or an answer that does not follow the compiled document.</summary>
    EngineFailed
}

/// <summary>
/// One rule, loaded into GoRules Zen. This is the only type that uses Zen. It has no request state, so
/// concurrent evaluations are safe. Zen's own finalizers release the native memory, so a shared plan
/// needs no owner that disposes it.
/// </summary>
internal sealed class ZenRule
{
    private static readonly ZenEngine Engine = new(loader: null, customNode: null);
    private readonly ZenDecision decision;

    private ZenRule(ZenDecision decision) => this.decision = decision;

    /// <summary>The exact Zen version, which can affect results and is thus part of a plan's identity.</summary>
    public static string EngineVersion { get; } =
        $"zen/{typeof(ZenEngine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0]}";

    public static ZenRule Load(string jdm) => new(Engine.CreateDecision(new JsonBuffer(jdm)));

    /// <summary>Zen accepts no cancellation token, so a started evaluation always runs to its end.</summary>
    public async Task<RuleAnswer> EvaluateAsync(IEnumerable<KeyValuePair<SemanticId, bool>> facts)
    {
        var input = new JsonObject(facts.Select(fact =>
            KeyValuePair.Create(RuleJdmCompiler.FactName(fact.Key), (JsonNode?)JsonValue.Create(fact.Value))));
        try
        {
            var response = await decision.Evaluate(new JsonBuffer(input.ToJsonString()), options: null).ConfigureAwait(false);
            return ReadAnswer(response.Result.Value);
        }
        catch (ZenException)
        {
            // The message can contain fact values, so it must not reach a result.
            return RuleAnswer.EngineFailed;
        }
    }

    private static RuleAnswer ReadAnswer(byte[] output)
    {
        using var document = JsonDocument.Parse(output);
        return (ReadBoolean(document.RootElement, RuleJdmCompiler.TrueKey), ReadBoolean(document.RootElement, RuleJdmCompiler.FalseKey)) switch
        {
            (true, false) => RuleAnswer.True,
            (false, true) => RuleAnswer.False,
            (false, false) => RuleAnswer.Undetermined,
            _ => RuleAnswer.EngineFailed
        };
    }

    private static bool? ReadBoolean(JsonElement output, string key) =>
        output.ValueKind is JsonValueKind.Object
        && output.TryGetProperty(key, out var value)
        && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
}
