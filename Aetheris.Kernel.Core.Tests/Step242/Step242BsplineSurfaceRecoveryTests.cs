using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Core.Tests.Step242;

/// <summary>
/// Aetheris keeps an analytic B-rep, so a spline face that is really a primitive has to be imported as one. These
/// cover the generalized recovery lane: the exact rational sweeps every exporter writes are recovered, and the
/// free-form blends that merely resemble them are not.
/// </summary>
public sealed class Step242BsplineSurfaceRecoveryTests
{
    private static readonly double ArcWeight = double.Sqrt(0.5d);

    [Fact]
    public void ExactRationalCone_IsRecoveredAsAnAnalyticCone()
    {
        var decision = Step242BsplineSurfaceRecoveryLane.Decide(CreateExactRationalCone(baseRadius: 4d, topRadius: 8d, height: 8d));

        Assert.Equal("analytic_cone", decision.CandidateName);
        var cone = Assert.IsType<ConeSurface>(decision.RecoveredSurface!.Cone);
        Assert.Equal(double.Atan(0.5d), cone.SemiAngleRadians, 9);
        Assert.Equal(0d, cone.Axis.ToVector().Cross(new Vector3D(0d, 0d, 1d)).Length, 9);
    }

    [Fact]
    public void ExactRationalSphereOctant_IsRecoveredAsAnAnalyticSphere()
    {
        var decision = Step242BsplineSurfaceRecoveryLane.Decide(CreateExactRationalSphereOctant(radius: 7d));

        Assert.Equal("analytic_sphere", decision.CandidateName);
        var sphere = Assert.IsType<SphereSurface>(decision.RecoveredSurface!.Sphere);
        Assert.Equal(7d, sphere.Radius, 9);
        Assert.Equal(0d, (sphere.Center - Point3D.Origin).Length, 9);
        Assert.Equal(1d, sphere.Axis.Z, 9);
    }

    [Fact]
    public void ExactRationalTorusPatch_IsRecoveredAsAnAnalyticTorus()
    {
        var decision = Step242BsplineSurfaceRecoveryLane.Decide(CreateExactRationalTorusPatch(majorRadius: 20d, minorRadius: 3d));

        Assert.Equal("analytic_torus", decision.CandidateName);
        var torus = Assert.IsType<TorusSurface>(decision.RecoveredSurface!.Torus);
        Assert.Equal(20d, torus.MajorRadius, 8);
        Assert.Equal(3d, torus.MinorRadius, 8);
    }

    [Fact]
    public void CollapsedApexAndClosedSectionsDoNotHideAnExactCone()
    {
        var cone = Step242BsplineSurfaceRecoveryLane.Decide(Revolve(
            [Point3D.Origin, new Point3D(4, 0, 8)], [1d, 1d], 1, "CONICAL_SURF", fullTurn: true));

        var support = Assert.IsType<ConeSurface>(cone.RecoveredSurface?.Cone);
        Assert.Equal(double.Atan(0.5), support.SemiAngleRadians, 9);
        Assert.Equal(0, (support.Apex - Point3D.Origin).Length, 9);
    }

    [Fact]
    public void ClosedToroidalSpineDoesNotHideAnExactTorus()
    {
        var result = Step242BsplineSurfaceRecoveryLane.Decide(Revolve(
            [new(23, 0, 0), new(23, 0, 3), new(20, 0, 3)], ArcWeights(), 2, "TOROIDAL_SURF", fullTurn: true));

        var support = Assert.IsType<TorusSurface>(result.RecoveredSurface?.Torus);
        Assert.Equal(20, support.MajorRadius, 9);
        Assert.Equal(3, support.MinorRadius, 9);
    }

