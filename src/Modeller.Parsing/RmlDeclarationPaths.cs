using System.Collections.Immutable;

namespace Modeller.Parsing;

public static partial class RmlCompiler
{
    /// <summary>Names every declaration that has an identity, in the order of <see cref="HarvestIdentities"/>. A nested
    /// declaration starts with its parents, for example "entity Order / lifecycle Order lifecycle / stage Draft".</summary>
    public static ImmutableArray<string> DeclarationPaths(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var paths = ImmutableArray.CreateBuilder<string>();
        var open = new Stack<(string Keyword, string Path)>();
        foreach (var line in source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words[0].StartsWith('#')) continue;
            if (words is ["end"]) { open.TryPop(out _); continue; }

            var parent = open.TryPeek(out var enclosing) ? enclosing : default;
            var path = parent.Path is null ? string.Join(' ', words) : $"{parent.Path} / {string.Join(' ', words)}";
            if (IdentityDeclarations.Contains(words[0]) && !(words.Length > 1 && words[1].StartsWith('"'))) paths.Add(path);
            if (RmlGrammar.OpensBlock(words[0], parent.Keyword)) open.Push((words[0], path));
        }
        return paths.ToImmutable();
    }
}
