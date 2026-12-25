using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

using static Aetheris.Kernel.Firmament.Materializer.RuledBoundaryLoft;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static class ProfileSmoothRim
{
    private const int SectionDegree = 7;
    private sealed record Section(Point3D[] Controls, double[] Knots, int[] Multiplicities);

    internal static bool Supports(ResolvedProfileLoop2D loop) => IsEllipseLoop(loop)
        || IsCubicLoop(loop);

    internal static bool IsEllipseLoop(ResolvedProfileLoop2D loop) =>
        loop.Segments is [{ Geometry: LineArcFullEllipse2D }];

    private static bool IsCubicLoop(ResolvedProfileLoop2D loop) =>
        loop.Segments.Count >= 2 && loop.Segments.All(segment => segment.Geometry is LineArcCubicBezier2D);

    internal static ProfileBoundaryChamferPlanResult TryPlan(ResolvedProfile2D profile, ResolvedProfileLoop2D loop,
        ProfileBoundaryChamferTarget target, double distance, bool fillet = false)
    {
        ProfileBoundaryChamferPlanResult Fail(string detail) => new(false, null, null, target, [detail]);
        ProfileBoundaryChamferPlanResult Reject(string reason) =>
            Fail((fillet ? "ProfileSplineRimFillet" : "ProfileRuledChamfer") + reason);
        var bottom = profile.LocalStartDepth ?? -1d;
        var top = profile.LocalEndDepth ?? 1d;
        var frame = profile.EffectiveConstructionPlane;
        if (target.Side != ProfileBoundaryChamferSide.Top || target.ChainKind != ProfileBoundaryChamferChainKind.ClosedLoop
            || profile.Draft is not null || profile.Ends is not null || !(distance > 0 && distance < top - bottom - 1e-7))
            return Reject("RequiresTopLoopAndPositiveWall");
        var outer = profile.Loops.Single(l => l.IsOuter);
        var polygon = outer.Segments.Select(segment => segment.Geometry).OfType<LineArcLineSegment2D>().ToArray();
        var ellipse = loop.Segments is [{ Geometry: LineArcFullEllipse2D e }] ? e : null;
        if (loop.IsOuter ? profile.Loops.Count != 1 : profile.Loops.Count != 2 || ellipse is null
            || polygon.Length != outer.Segments.Count || !FitsInside(ellipse, distance, polygon))
            return Reject("UnsupportedHostOrBreakout");
        if (loop.IsOuter && ellipse is not null && distance >= ellipse.MinorRadius * ellipse.MinorRadius / ellipse.MajorRadius - 1e-7)
            return Reject("CrossesMinimumCurvatureRadius");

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
                    }, axis, signedDistance) is not { } fitted) return Reject("OffsetFitFailed");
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
                    return Reject("OffsetFitFailed");
                rails.Add(fitted);
            }
        }

        // Join continuous pieces in the same source frame. The fitted rails are reused by both incident faces.
        for (var i = 0; i < rails.Count; i++)
        {
            var next = rails[(i + 1) % rails.Count];
            if ((rails[i].Stock[^1] - next.Stock[0]).Length > 1e-7 || (rails[i].Offset[^1] - next.Offset[0]).Length > 1e-7)
                return Reject("RequiresTangentContinuousLoop");
            rails[i].Stock[^1] = next.Stock[0];
            rails[i].Offset[^1] = next.Offset[0];
        }

        var bottomRails = rails.Select((rail, i) => Edge(rail, rail.Stock, bottom, $"{loop.Name}.Bottom.{i}")).ToArray();
        var shoulder = rails.Select((rail, i) => Edge(rail, rail.Stock, top - distance, $"{loop.Name}.Shoulder.{i}")).ToArray();
        var inset = rails.Select((rail, i) => Edge(rail, rail.Offset, top, $"{loop.Name}.Inset.{i}")).ToArray();
        var faces = new List<BoundaryComposeFace>();
        AddStrips(bottomRails, shoulder, "Wall");
        if (fillet)
        {
            if (QuarterSection(distance) is not { } section) return Reject("SectionFitFailed");
            var floor = top - distance;
            var sections = rails.Select(rail => SectionAt(rail.Stock[0], rail.Offset[0])).ToArray();
            var seams = sections.Select(points => SplineEdge(null, points, section.Knots, section.Multiplicities, SectionDegree)).ToArray();
            for (var i = 0; i < rails.Count; i++)
            {
                var rail = rails[i];
                var net = rail.Stock.Zip(rail.Offset, SectionAt).ToArray();
                var surface = SurfaceGeometry.FromBSplineSurfaceWithKnots(new BSplineSurfaceWithKnots(3, SectionDegree, net,
                    "UNSPECIFIED", false, false, false, rail.Multiplicities, section.Multiplicities,
                    rail.Knots, section.Knots, "UNSPECIFIED"));
                var next = (i + 1) % rails.Count;
                faces.Add(RectangularPatch($"Fillet.{i}", loop.Name, surface, shoulder[i], inset[i], seams[i], seams[next], !loop.IsOuter));
            }

            Point3D[] SectionAt(Point3D stock, Point3D offset)
            {
                var basePoint = stock + axis * floor;
                var setback = offset - stock;
                var controls = section.Controls.Select(p => basePoint + setback * (1d - p.X / distance) + axis * p.Y).ToArray();
                controls[^1] = offset + axis * top;
                return controls;
            }
        }
        else AddStrips(shoulder, inset, "Bevel");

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

    private static Section? QuarterSection(double radius)
    {
        var axis = new Vector3D(0d, 0d, 1d);
        const double turn = double.Pi / 2d;
        const double tolerance = 4e-8;
        // Hermite matches derivatives through order three at both ends. The
        // remainder is bounded componentwise by radius * step^8 / (8! * 4^4).
        var count = double.Ceiling(turn * double.Pow(double.Sqrt(2d) * radius / (40320d * 256d * tolerance), 1d / 8d));
        if (count is < 1 or > 32) return null;
        var spans = (int)count;
        var step = turn / spans;
        var knots = Enumerable.Range(0, spans + 1).Select(i => (double)i / spans).ToArray();
        var multiplicities = Enumerable.Repeat(SectionDegree, knots.Length).ToArray();
        multiplicities[0] = multiplicities[^1] = SectionDegree + 1;
        var controls = new List<Point3D>(SectionDegree * spans + 1);
        for (var i = 0; i < spans; i++)
        {
            controls.AddRange(EndControls(Radial(i), step).Skip(i == 0 ? 0 : 1));
            controls.AddRange(EndControls(Radial(i + 1), -step).Reverse());
        }
        return new(controls.ToArray(), knots, multiplicities);

        Vector3D Radial(int i)
        {
            var (sin, cos) = i == spans ? (1d, 0d) : double.SinCos(i * step);
            return new(radius * cos, radius * sin, 0d);
        }

        Point3D[] EndControls(Vector3D radial, double sweep)
        {
            const double degree = SectionDegree;
            var tangent = axis.Cross(radial);
            var p = Point3D.Origin + radial;
            var first = tangent * (sweep / degree);
            var second = -radial * (sweep * sweep / (degree * (degree - 1d)));
            var third = -tangent * (sweep * sweep * sweep / (degree * (degree - 1d) * (degree - 2d)));
            return [p, p + first, p + first * 2d + second, p + first * 3d + second * 3d + third];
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

    private static BoundaryUse[] Uses(BoundaryEdge[] edges, bool forward) => forward
        ? edges.Select(edge => edge.Forward).ToArray() : edges.Reverse().Select(edge => edge.Backward).ToArray();
}