    [Fact]
    public void RationalSphereWithStereographicChartRecoversWithoutCoaxialSections()
    {
        double[] linear = [0d, 0.5, 1d];
        double[] squared = [0d, 0d, 1d];
        IReadOnlyList<double>[] weights = Enumerable.Range(0, 3).Select(i => (IReadOnlyList<double>)
            Enumerable.Range(0, 3).Select(j => 1 + squared[i] + squared[j]).ToArray()).ToArray();
        IReadOnlyList<Point3D>[] controls = Enumerable.Range(0, 3).Select(i => (IReadOnlyList<Point3D>)
            Enumerable.Range(0, 3).Select(j => Point3D.Origin +
                new Vector3D(2 * linear[i], 2 * linear[j], 1 - squared[i] - squared[j]) * (7 / weights[i][j])).ToArray()).ToArray();
        var spline = new BSplineSurfaceWithKnots(
            2, 2, controls, "UNSPECIFIED", false, false, false, [3, 3], [3, 3], [0d, 1d], [0d, 1d], "UNSPECIFIED", weights);

        var result = Step242BsplineSurfaceRecoveryLane.Decide(spline);

        var support = Assert.IsType<SphereSurface>(result.RecoveredSurface?.Sphere);
        Assert.Equal(7, support.Radius, 9);
        Assert.Equal(0, (support.Center - Point3D.Origin).Length, 9);
    }

    [Fact]
    public void LateNarrowKnotSpanPreventsAnalyticConeRecovery()
    {
        // The endpoint and coarse grid see a cone. A tiny interior knot span
        // hides a wider ring while every section is still an exact circle.
        double[] heights = [0d, 4d, 4.001d, 4.002d, 10d];
        var spline = new BSplineSurfaceWithKnots(1, 2,
            heights.Select((h, i) => QuarterArcRing(4 + 0.5 * h + (i == 2 ? 0.001 : 0), h)).ToArray(),
            "UNSPECIFIED", false, false, false, [2, 1, 1, 1, 2], [3, 3], heights, [0d, 1d], "UNSPECIFIED",
            heights.Select(_ => (IReadOnlyList<double>)ArcWeights()).ToArray());

        var result = Step242BsplineSurfaceRecoveryLane.Decide(spline, declaredAccuracyMillimetres: 0.1);

        Assert.Null(result.RecoveredSurface);
        Assert.Contains("analytic_cone", result.Reason);
    }

    [Fact]
    public void RationalBoxFaceRechartsItsSourcePcurvesAndRoundTripsAnalytically()
    {
        var box = Step242Importer.ImportBody(
            Step242Exporter.ExportBody(BrepPrimitives.CreateBox(10, 8, 6).Value).Value).Value;
        var face = box.Topology.Faces.First();
        var binding = box.Bindings.GetFaceBinding(face.Id);
        var plane = box.Geometry.GetSurface(binding.SurfaceGeometryId).Plane!.Value;
        var points = box.Topology.Vertices.Select(vertex =>
        {
            Assert.True(box.TryGetVertexPoint(vertex.Id, out var point));
            return point - plane.Origin;
        }).ToArray();
        var us = points.Select(point => point.Dot(plane.UAxis.ToVector())).ToArray();
        var vs = points.Select(point => point.Dot(plane.VAxis.ToVector())).ToArray();
        var u0 = us.Min();
        var v0 = vs.Min();
        var width = us.Max() - u0;
        var height = vs.Max() - v0;
        var spline = new BSplineSurfaceWithKnots(2, 1, new[] { 0d, 1d / 3, 1d }.Select(u =>
            (IReadOnlyList<Point3D>)[plane.Evaluate(u0 + u * width, v0), plane.Evaluate(u0 + u * width, v0 + height)]).ToArray(),
            "UNSPECIFIED", false, false, false, [3, 3], [2, 2], [0d, 1d], [0d, 1d], "UNSPECIFIED",
            [[1d, 1d], [1.5d, 1.5d], [2d, 2d]]);
        var source = WithSplineSupport(box, binding.SurfaceGeometryId, spline);
        foreach (var coedge in source.Topology.GetLoop(Assert.Single(face.LoopIds)).CoedgeIds)
        {
            var edge = source.Bindings.GetEdgeBinding(source.Topology.GetCoedge(coedge).EdgeId);
            var trim = edge.TrimInterval!.Value;
            var line = source.Geometry.GetCurve(edge.CurveGeometryId).Line3!.Value;
            SurfaceParameterPoint Uv(double t)
            {
                var offset = line.Evaluate(t) - plane.Origin;
                return new((offset.Dot(plane.UAxis.ToVector()) - u0) / width,
                    (offset.Dot(plane.VAxis.ToVector()) - v0) / height);
            }
            source.Bindings.AddPcurveBinding(new(coedge, face.Id, binding.SurfaceGeometryId,
                PcurveGeometry.Line(trim, Uv(trim.Start), Uv(trim.End)), SameSense: true));
        }
        var step = Step242Exporter.ExportBody(source);
        Assert.True(step.IsSuccess, Diagnostics(step.Diagnostics));
        Assert.Contains("RATIONAL_B_SPLINE_SURFACE", step.Value);
        Assert.Contains("PCURVE(", step.Value);

        var import = Step242Importer.ImportBody(step.Value);
        Assert.True(import.IsSuccess, Diagnostics(import.Diagnostics));
        var body = import.Value;
        Assert.All(body.Geometry.Surfaces, surface => Assert.Equal(SurfaceGeometryKind.Plane, surface.Value.Kind));
        Assert.Contains(import.Diagnostics, diagnostic => diagnostic.Message.Contains("control hull", StringComparison.Ordinal));
        Assert.True(BrepPcurveValidator.Validate(body, 1e-5, requireEveryCoedge: true).IsValid);
        var ray = new Ray3D(plane.Evaluate(u0 + width / 2, v0 + height / 2) + 5 * plane.Normal.ToVector(),
            Direction3D.Create(plane.Normal.ToVector() * -1));
        var recoveredFace = body.Topology.Faces.Single(candidate =>
            body.GetFaceSurface(candidate.Id).Plane is { } support && double.Abs((support.Origin - plane.Origin).Dot(plane.Normal.ToVector())) < 1e-9
            && double.Abs(support.Normal.ToVector().Dot(plane.Normal.ToVector())) > 1 - 1e-9);
        Assert.True(AnalyticDisplayQuery.TryIntersectFace(body, recoveredFace.Id, ray, out var hit));
        Assert.Equal(5, hit.Distance, 8);
        CheckRoundTrip(body, 480);
    }

