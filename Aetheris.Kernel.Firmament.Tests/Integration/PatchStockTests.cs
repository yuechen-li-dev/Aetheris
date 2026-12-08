using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

[Trait("Suite", "EdgeFinish")]
public sealed class PatchStockTests
{
    [Fact]
    public void DomeAndFilletReimportAsWatertightSolidsWithRollingBallContact()
    {
        var stock = Reimport(Source("Sculpting", "bezier-dome"));
        var roof = Assert.Single(stock.Geometry.Surfaces, entry => entry.Value.BSplineSurfaceWithKnots is not null)
            .Value.BSplineSurfaceWithKnots!;
        Assert.Equal(new Point3D(10d, 10d, 10.5d), roof.Evaluate(0.5d, 0.5d));
        Assert.Equal(5, stock.Geometry.Surfaces.Count(entry => entry.Value.Kind == SurfaceGeometryKind.Plane));
        AssertMesh(stock, 3150d);

        var rounded = Reimport(Source("Fillet", "bezier-dome-one-edge"));
        var patches = rounded.Geometry.Surfaces.Select(entry => entry.Value.BSplineSurfaceWithKnots)
            .OfType<BSplineSurfaceWithKnots>().ToArray();
        Assert.Equal(2, patches.Length);
        Assert.All(patches, patch => Assert.False(patch.IsRational));
        var trimmed = Assert.Single(patches, patch => patch.DegreeV == 3);
        var blend = Assert.Single(patches, patch => patch.DegreeV > 3);
        var wallNormal = new Vector3D(0d, -1d, 0d);
        foreach (var u in new[] { 0.1d, 0.25d, 0.5d, 0.75d, 0.9d })
        {
            var contact = trimmed.Evaluate(u, 0d);
            var v = contact.Y / 20d;
            const double h = 1e-5;
            var du = (roof.Evaluate(u + h, v) - roof.Evaluate(u - h, v)) * (0.5d / h);
            var dv = (roof.Evaluate(u, v + h) - roof.Evaluate(u, v - h)) * (0.5d / h);
            Assert.True(du.Cross(dv).TryNormalize(out var normal));
            var center = contact - normal;
            Assert.InRange(center.Y, 1d - 1e-7, 1d + 1e-7);
            Assert.InRange((contact - roof.Evaluate(u, v)).Length, 0d, 1e-7);
            var angle = double.Acos(normal.Dot(wallNormal));
            var transverse = (normal - wallNormal * normal.Dot(wallNormal)) * (1d / double.Sin(angle));
            for (var section = 0; section <= 8; section++)
            {
                var t = section / 8d;
                var (sin, cos) = double.SinCos(t * angle);
                var expected = center + wallNormal * cos + transverse * sin;
                // The blend chart keeps X fixed instead of parameterizing by the ball center.
                var actual = blend.Evaluate(expected.X / 20d, t);
                Assert.InRange((actual - expected).Length, 0d, 2e-7);
            }
        }
        for (var section = 0; section <= 8; section++)
        {
            Assert.Equal(0d, blend.Evaluate(0d, section / 8d).X, 10);
            Assert.Equal(20d, blend.Evaluate(1d, section / 8d).X, 10);
        }
        AssertMesh(rounded, 3149.170713175d);
    }

    [Fact]
    public void PatchStockReplaysAndRejectsAnOversizedRadius()
    {
        var source = Source("Fillet", "bezier-dome-one-edge");
        var sculpt = SculptingAuthoring.Compile(source);
        Assert.True(sculpt.IsSuccess, string.Join("\n", sculpt.Diagnostics));
        var state = Assert.IsType<BodyState>(sculpt.OutputState);
        var authority = Assert.IsType<ConstructionState>(state.ConstructionAuthority);
        Assert.IsType<PatchStockConstruction>(authority.Base);
        var replay = ConstructionStateReplayer.Replay(authority);
        Assert.True(replay.IsSuccess, string.Join("\n", replay.Diagnostics));
        Assert.Equal(state.StateId, replay.OutputState!.StateId);

        var tooLarge = SculptingAuthoring.Compile(source.Replace("radius: 1mm", "radius: 4mm", StringComparison.Ordinal));
        Assert.False(tooLarge.IsSuccess);
        Assert.Contains(tooLarge.Diagnostics, diagnostic => diagnostic.Code == "sculpt-patch-stock-invalid");
    }

    [Theory]
    [InlineData("saddle-drum", 1, 640d * double.Pi)]
    [InlineData("saddle-drum-bored", 2, 550d * double.Pi)]
    public void RoundFootprintRetainsTheBilinearRoofAndProducesClosedMesh(string fixture, int loopCount, double volume)
    {
        var source = Source("Geometry", fixture);
        var body = Reimport(source);
        var roof = Assert.Single(body.Topology.Faces, face => body.GetFaceSurface(face.Id).BSplineSurfaceWithKnots is not null);
        Assert.Equal(loopCount, roof.LoopIds.Count);
        var support = body.GetFaceSurface(roof.Id).BSplineSurfaceWithKnots!;
        Assert.Equal((1, 1), (support.DegreeU, support.DegreeV));
        Assert.Equal(10d, support.Evaluate(0.5d, 0.5d).Z, 10);
        AssertMesh(body, volume);

        var badFloor = SculptingAuthoring.Compile(source.Replace("floor: 0mm", "floor: 7mm", StringComparison.Ordinal));
        Assert.False(badFloor.IsSuccess);
        Assert.Contains(badFloor.Diagnostics, item => item.Message.Contains("positive stock height", StringComparison.Ordinal));
    }

    [Fact]
    public void CylinderRimUsesAnalyticSupports()
    {
        var body = Reimport(Source("Fillet", "nurbs-cylinder-rim"));
        Assert.Single(body.Geometry.Surfaces, entry => entry.Value.Kind == SurfaceGeometryKind.Cylinder);
        Assert.Single(body.Geometry.Surfaces, entry => entry.Value.Kind == SurfaceGeometryKind.Torus);
        Assert.DoesNotContain(body.Geometry.Surfaces, entry => entry.Value.BSplineSurfaceWithKnots is not null);
        AssertMesh(body, 778.957433419712d);
    }

    private static string Source(string folder, string name) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/{folder}/BrepBench/{name}.firmament"));

    private static BrepBody Reimport(string source)
    {
        var result = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        return imported.Value;
    }

    private static void AssertMesh(BrepBody body, double volume)
    {
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
        { ChordTolerance = 0.002d, AngularToleranceRadians = double.Pi / 90d, MaximumSegments = 1024 });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight && topology.IsOutwardOriented, topology.ToString());
        Assert.InRange(topology.SignedVolume, volume - 1d, volume + 1d);
    }
}
