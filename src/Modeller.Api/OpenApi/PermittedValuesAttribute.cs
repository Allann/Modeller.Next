namespace Modeller.Api.OpenApi;

/// <summary>
/// Names the values that a string property of a DTO can have, so the OpenAPI document states them and
/// a generated client gets a closed type instead of <c>string</c>. This only adds to the document: it
/// does not change serialization and it does not validate a request.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class PermittedValuesAttribute(params string[] values) : Attribute
{
    /// <summary>For a property that is mapped from an enum with <c>ToString()</c>.</summary>
    public PermittedValuesAttribute(Type enumType) : this(Enum.GetNames(enumType)) { }

    public IReadOnlyList<string> Values { get; } = values;
}
