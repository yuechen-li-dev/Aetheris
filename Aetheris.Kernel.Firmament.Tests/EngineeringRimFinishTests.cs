using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "EdgeFinish")]
public sealed class EngineeringRimFinishTests
{
    [Fact]
    [Trait("Category", "Slow")]
    public void Ctc04PocketsDrilledRailsAndWedgesSurviveStepReimportAndMeshing()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Decompile/ctc-04.firmament");
        var built = Build(source);
        var imported = Step242Importer.ImportBody(built.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Bodies);
        Assert.Single(body.Topology.Shells);

        var surfaces = body.Topology.Faces.Select(face => body.GetFaceSurface(face.Id)).ToArray();
        var spheres = surfaces.Select(s => s.Sphere).OfType<SphereSurface>().ToArray();
        Assert.Equal(22, spheres.Length);
        Assert.Equal(10, spheres.Count(sphere => Math.Abs(sphere.Center.Z - 19.189) < 1e-8));
        Assert.All(spheres, sphere => Assert.Equal(5, sphere.Radius, 8));
        (double X, double Y)[] sidePocketCorners = [(84, 278), (149, 278), (149, 337.1767832143),
            (128.4136804725, 398), (104.5863195275, 398), (84, 337.1767832143)];
        foreach (var hand in new[] { -1, 1 })
        foreach (var (x, y) in sidePocketCorners)
            Assert.Single(spheres, sphere => (sphere.Center - new Point3D(hand * x, y, -18.75)).Length < 1e-8);
        var sideFloors = body.Topology.Faces.Where(face => body.GetFaceSurface(face.Id).Plane is { } plane
            && Math.Abs(plane.Origin.Z + 13.75) < 1e-8 && Math.Abs(plane.Normal.Z) > 1 - 1e-8).ToArray();
        Assert.Equal(2, sideFloors.Length);
        Assert.All(sideFloors, face =>
        {
            var normal = body.GetFaceSurface(face.Id).Plane!.Value.Normal;
            var aligned = body.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface;
            Assert.Equal(-1, aligned ? normal.Z : -normal.Z, 8);
            var loop = Assert.Single(face.LoopIds);
            Assert.Equal(6, body.Topology.GetLoop(loop).CoedgeIds.Count);
        });
        Assert.Contains(new FirmamentFeatureReceipt("Body", "Pocket", "RightSideRecess"), built.MaterializedFeatures);
        Assert.Contains(new FirmamentFeatureReceipt("Body", "Pocket", "LeftSideRecess"), built.MaterializedFeatures);
        Assert.Contains(new FirmamentFeatureReceipt("Body", "EdgeFinish", "RightSideMouth"), built.MaterializedFeatures);
        Assert.Contains(new FirmamentFeatureReceipt("Body", "EdgeFinish", "LeftSideMouth"), built.MaterializedFeatures);
        var mouthCones = surfaces.Select(surface => surface.Cone).OfType<ConeSurface>()
            .Where(cone => Math.Abs(cone.Axis.Z + 1) < 1e-8 && Math.Abs(cone.SemiAngleRadians - Math.PI / 4) < 1e-8).ToArray();
        var mouthArcs = body.Topology.Edges.Select(edge => body.GetEdgeCurve(edge.Id).Circle3).OfType<Circle3Curve>()
            .Where(arc => Math.Abs(arc.Normal.Z) > 1 - 1e-8).ToArray();
        Assert.Equal(12, mouthCones.Length);
        Assert.Equal(12, surfaces.Select(surface => surface.Plane).OfType<PlaneSurface>()
            .Count(plane => Math.Abs(Math.Abs(plane.Normal.Z) - Math.Sqrt(0.5)) < 1e-8));
        foreach (var hand in new[] { -1, 1 })
        foreach (var (x, y) in sidePocketCorners)
        {
            Assert.Single(mouthCones, cone => (cone.Apex - new Point3D(hand * x, y, -30)).Length < 1e-8
                && Math.Abs(cone.SemiAngleRadians - Math.PI / 4) < 1e-8);
            Assert.Single(mouthArcs, arc => (arc.Center - new Point3D(hand * x, y, -40)).Length < 1e-8 && Math.Abs(arc.Radius - 10) < 1e-8);
            Assert.Single(mouthArcs, arc => (arc.Center - new Point3D(hand * x, y, -35)).Length < 1e-8 && Math.Abs(arc.Radius - 5) < 1e-8);
        }
        var tori = surfaces.Select(s => s.Torus).OfType<TorusSurface>().ToArray();
        Assert.Equal(2, tori.Count(torus => Math.Abs(torus.Center.Z - 19.189) < 1e-8
            && Math.Abs(torus.MajorRadius - 10) < 1e-8 && Math.Abs(torus.MinorRadius - 5) < 1e-8));
        Assert.Equal(8, tori.Count(torus => Math.Abs(torus.Center.Z + 35) < 1e-8 && Math.Abs(torus.MinorRadius - 5) < 1e-8));
        foreach (var y in new[] { 309d, 451d, 509d, 651d })
        foreach (var x in new[] { -36d, 36d })
            Assert.Single(tori, torus => (torus.Center - new Point3D(x, y, -44)).Length < 1e-8
                && Math.Abs(torus.MajorRadius - 8) < 1e-8 && Math.Abs(torus.MinorRadius - 4) < 1e-8);
        foreach (var x in new[] { -95d, 95d })
            Assert.Single(tori, torus => (torus.Center - new Point3D(x, 105, -45)).Length < 1e-8
                && Math.Abs(torus.MajorRadius - 35) < 1e-8 && Math.Abs(torus.MinorRadius - 5) < 1e-8);
        foreach (var finish in new[] { "RailRoot", "SecondRailRoot", "RightWedgeRoot", "LeftWedgeRoot", "CenterSlotRoof" })
            Assert.Contains(new FirmamentFeatureReceipt("Body", "EdgeFinish", finish), built.MaterializedFeatures);
        Assert.Contains(tori, torus => (torus.Center - new Point3D(0, 205, -17.375)).Length < 1e-8
            && Math.Abs(torus.MajorRadius - 22.5) < 1e-8 && Math.Abs(torus.MinorRadius - 2.5) < 1e-8);
        var slotRoof = Assert.Single(surfaces.Select(surface => surface.Plane).OfType<PlaneSurface>(),
            plane => Math.Abs(Math.Abs(plane.Normal.Z) - 1) < 1e-8 && Math.Abs(plane.Origin.Z + 14.875) < 1e-8);
        Assert.Equal(-1, slotRoof.Normal.Z, 8);

