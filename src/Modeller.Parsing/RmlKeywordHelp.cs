using System.Collections.Immutable;

namespace Modeller.Parsing;

/// <summary>What an author must know about one keyword. Hover, completion and the block reference pages all use this
/// text, so that a developer reads the same words everywhere.</summary>
/// <param name="Purpose">One sentence that says what the keyword is for. Completion shows only this sentence.</param>
/// <param name="UseWhen">The question about the business that this keyword answers.</param>
/// <param name="AvoidWhen">The most usual wrong use, and what to write as an alternative.</param>
/// <param name="Example">A correct example, indented as it is at the start of a line.</param>
/// <param name="Page">The block reference page that explains the keyword.</param>
/// <param name="Snippet">The full block that completion inserts, with TextMate placeholders. Null for a one-line statement.</param>
public sealed record RmlKeywordHelp(
    string Keyword, string Purpose, string? UseWhen, string? AvoidWhen, string Example, string Page, string? Snippet = null)
{
    private const string ReferenceRoot = "https://modeller.wiki/docs/reference/rml-blocks/";

    public string ToMarkdown() => string.Join("\n\n", new[]
    {
        $"**{Keyword}**: {Purpose}",
        UseWhen,
        AvoidWhen,
        $"```modeller-rml\n{Example}\n```",
        $"[Read more]({ReferenceRoot}{Page})",
    }.Where(part => part is not null));
}

public sealed record RmlKeywordHover(RmlKeywordHelp Help, int StartColumn, int EndColumn);

public static class RmlKeywordCatalog
{
    private static readonly RmlKeywordHelp Stage = new("stage",
        "Name one step in the life of an entity.",
        "Use one stage for each step that the business has a word for, such as Requested, Active and Returned.",
        "Do not use a boolean such as 'Is approved' for a step. Booleans permit combinations that do not exist in the business.",
        "stage Requested", "lifecycle");

    private static readonly RmlKeywordHelp StageScope = new("stage",
        "Limit this field or relationship to one stage of the entity.",
        "Use it when the information exists only in that stage. The field or relationship must also be optional.",
        null, "stage \"Returned\"", "field");

    private static readonly RmlKeywordHelp End = new("end",
        "Close the block that is open.", null, null, "entity Member\nend", "");

    private static readonly RmlKeywordHelp Export = new("export",
        "Let other contexts use this definition.",
        "Use it when a different context must import this definition.", null, "export", "fact");

    private static RmlKeywordHelp Optional(string page) => new("optional",
        "Permit an entity that does not have this information.",
        "Use it when the business can continue without the information. For example, a new loan has no due date.",
        null, "optional", page);

