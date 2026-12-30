using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Tests.Brep;

/// <summary>Volume, area and centroid by the divergence theorem over exact surfaces and trims, against closed forms.</summary>
public sealed class BrepBoundaryVolumeTests
{
    private static BrepBody Traced(Aetheris.Kernel.Core.Results.KernelResult<BrepBody> built)
    {
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        var body = built.Value;
        // Primitives carry no pcurves; the trims are recovered from their edges as an import would.
        if (body.Topology.Coedges.Any(coedge => !body.Bindings.TryGetPcurveBinding(coedge.Id, out _)))
            Assert.True(BrepPcurveRecovery.Populate(body.Topology, body.Geometry, body.Bindings).IsSuccess);
        return body;
    }

    private static BrepBoundaryMassProperties Measure(BrepBody body)
    {
        Assert.True(BrepBoundaryVolume.TryEvaluate(body, body.Topology.Faces.Select(face => face.Id), out var properties, out var reason), reason);
        return properties;
    }

    private static void Near(double expected, double actual, double relative = 1e-11)
        => Assert.True(double.Abs(actual - expected) <= relative * double.Abs(expected), $"expected {expected:R}, got {actual:R}");

    [Fact]
    public void Box()
    {
        var body = Traced(BrepPrimitives.CreateBox(4, 6, 9));
        var properties = Measure(body);
        Near(4 * 6 * 9, properties.Volume);
        Near(2 * (4 * 6 + 6 * 9 + 4 * 9), properties.Area);
        AssertCentroid(body, properties);
    }

    [Fact]
    public void Cylinder()
    {
        var body = Traced(BrepPrimitives.CreateCylinder(3, 7));
        var properties = Measure(body);
        Near(double.Pi * 9 * 7, properties.Volume);
        // Halfway between the two rims' centres.
        var centres = body.Geometry.Curves.Select(pair => pair.Value).Where(curve => curve.Circle3 is not null)
            .Select(curve => curve.Circle3!.Value.Center).Distinct().ToArray();
        Assert.Equal(2, centres.Length);
        var middle = new Aetheris.Kernel.Core.Math.Point3D((centres[0].X + centres[1].X) / 2, (centres[0].Y + centres[1].Y) / 2, (centres[0].Z + centres[1].Z) / 2);
        Assert.True((properties.Centroid - middle).Length <= 1e-10, $"centroid {properties.Centroid} against {middle}");
        Near(2 * double.Pi * 9 + 2 * double.Pi * 3 * 7, properties.Area);
    }

    [Fact]
    public void Sphere()
    {
        var properties = Measure(Traced(BrepPrimitives.CreateSphere(5)));
        Near(4d / 3d * double.Pi * 125, properties.Volume);
        Near(4 * double.Pi * 25, properties.Area);
    }

    [Fact]
    public void Torus()
    {
        var properties = Measure(Traced(BrepPrimitives.CreateTorus(10, 2)));
        Near(2 * double.Pi * double.Pi * 10 * 4, properties.Volume);
        Near(4 * double.Pi * double.Pi * 10 * 2, properties.Area);
    }

    [Fact]
    public void EllipsoidRoundTripRecoversAllOctantArcs()
    {
        var exported = Step242Exporter.ExportBody(EllipsoidPrimitive.Create(18, 12, 25).Value);
        Assert.True(exported.IsSuccess);
        var imported = Step242Importer.ImportBody(exported.Value);
        Assert.True(imported.IsSuccess);
        Assert.All(imported.Value.Bindings.PcurveBindings, trace =>
        {
            Assert.Equal(PcurveGeometryKind.Line, trace.Pcurve.Kind);
            Assert.Equal("AnalyticClosedForm", trace.Qualification!.RecoveryMethod);
            Assert.Equal(0, trace.Qualification.LiftSamples);
        });
        Assert.Equal(24, imported.Value.Bindings.PcurveBindings.Count());
        var properties = Measure(imported.Value);
        Near(4d / 3 * double.Pi * 18 * 12 * 25, properties.Volume);
        Assert.InRange((properties.Centroid - Point3D.Origin).Length, 0, 1e-10);
    }

    [Fact]
    public void RepeatedQuadraturePanelsPreserveTheVolumeAndMomentsOfAMultiSpanBox()
    {
        var box = Traced(BrepPrimitives.CreateBox(4, 6, 9));
        var geometry = new BrepGeometryStore();
        foreach (var (id, value) in box.Geometry.Curves) geometry.AddCurve(id, value);
        // Retain the planar UV traces. Replace each support with the same
        // mapping over several nonuniform spans, traversed in both directions.
        double[] knots = [-16, -3, -1, 0, 1, 3, 16];
        int[] multiplicities = [2, 1, 1, 1, 1, 1, 2];
        foreach (var (id, value) in box.Geometry.Surfaces)
        {
            var plane = value.Plane!.Value;
            var net = knots.Select(u => (IReadOnlyList<Point3D>)knots.Select(v => plane.Evaluate(u, v)).ToArray()).ToArray();
            geometry.AddSurface(id, SurfaceGeometry.FromBSplineSurfaceWithKnots(new(1, 1, net, "UNSPECIFIED",
                false, false, false, multiplicities, multiplicities, knots, knots, "UNSPECIFIED")));
        }
        var spline = Measure(new(box.Topology, geometry, box.Bindings));
        var analytic = Measure(box);
        Near(analytic.Volume, spline.Volume);
        Near(analytic.Area, spline.Area);
        Assert.InRange((spline.Centroid - analytic.Centroid).Length, 0, 1e-10);
    }

