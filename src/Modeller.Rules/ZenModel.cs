using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GoRules.ZenEngine;
using Modeller.Contexts;
using Modeller.Model;

namespace Modeller.Rules;

/// <summary>
/// One JDM document, loaded into GoRules Zen. This is the only type that uses Zen. It has no request
/// state, so concurrent evaluations are safe. Zen's own finalizers release the native memory, so a
/// shared plan needs no owner that disposes it.
/// </summary>
internal sealed class ZenModel
{
    private static readonly ZenEngine Engine = new(loader: null, customNode: null);
    private readonly ZenDecision decision;

    private ZenModel(ZenDecision decision) => this.decision = decision;

    /// <summary>The exact Zen version, which can affect results and is thus part of a plan's identity.</summary>
    public static string EngineVersion { get; } =
        $"zen/{typeof(ZenEngine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0]}";

    public static ZenModel Load(string jdm) => new(Engine.CreateDecision(new JsonBuffer(jdm)));

    /// <summary>
    /// Gives the output object of the document, or null when Zen fails. Zen accepts no cancellation
    /// token, so a started evaluation always runs to its end.
    /// </summary>
    public async Task<JsonElement?> EvaluateAsync(IEnumerable<KeyValuePair<SemanticId, bool>> facts)
    {
        var input = new JsonObject(facts.Select(fact =>
            KeyValuePair.Create(Jdm.FactName(fact.Key), (JsonNode?)JsonValue.Create(fact.Value))));
        try
        {
            var response = await decision.Evaluate(new JsonBuffer(input.ToJsonString()), options: null).ConfigureAwait(false);
            var output = JsonElement.Parse(response.Result.Value);
            return output.ValueKind is JsonValueKind.Object ? output : null;
        }
        catch (ZenException)
        {
            // The message can contain fact values, so it must not reach a result.
            return null;
        }
    }
}
