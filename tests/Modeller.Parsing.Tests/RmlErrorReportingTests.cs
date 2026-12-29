using Modeller.Parsing;
using Xunit;

namespace Modeller.Parsing.Tests;

/// <summary>An error must tell the author what is wrong, where it is, and what is allowed there.</summary>
public sealed class RmlErrorReportingTests
{
    private const string Header = "rml 1.0\ncontext Ordering\n  version 1.0.0\nend\n";

    [Theory]
    [InlineData("entity Order\n  field Total\n    type banana\n  end\nend\n", "rml.field.type-unknown", 7, "'banana' is not a field type. Use text, boolean, date,")]
    [InlineData("entity Order\n  field Total\n    type strng\n  end\nend\n", "rml.field.type-unknown", 7, "Did you mean 'string'?")]
    [InlineData("entity Order\n  field Total\n    type decimal(12)\n  end\nend\n", "rml.field.type-unknown", 7, "decimal(12,2)")]
    [InlineData("entity Order\n  field Status\n    type enumeration\n  end\nend\n", "rml.field.type-unknown", 7, "type enumeration \"Name\"")]
    [InlineData("fact Paid\n  type yesno\nend\n", "rml.fact.type-unknown", 6, "'yesno' is not a fact type. Use truth, text, number, date.")]
    [InlineData("entity Order\n  relationship Lines\n    target \"Order\"\n    cardinality lots\n  end\nend\n", "rml.relationship.cardinality-unknown", 8, "'lots' is not a cardinality. Use one, many.")]
    [InlineData("entiti Order\nend\n", "rml.statement.unexpected", 5, "'entiti' is not valid inside 'the document root'. Did you mean 'entity'?")]
    [InlineData("entity Order\n  colour red\nend\n", "rml.statement.unexpected", 6, "'colour' is not valid inside 'entity'. Use lifecycle, field, relationship, owner.")]
    [InlineData("behaviour Place\n  for \"Ordering\"\n  outcome Placed\n    note Hello\n  end\nend\n", "rml.statement.unexpected", 8, "'note' is not valid inside 'outcome'. This block takes no statements.")]
    [InlineData("behaviour Place\n  for \"Missing\"\nend\n", "rml.reference.unresolved", 6, "'Missing'")]
    [InlineData("entity Order\nend\nbehaviour Place\n  for \"Order\"\n  requires \"Missing\"\nend\n", "rml.reference.unresolved", 9, "'Missing'")]
    public void Compile_explains_a_mistake_at_its_line(string definitions, string code, int line, string message)
    {
        var diagnostic = Assert.Single(Diagnose(definitions));

        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(line, diagnostic.Location!.Line);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("string")]
    [InlineData("Integer")]
    [InlineData("bool")]
    [InlineData("uuid")]
    [InlineData("decimal")]
    [InlineData("decimal(8,3)")]
    [InlineData("enumeration \"Status\"")]
    [InlineData("enumeration Status")]
    public void Compile_still_accepts_every_existing_spelling_of_a_field_type(string type)
    {
        var diagnostics = Diagnose($"entity Order\n  field Total\n    type {type}\n  end\nend\nenumeration Status\n  member Open\n    value 1\n  end\nend\n");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Compile_reports_independent_mistakes_in_document_order()
    {
        const string definitions = """
            entity Order
              field Total
                type banana
              end
              relationship Lines
                target "Nope"
                cardinality lots
              end
            end
            entity Customer
              colour red
              field Name
              end
            end
            """;

        var diagnostics = Diagnose(definitions);

        Assert.Equal(
            [(7, "rml.field.type-unknown"), (11, "rml.relationship.cardinality-unknown"), (15, "rml.statement.unexpected"), (16, "rml.statement.required")],
            diagnostics.Select(item => (item.Location!.Line, item.Code)));
    }

    [Fact]
    public void Compile_reports_every_unresolved_reference_once()
    {
        const string definitions = """
            entity Order
              owner "First"
              relationship Lines
                target "Second"
                cardinality many
              end
            end
            behaviour Place
              for "Order"
              requires "Third"
            end
            """;

        var diagnostics = Diagnose(definitions);

        Assert.All(diagnostics, item => Assert.Equal("rml.reference.unresolved", item.Code));
        Assert.Equal([6, 8, 14], diagnostics.Select(item => item.Location!.Line));
    }

    [Theory]
    [InlineData("entiti Order\n  field Total\n    type text\n  end\nend\nentity Customer\nend\n")]
    [InlineData("entity Order\n  feild Total\n    type text\n  end\n  field Note\n    type text\n  end\nend\n")]
    [InlineData("entity Order\ncolour red\nend\nentity Customer\nend\n")]
    [InlineData("entity Order\n  field Total\n    type text\nentity Customer\nend\n")]
    [InlineData("entity Order\n  entity Orderline\n  end\nend\nentity Customer\nend\n")]
    public void One_mistake_in_the_structure_gives_one_diagnostic(string definitions)
    {
        Assert.Single(Diagnose(definitions));
    }

    [Fact]
    public void An_unclosed_block_is_reported_in_its_own_document()
    {
        var result = RmlCompiler.Compile(
            [new("a.modeller", Header + "entity Order\n"), new("b.modeller", "rml 1.0\nentity Customer\nend\n")],
            ParseOptions.EditorLanguage1, TestContext.Current.CancellationToken);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("rml.block.unclosed", diagnostic.Code);
        Assert.Equal("a.modeller", diagnostic.Location!.Document);
    }

    [Fact]
    public void Compile_explains_a_statement_that_occurs_two_times()
    {
        var diagnostic = Assert.Single(Diagnose("entity Order\n  field Total\n    type text\n    type date\n  end\nend\n"));

        Assert.Equal("rml.statement.duplicate", diagnostic.Code);
        Assert.Equal(8, diagnostic.Location!.Line);
        Assert.Equal("'field' can have only one 'type'.", diagnostic.Message);
    }

    [Theory]
    [InlineData("  relationship Lines\n    target \"Order\"\n    cardinality\n  end\n", "rml.relationship.cardinality-unknown")]
    [InlineData("  field Name\n    type text\n    type text\n  end\n", "rml.statement.duplicate")]
    public void Compile_keeps_the_first_mistake_when_a_later_one_prevents_the_build(string laterMistake, string code)
    {
        var diagnostics = Diagnose($"entity Order\n  field Total\n    type banana\n  end\n{laterMistake}end\n");

        Assert.Equal(["rml.field.type-unknown", code], diagnostics.Select(item => item.Code));
    }

    [Fact]
    public void Compile_limits_the_number_of_diagnostics()
    {
        var definitions = string.Concat(Enumerable.Range(1, 150).Select(index => $"entity Item {index}\n  colour red\nend\n"));

        Assert.Equal(100, Diagnose(definitions).Length);
    }

    [Fact]
    public void A_workspace_with_two_contexts_also_reports_independent_mistakes()
    {
        const string source = Header + "context Billing\n  version 1.0.0\nend\nfact Paid\n  type yesno\nend\nentity Order\n  field Total\n    type banana\n  end\nend\n";

        var result = RmlCompiler.CompileWorkspace([new("model.modeller", source)], ParseOptions.EditorLanguage1, TestContext.Current.CancellationToken);

        Assert.Equal(["rml.fact.type-unknown", "rml.field.type-unknown"], result.Diagnostics.Select(item => item.Code));
    }

    private static ParseDiagnostic[] Diagnose(string definitions) =>
        [.. RmlCompiler.Compile([new("model.modeller", Header + definitions.ReplaceLineEndings("\n"))], ParseOptions.EditorLanguage1, TestContext.Current.CancellationToken).Diagnostics];
}
