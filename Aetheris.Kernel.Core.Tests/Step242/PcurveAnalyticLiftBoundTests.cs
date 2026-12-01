using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Tests.Step242;

/// <summary>The closed-form lift bound for analytic traces holds a dense sampling of the lift, on traces that lie on
/// their surface and on traces moved off it, and claims nothing where the lift has no closed form.</summary>
public sealed class PcurveAnalyticLiftBoundTests
{
    private static readonly Direction3D X = Direction3D.Create(new Vector3D(1, 0, 0));
    private static readonly Direction3D Z = Direction3D.Create(new Vector3D(0, 0, 1));

    private static double SampledMaximum(SurfaceGeometry surface, CurveGeometry curve, PcurveGeometry pcurve, ParameterInterval interval)
    {
        var maximum = 0d;
        for (var i = 0; i <= 4000; i++)
        {
            var t = interval.Start + (interval.End - interval.Start) * i / 4000d;
            var lifted = BrepPcurveValidator.Evaluate(surface, pcurve.Evaluate(t))!.Value;
            maximum = double.Max(maximum, (lifted - BrepPcurveValidator.Evaluate(curve, t)!.Value).Length);
        }
        return maximum;
    }

    private static void AssertBounds(SurfaceGeometry surface, CurveGeometry curve, PcurveGeometry pcurve, ParameterInterval interval, double exactAtMost)
    {
        Assert.True(BrepPcurveLiftBounds.TryAnalyticBound(surface, curve, pcurve, interval, out var bound));
        var sampled = SampledMaximum(surface, curve, pcurve, interval);
        Assert.True(sampled <= bound, $"sampled {sampled:R} > bound {bound:R}");
        Assert.True(bound <= double.Max(exactAtMost, 1.5 * sampled + 1e-9), $"bound {bound:R} is loose against {sampled:R}");
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(0.003d)]
    public void LineOnAPlaneIsBoundedByItsEnds(double rise)
    {
        var plane = new PlaneSurface(new Point3D(2, -1, 0), Z, X);
        var line = new Line3Curve(new Point3D(1, 2, 0), Direction3D.Create(new Vector3D(3, 4, rise)));
        var interval = new ParameterInterval(-2, 5);
        var a = line.Evaluate(interval.Start); var b = line.Evaluate(interval.End);
        var pcurve = PcurveGeometry.Line(interval, new(a.X - 2, a.Y + 1), new(b.X - 2, b.Y + 1));
        AssertBounds(SurfaceGeometry.FromPlane(plane), CurveGeometry.FromLine(line), pcurve, interval, 1e-9);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(0.002d)]
    public void CircleOnAPlaneTracedByAnEllipse(double tilt)
    {
        var plane = new PlaneSurface(new Point3D(0, 0, 0), Z, X);
        var circle = new Circle3Curve(new Point3D(4, 1, 0), Direction3D.Create(new Vector3D(0, tilt, 1)), 3, X);
        var interval = new ParameterInterval(0.4, 5.9);
        var c = circle.Center; var p0 = circle.Evaluate(0); var p90 = circle.Evaluate(double.Pi / 2);
        var pcurve = PcurveGeometry.Ellipse(interval, new(c.X, c.Y), new(p0.X - c.X, p0.Y - c.Y), new(p90.X - c.X, p90.Y - c.Y));
        AssertBounds(SurfaceGeometry.FromPlane(plane), CurveGeometry.FromCircle(circle), pcurve, interval, 1e-9);
    }

    [Theory]
    [InlineData(5d)]
    [InlineData(5.002d)]
    public void ParallelOfACylinder(double radius)
    {
        var cylinder = new CylinderSurface(new Point3D(0, 0, 0), Z, 5, X);
        var circle = new Circle3Curve(new Point3D(0, 0, 3), Z, radius, X);
        var interval = new ParameterInterval(0.3, 2.1);
        var pcurve = PcurveGeometry.Line(interval, new(0.3, 3), new(2.1, 3));
        AssertBounds(SurfaceGeometry.FromCylinder(cylinder), CurveGeometry.FromCircle(circle), pcurve, interval, 1e-9);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(0.004d)]
    public void MeridianOfATorus(double shift)
    {
        var torus = new TorusSurface(new Point3D(0, 0, 0), Z, 10, 2, X);
        var u = 0.7;
        var radial = new Vector3D(double.Cos(u), double.Sin(u), 0);
        var center = new Point3D(10 * radial.X, 10 * radial.Y, shift);
        var circle = new Circle3Curve(center, Direction3D.Create(radial.Cross(Z.ToVector())), 2, Direction3D.Create(radial));
        var interval = new ParameterInterval(-1.2, 2.5);
        var pcurve = PcurveGeometry.Line(interval, new(u, -1.2), new(u, 2.5));
        AssertBounds(SurfaceGeometry.FromTorus(torus), CurveGeometry.FromCircle(circle), pcurve, interval, 1e-9);
    }

    [Fact]
    public void NoClaimWithoutAClosedForm()
    {
        var cylinder = SurfaceGeometry.FromCylinder(new CylinderSurface(new Point3D(0, 0, 0), Z, 5, X));
        var interval = new ParameterInterval(0, 1);
        // A trace at twice the circle's angular rate, and a straight edge traced round the axis.
        var circle = CurveGeometry.FromCircle(new Circle3Curve(new Point3D(0, 0, 3), Z, 5, X));
        Assert.False(BrepPcurveLiftBounds.TryAnalyticBound(cylinder, circle, PcurveGeometry.Line(interval, new(0, 3), new(2, 3)), interval, out _));
        var line = CurveGeometry.FromLine(new Line3Curve(new Point3D(5, 0, 0), Direction3D.Create(new Vector3D(0, 1, 0))));
        Assert.False(BrepPcurveLiftBounds.TryAnalyticBound(cylinder, line, PcurveGeometry.Line(interval, new(0, 0), new(1, 0)), interval, out _));
    }
}
