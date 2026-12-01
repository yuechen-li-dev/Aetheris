using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

[Trait("Suite", "EdgeFinish")]
public sealed class CoaxialChamferTests
{
    [Theory]
    [InlineData("hemisphere-rim-two-distances", 1)]
    [InlineData("hemisphere-rim-chamfered-to-its-center", 0)]
    [InlineData("hemisphere-rim-distance-1-angle-45", 1)]
    [InlineData("hemisphere-rim-distance-2-angle-45", 1)]
    [InlineData("ball-segment-rim-two-distances", 1)]
    [InlineData("ball-segment-rim-chamfered-to-its-center", 0)]
    public void SphericalCapChamferReimportsAndMeshesAsOneClosedSolid(string fixture, int planeCount)
    {
        var source = Fixture("Chamfer", fixture);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        Assert.Contains(new FirmamentFeatureReceipt("Body", "EdgeFinish", "Break"), built.Value.MaterializedFeatures);
        var step = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(step.IsSuccess, string.Join("\n", step.Diagnostics));
        var supports = step.Value.Geometry.Surfaces.Select(s => s.Value.Kind).ToArray();
        Assert.Single(supports, kind => kind == SurfaceGeometryKind.Sphere);
        Assert.Single(supports, kind => kind == SurfaceGeometryKind.Cone);
        Assert.Equal(planeCount, supports.Count(kind => kind == SurfaceGeometryKind.Plane));
        AssertWatertight(step.Value);
    }

    [Fact]
    public void DistanceAngleUsesTheSelectedDiskAsTheAngleReference()
    {
        var source = Fixture("Chamfer", "hemisphere-rim-distance-1-angle-45").Replace("45deg", "30deg", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var cone = Assert.Single(built.Value.RuntimeBody!.Geometry.Surfaces.Select(s => s.Value), s => s.Cone is not null).Cone!.Value;
        Assert.Equal(double.Pi / 3d, cone.SemiAngleRadians, 10);
    }

    [Fact]
    public void LobedPlateTransitiveBoundarySamplingProducesAWatertightStlMesh()
    {
        var built = FirmamentBuildAndExport.CompileSource(Fixture("Fillet", "lobed-plate-rims"));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var step = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(step.IsSuccess, string.Join("\n", step.Diagnostics));
        AssertWatertight(step.Value);
    }

    private static string Fixture(string kind, string name) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/{kind}/BrepBench/{name}.firmament"));

    private static void AssertWatertight(BrepBody body)
    {
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
        { ChordTolerance = 0.002d, AngularToleranceRadians = double.Pi / 90d, MaximumSegments = 1024 });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight && topology.IsOutwardOriented, topology.ToString());
    }
}