    [Fact]
    public void DoublyClosedRationalTorusReimportsWithQualifiedSeamTrims()
    {
        const double major = 20;
        const double minor = 3;
        var analytic = BrepPrimitives.CreateTorus(major, minor).Value;
        var binding = Assert.Single(analytic.Bindings.FaceBindings);
        var torus = analytic.Geometry.GetSurface(binding.SurfaceGeometryId).Torus!.Value;
        Point3D[] profile =
        [
            new(major + minor, 0, 0), new(major + minor, 0, minor), new(major, 0, minor),
            new(major - minor, 0, minor), new(major - minor, 0, 0), new(major - minor, 0, -minor),
            new(major, 0, -minor), new(major + minor, 0, -minor), new(major + minor, 0, 0)
        ];
        var weights = Enumerable.Range(0, profile.Length).Select(i => i % 2 == 0 ? 1d : ArcWeight).ToArray();
        var spline = Revolve(profile, weights, 2, "TOROIDAL_SURF", fullTurn: true, closedProfile: true,
            transform: p => torus.Center + torus.XAxis.ToVector() * p.X + torus.YAxis.ToVector() * p.Y + torus.Axis.ToVector() * p.Z);
        var source = WithSplineSupport(analytic, binding.SurfaceGeometryId, spline);
        var step = Step242Exporter.ExportBody(source, new Step242ExportOptions { EmitQualifiedPcurves = false });
        Assert.True(step.IsSuccess, Diagnostics(step.Diagnostics));
        Assert.Contains("RATIONAL_B_SPLINE_SURFACE", step.Value);

        var imported = Step242Importer.ImportBody(step.Value);
        Assert.True(imported.IsSuccess, Diagnostics(imported.Diagnostics));
        Assert.Equal(SurfaceGeometryKind.Torus, Assert.Single(imported.Value.Geometry.Surfaces).Value.Kind);
        var trims = BrepPcurveValidator.Validate(imported.Value, 1e-5, requireEveryCoedge: true);
        Assert.True(trims.IsValid, string.Join("\n", trims.Diagnostics));
        CheckRoundTrip(imported.Value, 2 * double.Pi * double.Pi * major * minor * minor);
    }

