using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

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
    public void SphericalCapComposeReimportsAndMeshesAsOneClosedSolid(string fixture, int planeCount)
    {
        var source = Fixture("Chamfer", fixture);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        Assert.DoesNotContain(built.Value.MaterializedFeatures, receipt => receipt.Kind == "EdgeFinish");
        var step = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(step.IsSuccess, string.Join("\n", step.Diagnostics));
        var supports = step.Value.Geometry.Surfaces.Select(s => s.Value.Kind).ToArray();
        Assert.Single(supports, kind => kind == SurfaceGeometryKind.Sphere);
        Assert.Single(supports, kind => kind == SurfaceGeometryKind.Cone);
        Assert.Equal(planeCount, supports.Count(kind => kind == SurfaceGeometryKind.Plane));
        AssertWatertight(step.Value);
    }

    [Theory]
    [InlineData("capped-frustum-rim-distance-1-angle-60", 1, 2, 1, 0)]
    [InlineData("wide-sector-rim-distance-3-angle-20", 1, 2, 0, 0)]
    [InlineData("ball-in-conical-seat-distance-3-angle-15", 1, 2, 1, 1)]
    [InlineData("ball-on-plate-rim-distance-1-angle-50", 1, 1, 2, 1)]
    [InlineData("ball-on-post-two-distances", 1, 1, 1, 1)]
    [InlineData("bored-ball-rim-two-distances", 1, 1, 0, 1)]
    [InlineData("bored-ball-rim-chamfered-through-its-bore", 1, 1, 0, 0)]
    [InlineData("lens-rim-two-distances", 2, 1, 0, 0)]
    public void CoaxialRegionsEmitTheExpectedAnalyticFacesAndAClosedMesh(string fixture,
        int spheres, int cones, int planes, int cylinders)
    {
        var built = FirmamentBuildAndExport.CompileSource(Fixture("Chamfer", fixture));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        Assert.DoesNotContain(built.Value.MaterializedFeatures, receipt => receipt.Kind == "EdgeFinish");
        Assert.Contains(built.Value.MaterializedFeatures, receipt => receipt.Kind == "Face");
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var surfaces = imported.Value.Geometry.Surfaces.Select(s => s.Value.Kind).ToArray();
        Assert.Equal(spheres, surfaces.Count(kind => kind == SurfaceGeometryKind.Sphere));
        Assert.Equal(cones, surfaces.Count(kind => kind == SurfaceGeometryKind.Cone));
        Assert.Equal(planes, surfaces.Count(kind => kind == SurfaceGeometryKind.Plane));
        Assert.Equal(cylinders, surfaces.Count(kind => kind == SurfaceGeometryKind.Cylinder));
        AssertWatertight(imported.Value);
    }

    [Theory]
    [InlineData("cylinder-rim-to-point", 1, 1, 0)]
    [InlineData("capped-frustum-rim-distance-1-angle-45", 0, 2, 1)]
    public void AxialComposeEmitsTheSpecifiedContactRimsAndAnalyticShell(string fixture, int cylinders, int cones, int spheres)
    {
        var built = FirmamentBuildAndExport.CompileSource(Fixture("Chamfer", fixture));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        Assert.DoesNotContain(built.Value.MaterializedFeatures, receipt => receipt.Kind == "EdgeFinish");
        Assert.Contains(built.Value.MaterializedFeatures, receipt => receipt.Kind == "Face");
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var surfaces = imported.Value.Geometry.Surfaces.Select(entry => entry.Value).ToArray();
        Assert.Equal(cylinders, surfaces.Count(surface => surface.Cylinder is not null));
        Assert.Equal(cones, surfaces.Count(surface => surface.Cone is not null));
        Assert.Equal(spheres, surfaces.Count(surface => surface.Sphere is not null));
        Assert.Single(surfaces, surface => surface.Plane is not null);
        var rims = imported.Value.Geometry.Curves.Select(entry => entry.Value.Circle3).OfType<Circle3Curve>().ToArray();
        var expected = spheres == 0
            ? new[] { (0d, 5d), (5d, 5d) }
            : new[] { (0d, 2d), (2.1679497056621564d, 3.4452998037747706d), (3.9283587450570825d, 3.0932179958957855d) };
        Assert.Equal(expected.Length, rims.Length);
        foreach (var (station, radius) in expected)
            Assert.Single(rims, rim => double.Abs(rim.Center.Z - station) <= 1e-9 && double.Abs(rim.Radius - radius) <= 1e-9
                && double.Hypot(rim.Center.X, rim.Center.Y) <= 1e-9);
        AssertWatertight(imported.Value);
    }

    [Theory]
    [InlineData("cylinder-rim-to-point", "axis: Up; from: 0mm; to: 5mm", "axis: Up; from: 0mm; to: 4mm", "axial-stack-rim-mismatch")]
    [InlineData("capped-frustum-rim-distance-1-angle-45", "0mm, capZ]", "0mm, shoulderZ]", "axial-stack-cap-mismatch")]
    [InlineData("ball-in-conical-seat-distance-2-angle-30", "from: capZ; to: 5mm", "from: shoulderZ; to: 5mm", "axial-trace-invalid")]
    public void AxialComposeRejectsNonMatchingContacts(string fixture, string from, string to, string diagnostic)
    {
        var source = Fixture("Chamfer", fixture).Replace(from, to, StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, item => item.Source?.Contains(diagnostic, StringComparison.Ordinal) == true
            || item.Message.Contains(diagnostic, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1e-4mm", "36.86989764584402deg", "4e-5mm", "45deg")]
    [InlineData("5mm", "9e-5deg", "2mm", "0.00014147967245802814deg")]
    [InlineData("5mm", "36.86989764584402deg", "4.999995mm", "23.183759583220752deg")]
    [InlineData("5mm", "36.86989764584402deg", "2mm", "71.56497961202682deg")]
    [InlineData("20.89643641429314mm", "20.891423465574775deg", "7.3921661456157555mm", "20.89142292930045deg")]
    [InlineData("26.620282934462363mm", "27.442662504734198deg", "22.819046293970043mm", "27.442662639765278deg")]
    public void SectorChamferTemplateExportsAClosedShellWithTheConeAnchoredOnItsRim(
        string radius, string halfAngle, string distance, string angle)
    {
        var expanded = SpecializeSector(radius, halfAngle, distance, angle, out var diagnostics);
        Assert.True(expanded is not null, string.Join("\n", diagnostics));
        var built = FirmamentBuildAndExport.CompileForMeasurement(expanded!.ExpandedSource);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        Assert.Single(imported.Value.Topology.Shells);
        Assert.Single(imported.Value.Geometry.Surfaces, entry => entry.Value.Sphere is not null);
        var cones = imported.Value.Geometry.Surfaces.Select(entry => entry.Value.Cone).OfType<ConeSurface>().ToArray();
        Assert.Equal(2, cones.Length);
        var chamfer = Assert.Single(cones, cone => cone.PlacementRadius > 0d);
        var rims = imported.Value.Geometry.Curves.Select(entry => entry.Value.Circle3).OfType<Circle3Curve>();
        Assert.Single(rims, rim => (rim.Center - chamfer.PlacementOrigin).Length < 1e-10d
            && double.Abs(rim.Radius - chamfer.PlacementRadius) < 1e-10d);
    }

    [Fact]
    public void SectorChamferTemplateRejectsAChamferThroughThePole()
    {
        var expanded = SpecializeSector("5mm", "36.86989764584402deg", "2mm", "80deg", out var diagnostics);
        Assert.Null(expanded);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Contains("belowPole", StringComparison.Ordinal));
    }

    private static FirmamentHostTemplateExpansion? SpecializeSector(string radius, string halfAngle, string distance, string angle,
        out IReadOnlyList<string> diagnostics) => FirmamentTemplateHostBridge.Expand(
        Fixture("Chamfer", "sector-rim-distance-angle"), "SectorRimChamfer", "Probe",
        new Dictionary<string, FirmamentHostArgument>
        {
            ["radius"] = new(radius), ["halfAngle"] = new(halfAngle), ["distance"] = new(distance), ["angle"] = new(angle),
        }, out diagnostics);

    [Fact]
    public void LobedPlateTransitiveBoundarySamplingProducesAWatertightStlMesh()
    {
        var built = FirmamentBuildAndExport.CompileSource(Fixture("Fillet", "lobed-plate-rims"));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var step = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(step.IsSuccess, string.Join("\n", step.Diagnostics));
        AssertWatertight(step.Value);
    }

    [Theory]
    [InlineData("elliptic-cylinder-rim", 8, 0)]
    [InlineData("elliptic-hole-rim", 8, 0)]
    [InlineData("spline-boss-rim", 16, 0)]
    [InlineData("hole-through-post-at-plate-edge", 0, 2)]
    public void RuledRimsAndOverhangingPostReimportWithClosedNativeAndStepMeshes(string fixture, int splines, int cones)
    {
        var built = FirmamentBuildAndExport.CompileSource(Fixture("Chamfer", fixture));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        AssertWatertight(Assert.IsType<BrepBody>(built.Value.RuntimeBody));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var surfaces = imported.Value.Geometry.Surfaces.Select(entry => entry.Value).ToArray();
        Assert.Equal(splines, surfaces.Count(surface => surface.BSplineSurfaceWithKnots is not null));
        Assert.Equal(cones, surfaces.Count(surface => surface.Cone is not null));
        AssertWatertight(imported.Value);
    }

    [Theory]
    [InlineData("variable-distance-edge", "section-chain", 1)]
    [InlineData("variable-distance-semicircular-rim", "sculpting", 4)]
    public void VariableTransitionsUseTheirSurfaceAuthoringRoutesAndMeshAfterReimport(string fixture, string route, int splines)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Fixture("Chamfer", fixture));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        Assert.Equal(route, built.Value.ExportedBodyCategory);
        Assert.DoesNotContain(built.Value.MaterializedFeatures, receipt => receipt.Kind == "EdgeFinish");
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        Assert.Equal(splines, imported.Value.Geometry.Surfaces.Count(entry => entry.Value.BSplineSurfaceWithKnots is not null));
        AssertWatertight(imported.Value);
    }

    [Theory]
    [InlineData("Chamfer", "variable-distance-semicircular-rim")]
    [InlineData("Fillet", "variable-radius-edge")]
    public void SculptingBlendReplaysFromTheAuthoredSections(string kind, string fixture)
    {
        var sculpt = SculptingAuthoring.Compile(Fixture(kind, fixture));
        Assert.True(sculpt.IsSuccess, string.Join("\n", sculpt.Diagnostics));
        var state = Assert.IsType<BodyState>(sculpt.OutputState);
        var replay = ConstructionStateReplayer.Replay(Assert.IsType<ConstructionState>(state.ConstructionAuthority));
        Assert.True(replay.IsSuccess, string.Join("\n", replay.Diagnostics));
        Assert.Equal(state.StateId, replay.OutputState!.StateId);
        AssertWatertight(replay.OutputState.Body);
    }

    [Theory]
    [InlineData("ball-and-post", 1, 1, 1, 0, 1)]
    [InlineData("boss-s-curve", 0, 2, 0, 0, 2)]
    [InlineData("hole-waist", 0, 1, 0, 0, 0)]
    [InlineData("variable-radius-edge", 0, 0, 0, 1, 0)]
    public void FilletConstructionsPreserveTheirSupportsInStepAndMesh(
        string fixture, int spheres, int tori, int cylinders, int splines, int finishes)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Fixture("Fillet", fixture));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        Assert.Equal(finishes, built.Value.MaterializedFeatures.Count(receipt => receipt.Kind == "EdgeFinish"));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var surfaces = imported.Value.Geometry.Surfaces.Select(entry => entry.Value).ToArray();
        Assert.Equal(spheres, surfaces.Count(surface => surface.Kind == SurfaceGeometryKind.Sphere));
        Assert.Equal(tori, surfaces.Count(surface => surface.Kind == SurfaceGeometryKind.Torus));
        Assert.Equal(cylinders, surfaces.Count(surface => surface.Kind == SurfaceGeometryKind.Cylinder));
        Assert.Equal(splines, surfaces.Count(surface => surface.BSplineSurfaceWithKnots is not null));
        var topology = AssertWatertight(imported.Value);
        if (fixture == "hole-waist")
            Assert.InRange(topology.SignedVolume, 734.65d, 734.87d);
    }

    [Fact]
    public void PairedBossRoundsRejectOverlap()
    {
        var source = Fixture("Fillet", "boss-s-curve").Replace("height: 4mm", "height: 3mm", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, diagnostic => diagnostic.Source == "boss-paired-rounds-unsupported");
    }

    [Theory]
    [InlineData("spline-boss-rim", 8, 1d, false, 1280.739036d)]
    [InlineData("elliptic-cylinder-rim", 4, 2d, false, 1466.548831d)]
    [InlineData("elliptic-hole-rim", 4, 1d, true, 2167.266667d)]
    public void SmoothRimFilletKeepsPolynomialSurfacesAndConstantRadiusSectionsAfterStepReimport(
        string fixture, int patchCount, double radius, bool onHole, double volume)
    {
        var built = FirmamentBuildAndExport.CompileSource(Fixture("Fillet", fixture));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        Assert.Equal("profile-spline-rim-fillet", Assert.Single(built.Value.EngineeringFeatures!).MaterializationRoute);
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var body = imported.Value;
        var splines = body.Topology.Faces.Select(face => (face.Id, Spline: body.GetFaceSurface(face.Id).BSplineSurfaceWithKnots))
            .Where(face => face.Spline is not null).Select(face => (face.Id, Spline: face.Spline!)).ToArray();
        Assert.Equal(2 * patchCount, splines.Length);
        Assert.All(splines, face => Assert.False(face.Spline.IsRational));
        var rounds = splines.Where(face => face.Spline.DegreeV > 1).ToArray();
        Assert.Equal(patchCount, rounds.Length);
        foreach (var (faceId, round) in rounds)
        {
            Assert.Equal(!onHole, body.Bindings.GetFaceBinding(faceId).Orientation.IsAlignedWithSurface);
            foreach (var u in new[] { 0d, 0.125d, 0.5d, 0.875d, 1d })
            {
                var wall = round.Evaluate(u, 0d);
                var cap = round.Evaluate(u, 1d);
                var center = new Point3D(cap.X, cap.Y, wall.Z);
                for (var i = 0; i <= 16; i++)
                    Assert.InRange((round.Evaluate(u, i / 16d) - center).Length, radius - 1e-7, radius + 1e-7);
            }
        }
        Assert.InRange(AssertWatertight(body).SignedVolume, volume - 0.4d, volume + 0.4d);
    }

    [Theory]
    [InlineData("spline-boss-rim", "radius: 1mm", "radius: 4mm", "OffsetFitFailed")]
    [InlineData("elliptic-cylinder-rim", "radius: 2mm", "radius: 3.6mm", "CrossesMinimumCurvatureRadius")]
    [InlineData("elliptic-hole-rim", "size: [30mm, 20mm]", "size: [30mm, 8mm]", "UnsupportedHostOrBreakout")]
    public void SmoothRimFilletRejectsAnOffsetThatDoesNotFit(string fixture, string before, string after, string reason)
    {
        var source = Fixture("Fillet", fixture).Replace(before, after, StringComparison.Ordinal);
        var oversized = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(oversized.IsSuccess);
        Assert.Contains(oversized.Diagnostics, item => item.Message.Contains("ProfileSplineRimFillet" + reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, 33213.4954084936d)]
    [InlineData(true, 33002.55648871564d)]
    public void TracedFrameRimPreservesConcaveCylinderSenseAndMeshesItsCaps(bool withFillet, double volume)
    {
        var source = Fixture("Fillet", "frame-rim-lobe-into-reverse-arc");
        if (!withFillet)
            source = source[..source.IndexOf("    Modify Body {", StringComparison.Ordinal)] + "}";
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var body = imported.Value;
        var reverseWalls = body.Topology.Faces.Count(face =>
            body.GetFaceSurface(face.Id).Cylinder is { } cylinder
            && Math.Abs(cylinder.Axis.Z) == 1d
            && !body.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface);
        Assert.Equal(2, reverseWalls);
        var topology = AssertWatertight(body);
        Assert.InRange(topology.SignedVolume, volume - 1d, volume + 1d);
    }

    [Theory]
    [InlineData("face: +X; target: SharedEdgePlusY; sideDistance: 2mm")]
    [InlineData("face: +Z; target: Boundary")]
    public void MechanicalChamferRejectsLinearSetbacks(string selection)
    {
        var source = $$"""
            Model VariableFinish {
              units: mm
              Box Body { size: [10mm, 10mm, 10mm] }
              Modify Body { EdgeFinish<Chamfer> Bevel { {{selection}}; distance: Linear(1mm, 3mm) } }
            }
            """;
        Assert.False(FirmamentBuildAndExport.CompileSource(source).IsSuccess);
    }

    private static string Fixture(string kind, string name) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/{kind}/BrepBench/{name}.firmament"));

    private static TriangleMeshTopologyReport AssertWatertight(BrepBody body)
    {
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
        { ChordTolerance = 0.002d, AngularToleranceRadians = double.Pi / 90d, MaximumSegments = 1024 });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight && topology.IsOutwardOriented, topology.ToString());
        return topology;
    }
}
