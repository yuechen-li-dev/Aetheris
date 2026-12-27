using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using System.Text.RegularExpressions;
using Xunit;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Other length units exist in source text only. What they stand for is exact, and nothing they touch may be read
/// differently from the same part written in mm.</summary>
[Trait("Suite", "Language")]
public sealed class LengthUnitTests
{
    [Theory]
    [InlineData("a: 1.5in;", "a: 38.1mm;")]
    [InlineData("a: 0.001in;", "a: 0.0254mm;")]
    [InlineData("a: .1in;", "a: 2.54mm;")]
    [InlineData("a: 3.3cm;", "a: 33mm;")] // 3.3 * 10 is 32.99999... in binary
    [InlineData("a: 1e-3m;", "a: 1mm;")]
    [InlineData("a: [1, -2]in;", "a: [25.4, -50.8]mm;")]
    [InlineData("a: 1in/4;", "a: 25.4mm/4;")]
    [InlineData("[1in, 2cm]", "[25.4mm, 20mm]")]
    [InlineData("0.26in", "6.604mm")]
    public void ALengthBecomesExactMillimetres(string authored, string expected) => Assert.Equal(expected, FirmamentSourceLowering.Canonical(authored));

    [Theory]
    [InlineData("a: 40mm; units: mm; b: [1mm, 2mm];")]
    [InlineData("a: \"0.5in bolt\"; // 1.5in")]
    [InlineData("a: 9.81m/s2;")]
    [InlineData("a: 100cm^3;")]
    [InlineData("a: 3 in;")] // a word after a number is not a suffix
    [InlineData("a: 5min; b: 2ms; c: 10m2;")]
    public void AnythingElseIsLeftAsItIs(string source) => Assert.Same(source, FirmamentSourceLowering.Canonical(source));

    [Fact]
    public void EveryPlaceInTheResultHasItsPlaceInTheSource()
    {
        const string source = "a: 1in; b: [2.00in, w, 3cm]; name: x;";
        var canonical = FirmamentSourceLowering.Canonical(source);
        foreach (var word in new[] { "a:", "b:", "w", "name", "x;" })
        {
            var place = FirmamentSourceLowering.Authored(source, new(canonical.IndexOf(word, StringComparison.Ordinal), word.Length));
            Assert.Equal((source.IndexOf(word, StringComparison.Ordinal), word.Length), (place.Start, place.Length));
        }
        var number = FirmamentSourceLowering.Authored(source, new(canonical.IndexOf("50.8mm", StringComparison.Ordinal), 6));
        Assert.Equal("2.00in", source.Substring(number.Start, number.Length));
    }

    private const string Bracket = """
        Static wall: Length = 0.25in tol +0.005in -0.001in
        Model Bracket {
          units: mm
          Box plate { size: [4in, 2in, wall] }
          Modify plate {
            Hole<Shaft> mount { on: +Z; center: [1in, 0in]; diameter: 0.26in; end: ThroughAll }
          }
        }
        """;