    [Fact]
    public void ClosedRationalConeReimportsAndItsRayQueryUsesTheRecoveredTrim()
    {
        var z = Direction3D.Create(new Vector3D(0, 0, 1));
        var x = Direction3D.Create(new Vector3D(1, 0, 0));
        var cone = BrepRevolve.Create([new ProfilePoint2D(0, 0), new ProfilePoint2D(4, 8)],
            new ExtrudeFrame3D(Point3D.Origin, z, x), new RevolveAxis3D(Point3D.Origin, z.ToVector())).Value;
        var analytic = Step242Importer.ImportBody(Step242Exporter.ExportBody(cone).Value).Value;
        var support = Assert.Single(analytic.Geometry.Surfaces, surface => surface.Value.Cone is not null);
        var spline = Revolve([Point3D.Origin, new Point3D(4, 0, 8)], [1d, 1d], 1, "CONICAL_SURF", fullTurn: true);
        var step = Step242Exporter.ExportBody(WithSplineSupport(analytic, support.Key, spline));
        Assert.True(step.IsSuccess, Diagnostics(step.Diagnostics));

        var imported = Step242Importer.ImportBody(step.Value);
        Assert.True(imported.IsSuccess, Diagnostics(imported.Diagnostics));
        var body = imported.Value;
        var side = Assert.Single(body.Topology.Faces, face => body.GetFaceSurface(face.Id).Cone is not null);
        var trims = BrepPcurveValidator.Validate(body, 1e-5, requireEveryCoedge: true);
        Assert.True(trims.IsValid, string.Join("\n", trims.Diagnostics));
        var direction = Direction3D.Create(-x.ToVector());
        Assert.True(AnalyticDisplayQuery.TryIntersectFace(body, side.Id, new Ray3D(new(5, 0, 4), direction), out var hit));
        Assert.Equal(3, hit.Distance, 8);
        Assert.False(AnalyticDisplayQuery.TryIntersectFace(body, side.Id, new Ray3D(new(5, 0, 9), direction), out _));
        CheckRoundTrip(body, double.Pi * 4 * 4 * 8 / 3);
    }

    private static BrepBody WithSplineSupport(BrepBody body, SurfaceGeometryId id, BSplineSurfaceWithKnots spline)
    {
        var geometry = new BrepGeometryStore();
        foreach (var curve in body.Geometry.Curves) geometry.AddCurve(curve.Key, curve.Value);
        foreach (var surface in body.Geometry.Surfaces)
            geometry.AddSurface(surface.Key, surface.Key == id ? SurfaceGeometry.FromBSplineSurfaceWithKnots(spline) : surface.Value);
        var bindings = new BrepBindingModel();
        foreach (var edge in body.Bindings.EdgeBindings) bindings.AddEdgeBinding(edge);
        foreach (var face in body.Bindings.FaceBindings) bindings.AddFaceBinding(face);
        var vertices = body.Topology.Vertices.ToDictionary(vertex => vertex.Id, vertex =>
        {
            Assert.True(body.TryGetVertexPoint(vertex.Id, out var position));
            return position;
        });
        return new BrepBody(body.Topology, geometry, bindings, vertices);
    }

    private static void CheckRoundTrip(BrepBody body, double expectedVolume)
    {
        var canonical = Step242Exporter.ExportBody(body, new Step242ExportOptions
        {
            BrepExportPreflightPolicy = BrepExportPreflightPolicy.TrustedProductionRoute
        });
        Assert.True(canonical.IsSuccess, Diagnostics(canonical.Diagnostics));
        Assert.DoesNotContain("RATIONAL_B_SPLINE_SURFACE", canonical.Value);
        var reimported = Step242Importer.ImportBody(canonical.Value);
        Assert.True(reimported.IsSuccess, Diagnostics(reimported.Diagnostics));
        var roundTrip = reimported.Value;
        Assert.Equal(body.Topology.Faces.Count(), roundTrip.Topology.Faces.Count());
        Assert.Equal(body.Topology.Edges.Count(), roundTrip.Topology.Edges.Count());
        Assert.True(BrepBoundaryVolume.TryVolume(roundTrip, roundTrip.Topology.Faces.Select(face => face.Id),
            out var volume, out _, out var failure), failure);
        Assert.Equal(expectedVolume, volume, 6);
    }

    private static string Diagnostics(IEnumerable<Aetheris.Kernel.Core.Diagnostics.KernelDiagnostic> diagnostics)
        => string.Join("\n", diagnostics.Select(diagnostic => diagnostic.Message));

