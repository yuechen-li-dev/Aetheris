using Aetheris.Kernel.Firmament.Drawing;
using Xunit;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>A drawing that refuses a tolerance nobody can measure.</summary>
[Trait("Suite", "Drawing")]
public sealed class DrawingPartSheetTests : IDisposable
{
    // A cup 20 x 12 x 10 with 1 mm walls, a 2 mm floor and a hole through it.
    private const string Cup = """
        Struct Cup {
          Profile Outside = Rect2 { center: [0mm, 0mm]; size: [20mm, 12mm] }
          Profile Inside = Rect2 { center: [0mm, 0mm]; size: [18mm, 10mm] }
          Profile Drain = Circle2 { center: [5mm, 0mm]; radius: 1mm }
          Compose Body {
            Base Shell { profile: Outside; from: 0mm; to: 10mm; role: Stock }
            Remove Cavity { profile: Inside; from: 2mm; to: 10mm }
            Remove Hole { profile: Drain; from: 0mm; to: 2mm }
          }
          Pmi { Distance Height { between: [face(-Z), face(+Z)]; value: 10mm; tolerance: PlusMinus(0.15mm) } }
        }
        """;
    private const string Good = """
        PartDrawing CupDrawing {
          part: "cup.firmament"; title: "Cup"; number: "C-1"; revision: "B"; material: "PP"; company: "Us"; drawnBy: "Claude"; date: 2027-01-02;
          View Top { from: Top; scale: 4; at: [100mm, 80mm] }
          View Section { from: Front; cut: Y; through: 0mm; letter: "A"; scale: 4; at: [100mm, 180mm]; on: Top }
          Bundle Fit { records: [Height, Length, Opening, Depth, Drain]; purpose: "IT FITS" }
          Dimension Height { number: 1; view: Section; along: Z; from: [9.5mm, 0mm, 0mm]; to: [9.5mm, 0mm, 10mm]; side: Left; method: Caliper; stage: Sample }
          Dimension Length { number: 2; critical: true; view: Top; along: X; from: [-10mm, 1mm, 5mm]; to: [10mm, 1mm, 5mm]; value: 20mm; tolerance: 0.1mm; side: Above; method: Caliper; stage: Sample }
          Dimension Opening { number: 3; view: Top; along: Y; from: [-3mm, -5mm, 9mm]; to: [-3mm, 5mm, 9mm]; value: 10mm; tolerance: 0.1mm; side: Left; method: Caliper; stage: Sample }
          Dimension Depth { number: 4; view: Section; along: Z; from: [-3mm, 0mm, 2mm]; to: [9.5mm, 0mm, 10mm]; value: 8mm; tolerance: 0.1mm; side: Right; method: DepthGage; stage: Sample }
          Dimension Drain { number: 5; view: Top; along: X; from: [4mm, 0mm, 1mm]; to: [6mm, 0mm, 1mm]; value: 2mm; plus: 0.05mm; minus: 0mm; diameter: true; label: [30mm, 32mm]; method: PinGage; stage: Sample }
          Reference Floor { view: Section; along: Z; from: [-3mm, 0mm, 0mm]; to: [-3mm, 0mm, 2mm]; value: 2mm; label: [-38mm, -3mm] }
          Note One { text: "MEASURE AT 23 °C." }
        }
        """;
    private readonly string folder = Directory.CreateTempSubdirectory("part-drawing-").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    private DrawingCompileResult Draw(string drawing, string? part = null)
    {
        File.WriteAllText(Path.Combine(folder, "cup.firmament"), part ?? Cup); var path = Path.Combine(folder, "cup.drawing.firmament"); File.WriteAllText(path, drawing);
        return FirmamentDrawingCompiler.Generate(path, Path.Combine(folder, "out"), null, new DrawingGenerationOptions());
    }

    [Fact]
    public void EveryRequirementIsOnTheSheetAndInTheInspectionPlan()
    {
        var result = Draw(Good); Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var drawing = result.Artifacts!.Drawing; Assert.Equal(2, drawing.Pages.Count); Assert.Equal("B", drawing.Metadata.Revision!.ToString());
        var shown = drawing.Pages[0].Annotations.Select(a => a.EngineeringDisplay).ToArray();
        Assert.Contains("20.0 ±0.1", shown); Assert.Contains("Ø2.00 +0.05/-0.00", shown); Assert.Contains("(2.0)", shown);
        // The value and limits of Height come from the part, which is the only place that states them.
        var plan = drawing.Pages[1].Tables.Single(t => t.Identity == "INSPECTION PLAN").Rows;
        Assert.Equal(["1", "Height", "-", "10.00 ±0.15", "9.85", "10.15", "CALIPER", "SAMPLE", "-"], plan[0]);
        Assert.Equal("CRITICAL", plan[1][2]); Assert.Equal(5, plan.Count);
        var rows = File.ReadAllLines(result.Artifacts.InspectionPath!); Assert.Equal(6, rows.Length); Assert.StartsWith("C-1,B,2,Length,Fit,yes,20.0 ±0.1,19.9,20.1,mm,caliper,sample", rows[2]);
        Assert.Equal(0, drawing.LayoutEvidence.TextTextCollisionsAfter);
    }