    [Fact]
    public void LongSplineSignPassMatchesTheFullPrimitiveUnderBothOrientations()
    {
        var box = Traced(BrepPrimitives.CreateBox(4, 6, 9));
        var geometry = new BrepGeometryStore();
        foreach (var (id, curve) in box.Geometry.Curves) geometry.AddCurve(id, curve);
        double[] u = [-16, 16];
        double[] v = Enumerable.Range(-16, 33).Select(i => (double)i).ToArray();
        var multiplicity = v.Select(k => double.Abs(k) == 16 ? 2 : 1).ToArray();
        foreach (var (id, surface) in box.Geometry.Surfaces)
        {
            var plane = surface.Plane!.Value;
            var net = u.Select(s => (IReadOnlyList<Point3D>)v.Select(t => plane.Evaluate(s, t)).ToArray()).ToArray();
            geometry.AddSurface(id, SurfaceGeometry.FromBSplineSurfaceWithKnots(new(1, 1, net, "UNSPECIFIED",
                false, false, false, [2, 2], multiplicity, u, v, "UNSPECIFIED")));
        }
        var body = new BrepBody(box.Topology, geometry, box.Bindings);
        foreach (var face in body.Topology.Faces)
        foreach (var aligned in new[] { false, true })
        {
            Assert.True(BrepBoundaryVolume.TryFaceTerm(body, face.Id, aligned, out var full, out _));
            Assert.True(BrepBoundaryVolume.TryFaceTerm(body, face.Id, aligned, 1e-6, out var sign, out var reason,
                out _, orientationSign: true), reason);
            Near(full.Share, sign.Share);
            Near(full.ParameterArea, sign.ParameterArea);
            Near(full.Area, sign.Area);
            Assert.Equal(full.AgainstLoops, sign.AgainstLoops);
        }
    }

    [Fact]
    public void RevolvedSplineDirectrixIntegratesAClosedCylinder()
    {
        var original = Traced(BrepPrimitives.CreateCylinder(3, 7));
        var side = Assert.Single(original.Geometry.Surfaces, s => s.Value.Cylinder.HasValue);
        var cylinder = side.Value.Cylinder!.Value;
        var axis = cylinder.Axis.ToVector();
        var start = cylinder.Origin + cylinder.XAxis.ToVector() * cylinder.Radius;
        // Degree-elevated axial line, with the same parameter as the cylinder's ruling.
        var curve = new BSpline3Curve(2, [start, start + axis * 3.5, start + axis * 7],
            [3, 3], [0d, 7d], "UNSPECIFIED", false, false, "UNSPECIFIED");
        var geometry = new BrepGeometryStore();
        foreach (var (id, value) in original.Geometry.Curves) geometry.AddCurve(id, value);
        foreach (var (id, value) in original.Geometry.Surfaces)
            geometry.AddSurface(id, id == side.Key
                ? SurfaceGeometry.FromSurfaceOfRevolution(new(CurveGeometry.FromBSpline(curve), cylinder.Origin, cylinder.Axis))
                : value);
        var properties = Measure(new(original.Topology, geometry, original.Bindings));
        var analytic = Measure(original);
        Near(analytic.Volume, properties.Volume);
        Near(analytic.Area, properties.Area);
        Assert.InRange((analytic.Centroid - properties.Centroid).Length, 0, 1e-10);
    }

    [Fact]
    public void ExactMassPropertiesUseTheBoundaryIntegralWhereNoRecognizerApplies()
    {
        var body = Traced(BrepPrimitives.CreateTorus(10, 2));
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var result));
        Assert.Equal("ExactBoundaryIntegral", result.EvaluationMethod);
        Assert.True(result.IsAuthoritativeForVolumeAssertion);
        Near(2 * double.Pi * double.Pi * 10 * 4, result.AbsoluteVolume);
        Assert.NotNull(result.ErrorBound);
    }

    [Fact]
    public void AFaceTurnedOnAnOpenSurfaceKeepsItsRegionAndTurnsItsShare()
    {
        var body = Traced(BrepPrimitives.CreateBox(1, 2, 3));
        var face = body.Topology.Faces.First().Id;
        body.Bindings.TryGetFaceBinding(face, out var binding);
        Assert.True(BrepBoundaryVolume.TryFaceTerm(body, face, out var own, out _));
        Assert.True(BrepBoundaryVolume.TryFaceTerm(body, face, !binding.Orientation.IsAlignedWithSurface, out var turned, out _));
        Near(-own.Share, turned.Share, 1e-12);
        Near(own.Area, turned.Area, 1e-12);
        Assert.NotEqual(own.AgainstLoops, turned.AgainstLoops);
    }

    /// <summary>Against the tessellated estimate, which places it independently to a fraction of its chord.</summary>
    private static void AssertCentroid(BrepBody body, BrepBoundaryMassProperties properties)
    {
        var estimate = BrepMassProperties.Evaluate(body);
        Assert.NotNull(estimate.Centroid);
        Assert.True((properties.Centroid - estimate.Centroid!.Value).Length <= 1e-2, $"centroid {properties.Centroid} against {estimate.Centroid}");
    }
}
