using System.Collections.Immutable;

namespace Modeller.Parsing;

/// <summary>Checks that explain a mistake to the author: what is wrong, where it is, and what is allowed there.</summary>
public static partial class RmlCompiler
{
    private const int MaximumDiagnostics = 100;

    private static readonly Dictionary<string, string[]> RequiredStatements = new(StringComparer.Ordinal)
    {
        ["context"] = ["version"],
        ["field"] = ["type"],
        ["relationship"] = ["target", "cardinality"],
        ["member"] = ["value"],
        ["fact"] = ["type"],
        ["rule"] = ["when", "conclusion"],
        ["behaviour"] = ["for"],
        ["transition"] = ["lifecycle", "from", "to", "outcome"],
    };

    /// <summary>Spellings that the compiler accepts, but that completion and messages do not offer.</summary>
    private static readonly string[] FieldTypeAliases = ["string", "bool", "integer", "uuid", "decimal"];
    private static readonly string[] NamedFieldTypes = ["enumeration", "entity", "value"];

    /// <summary>Checks each statement on its own, so that one mistake does not hide the next one.</summary>
    private static IEnumerable<ParseDiagnostic> CheckStatements(IEnumerable<Node> nodes, string? parent = null)
    {
        foreach (var node in nodes)
        {
            if (CheckValue(node, parent) is { } diagnostic) yield return diagnostic;
            // The parent decides: a 'fact' in a 'when' is a reference, and it has no statements of its own.
            if (!RmlGrammar.OpensBlock(node.Keyword, parent)) continue;
            foreach (var keyword in RequiredStatements.GetValueOrDefault(node.Keyword, []))
            {
                var statements = node.Children.Where(child => child.Keyword == keyword).ToArray();
                if (statements.Length == 0) yield return MissingStatement(node, keyword);
                foreach (var duplicate in statements.Skip(1)) yield return DuplicateStatement(node, duplicate);
            }
            foreach (var nested in CheckStatements(node.Children, node.Keyword)) yield return nested;
        }
    }

    private static ParseDiagnostic MissingStatement(Node node, string keyword) =>
        new("rml.statement.required", $"'{node.Keyword}' requires '{keyword}'.", Span(node));

    private static ParseDiagnostic DuplicateStatement(Node node, Node duplicate) =>
        new("rml.statement.duplicate", $"'{node.Keyword}' can have only one '{duplicate.Keyword}'.", Span(duplicate));

    private static ParseDiagnostic? CheckValue(Node node, string? parent) => (parent, node.Keyword) switch
    {
        ("field", "type") => CheckFieldType(node),
        ("fact", "type") => CheckFixedValue(node, "fact", "rml.fact.type-unknown", "a fact type"),
        ("relationship", "cardinality") => CheckFixedValue(node, "relationship", "rml.relationship.cardinality-unknown", "a cardinality"),
        ("rule", "when") when !node.Value.Equals("all", StringComparison.OrdinalIgnoreCase) => UnsupportedExpression(node),
        _ => null,
    };

    private static ParseDiagnostic UnsupportedExpression(Node node) =>
        new("rml.expression.unsupported", "RML 1.0 supports only 'when all'.", Span(node));

    private static ParseDiagnostic? CheckFixedValue(Node node, string parent, string code, string description)
    {
        var allowed = RmlGrammar.AllowedValues(parent, node.Keyword);
        return allowed.Contains(node.Value, StringComparer.OrdinalIgnoreCase)
            ? null
            : new(code, $"'{node.Value}' is not {description}.{Suggestion(node.Value, allowed)} Use {string.Join(", ", allowed)}.", Span(node));
    }

