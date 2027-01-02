using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>A Require in a Record holds for every value of it, and a broken one is reported where that value is stated.</summary>
[Trait("Suite", "Language")]
public sealed class RecordRequirementTests
{
    private const string Failed = "firmament-template-record-require-failed";
    private const string Invalid = "firmament-template-record-require-invalid";
    private static string Motor => FirmamentCorpusHarness.ReadFixtureText("fixtures/Canonical/Templates/motor-plate-family.firmament");

    private static string Wall(string values, string rule = "Thickness >= Least", string body = "A.Thickness") => $$"""
        Model M {
            units: mm
            Enum Grade { Light Heavy }
            Static Least: Length = 50mm
            Concept AtMost(n: Int, most: Int) => n <= most
            Record Wall { Thickness: Length; Least: Length; Grade: Grade; Count: Int
                Require Rule => {{rule}} }
            {{values}}
            Box Body { size: [40mm, 30mm, {{body}}] }
        }
        """;
    private const string Good = "Static A: Wall = Wall { Thickness: 6mm; Least: 2mm; Grade: Heavy; Count: 3 }";

    private static (FirmamentV2ValidationDiagnostic Problem, string At) Refused(string source, string code)
    {
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.False(FirmamentBuildAndExport.CompileSource(source).IsSuccess);
        var problem = Assert.Single(parsed.SyntaxDiagnostics, d => d.Code == code);
        Assert.NotNull(problem.SourceSpan);
        return (problem, source.Substring(problem.SourceSpan!.Start, problem.SourceSpan.Length));
    }
    private static void Builds(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
    }

    [Fact]
    public void A_table_row_is_refused_at_its_key_though_no_part_selects_it()
    {
        Builds(Motor);
        var (problem, at) = Refused(Motor.Replace("6.6mm", "13mm", StringComparison.Ordinal), Failed); // the part takes Nema23
        Assert.Equal("Nema34", at);
        Assert.Contains("MotorFaces[Nema34] does not meet 'BoltsInsideBody' of Record MotorFace", problem.Message, StringComparison.Ordinal);
        Assert.Contains("86mm - 69.6mm - 13mm >= 4mm", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Thickness >= Least")] // the field, not the Static of the same name
    [InlineData("Grade != Light || Thickness >= 9mm")]
    [InlineData("Grade == Grade.Heavy")]
    [InlineData("AtMost(Count, 3)")]
    [InlineData("Sqrt(Count + 1) == 2")]
    public void Conditions_read_fields_cases_concepts_and_intrinsics(string rule) => Builds(Wall(Good, rule));

    [Theory]
    [InlineData("Static A: Wall = Wall { Thickness: 1mm; Least: 2mm; Grade: Heavy; Count: 3 }", "Static A", "1mm >= 2mm")]
    [InlineData(Good + "\n    Static B = A with { Thickness: 1mm }", "Static B", "1mm >= 2mm")]
    [InlineData("Static T: Length = 1mm\n    Static A: Wall = Wall { Thickness: T; Least: T * 2; Grade: Heavy; Count: 3 }", "Static A", "1mm >= 2mm")]
    [InlineData(Good + "\n    Static Walls: Set<Wall> { X => A; Y => Wall { Thickness: 1mm; Least: 2mm; Grade: Light; Count: 1 } }", "Y =>", "1mm >= 2mm")]
    [InlineData(Good + "\n    Static Walls: Wall[] = [Wall { Thickness: 3mm; Least: 2mm; Grade: Light; Count: 1 }, Wall { Thickness: 1mm; Least: 2mm; Grade: Light; Count: 1 }]", "Wall { Thickness: 1mm", "1mm >= 2mm")]
    public void Every_form_of_value_is_checked_where_it_is_stated(string values, string where, string shown)
    {
        var (problem, at) = Refused(Wall(values), Failed);
        Assert.StartsWith(where, at, StringComparison.Ordinal);
        Assert.Contains(shown, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("__", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rule_reads_the_fields_of_a_nested_record_and_holds_inside_a_template()
    {
        const string nested = """
            Record Size { W: Length; H: Length }
            Record Spec { Size: Size; T: Length; Require Stiff => T * 20 >= Size.W }
            Template<Width: Length> Struct Plate {
                Static Area: Size = Size { W: Width; H: 20mm }
                Static Own: Spec = Spec { Size: Area; T: 3mm }
                Box Body { size: [Own.Size.W, Own.Size.H, Own.T] }
            }
            Struct Part = Plate<Width: 60mm>
            """;
        Builds(nested);
        var (problem, _) = Refused(nested.Replace("60mm", "80mm", StringComparison.Ordinal), Failed);
        Assert.Contains("3mm * 20 >= 80mm", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Thicknes >= Least", "Thicknes")]
    [InlineData("Count <= 4mm", "incompatible types or units")]
    [InlineData("Count + 1", "must be Bool")]
    public void A_condition_without_an_answer_is_refused_at_the_rule_before_any_value(string rule, string reason)
    {
        var (problem, at) = Refused(Wall("", rule, "5mm"), Invalid);
        Assert.StartsWith("Require Rule", at, StringComparison.Ordinal);
        Assert.Contains(reason, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_tree_walk_reaches_both_sides_of_a_junction()
    {
        var junction = Assert.IsType<JunctionSyntax>(FirmamentSyntaxParser.ParseExpression("Web meets role Plates").Expression);
        Assert.Equal([junction, junction.Left, junction.Right], FirmamentSyntaxTraversal.Expressions(junction));
    }

    [Fact]
    public void A_parameter_range_survives_substitution_and_writing()
    {
        var template = Assert.Single(FirmamentSyntaxParser.Parse("Template<W: Length = 30mm within Low..80mm> Struct P { Box B { size: [W, W, W] } }").Document.Statements);
        var bound = new FirmamentSyntaxSubstitution(new Dictionary<string, ExpressionSyntax> { ["Low"] = FirmamentSyntaxParser.ParseExpression("20mm").Expression! }).Statement(template);
        // Substitution leaves declared types alone, so the range is read through the shared rewriter's argument.
        var argument = new FirmamentSyntaxSubstitution(new Dictionary<string, ExpressionSyntax> { ["Low"] = FirmamentSyntaxParser.ParseExpression("20mm").Expression! })
            .Argument(((DeclarationSyntax)template).Modifiers[0].Arguments[0]);
        Assert.Equal("20mm", FirmamentSyntaxWriter.Expression(argument.Range!.Minimum));
        Assert.Contains("W: Length = 30mm within Low..80mm", FirmamentSyntaxWriter.Statement(bound), StringComparison.Ordinal);
    }
}
