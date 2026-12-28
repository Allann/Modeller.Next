using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Modeller.Api.OpenApi;

/// <summary>Writes each <see cref="PermittedValuesAttribute"/> to the schema of its property as <c>enum</c>.</summary>
public sealed class PermittedValuesSchemaTransformer : IOpenApiSchemaTransformer
{
    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        var attributes = context.JsonPropertyInfo?.AttributeProvider?.GetCustomAttributes(typeof(PermittedValuesAttribute), inherit: false);
        if (attributes is [PermittedValuesAttribute permitted])
            schema.Enum = [.. permitted.Values.Select(value => (JsonNode)JsonValue.Create(value))];
        return Task.CompletedTask;
    }
}