    /// <summary>
    /// The exactness gate is what separates an encoded primitive from a blend, so a sweep that is a circle only to
    /// within a modelling tolerance must stay a spline however closely it fits.
    /// </summary>
    [Fact]
    public void NearlyCircularSweep_IsRejectedBecauseItsSectionsAreNotExact()
    {
        var nudged = CreateExactRationalTorusPatch(majorRadius: 20d, minorRadius: 3d);
        var controlPoints = nudged.ControlPoints
            .Select((row, rowIndex) => (IReadOnlyList<Point3D>)row
                .Select((point, columnIndex) => rowIndex == 1 && columnIndex == 1
                    ? new Point3D(point.X + 1e-4d, point.Y, point.Z)
                    : point)
                .ToArray())
            .ToArray();
        var perturbed = new BSplineSurfaceWithKnots(
            nudged.DegreeU, nudged.DegreeV, controlPoints, nudged.SurfaceForm, nudged.UClosed, nudged.VClosed,
            nudged.SelfIntersect, nudged.KnotMultiplicitiesU, nudged.KnotMultiplicitiesV, nudged.KnotValuesU,
            nudged.KnotValuesV, nudged.KnotSpec, nudged.Weights);

        var decision = Step242BsplineSurfaceRecoveryLane.Decide(perturbed);

        Assert.Equal("reject", decision.CandidateName);
        Assert.Contains("exact", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The free-form blends of CTC-02 fit a torus to a few thousandths of a millimetre, which is close enough that a
    /// tolerance-based test would swap them for one. They are spline faces and must stay spline faces.
    /// </summary>
    [Fact]
    [Trait("Category", "SlowCorpus")]
    public void NistCtc02FreeFormBlends_AreNotRecovered()
    {
        var import = Step242Corpus.Import("testdata/step242/nist/CTC/nist_ctc_02_asme1_ap242-e2.stp");

        Assert.True(import.IsSuccess);
        Assert.Equal(34, CountFaceSurfaces(import.Value, SurfaceGeometryKind.BSplineSurfaceWithKnots));
        Assert.DoesNotContain(import.Diagnostics, diagnostic => (diagnostic.Source ?? string.Empty).Contains("BsplineSurfaceRecovery", StringComparison.Ordinal));
    }

    /// <summary>
    /// CTC-05's rational faces are five-sided vertex blends, not primitives. Import says which primitives it weighed
    /// and on what measurement it rejected each, rather than reporting an unexplained "unsupported".
    /// </summary>
    [Trait("Category", "SlowCorpus")]
    [Fact]
    public void NistCtc05VertexBlends_ReportEveryPrimitiveTheyWereMeasuredAgainst()
    {
        var import = Step242Corpus.Import("testdata/step242/nist/CTC/nist_ctc_05_asme1_ap242-e1.stp");

        Assert.True(import.IsSuccess);
        var rejected = import.Diagnostics
            .Where(diagnostic => (diagnostic.Source ?? string.Empty).Contains("RationalBSplineReduced", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(4, rejected.Length);
        Assert.All(rejected, diagnostic => Assert.Contains("analytic_torus", diagnostic.Message, StringComparison.Ordinal));
        Assert.All(rejected, diagnostic => Assert.Contains("analytic_cylinder", diagnostic.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void RecoveredSurfaces_ReportWhatTheyReplacedAndHowCloselyTheyMatch()
    {
        var import = Step242Corpus.Import("testdata/step242/OCCT/rod.step");

        Assert.True(import.IsSuccess);
        var recovered = import.Diagnostics
            .Where(diagnostic => (diagnostic.Source ?? string.Empty).Contains("BsplineSurfaceRecovery", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, recovered.Length);
        Assert.All(recovered, diagnostic => Assert.Contains("reproduces the spline to", diagnostic.Message, StringComparison.Ordinal));
    }

    private static int CountFaceSurfaces(Aetheris.Kernel.Core.Brep.BrepBody body, SurfaceGeometryKind kind)
        => body.Topology.Faces.Count(face => body.TryGetFaceSurfaceGeometry(face.Id, out var geometry) && geometry!.Kind == kind);

    /// <summary>Quarter-circle rings as exact rational quadratics, blended linearly so the radius varies with height.</summary>
    private static BSplineSurfaceWithKnots CreateExactRationalCone(double baseRadius, double topRadius, double height)
        => new(
            degreeU: 1,
            degreeV: 2,
            controlPoints: [QuarterArcRing(baseRadius, 0d), QuarterArcRing(topRadius, height)],
            surfaceForm: "CONICAL_SURF",
            uClosed: false,
            vClosed: false,
            selfIntersect: false,
            knotMultiplicitiesU: [2, 2],
            knotMultiplicitiesV: [3, 3],
            knotValuesU: [0d, 1d],
            knotValuesV: [0d, 1d],
            knotSpec: "PIECEWISE_BEZIER_KNOTS",
            weights: [ArcWeights(), ArcWeights()]);

    /// <summary>A quarter meridian revolved through a quarter turn: the octant every exporter writes for a sphere.</summary>
    private static BSplineSurfaceWithKnots CreateExactRationalSphereOctant(double radius)
    {
        Point3D[] meridian = [new(0d, 0d, radius), new(radius, 0d, radius), new(radius, 0d, 0d)];
        double[] meridianWeights = [1d, ArcWeight, 1d];
        return Revolve(meridian, meridianWeights, degreeU: 2, "SPHERICAL_SURF");
    }

    /// <summary>A quarter of the minor circle revolved through a quarter turn about the torus axis.</summary>
    private static BSplineSurfaceWithKnots CreateExactRationalTorusPatch(double majorRadius, double minorRadius)
    {
        Point3D[] minorArc =
        [
            new(majorRadius + minorRadius, 0d, 0d),
            new(majorRadius + minorRadius, 0d, minorRadius),
            new(majorRadius, 0d, minorRadius)
        ];
        double[] minorWeights = [1d, ArcWeight, 1d];
        return Revolve(minorArc, minorWeights, degreeU: 2, "TOROIDAL_SURF");
    }

    /// <summary>Revolves a profile in the xz plane through a quarter turn about z as an exact rational surface.</summary>
    private static BSplineSurfaceWithKnots Revolve(IReadOnlyList<Point3D> profile, IReadOnlyList<double> profileWeights, int degreeU,
        string surfaceForm, bool fullTurn = false, bool closedProfile = false, Func<Point3D, Point3D>? transform = null)
    {
        (double X, double Y)[] sweep = fullTurn
            ? [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1), (1, 0)]
            : [(1, 0), (1, 1), (0, 1)];
        var controlPoints = profile
            .Select(point => (IReadOnlyList<Point3D>)sweep.Select(xy =>
            {
                var revolved = new Point3D(point.X * xy.X, point.X * xy.Y, point.Z);
                return transform?.Invoke(revolved) ?? revolved;
            }).ToArray())
            .ToArray();
        var weights = profileWeights
            .Select(weight => (IReadOnlyList<double>)Enumerable.Range(0, sweep.Length).Select(i => i % 2 == 0 ? weight : weight * ArcWeight).ToArray())
            .ToArray();

        return new BSplineSurfaceWithKnots(
            degreeU: degreeU,
            degreeV: 2,
            controlPoints: controlPoints,
            surfaceForm: surfaceForm,
            uClosed: closedProfile,
            vClosed: fullTurn,
            selfIntersect: false,
            knotMultiplicitiesU: closedProfile ? [3, 2, 2, 2, 3] : [degreeU + 1, degreeU + 1],
            knotMultiplicitiesV: fullTurn ? [3, 2, 2, 2, 3] : [3, 3],
            knotValuesU: closedProfile ? [0d, 1d, 2d, 3d, 4d] : [0d, 1d],
            knotValuesV: fullTurn ? [0d, 1d, 2d, 3d, 4d] : [0d, 1d],
            knotSpec: "PIECEWISE_BEZIER_KNOTS",
            weights: weights);
    }

    private static IReadOnlyList<Point3D> QuarterArcRing(double radius, double z)
        => [new Point3D(radius, 0d, z), new Point3D(radius, radius, z), new Point3D(0d, radius, z)];

    private static IReadOnlyList<double> ArcWeights() => [1d, ArcWeight, 1d];

}
