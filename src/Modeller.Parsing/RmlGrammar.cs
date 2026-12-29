using System.Collections.Immutable;

namespace Modeller.Parsing;

public sealed record RmlDeclaredSymbol(string Name, string Kind);
/// <param name="Documentation">Markdown help for a keyword, or null.</param>
/// <param name="Snippet">A full block with TextMate placeholders, or null when only <paramref name="InsertText"/> is correct.</param>
public sealed record RmlCompletionCandidate(
    string Label, string Kind, string Detail, string InsertText, int ReplacementStartColumn,
    string? Documentation = null, string? Snippet = null);

public static class RmlGrammar
{
    private static readonly ImmutableDictionary<string, ImmutableArray<string>> Statements =
        new Dictionary<string, ImmutableArray<string>>(StringComparer.Ordinal)
        {
            [""] = ["rml", "context", "entity", "enumeration", "fact", "rule", "behaviour"],
            ["context"] = ["version", "import"],
            ["import"] = ["from"],
            ["entity"] = ["lifecycle", "field", "relationship", "owner"],
            ["lifecycle"] = ["stage"],
            ["field"] = ["type", "optional", "stage"],
            ["relationship"] = ["target", "cardinality", "optional", "stage"],
            ["enumeration"] = ["member"],
            ["member"] = ["value"],
            ["fact"] = ["type", "export"],
            ["rule"] = ["input", "when", "conclusion", "finding", "export"],
            ["when"] = ["fact"],
            ["behaviour"] = ["for", "requires", "outcome", "transition", "event", "effect"],
            ["transition"] = ["lifecycle", "from", "to", "outcome"],
        }.ToImmutableDictionary(StringComparer.Ordinal);

    public static ImmutableArray<string> AllowedStatements(string? parent) =>
        Statements.GetValueOrDefault(parent ?? "", []);

    public static bool IsAllowedStatement(string keyword, string? parent) =>
        AllowedStatements(parent).Contains(keyword, StringComparer.Ordinal);

    /// <summary>Whether a statement opens a block that needs 'end'. The parent decides: 'outcome' opens a
    /// block in a behaviour, but it is a reference in a transition.</summary>
    public static bool OpensBlock(string keyword, string? parent) =>
        BlockOpeningKeywords.TryGetValue(parent ?? "", out var opening) && opening.Contains(keyword);

