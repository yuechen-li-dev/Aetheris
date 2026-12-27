using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class BoundaryComposeTests
{
    [Theory]
    [InlineData("3", 2, false, 212.581102893)]
    [InlineData("3.9999", 2, false, 240.852609342)]
    [InlineData("4.5", 1, true, 251.720111369)]
    [InlineData("0", 2, false, 127.758101246)]
    public void ClippingTheSameHollowBallResolvesTheOpeningBeforeMeshing(
        string cut, int rimCount, bool sealedCavity, double expectedVolume)
    {
        var source = Source("spherical-shell").Replace("cut: 3mm", $"cut: {cut}mm", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        Assert.Equal(sealedCavity, built.Value.StepText.Contains("BREP_WITH_VOIDS(", StringComparison.Ordinal));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Bodies);
        Assert.Equal(sealedCavity ? 2 : 1, body.Topology.Shells.Count());
        var disk = Assert.Single(body.Topology.Faces, f => body.GetFaceSurface(f.Id).Plane is not null);
        Assert.Equal(rimCount, body.GetLoopIds(disk.Id).Count);
        Assert.Equal(2, body.Topology.Faces.Count(f => body.GetFaceSurface(f.Id).Sphere is not null));
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
            { ChordTolerance = 0.002, AngularToleranceRadians = Math.PI / 90, MaximumSegments = 1024 });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.Equal(!sealedCavity, report.IsConnected);
        Assert.InRange(report.SignedVolume, expectedVolume * 0.999, expectedVolume * 1.001);
    }

    [Theory]
    [InlineData("sphere-lens", 2, 108.90854532444617)]
    [InlineData("spheres-union", 2, 938.2890058721515)]
    [InlineData("sphere-pocket", 7, 3738.2006122008506)]
    [InlineData("spherical-pocket-shortcut", 7, 3738.2006122008506)]
    [InlineData("ice-cream-cone", 2, 4800d * Math.PI)]
    public void SharedRimBuildsOneOrientedStepSolid(string fixture, int faceCount, double expectedVolume)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(fixture));
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<BrepBody>(built.Value.RuntimeBody);
        Assert.Equal(faceCount, body.Topology.Faces.Count());
        var edge = Assert.Single(body.Topology.Edges, edge =>
            body.TryGetEdgeCurveGeometry(edge.Id, out var curve) && curve?.Circle3 is not null);
        var rimUses = body.Topology.Coedges.Where(use => use.EdgeId == edge.Id).ToArray();
        Assert.Equal(2, rimUses.Length);
        Assert.Single(rimUses, use => use.IsReversed);
        Assert.All(rimUses, use => Assert.True(body.Bindings.TryGetPcurveBinding(use.Id, out _)));
        Assert.Equal(faceCount, built.Value.RuntimeCorrespondence!.Descendants.Count(item => item.Face is not null));

        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Bodies);
        Assert.Single(imported.Value.Topology.Shells);
        var measured = BrepMassProperties.Evaluate(imported.Value);
        Assert.True(measured.IsEnclosed && measured.IsOrientationConsistent, string.Join(" | ", measured.Diagnostics));
        // The repo verifier uses a coarse mesh on spherical trims. This bound
        // catches a wrong retained region or cavity orientation.
        Assert.InRange(measured.SignedVolume, expectedVolume * 0.985, expectedVolume * 1.015);
    }

    [Theory]
    [InlineData("sphere-lens", "6mm, 0mm, 0mm", "10mm, 0mm, 0mm", "intersection-invalid")]
    [InlineData("sphere-lens", "Inside(Layout.A)", "Outside(Layout.A)", "sphere-faces-invalid")]
    [InlineData("sphere-pocket", "5mm }", "10mm }", "pocket-breakout")]
    [InlineData("sphere-pocket", "orientation: Reverse", "", "pocket-faces-invalid")]
    [InlineData("spherical-pocket-shortcut", "depth: 5mm", "depth: 0mm", "pocket-dimensions")]
    [InlineData("spherical-pocket-shortcut", "depth: 5mm", "depth: 10mm", "pocket-dimensions")]
    [InlineData("spherical-pocket-shortcut", "at: [0mm, 0mm]", "at: [6mm, 0mm]", "pocket-breakout")]
    [InlineData("spherical-pocket-shortcut", "Stock.Top", "Stock.Bottom", "pocket-support")]
    [InlineData("hemisphere", "orientation: Reverse", "", "cap-faces-invalid")]
    [InlineData("spherical-shell", "cut: 3mm", "cut: 4mm", "spherical-void-tangent")]
    [InlineData("offset-hole-sphere", "5mm, 0mm, 0mm", "7mm, 0mm, 0mm", "bore-support-unsupported")]
    [InlineData("napkin-ring", "radius: 3mm", "radius: 3mm; from: -4.5mm; to: 4.5mm", "bore-support-unsupported")]
    [InlineData("steinmetz-common", "axis: YAxis; radius: 5mm", "axis: YAxis; radius: 4mm", "crossed-support-unsupported")]
    [InlineData("tangent-tee-union", "0mm, 0mm, 2mm", "0mm, 0mm, 1.999mm", "crossed-support-unsupported")]
    [InlineData("tangent-tee-union", "Layout.Main, Layout.Branch", "Layout.Main, Layout.Main", "region-invalid")]
    [InlineData("tangent-tee-union", "Layout.Main, Layout.Branch", "Layout.Main, Layout.Branch.Wall", "region-support-unsupported")]
    [InlineData("ice-cream-cone", "from: -25mm", "from: -24mm", "sphere-cone-tangency-unsupported")]
    [InlineData("ice-cream-cone", "center: [0mm, 0mm, 0mm]", "center: [1mm, 0mm, 0mm]", "sphere-cone-tangency-unsupported")]
    [InlineData("ice-cream-cone", "AnyOf", "AllOf", "region-support-unsupported")]
    [InlineData("ball-in-band", "Cylinder Band { axis: Vertical; radius: 5mm", "Cylinder Band { axis: Vertical; radius: 4.99mm", "sphere-cylinder-band-unsupported")]
    [InlineData("grazing-cylinders", "9.99mm", "10mm", "crossed-support-unsupported")]
    [InlineData("grazing-cylinders", "9.99mm", "10.01mm", "crossed-support-unsupported")]
    [InlineData("torus-in-drum", "radius: 13mm", "radius: 12.99mm", "torus-cylinder-band-unsupported")]
    [InlineData("torus-through-a-square-slab", "max: [13mm", "max: [12.99mm", "torus-box-band-unsupported")]
    [InlineData("cylinder-inscribed-through-a-cube", "radius: 5mm", "radius: 5.01mm", "inscribed-cylinder-unsupported")]
    [InlineData("half-balls-overlapping", "Plane Meridian { origin: [0mm", "Plane Meridian { origin: [1mm", "half-region-planes-unsupported")]
    [InlineData("paraboloid-tip-a-ten-thousandth-high", "normal: [0, 0, -1]", "normal: [0, 0, 1]", "paraboloid-plane-unsupported")]
    [InlineData("paraboloid-tip-on-face", "max: [10mm", "max: [8mm", "paraboloid-box-unsupported")]
    [InlineData("ball-in-a-paraboloid-cup", "focalLength: 2.5mm", "focalLength: 2.4mm", "paraboloid-ball-unsupported")]
    [InlineData("midsphere-common", "7.0710678118654755mm", "7.07mm", "cube-midsphere-unsupported")]
    [InlineData("knife-edge-dish", "Layout.Stock, Layout.Dish", "Layout.Dish, Layout.Stock", "region-support-unsupported")]
    [InlineData("knife-edge-dish", "center: [0mm, 0mm, 10mm]", "center: [0mm, 0mm, 9mm]", "sphere-cylinder-dish-unsupported")]
    [InlineData("round-cornered-pipe", "axis: inletAxis; radius: pipeRadius", "axis: inletAxis; radius: 2mm", "rounded-corner-guides-invalid")]
    [InlineData("round-cornered-pipe", "direction: [0, 1, 0]", "direction: [1, 0, 0]", "rounded-corner-angle-invalid")]
    [InlineData("round-cornered-pipe", "to: runLength", "to: 2mm", "rounded-corner-ends-too-close")]
    [InlineData("coil-united-with-a-leaning-rod", "to: 15mm", "to: 14mm", "screw-rod-contact-unsupported")]
    public void InvalidBoundaryRequestsReturnDiagnostics(string fixture, string from, string to, string diagnostic)
    {
        var source = Source(fixture);
        Assert.Contains(from, source, StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source.Replace(from, to, StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.StartsWith("firmament-compose-boundary-" + diagnostic, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(2d, 13d)]
    [InlineData(7d, 8d)]
    public void PocketDepthLocatesTheSphereInTheStockFrame(double depth, double centerZ)
    {
        var source = Source("spherical-pocket-shortcut")
            .Replace("at: [0mm, 0mm]", "at: [2mm, -1mm]", StringComparison.Ordinal)
            .Replace("depth: 5mm", FormattableString.Invariant($"depth: {depth}mm"), StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<BrepBody>(built.Value.RuntimeBody);
        var face = Assert.Single(body.Topology.Faces, face => body.GetFaceSurface(face.Id).Sphere is not null);
        var sphere = body.GetFaceSurface(face.Id).Sphere!.Value;
        Assert.Equal((2d, -1d, centerZ), (sphere.Center.X, sphere.Center.Y, sphere.Center.Z));
        Assert.Equal(5d, sphere.Radius);
        Assert.Contains(built.Value.RuntimeCorrespondence!.Descendants, item => item.StableId == "Seat.Bowl" && item.Face == face.Id);
    }

    [Theory]
    [InlineData("hemisphere", 2, 1, CurveGeometryKind.Circle3, 261.79938779914943)]
    [InlineData("napkin-ring", 4, 4, CurveGeometryKind.Circle3, 268.082573106329)]
    [InlineData("offset-hole-sphere", 8, 8, CurveGeometryKind.BSpline3, 29240.844399008805)]
    [InlineData("steinmetz-common", 4, 4, CurveGeometryKind.Ellipse3, 666.6666666666666)]
    [InlineData("steinmetz-union", 12, 4, CurveGeometryKind.Ellipse3, 4045.722313718023)]
    public void IntersectionBranchesAreSharedAndReimportAsAnOrientedSolid(string fixture, int faceCount,
        int trimCount, CurveGeometryKind trimKind, double expectedVolume)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(fixture));
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<BrepBody>(built.Value.RuntimeBody);
        Assert.Equal(faceCount, body.Topology.Faces.Count());
        var trims = built.Value.RuntimeCorrespondence!.Descendants.Where(item => item.Edge is not null).ToArray();
        Assert.Equal(trimCount, trims.Length);
        foreach (var trim in trims)
        {
            Assert.True(body.TryGetEdgeCurveGeometry(trim.Edge!.Value, out var curve));
            Assert.Equal(trimKind, curve!.Kind);
            var uses = body.Topology.Coedges.Where(use => use.EdgeId == trim.Edge.Value).ToArray();
            Assert.Equal(2, uses.Length);
            Assert.Single(uses, use => use.IsReversed);
            Assert.All(uses, use => Assert.True(body.Bindings.TryGetPcurveBinding(use.Id, out _)));
        }
        if (trimKind == CurveGeometryKind.Ellipse3)
        {
            var sharedVertices = trims.Select(item => body.Topology.GetEdge(item.Edge!.Value))
                .SelectMany(edge => new[] { edge.StartVertexId, edge.EndVertexId }).Distinct();
            Assert.Equal(2, sharedVertices.Count());
        }

        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Bodies);
        var measured = BrepMassProperties.Evaluate(imported.Value);
        Assert.True(measured.IsEnclosed && measured.IsOrientationConsistent, string.Join(" | ", measured.Diagnostics));
        // This verifier integrates the tessellation. The independent STEP
        // grader integrates the actual trimmed analytic faces.
        Assert.InRange(measured.SignedVolume, expectedVolume * 0.985, expectedVolume * 1.015);
    }

    [Fact]
    public void NapkinRingUsesSharedSphericalBandSamplesAtStlTolerance()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source("napkin-ring"));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var policy = new SurfaceMeshPolicy(0.002d, double.Pi / 90d, 8, 1024);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(imported.Value, policy, out var document, out var failure), failure);
        Assert.Equal(2, document.Patches.Count(patch => patch.ChartId == "SphericalBand"));
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.True(report.IsWatertight && report.IsOutwardOriented);
        var exactVolume = 512d * double.Pi / 6d;
        Assert.InRange(double.Abs(report.SignedVolume - exactVolume) / exactVolume, 0d, 0.001d);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void PolyhedralSitesCut62ExactSphericalPocketsAndReimportAsOneSolid()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(GolfBallSource());
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var pattern = Assert.Single(built.Value.Patterns!);
        Assert.Equal("Layout.Sites", pattern.Source);
        Assert.Equal(62, pattern.GeneratedInstances.Distinct().Count());
        Assert.Equal(12, pattern.GeneratedInstances.Count(id => id.StartsWith("Dimples.Vertex", StringComparison.Ordinal)));
        Assert.Equal(30, pattern.GeneratedInstances.Count(id => id.StartsWith("Dimples.Edge", StringComparison.Ordinal)));
        Assert.Equal(20, pattern.GeneratedInstances.Count(id => id.StartsWith("Dimples.Face", StringComparison.Ordinal)));
        Assert.Equal(62, built.Value.MaterializedFeatures.Count(receipt => receipt is { Host: "Ball", Kind: "Pocket" }));

        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var body = imported.Value;
        Assert.Single(body.Topology.Bodies);
        Assert.Single(body.Topology.Shells);
        var spheres = body.Topology.Faces.Select(face => body.GetFaceSurface(face.Id).Sphere!.Value).ToArray();
        Assert.Equal(124, spheres.Length);
        Assert.Equal(62, spheres.Count(sphere => sphere.Center == Point3D.Origin && sphere.Radius == 10d));
        var cutters = spheres.Where(sphere => sphere.Radius == 1.2d).ToArray();
        Assert.Equal(62, cutters.Select(sphere => sphere.Center).Distinct().Count());
        Assert.All(cutters, sphere => Assert.Equal(10.6d, (sphere.Center - Point3D.Origin).Length, 10));

        var rims = body.Topology.Edges.Where(edge => body.TryGetEdgeCurveGeometry(edge.Id, out var curve)
            && curve?.Circle3 is { Radius: < 1.2d }).Select(edge => edge.Id).ToHashSet();
        Assert.Equal(62, rims.Count);
        foreach (var uses in body.Topology.Coedges.Where(use => rims.Contains(use.EdgeId)).ToLookup(use => use.EdgeId))
        {
            Assert.Equal(2, uses.Count());
            Assert.Single(uses, use => use.IsReversed);
        }

        var policy = new SurfaceMeshPolicy(0.002d, double.Pi / 90d, 8, 1024);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.True(report.IsWatertight && report.IsOutwardOriented);
        const double exactVolume = 4124.028109767963d;
        Assert.InRange(double.Abs(report.SignedVolume - exactVolume) / exactVolume, 0d, 0.001d);
    }

    [Fact]
    public void SphericalPocketsThatCrossNeighboringCellsAreRefused()
    {
        var source = GolfBallSource().Replace("radius: 1.2mm", "radius: 2.3mm", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, diagnostic =>
            diagnostic.Message.StartsWith("firmament-compose-boundary-dimple-clearance", StringComparison.Ordinal));
    }

    private static string GolfBallSource() => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/Boolean/BrepBench/golf-ball.firmament"));

    [Theory]
    [InlineData("chain-of-three-balls", 6, 859.7791094624408d)]
    [InlineData("chain-of-three-balls-halved", 4, 429.8895547312204d)]
    [InlineData("ring-of-balls", 24, 1320.5635370580605d)]
    [InlineData("reuleaux-tetrahedron", 4, 422.1577331158267d)]
    [InlineData("diamond-plug-square-bore", 18, 15.5d)]
    [InlineData("plate-cross-drilled-through-its-holes", 12, 343.84232830881122d)]
    [InlineData("cross-drilled-cube", 174, 19755.260919448436d)]
    [InlineData("skew-cylinders-united", 8, 8611.242298419767d)]
    [InlineData("countersink-undercutting-a-counterbore", 9, 1029862.2429340893d)]
    [InlineData("elbow-tighter-than-its-tube", 10, 136053.4394407064d)]
    public void BooleanBoundaryFixturesReimportAndMeshAtStlTolerance(string fixture, int faceCount, double exactVolume)
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Boolean/BrepBench/{fixture}.firmament");
        var built = FirmamentBuildAndExport.CompileForMeasurement(File.ReadAllText(path));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(item => item.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(item => item.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Equal(faceCount, body.Topology.Faces.Count());
        var policy = new SurfaceMeshPolicy(0.002d, double.Pi / 90d, 8, 1024);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.True(report.IsWatertight && report.IsOutwardOriented);
        Assert.InRange(double.Abs(report.SignedVolume - exactVolume) / exactVolume, 0d, 0.001d);
    }

    [Theory]
    [InlineData("tangent-tee-common", 4, false)]
    [InlineData("tangent-tee-union", 12, false)]
    [InlineData("tangent-tee-union", 12, true)]
    public void RegionDerivesTangentTeeWithOneSharedCrown(string fixture, int faceCount, bool swapGuides)
    {
        var source = Source(fixture);
        if (swapGuides)
            source = source.Replace("Layout.Main, Layout.Branch", "Layout.Branch, Layout.Main", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<BrepBody>(built.Value.RuntimeBody);
        Assert.Equal(faceCount, body.Topology.Faces.Count());
        var crown = Assert.Single(body.Topology.Vertices, vertex =>
            body.TryGetVertexPoint(vertex.Id, out var point) && point == new Point3D(0, 0, 5));
        var trims = built.Value.RuntimeCorrespondence!.Descendants.Where(item => item.Edge is not null).ToArray();
        Assert.Equal(8, trims.Length);
        Assert.Equal(4, trims.Count(trim => body.Topology.GetEdge(trim.Edge!.Value).StartVertexId == crown.Id));
        foreach (var trim in trims)
        {
            var uses = body.Topology.Coedges.Where(use => use.EdgeId == trim.Edge!.Value).ToArray();
            Assert.Equal(2, uses.Length);
            Assert.Single(uses, use => use.IsReversed);
            Assert.All(uses, use => Assert.True(body.Bindings.TryGetPcurveBinding(use.Id, out _)));
        }

        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Bodies);
        Assert.Single(imported.Value.Topology.Shells);
        Assert.Equal(faceCount, imported.Value.Topology.Faces.Count());
        var meshPolicy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(imported.Value, meshPolicy, out _, out var meshFailure), meshFailure);
    }

    [Theory]
    [InlineData("sphere-lens", "AllOf", "Rim", 2)]
    [InlineData("spheres-union", "AnyOf", "Rim", 2)]
    [InlineData("steinmetz-common", "AllOf", "Crossing", 4)]
    [InlineData("steinmetz-union", "AnyOf", "Crossing", 12)]
    public void RegionUsesTheExistingPairPlanners(string fixture, string region, string trim, int faceCount)
    {
        var source = Source(fixture);
        var trimStart = source.LastIndexOf('\n', source.IndexOf(trim + " { intersection", StringComparison.Ordinal));
        var selection = source[..trimStart] + "\n  }\n\n  Compose Body { region: "
            + region + "(Layout.A, Layout.B) }\n}\n";
        var built = FirmamentBuildAndExport.CompileForMeasurement(selection);
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        Assert.Equal(faceCount, Assert.IsType<BrepBody>(built.Value.RuntimeBody).Topology.Faces.Count());
    }

    [Fact]
    public void TangentSphereConeAnyOfUsesTheGuideAxisWithEitherOperandOrder()
    {
        var source = Source("ice-cream-cone")
            .Replace("[0mm, 0mm, 0mm]", "[7mm, -4mm, 3mm]", StringComparison.Ordinal)
            .Replace("[0, 0, 1]", "[3, 0, 4]", StringComparison.Ordinal);
        var forward = FirmamentBuildAndExport.CompileForMeasurement(source);
        var reverse = FirmamentBuildAndExport.CompileForMeasurement(
            source.Replace("Layout.Scoop, Layout.Taper", "Layout.Taper, Layout.Scoop", StringComparison.Ordinal));
        Assert.True(forward.IsSuccess, string.Join(" | ", forward.Diagnostics.Select(d => d.Message)));
        Assert.True(reverse.IsSuccess, string.Join(" | ", reverse.Diagnostics.Select(d => d.Message)));
        Assert.Equal(forward.Value.StepText, reverse.Value.StepText);
        Assert.DoesNotContain("=PCURVE(", forward.Value.StepText, StringComparison.Ordinal);

        var body = Assert.IsType<BrepBody>(forward.Value.RuntimeBody);
        var supports = body.Topology.Faces.Select(face =>
        {
            Assert.True(body.TryGetFaceSurfaceGeometry(face.Id, out var support));
            return support!;
        }).ToArray();
        var cone = Assert.Single(supports, support => support.Cone is not null).Cone!.Value;
        var sphere = Assert.Single(supports, support => support.Sphere is not null).Sphere!.Value;
        var rim = Assert.Single(body.Topology.Edges.Select(edge =>
        {
            Assert.True(body.TryGetEdgeCurveGeometry(edge.Id, out var curve));
            return curve!;
        }), curve => curve.Circle3 is not null).Circle3!.Value;
        Assert.Equal(12d, rim.Radius);
        Assert.InRange((rim.Center - new Point3D(1.6d, -4d, -4.2d)).Length, 0d, 1e-12);
        var sphereNormal = (rim.Evaluate(0d) - sphere.Center) / sphere.Radius;
        Assert.InRange((cone.Normal(0d).ToVector() - sphereNormal).Length, 0d, 1e-12);
    }

    [Theory]
    [InlineData("ball-in-band", 5, 4, 4, SurfaceGeometryKind.Sphere, CurveGeometryKind.Circle3)]
    [InlineData("grazing-cylinders", 2, 4, 4, SurfaceGeometryKind.Cylinder, CurveGeometryKind.BSpline3)]
    [InlineData("equal-cylinders-crossing-a-hair-apart", 2, 12, 12, SurfaceGeometryKind.Cylinder, CurveGeometryKind.BSpline3)]
    [InlineData("knife-edge-dish", 3, 2, 2, SurfaceGeometryKind.Sphere, CurveGeometryKind.Circle3)]
    [InlineData("midsphere-common", 14, 24, 12, SurfaceGeometryKind.Sphere, CurveGeometryKind.Circle3)]
    [InlineData("torus-in-drum", 7, 6, 6, SurfaceGeometryKind.Torus, CurveGeometryKind.Circle3)]
    public void RegionRetainsOneClosedShellWithSharedTrims(string fixture, int faceCount, int edgeCount, int vertexCount,
        SurfaceGeometryKind supportKind, CurveGeometryKind trimKind)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(fixture));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<BrepBody>(built.Value.RuntimeBody);
        Assert.Contains(body.Topology.Faces,
            face => body.TryGetFaceSurfaceGeometry(face.Id, out var support) && support?.Kind == supportKind);
        Assert.Equal(vertexCount, body.Topology.Vertices.Count());
        Assert.Equal(edgeCount, body.Topology.Edges.Count());
        Assert.All(body.Topology.Edges, edge =>
        {
            Assert.True(body.TryGetEdgeCurveGeometry(edge.Id, out var curve));
            Assert.Equal(trimKind, curve!.Kind);
            var uses = body.Topology.Coedges.Where(use => use.EdgeId == edge.Id).ToArray();
            Assert.Equal(2, uses.Length);
            Assert.Single(uses, use => use.IsReversed);
            Assert.All(uses, use => Assert.True(body.Bindings.TryGetPcurveBinding(use.Id, out _)));
        });

        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Bodies);
        Assert.Single(imported.Value.Topology.Shells);
        Assert.Equal(faceCount, imported.Value.Topology.Faces.Count());
    }

    [Fact]
    public void TorusThroughSlabRetainsWholeSidesAndFourCircularJunctions()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source("torus-through-a-square-slab"));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Equal(10, body.Topology.Faces.Count());
        Assert.Equal(4, body.Topology.Edges.Count(edge => body.TryGetEdgeCurveGeometry(edge.Id, out var curve)
            && curve?.Kind == CurveGeometryKind.Circle3));
        var sideFaces = body.Topology.Faces.Where(face => body.GetFaceSurface(face.Id).Plane is { Normal.Z: 0d });
        Assert.Equal(4, sideFaces.Count());
        Assert.All(sideFaces, face => Assert.Equal(4, body.Topology.GetLoop(Assert.Single(face.LoopIds)).CoedgeIds.Count));
    }

    [Theory]
    [InlineData("cylinder-inscribed-through-a-cube", 16, 2, 0)]
    [InlineData("crossed-cylinders-a-hair-deep-united", 8, 4, 4)]
    public void ExteriorCompositionRoundTripsWithAnalyticCylinders(string fixture, int faceCount, int cylinders, int splineTrims)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(fixture));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Equal(faceCount, body.Topology.Faces.Count());
        Assert.Equal(cylinders, body.Topology.Faces.Count(face => body.GetFaceSurface(face.Id).Cylinder is not null));
        Assert.Equal(splineTrims, body.Topology.Edges.Count(edge => body.TryGetEdgeCurveGeometry(edge.Id, out var curve)
            && curve?.Kind == CurveGeometryKind.BSpline3));
    }

    [Theory]
    [InlineData("half-balls-overlapping", SurfaceGeometryKind.Sphere, 1, 2)]
    [InlineData("half-tori-overlapping", SurfaceGeometryKind.Torus, 3, 3)]
    public void CoincidentHalfRegionsTraceTheSharedSupportOnce(string fixture, SurfaceGeometryKind support, int curvedFaces, int caps)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(fixture));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Equal(curvedFaces, body.Topology.Faces.Count(face => body.GetFaceSurface(face.Id).Kind == support));
        Assert.Equal(caps, body.Topology.Faces.Count(face => body.GetFaceSurface(face.Id).Plane is not null));
    }

    [Theory]
    [InlineData("paraboloid-tip-a-ten-thousandth-high", 2, 1, 2d, 0.0001d)]
    [InlineData("paraboloid-tip-on-face", 8, 2, 2d, 12.5d)]
    [InlineData("ball-in-a-paraboloid-cup", 3, 1, 2.5d, 5d)]
    public void ParaboloidRegionsRoundTripAnExactQuadricWithCircularTrims(string fixture,
        int faces, int wallLoops, double focalLength, double height)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(fixture));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        Assert.DoesNotContain("=POLYLINE(", built.Value.StepText, StringComparison.Ordinal);
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Bodies);
        Assert.Single(body.Topology.Shells);
        Assert.Equal(faces, body.Topology.Faces.Count());
        var face = Assert.Single(body.Topology.Faces, face => body.GetFaceSurface(face.Id).BSplineSurfaceWithKnots is not null);
        var patch = body.GetFaceSurface(face.Id).BSplineSurfaceWithKnots!;
        Assert.Equal("QUADRIC_SURF", patch.SurfaceForm);
        Assert.Equal((2, 2, false), (patch.DegreeU, patch.DegreeV, patch.IsRational));
        Assert.Equal(wallLoops, face.LoopIds.Count);
        var r = double.Sqrt(4d * focalLength * height);
        Assert.InRange((patch.Evaluate(0d, 0d) - Point3D.Origin).Length, 0d, 1e-11d);
        Assert.InRange((patch.Evaluate(0.3d * r, 0.4d * r) - new Point3D(0.3d * r, 0.4d * r, height / 4d)).Length, 0d, 1e-11d);
        foreach (var loop in face.LoopIds)
        {
            var coedge = body.Topology.GetCoedge(Assert.Single(body.Topology.GetLoop(loop).CoedgeIds));
            Assert.True(body.TryGetEdgeCurveGeometry(coedge.EdgeId, out var curve));
            Assert.Equal(CurveGeometryKind.Circle3, curve!.Kind);
            Assert.Equal(2, body.Topology.Coedges.Count(use => use.EdgeId == coedge.EdgeId));
        }
        var evidence = BrepPcurveValidator.Validate(body, requireEveryCoedge: true);
        Assert.True(evidence.IsValid, string.Join(" | ", evidence.Diagnostics));
        Assert.InRange(evidence.MaximumReconstructionDeviation, 0d, 1e-10d);
    }

    [Fact]
    public void PlaneClipsAParaboloidInItsOwnAxisFrame()
    {
        var vertex = new Point3D(3d, -4d, 5d);
        var source = Source("paraboloid-tip-a-ten-thousandth-high")
            .Replace("[0mm, 0mm, 0mm]", "[3mm, -4mm, 5mm]", StringComparison.Ordinal)
            .Replace("[0, 0, 1]", "[3, 4, 0]", StringComparison.Ordinal)
            .Replace("[0mm, 0mm, 0.0001mm]", "[6mm, 0mm, 5mm]", StringComparison.Ordinal)
            .Replace("[0, 0, -1]", "[-3, -4, 0]", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<BrepBody>(built.Value.RuntimeBody);
        var patch = Assert.Single(body.Topology.Faces.Select(face => body.GetFaceSurface(face.Id).BSplineSurfaceWithKnots), patch => patch is not null)!;
        var edge = Assert.Single(body.Topology.Edges);
        Assert.True(body.TryGetEdgeCurveGeometry(edge.Id, out var curve));
        var rim = curve!.Circle3!.Value;
        Assert.InRange((patch.Evaluate(0d, 0d) - vertex).Length, 0d, 1e-12d);
        Assert.InRange((rim.Center - new Point3D(6d, 0d, 5d)).Length, 0d, 1e-12d);
        Assert.InRange(double.Abs(rim.Radius - double.Sqrt(40d)), 0d, 1e-12d);
        Assert.True(BrepPcurveValidator.Validate(body, requireEveryCoedge: true).IsValid);
    }

    [Theory]
    [InlineData("ball-in-a-paraboloid-cup", 654.49846949787359)]
    [InlineData("paraboloid-tip-a-ten-thousandth-high", 1.2566370614359173e-7)]
    [InlineData("paraboloid-tip-on-face", 4706.8583470577035)]
    [InlineData("crossed-cylinders-a-hair-deep-united", 2797.5882580214504)]
    [InlineData("cylinder-inscribed-through-a-cube", 1785.3981633974483)]
    [InlineData("equal-cylinders-crossing-a-hair-apart", 228.66666348883531)]
    [InlineData("half-balls-overlapping", 392.69908169872415)]
    [InlineData("half-tori-overlapping", 1332.3965941470634)]
    [InlineData("torus-through-a-square-slab", 2388.7516674059127)]
    [InlineData("viviani-common", 1205.5062135043065)]
    [InlineData("viviani-union", 4868.23958343596)]
    public void TangentRegionsTessellateTheirReimportedStepAsOneClosedMesh(string fixture, double volume)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(fixture));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(imported.Value, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrValidator.TryValidate(document, out failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.Equal(0, report.NonManifoldVertexCount);
        Assert.InRange(report.SignedVolume / volume, 0.965d, 1.035d);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void CoilAndRodShareBothJunctionsThroughStepAndStl()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source("coil-united-with-a-leaning-rod"));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        var junctions = body.Topology.Faces.Where(face => face.LoopIds.Count == 2).ToArray();
        Assert.Equal(4, junctions.Length);
        var shared = junctions.SelectMany(face => face.LoopIds
            .Where(loop => body.Bindings.TryGetFaceBoundaryRoleBinding(loop, out var binding) && binding.Role == FaceBoundaryRole.Inner)
            .SelectMany(loop => body.GetCoedgeIds(loop)).Select(id => body.Topology.GetCoedge(id)))
            .GroupBy(coedge => coedge.EdgeId).ToArray();
        Assert.Equal(8, shared.Length);
        Assert.All(shared, group => { Assert.Equal(2, group.Count()); Assert.Single(group, use => use.IsReversed); });
        // Rims sampled for this chord turn more than 3 degrees between samples, so the faces beside them ask for more.
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
            { ChordTolerance = 0.02d, AngularToleranceRadians = Math.PI / 60d, MaximumSegments = 1024 }), out var coarse, out var stalled), stalled);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(coarse, out _, out var coarseReport) && coarseReport.IsWatertight);
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
            { ChordTolerance = 0.002d, AngularToleranceRadians = Math.PI / 90d, MaximumSegments = 1024 });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.True(report.IsWatertight);
        Assert.InRange(report.SignedVolume, 255.0d, 255.5d);
    }

    [Theory]
    [InlineData("0, 1, 0", 1.4142135623730951)]
    [InlineData("0.5, 0, 0.8660254037844386", 1.1547005383792517)]
    public void RoundedCornerSharesTheInsideEllipseAndTwoGreatSemicircles(string outletDirection, double axisRatio)
    {
        var source = Source("round-cornered-pipe").Replace("0, 1, 0", outletDirection, StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Equal(7, body.Topology.Faces.Count());
        var sphere = Assert.Single(body.Topology.Faces, face => body.GetFaceSurface(face.Id).Sphere.HasValue);
        Assert.Equal(2, body.GetCoedgeIds(Assert.Single(sphere.LoopIds)).Count);
        var ellipseEdge = Assert.Single(body.Topology.Edges, edge =>
            body.TryGetEdgeCurveGeometry(edge.Id, out var curve) && curve?.Ellipse3 is not null);
        Assert.True(body.TryGetEdgeCurveGeometry(ellipseEdge.Id, out var ellipseCurve));
        Assert.Equal(3d * axisRatio, ellipseCurve!.Ellipse3!.Value.MajorRadius, 10);
        Assert.Equal(3d, ellipseCurve.Ellipse3.Value.MinorRadius, 10);
        var uses = body.Topology.Coedges.Where(use => use.EdgeId == ellipseEdge.Id).ToArray();
        Assert.Equal(2, uses.Length);
        Assert.Single(uses, use => use.IsReversed);
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.True(report.IsWatertight);
    }

    [Theory]
    [InlineData("viviani-common", 4, false)]
    [InlineData("viviani-union", 8, false)]
    [InlineData("viviani-cut", 4, true)]
    [InlineData("cone-hollowed-to-a-thousandth-wall", 3, true)]
    [InlineData("small-cone-widened-a-hundredth-cut", 3, true)]
    [InlineData("villarceau-half-torus", 6, true)]
    public void TangentBoundariesRoundTripWithTheirAuthoredVertexTopology(string fixture, int faceCount, bool pinched)
    {
        var source = Source(fixture);
        if (pinched)
        {
            var safe = FirmamentBuildAndExport.CompileForMeasurement(source.Replace("; unsafe: Pinched", "", StringComparison.Ordinal));
            Assert.False(safe.IsSuccess);
            Assert.Contains(safe.Diagnostics, diagnostic => diagnostic.Message.StartsWith("firmament-compose-boundary-pinched-opt-in-required", StringComparison.Ordinal));
        }
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        Assert.Equal(pinched, built.Value.StepText.Contains("Aetheris benchmark only: explicitly pinched boundary", StringComparison.Ordinal));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Bodies);
        Assert.Single(imported.Value.Topology.Shells);
        Assert.Equal(faceCount, imported.Value.Topology.Faces.Count());
        Assert.Equal(pinched ? 1 : 0, TopologyGraphValidator.CountPinchedVertices(imported.Value.Topology));
    }

    [Fact]
    public void LargeVillarceauKeepsItsLiftToleranceAndSinglePinch()
    {
        var source = Source("villarceau-half-torus")
            .Replace("5mm", "50000mm", StringComparison.Ordinal)
            .Replace("3mm", "30000mm", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        Assert.Equal(6, imported.Value.Topology.Faces.Count());
        Assert.Equal(1, TopologyGraphValidator.CountPinchedVertices(imported.Value.Topology));
        var policy = new SurfaceMeshPolicy(0.002, double.Pi / 90, 8, 1024, SurfaceMeshDownstreamIntent.Manufacturing);
        Assert.False(SurfaceMeshIrTessellator.TryBuild(imported.Value, policy, out _, out var failure));
        Assert.Contains("pinched", failure);
        var evidence = BrepPcurveValidator.Validate(imported.Value, 1e-5, samples: 4099);
        Assert.True(evidence.IsValid, string.Join(" | ", evidence.Diagnostics));
        Assert.True(evidence.PcurveCount > 0);
        Assert.InRange(evidence.MaximumReconstructionDeviation, 0d, 1e-5);
    }

    private static string Source(string name) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Canonical/BoundaryCompose/{name}.firmament"));
}
