using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class ShellConstructionTests
{
    [Theory]
    [InlineData(6, 3, 251.94126154155704)]
    [InlineData(3, 6, 145.4634119356697)]
    [InlineData(4, 4, 154.98523757709646)]
    public void SpheroidCavityFollowsTheNormalAtEveryLatitude(int a, int c, double volume)
    {
        var source = Source("spheroid-wall").Replace("equator: 6mm, pole: 3mm", $"equator: {a}mm, pole: {c}mm", StringComparison.Ordinal);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var report = Assert.IsType<FirmamentHollowBodyReport>(result.Value.Hollow);
        Assert.False(report.WitnessExact);
        Assert.Empty(report.Openings);
        Assert.Equal(0, report.RimFaces);
        Assert.Equal(volume, double.Parse(report.AnalyticVolume["analytic=".Length..], System.Globalization.CultureInfo.InvariantCulture), 9);
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Bodies);
        Assert.Equal(2, body.Topology.Shells.Count());
        var walls = body.Geometry.Surfaces.Where(s => s.Value.SurfaceOfRevolution.HasValue)
            .Select(s => s.Value.SurfaceOfRevolution!.Value.Directrix.BSpline3!.Value).ToArray();
        Assert.Equal(2, walls.Length);
        foreach (var wall in walls)
        {
            var sign = Math.Sign(wall.ControlPoints[0].Z);
            Assert.NotEqual(0, sign);
            // Sample between spline knots as well as at the two axial limits.
            for (var i = 0; i <= 257; i++)
            {
                var angle = i * Math.PI / 514;
                var (sin, cos) = Math.SinCos(angle);
                var point = wall.Evaluate(angle);
                var normal = new Vector3D(sin / a, 0, sign * cos / c);
                var delta = new Point3D(a * sin, 0, sign * c * cos) - point;
                Assert.InRange((delta - normal * (1 / normal.Length)).Length, 0, 1e-7);
            }
        }
        var policy = new SurfaceMeshPolicy(0.01, Math.PI / 45, 8, 512);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var mesh), mesh.ToString());
        Assert.True(mesh.IsWatertight && mesh.IsOutwardOriented, mesh.ToString());
        Assert.InRange(mesh.SignedVolume, volume * 0.995, volume * 1.005);
    }

    [Theory]
    [InlineData("1mm", "1.5mm", "SpheroidOffsetSingular")]
    [InlineData("1mm", "2mm", "SpheroidOffsetSingular")]
    [InlineData("equator, equator", "equator, 5mm", "hollow-spheroid-required")]
    [InlineData("wallThickness: wall", "wallThickness: wall; region: UpperHalf", "hollow-spheroid-required")]
    [InlineData("wallThickness: wall", "wallThickness: wall; openings: [Top]", "hollow-spheroid-closed")]
    public void RejectsSingularOrUnsupportedSpheroidWalls(string before, string after, string diagnostic)
    {
        var result = FirmamentBuildAndExport.CompileSource(Source("spheroid-wall").Replace(before, after, StringComparison.Ordinal));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(diagnostic, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("2mm", 2)]
    [InlineData("1.5mm", 2.5)]
    public void TrayRoundsShareTheSamePathThroughConvexAndReflexCorners(string wall, double innerRadius)
    {
        var source = Source("l-tray-with-a-rounded-floor").Replace("wall: Length = 2mm", $"wall: Length = {wall}", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var corners = imported.Value.Geometry.Surfaces.Where(s => s.Value.Torus.HasValue)
            .Select(s => s.Value.Torus!.Value).GroupBy(t => t.Center).ToArray();
        Assert.Equal(6, corners.Length);
        Assert.Single(corners, g => g.Key == new Point3D(25, 25, 4));
        foreach (var corner in corners)
        {
            Assert.Equal(4, corner.Key.Z, 9);
            var major = corner.Key == new Point3D(25, 25, 4) ? 9 : 1;
            Assert.All(corner, t => Assert.Equal(major, t.MajorRadius, 9));
            Assert.Equal(new[] { innerRadius, 4 }, corner.Select(t => t.MinorRadius).Order());
        }
    }

    [Theory]
    [InlineData("heel - wall", "1.9mm", "reaches face")]
    [InlineData("heel: Length = 4mm", "heel: Length = 5.1mm", "uniform-rounding-radius-too-large")]
    [InlineData("openings: [Top]", "openings: [Top, Bottom]", "exactly one exposed planar cap")]
    public void TrayRequiresAnExistingFloorAndClearOrConcentricRounds(string before, string after, string diagnostic)
    {
        var source = Source("l-tray-with-a-rounded-floor").Replace(before, after, StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains(diagnostic, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("l-tray-with-a-rounded-floor", 1, 9191.538755721554)]
    [InlineData("box-hollowed", 2, 288)]
    [InlineData("box-open-top-outward", 1, 345.218284906)]
    [InlineData("hopper-open-at-both-ends", 1, 7193.06519755)]
    [InlineData("cone-open-base", 1, 151.952728002)]
    [InlineData("rounded-puck-hollowed-past-its-rounds", 2, 957.972599532)]
    [InlineData("rounded-hemisphere-hollowed-past-its-round", 2, 244.192733165)]
    [InlineData("bored-frustum", 2, 206.646983436)]
    [InlineData("torus-hollowed", 2, 207.261692423)]
    [InlineData("half-torus-open-ends", 1, 103.630846211)]
    public void StepRoundTripPreservesMaterialAndCavity(string name, int shells, double volume)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(name));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        Assert.Equal(shells == 2, built.Value.StepText.Contains("BREP_WITH_VOIDS(", StringComparison.Ordinal));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Bodies);
        Assert.Equal(shells, body.Topology.Shells.Count());
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
            { ChordTolerance = 0.002, AngularToleranceRadians = Math.PI / 90, MaximumSegments = 1024 });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.Equal(shells == 1, report.IsConnected);
        Assert.True(report.IsWatertight && report.IsOutwardOriented, report.ToString());
        Assert.InRange(report.SignedVolume, volume * 0.999, volume * 1.001);
    }

    [Theory]
    [InlineData("box-hollowed", "[1mm, 1mm, 1mm]", "[0mm, 1mm, 1mm]", "box-void-containment")]
    [InlineData("hopper-open-at-both-ends", "thickness: 2mm", "thickness: 4.5mm", "closes the rectangular bore")]
    [InlineData("torus-hollowed", "radius: 1.5mm", "radius: 2mm", "revolve-inner-loops-not-supported")]
    [InlineData("bored-frustum", "length: 2 * u", "length: 4 * u", "revolve-inner-loops-not-supported")]
    public void RejectsTouchingOrEscapingInnerWalls(string name, string before, string after, string diagnostic)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(name).Replace(before, after, StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains(diagnostic, StringComparison.Ordinal));
    }

    private static string Source(string name) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Shell/BrepBench/{name}.firmament"));
}
