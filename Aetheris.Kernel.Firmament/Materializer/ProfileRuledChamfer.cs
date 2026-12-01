using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class ProfileRuledChamfer
{
    private const double FitTolerance = 5e-8;
    private static readonly ParameterInterval UnitInterval = new(0, 1);
    private readonly record struct Differential(Point3D Point, Vector3D Velocity, Vector3D Acceleration);
    private sealed record FittedRail(Point3D[] Stock, Point3D[] Offset, double[] Knots, int[] Multiplicities);

    internal static bool Supports(ResolvedProfileLoop2D loop) => loop.Segments is [{ Geometry: LineArcFullEllipse2D }]
        || loop.Segments.Count >= 2 && loop.Segments.All(segment => segment.Geometry is LineArcCubicBezier2D);

    internal static ProfileBoundaryChamferPlanResult TryPlan(ResolvedProfile2D profile, ResolvedProfileLoop2D loop,
        ProfileBoundaryChamferTarget target, double distance)
    {
        ProfileBoundaryChamferPlanResult Fail(string detail) => new(false, null, null, target, [detail]);
        var bottom = profile.LocalStartDepth ?? -1d;
        var top = profile.LocalEndDepth ?? 1d;
        var frame = profile.EffectiveConstructionPlane;
        if (target.Side != ProfileBoundaryChamferSide.Top || target.ChainKind != ProfileBoundaryChamferChainKind.ClosedLoop
            || profile.Draft is not null || !(distance > 0 && distance < top - bottom - 1e-7))
            return Fail("ProfileRuledChamferRequiresTopLoopAndPositiveWall");
        var outer = profile.Loops.Single(l => l.IsOuter);
        var polygon = outer.Segments.Select(segment => segment.Geometry).OfType<LineArcLineSegment2D>().ToArray();
        var ellipse = loop.Segments is [{ Geometry: LineArcFullEllipse2D e }] ? e : null;
        if (loop.IsOuter ? profile.Loops.Count != 1 : profile.Loops.Count != 2 || ellipse is null
            || polygon.Length != outer.Segments.Count || !FitsInside(ellipse, distance, polygon))
            return Fail("ProfileRuledChamferUnsupportedHostOrBreakout");
        if (loop.IsOuter && ellipse is not null && distance >= ellipse.MinorRadius * ellipse.MinorRadius / ellipse.MajorRadius - 1e-7)
            return Fail("ProfileRuledChamferCrossesMinimumCurvatureRadius");

        var rails = new List<FittedRail>();
        var signedDistance = loop.IsOuter ? -distance : distance;
        var axis = frame.AxisZ.ToVector();
        if (ellipse is not null)
        {
            var major = frame.ToWorldVector((double.Cos(ellipse.RotationRadians), double.Sin(ellipse.RotationRadians))) * ellipse.MajorRadius;
            var minor = axis.Cross(major) * (ellipse.MinorRadius / ellipse.MajorRadius);
            var center = frame.ToWorld(ellipse.Center);
            for (var quadrant = 0; quadrant < 4; quadrant++)
            {
                var start = quadrant * double.Pi / 2;
                if (Fit(t =>
                    {
                        var scale = double.Pi / 2;
                        var (sin, cos) = double.SinCos(start + t * scale);
                        var radial = major * cos + minor * sin;
                        return new(center + radial, (minor * cos - major * sin) * scale, -radial * (scale * scale));
                    }, axis, signedDistance) is not { } fitted) return Fail("ProfileRuledChamferOffsetFitFailed");
                rails.Add(fitted);
            }
        }
        else
        {
            foreach (var segment in loop.Segments)
            {
                var bezier = (LineArcCubicBezier2D)segment.Geometry;
                var curve = new BSpline3Curve(3, [frame.ToWorld(bezier.Start), frame.ToWorld(bezier.Control1),
                    frame.ToWorld(bezier.Control2), frame.ToWorld(bezier.End)], [4, 4], [0, 1], "UNSPECIFIED", false, false, "UNSPECIFIED");
                if (Fit(t => new(curve.Evaluate(t), curve.EvaluateTangent(t), curve.EvaluateSecondDerivative(t)), axis, signedDistance) is not { } fitted)
                    return Fail("ProfileRuledChamferOffsetFitFailed");
                rails.Add(fitted);
            }
        }

        // Join continuous pieces in the same source frame. The fitted rails are reused by both incident faces.
        for (var i = 0; i < rails.Count; i++)
        {
            var next = rails[(i + 1) % rails.Count];
            if ((rails[i].Stock[^1] - next.Stock[0]).Length > 1e-7 || (rails[i].Offset[^1] - next.Offset[0]).Length > 1e-7)
                return Fail("ProfileRuledChamferRequiresTangentContinuousLoop");
            rails[i].Stock[^1] = next.Stock[0];
            rails[i].Offset[^1] = next.Offset[0];
        }

        var bottomRails = rails.Select((rail, i) => Edge(rail, rail.Stock, bottom, $"{loop.Name}.Bottom.{i}")).ToArray();
        var shoulder = rails.Select((rail, i) => Edge(rail, rail.Stock, top - distance, $"{loop.Name}.Shoulder.{i}")).ToArray();
        var inset = rails.Select((rail, i) => Edge(rail, rail.Offset, top, $"{loop.Name}.Inset.{i}")).ToArray();
        var faces = new List<BoundaryComposeFace>();
        AddStrips(bottomRails, shoulder, "Wall");
        AddStrips(shoulder, inset, "Bevel");

        BoundaryUse[] bottomOuter;
        BoundaryUse[] topOuter;
        if (loop.IsOuter)
        {
            bottomOuter = Uses(bottomRails, false);
            topOuter = Uses(inset, true);
        }
        else
        {
            var low = polygon.Select(line => Line(frame.ToWorld(line.Start, bottom), frame.ToWorld(line.End, bottom))).ToArray();
            var high = polygon.Select(line => Line(frame.ToWorld(line.Start, top), frame.ToWorld(line.End, top))).ToArray();
            var seams = low.Zip(high, (a, b) => Line(a.Start, b.Start)).ToArray();
            for (var i = 0; i < low.Length; i++)
            {
                var normal = Direction3D.Create((low[i].End - low[i].Start).Cross(axis));
                var plane = SurfaceGeometry.FromPlane(new(low[i].Start, normal, frame.AxisZ));
                faces.Add(new($"OuterWall.{i}", outer.Name, plane, [],
                    [low[i].Forward, seams[(i + 1) % low.Length].Forward, high[i].Backward, seams[i].Backward]));
            }
            bottomOuter = Uses(low, false);
            topOuter = Uses(high, true);
        }
        faces.Add(new("Bottom", outer.Name, SurfaceGeometry.FromPlane(new(frame.ToWorld((0, 0), bottom), Direction3D.Create(-axis), frame.AxisX)), [],
            bottomOuter, SecondTrim: loop.IsOuter ? null : Uses(bottomRails, true)));
        faces.Add(new("Top", outer.Name, SurfaceGeometry.FromPlane(new(frame.ToWorld((0, 0), top), frame.AxisZ, frame.AxisX)), [],
            topOuter, SecondTrim: loop.IsOuter ? null : Uses(inset, false)));
        var material = BoundaryComposeMaterializer.Build(new(target.HostBodyId, faces));
        return material.IsSuccess ? new(true, material.Value.Body, material.Value.Correspondence, target, [])
            : Fail(string.Join(" | ", material.Diagnostics.Select(item => item.Message)));

        BoundaryEdge Edge(FittedRail rail, Point3D[] points, double station, string name) =>
            SplineEdge(name, points.Select(p => p + axis * station).ToArray(), rail.Knots, rail.Multiplicities, 3);

        void AddStrips(BoundaryEdge[] lower, BoundaryEdge[] upper, string name)
        {
            var seams = lower.Zip(upper, (a, b) => Line(a.Start, b.Start)).ToArray();
            for (var i = 0; i < lower.Length; i++)
            {
                var next = (i + 1) % lower.Length;
                faces.Add(Strip($"{name}.{i}", loop.Name, lower[i], upper[i], seams[i], seams[next], !loop.IsOuter));
            }
        }
    }

    private static bool FitsInside(LineArcFullEllipse2D ellipse, double offset, IReadOnlyList<LineArcLineSegment2D> polygon)
    {
        if (polygon.Count < 3) return false;
        var (sin, cos) = double.SinCos(ellipse.RotationRadians);
        foreach (var edge in polygon)
        {
            var dx = edge.End.X - edge.Start.X;
            var dy = edge.End.Y - edge.Start.Y;
            var length = double.Hypot(dx, dy);
            if (length <= 1e-7) return false;
            var nx = dy / length;
            var ny = -dx / length;
            double Depth((double X, double Y) p) => (p.X - edge.Start.X) * nx + (p.Y - edge.Start.Y) * ny;
            if (polygon.Any(line => Depth(line.Start) > 1e-7)) return false;
            var radius = double.Hypot(ellipse.MajorRadius * (nx * cos + ny * sin), ellipse.MinorRadius * (ny * cos - nx * sin));
            if (Depth(ellipse.Center) + radius + offset >= -1e-7) return false;
        }
        return true;
    }

    private static FittedRail? Fit(Func<double, Differential> sample, Vector3D axis, double offset, double offsetRate = 0d)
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
    private static BoundaryUse[] Uses(BoundaryEdge[] edges, bool forward) => forward
        ? edges.Select(edge => edge.Forward).ToArray() : edges.Reverse().Select(edge => edge.Backward).ToArray();
    private static BoundaryEdge Line(Point3D a, Point3D b) => new(null,
        CurveGeometry.FromLine(new(a, Direction3D.Create(b - a))), new(0, (b - a).Length), a, b);

    private static BoundaryEdge SplineEdge(string? name, Point3D[] controls, double[] knots, int[] multiplicities, int degree) =>
        new(name, CurveGeometry.FromBSpline(new(degree, controls, multiplicities, knots, "UNSPECIFIED", false, false, "UNSPECIFIED")),
            UnitInterval, controls[0], controls[^1]);

    private static BoundaryComposeFace Strip(string name, string trace, BoundaryEdge low, BoundaryEdge high,
        BoundaryEdge start, BoundaryEdge end, bool reversed = false)
    {
        var a = low.Curve.BSpline3!.Value;
        var b = high.Curve.BSpline3!.Value;
        var net = a.ControlPoints.Zip(b.ControlPoints, (p, q) => (IReadOnlyList<Point3D>)new[] { p, q }).ToArray();
        var surface = SurfaceGeometry.FromBSplineSurfaceWithKnots(new(a.Degree, 1, net, "RULED_SURF", false, false, false,
            a.KnotMultiplicities, [2, 2], a.KnotValues, [0, 1], "UNSPECIFIED"));
        BoundaryUse[] trim = [Use(low, false, new(0, 0), new(1, 0)), Use(end, false, new(1, 0), new(1, 1)),
            Use(high, true, new(0, 1), new(1, 1)), Use(start, true, new(0, 0), new(0, 1))];
        if (reversed) trim = trim.Reverse().Select(use => use with { Reversed = !use.Reversed }).ToArray();
        return new(name, trace, surface, [], trim, ReverseSurface: reversed);
    }
}