    private static ParseDiagnostic? CheckFieldType(Node node)
    {
        const string code = "rml.field.type-unknown";
        if (NamedFieldTypes.Contains(node.Value, StringComparer.Ordinal))
            return new(code, $"'{node.Value}' needs a name. Example: type {node.Value} \"Name\".", Span(node));
        if (NamedFieldTypes.Any(kind => node.Value.StartsWith(kind + " ", StringComparison.Ordinal))) return null;

        var name = node.Value.Split('(')[0];
        if (name.Equals("decimal", StringComparison.OrdinalIgnoreCase) && name.Length < node.Value.Length)
            return IsDecimalWithPrecision(node.Value)
                ? null
                : new(code, $"'{node.Value}' is not a valid decimal type. Write the total number of digits, then the digits after the decimal point, with no spaces. Example: decimal(12,2).", Span(node));

        var allowed = RmlGrammar.AllowedValues("field", "type");
        string[] accepted = [.. allowed, .. FieldTypeAliases];
        return accepted.Contains(node.Value, StringComparer.OrdinalIgnoreCase)
            ? null
            : new(code, $"'{node.Value}' is not a field type.{Suggestion(node.Value, accepted)} Use {string.Join(", ", allowed)}.", Span(node));
    }

    private static bool IsDecimalWithPrecision(string value)
    {
        var match = DecimalType().Match(value);
        return match.Success && int.TryParse(match.Groups["precision"].Value, out var precision) &&
            int.TryParse(match.Groups["scale"].Value, out var scale) && precision >= 1 && scale <= precision;
    }

    /// <summary>Explains a statement that its parent block does not accept.</summary>
    private static ParseDiagnostic UnexpectedStatement(string keyword, Node? parent, bool startsNewDeclaration, SourceSpan line)
    {
        var allowed = RmlGrammar.AllowedStatements(parent?.Keyword);
        var suggestion = Suggestion(keyword, parent is null ? allowed : [.. allowed, "end"]);
        var advice = startsNewDeclaration ? $" Add 'end' to close the '{parent!.Keyword}' block that starts at line {parent.Line}."
            : suggestion.Length > 0 ? suggestion
            : allowed.IsEmpty ? " This block takes no statements."
            : $" Use {string.Join(", ", allowed)}.";
        return new("rml.statement.unexpected", $"'{keyword}' is not valid inside '{parent?.Keyword ?? "the document root"}'.{advice}", line);
    }

    /// <summary>" Did you mean 'x'?" for a probable spelling mistake, or an empty string.</summary>
    private static string Suggestion(string word, IEnumerable<string> candidates)
    {
        var nearest = candidates.Select(candidate => (Candidate: candidate, Distance: EditDistance(word.ToLowerInvariant(), candidate)))
            .OrderBy(item => item.Distance).FirstOrDefault();
        return nearest.Candidate is not null && nearest.Distance <= 2 && nearest.Distance * 2 < word.Length
            ? $" Did you mean '{nearest.Candidate}'?"
            : string.Empty;
    }

    /// <summary>The number of single-character changes between two words (Levenshtein distance).</summary>
    private static int EditDistance(string left, string right)
    {
        // A large difference in length is never a spelling mistake, and this also limits the work for a very long word.
        if (Math.Abs(left.Length - right.Length) > 2) return int.MaxValue / 2;
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        for (var row = 1; row <= left.Length; row++)
        {
            var current = new int[right.Length + 1];
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
            {
                var substitution = previous[column - 1] + (left[row - 1] == right[column - 1] ? 0 : 1);
                current[column] = Math.Min(substitution, Math.Min(previous[column], current[column - 1]) + 1);
            }
            previous = current;
        }
        return previous[^1];
    }

    /// <summary>The mistakes explain a failed build better than the general message, which has no location.</summary>
    private static ImmutableArray<ParseDiagnostic> MistakesOrInvalidSource(List<ParseDiagnostic> mistakes) =>
        mistakes.Count > 0
            ? InDocumentOrder(mistakes)
            : [new("rml.source.invalid", "RML source is malformed or incomplete.", null)];

    /// <summary>Removes repeats, then puts the diagnostics in document order.</summary>
    private static ImmutableArray<ParseDiagnostic> InDocumentOrder(IEnumerable<ParseDiagnostic> diagnostics) =>
        [.. diagnostics.Distinct()
            .OrderBy(item => item.Location?.Document, StringComparer.Ordinal).ThenBy(item => item.Location?.Line)
            .Take(MaximumDiagnostics)];
}
