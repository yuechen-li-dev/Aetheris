using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Holes")]
public sealed class BoxShaftConstructionTests
{
    private static string Source(string face, string end) => $$"""
        Model ShaftPlate {
          units: mm
          Box Stock { size: [20mm, 20mm, 10mm] }
          Modify Stock {
            Hole<Shaft> Mount { on: {{face}}; center: Point2(1.5mm, -1mm); diameter: 4mm; end: {{end}} }
          }
        }
        """;

    [Fact]
    public void ThroughShaftKeepsItsPlacementAndSemanticParentage()
    {
        var built = FirmamentBuildAndExport.CompileSource(Source("+Z", "ThroughAll"));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics));
        var hole = Assert.Single(FirmamentHoleMeasurement.MeasureAll(built.Value));
        Assert.Equal([1.5, -1, 10], hole.EntryMm);
        Assert.Equal([1.5, -1, 0], hole.ExitMm);
        Assert.Equal(4, hole.DiameterMm);
        var owned = built.Value.RuntimeCorrespondence!.Descendants.Where(d => d.SourceStableId == "hole:Stock.Mount");
        Assert.Single(owned, d => d.Role == SemanticTopologyRole.HoleEntryLoop);
        Assert.Single(owned, d => d.Role == SemanticTopologyRole.HoleExitLoop);
        Assert.Single(owned, d => d.Role == SemanticTopologyRole.HoleWallFace);
        Assert.Contains("CYLINDRICAL_SURFACE", built.Value.StepText);
        Assert.Contains("MANIFOLD_SOLID_BREP", built.Value.StepText);
    }

    [Fact]
    public void BlindShaftHasAFlatFloorThreeMillimetresBelowTheEntry()
    {
        var built = FirmamentBuildAndExport.CompileSource(Source("+Z", "Blind(3mm); termination: Flat"));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics));
        var body = Step242Importer.ImportBody(built.Value.StepText).Value;
        var wall = Assert.Single(built.Value.RuntimeCorrespondence!.Descendants,
            d => d.Role == SemanticTopologyRole.HoleWallFace && d.SourceStableId == "hole:Stock.Mount");
        Assert.Equal(2, built.Value.RuntimeBody!.GetFaceSurface(wall.Face!.Value).Cylinder!.Value.Radius);
        var circles = body.Geometry.Curves.Select(c => c.Value.Circle3).Where(c => c.HasValue).Select(c => c!.Value);
        Assert.Equal([7d, 10d], circles.Select(c => c.Center.Z).Distinct().Order().ToArray());
    }

    [Fact]
    public void UnsupportedPlacementCannotSilentlyBecomeAVerticalShaft()
    {
        var built = FirmamentBuildAndExport.CompileSource(Source("CurvedWall", "ThroughAll"));
        Assert.False(built.IsSuccess);
        Assert.NotEmpty(built.Diagnostics);
    }
}
