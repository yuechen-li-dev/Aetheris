using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>
/// Local edits that keep apart are proved concurrently and spliced once; the solid is the one cutting them one at a
/// time in the same order gives, entity for entity, and edits that come close are cut one at a time.
/// </summary>
[Trait("Suite", "Holes")]
public sealed class AnalyticPatchBatchTests
{
    private static readonly Direction3D Down = Direction3D.Create(new Vector3D(0, 0, -1));
    private static readonly Direction3D X = Direction3D.Create(new Vector3D(1, 0, 0));

    private const string PlateSource = """
        Model Plate {
            units: mm
            Profile Outline = Rect2 { center: [0mm, 0mm]; size: [100mm, 60mm] }
            Compose Body {
                Base Stock { profile: Outline; from: -10mm; to: 10mm }
            }
        }
        """;

    private static BrepBody Plate()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(PlateSource);
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        return Assert.IsType<BrepBody>(built.Value.RuntimeBody);
    }

    private static BrepImportedEdgeFinish.BlindDrill Drill(double x, double y, double radius = 3) =>
        new(new Point3D(x, y, 10), Down, X, radius, 8, double.Pi * 118 / 180, null);

    private static string Step(BrepBody body)
    {
        var exported = Step242Exporter.ExportBody(body);
        Assert.True(exported.IsSuccess, string.Join("; ", exported.Diagnostics.Select(d => d.Message)));
        return exported.Value;
    }

    private static string OneAtATime(BrepBody body, IEnumerable<BrepImportedEdgeFinish.BlindDrill> drills)
    {
        foreach (var drill in drills)
            body = BrepImportedEdgeFinish.DrillPlanarBlindHole(body, drill.Mouth, drill.Axis, drill.Radial, drill.Radius,
                drill.ShaftDepth, drill.PointAngle, drill.Counterbore);
        return Step(body);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void DrillsThatKeepApartSpliceToTheSolidCutOneAtATime(int threads)
    {
        var drills = new[] { Drill(-30, -15), Drill(0, -15), Drill(30, -15), Drill(-30, 15), Drill(0, 15), Drill(30, 15) };
        var (degree, threshold) = (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork);
        try
        {
            (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork) = (threads, TimeSpan.Zero);
            Assert.Equal(OneAtATime(Plate(), drills), Step(BrepImportedEdgeFinish.DrillPlanarBlindHoles(Plate(), drills)));
        }
        finally
        {
            (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork) = (degree, threshold);
        }
    }

    [Fact]
    public void DrillsThatComeCloseAreCutOneAtATime()
    {
        // The second tool overlaps the first: the batch cannot prove them apart and cuts them in order, so the second
        // is refused against the solid the first left, as cutting them one at a time would refuse it.
        var drills = new[] { Drill(0, 0), Drill(4, 0) };
        var batched = Assert.Throws<ArgumentException>(() => BrepImportedEdgeFinish.DrillPlanarBlindHoles(Plate(), drills));
        var sequential = Assert.Throws<ArgumentException>(() => OneAtATime(Plate(), drills));
        Assert.Equal(sequential.Message, batched.Message);
    }
}