        Assert.Equal(new[] { "RailChannel", "SecondRailChannel" },
            built.MaterializedFeatures.Where(feature => feature.Kind == "Groove").Select(feature => feature.Name).Order());
        var holeNames = built.MaterializedFeatures.Where(feature => feature.Kind == "Hole").Select(feature => feature.Name).ToArray();
        Assert.Equal(54, holeNames.Length);
        Assert.Equal(new[] { "LeftWedgeCounterbores_Far", "LeftWedgeCounterbores_Near", "LeftWedgePilots_Heel", "LeftWedgePilots_Nose",
                "RailCrossDrill", "RightWedgeCounterbores_Far", "RightWedgeCounterbores_Near", "RightWedgePilots_Heel", "RightWedgePilots_Nose", "SecondRailCrossDrill" },
            holeNames.Where(name => name.Contains("Wedge") || name.EndsWith("CrossDrill", StringComparison.Ordinal)).Order());
        Assert.Equal(30, holeNames.Count(name => name.Contains("Bolts_", StringComparison.Ordinal)));
        Assert.Equal(12, holeNames.Count(name => name.Contains("RailDrills_", StringComparison.Ordinal)));
        Assert.Contains("Dowels_Front", holeNames);
        Assert.Contains("Dowels_Rear", holeNames);