    /// <summary>The keyword of the block that contains the given line, or null at the document root. The source
    /// can be incomplete, because the author is typing: a statement that is valid only at the root closes
    /// earlier blocks that have no 'end'.</summary>
    public static string? ParentAt(string source, int oneBasedLine)
    {
        var stack = new Stack<string>();
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var index = 0; index < Math.Min(oneBasedLine - 1, lines.Length); index++)
        {
            var text = lines[index].Trim();
            if (text.Length == 0 || text.StartsWith('#')) continue;
            if (text == "end") { if (stack.Count > 0) stack.Pop(); continue; }
            var keyword = text.Split(' ', 2)[0];
            var parent = stack.TryPeek(out var open) ? open : null;
            if (!IsAllowedStatement(keyword, parent) && OpensBlock(keyword, null))
            {
                stack.Clear();
                parent = null;
            }
            if (OpensBlock(keyword, parent)) stack.Push(keyword);
        }
        return stack.TryPeek(out var enclosing) ? enclosing : null;
    }

    private static readonly Dictionary<string, string[]> BlockOpeningKeywords = new(StringComparer.Ordinal)
    {
        [""] = ["context", "entity", "enumeration", "fact", "rule", "behaviour"],
        ["context"] = ["import"],
        ["entity"] = ["lifecycle", "field", "relationship"],
        ["enumeration"] = ["member"],
        ["rule"] = ["when", "conclusion"],
        ["behaviour"] = ["outcome", "transition", "event", "effect"],
    };

    /// <summary>The fixed values that a statement accepts, with the text that completion shows for each one.</summary>
    private static readonly Dictionary<(string Parent, string Statement), (string Value, string Detail)[]> FixedValues = new()
    {
        [("field", "type")] =
        [
            ("text", "Words or characters."),
            ("boolean", "True or false."),
            ("date", "A calendar date without a time."),
            ("time", "A time of day without a date."),
            ("datetime", "A date and time without a time zone offset."),
            ("datetimeoffset", "A date and time with a time zone offset."),
            ("decimal(12,2)", "A decimal number: 12 digits in total, 2 of them after the decimal point."),
            ("int32", "A whole number. Use this size unless you need a different one."),
            ("int64", "A very large whole number."),
            ("int16", "A small whole number."),
            ("byte", "A whole number from 0 to 255."),
            ("identifier", "A unique identifier."),
            ("coordinate", "A geographic position."),
            ("enumeration", "One choice from a fixed list. Add the name of the enumeration in quotation marks."),
            ("entity", "A reference to an entity. Add the name of the entity in quotation marks."),
        ],
        [("fact", "type")] =
        [
            ("truth", "True or false."),
            ("text", "Words or characters."),
            ("number", "A number."),
            ("date", "A calendar date."),
        ],
        [("relationship", "cardinality")] =
        [
            ("one", "A link to one entity."),
            ("many", "A link to any number of entities."),
        ],
        [("rule", "when")] = [("all", "Every fact in the block must be true.")],
    };

    /// <summary>The fixed values that a statement accepts, or none when the author chooses the value.</summary>
    public static ImmutableArray<string> AllowedValues(string parent, string statement) =>
        [.. FixedValues.GetValueOrDefault((parent, statement), []).Select(item => item.Value)];

    public static ImmutableArray<RmlCompletionCandidate> Complete(
        IEnumerable<SourceDocument> documents,
        string activeDocument,
        int oneBasedLine,
        int oneBasedColumn,
        CancellationToken cancellationToken = default)
    {
        var documentArray = documents.ToArray();
        var source = documentArray.FirstOrDefault(item => item.Name == activeDocument)?.Content ?? string.Empty;
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var line = lines.ElementAtOrDefault(Math.Max(0, oneBasedLine - 1)) ?? string.Empty;
        var before = line[..Math.Min(Math.Max(0, oneBasedColumn - 1), line.Length)];
        var trimmed = before.TrimStart();
        var indentation = before.Length - trimmed.Length;
        var separator = trimmed.IndexOf(' ');
        var statement = separator < 0 ? trimmed : trimmed[..separator];
        var parent = ParentAt(source, oneBasedLine);
        var referenceKind = ReferenceKind(statement, parent, trimmed);

        IEnumerable<RmlCompletionCandidate> candidates;
        if (referenceKind is not null)
        {
            var quote = before.LastIndexOf('"');
            var hasOpenQuote = quote >= 0 && before[(quote + 1)..].IndexOf('"') < 0;
            var prefixStart = hasOpenQuote ? quote + 1 : before.LastIndexOf(' ') + 1;
            var prefix = before[prefixStart..];
            candidates = Declarations(documentArray, cancellationToken)
                .Where(item => item.Kind == referenceKind && item.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(item => new RmlCompletionCandidate(
                    item.Name, item.Kind, $"Reference the {Words(item.Kind)} '{item.Name}' from this workspace.",
                    hasOpenQuote ? item.Name : $"\"{item.Name}\"", prefixStart + 1));
        }
        else if (separator >= 0)
        {
            // The keyword is complete, so only a fixed value can follow. Other statements take a name that the author chooses.
            var typed = trimmed[(separator + 1)..].TrimStart();
            candidates = FixedValues.GetValueOrDefault((parent ?? "", statement), [])
                .Where(item => item.Value.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                .Select(item => new RmlCompletionCandidate(
                    item.Value, "keyword", item.Detail, item.Value, before.Length - typed.Length + 1));
        }
        else
        {
            var prefix = statement;
            var isRestOfLineEmpty = string.IsNullOrWhiteSpace(line[before.Length..]);
            candidates = AllowedStatements(parent)
                .Where(item => item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(item => KeywordCandidate(item, parent, indentation + 1, isRestOfLineEmpty));
        }

        return candidates.DistinctBy(item => (item.Kind, item.Label))
            .OrderBy(item => item.Label, StringComparer.OrdinalIgnoreCase).ToImmutableArray();
    }

    private static RmlCompletionCandidate KeywordCandidate(string keyword, string? parent, int startColumn, bool canInsertBlock)
    {
        var help = RmlKeywordCatalog.Find(parent, keyword);
        return new(keyword, "keyword", help?.Purpose ?? $"Valid inside {parent ?? "the document root"}.", keyword, startColumn,
            help?.ToMarkdown(), canInsertBlock ? help?.Snippet : null);
    }

    public static ImmutableArray<RmlDeclaredSymbol> Declarations(
        IEnumerable<SourceDocument> documents,
        CancellationToken cancellationToken = default)
    {
        var symbols = ImmutableArray.CreateBuilder<RmlDeclaredSymbol>();
        foreach (var document in documents.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            foreach (var raw in document.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = raw.Trim();
                if (text.Length == 0 || text.StartsWith('#')) continue;
                var separator = text.IndexOf(' ');
                if (separator < 0) continue;
                var keyword = text[..separator];
                if (!DeclarationKinds.TryGetValue(keyword, out var kind)) continue;
                var name = text[(separator + 1)..].Trim().Trim('"');
                if (name.Length > 0) symbols.Add(new(name, kind));
            }
        }
        return symbols.Distinct().OrderBy(item => item.Kind, StringComparer.Ordinal)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToImmutableArray();
    }

    private static string? ReferenceKind(string statement, string? parent, string trimmed) =>
        parent == "field" && statement == "type"
            ? FieldTypeReferenceKind(trimmed)
            : parent is not null && ReferenceKinds.TryGetValue((parent, statement), out var kind) ? kind : null;

    private static string? FieldTypeReferenceKind(string trimmed) =>
        trimmed.StartsWith("type enumeration ", StringComparison.Ordinal) ? "Enumeration" :
        trimmed.StartsWith("type entity ", StringComparison.Ordinal) ? "Entity" : null;

    private static readonly Dictionary<(string Parent, string Statement), string> ReferenceKinds = new()
    {
        [("behaviour", "for")] = "Entity",
        [("behaviour", "requires")] = "Rule",
        [("transition", "lifecycle")] = "Lifecycle",
        [("transition", "from")] = "LifecycleStage",
        [("transition", "to")] = "LifecycleStage",
        [("transition", "outcome")] = "Outcome",
        [("relationship", "target")] = "Entity",
        [("field", "stage")] = "LifecycleStage",
        [("relationship", "stage")] = "LifecycleStage",
        [("entity", "owner")] = "Entity",
        [("import", "from")] = "Context",
        [("rule", "input")] = "Fact",
        [("rule", "finding")] = "Fact",
        [("when", "fact")] = "Fact",
    };

    private static string Words(string value) => string.Concat(value.Select((character, index) =>
        index > 0 && char.IsUpper(character) ? $" {char.ToLowerInvariant(character)}" : char.ToLowerInvariant(character).ToString()));

    private static readonly ImmutableDictionary<string, string> DeclarationKinds =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["context"] = "Context", ["entity"] = "Entity", ["lifecycle"] = "Lifecycle",
            ["stage"] = "LifecycleStage", ["field"] = "Field", ["relationship"] = "Relationship",
            ["enumeration"] = "Enumeration", ["member"] = "EnumerationMember", ["fact"] = "Fact",
            ["rule"] = "Rule", ["conclusion"] = "Conclusion", ["behaviour"] = "Behaviour",
            ["outcome"] = "Outcome", ["transition"] = "Transition",
            ["event"] = "Event", ["effect"] = "Effect",
        }.ToImmutableDictionary(StringComparer.Ordinal);
}
