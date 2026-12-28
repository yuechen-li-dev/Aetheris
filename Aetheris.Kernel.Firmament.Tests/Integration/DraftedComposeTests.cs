using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

/// <summary>
/// <c>draft:</c> on a Compose: every operation's walls are exact drafted planes and right cones. Material narrows
/// upward from where it starts, a Pocket opens toward the pull, a hollow's cavity follows its exterior at
/// t / cos(draft), and anything that would need a curved meeting line, an overhang or a wall that changes shape
/// within a slab is refused.
/// </summary>
[Trait("Suite", "Profile")]
public sealed class DraftedComposeTests
{
    private static string Fixture(string name) => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "Canonical", "Mold", name + ".firmament"));

    /// <summary>The part of a fixture before its Mold block.</summary>
    private static string Part(string name)
    {
        var text = File.ReadAllText(Fixture(name));
        return text[..text.IndexOf("\nMold ", StringComparison.Ordinal)];
    }

    private static FirmamentStepExportResult Build(string source, string? sourceDirectory = null)
    {
        var built = FirmamentBuildAndExport.CompileSource(source, sourceDirectory);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        return built.Value;
    }

    private static double RoundedRect(double width, double depth, double radius, double erosion)
        => (width - 2 * erosion) * (depth - 2 * erosion) - (4 - double.Pi) * (radius - erosion) * (radius - erosion);

    private static double Simpson(Func<double, double> f, double a, double b, int n = 64)
    {
        var h = (b - a) / n; var sum = f(a) + f(b);
        for (var k = 1; k < n; k++) sum += (k % 2 == 1 ? 4 : 2) * f(a + k * h);
        return sum * h / 3;
    }

    /// <summary>Each non-horizontal face's draft: a plane's tilt from the axis, a cone's semi-angle.</summary>
    private static IReadOnlyList<(SurfaceGeometryKind Kind, double DraftDegrees)> SideDrafts(FirmamentStepExportResult result, bool allowTorus = false)
    {
        var body = result.RuntimeBody!;
        var drafts = new List<(SurfaceGeometryKind, double)>();
        foreach (var face in body.Topology.Faces)
        {
            Assert.True(body.TryGetFaceSurfaceGeometry(face.Id, out var surface) && surface is not null);
            if (surface.Plane is { } plane)
            {
                var z = double.Abs(plane.Normal.ToVector().Z);
                if (z < 1 - 1e-12) drafts.Add((surface.Kind, double.Asin(z) * 180 / double.Pi));
            }
            else if (surface.Cone is { } cone) drafts.Add((surface.Kind, cone.SemiAngleRadians * 180 / double.Pi));
            else if (surface.Cylinder is not null) drafts.Add((surface.Kind, 0d));
            else if (allowTorus && surface.Torus is not null) continue;
            else Assert.Fail($"unexpected side surface {surface.Kind}");
        }
        return drafts;
    }

    private static void AssertReimports(FirmamentStepExportResult result, double volume, double relative)
    {
        var imported = Step242Importer.ImportBody(result.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
        Assert.DoesNotContain(imported.Diagnostics, d => d.Message.StartsWith("step-orientation-source-mismatch", StringComparison.Ordinal));
        var mass = BrepMassProperties.Evaluate(imported.Value);
        Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent && mass.SignedVolume > 0);
        Assert.True(double.Abs(mass.SignedVolume - volume) <= relative * volume, $"{mass.SignedVolume} vs {volume}");
    }

    /// <summary>The same solid at the STL export setting: about a million triangles and 40 s.</summary>
    [Fact]
    [Trait("Category", "Release")]
    public void Ctc05Stack_ClosesAtTheStlExportSetting()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "fixtures", "Regression", "Decompile", "ctc-05-turned-stack.firmament");
        var body = Step242Importer.ImportBody(Build(File.ReadAllText(path), Path.GetDirectoryName(path)).StepText).Value;
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass));
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
        {
            ChordTolerance = 0.002,
            AngularToleranceRadians = double.Pi / 90,
            MaximumSegments = 1024
        });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var mesh, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(mesh, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight && topology.IsConsistentlyOriented && topology.IsOutwardOriented, topology.ToString());
        Assert.InRange(double.Abs(topology.SignedVolume - mass.SignedVolume) / mass.SignedVolume, 0, 1e-3);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void Ctc05Stack_RoundTripsTheMachinedAndFilletedStack()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "fixtures", "Regression", "Decompile", "ctc-05-turned-stack.firmament");
        var source = File.ReadAllText(path);
        string[] lowerFinishes = ["BridgeFootRound", "HubFootRound", "BridgeHubRound"];
        var sharp = Build(string.Join('\n', source.Split('\n').Where(line => !lowerFinishes.Any(name =>
            line.Contains($"EdgeFinish<Fillet> {name} ", StringComparison.Ordinal)))), Path.GetDirectoryName(path));
        var result = Build(source, Path.GetDirectoryName(path));
        var drafts = SideDrafts(sharp, allowTorus: true);
        var cones = drafts.Where(draft => draft.Kind == SurfaceGeometryKind.Cone).ToArray();
        Assert.Equal(12, cones.Count(draft => double.Abs(draft.DraftDegrees - 45d) < 1e-9));
        Assert.Equal(10, cones.Count(draft => double.Abs(draft.DraftDegrees - 59d) < 1e-9));
        Assert.Equal(3, drafts.Count(draft => draft.Kind == SurfaceGeometryKind.Plane && double.Abs(draft.DraftDegrees - 12.5d) < 1e-9));

        // Evaluate the nominal section integrals in inches and convert the volume to mm³.
        var flangeArea = 2 * (10.375 * double.Sqrt(121 - 10.375 * 10.375) + 121 * double.Asin(10.375 / 11));
        var bridgeAreaOutsideHub = 20.75 * 5.5
            - 2 * (2.75 * double.Sqrt(36 - 2.75 * 2.75) + 36 * double.Asin(2.75 / 6));
        var shoulder = double.Sqrt(64 - 2.75 * 2.75);
        var flatEnd = double.Sqrt(64 - 7.9 * 7.9);
        double RoofSection(double y) => (20.75 - 2 * double.Sqrt(36 - y * y)) * (double.Min(7.9, double.Sqrt(64 - y * y)) - shoulder);
        var bridgeVolume = bridgeAreaOutsideHub * (shoulder - 6.75)
            + 2 * (Simpson(RoofSection, 0, flatEnd, 256) + Simpson(RoofSection, flatEnd, 2.75, 256));
        var hubVolume = double.Pi * 36 * 3.75 + FrustumVolume(6, 5.75, 0.25);
        var boreVolume = double.Pi * 25 * 3.625 + FrustumVolume(5.375, 5, 0.375);
        var boltVolume = 10 * double.Pi * 0.5 * (0.375 * 0.375 + 0.75 * 0.75);
        var lean = 12.5 * double.Pi / 180;
        var averageFront = -3.33 + 3 * double.Tan(lean);
        var curvedMiddleArea = 2.5 * double.Sqrt(25 - 2.5 * 2.5) + 25 * double.Asin(2.5 / 5) + 5 * (-2 - averageFront);
        var wingArea = 4 / double.Cos(lean);
        var blockVolume = 6 * (curvedMiddleArea + wingArea);
        var shaftVolume = double.Pi * 1.25 * 1.25 * 7.75 + FrustumVolume(1.25, 1, 0.25);
        var pocketVolume = 2 * 0.35 * (1.5 * (10.375 - 8) + double.Pi * 0.75 * 0.75 / 2);
        var drillRadius = 0.15625;
        var drillVolume = 4 * double.Pi * drillRadius * drillRadius * (1.2 + drillRadius / double.Tan(59 * double.Pi / 180) / 3);
        const double wingDrillRadius = 0.21095;
        const double wingDrillDepth = 1.2;
        var wingDrillTip = wingDrillRadius / double.Tan(59 * double.Pi / 180);
        var wingDrillVolume = 6 * double.Pi * wingDrillRadius * wingDrillRadius * (wingDrillDepth + wingDrillTip / 3);
        const double shaftFillet = 0.25;
        const double majorRadius = 1.5;
        var shaftFilletVolume = double.Pi * (shaftFillet * (majorRadius * majorRadius - 1.25 * 1.25)
            - majorRadius * double.Pi * shaftFillet * shaftFillet / 2 + 2 * shaftFillet * shaftFillet * shaftFillet / 3);
        // Integrating the STEP outline's original straight and circular edges gives these two pocket areas.
        const double markVolume = (297.4133195588498 + 148.13786902483076) * 2.032;
        var expectedVolume = (flangeArea + bridgeVolume + hubVolume - boreVolume - boltVolume + blockVolume + shaftVolume
            + shaftFilletVolume - pocketVolume - drillVolume - wingDrillVolume + FootVolume())
            * double.Pow(25.4, 3) - markVolume;

        var imported = Step242Importer.ImportBody(result.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
        Assert.DoesNotContain(imported.Diagnostics, d => d.Message.StartsWith("step-orientation-source-mismatch", StringComparison.Ordinal));
        var body = imported.Value;
        foreach (var name in lowerFinishes)
            Assert.Contains(result.MaterializedFeatures!, feature => feature.Kind == "EdgeFinish" && feature.Name == name);
        Assert.Contains(result.MaterializedFeatures!, feature => feature.Kind == "MakerMark" && feature.Name == "NistLogo");
        var engravingFloors = body.Topology.Faces.Where(face => body.TryGetFaceSurfaceGeometry(face.Id, out var surface)
            && surface?.Plane is { } plane && double.Abs(plane.Origin.X - 61.468) < 1e-8 && plane.Normal.ToVector().X > 1d - 1e-9).ToArray();
        Assert.Equal(2, engravingFloors.Length);
        var shaftTorii = body.Topology.Faces.Select(face => body.TryGetFaceSurfaceGeometry(face.Id, out var surface) ? surface?.Torus : null)
            .OfType<TorusSurface>().Where(torus => double.Abs(torus.MajorRadius - 38.1) < 1e-8).ToArray();
        Assert.Equal(4, shaftTorii.Length);
        Assert.All(shaftTorii, torus =>
        {
            Assert.Equal(38.1, torus.MajorRadius, 8);
            Assert.Equal(6.35, torus.MinorRadius, 8);
            Assert.Equal(285.75, torus.Center.Z, 8);
        });
        var rearFillet = Assert.Single(body.Geometry.Surfaces.Select(entry => entry.Value.Torus).OfType<TorusSurface>(),
            torus => double.Abs(torus.MajorRadius - 133.35) < 1e-8);
        Assert.Equal(6.35, rearFillet.MinorRadius, 8);
        Assert.Equal(133.35, rearFillet.Center.Z, 8);
        Assert.Equal(-50.8, rearFillet.Center.Y, 8);
        var footStrips = body.Geometry.Surfaces.Select(entry => entry.Value.Cylinder).OfType<CylinderSurface>()
            .Where(cylinder => double.Abs(cylinder.Radius - 6.35) < 1e-8).ToArray();
        Assert.Equal(15, footStrips.Length);
        Assert.Equal(7, footStrips.Count(strip => double.Abs(strip.Origin.Z - 133.35) < 1e-8));
        Assert.Equal(8, footStrips.Count(strip => double.Abs(strip.Origin.Z - 31.75) < 1e-8));
        var corners = body.Geometry.Surfaces.Select(entry => entry.Value.Sphere).OfType<SphereSurface>().ToArray();
        Assert.Equal(4, corners.Length);
        Assert.All(corners, corner => Assert.Equal(6.35, corner.Radius, 8));
        var shoulders = body.Geometry.Surfaces.Select(s => s.Value.Cylinder).OfType<CylinderSurface>()
            .Where(s => double.Abs(s.Radius - 203.2) < 1e-8).ToArray();
        Assert.Equal(4, shoulders.Length);
        Assert.All(shoulders, s => Assert.Equal(1d, double.Abs(s.Axis.ToVector().X), 8));
        Assert.Contains(body.Geometry.Surfaces.Select(item => item.Value.Cylinder).OfType<CylinderSurface>(),
            cylinder => double.Abs(cylinder.Origin.Y + 50.8d) < 1e-8 && double.Abs(cylinder.Radius - 127d) < 1e-8);
        var trimEdges = body.Topology.Edges.Where(edge => body.TryGetEdgeCurveGeometry(edge.Id, out var curve) && curve?.BSpline3 is not null);
        var canalPatches = body.Topology.Faces.Where(face => body.TryGetFaceSurfaceGeometry(face.Id, out var surface)
            && surface?.BSplineSurfaceWithKnots is not null).ToArray();
        Assert.Equal(4, canalPatches.Length);
        Assert.All(canalPatches, patch =>
        {
            Assert.True(body.TryGetFaceSurfaceGeometry(patch.Id, out var support));
            Assert.Null(support!.BSplineSurfaceWithKnots!.Weights);
            Assert.Equal(5, body.Topology.GetLoop(Assert.Single(patch.LoopIds)).CoedgeIds.Count);
        });
        foreach (var edge in trimEdges)
        {
            Assert.Equal(2, body.Topology.Coedges.Count(use => use.EdgeId == edge.Id));
        }
        var floors = body.Topology.Faces.Where(face => body.TryGetFaceSurfaceGeometry(face.Id, out var surface)
            && surface?.Plane is { } plane && double.Abs(plane.Origin.Z - 45.72) < 1e-8 && double.Abs(plane.Normal.ToVector().Z) > 0.999999).ToArray();
        Assert.Equal(2, floors.Length);
        Assert.All(floors, face => Assert.Equal(3, face.LoopIds.Count));
        var drilledX = body.Geometry.Surfaces.Select(item => item.Value.Cylinder).OfType<CylinderSurface>()
            .Where(cylinder => double.Abs(cylinder.Radius - 3.96875) < 1e-8).Select(cylinder => double.Round(cylinder.Origin.X, 6)).Order().ToArray();
        Assert.Equal(new[] { -234.95, -203.2, 203.2, 234.95 }, drilledX);
        var wingShafts = body.Geometry.Surfaces.Select(item => item.Value.Cylinder).OfType<CylinderSurface>()
            .Where(cylinder => double.Abs(cylinder.Radius - wingDrillRadius * 25.4) < 1e-8).ToArray();
        var wingTips = body.Geometry.Surfaces.Select(item => item.Value.Cone).OfType<ConeSurface>()
            .Where(cone => double.Abs(cone.Axis.ToVector().X) > 0.999999).ToArray();
        Assert.Equal(6, wingShafts.Length);
        Assert.Equal(6, wingTips.Length);
        foreach (var side in new[] { -1d, 1d })
        foreach (var (y, z) in new[] { (-48.710972582, 171.45), (-40.968286489, 206.375), (-33.225600396, 241.3) })
        {
            var center = new Point3D(side * 88.9, y, z);
            Assert.Contains(wingShafts, shaft => (shaft.Origin - center).Length < 1e-8 && shaft.Axis.ToVector().X == -side);
            var tip = new Point3D(side * (3.5 - wingDrillDepth - wingDrillTip) * 25.4, y, z);
            Assert.Contains(wingTips, cone => (cone.Apex - tip).Length < 1e-8 && cone.Axis.ToVector().X == side);
        }
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass));
        Assert.Equal(1, mass.Topology.ConnectedShellCount);
        var sharpBody = Step242Importer.ImportBody(sharp.StepText);
        Assert.True(sharpBody.IsSuccess);
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(sharpBody.Value, out var sharpMass));
        Assert.InRange(double.Abs(expectedVolume - sharpMass.SignedVolume), 0, 0.02);
        const double referenceVolume = 12694903.136909517;
        Assert.InRange(double.Abs(referenceVolume - mass.SignedVolume) / referenceVolume, 0, 4e-6);
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var mesh, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(mesh, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight && topology.IsOutwardOriented, topology.ToString());
        Assert.InRange(double.Abs(topology.SignedVolume - mass.SignedVolume) / mass.SignedVolume, 0, 1e-3);

        double FootVolume()
        {
            const double footRadius = 0.25;
            var sin = double.Sin(lean);
            var frontTangent = double.Acos(sin);
            var backTangent = double.Acos(-sin);
            return Simpson(SectionDelta, 0, frontTangent, 256)
                + Simpson(SectionDelta, frontTangent, double.Pi / 2, 256)
                + Simpson(SectionDelta, double.Pi / 2, backTangent, 256);

            double SectionDelta(double angle)
            {
                var z = footRadius * (1 - double.Cos(angle));
                var q = footRadius * double.Sin(angle);
                var front = -3.33 + z * double.Tan(lean);
                var back = front + 2 / double.Cos(lean);
                var offset = angle < double.Pi / 2 ? footRadius - q : 0;
                var roundedFront = angle < frontTangent ? -3.33 - footRadius * (1 - sin) / double.Cos(lean) + q : front;
                var roundedBack = angle < backTangent ? -3.33 + (2 + footRadius * (1 + sin)) / double.Cos(lean) - q : back;
                return (Section(roundedFront, roundedBack, offset) - Section(front, back, 0)) * q;
            }

            static double Section(double front, double back, double offset)
            {
                var halfSpan = 2.5 + offset;
                var rear = 5 + offset;
                return 2 * (back - front) + 2 * halfSpan * (-2 - front)
                    + halfSpan * double.Sqrt(rear * rear - halfSpan * halfSpan) + rear * rear * double.Asin(halfSpan / rear);
            }
        }

        static double FrustumVolume(double r1, double r2, double height)
            => double.Pi * height * (r1 * r1 + r1 * r2 + r2 * r2) / 3;
    }

    [Fact]
    public void MakerMarkRejectsChangedAsset()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "fixtures", "Regression", "Decompile", "ctc-05-turned-stack.firmament");
        var built = FirmamentBuildAndExport.CompileSource(File.ReadAllText(path), resources: new Dictionary<string, string>
        {
            ["ctc-05-nist-mark.svg"] = "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"
        });
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, diagnostic => diagnostic.Message.Contains("SVG digest does not match", StringComparison.Ordinal));
    }

    [Fact]
    public void TransverseBlindDrillRefusesBreakoutThroughALeaningWall()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "fixtures", "Regression", "Decompile", "ctc-05-turned-stack.firmament");
        var source = File.ReadAllText(path).Replace("+ wingDepth / 2", "+ wingDepth / 2 + 22mm", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, diagnostic => diagnostic.Message.Contains("moving-wall-bounds-overlap-corridor", StringComparison.Ordinal));
    }

    [Fact]
    public void ComposeRoofPocketRefusesAFloorBelowTheShoulder()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "fixtures", "Regression", "Decompile", "ctc-05-turned-stack.firmament");
        var built = FirmamentBuildAndExport.CompileSource(File.ReadAllText(path).Replace("depth: 8.89mm", "depth: 12.7mm", StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains("compose-roof-pocket-unsupported", StringComparison.Ordinal));
    }

    [Fact]
    public void ComposeRoofRefusesAnAxialProfile()
    {
        var built = FirmamentBuildAndExport.CompileSource("""
            Model T {
              units: mm
              Profile outline = Rect2 { center: [0mm, 0mm]; size: [10mm, 10mm] }
              Compose body {
                Base stock { profile: outline; from: 0mm; to: 10mm }
                Add bridge { profile: outline; from: 10mm; to: 20mm; roof: outline }
              }
            }
            """);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains("compose-roof-invalid", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1, "", "compose-top-profile-invalid")]
    [InlineData(0, "Add overlap { profile: foot; from: 15mm; to: 18mm }", "compose-top-profile-overlap")]
    public void ComposeTopProfileRefusesUnsupportedMotionOrOverlap(int shiftX, string extra, string code)
    {
        var built = FirmamentBuildAndExport.CompileSource($$"""
            Model T {
              units: mm
              Profile stock = Rect2 { center: [0mm, 0mm]; size: [30mm, 30mm] }
              Profile foot = Rect2 { center: [0mm, 0mm]; size: [10mm, 10mm] }
              Profile head = Rect2 { center: [{{shiftX}}mm, 4mm]; size: [10mm, 10mm] }
              Compose body {
                Base plate { profile: stock; from: 0mm; to: 10mm }
                Add leaning { profile: foot; topProfile: head; from: 10mm; to: 20mm }
                {{extra}}
              }
            }
            """);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains(code, StringComparison.Ordinal));
    }

    [Fact]
    public void BaseBossAndPocket_DraftToExactPlanesAndCones()
    {
        var result = Build(Part("drafted-compose-block"));
        var drafts = SideDrafts(result);
        Assert.Equal(32, drafts.Count);
        Assert.Equal(16, drafts.Count(d => d.Kind == SurfaceGeometryKind.Cone));
        Assert.All(drafts, d => Assert.Equal(2d, d.DraftDegrees, 9));
        // The Base erodes from 0, the Boss from its seat at 12, the Pocket from its mouth at 12 downward.
        var t = double.Tan(2 * double.Pi / 180);
        var volume = Simpson(z => RoundedRect(80, 50, 6, z * t), 0, 12)
            - Simpson(z => RoundedRect(24, 18, 3, (12 - z) * t), 6, 12)
            + Simpson(z => RoundedRect(20, 20, 4, (z - 12) * t), 12, 20);
        AssertReimports(result, volume, 1e-4);
    }

    [Fact]
    public void OverlappingStraightBosses_MeetAlongTheLineOfTheirPlanes()
    {
        var result = Build("""
            Model T {
              units: mm
              Profile outline = Rect2 { center: [0mm, 0mm]; size: [80mm, 50mm] }
              Profile a = Rect2 { center: [-5mm, 0mm]; size: [20mm, 20mm] }
              Profile b = Rect2 { center: [8mm, 6mm]; size: [20mm, 20mm] }
              Compose body {
                draft: 1deg
                Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock }
                Boss p { on: stock.Top; profile: a; height: 8mm }
                Boss q { on: stock.Top; profile: b; height: 8mm }
              }
            }
            """);
        Assert.All(SideDrafts(result), d => Assert.Equal(1d, d.DraftDegrees, 9));
        var t = double.Tan(double.Pi / 180);
        // Two squares of side s offset by (13, 6) overlap in (s − 13)(s − 6); each erodes by e = z·tan 1°.
        double Union(double e) { var s = 20 - 2 * e; return 2 * s * s - (s - 13) * (s - 6); }
        var volume = Simpson(z => (80 - 2 * z * t) * (50 - 2 * z * t), 0, 10) + Simpson(z => Union(z * t), 0, 8);
        AssertReimports(result, volume, 1e-9);
    }

    [Fact]
    public void AnUndraftedBossAndADraftedThroughPocket_KeepTheirOwnAngles()
    {
        var result = Build("""
            Model T {
              units: mm
              Profile outline = Rect2 { center: [0mm, 0mm]; size: [80mm, 50mm] }
              Profile a = Circle2 { center: [0mm, 0mm]; radius: 8mm }
              Profile w = Rect2 { center: [25mm, 0mm]; size: [10mm, 20mm] }
              Compose body {
                draft: 3deg
                Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock }
                Boss p { on: Top; profile: a; height: 8mm; draft: 0deg }
                Pocket through { on: Top; profile: w; end: ThroughAll }
              }
            }
            """);
        var drafts = SideDrafts(result);
        Assert.Contains(drafts, d => d.Kind == SurfaceGeometryKind.Cylinder);
        Assert.All(drafts.Where(d => d.Kind != SurfaceGeometryKind.Cylinder), d => Assert.Equal(3d, d.DraftDegrees, 9));
        var t = double.Tan(3 * double.Pi / 180);
        // The through window is 10 × 20 at the top and narrows by 2·(10 − z)·tan 3° toward the bottom.
        var volume = Simpson(z => (80 - 2 * z * t) * (50 - 2 * z * t) - (10 - 2 * (10 - z) * t) * (20 - 2 * (10 - z) * t), 0, 10)
            + double.Pi * 64 * 8;
        AssertReimports(result, volume, 1e-3);
    }

    [Theory]
    [InlineData(1.5, "Bottom")]
    [InlineData(-1.5, "Top")]
    public void HollowWalls_AreParallelAndExactlyTheWallApart(double draft, string opening)
    {
        var result = Build($$"""
            Model Shell {
              units: mm
              Profile outline = RoundedRect2 { center: [0mm, 0mm]; size: [80mm, 50mm]; radius: 6mm }
              Compose<Hollow> body {
                wallThickness: 2mm
                openings: [{{opening}}]
                draft: {{draft}}deg
                Base stock { profile: outline; from: 0mm; to: 20mm; role: Stock }
              }
            }
            """);
        var body = result.RuntimeBody!;
        var planes = new List<(Vector3D Normal, double Offset)>();
        var cones = new List<double>();
        foreach (var face in body.Topology.Faces)
        {
            Assert.True(body.TryGetFaceSurfaceGeometry(face.Id, out var surface) && surface is not null);
            if (surface.Plane is { } plane && double.Abs(plane.Normal.ToVector().Z) < 1 - 1e-12)
            {
                var n = plane.Normal.ToVector();
                planes.Add((n, n.Dot(new Vector3D(plane.Origin.X, plane.Origin.Y, plane.Origin.Z))));
            }
            if (surface.Cone is { } cone) cones.Add(cone.SemiAngleRadians);
        }
        // The outer walls are split where the cavity ends; the inner walls are not.
        Assert.Equal(12, planes.Count);
        // Each outer plane has an inner plane with the same (or opposite) normal, 2 mm away along it.
        foreach (var (normal, offset) in planes)
            Assert.Contains(planes, other => (other.Normal - normal).Length < 1e-12 && double.Abs(double.Abs(other.Offset - offset) - 2) < 1e-9
                || (other.Normal + normal).Length < 1e-12 && double.Abs(double.Abs(other.Offset + offset) - 2) < 1e-9);
        Assert.Equal(12, cones.Count);
        Assert.All(cones, c => Assert.Equal(1.5 * double.Pi / 180, c, 12));
        var a = draft * double.Pi / 180; var t = double.Tan(a); var inset = 2 / double.Cos(a);
        var (low, high) = opening == "Bottom" ? (0d, 18d) : (2d, 20d);
        var volume = Simpson(z => RoundedRect(80, 50, 6, z * t), 0, 20) - Simpson(z => RoundedRect(80, 50, 6, inset + z * t), low, high);
        AssertReimports(result, volume, 1e-4);
    }

    [Theory]
    [InlineData("Profile a = Rect2 { center: [0mm, 0mm]; size: [20mm, 20mm] }", "Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock }\n Hole<Countersink> h { on: +Z; center: [0mm, 0mm]; diameter: 6mm; countersinkDiameter: 12mm; countersinkAngle: 90deg; end: ThroughAll }", "compose-draft-unsupported")]
    [InlineData("Profile a = Circle2 { center: [-5mm, 0mm]; radius: 8mm }\n Profile b = Circle2 { center: [6mm, 0mm]; radius: 8mm }", "Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock }\n Boss p { on: stock.Top; profile: a; height: 8mm }\n Boss q { on: stock.Top; profile: b; height: 8mm }", "compose-draft-curved-junction")]
    [InlineData("Profile w = Rect2 { center: [0mm, 0mm]; size: [79.5mm, 20mm] }", "Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock }\n Pocket deep { on: Top; profile: w; depth: 8mm }", "compose-draft-walls-cross")]
    [InlineData("Profile a = Rect2 { center: [0mm, 0mm]; size: [20mm, 20mm] }", "Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock }\n Boss p { on: Top; profile: a; height: 8mm }\n Boss q { on: p.Top; profile: a; height: 4mm }", "compose-draft-overhang")]
    [InlineData("Profile a = Rect2 { center: [0mm, 0mm]; size: [20mm, 20mm] }", "Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock; draft: 50deg }", "draft-angle-invalid")]
    public void DraftsWithoutAnExactWall_AreRefused(string profiles, string operations, string code)
    {
        var built = FirmamentBuildAndExport.CompileSource($"Model T {{\n units: mm\n Profile outline = Rect2 {{ center: [0mm, 0mm]; size: [80mm, 50mm] }}\n {profiles}\n Compose body {{\n draft: 3deg\n {operations}\n }}\n}}");
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains(code, StringComparison.Ordinal));
    }

    [Fact]
    public void ADraftedHollowExtrude_IsTheDraftedHollowCompose()
    {
        var extruded = Build("""
            Model T {
              units: mm
              Profile outline = RoundedRect2 { center: [0mm, 0mm]; size: [80mm, 50mm]; radius: 6mm }
              Extrude<Hollow> body { profile: outline; from: 0mm; to: 20mm; draft: 1.5deg; wallThickness: 2mm; openings: [Bottom] }
            }
            """);
        Assert.All(SideDrafts(extruded), d => Assert.Equal(1.5, d.DraftDegrees, 9));
        var a = 1.5 * double.Pi / 180; var t = double.Tan(a); var inset = 2 / double.Cos(a);
        AssertReimports(extruded, Simpson(z => RoundedRect(80, 50, 6, z * t), 0, 20) - Simpson(z => RoundedRect(80, 50, 6, inset + z * t), 0, 18), 1e-4);
    }

    [Fact]
    public void ChamfersOnDraftedWalls_AreRefused()
    {
        var built = FirmamentBuildAndExport.CompileSource(DraftedBoss("EdgeFinish<Chamfer> c { target: outline.Outer; on: Top; distance: 1mm }"));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains("compose-draft-unsupported", StringComparison.Ordinal));
    }

    /// <summary>Strips on walls that lean end square to nothing; two of them meet along an ellipse in the plane between.</summary>
    [Theory]
    [InlineData("EdgeFinish<Fillet> f { where: p meets stock; radius: 3mm }", 42810.3137)]
    [InlineData("EdgeFinish<Fillet> f { target: ConvexEdges; radius: 1mm }", 42518.8877)]
    [InlineData("EdgeFinish<Fillet> f { where: p meets stock; radius: 1mm } EdgeFinish<Fillet> g { on: p.Top; target: Boundary; radius: 1mm }", 42660.1885)]
    public void FilletsOnDraftedWalls_Build(string finishes, double volume)
    {
        var body = Step242Importer.ImportBody(Build(DraftedBoss(finishes)).StepText).Value;
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var exact));
        Assert.InRange(exact.AbsoluteVolume, volume - 0.001, volume + 0.001);
    }

    private static string DraftedBoss(string finishes) => $$"""
            Model T {
              units: mm
              Profile outline = Rect2 { center: [0mm, 0mm]; size: [80mm, 50mm] }
              Profile a = Rect2 { center: [0mm, 0mm]; size: [20mm, 20mm] }
              Compose body {
                draft: 2deg
                Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock }
                Boss p { on: Top; profile: a; height: 8mm }
              }
              Modify body { {{finishes}} }
            }
            """;

    [Fact]
    public void HolesCounterboresAndSlots_AreDraftedFromTheirMouths()
    {
        var result = Build("""
            Model Holes {
              units: mm
              Profile outline = RoundedRect2 { center: [0mm, 0mm]; size: [80mm, 50mm]; radius: 6mm }
              Compose body {
                draft: 1deg
                Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock }
                Hole<Shaft> h1 { on: +Z; center: [-25mm, 0mm]; diameter: 6mm; end: ThroughAll }
                Hole<Counterbore> h2 { on: +Z; center: [0mm, 0mm]; diameter: 5mm; counterboreDiameter: 10mm; counterboreDepth: 4mm; end: ThroughAll }
                Slot<Capsule> s { center: [25mm, 0mm]; direction: [0, 1]; length: 20mm; width: 6mm; extent: ThroughAll }
              }
            }
            """);
        Assert.All(SideDrafts(result), d => Assert.Equal(1d, d.DraftDegrees, 9));
        var t = double.Tan(double.Pi / 180);
        double Disk(double r) => double.Pi * r * r;
        // Each removal is its size at its mouth: the shaft at 10, the bore at 10, its shaft at the bore's floor (6),
        // the slot at 10; eroding a capsule keeps its straight length.
        double Area(double z)
        {
            var e = (10 - z) * t;
            var counterbore = z >= 6 ? Disk(5 - e) : Disk(2.5 - (6 - z) * t);
            return RoundedRect(80, 50, 6, z * t) - Disk(3 - e) - counterbore - ((6 - 2 * e) * 14 + Disk(3 - e));
        }
        AssertReimports(result, Simpson(Area, 0, 6) + Simpson(Area, 6, 10), 1e-4);
    }

    [Fact]
    public void AHollowHousingWithABossAndAPocket_KeepsEveryWallParallel()
    {
        var result = Build(Part("drafted-housing"));
        var a = 1.5 * double.Pi / 180; var t = double.Tan(a); var i = 2 / double.Cos(a);
        Assert.All(SideDrafts(result), d => Assert.Equal(1.5, d.DraftDegrees, 9));
        // The exterior, less the Base's cavity (with the pocket's liner left solid under it) and the boss's cavity.
        var exterior = Simpson(z => RoundedRect(100, 60, 8, z * t), 0, 25) + Simpson(z => RoundedRect(24, 24, 4, (z - 25) * t), 25, 31)
            - Simpson(z => RoundedRect(30, 20, 4, (25 - z) * t), 20, 25);
        var cavity = Simpson(z => RoundedRect(100, 60, 8, i + z * t), 0, 23) - Simpson(z => RoundedRect(30, 20, 4, -i + (25 - z) * t), 18, 23)
            + Simpson(z => RoundedRect(24, 24, 4, i + (z - 25) * t), 23, 29);
        AssertReimports(result, exterior - cavity, 1e-4);
    }

    [Theory]
    [InlineData("Pocket p { on: Top; profile: well; depth: 9mm }", "hollow-pocket-too-deep")]
    [InlineData("Pocket p { on: Top; profile: edge; depth: 3mm }", "hollow-feature-too-close")]
    [InlineData("Boss b { on: Top; profile: well; height: 5mm }\n Pocket p { on: Top; profile: edge; depth: 3mm }", "hollow-feature-too-close")]
    public void HollowFeaturesWithoutAnEvenWall_AreRefused(string feature, string code)
    {
        var built = FirmamentBuildAndExport.CompileSource($$"""
            Model T {
              units: mm
              Profile outline = Rect2 { center: [0mm, 0mm]; size: [80mm, 50mm] }
              Profile well = Rect2 { center: [0mm, 0mm]; size: [20mm, 20mm] }
              Profile edge = Rect2 { center: [28mm, 0mm]; size: [20mm, 20mm] }
              Compose<Hollow> body {
                wallThickness: 2mm
                openings: [Bottom]
                draft: 1deg
                Base stock { profile: outline; from: 0mm; to: 10mm; role: Stock }
                {{feature}}
              }
            }
            """);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains(code, StringComparison.Ordinal));
    }

    [Fact]
    public void ASharpCornerOnAnArc_HasNoStraightDraftedEdge()
    {
        // A D: a line closed by a semicircle, meeting it at two sharp corners.
        LineArcProfileCurve2D[] curves = [new LineArcLineSegment2D((0, -10), (0, 10)), new LineArcCircularArc2D((0, 0), 10, double.Pi / 2, double.Pi)];
        Assert.False(ProfileDraftOffset.TryOffset([new LineArcProfileLoop2D(curves, false)], 0.1, out _, out var error));
        Assert.StartsWith("draft-offset-corner-curved", error);
    }
}