    private static readonly Dictionary<string, RmlKeywordHelp[]> Help = new(StringComparer.Ordinal)
    {
        [""] =
        [
            new("rml", "Give the version of the modelling language.", null, null, "rml 1.0", ""),
            new("context", "Give the model a name and a version.",
                "Use one context for one part of the business in which each word has one meaning.",
                "Do not make a context for each file. A context can continue in many files.",
                "context Library\n  version 1.0.0\nend", "context",
                "context ${1:Name}\n  version ${2:1.0.0}\nend"),
            new("entity", "Describe a thing that the business tracks one by one.",
                "Use it when you must tell two of them apart, although all their fields are the same. Two members can have the same name.",
                "Do not use it for a word that you choose from a fixed list. Use an enumeration for that.",
                "entity Member\n  field Name\n    type text\n  end\nend", "entity",
                "entity ${1:Name}\n  field ${2:Field name}\n    type ${3:text}\n  end\nend"),
            new("enumeration", "Describe a fixed list of choices.",
                "Use it when the answer is always one word from a list that the business knows, such as Adult or Child.",
                "Do not use it for the steps that a thing moves through. Use a lifecycle for that.",
                "enumeration Membership type\n  member Adult\n    value 1\n  end\nend", "enumeration",
                "enumeration ${1:Name}\n  member ${2:First choice}\n    value ${3:1}\n  end\nend"),
            new("fact", "Describe one piece of information that a rule needs.",
                "Use it when the business must know something before it can decide.",
                "Do not write a fact that prevents the action, such as 'Member has overdue books'. A rule needs facts that permit the action when they are true.",
                "fact Member has no overdue books\n  type truth\nend", "fact",
                "fact ${1:Name}\n  type ${2:truth}\nend"),
            new("rule", "Describe a decision that the business makes from facts.",
                "Use it when something must be true before an action can succeed. Read the rule aloud: 'When all of these are true, then ...'.",
                "Do not use it to change something. A rule only gives an answer. A behaviour makes the change.",
                "rule Check that the member can borrow\n  input \"Member has no overdue books\"\n  when all\n    fact \"Member has no overdue books\"\n  end\n  conclusion Member can borrow\n  end\nend", "rule",
                "rule ${1:Name}\n  input \"${2:Fact name}\"\n  when all\n    fact \"${2:Fact name}\"\n  end\n  conclusion ${3:Conclusion}\n  end\nend"),
            new("behaviour", "Describe something that a person or a system does to an entity.",
                "Use it for each action that the business has a verb for, such as 'Approve loan'.",
                "Do not use a technical name such as 'Update loan'. It hides which action occurs, and why.",
                "behaviour Approve loan\n  for \"Loan\"\n  outcome Loan approved\n  end\nend", "behaviour",
                "behaviour ${1:Name}\n  for \"${2:Entity name}\"\n  outcome ${3:Outcome}\n  end\nend"),
        ],
        ["context"] =
        [
            new("version", "Give the version of the model.",
                "Increase it when you release a change to the model.", null, "version 1.0.0", "context"),
            new("import", "Use a fact that a different context exports.",
                "Use it when a rule in this context needs information that a different part of the business owns.",
                "Do not declare the same fact again in this context. Then the two facts can get different meanings.",
                "import \"Member is active\"\n  from \"Membership\"\nend", "import",
                "import \"${1:Fact name}\"\n  from \"${2:Context name}\"\nend"),
        ],
        ["import"] = [new("from", "Name the context that exports the fact.", null, null, "from \"Membership\"", "import")],
        ["entity"] =
        [
            new("lifecycle", "Describe the steps that an entity moves through.",
                "Use it when the business does something different at each step.",
                "Do not use it for a choice that a person makes. Use an enumeration for that.",
                "lifecycle Loan steps\n  stage Requested\n  stage Active\n  stage Returned\nend", "lifecycle",
                "lifecycle ${1:Name}\n  stage ${2:First stage}\n  stage ${3:Next stage}\nend"),
            new("field", "Describe one thing that you must know about an entity.",
                "Use it for information that the business writes down, such as a name or a date.",
                "Do not add numbers to field names, such as 'Book 1' and 'Book 2'. Make a new entity and a relationship with cardinality many.",
                "field Due date\n  type date\n  optional\nend", "field",
                "field ${1:Name}\n  type ${2:text}\nend"),
            new("relationship", "Connect an entity to a different entity.",
                "Use it when the business says that one thing has, contains or is for a different thing.",
                "Do not copy fields from the other entity. Connect to it.",
                "relationship Borrower\n  target \"Member\"\n  cardinality one\nend", "relationship",
                "relationship ${1:Name}\n  target \"${2:Entity name}\"\n  cardinality ${3:one}\nend"),
            new("owner", "Name the parent that this entity belongs to.",
                "Use it when this entity has no meaning without its parent. A loan item has no meaning without its loan.",
                "Do not use it for each connection. A member is connected to a loan, but does not belong to it.",
                "owner \"Loan\"", "entity"),
        ],
        ["lifecycle"] = [Stage],
        ["field"] =
        [
            new("type", "Say what kind of value the field contains.", null, null, "type text", "field"),
            Optional("field"), StageScope,
        ],
        ["relationship"] =
        [
            new("target", "Name the entity that this relationship connects to.", null, null, "target \"Member\"", "relationship"),
            new("cardinality", "Say if there is one connected entity or many.", null, null, "cardinality many", "relationship"),
            Optional("relationship"), StageScope,
        ],
        ["enumeration"] =
        [
            new("member", "Add one choice to the list.",
                "Use one member for each word that a person can choose.",
                "Do not add a member such as 'None' or 'Unknown' because there is not always a value. Make the field optional.",
                "member Adult\n  value 1\nend", "member",
                "member ${1:Name}\n  value ${2:1}\nend"),
        ],
        ["member"] = [new("value", "Give the number that represents this choice in stored data.",
            "Give each member a different number, and do not change the number later.", null, "value 1", "member")],
        ["fact"] = [new("type", "Say if the fact is true or false, a text, a number or a date.", null, null, "type truth", "fact"), Export],
        ["rule"] =
        [
            new("input", "Name a fact that this rule needs.",
                "Add one input for each fact in the 'when all' block.", null, "input \"Member has no overdue books\"", "rule"),
            new("when", "List the facts that must all be true.",
                "Use it to say which facts permit the action.",
                "Do not add a fact that prevents the action. If you read the rule aloud, it must make sense.",
                "when all\n  fact \"Member has no overdue books\"\nend", "when",
                "when all\n  fact \"${1:Fact name}\"\nend"),
            new("conclusion", "Name the answer that the rule gives when all its facts are true.",
                "Use words that the business uses for the answer, such as 'Member can borrow'.",
                "Do not name an action, such as 'Approve loan'. A rule gives an answer, and a behaviour acts on it.",
                "conclusion Member can borrow\nend", "conclusion",
                "conclusion ${1:Name}\nend"),
            new("finding", "Give a reason code for a fact that is true, false or missing.",
                "Use it when a person will ask why the rule gave its answer.", null,
                "finding \"Member has no overdue books\" false loan.overdue-books", "rule"),
            Export with { Page = "rule" },
        ],
        ["when"] = [new("fact", "Name a fact that must be true.",
            "Also declare the fact in its own block, and add it as an input of the rule.", null, "fact \"Member has no overdue books\"", "when")],
        ["behaviour"] =
        [
            new("for", "Name the entity that this behaviour acts on.", null, null, "for \"Loan\"", "behaviour"),
            new("requires", "Name a rule that must give a positive answer before the behaviour can succeed.",
                "Use it when a person can ask for the action, and the business can refuse it.", null,
                "requires \"Check that the member can borrow\"", "behaviour"),
            new("outcome", "Name one way that the behaviour can end.",
                "Use one outcome for each ending that the business has a word for. A refusal is also an outcome.",
                "Do not use 'Success' or 'Error'. Those words tell you nothing about this action.",
                "outcome Loan refused\nend", "outcome",
                "outcome ${1:Name}\nend"),
            new("transition", "Move the entity from one stage to the next stage.",
                "Use it when an outcome changes the step that the entity is in.",
                "Do not add one for an outcome that changes nothing. A refused loan stays where it is.",
                "transition Loan becomes active\n  lifecycle \"Loan steps\"\n  from \"Requested\"\n  to \"Active\"\n  outcome \"Loan approved\"\nend", "transition",
                "transition ${1:Name}\n  lifecycle \"${2:Lifecycle name}\"\n  from \"${3:Stage}\"\n  to \"${4:Next stage}\"\n  outcome \"${5:Outcome}\"\nend"),
            new("event", "Record that something important occurred, for others to know.",
                "Use it when a different part of the business must know about it later.",
                "Do not use it to ask for an action. Write an event in the past tense, such as 'Loan was returned'.",
                "event Loan was returned\nend", "event",
                "event ${1:Name}\nend"),
            new("effect", "Describe a result of the behaviour outside its entity.",
                "Use it when the behaviour also causes a change in a different place, such as a message to the next reader.",
                "Do not use it for a change of stage. Use a transition for that.",
                "effect Tell the next reader\nend", "effect",
                "effect ${1:Name}\nend"),
        ],
        ["transition"] =
        [
            new("lifecycle", "Name the lifecycle that contains the two stages.", null, null, "lifecycle \"Loan steps\"", "transition"),
            new("from", "Name the stage that the entity must be in before the behaviour.", null, null, "from \"Requested\"", "transition"),
            new("to", "Name the stage that the entity is in after the behaviour.", null, null, "to \"Active\"", "transition"),
            new("outcome", "Name the outcome that causes this move.",
                "Declare the outcome in the same behaviour.", null, "outcome \"Loan approved\"", "transition"),
        ],
    };

    /// <summary>The help for a keyword in its parent block. The parent decides: 'outcome' declares a result in a
    /// behaviour, but it is a reference in a transition.</summary>
    public static RmlKeywordHelp? Find(string? parent, string keyword) =>
        keyword == End.Keyword ? End : Help.GetValueOrDefault(parent ?? "", []).FirstOrDefault(item => item.Keyword == keyword);

    /// <summary>The help for the keyword at a position, or null when the position is not on a keyword.</summary>
    public static RmlKeywordHover? At(string source, int oneBasedLine, int oneBasedColumn)
    {
        var line = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ElementAtOrDefault(oneBasedLine - 1) ?? string.Empty;
        var text = line.TrimStart();
        var keyword = text.Split(' ', 2)[0].TrimEnd();
        var start = line.Length - text.Length + 1;
        var end = start + keyword.Length;
        if (keyword.Length == 0 || oneBasedColumn < start || oneBasedColumn > end) return null;
        return Find(RmlGrammar.ParentAt(source, oneBasedLine), keyword) is { } help ? new(help, start, end) : null;
    }
}
