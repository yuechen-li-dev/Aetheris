using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static class RuledBoundaryLoft
{
    private const double FitTolerance = 5e-8;
    private static readonly ParameterInterval UnitInterval = new(0, 1);
    internal readonly record struct Differential(Point3D Point, Vector3D Velocity, Vector3D Acceleration);
    internal sealed record FittedRail(Point3D[] Stock, Point3D[] Offset, double[] Knots, int[] Multiplicities);

    internal static FittedRail? Fit(Func<double, Differential> sample, Vector3D axis, double offset, double offsetRate = 0d)
    {
        var stock = new List<Point3D>();
        var shifted = new List<Point3D>();
        var knots = new List<double> { 0d };
        if (!Append(0, 1, 0)) return null;
        var mult = Enumerable.Repeat(3, knots.Count).ToArray();
        mult[0] = mult[^1] = 4;
        return new(stock.ToArray(), shifted.ToArray(), knots.ToArray(), mult);

        (Point3D Point, Vector3D Slope, Point3D Shifted, Vector3D ShiftedSlope)? At(double t)
        {
            var (p, velocity, acceleration) = sample(t);
            var speed = velocity.Length;
            if (!(speed > 1e-9)) return null;
            var tangent = velocity * (1d / speed);
            var normal = tangent.Cross(axis);
            var localOffset = offset + offsetRate * t;
            var change = (acceleration - tangent * tangent.Dot(acceleration)).Cross(axis) * (localOffset / speed);
            var shiftedSlope = velocity + change + normal * offsetRate;
            return shiftedSlope.Dot(velocity) > 0d ? (p, velocity, p + normal * localOffset, shiftedSlope) : null;
        }

        bool Append(double from, double to, int depth)
        {
            if (At(from) is not { } a || At(to) is not { } b) return false;
            var scale = (to - from) / 3;
            Point3D[] lower = [a.Point, a.Point + a.Slope * scale, b.Point - b.Slope * scale, b.Point];
            Point3D[] upper = [a.Shifted, a.Shifted + a.ShiftedSlope * scale, b.Shifted - b.ShiftedSlope * scale, b.Shifted];
            foreach (var t in new[] { 0.25d, 0.5d, 0.75d })
            {
                if (At(from + (to - from) * t) is not { } wanted) return false;
                if ((Bezier(lower, t) - wanted.Point).Length <= FitTolerance && (Bezier(upper, t) - wanted.Shifted).Length <= FitTolerance) continue;
                var mid = (from + to) / 2;
                return depth < 9 && Append(from, mid, depth + 1) && Append(mid, to, depth + 1);
            }
            if (stock.Count == 0) { stock.Add(lower[0]); shifted.Add(upper[0]); }
            stock.AddRange(lower.Skip(1));
            shifted.AddRange(upper.Skip(1));
            knots.Add(to);
            return true;
        }
    }

    private static Point3D Bezier(Point3D[] control, double t)
    {
        var s = 1 - t;
        return control[0] + (control[1] - control[0]) * (3 * s * s * t)
            + (control[2] - control[0]) * (3 * s * t * t) + (control[3] - control[0]) * (t * t * t);
    }

    private static BoundaryUse Use(BoundaryEdge edge, bool reversed, SurfaceParameterPoint a, SurfaceParameterPoint b) =>
        new(edge, reversed, PcurveGeometry.Line(edge.Interval, a, b));
    internal static BoundaryEdge Line(Point3D a, Point3D b) => new(null,
        CurveGeometry.FromLine(new(a, Direction3D.Create(b - a))), new(0, (b - a).Length), a, b);

    internal static BoundaryEdge SplineEdge(string? name, Point3D[] controls, double[] knots, int[] multiplicities, int degree) =>
        new(name, CurveGeometry.FromBSpline(new(degree, controls, multiplicities, knots, "UNSPECIFIED", false, false, "UNSPECIFIED")),
            UnitInterval, controls[0], controls[^1]);

    internal static BoundaryComposeFace Strip(string name, string trace, BoundaryEdge low, BoundaryEdge high,
        BoundaryEdge start, BoundaryEdge end, bool reversed = false)
    {
        var a = low.Curve.BSpline3!.Value;
        var b = high.Curve.BSpline3!.Value;
        var first = new RuledBoundary.BSpline(name + ".First", a);
        var second = new RuledBoundary.BSpline(name + ".Second", b);
        var loft = RuledSurfaceLowering.Lower(new(name, RuledConstructionKind.RuledTransition, first, second,
            new(first.StableId, trace, "first-rail"), new(second.StableId, trace, "second-rail")));
        if (loft.Patch is not { MaterializationKind: SurfaceMaterializationKind.ExactPolynomialBSpline } patch)
            throw new InvalidOperationException("Ruled faces with shared spline parameters require exact compatible loft supports.");
        return RectangularPatch(name, trace, patch.ExactSurface, low, high, start, end, reversed);
    }

    internal static BoundaryComposeFace RectangularPatch(string name, string trace, SurfaceGeometry surface,
        BoundaryEdge low, BoundaryEdge high, BoundaryEdge start, BoundaryEdge end, bool reversed = false)
    {
        BoundaryUse[] trim = [Use(low, false, new(0, 0), new(1, 0)), Use(end, false, new(1, 0), new(1, 1)),
            Use(high, true, new(0, 1), new(1, 1)), Use(start, true, new(0, 0), new(0, 1))];
        if (reversed) trim = trim.Reverse().Select(use => use with { Reversed = !use.Reversed }).ToArray();
        return new(name, trace, surface, [], trim, ReverseSurface: reversed);
    }
}