    [Theory]
    // Nobody said how.
    [InlineData("side: Above; method: Caliper; stage: Sample", "side: Above; stage: Sample", "drawing-measure-method-missing: Length")]
    [InlineData("side: Above; method: Caliper; stage: Sample", "side: Above; method: Caliper", "drawing-measure-stage-missing: Length")]
    // The tool cannot judge it.
    [InlineData("value: 20mm; tolerance: 0.1mm", "value: 20mm; tolerance: 0.05mm", "drawing-measure-too-fine: Length")]
    [InlineData("side: Above; method: Caliper", "side: Above; method: Ruler", "drawing-measure-too-fine: Length")]
    // The tool cannot get there.
    [InlineData("side: Left; method: Caliper; stage: Sample }\n  Dimension Depth", "side: Left; method: Micrometer; stage: Sample }\n  Dimension Depth", "a micrometer closes on the outside")]
    [InlineData("method: PinGage", "method: Caliper", "drawing-measure-cannot-reach: Drain")]
    [InlineData("method: DepthGage", "method: Micrometer", "drawing-measure-cannot-reach: Depth")]
    [InlineData("label: [-38mm, -3mm] }", "label: [-38mm, -3mm] }\n Bundle F { records: [Thick]; purpose: \"X\" } Dimension Thick { view: Section; along: Z; from: [-3mm, 0mm, 0mm]; to: [-3mm, 0mm, 2mm]; value: 2mm; tolerance: 0.1mm; label: [-38mm, 9mm]; method: Caliper; stage: Sample }", "no side lets both jaws of a caliper in")]
    // One camera on the line.
    [InlineData("plus: 0.05mm; minus: 0mm; diameter: true; label: [30mm, 32mm]; method: PinGage; stage: Sample }", "plus: 0.05mm; minus: 0mm; diameter: true; label: [30mm, 32mm]; method: AOI; stage: Every }\n Bundle G { records: [Second]; purpose: \"X\" } Dimension Second { view: Top; along: X; from: [-9mm, 2mm, 9.9mm]; to: [9mm, 2mm, 9.9mm]; value: 18mm; tolerance: 0.1mm; side: Below; method: AOI; stage: Every }", "drawing-measure-stations: Drain and Second")]
    // A study needs numbers, and nobody measures every part by hand.
    [InlineData("number: 5; view", "number: 5; critical: true; view", "drawing-measure-critical-needs-value: Drain")]
    [InlineData("side: Above; method: Caliper; stage: Sample", "side: Above; method: Caliper; stage: Every", "drawing-measure-every-by-hand: Length")]
    // The drawing and the part agree, and each fact is stated once.
    [InlineData("value: 20mm", "value: 21mm", "drawing-value-differs: Length says 21 mm and the part measures 20 mm")]
    [InlineData("to: [9.5mm, 0mm, 10mm]; side: Left", "to: [9.5mm, 0mm, 10mm]; value: 10mm; side: Left", "drawing-requirement-restated: Height")]
    [InlineData("from: [-10mm, 1mm, 5mm]", "from: [-12mm, 1mm, 5mm]", "drawing-measure-off-part: Length.from")]
    [InlineData("number: 2;", "number: 1;", "drawing-number-repeated")]
    [InlineData("[Height, Length,", "[Height,", "drawing-requirement-without-purpose: Length")]
    [InlineData("value: 2mm; label", "value: 2mm; tolerance: 0.1mm; label", "drawing-reference-with-limits: Floor")]
    [InlineData("label: [-38mm, -3mm]", "label: [-20mm, -3mm]", "drawing-layout-clash")]
    public void AToleranceThatCannotBeMeasuredStopsTheDrawing(string from, string to, string expected)
    {
        Assert.Contains(from, Good); var result = Draw(Good.Replace(from, to));
        Assert.False(result.IsSuccess); Assert.Contains(result.Diagnostics, d => d.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void ARequirementOfThePartCannotBeLeftOut()
    {
        var at = Good.IndexOf("  Dimension Height", StringComparison.Ordinal); var end = Good.IndexOf('\n', at) + 1;
        var result = Draw((Good[..at] + Good[end..]).Replace("[Height, ", "["));
        Assert.Contains(result.Diagnostics, d => d.StartsWith("drawing-requirement-not-drawn: The part's Pmi asks for Height", StringComparison.Ordinal));
    }

    [Fact]
    public void AShopWithASecondCameraSaysSo()
    {
        var two = Good.Replace("method: PinGage; stage: Sample", "method: AOI; stage: Every").Replace("side: Above; method: Caliper; stage: Sample", "side: Above; method: AOI; stage: Every").Replace("[-10mm, 1mm, 5mm]; to: [10mm, 1mm, 5mm]", "[-10mm, 1mm, 9.9mm]; to: [10mm, 1mm, 9.9mm]");
        Assert.Contains(Draw(two).Diagnostics, d => d.StartsWith("drawing-measure-stations", StringComparison.Ordinal));
        var result = Draw(two.Replace("  View Top", "  Gage AOI { stations: 2 }\n  View Top")); Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
    }

    [Theory]
    [Trait("Category", "Slow")]
    [InlineData("housing", 13)]
    [InlineData("contact", 4)]
    [InlineData("power-header", 4)]
    public void ThePowerHeaderDrawingsHold(string name, int requirements)
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory); string path;
        while (!File.Exists(path = Path.Combine(at!.FullName, "fixtures", "Canonical", "PowerHeader", name + ".drawing.firmament"))) at = at.Parent;
        var result = FirmamentDrawingCompiler.Generate(path, Path.Combine(folder, name), null, new DrawingGenerationOptions());
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        Assert.Equal(requirements, result.Artifacts!.Drawing.Pages[1].Tables.Single(t => t.Identity == "INSPECTION PLAN").Rows.Count);
    }
}
