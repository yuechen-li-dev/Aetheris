using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using static Aetheris.Kernel.Firmament.Materializer.RuledBoundaryLoft;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static class SectionBoundaryLoft
{
    private static readonly Direction3D XAxis = Direction3D.Create(new(1, 0, 0));
    private static readonly Direction3D ZAxis = Direction3D.Create(new(0, 0, 1));
    private const double Tolerance = BoundaryComposePlanner.LinearTolerance;

    internal static BoundaryComposePlan? HollowRectangle(string name, double from, double to,
        (double X, double Y) rear, (double X, double Y) front, double thickness, out string? error)
    {
        var height = to - from;
        if (!double.IsFinite(height) || height <= Tolerance || !double.IsFinite(thickness) || thickness <= Tolerance)
        {
            error = "Use increasing elevations and a positive normal thickness.";
            return null;
        }
        // Moving the plane x - slope*z = c by its normal distance moves
        // the intercept by thickness * |(1, 0, -slope)|. Y slopes independently.
        var dx = thickness * double.Hypot(1, (front.X - rear.X) / height);
        var dy = thickness * double.Hypot(1, (front.Y - rear.Y) / height);
        if (!(double.Min(rear.X, front.X) > dx + Tolerance && double.Min(rear.Y, front.Y) > dy + Tolerance))
        {
            error = "The normal wall thickness closes the rectangular bore.";
            return null;
        }
        var faces = new List<BoundaryComposeFace>();
        var outside = Walls("Outside", 0, 0, false);
        var inside = Walls("Inside", dx, dy, true);
        faces.Add(PlanarFace(name + ".Bottom", name, outside.Bottom[0].Start, Direction3D.Create(new(0, 0, -1)), XAxis,
            Reverse(outside.Bottom)) with { SecondTrim = Reverse(inside.Bottom) });
        faces.Add(PlanarFace(name + ".Top", name, outside.Top[0].Start, ZAxis, XAxis,
            Forward(outside.Top)) with { SecondTrim = Forward(inside.Top) });
        error = null;
        return new(name, faces);

        static BoundaryUse[] Reverse(BoundaryEdge[] edges) => edges.Reverse().Select(edge => edge.Backward).ToArray();
        static BoundaryUse[] Forward(BoundaryEdge[] edges) => edges.Select(edge => edge.Forward).ToArray();
        (BoundaryEdge[] Bottom, BoundaryEdge[] Top) Walls(string role, double insetX, double insetY, bool reverse)
        {
            Point3D[] Corners((double X, double Y) half, double z)
            {
                var x = half.X - insetX;
                var y = half.Y - insetY;
                Point3D[] ring = [new(-x, -y, z), new(x, -y, z), new(x, y, z), new(-x, y, z)];
                if (reverse) Array.Reverse(ring);
                return ring;
            }
            var a = Corners(rear, from);
            var b = Corners(front, to);
            var rails = a.Zip(b, Line).ToArray();
            var lower = new BoundaryEdge[4];
            var upper = new BoundaryEdge[4];
            for (var i = 0; i < 4; i++)
            {
                var next = (i + 1) % 4;
                lower[i] = Line(a[i], a[next]);
                upper[i] = Line(b[i], b[next]);
                var along = a[next] - a[i];
                faces.Add(PlanarFace(name + "." + role + (i + 1), name, a[i],
                    Direction3D.Create(along.Cross(b[i] - a[i])), Direction3D.Create(along),
                    [lower[i].Forward, rails[next].Forward, upper[i].Backward, rails[i].Backward]));
            }
            return (lower, upper);
        }
    }

    internal static BoundaryComposePlan? Twist(string name, double from, double to,
        double rearHalfX, double rearHalfY, double frontHalfX, double frontHalfY,
        double radians, out string? error)
    {
        var minHalf = new[] { rearHalfX, rearHalfY, frontHalfX, frontHalfY }.Min();
        if (!double.IsFinite(to - from) || to - from <= Tolerance || !double.IsFinite(minHalf) || minHalf <= Tolerance
            || !double.IsFinite(radians) || double.Abs(radians) > double.Tau)
        {
            error = "Use increasing elevations, positive section dimensions and a turn of at most 360 degrees.";
            return null;
        }
        var a = new Vector3D(rearHalfX, rearHalfY, 0);
        var b = new Vector3D(frontHalfX, frontHalfY, 0);
        var angle = double.Abs(radians);
        // For a linearly changing radius vector rotated by a linear angle,
        // bound the fourth derivative of every rail before fitting cubics.
        var fourth = double.Max(a.Length, b.Length) * double.Pow(angle, 4) + 4 * (b - a).Length * double.Pow(angle, 3);
        var tolerance = double.Min(1e-6, minHalf * 1e-5);
        var count = double.Ceiling(double.Max(1, double.Pow(fourth / (384 * tolerance), 0.25)));
        if (!double.IsFinite(count) || count > 512)
        {
            error = "The rotating section exceeds the polynomial rail fitting budget.";
            return null;
        }
        var signs = new (double X, double Y)[] { (-1, -1), (1, -1), (1, 1), (-1, 1) };
        var rails = signs.Select((s, index) => FitRail(name + ".Corner" + (index + 1), (int)count, t =>
        {
            var (sin, cos) = double.SinCos(radians * t);
            var dx = s.X * (frontHalfX - rearHalfX);
            var dy = s.Y * (frontHalfY - rearHalfY);
            var x = s.X * rearHalfX + dx * t;
            var y = s.Y * rearHalfY + dy * t;
            var rotatedX = x * cos - y * sin;
            var rotatedY = x * sin + y * cos;
            return (new Point3D(rotatedX, rotatedY, from + (to - from) * t),
                new Vector3D(dx * cos - dy * sin - radians * rotatedY, dx * sin + dy * cos + radians * rotatedX, to - from));
        })).ToArray();
        error = null;
        return CloseRails(name, rails);
    }

    internal static BoundaryComposePlan? Guided(string name, IReadOnlyList<(string Name, Point3D[] Controls)> corners,
        Point3D? apex, out string? error)
    {
        // Four cubic guides share their height law and describe a
        // counterclockwise axis-aligned rectangle at each parameter.
        var sw = corners[0].Controls;
        var se = corners[1].Controls;
        var ne = corners[2].Controls;
        var nw = corners[3].Controls;
        var width = new double[4];
        var depth = new double[4];
        for (var i = 0; i < 4; i++)
        {
            if (sw[i].Z != se[i].Z || sw[i].Z != ne[i].Z || sw[i].Z != nw[i].Z
                || sw[i].X != nw[i].X || se[i].X != ne[i].X
                || sw[i].Y != se[i].Y || nw[i].Y != ne[i].Y
                || i > 0 && !(sw[i].Z - sw[i - 1].Z > Tolerance))
            {
                error = "The four cubic rails must share increasing Z controls and run in the order SW, SE, NE, NW.";
                return null;
            }
            width[i] = se[i].X - sw[i].X;
            depth[i] = nw[i].Y - sw[i].Y;
        }
        if (apex is { } point && corners.Any(corner => corner.Controls[^1] != point)
            || !HasPositiveSpan(width, apex.HasValue) || !HasPositiveSpan(depth, apex.HasValue))
        {
            error = "The section must retain positive width and depth, with collapse permitted only at the declared front point.";
            return null;
        }
        var rails = corners.Select(corner => SplineEdge(corner.Name, corner.Controls, [0, 1], [4, 4], 3)).ToArray();
        error = null;
        return CloseRails(name, rails, apex.HasValue);
    }

    internal static BoundaryComposePlan? Convex(string name, double from, double to, double halfX, double halfY, double radius,
        out string? error)
    {
        const double quarter = double.Pi / 2;
        if (!double.IsFinite(to - from) || to - from <= Tolerance || !(halfX > Tolerance) || !(halfY > Tolerance)
            || !(radius > Tolerance))
        {
            error = "The rectangle, circle and loft elevation difference must be positive.";
            return null;
        }
        // Interpolation remainder for the whole angular rail. The disk rim
        // stays a circle; only the oblique cone's support needs this fit.
        var count = double.Ceiling(double.Max(1, quarter * double.Pow(radius / (384 * 5e-8), 0.25)));
        if (!double.IsFinite(count) || count > 512)
        {
            error = "The circle exceeds the polynomial cone fitting budget.";
            return null;
        }
        Point3D[] bottom = [new(-halfX, -halfY, from), new(halfX, -halfY, from),
            new(halfX, halfY, from), new(-halfX, halfY, from)];
        Vector3D[] directions = [new(0, -1, 0), new(1, 0, 0), new(0, 1, 0), new(-1, 0, 0)];
        var center = new Point3D(0, 0, to);
        var top = directions.Select(direction => center + direction * radius).ToArray();
        var floor = new BoundaryEdge[4];
        var before = new BoundaryEdge[4];
        var after = new BoundaryEdge[4];
        var arcs = new BoundaryEdge[4];
        for (var i = 0; i < 4; i++)
        {
            var previous = (i + 3) % 4;
            floor[i] = Line(bottom[i], bottom[(i + 1) % 4]);
            before[i] = Line(bottom[i], top[previous]);
            after[i] = Line(bottom[i], top[i]);
            arcs[i] = new(name + ".Rim" + (i + 1),
                CurveGeometry.FromCircle(new Circle3Curve(center, ZAxis, radius, Direction3D.Create(directions[previous]))),
                new(0, quarter), top[previous], top[i]);
        }
        var faces = new List<BoundaryComposeFace>(10);
        for (var i = 0; i < 4; i++)
        {
            var next = (i + 1) % 4;
            var planeNormal = Direction3D.Create((bottom[next] - bottom[i]).Cross(top[i] - bottom[i]));
            faces.Add(PlanarFace(name + ".Flat" + (i + 1), name, bottom[i], planeNormal,
                Direction3D.Create(bottom[next] - bottom[i]), [floor[i].Forward, before[next].Forward, after[i].Backward]));

            var rim = arcs[i];
            var circle = rim.Curve.Circle3!.Value;
            var fitting = FitRail(null, (int)count, t =>
            {
                var point = t == 0 ? rim.Start : t == 1 ? rim.End : circle.Evaluate(quarter * t);
                return (point, ZAxis.ToVector().Cross(point - center) * quarter);
            }).Curve.BSpline3!.Value;
            var apex = bottom[i];
            var support = SurfaceGeometry.FromBSplineSurfaceWithKnots(new BSplineSurfaceWithKnots(3, 1,
                fitting.ControlPoints.Select(point => (IReadOnlyList<Point3D>)[apex, point]).ToArray(),
                "RULED_SURFACE", false, false, false, fitting.KnotMultiplicities, [2, 2],
                fitting.KnotValues, [0, 1], "UNSPECIFIED"));
            faces.Add(new(name + ".Corner" + (i + 1), name, support, [],
            [
                ChartUse(after[i], false, new(1, 0), new(1, 1)),
                ChartUse(rim, true, new(0, 1), new(1, 1)),
                ChartUse(before[i], true, new(0, 0), new(0, 1)),
            ]));
        }
        faces.Add(PlanarFace(name + ".Bottom", name, bottom[0], Direction3D.Create(new(0, 0, -1)), XAxis,
            floor.Reverse().Select(edge => edge.Backward).ToArray()));
        faces.Add(PlanarFace(name + ".Top", name, center, ZAxis, XAxis, arcs.Select(edge => edge.Forward).ToArray()));
        error = null;
        return new(name, faces);
    }

    private static bool HasPositiveSpan(double[] c, bool collapse)
    {
        if (!(c[0] > Tolerance) || (collapse ? c[3] != 0 || !(c[2] > Tolerance) : !(c[3] > Tolerance)))
            return false;
        // The extrema of a cubic Bézier width are the roots of its derivative.
        var a = c[3] - 3 * c[2] + 3 * c[1] - c[0];
        var b = 2 * (c[2] - 2 * c[1] + c[0]);
        var d = c[1] - c[0];
        if (a == 0) return b == 0 || PositiveAt(-d / b);
        var discriminant = b * b - 4 * a * d;
        if (discriminant < 0) return true;
        var q = -0.5 * (b + double.CopySign(double.Sqrt(discriminant), b));
        return q == 0 ? PositiveAt(-b / (2 * a)) : PositiveAt(q / a) && PositiveAt(d / q);

        bool PositiveAt(double t)
        {
            if (t <= 0 || t >= 1) return true;
            var s = 1 - t;
            return s * s * s * c[0] + 3 * s * s * t * c[1] + 3 * s * t * t * c[2] + t * t * t * c[3] > Tolerance;
        }
    }

    private static BoundaryEdge FitRail(string? name, int spanCount, Func<double, (Point3D Point, Vector3D Tangent)> evaluate)
    {
        // Unit-interval clamped cubic Hermite segments share a common knot basis.
        var knots = Enumerable.Range(0, spanCount + 1).Select(i => (double)i / spanCount).ToArray();
        var multiplicities = Enumerable.Repeat(3, knots.Length).ToArray();
        multiplicities[0] = multiplicities[^1] = 4;
        var (previous, previousTangent) = evaluate(0);
        var controls = new List<Point3D>(3 * spanCount + 1) { previous };
        for (var i = 1; i <= spanCount; i++)
        {
            var (point, tangent) = evaluate(knots[i]);
            var third = (knots[i] - knots[i - 1]) / 3;
            controls.Add(previous + previousTangent * third);
            controls.Add(point - tangent * third);
            controls.Add(point);
            previous = point;
            previousTangent = tangent;
        }
        return SplineEdge(name, controls.ToArray(), knots, multiplicities, 3);
    }

    private static BoundaryComposePlan CloseRails(string name, IReadOnlyList<BoundaryEdge> rails, bool collapse = false)
    {
        var floor = new BoundaryEdge[rails.Count];
        var roof = new BoundaryEdge[rails.Count];
        var faces = new List<BoundaryComposeFace>(rails.Count + 2);
        for (var i = 0; i < rails.Count; i++)
        {
            var next = (i + 1) % rails.Count;
            floor[i] = Line(rails[i].Start, rails[next].Start);
            var face = name + ".Side" + (i + 1);
            if (collapse)
                faces.Add(GuidedApexFace(face, name, rails[i], rails[next], floor[i]));
            else
            {
                roof[i] = Line(rails[i].End, rails[next].End);
                faces.Add(Strip(face, name, rails[i], rails[next], floor[i], roof[i], reversed: true));
            }
        }
        faces.Add(PlanarFace(name + ".Bottom", name, floor[0].Start, Direction3D.Create(new(0, 0, -1)), XAxis,
            floor.Reverse().Select(edge => edge.Backward).ToArray()));
        if (!collapse)
            faces.Add(PlanarFace(name + ".Top", name, roof[0].Start, ZAxis, XAxis, roof.Select(edge => edge.Forward).ToArray()));
        return new(name, faces);
    }

    private static BoundaryComposeFace GuidedApexFace(string name, string trace, BoundaryEdge left, BoundaryEdge right, BoundaryEdge floor)
    {
        var a = left.Curve.BSpline3!.Value;
        var b = right.Curve.BSpline3!.Value;
        // U crosses the section; it collapses at the apex (V = 1).
        var support = new BSplineSurfaceWithKnots(1, 3, [a.ControlPoints, b.ControlPoints],
            "RULED_SURFACE", false, false, false, [2, 2], [4, 4], [0, 1], [0, 1], "UNSPECIFIED");
        BoundaryUse[] trim = [
            ChartUse(floor, false, new(0, 0), new(1, 0)),
            ChartUse(right, false, new(1, 0), new(1, 1)),
            ChartUse(left, true, new(0, 0), new(0, 1)),
        ];
        return new(name, trace, SurfaceGeometry.FromBSplineSurfaceWithKnots(support), [], trim);
    }

    private static BoundaryUse ChartUse(BoundaryEdge edge, bool reverse, SurfaceParameterPoint a, SurfaceParameterPoint b) =>
        new(edge, reverse, PcurveGeometry.Line(edge.Interval, a, b));

    private static BoundaryComposeFace PlanarFace(string name, string trace, Point3D origin,
        Direction3D normal, Direction3D reference, IReadOnlyList<BoundaryUse> loop) =>
        new(name, trace, SurfaceGeometry.FromPlane(new PlaneSurface(origin, normal, reference)), [], loop);
}
