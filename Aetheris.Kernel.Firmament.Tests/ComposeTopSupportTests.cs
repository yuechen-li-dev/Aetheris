using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>A pick on a Compose Base's top reports <c>face(Stock.Top)</c>: it carries the frame a hole is placed in, and
/// a hole written with that selector binds to the upright entry.</summary>
[Trait("Suite", "Profile")]
public sealed class ComposeTopSupportTests
{
    private const string Plate = """
        Model Plate {
            units: mm
            Profile Outline = Rect2 { center: [0mm, 0mm]; size: [60mm, 30mm] }
            Compose Plate {
                Base Stock { profile: Outline; from: 0mm; to: 8mm }
                HOLE
            }
        }
        """;

    private static FirmamentStepExportResult Build(string hole)
    {
        var build = FirmamentBuildAndExport.CompileSource(Plate.Replace("HOLE", hole, StringComparison.Ordinal));
        Assert.True(build.IsSuccess, string.Join("; ", build.Diagnostics.Select(item => item.Message)));
        return build.Value;
    }

    [Fact]
    public void BaseTopCarriesTheWorldFrameAndExcludesExistingOpenings()
    {
        var built = Build("Hole<Shaft> bore { On: +Z; Center: [10mm, 5mm]; Diameter: 4mm; End: ThroughAll }");
        var top = Assert.Single(built.RuntimeCorrespondence!.Descendants, face => face.FirmamentSelector == "face(Stock.Top)");
        var frame = Assert.IsType<PlanarFaceSupport>(PlanarFaceThroughHole.SupportForSelection(built.RuntimeBody!, top));
        Assert.Equal([0d, 0d, 8d], frame.Origin);
        Assert.Equal([1d, 0d, 0d], frame.X);
        Assert.Equal([0d, 1d, 0d], frame.Y);
        var opening = Assert.Single(frame.ExcludedDisks);
        Assert.Equal(10d, opening.Center[0], 9);
        Assert.Equal(5d, opening.Center[1], 9);
        var bottom = Assert.Single(built.RuntimeCorrespondence.Descendants, face => face.FirmamentSelector == "face(Stock.Bottom)");
        Assert.Null(PlanarFaceThroughHole.SupportForSelection(built.RuntimeBody!, bottom));
    }

    [Fact]
    public void HoleOnTheBaseTopSelectorBuildsLikeTheUprightAxis()
    {
        var byAxis = Build("Hole<Shaft> bore { On: +Z; Center: [10mm, 5mm]; Diameter: 4mm; End: ThroughAll }");
        var bySelector = Build("Hole<Shaft> bore { On: face(Stock.Top); Center: [10mm, 5mm]; Diameter: 4mm; End: ThroughAll }");
        Assert.Equal(byAxis.RuntimeBody!.Topology.Faces.Count(), bySelector.RuntimeBody!.Topology.Faces.Count());
        Assert.Contains(bySelector.RuntimeCorrespondence!.Descendants, face => face.FirmamentSelector == "face(bore.Wall)");
    }
}