        (double X, double Y)[] boltSites = [(35, 20), (110, 20), (185, 20), (230, 60), (230, 135),
            (230, 210), (230, 285), (230, 360), (207, 435), (169, 500), (155, 560), (155, 635),
            (155, 710), (35, 760), (110, 760)];
        var axialCones = surfaces.Select(surface => surface.Cone).OfType<ConeSurface>()
            .Where(cone => Math.Abs(cone.Axis.Z) > 1 - 1e-8).ToArray();
        foreach (var hand in new[] { -1, 1 })
        foreach (var (x, y) in boltSites)
        {
            Assert.Contains(mouthArcs, arc => (arc.Center - new Point3D(hand * x, y, 30)).Length < 1e-8
                && Math.Abs(arc.Radius - 10) < 1e-8);
            Assert.Contains(mouthArcs, arc => (arc.Center - new Point3D(hand * x, y, 27)).Length < 1e-8
                && Math.Abs(arc.Radius - 7) < 1e-8);
        }
        foreach (var x in new[] { -26.25, 26.25 })
        foreach (var y in new[] { 335d, 380d, 425d, 535d, 580d, 625d })
            CheckBottomDrill(x, y, -90, 3.325, 25);
        CheckBottomDrill(223.588, 25, 0, 6.05, 15);
        CheckBottomDrill(-148.588, 752.095, 0, 6.05, 15);

        var roofs = surfaces.Select(s => s.Cylinder).OfType<CylinderSurface>()
            .Where(cylinder => Math.Abs(cylinder.Axis.Y) > 1 - 1e-8 && Math.Abs(cylinder.Radius - 12.5) < 1e-8)
            .OrderBy(cylinder => cylinder.Origin.Y).ToArray();
        Assert.Collection(roofs, first => CheckRoof(first, 305), second => CheckRoof(second, 505));
        var bores = BrepThroughHoleRevision.Discover(body).Candidates.Where(candidate => candidate.Recognized && Math.Abs(candidate.Axis.X) > 1 - 1e-8)
            .OrderBy(candidate => candidate.Center!.Value.Y).ThenBy(candidate => candidate.Center!.Value.X).ToArray();
        Assert.Collection(bores, bore => CheckBore(bore, -12.5, 402.5), bore => CheckBore(bore, 40, 402.5),
            bore => CheckBore(bore, -12.5, 602.5), bore => CheckBore(bore, 40, 602.5));

        var tilt = 22 * Math.PI / 180;
        var axis = new Vector3D(0, -Math.Sin(tilt), Math.Cos(tilt));
        var tangent = new Vector3D(0, Math.Cos(tilt), Math.Sin(tilt));
        var landing = new Point3D(0, 225, -40);
        var planes = surfaces.Select(surface => surface.Plane).OfType<PlaneSurface>()
            .Where(plane => Parallel(plane.Normal)).ToArray();
        Assert.Equal(2, planes.Count(plane => Math.Abs((plane.Origin - landing).Dot(axis)) < 1e-8));
        Assert.Equal(4, planes.Count(plane => Math.Abs((plane.Origin - landing).Dot(axis) - 20) < 1e-8));
        var noses = body.Topology.Edges.Select(edge => body.GetEdgeCurve(edge.Id).Ellipse3).OfType<Ellipse3Curve>()
            .Where(ellipse => Math.Abs(ellipse.MinorRadius - 30) < 1e-8)
            .OrderBy(ellipse => ellipse.Center.X).ToArray();
        Assert.Collection(noses, nose => CheckNose(nose, -95), nose => CheckNose(nose, 95));
        Assert.Contains(new FirmamentFeatureReceipt("Body", "Add", "RightWedge"), built.MaterializedFeatures);
        Assert.Contains(new FirmamentFeatureReceipt("Body", "Add", "LeftWedge"), built.MaterializedFeatures);
        var landings = body.Topology.Edges.Where(edge => body.GetEdgeCurve(edge.Id).Line3 is not null
            && body.TryGetVertexPoint(edge.StartVertexId, out var start) && body.TryGetVertexPoint(edge.EndVertexId, out var end)
            && Math.Abs(start.Y - 225) < 1e-8 && Math.Abs(end.Y - 225) < 1e-8
            && Math.Abs(start.Z + 40) < 1e-8 && Math.Abs(end.Z + 40) < 1e-8).ToArray();
        Assert.Equal(2, landings.Length);
        Assert.All(landings, edge =>
        {
            Assert.True(body.TryGetVertexPoint(edge.StartVertexId, out var start));
            Assert.True(body.TryGetVertexPoint(edge.EndVertexId, out var end));
            Assert.Equal(70, (end - start).Length, 8);
        });

