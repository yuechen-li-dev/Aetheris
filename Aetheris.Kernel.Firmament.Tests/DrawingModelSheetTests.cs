using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Drawing;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Sheets dimensioned from a supplier's STEP model when no complete definition can be proved.</summary>
[Trait("Suite", "Drawing")]
public sealed class DrawingModelSheetTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory!.FullName;
    }

    private static string Nist(string name) => Path.Combine(Root(), "testdata/step242/nist", name);

    private sealed class Scratch : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(Root(), "artifacts/local/tests/drawing-model", Guid.NewGuid().ToString("N"));
        public Scratch() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }

    private static DrawingCompileArtifacts Sheets(string file, string output, DrawingGenerationOptions? options = null)
    {
        var result = FirmamentDrawingCompiler.GenerateBest(Nist(file), output, null, options ?? new());
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        return result.Artifacts!;
    }

    [Fact]
    public void EveryHoleAndRequirementIsReadableFromATableRowAlone()
    {
        using var scratch = new Scratch();
        var made = Sheets("CTC/nist_ctc_03_asme1_ap242-e2.stp", scratch.Path); var drawing = made.Drawing;
        Assert.Equal("ModelDimensions", drawing.DefinitionEvidence!.Family);
        Assert.False(drawing.DefinitionEvidence.NominalGeometryComplete);

        // Fifteen holes, each with a position; the part's slots are not holes.
        var positions = drawing.Pages.SelectMany(p => p.Tables).Where(t => t.Kind == DrawingTableKind.HoleCoordinates).SelectMany(t => t.Rows).ToArray();
        Assert.Equal(15, positions.Length);
        Assert.Equal(["H4", "0", "0", "1.908"], positions.Single(r => r[0] == "H4")); // datum B is the zero of X and Y
        Assert.Equal(["H1", "-132.867", "-109.474", "78.108"], positions.Single(r => r[0] == "H1"));

        // One row for each record of the file, naming the feature rather than pointing at it.
        var file = Step242SemanticPmiInspector.Inspect(File.ReadAllText(Nist("CTC/nist_ctc_03_asme1_ap242-e2.stp"))).Items;
        var stated = drawing.Pages.SelectMany(p => p.Tables).Where(t => t.Identity.StartsWith("TOLERANCES", StringComparison.Ordinal)).SelectMany(t => t.Rows).ToArray();
        Assert.Equal(file.Select(i => "#" + i.EntityId).Order(), stated.Select(r => r[5]).Where(s => s.Length > 0).Order());
        Assert.Contains(stated, r => r[1] == "POSITION" && r[2] == "Ø1.27 (M)" && r[3] == "D | B | C" && r[4] == "H3 (ALL 4)");
        Assert.Contains(stated, r => r[0] == "A" && r[4] == "FLAT Z 0");

        // The same rows without the picture.
        var text = File.ReadAllText(made.TextPath!);
        Assert.Contains("| H1 | -132.867 | -109.474 | 78.108 |", text);
        Assert.Contains("| POSITION | Ø1.27 (M) | D \\| B \\| C | H3 (ALL 4) |", text);
    }

    [Fact]
    public void NoDimensionLineCrossesAViewAndNoLabelsTouch()
    {
        using var scratch = new Scratch();
        var drawing = Sheets("CTC/nist_ctc_05_asme1_ap242-e1.stp", scratch.Path).Drawing;
        var rulers = drawing.Pages.SelectMany(p => p.Annotations.Where(a => a.Identity.StartsWith("level:", StringComparison.Ordinal)).Select(a => (Label: a, View: p.Views.Single(v => v.Identity == a.AssignedView)))).ToArray();
        Assert.NotEmpty(rulers);
        Assert.All(rulers, r => Assert.All(r.Label.Strokes, s => Assert.True(
            Math.Max(s.Start.X, s.End.X) < r.View.GeometryBounds.X || Math.Max(s.Start.Y, s.End.Y) < r.View.GeometryBounds.Y)));
        Assert.Equal(0, drawing.LayoutEvidence.TextTextCollisionsAfter);
        Assert.Contains(drawing.Pages[0].Notes, n => n.Contains("THE FILE IS IN INCHES"));
        // Ten counterbored holes on the flange: one type, its step stated.
        Assert.Contains(drawing.Pages.SelectMany(p => p.Annotations), a => a.EngineeringDisplay == "10X Ø19.05 THRU");
        Assert.Contains(drawing.Pages.SelectMany(p => p.Annotations), a => a.EngineeringDisplay == "C'BORE Ø38.1 × 12.7 DEEP");
    }

    [Fact]
    public void ASectionShowsCutMaterialAndStatedLimitsCloseTheStatus()
    {
        using var scratch = new Scratch();
        var drawing = Sheets("CTC/nist_ctc_01_asme1_ap242-e1.stp", scratch.Path, new(LinearToleranceMillimetres: .2, Material: "6061-T6", AngularToleranceDegrees: .5)).Drawing;
        var section = drawing.Pages.SelectMany(p => p.Views).Single(v => v.Identity.StartsWith("SECTION", StringComparison.Ordinal));
        Assert.Contains(" AT Z -25", section.Identity);
        // Closed outlines, lined: the plate's profile, its four Ø25 and four Ø35 holes, its slot and window.
        var outlines = section.Primitives.Where(p => p.Kind == DrawingPrimitiveKind.CutEdge).ToArray();
        Assert.Equal(11, outlines.Length);
        Assert.All(outlines, o => Assert.True(Math.Abs(o.Points[0].X - o.Points[^1].X) + Math.Abs(o.Points[0].Y - o.Points[^1].Y) < 1e-3));
        Assert.Contains(section.Primitives, p => p.Kind == DrawingPrimitiveKind.Hatch);
        Assert.Equal("MODEL DIMENSIONS", drawing.Pages[0].InformationBlock!.Fields["Status"]);
        Assert.Contains(drawing.Pages[0].Notes, n => n == "UNLESS SPECIFIED: SIZES AND POSITIONS ±0.2, ANGLES ±0.5°.");
    }

    [Fact]
    public void TheSurveyReadsStepsDirectionAndEndsOfEachHole()
    {
        var survey = BrepFeatureSurvey.Read(Step242Importer.ImportBody(File.ReadAllText(Nist("CTC/nist_ctc_04_asme1_ap242-e1.stp"))).Value)!;
        Assert.Equal(56, survey.Holes.Count);
        var stepped = survey.Holes.Where(h => !h.Through && h.Segments.Count == 3).ToArray(); // Ø20 × 20, Ø12 to 40, 118° point, on a tilted face
        Assert.Equal(4, stepped.Length);
        Assert.All(stepped, h =>
        {
            Assert.Equal([20, 12, 12], h.Segments.Select(s => Math.Round(s.FromDiameter, 6)));
            Assert.Equal(40, h.FullDiameterDepth, 6);
            Assert.Equal(118, h.Segments[2].IncludedAngleDegrees, 1);
            Assert.InRange(Math.Abs(h.Direction.Z), .92, .94);
        });
    }
}
