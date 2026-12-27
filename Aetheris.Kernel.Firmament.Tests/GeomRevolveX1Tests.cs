using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class GeomRevolveX1Tests
{
    [Theory]
    [InlineData("quarter", 90d)]
    [InlineData("90deg", 90d)]
    [InlineData("1.5707963267948966", 90d)]
    [InlineData("half", 180d)]
    [InlineData("full", 360d)]
    [InlineData("-90deg", -90d)]
    public void AngleFormsBindAndMaterializeThroughOneBoundedPlan(string angle, double expectedDegrees)
    {
        var result = FirmamentBuildAndExport.CompileSource(Rectangle(angle));
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(expectedDegrees, result.Value.Revolve!.SweepDegrees, 9);
        Assert.Equal(Math.Abs(expectedDegrees) == 360d ? "Full" : "Partial", result.Value.Revolve.Classification);
        Assert.True(result.Value.Revolve.StepReimportedManifold);
        Assert.Equal(result.Value.Revolve.Classification == "Full" ? 2 : 4, result.Value.Revolve.Planes);
    }

    [Fact]
    public void FullRectanglePreservesAnalyticCylinderAndPlaneCarriersDeterministically()
    {
        var first = FirmamentBuildAndExport.CompileSource(Rectangle("full"));
        var second = FirmamentBuildAndExport.CompileSource(Rectangle("360deg"));
        Assert.True(first.IsSuccess, string.Join(Environment.NewLine, first.Diagnostics.Select(d => d.Message)));
        Assert.True(second.IsSuccess, string.Join(Environment.NewLine, second.Diagnostics.Select(d => d.Message)));
        Assert.Equal(first.Value.StepText, second.Value.StepText);
        Assert.Equal(2, first.Value.Revolve!.Cylinders);
        Assert.Equal(2, first.Value.Revolve.Planes);
        Assert.DoesNotContain("B_SPLINE_SURFACE", first.Value.StepText, StringComparison.Ordinal);
    }

    [Fact]
    public void SemicircleAboutDiameterProducesExactSphereCarrierAndReimports()
    {
        var result = FirmamentBuildAndExport.CompileSource(Sphere);
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(1, result.Value.Revolve!.Spheres);
        Assert.Contains("SPHERICAL_SURFACE", result.Value.StepText, StringComparison.Ordinal);
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(d => d.Message)));
        Assert.Contains(imported.Value.Topology.Faces, face => imported.Value.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Sphere);
    }

    [Theory]
    [InlineData("periodic-bspline-prism", SurfaceGeometryKind.LinearExtrusion, 10000d / 3d)]
    [InlineData("periodic-bspline-ring", SurfaceGeometryKind.SurfaceOfRevolution, 600d * Math.PI)]
    [InlineData("lemon", SurfaceGeometryKind.Torus, 57.29966747737254d)]
    [InlineData("revolved-cubic-dome", SurfaceGeometryKind.SurfaceOfRevolution, 27459d * Math.PI / 35d)]
    [InlineData("square-on-planar-cubic", SurfaceGeometryKind.LinearExtrusion, 16000d)]
    public void ProfileFixturesBuildClosedSolids(
        string fixture, SurfaceGeometryKind expectedSupport, double expectedVolume)
    {
        var folder = fixture is "revolved-cubic-dome" or "square-on-planar-cubic" ? "Spline" : "Geometry";
        var source = FirmamentCorpusHarness.ReadFixtureText($"fixtures/Regression/{folder}/BrepBench/{fixture}.firmament");
        var result = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(item => item.Message)));
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(item => item.Message)));
        Assert.Contains(imported.Value.Geometry.Surfaces, entry => entry.Value.Kind == expectedSupport);
        Assert.Single(imported.Value.Topology.Shells);

        var body = Assert.IsType<BrepBody>(result.Value.RuntimeBody);
        var policy = new SurfaceMeshPolicy(0.002d, double.Pi / 90d, 8, 1024);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.True(report.IsWatertight && report.IsOutwardOriented, report.ToString());
        Assert.InRange(double.Abs(report.SignedVolume - expectedVolume) / expectedVolume, 0d, 0.001d);
    }

    private static string EllipticRim => FirmamentCorpusHarness.ReadFixtureText(
        "fixtures/Regression/Fillet/BrepBench/elliptic-section-cylinder-rim.firmament");

    [Theory]
    [InlineData(1d, false)]
    [InlineData(1d, true)]
    [InlineData(0.01d, false)]
    public void EllipticRimKeepsItsExactTrimAndSharedSeam(double scale, bool reverseAxis)
    {
        var source = scale == 1 ? EllipticRim : EllipticRim.Replace(
            "radius: 5mm, height: 10mm, across: 1mm, down: 3mm",
            "radius: 0.05mm, height: 0.1mm, across: 0.01mm, down: 0.03mm", StringComparison.Ordinal);
        if (reverseAxis) source = source.Replace("direction: [0, 0, 1]", "direction: [0, 0, -1]", StringComparison.Ordinal);
        var result = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.DoesNotContain("B_SPLINE", result.Value.StepText);
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        foreach (var body in new[] { Assert.IsType<BrepBody>(result.Value.RuntimeBody), imported.Value })
        {
            Assert.Equal(4, body.Topology.Faces.Count());
            var rim = Assert.Single(body.Geometry.Surfaces, s => s.Value.SurfaceOfRevolution.HasValue)
                .Value.SurfaceOfRevolution!.Value;
            var ellipse = rim.Directrix.Ellipse3!.Value;
            var trim = rim.DirectrixTrim!.Value;
            Assert.Equal(scale * 3d, ellipse.MajorRadius, 10);
            Assert.Equal(scale, ellipse.MinorRadius, 10);
            Assert.Equal(double.Pi / 2, trim.End - trim.Start, 10);
            Assert.Equal(scale * 5, ellipse.Evaluate(trim.Start).X, 10);
            Assert.Equal(scale * 10, ellipse.Evaluate(trim.End).Z, 10);
            var policy = new SurfaceMeshPolicy(0.002, double.Pi / 90d, 8, 1024);
            Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var mesh, out var failure), failure);
            Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(mesh, out _, out var report), report.ToString());
            Assert.True(report.IsWatertight && report.IsOutwardOriented);
            Assert.InRange(double.Abs(report.SignedVolume / (766.0759734642396 * scale * scale * scale) - 1), 0, 1e-3);
        }
    }

    [Fact]
    public void ClockwiseEllipseUsesTheSelectedQuarterAndRejectsAnInteriorAxisCrossing()
    {
        var reversed = EllipticRim.Replace("Rim.Boundary to", "Reverse Rim.Boundary from SideEnd to", StringComparison.Ordinal);
        var inset = reversed.Replace("center: [radius - across, height - down]", "center: [radius, height]", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(inset);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var rim = Assert.Single(imported.Value.Geometry.Surfaces, s => s.Value.SurfaceOfRevolution.HasValue)
            .Value.SurfaceOfRevolution!.Value;
        var trim = rim.DirectrixTrim!.Value;
        Assert.Equal(double.Pi / 2, trim.End - trim.Start, 10);
        // Both endpoints are on the positive side, but the long arc reaches radius -1.
        var crossing = reversed.Replace("across: 1mm, down: 3mm", "across: 3mm, down: 1mm", StringComparison.Ordinal);
        var rejected = FirmamentBuildAndExport.CompileForMeasurement(crossing);
        Assert.False(rejected.IsSuccess);
        Assert.Contains(rejected.Diagnostics, d => d.Message.Contains("revolve-profile-curve-materialization-not-supported"));
    }

    [Theory]
    [InlineData("Rim.Boundary to LidStart", "Rim.Boundary to Top", "endpoint-not-on-guide")]
    [InlineData("Rim.Boundary to LidStart", "Rim.Boundary from SideEnd", "ellipse-endpoints-required")]
    [InlineData("angle: full", "angle: 180deg", "revolve-profile-curve-materialization-not-supported")]
    [InlineData("Rim.Boundary to LidStart", "Rim.Boundary from Foot to LidStart", "pipeline-disconnected")]
    public void EllipticRimRejectsInvalidTrimsAndPartialTurns(string before, string after, string reason)
    {
        var result = FirmamentBuildAndExport.CompileForMeasurement(EllipticRim.Replace(before, after, StringComparison.Ordinal));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void ClockwiseReturnInASingleLoopKeepsTheInnerHalfOfBothTori()
    {
        var body = RoundTripWall(FirmamentCorpusHarness.ReadFixtureText(
            "fixtures/Regression/Thicken/BrepBench/torus-inner-half.firmament"));
        Assert.Equal(4, body.Topology.Faces.Count());
        var tori = body.Topology.Faces.Where(face => body.GetFaceSurface(face.Id).Torus.HasValue).ToArray();
        Assert.Equal(2, tori.Length);
        foreach (var face in tori)
        {
            var torus = body.GetFaceSurface(face.Id).Torus!.Value;
            Assert.True(body.Bindings.TryGetFaceBinding(face.Id, out var binding));
            Assert.Equal(torus.MinorRadius == 3d, binding.Orientation.IsAlignedWithSurface);
        }
        CheckWallMesh(body, 30 * Math.PI * Math.PI - 76 * Math.PI / 3);
    }

    [Theory]
    [InlineData("Left", -1)]
    [InlineData("Right", 1)]
    [InlineData("Centered", 0)]
    public void OffsetBandFollowsTheDirectedNormal(string side, int sign)
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Thicken/BrepBench/parabolic-trough.firmament");
        var body = RoundTripWall(source.Replace("side: Left", $"side: {side}", StringComparison.Ordinal));
        // The tangent turns through pi/2. The two one-sided strips differ by
        // the integral of curvature, while the centered strip has no correction.
        var length = 4 * (Math.Sqrt(2) + Math.Asinh(1));
        CheckWallMesh(body, 10 * (length + sign * Math.PI / 4));
    }

    [Fact]
    public void OffsetBandRejectsUnknownSides()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Thicken/BrepBench/parabolic-trough.firmament");
        var result = FirmamentBuildAndExport.CompileForMeasurement(source.Replace("side: Left", "side: Above", StringComparison.Ordinal));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("offset-band-side", StringComparison.Ordinal));
    }

    private static BrepBody RoundTripWall(string source)
    {
        var result = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics));
        Assert.Single(imported.Value.Topology.Shells);
        return imported.Value;
    }

    private static void CheckWallMesh(BrepBody body, double expectedVolume)
    {
        var policy = new SurfaceMeshPolicy(0.002d, double.Pi / 90d, 8, 1024);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var mesh), mesh.ToString());
        Assert.True(mesh.IsWatertight && mesh.IsOutwardOriented && mesh.IsConnected, mesh.ToString());
        Assert.InRange(Math.Abs(mesh.SignedVolume - expectedVolume) / expectedVolume, 0d, 0.001d);
    }

    [Fact]
    public void HyperboloidRetainsItsBoundedHyperbolicMeridianThroughStep()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Geometry/BrepBench/hyperboloid-of-two-sheets.firmament");
        var result = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(item => item.Message)));
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(item => item.Message)));
        var wall = Assert.Single(imported.Value.Geometry.Surfaces, entry => entry.Value.SurfaceOfRevolution.HasValue)
            .Value.SurfaceOfRevolution!.Value;
        Assert.Equal(0d, wall.DirectrixTrim!.Value.Start);
        Assert.Equal((3d, 4d), (wall.Directrix.Hyperbola3!.Value.SemiAxisA, wall.Directrix.Hyperbola3!.Value.SemiAxisB));

        var policy = new SurfaceMeshPolicy(0.002d, double.Pi / 90d, 8, 1024);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(imported.Value, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var mesh), mesh.ToString());
        Assert.True(mesh.IsWatertight && mesh.IsOutwardOriented, mesh.ToString());
        Assert.InRange(double.Abs(mesh.SignedVolume - 64d * double.Pi) / (64d * double.Pi), 0d, 0.001d);
    }

    [Fact]
    public void ConceptCircle2IsAReusableCurveWithoutClosedBoundaryBoilerplate()
    {
        var diagnostics = new List<string>();
        var expanded = ClosedBoundary2Authoring.Expand(Sphere, diagnostics);
        Assert.NotNull(expanded);
        Assert.Empty(diagnostics);
        // Concept-prefixed guides now share the plain shape's inspection metadata.
        // This does not create a full-circle Profile or materialize the guide.
        Assert.Contains(expanded.Boundaries, boundary => boundary.Name == "Meridian" && boundary.ShapeType == "Circle2");

        var profile = ProfileAuthoringParser.ResolveNamedProfile(expanded.Source, "SphereSection", out var profileDiagnostics);
        Assert.NotNull(profile);
        Assert.Empty(profileDiagnostics);
        Assert.IsType<LineArcCircularArc2D>(profile.Loops[0].Segments[0].Geometry);
    }

    [Fact]
    public void NonPrincipalCoplanarAxisIsAdmitted()
    {
        var result = FirmamentBuildAndExport.CompileSource(ArbitraryAxis);
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.Message)));
        Assert.True(result.Value.Revolve!.StepReimportedManifold);
    }

    [Theory]
    [InlineData("0deg", "firmament-revolve-zero-angle:Ring")]
    [InlineData("361deg", "firmament-revolve-angle-out-of-range:Ring")]
    public void InvalidAnglesAreRejectedBeforeMaterialization(string angle, string diagnostic)
    {
        var result = FirmamentBuildAndExport.CompileSource(Rectangle(angle));
        Assert.False(result.IsSuccess); Assert.Contains(result.Diagnostics, d => d.Message == diagnostic);
    }

    [Fact]
    public void ZeroSkewAndCrossingAxisCasesHaveTypedDiagnostics()
    {
        var zero = FirmamentBuildAndExport.CompileSource(Rectangle("full").Replace("Direction: [0, 1, 0]", "Direction: [0, 0, 0]", StringComparison.Ordinal));
        var skew = FirmamentBuildAndExport.CompileSource(Rectangle("full").Replace("Direction: [0, 1, 0]", "Direction: [0, 1, 1]", StringComparison.Ordinal));
        var crossing = FirmamentBuildAndExport.CompileSource(Rectangle("full").Replace("Center: [15mm, 0mm]", "Center: [0mm, 0mm]", StringComparison.Ordinal));
        Assert.Contains(zero.Diagnostics, d => d.Message == "firmament-revolve-axis-zero-direction:Ring");
        Assert.Contains(skew.Diagnostics, d => d.Message == "firmament-revolve-axis-not-in-profile-plane:Ring");
        Assert.Contains(crossing.Diagnostics, d => d.Message == "firmament-revolve-profile-crosses-axis:Ring");
    }

    private static string Rectangle(string angle) => $$"""
        Model TurnedRing {
            Units: mm
            Axis MainAxis { Origin: [0mm, 0mm, 0mm]; Direction: [0, 1, 0] }
            Concept Struct Layout On XY { Rect2 Section { Center: [15mm, 0mm]; Size: [10mm, 20mm] } }
            Profile RingSection Using Layout { Loop Outer { Section.Bottom |> Section.Right |> Section.Top |> Section.Left |> Close } }
            Revolve Ring { Profile: RingSection; About: MainAxis; Angle: {{angle}} }
        }
        """;

    private const string Sphere = """
        Model RevolvedSphere {
            Units: mm
            Axis MainAxis { Origin: [0mm, 0mm, 0mm]; Direction: [0, 1, 0] }
            Concept Struct Layout On XY {
                Point2 South { Position: [0mm, -20mm] }
                Point2 North { Position: [0mm, 20mm] }
                Point2 Center { Position: [0mm, 0mm] }
                Concept Circle2 Meridian { Center: Center; Radius: 20mm }
                Line2 Diameter { From: North; To: South }
            }
            Profile SphereSection Using Layout { Loop Outer {
                Segment Arc { Trace: Meridian; From: South; To: North; Sweep: CounterClockwise }
                Segment AxisClosure { Trace: Diameter; From: North; To: South }
            } }
            Revolve Ball { Profile: SphereSection; About: MainAxis; Angle: full }
        }
        """;

    private const string ArbitraryAxis = """
        Model ArbitraryAxisTurn {
            Units: mm
            Axis Tilted { Origin: [3mm, 4mm, 5mm]; Direction: [1, 1, 0] }
            Concept Struct Supports { Datum: Plane { Origin: [3mm,4mm,5mm]; Normal: [1,-1,0]; Up: [0,0,1] } }
            Construction Plane SectionFrame { Trace: Supports.Datum }
            Concept Struct Layout On SectionFrame { Rect2 Section { Center: [0mm, 15mm]; Size: [20mm, 10mm] } }
            Profile SectionProfile Using SectionFrame { Loop Outer { Section.Bottom |> Section.Right |> Section.Top |> Section.Left |> Close } }
            Revolve TiltedRing { Profile: SectionProfile; About: Tilted; Angle: quarter }
        }
        """;
}
