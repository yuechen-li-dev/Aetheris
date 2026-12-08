using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class CircularSweepTests
{
    [Theory]
    [InlineData("pipe-on-planar-cubic", 20800d * Math.PI)]
    [InlineData("pipe-on-twisted-cubic", 2560d * Math.PI)]
    public void CubicSpinesBuildAndRoundTripConstantCircularSections(string fixture, double volume)
    {
        var source = FirmamentCorpusHarness.ReadFixtureText($"fixtures/Regression/Spline/BrepBench/{fixture}.firmament");
        var result = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(item => item.Message)));
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(item => item.Message)));
        var body = imported.Value;
        Assert.Equal(4, body.Geometry.Surfaces.Count(entry => entry.Value.BSplineSurfaceWithKnots is { IsRational: false }));
        Assert.Equal(2, body.Geometry.Surfaces.Count(entry => entry.Value.Plane.HasValue));
        var policy = new SurfaceMeshPolicy(0.002d, Math.PI / 90d, 8, 1024);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var mesh, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(mesh, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight && topology.IsOutwardOriented, topology.ToString());
        Assert.InRange(Math.Abs(topology.SignedVolume / volume - 1d), 0d, 0.001d);
    }

    [Fact]
    public void PaperclipDisplayMesh_PreservesBoundedBendsAndClosedTopology()
    {
        var compiled = FirmamentBuildAndExport.CompileSource(PaperclipTemplateLibrary.Source);
        Assert.True(compiled.IsSuccess);
        var body = Step242Importer.ImportBody(compiled.Value.StepText).Value;
        var options = Aetheris.Kernel.Core.Brep.Tessellation.DisplayTessellationOptions.Default;
        Assert.True(Aetheris.Kernel.Core.Brep.Tessellation.SurfaceMeshIrTessellator.TryBuild(body,
            Aetheris.Kernel.Core.Brep.Tessellation.SurfaceMeshPolicy.FromDisplayOptions(options), out var mesh));
        var bends = mesh.Patches.Where(patch => patch.Support.Kind == Aetheris.Kernel.Core.Brep.Tessellation.SurfaceMeshSupportKind.Torus).ToArray();
        Assert.Equal(3, bends.Length);
        Assert.All(bends, patch => { Assert.False(patch.HasPeriodicUSeam); Assert.True(patch.HasPeriodicVSeam); });
        Assert.True(Aetheris.Kernel.Core.Brep.Tessellation.SurfaceMeshIrTessellator.TryLowerToTriangleMesh(mesh, out _, out var topology));
        Assert.True(topology.IsWatertight);
        var byId = mesh.Vertices.ToDictionary(vertex => vertex.Id);
        // The centerline bend joins all occur at y >= 14 mm, except the lower
        // return at y = 0. No bend may complete its un-authored other half.
        foreach (var patch in bends)
        {
            var centerY = patch.Support.Torus!.Value.Center.Y;
            foreach (var id in patch.Cells.SelectMany(cell => cell.VertexIds).Distinct())
            {
                var y = byId[id].Position.Y;
                if (centerY > 1) Assert.True(y >= centerY - 0.500001);
                else Assert.True(y <= centerY + 0.500001);
            }
        }
    }

    [Fact]
    public void ConceptPathCircularSweep_ProducesAnalyticEnclosedStepRoundTrip()
    {
        var result = FirmamentBuildAndExport.CompileSource(SimpleSweep);
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Diagnostics.Select(x => x.Message)));
        var report = Assert.IsType<FirmamentSweepReport>(result.Value.Sweep);
        Assert.Equal(2, report.Cylinders);
        Assert.Equal(1, report.Tori);
        Assert.Equal(2, report.Planes);
        Assert.True(report.EnclosedManifold);
        Assert.True(report.StepReimportSucceeded);
        Assert.True(report.StepReimportedManifold);
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess);
        Assert.Contains(imported.Value.Topology.Faces, face => imported.Value.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Torus);
    }

    [Fact]
    public void StandardPaperclipTemplate_SpecializesIntoRecognizableManufacturableSweep()
    {
        var result = FirmamentBuildAndExport.CompileSource(PaperclipTemplateLibrary.Source);
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Diagnostics.Select(x => x.Message)));
        var report = Assert.IsType<FirmamentWireFormReport>(result.Value.WireForm);
        Assert.Equal(7, report.OperationCount);
        Assert.Equal(1, report.DiameterMm, 9);
        Assert.Equal("Standard.Materials.StainlessSteel.304_Annealed", report.Material);
        Assert.Equal(4, report.Cylinders);
        Assert.Equal(3, report.Tori);
        Assert.Equal(11, report.Bounds[3] - report.Bounds[0], 9);
        Assert.Equal(25, report.Bounds[4] - report.Bounds[1], 9);
        Assert.Equal(1, report.Bounds[5] - report.Bounds[2], 9);
        Assert.Equal(58 + 12 * Math.PI, report.TotalWireLengthMm, 9);
        Assert.Equal(95.6991118431, report.TotalWireLengthMm, 9);
        Assert.Equal(0, report.RationalProductSurfaces);
        Assert.Equal(0, report.FacetedFallback);
        Assert.True(report.EnclosedManifold);
        Assert.True(report.StepReimportSucceeded);
        Assert.True(report.StepReimportedManifold);
        Assert.True(report.MassKilograms > 0);
    }

    [Theory]
    [InlineData("Diameter: 0mm", "firmament-sweep-section-invalid")]
    [InlineData("Radius: 0.4mm; Turn: 90deg", "firmament-sweep-bend-radius-too-small")]
    public void InvalidSweep_FailsWithEngineeringDiagnostic(string replacement, string diagnostic)
    {
        var source = replacement.StartsWith("Diameter", StringComparison.Ordinal)
            ? SimpleSweep.Replace("Diameter: 1mm", replacement, StringComparison.Ordinal)
            : SimpleSweep.Replace("Radius: 5mm; Turn: 90deg", replacement, StringComparison.Ordinal);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, item => item.Message.Contains(diagnostic, StringComparison.Ordinal));
    }

    [Fact]
    public void AirValidation_IdentifiesDisconnectedSegmentPair()
    {
        var parsed = CircularSweepAuthoring.Parse(SimpleSweep);
        Assert.True(parsed.IsSuccess);
        var first = parsed.Value.Path.Segments[0];
        var broken = parsed.Value.Path.Segments[1] with { Geometry = new LineArcLineSegment2D((100, 100), (110, 100)) };
        var feature = parsed.Value with { Path = parsed.Value.Path with { Segments = [first, broken] } };
        var result = CircularSweepBRepMaterializer.Build(feature);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, item => item.Message.Contains("firmament-sweep-path-disconnected", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(90, true)]
    [InlineData(-90, true)]
    [InlineData(90, false)]
    public void ProfileArcSweep_ExportsAnalyticWallsAndExpectedEndLoops(int turn, bool hollow)
    {
        var source = SquareDuctElbow.Replace("heading: 90deg", $"heading: {turn}deg", StringComparison.Ordinal)
            .Replace("turn: 90deg", $"turn: {turn}deg", StringComparison.Ordinal);
        if (!hollow)
            source = source.Replace("Sweep<Hollow>", "Sweep", StringComparison.Ordinal)
                .Replace("wallThickness: 2mm", "", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Equal(hollow ? 10 : 6, body.Topology.Faces.Count());
        var radii = body.Topology.Faces.Select(face => body.GetFaceSurface(face.Id).Cylinder)
            .Where(cylinder => cylinder.HasValue).Select(cylinder => cylinder!.Value.Radius).Order().ToArray();
        Assert.Equal(hollow ? [21d, 23d, 37d, 39d] : new[] { 21d, 39d }, radii);
        var rims = body.Topology.Faces.Where(face => face.LoopIds.Count == 2).ToArray();
        Assert.Equal(hollow ? 2 : 0, rims.Length);
        Assert.All(rims, face => Assert.Equal(SurfaceGeometryKind.Plane, body.GetFaceSurface(face.Id).Kind));
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass));
        Assert.Equal(Math.PI / 2 * 30 * (hollow ? 324 - 196 : 324), mass.SignedVolume, 7);
    }

    [Theory]
    [InlineData("wallThickness: 2mm", "wallThickness: 9mm", "firmament-sweep-wall-offset-invalid")]
    [InlineData("radius: 30mm", "radius: 9mm", "firmament-sweep-bend-radius-too-small")]
    public void ProfileArcSweep_RejectsDegenerateWallOrBend(string original, string replacement, string diagnostic)
    {
        var built = FirmamentBuildAndExport.CompileSource(SquareDuctElbow.Replace(original, replacement, StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, item => item.Message.Contains(diagnostic, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("mitered-elbow", 10, 0)]
    [InlineData("mitered-picture-frame", 24, 0)]
    [InlineData("mitered-pipe-on-cube-edges", 5, 2)]
    public void MiterSweep_SharesAnalyticJunctionsAcrossStepAndStl(string fixture, int faceCount, int ellipseCount)
    {
        var body = RoundTrip(SweepFixture(fixture));
        Assert.Equal(faceCount, body.Topology.Faces.Count());
        var ellipses = body.Topology.Edges.Select(edge => body.TryGetEdgeCurveGeometry(edge.Id, out var curve) ? curve?.Ellipse3 : null)
            .Where(ellipse => ellipse.HasValue).Select(ellipse => ellipse!.Value).ToArray();
        Assert.Equal(ellipseCount, ellipses.Length);
        Assert.All(ellipses, ellipse =>
        {
            Assert.Equal(2, ellipse.MinorRadius, 9);
            Assert.Equal(2 * Math.Sqrt(2), ellipse.MajorRadius, 9);
        });
        AssertWatertightMesh(body);
    }

    [Fact]
    public void MiterSweep_RejectsOverlappingCuts()
    {
        var source = SweepFixture("mitered-elbow").Replace("length: 40mm", "length: 5mm", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains("Miter cuts meet inside the section", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void RoundEndedHelix_ReimportsBothHemispheresAndMeshesTheirSharedRims()
    {
        var body = RoundTrip(SweepFixture("helical-pipe-round-ends"));
        var hemispheres = body.Topology.Faces.Select(face => body.GetFaceSurface(face.Id).Sphere)
            .Where(sphere => sphere.HasValue).Select(sphere => sphere!.Value).OrderBy(sphere => sphere.Center.Z).ToArray();
        Assert.Equal(2, hemispheres.Length);
        Assert.All(hemispheres, sphere => Assert.Equal(1d, sphere.Radius));
        Assert.True(hemispheres[0].Axis.Y < 0d);
        Assert.True(hemispheres[1].Axis.Y > 0d);
        AssertWatertightMesh(body);
    }

    private static BrepBody RoundTrip(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
        return imported.Value;
    }

    private static void AssertWatertightMesh(BrepBody body)
    {
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
            { ChordTolerance = 0.002, AngularToleranceRadians = Math.PI / 90, MaximumSegments = 1024 });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var mesh, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(mesh, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight);
    }

    private static string SquareDuctElbow => SweepFixture("square-duct-elbow");

    private static string SweepFixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
        "..", "..", "..", "..", "fixtures", "Canonical", "Features", "Sweep", name + ".firmament"));

    private const string SimpleSweep = """
        Model BentWire {
            Units: mm
            Concept Path WirePath {
                Start: Point2(0mm, 0mm)
                Heading: 0deg
                Line Lead { Length: 20mm }
                Arc Bend { Radius: 5mm; Turn: 90deg }
                Line Tail { Length: 15mm }
            }
            Sweep Wire {
                Path: WirePath
                Diameter: 1mm
                Material: Standard.Materials.StainlessSteel.304_Annealed
            }
        }
        """;
}