    [Fact]
    public void AnInchPartIsTheMillimetrePart()
    {
        static string Step(string source)
        {
            var built = FirmamentBuildAndExport.CompileSource(source);
            Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
            return Regex.Replace(built.Value.StepText, @"FILE_NAME\(.*?\);", "", RegexOptions.Singleline);
        }
        var inches = Step(Bracket);
        Assert.Equal(Step(FirmamentSourceLowering.Canonical(Bracket)), inches);
        Assert.Contains("(-50.8,", inches);
        Assert.DoesNotContain("INCH", inches, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnErrorAfterAnInchPointsAtItsOwnWord()
    {
        var source = Bracket.Replace("0.26in; end", "0.26in; ending");
        var result = FirmamentV2Parser.Parse(source);
        Assert.False(result.IsSuccess);
        var report = FirmamentBuildAdmissionValidation.Locate(new("firmament-v2-canonical-field-unknown:Hole:ending", "error", ""), source, "x");
        Assert.Contains(result.SyntaxDiagnostics.Append(report), d => d.SourceSpan is { } span && source.Substring(span.Start, span.Length).StartsWith("ending", StringComparison.Ordinal));
        Assert.DoesNotContain(result.SyntaxDiagnostics, d => d.SourceSpan is { } span && span.Start + span.Length > source.Length);
    }

    [Fact]
    public void AVolumeInAnotherUnitIsRefusedRatherThanMisread()
    {
        var built = FirmamentBuildAndExport.CompileSource(Bracket.Replace("  Modify plate {", "  Assert Volume v { expected: 100cm^3; tolerance: 1mm^3 }\n  Modify plate {"));
        Assert.False(built.IsSuccess);
        Assert.StartsWith("firmament-v2-assert-volume-expected-dimension-mismatch", Assert.Single(built.Diagnostics).Message);
    }

    /// <summary>A rejected source says what to write instead, at the value itself.</summary>
    [Theory]
    [InlineData("Static h: Length = 4mm + 0.4\n  Box b { size: [40mm, 30mm, h] }", "0.4", "Write `0.4mm`?")]
    [InlineData("Static w = 4mm Static h = w - 1\n  Box b { size: [40mm, 30mm, h] }", "1", "Write `1mm`?")]
    [InlineData("Box b { size: [40mm, 30, 8mm] }", "30", "Write `30mm`?")]
    [InlineData("Box b { size: [40, 30, 8] }", "[40, 30, 8]", "Write `[40mm, 30mm, 8mm]`?")]
    [InlineData("Box b { size: [1ft, 2inch, 8mm] }", "1ft", "Write `12in`?")]
    [InlineData("Box b { size: [40mm, 30mm, 8mm] }\n  Modify b { Hole<Shaft> h { on: +Z; center: [0mm, 0mm]; diameter: 6; end: ThroughAll } }", "6", "Write `6mm`?")]
    public void AMissingUnitIsAnsweredWithTheCorrection(string body, string at, string advice)
    {
        var source = "Model M {\n  units: mm\n  " + body + "\n}";
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(built.IsSuccess);
        var first = built.Diagnostics[0];
        Assert.EndsWith(advice, first.Message);
        Assert.Equal(at, source.Substring(first.OriginalSourceSpan!.Start, first.OriginalSourceSpan.Length));
        Assert.Contains(FirmamentUnitAdvice.For(source, built.Diagnostics.Select(d => d.Message)), d => first.Message.EndsWith(d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void AdviceIsNeverGivenWhereUnitsAreRight()
    {
        const string source = "Static n: Int = 3 Static w: Length = 30mm / n Model M { units: mm\n Box b { size: [w * 2, w + 1mm, 8mm] } Axis a { origin: [0mm, 0mm, 0mm]; direction: [0, 0, 1] } }";
        Assert.Empty(FirmamentUnitAdvice.For(source, ["rect2-invalid-size:b"]));
    }

    /// <summary>One part from each family of readers, written in cm instead. Every reader has to see the same part.</summary>
    [Theory]
    [InlineData("Canonical/Feature/edge-finish-feature.firmament")]
    [InlineData("Canonical/Concepts/instance-variant.firmament")]
    [InlineData("Canonical/Features/Slots/rounded-rectangle-opening.firmament")]
    [InlineData("Canonical/AssemblyInterfaces/GuitarX0/string-low-e.firmament")]
    [InlineData("Canonical/Offset/prism-groove.firmament")]
    [InlineData("Canonical/Pipeline/crossing-shapes.firmament")]
    public void AFixtureWrittenInCentimetresIsTheSamePart(string fixture)
    {
        var millimetres = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/" + fixture));
        var centimetres = Regex.Replace(millimetres, @"(?<![\w.])(\d+\.?\d*|\.\d+)mm\b", m => decimal.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) / 10 + "cm");
        Assert.NotEqual(millimetres, centimetres);
        static string Step(string source)
        {
            var built = FirmamentBuildAndExport.CompileSource(source);
            Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
            return Regex.Replace(built.Value.StepText, @"FILE_NAME\(.*?\);", "", RegexOptions.Singleline);
        }
        Assert.Equal(Step(millimetres), Step(centimetres));
    }

    private static string Family(string application) => "Template<width: Length = 40mm within 20mm..3in, count: Int within 2..8> Model Plate {\n  units: mm\n"
        + "  Box stock { size: [width, 30mm, 8mm] }\n}\nModel M = Plate<" + application + ">";

    [Theory]
    [InlineData("count: 2", null, null)] // both limits are allowed values
    [InlineData("width: 3in, count: 8", null, null)]
    [InlineData("width: 80mm, count: 8", "80mm", "'widthMaximum' (80mm <= 76.2mm)")]
    [InlineData("width: 0.5in, count: 8", "0.5in", "'widthMinimum' (12.7mm >= 20mm)")]
    [InlineData("count: 9", "9", "'countMaximum' (9 <= 8)")]
    public void ARangeIsARequirementOnItsParameter(string application, string? at, string? failure)
    {
        var source = Family(application);
        var result = FirmamentV2Parser.Parse(source);
        Assert.Equal(failure is null, result.IsSuccess);
        if (failure is null) return;
        var failed = Assert.Single(result.SyntaxDiagnostics, d => d.Code == "firmament-template-require-failed");
        Assert.Contains(failure, failed.Message);
        Assert.Equal(source.LastIndexOf(at!, StringComparison.Ordinal), failed.SourceSpan!.Start);
    }

    /// <summary>The corner of an 80 by 50 plate about (5, 0) is (-35, -25).</summary>
    [Theory]
    [InlineData("plate.BottomLeft + [10mm, 5mm]", -25, -20)]
    [InlineData("plate.TopRight - [1in, 2 * inset]", 19.6, 21)]
    [InlineData("plate.Center + [0mm, 5mm]", 5, 5)]
    [InlineData("first + [3mm, 0mm] + [0mm, 4mm]", -29, -20)]
    [InlineData("rim.Center", 1, 2)]
    public void APointIsMeasuredFromANamedOne(string position, double x, double y)
    {
        var points = Layout(position, out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Equal(x, points["mount"].X, 12);
        Assert.Equal(y, points["mount"].Y, 12);
    }

    [Theory]
    [InlineData("plate.Middle + [1mm, 1mm]")]
    [InlineData("nowhere.TopLeft + [1mm, 1mm]")]
    [InlineData("mount + [1mm, 1mm]")] // measured from itself
    [InlineData("plate.Bottom + [1mm, 1mm]")] // an edge is not a point
    public void APointMeasuredFromNothingIsRefused(string position)
    {
        Layout(position, out var diagnostics);
        Assert.Contains(diagnostics, d => d.StartsWith("profile-layout-point-invalid:mount", StringComparison.Ordinal));
    }

    private static Dictionary<string, (double X, double Y)> Layout(string position, out IReadOnlyList<string> diagnostics)
    {
        var binding = new FirmamentDomainBinding("Static inset: Length = 2mm Model M { units: mm\n Concept Struct layout on XY {\n  Point2 mount { position: " + position
            + " }\n  Point2 first { position: plate.BottomLeft + [3mm, 1mm] }\n  Rect2 plate { center: [5mm, 0mm]; size: [80mm, 50mm] }\n  Circle2 rim { center: [1mm, 2mm]; radius: 3mm }\n } }",
            "test", "Model", new HashSet<string>());
        var inspected = binding.InspectConstruction();
        diagnostics = inspected.Diagnostics;
        return inspected.Points;
    }

    private static string Drilled(string plane, string face, string center) => "Model M {\n  units: mm\n  Concept Struct layout on " + plane
        + " {\n    Rect2 plate { center: [0mm, 0mm]; size: [80mm, 50mm] }\n    Point2 mount { position: plate.BottomLeft + [10mm, 5mm] }\n  }\n"
        + "  Profile outline using layout { Loop Outer { plate |> TraceLoop } }\n  Compose body {\n    Base stock { profile: outline; from: 0mm; to: 8mm; role: Stock }\n"
        + "    Hole<Shaft> pilot { on: " + face + "; center: " + center + "; diameter: 4mm; end: ThroughAll }\n  }\n}";

    [Theory]
    [InlineData("layout.mount")]
    [InlineData("layout.mount + [0mm, 0mm]")]
    [InlineData("layout.plate.BottomLeft + [10mm, 5mm]")]
    public void AComposeHoleIsDimensionedFromTheLayout(string center)
    {
        static string Step(string source)
        {
            var built = FirmamentBuildAndExport.CompileSource(source);
            Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
            return Regex.Replace(built.Value.StepText, @"FILE_NAME\(.*?\);", "", RegexOptions.Singleline);
        }
        Assert.Equal(Step(Drilled("XY", "Top", "[-30mm, -20mm]")), Step(Drilled("XY", "Top", center)));
    }

    /// <summary>The hole's frame is another one there, so the layout's numbers would put it somewhere else.</summary>
    [Fact]
    public void AComposeHoleInAnotherFrameIsNotGivenTheLayoutsNumbers() =>
        Assert.Contains("compose-hole-missing-center-or-diameter:pilot", string.Join(" ", FirmamentBuildAndExport.CompileSource(Drilled("XY", "Bottom", "layout.mount")).Diagnostics.Select(d => d.Message)));
}
