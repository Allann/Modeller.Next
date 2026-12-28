using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Modeller.Rendering;

/// <summary>
/// Finds names in rendered C# that the compiler does not accept because two definitions became the same name.
/// The check reads the rendered files, not the model, because each template pack selects its own namespaces:
/// an entity and a rule can have the same type name in one pack and be separate in a different pack.
/// It ignores source that it cannot judge with certainty: partial, file-local and generic types, and files
/// that do not have a file-scoped namespace.
/// </summary>
internal static partial class CSharpNameClashes
{
    public static ImmutableArray<RenderingDiagnostic> Find(IEnumerable<ProposedOutputArtifact> artifacts)
    {
        var types = artifacts
            .Where(artifact => artifact.LogicalPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .SelectMany(Types)
            .ToArray();
        return [.. DuplicateTypes(types), .. types.SelectMany(MethodClashes)];
    }

    private static IEnumerable<RenderingDiagnostic> DuplicateTypes(IEnumerable<GeneratedType> types) => types
        .Where(type => type.CanClash)
        .GroupBy(type => $"{type.Namespace}.{type.Name}", StringComparer.Ordinal)
        .Where(group => group.Count() > 1)
        .Select(group => new RenderingDiagnostic("rendering.csharp.type-name-clash",
            $"The C# type '{group.Key}' is generated more than once, by {string.Join(" and ", group.Select(type => $"'{type.ArtifactId}'").Distinct(StringComparer.Ordinal))}. " +
            "Rename one of the definitions, or change the template pack."));

    private static IEnumerable<RenderingDiagnostic> MethodClashes(GeneratedType type) => MethodDeclaration()
        .Matches(type.Body)
        .Select(match => match.Groups["name"].Value)
        .Distinct(StringComparer.Ordinal)
        .Where(method => method == type.Name || UsesAsType(type.Body, method))
        .Select(method => new RenderingDiagnostic("rendering.csharp.method-name-clash",
            $"The C# method '{method}' in '{type.ArtifactId}' has the same name as {(method == type.Name ? "its class" : "a type that the class uses")}. " +
            "Rename one of the definitions, or change the template pack."));

    /// <summary>In a class with a method X, C# reads "X.Member" as the method and not as the type X.</summary>
    private static bool UsesAsType(string body, string method) =>
        MemberAccess().Matches(body).Any(match => match.Groups["name"].Value == method);

    private static IEnumerable<GeneratedType> Types(ProposedOutputArtifact artifact)
    {
        var source = CommentOrString().Replace(artifact.Content, "\"\"");
        var namespaces = FileScopedNamespace().Matches(source);
        if (namespaces.Count != 1) yield break;

        var declarations = TypeDeclaration().Matches(source).Where(match => IsTopLevel(source, match.Index)).ToArray();
        for (var index = 0; index < declarations.Length; index++)
        {
            var declaration = declarations[index];
            var end = index + 1 < declarations.Length ? declarations[index + 1].Index : source.Length;
            var canClash = !declaration.Groups["generic"].Success
                && !declaration.Groups["modifier"].Captures.Any(modifier => modifier.Value is "partial" or "file");
            yield return new(artifact.ArtifactId, namespaces[0].Groups["name"].Value, declaration.Groups["name"].Value,
                source[declaration.Index..end], canClash);
        }
    }

    private static bool IsTopLevel(string source, int index)
    {
        var before = source.AsSpan(0, index);
        return before.Count('{') == before.Count('}');
    }

    private sealed record GeneratedType(string ArtifactId, string Namespace, string Name, string Body, bool CanClash);

    [GeneratedRegex("""//[^\n]*|/\*.*?\*/|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])'""", RegexOptions.Singleline)]
    private static partial Regex CommentOrString();

    [GeneratedRegex(@"^[ \t]*namespace[ \t]+(?<name>[\w.]+)[ \t]*;", RegexOptions.Multiline)]
    private static partial Regex FileScopedNamespace();

    [GeneratedRegex(@"^[ \t]*(?:(?<modifier>public|internal|file|sealed|abstract|static|partial|readonly|ref|unsafe)[ \t]+)*(?:record[ \t]+(?:class|struct)|record|class|struct|interface|enum)[ \t]+(?<name>\w+)[ \t]*(?<generic><)?", RegexOptions.Multiline)]
    private static partial Regex TypeDeclaration();

    [GeneratedRegex(@"^[ \t]+(?:(?:public|private|protected|internal|static|async|virtual|override|sealed|abstract)[ \t]+)+(?!(?:record|class|struct|interface|enum|delegate)\b)[\w<>?,.\[\]]+[ \t]+(?<name>\w+)[ \t]*\(", RegexOptions.Multiline)]
    private static partial Regex MethodDeclaration();

    [GeneratedRegex(@"(?<![\w.])(?<name>\w+)\.\w")]
    private static partial Regex MemberAccess();
}