        var drillCircles = body.Topology.Edges.Select(edge => body.GetEdgeCurve(edge.Id).Circle3).OfType<Circle3Curve>()
            .Where(circle => Parallel(circle.Normal)).ToArray();
        var drillCones = surfaces.Select(surface => surface.Cone).OfType<ConeSurface>().Where(cone => Parallel(cone.Axis)).ToArray();
        Assert.Equal(48, drillCircles.Length);
        Assert.Equal(16, drillCones.Length);
        foreach (var x in new[] { -95d, 95d })
        {
            var nose = new Point3D(x, 105, -40 - 120 * Math.Tan(tilt));
            foreach (var distance in new[] { 0d, 95d })
                CheckDrill(nose + tangent * distance, 5.1, 30, (0, 5.1), (30, 5.1));
            foreach (var distance in new[] { 30d, 65d })
                CheckDrill(nose + tangent * distance, 6, 40, (0, 10), (20, 10), (20, 6), (40, 6));
        }

        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
        {
            ChordTolerance = 0.002,
            AngularToleranceRadians = Math.PI / 90,
            MaximumSegments = 1024
        });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var mesh, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(mesh, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight, topology.ToString());
        Assert.Equal(0, topology.OrientationConflictEdgeCount);
        Assert.True(topology.IsOutwardOriented);

        void CheckBottomDrill(double x, double y, double entry, double radius, double depth)
        {
            Assert.Contains(mouthArcs, arc => (arc.Center - new Point3D(x, y, entry)).Length < 1e-8
                && Math.Abs(arc.Radius - radius) < 1e-8);
            var semiAngle = 59 * Math.PI / 180;
            var apex = new Point3D(x, y, entry + depth + radius / Math.Tan(semiAngle));
            Assert.Contains(axialCones, cone => (cone.Apex - apex).Length < 1e-8
                && Math.Abs(cone.SemiAngleRadians - semiAngle) < 1e-8);
        }

        bool Parallel(Direction3D direction) => Math.Abs(axis.Dot(direction.ToVector())) > 1 - 1e-8;

        void CheckDrill(Point3D mouth, double radius, double depth, params (double Depth, double Radius)[] rings)
        {
            foreach (var ring in rings)
                Assert.Equal(2, drillCircles.Count(circle => (circle.Center - (mouth + axis * ring.Depth)).Length < 1e-8
                    && Math.Abs(circle.Radius - ring.Radius) < 1e-8));
            var halfAngle = 59 * Math.PI / 180;
            var apex = mouth + axis * (depth + radius / Math.Tan(halfAngle));
            Assert.Equal(2, drillCones.Count(cone => (cone.Apex - apex).Length < 1e-8
                && axis.Dot(cone.Axis.ToVector()) < -1 + 1e-8 && Math.Abs(cone.SemiAngleRadians - halfAngle) < 1e-8));
        }

        void CheckNose(Aetheris.Kernel.Core.Geometry.Curves.Ellipse3Curve ellipse, double x)
        {
            Assert.Equal(x, ellipse.Center.X, 8);
            Assert.Equal(105, ellipse.Center.Y, 8);
            Assert.Equal(-40 - 120 * Math.Tan(tilt), ellipse.Center.Z, 8);
            Assert.Equal(30, ellipse.MinorRadius, 8);
            Assert.Equal(30 / Math.Cos(tilt), ellipse.MajorRadius, 8);
        }

        static void CheckRoof(CylinderSurface cylinder, double startY)
        {
            Assert.Equal(startY, cylinder.Origin.Y, 8);
            Assert.Equal(-65, cylinder.Origin.Z, 8);
        }

        static void CheckBore(ThroughHoleCandidate bore, double upperX, double station)
        {
            Assert.Equal(27.5, bore.Depth!.Value, 8);
            Assert.Equal(10, bore.Diameter, 8);
            Assert.Equal(1, Math.Abs(bore.Axis.X), 8);
            Assert.Equal(upperX, bore.Center!.Value.X, 8);
            Assert.Equal(station, bore.Center.Value.Y, 8);
            Assert.Equal(-78, bore.Center.Value.Z, 8);
        }
    }

    [Fact]
    public void Ctc04PocketMouthChamferRefusesATrimThatReachesTheFloorBlend()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Decompile/ctc-04.firmament");
        var result = FirmamentBuildAndExport.CompileSource(source.Replace("sidePocketMouthChamfer: Length = 5mm", "sidePocketMouthChamfer: Length = 22mm", StringComparison.Ordinal));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("face(RightSideRecess.Mouth)", StringComparison.Ordinal)
            && diagnostic.Message.Contains("leave a shared straight wall rail", StringComparison.Ordinal));
    }

    [Fact]
    public void Ctc04InclinedDrillRefusesBreakthroughAndNamesThePatternSite()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Decompile/ctc-04.firmament");
        var built = FirmamentBuildAndExport.CompileSource(source.Replace("ShaftDepth(30mm)", "ShaftDepth(130mm)", StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, diagnostic => diagnostic.Message.Contains("RightWedgePilots.Nose", StringComparison.Ordinal)
            && diagnostic.Message.Contains("clearance may reach face", StringComparison.Ordinal));
    }

    [Fact]
    public void Ctc04CrossDrillRefusesAnOpeningThatReachesTheGrooveRoof()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Decompile/ctc-04.firmament");
        var built = FirmamentBuildAndExport.CompileSource(source.Replace("-78mm", "-67mm", StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, diagnostic => diagnostic.Message.Contains("cross-drill opening reaches a boundary", StringComparison.Ordinal));
    }

    [Fact]
    public void NamedCapFilletRefusesAHiddenComposeFace()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Decompile/ctc-04.firmament");
        var built = FirmamentBuildAndExport.CompileSource(source.Replace("face(InsetPlatform.Bottom)", "face(InsetPlatform.Top)", StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, diagnostic => diagnostic.Message.Contains("exactly one exposed planar cap", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("-Z")] [InlineData("+X")] [InlineData("-X")]
    [InlineData("+Y")] [InlineData("-Y")]
    public void DisplayFilletRollsRespectTheirEllipticalMiterTrims(string face)
    {
        var built = Build($$"""
            Model Block {
                units: mm
                Box Stock { size: [60mm, 40mm, 12mm] }
                Modify Stock { EdgeFinish<Fillet> Rim { face: {{face}}; target: Boundary; radius: 1mm } }
            }
            """);
        foreach (var body in new[] { built.RuntimeBody!, Step242Importer.ImportBody(built.StepText).Value })
        {
            var options = DisplayTessellationOptions.Default with { ChordTolerance = .01 };
            var display = BrepDisplayTessellator.Tessellate(body, options);
            Assert.True(display.IsSuccess, string.Join(';', display.Diagnostics.Select(d => d.Message)));
            Assert.Equal(body.Topology.Faces.Count(), display.Value.FacePatches.Count);
            foreach (var binding in body.Bindings.EdgeBindings.Where(b => body.GetEdgeCurve(b.EdgeId).Ellipse3.HasValue))
            {
                var ellipse = body.GetEdgeCurve(binding.EdgeId).Ellipse3!.Value;
                var trim = binding.TrimInterval!.Value;
                var samples = Assert.Single(display.Value.EdgePolylines, e => e.EdgeId == binding.EdgeId).Points;
                for (var i = 0; i < samples.Count - 1; i++)
                {
                    var exact = ellipse.Evaluate(trim.Start + (trim.End - trim.Start) * (i + .5) / (samples.Count - 1));
                    var chord = samples[i] + (samples[i + 1] - samples[i]) * .5;
                    Assert.InRange((exact - chord).Length, 0, options.ChordTolerance);
                }
            }
            var cap = face == "+X" ? 30 : face == "-X" ? -30 : face == "+Y" ? 20 : face == "-Y" ? -20 : 0;
            var points = display.Value.FacePatches.SelectMany(p => p.Positions)
                .Where(p => Math.Abs((face[1] == 'X' ? p.X : face[1] == 'Y' ? p.Y : p.Z) - cap) < 1e-7).ToArray();
            Assert.NotEmpty(points);
            // A rectangular UV bounding patch incorrectly extends each roll to
            // the sharp stock corner. At the finished cap every axis is inset.
            Assert.All(points, p => {
                if (face[1] != 'X') Assert.InRange(p.X, -29.000001, 29.000001);
                if (face[1] != 'Y') Assert.InRange(p.Y, -19.000001, 19.000001);
                if (face[1] != 'Z') Assert.InRange(p.Z, .999999, 11.000001);
            });
        }
    }

    [Fact]
    public void RealHeliosCodexTaskRetainsItsFourHolesAndRim()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/EdgeFinishRobustness/helios-codex-rounded-plate.firmament");
        var built = Build(source);
        Assert.Equal(4, built.Features!.Count);
        Assert.Equal(new[] { (-14d, -9d), (-14d, 9d), (14d, -9d), (14d, 9d) },
            built.Features.Select(f => (f.LocalU, f.LocalV)).Order().ToArray());
        Assert.All(built.Features, f => Assert.Equal(4d, f.Diameter));
        Assert.Contains(built.EngineeringFeatures!, f => f.Kind == "EdgeFinish");
        Assert.Equal(34, built.RuntimeBody!.Topology.Faces.Count());
        Assert.Equal(4, built.RuntimeBody.Geometry.Surfaces.Count(s => s.Value.Kind == SurfaceGeometryKind.Torus));
        Assert.DoesNotContain(built.RuntimeBody.Geometry.Surfaces, s => s.Value.Kind == SurfaceGeometryKind.BSplineSurfaceWithKnots);
        Check(Step242Importer.ImportBody(built.StepText).Value);
    }

    [Theory]
    [InlineData("+X", false)] [InlineData("-X", false)]
    [InlineData("+Y", false)] [InlineData("-Y", false)]
    [InlineData("+Z", false)] [InlineData("-Z", false)]
    [InlineData("+X", true)] [InlineData("-X", true)]
    [InlineData("+Y", true)] [InlineData("-Y", true)]
    [InlineData("+Z", true)] [InlineData("-Z", true)]
    public void BoxLoopFinishUsesTheRequestedFace(string face, bool fillet)
    {
        var source = $$"""
            Model Block {
                units: mm
                Box Stock { size: [60mm, 40mm, 12mm] }
                Modify Stock { EdgeFinish<{{(fillet ? "Fillet" : "Chamfer")}}> Rim {
                    face: {{face}}; target: Boundary; {{(fillet ? "radius" : "distance")}}: 1mm
                } }
            }
            """;
        var built = Build(source);
        var body = Step242Importer.ImportBody(built.StepText).Value;
        Check(body);
        var points = body.Topology.Vertices.Select(v => { Assert.True(body.TryGetVertexPoint(v.Id, out var p)); return p; }).ToArray();
        Assert.Equal(-30, points.Min(p => p.X), 8); Assert.Equal(30, points.Max(p => p.X), 8);
        Assert.Equal(-20, points.Min(p => p.Y), 8); Assert.Equal(20, points.Max(p => p.Y), 8);
        Assert.Equal(0, points.Min(p => p.Z), 8); Assert.Equal(12, points.Max(p => p.Z), 8);
        var axis = face[1]; var sign = face[0] == '+' ? 1 : -1;
        double Along(Aetheris.Kernel.Core.Math.Point3D p) => axis == 'X' ? p.X : axis == 'Y' ? p.Y : p.Z;
        var plane = sign > 0 ? points.Max(Along) : points.Min(Along);
        var cap = Assert.Single(body.Topology.Faces.Where(f => body.GetFaceSurface(f.Id).Plane is { } p
            && Math.Abs((axis == 'X' ? p.Normal.ToVector().X : axis == 'Y' ? p.Normal.ToVector().Y : p.Normal.ToVector().Z) - sign) < 1e-8
            && Math.Abs(Along(p.Origin) - plane) < 1e-8));
        var capPoints = cap.LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds)
            .Select(c => body.Topology.GetEdge(body.Topology.GetCoedge(c).EdgeId).StartVertexId)
            .Select(v => { Assert.True(body.TryGetVertexPoint(v, out var p)); return p; }).ToArray();
        // All four corners of the requested cap are inset; its opposite face
        // retains the original rectangle. Bounds alone cannot prove orientation.
        if (axis != 'X') Assert.Equal(58, capPoints.Max(p => p.X) - capPoints.Min(p => p.X), 8);
        if (axis != 'Y') Assert.Equal(38, capPoints.Max(p => p.Y) - capPoints.Min(p => p.Y), 8);
        if (axis != 'Z') Assert.Equal(10, capPoints.Max(p => p.Z) - capPoints.Min(p => p.Z), 8);
        Assert.Contains(built.EngineeringFeatures!, f => f.Kind == "EdgeFinish" && f.Support == face);
    }

    [Trait("Category", "Slow")]
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void RoundedRimRetainsAllThroughCavitiesAndExplicitPmi(bool bottom, bool chamfer)
    {
        var source = Source;
        if (bottom) source = source.Replace("target: Boundary; on: +Z", "target: Outline.Outer; on: Bottom");
        if (chamfer) source = source.Replace("EdgeFinish<Fillet>", "EdgeFinish<Chamfer>").Replace("radius: 1mm", "distance: 1mm");
        var built = Build(source);
        var reference = Build(source.Replace(source.Split('\n').Single(l => l.Contains("EdgeFinish<")), ""));
        var body = built.RuntimeBody!;
        var imported = Step242Importer.ImportBody(built.StepText);
        Assert.True(imported.IsSuccess, string.Join(';', imported.Diagnostics.Select(d => d.Message)));
        Check(body); Check(imported.Value);
        Assert.Equal(3, built.Features!.Count);
        var correspondence = built.RuntimeCorrespondence!;
        Assert.Equal(3, correspondence.Descendants.Count(d => d.Role is SemanticTopologyRole.HoleEntryLoop or SemanticTopologyRole.HoleCounterboreMouthLoop));
        Assert.Equal(3, correspondence.Descendants.Count(d => d.Role == SemanticTopologyRole.HoleExitLoop));
        foreach (var role in new[] { SemanticTopologyRole.HoleWallFace, SemanticTopologyRole.HoleCountersinkWallFace,
            SemanticTopologyRole.HoleCounterboreWallFace, SemanticTopologyRole.HoleCounterboreShaftWallFace,
            SemanticTopologyRole.HoleEntryLoop, SemanticTopologyRole.HoleCounterboreMouthLoop,
            SemanticTopologyRole.HoleCounterboreShoulderLoop, SemanticTopologyRole.HoleExitLoop })
            Assert.Equal(reference.RuntimeCorrespondence!.Descendants.Where(d => d.Role == role).Select(d => d.StableId).Order(),
                correspondence.Descendants.Where(d => d.Role == role).Select(d => d.StableId).Order());
        foreach (var wall in reference.RuntimeCorrespondence!.Descendants.Where(d => d.Face.HasValue &&
            d.Role is SemanticTopologyRole.HoleWallFace or SemanticTopologyRole.HoleCountersinkWallFace
                or SemanticTopologyRole.HoleCounterboreWallFace or SemanticTopologyRole.HoleCounterboreShaftWallFace))
        {
            var retained = Assert.Single(correspondence.Descendants, d => d.StableId == wall.StableId);
            // Compare exact analytic supports, including cylinder axes, cone
            // origins, radii and orientation, rather than just face counts.
            Assert.Equal(reference.RuntimeBody!.GetFaceSurface(wall.Face!.Value), body.GetFaceSurface(retained.Face!.Value));
        }
        var sinkCones = imported.Value.Geometry.Surfaces.Where(s => s.Value.Cone is { PlacementOrigin.X: 15 }).ToArray();
        Assert.Equal(4, sinkCones.Length); // Four qualified quarter patches.
        Assert.All(sinkCones, c => Assert.Equal(Math.PI / 4, c.Value.Cone!.Value.SemiAngleRadians, 10));
        var settings = new BrepMassPropertiesOptions(.01, Math.PI / 90, .01, MinimumSegments: 64, MaximumSegments: 256);
        var mass = BrepMassProperties.Evaluate(imported.Value, settings);
        var referenceMass = BrepMassProperties.Evaluate(reference.RuntimeBody!, settings);
        Assert.True(mass.IsEnclosed); Assert.True(referenceMass.IsEnclosed);
        Assert.True(mass.IsOrientationConsistent);
        var perimeter = 2 * (60 + 40) - 2 * (4 - Math.PI) * 6;
        var removed = chamfer ? perimeter / 2 - Math.PI / 3
            : perimeter * (1 - Math.PI / 4) - Math.PI * (5d / 3 - Math.PI / 2);
        Assert.InRange(Math.Abs(referenceMass.AbsoluteVolume - mass.AbsoluteVolume - removed), 0, .2);
        var capZ = bottom ? 0d : 8d;
        var cap = Assert.Single(body.Topology.Faces, f => body.GetFaceSurface(f.Id).Plane is { } p
            && Math.Abs(p.Origin.Z - capZ) < 1e-8 && Math.Abs(p.Normal.ToVector().Z) > .99);
        var capPoints = cap.LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds)
            .Select(c => body.Topology.GetEdge(body.Topology.GetCoedge(c).EdgeId).StartVertexId)
            .Select(v => { Assert.True(body.TryGetVertexPoint(v, out var p)); return p; }).ToArray();
        Assert.Equal(58, capPoints.Max(p => p.X) - capPoints.Min(p => p.X), 8);
        Assert.Equal(38, capPoints.Max(p => p.Y) - capPoints.Min(p => p.Y), 8);
        var pmi = Step242SemanticPmiInspector.Inspect(built.StepText);
        Assert.True(pmi.Success); Assert.Equal(1, pmi.DatumCount); Assert.Equal(3, pmi.DimensionCount);
        Assert.Equal(built.StepText, FirmamentBuildAndExport.CompileSource(source).Value.StepText);
    }

    [Theory]
    [InlineData("center: Point2(-15mm, 0mm)", "center: Point2(-15mm, 17mm)", "CavityInterference")]
    [InlineData("radius: 1mm", "radius: 7mm", "")]
    [InlineData("target: Boundary; on: +Z", "target: Boundary; on: +X", "FaceNotCap")]
    [InlineData("radius: 1mm", "raduis: 1mm", "")]
    public void UnsupportedIntentCannotSilentlyBuildUnfinishedStock(string from, string to, string diagnostic)
    {
        var source = Source.Replace(from, to);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains(diagnostic, StringComparison.Ordinal));
        if (diagnostic == "CavityInterference")
        {
            var shown = built.Diagnostics.Select(d => FirmamentBuildAdmissionValidation.Present(d, "plate.firmament", source));
            // The presenter resolves the named colliding Hole, which is more
            // precise than the enclosing EdgeFinish fallback span.
            Assert.All(shown, d => Assert.Equal(9, d.Line));
        }
        Assert.Equal("invalid", FirmamentBuildAdmissionValidation.Admit(
            FirmamentV2ValidationReportBuilder.Build(FirmamentV2Parser.Parse(source)), source).Status);
    }

    private static string Source => FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/EdgeFinishRobustness/rounded-plate-through-cavities.firmament");
    private static FirmamentStepExportResult Build(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join(';', built.Diagnostics.Select(d => d.Message)));
        Assert.Equal("valid", FirmamentBuildAdmissionValidation.Admit(
            FirmamentV2ValidationReportBuilder.Build(FirmamentV2Parser.Parse(source)), source).Status);
        return built.Value;
    }
    private static void Check(BrepBody body)
    {
        Assert.True(BrepExportPreflight.Validate(body).IsValid);
        foreach (var edge in body.Topology.Edges)
        {
            var uses = body.Topology.Coedges.Where(c => c.EdgeId == edge.Id).ToArray();
            Assert.Equal(2, uses.Length);
        }
        // STEP normalizes face orientation independently from wire direction;
        // raw coedge flags alone are not a shell-orientation invariant.
        Assert.True(BrepMassProperties.Evaluate(body).IsEnclosed);
    }
}
