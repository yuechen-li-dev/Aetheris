using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Intersections;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Tests.Geometry;

public sealed class SurfacePairCurveTests
{
    private static Direction3D D(double x, double y, double z) => Direction3D.Create(new(x, y, z));
    private static SurfaceField Tube(Direction3D axis, double radius, Direction3D x) => new(SurfaceGeometry.FromCylinder(new(Point3D.Origin, axis, radius, x)));

    private static void OnBoth(SurfacePairCurve.Span span, SurfaceField a, SurfaceField b, double within)
    {
        for (var i = 0; i <= 977; i++)
        {
            var p = SurfacePairCurve.Evaluate(span.Curve, span.Interval.Start + (span.Interval.End - span.Interval.Start) * i / 977);
            Assert.True(a.DistanceAt(p) <= within && b.DistanceAt(p) <= within, $"{i}: {a.DistanceAt(p):G3} {b.DistanceAt(p):G3}");
        }
    }

    [Fact]
    public void APlaneCutsACylinderInAnExactEllipse()
    {
        var tube = Tube(D(0, 0, 1), 5, D(1, 0, 0)); var n = D(0, 1, 1); var cut = new SurfaceField(SurfaceGeometry.FromPlane(new(Point3D.Origin, n, D(1, 0, 0))));
        Point3D At(double u) => new(5 * double.Cos(u), 5 * double.Sin(u), -5 * double.Sin(u));
        var span = SurfacePairCurve.Between(tube, cut, At(.2), At(2.9), s => At(.2 + 2.7 * s))!.Value;
        Assert.Equal(CurveGeometryKind.Ellipse3, span.Curve.Kind);
        OnBoth(span, tube, cut, 1e-12);
        Assert.True((SurfacePairCurve.Evaluate(span.Curve, span.Interval.Start) - At(.2)).Length < 1e-12);
        // The same ends the long way round are another curve, and the guide is what says so.
        var back = SurfacePairCurve.Between(tube, cut, At(.2), At(2.9), s => At(.2 - (double.Tau - 2.7) * s))!.Value;
        Assert.Equal(double.Tau, span.Interval.End - span.Interval.Start + back.Interval.End - back.Interval.Start, 9);
    }

    [Fact]
    public void CrossingTubesOfDifferentSizeAreTracedWithinTolerance()
    {
        var wide = Tube(D(0, 0, 1), 5, D(1, 0, 0)); var thin = Tube(D(1, 0, 0), 3, D(0, 1, 0));
        Point3D At(double u) => new(double.Sqrt(25 - 9 * double.Cos(u) * double.Cos(u)), 3 * double.Cos(u), 3 * double.Sin(u));
        var span = SurfacePairCurve.Between(wide, thin, At(0), At(0), s => At(double.Tau * s))!.Value;
        Assert.Equal(CurveGeometryKind.BSpline3, span.Curve.Kind);
        OnBoth(span, wide, thin, 1.5e-6);
    }

    [Fact]
    public void AMitreOfTwoEqualRoundsIsFoundAlthoughTheyTouchAtItsEnd()
    {
        // Equal tubes cross in two ellipses that meet where both touch the plane z = 4.
        var a = Tube(D(1, 0, 0), 4, D(0, 1, 0)); var b = Tube(D(0, 1, 0), 4, D(1, 0, 0));
        Point3D At(double u) => new(4 * double.Sin(u), 4 * double.Sin(u), 4 * double.Cos(u));
        var span = SurfacePairCurve.Between(a, b, At(0), At(1.4), s => At(1.4 * s))!.Value;
        OnBoth(span, a, b, 1.5e-6);
    }

    [Fact]
    public void SurfacesThatOnlyTouchGiveNoCurve()
    {
        var tube = Tube(D(0, 0, 1), 5, D(1, 0, 0)); var wall = new SurfaceField(SurfaceGeometry.FromPlane(new(new(5, 0, 0), D(1, 0, 0), D(0, 1, 0))));
        Assert.Null(SurfacePairCurve.Between(tube, wall, new(5, 0, 0), new(5, 0, 9), s => new(5, 0, 9 * s)));
    }

    [Fact]
    public void ATorusFrameIsSquareForAnyReferenceDirection()
    {
        var torus = new TorusSurface(Point3D.Origin, D(0, 0, 1), 6, 2, D(1, 0, .5));
        Assert.Equal(0, torus.XAxis.ToVector().Dot(torus.Axis.ToVector()), 15);
        Assert.Equal(0, torus.DistanceToSurface(torus.Evaluate(.7, 1.9)), 12);
    }
}
