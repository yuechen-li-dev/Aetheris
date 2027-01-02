using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    /// <summary>One smooth piece of a boss outline in its frame, counter-clockwise about the outward axis.</summary>
    internal abstract record BossSide
    {
        internal sealed record Straight((double X, double Y) From, (double X, double Y) To) : BossSide;
        /// <summary>A circle or ellipse arc by its eccentric angle; the long axis is turned <paramref name="Turn"/> from X.</summary>
        internal sealed record Curved((double X, double Y) Center, double A, double B, double Turn, double Start, double Sweep) : BossSide;
    }

    /// <summary>
    /// A boss drawn at its flat end and grown to the one flat face of the solid behind it, which may lean. The sides
    /// widen toward the solid by <paramref name="draft"/>, and a positive <paramref name="foot"/> rounds the joint.
    /// A side of constant draft keeps one normal along each of its rulings, so the rolling ball's centre on each ruling
    /// is the solution of one linear equation: the contacts are exact at every parameter, for any outline and any lean.
    /// Flat and round sides stay planes and cones; an elliptical side and the foot round are splines through those
    /// exact sections.
    /// </summary>
    internal static BrepBody GrowDraftedBoss(BrepBody body, PlaneSurface flat, IReadOnlyList<BossSide> outline, double draft, double foot)
    {
        const double tol = 1e-7;
        if (outline.Count < 2 || !(draft >= 0) || draft > double.Pi / 4 || !(foot >= 0) || !double.IsFinite(foot))
            throw new ArgumentException("A boss needs a closed outline, a draft from 0 to 45 degrees and a foot radius that is not negative.");
        var (up, x, y) = (flat.Normal.ToVector(), flat.UAxis.ToVector(), flat.VAxis.ToVector());
        var (sin, cos) = (double.Sin(draft), double.Cos(draft));

        var rim = outline.SelectMany(side => Enumerable.Range(0, 16).Select(i => At(side, i / 16d).P)).ToArray();
        var middle = flat.Origin + rim.Aggregate(Vector3D.Zero, (sum, p) => sum + (p - flat.Origin)) * (1d / rim.Length);
        var hosts = body.Topology.Faces.Where(face => Surface(body, face.Id).Plane is not null)
            .Select(face => (Face: face, Plane: Surface(body, face.Id).Plane!.Value, Out: Outward(body, face.Id)))
            .Where(item => item.Out.Dot(up) > 0.5)
            .Select(item => (item.Face, item.Plane, item.Out, Depth: (middle - item.Plane.Origin).Dot(item.Out) / up.Dot(item.Out)))
            .Where(item => item.Depth > tol && AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, item.Face.Id, middle - up * item.Depth, ToleranceContext.Default, default, out var inside) && inside)
            .OrderBy(item => item.Depth).ToArray();
        if (hosts.Length == 0) throw new ArgumentException("No flat face of the body lies behind the boss.");
        var (host, support, normal, _) = hosts[0];

        var feet = outline.SelectMany(side => Enumerable.Range(0, 16).Select(i => Section(side, i / 16d))).ToArray();
        if (feet.Any(section => section.Depth <= tol))
            throw new ArgumentException($"The boss is too short for its {foot:0.###} mm foot round: the round would reach its flat end.");
        // The footprint stays inside the face it stands on, and nothing else of the body reaches into the boss.
        var hull = rim.Concat(feet.Select(section => section.Foot)).ToArray();
        var around = Enumerable.Range(0, 24).Select(i => x * double.Cos(i * double.Pi / 24) + y * double.Sin(i * double.Pi / 24)).ToArray();
        var widths = around.Select(direction => Swollen(Project(hull, middle, direction))).ToArray();
        var height = Project(hull, middle, up);
        foreach (var edge in host.LoopIds.SelectMany(loop => body.Topology.GetLoop(loop).CoedgeIds).Select(use => body.Topology.GetCoedge(use).EdgeId).Distinct())
            if (!around.Where((direction, i) => CurveRange(body, edge, middle, direction).Clears(widths[i], tol)).Any())
                throw new ArgumentException("The boss's foot runs over the edge of the flat face it stands on.");
        foreach (var face in body.Topology.Faces.Where(face => face.Id != host.Id))
            if (!FaceRange(body, face, middle, up).Clears(height, tol)
                && !FaceRange(body, face, middle, normal).Clears(Project(hull, middle, normal), -tol)
                && !around.Where((direction, i) => FaceRange(body, face, middle, direction).Clears(widths[i], tol)).Any())
                throw new ArgumentException($"The boss would run into face {face.Id.Value} of the body.");

        var patch = new AnalyticPatchBuilder(body);
        var count = outline.Count;
        var joints = outline.Select(side => Section(side, 0)).ToArray();
        for (var i = 0; i < count; i++)
        {
            var end = Section(outline[i], 1); var next = joints[(i + 1) % count];
            if ((end.Cap - next.Cap).Length > 1e-7) throw new ArgumentException("The boss outline is not closed.");
            if ((end.Normal - next.Normal).Length > 1e-7) throw new ArgumentException("The boss outline has a sharp corner; round its corners in the profile.");
        }
        var caps = outline.Select(side => patch.Edge(patch.Vertex(At(side, 0).P), patch.Vertex(At(side, 1).P), CapCurve(side, out var trim, out var along), trim, along)).ToArray();
        var lower = outline.Select(side => Traced(side, section => section.Wall)).ToArray();
        var rails = joints.Select(section => patch.Line(patch.Vertex(section.Cap), patch.Vertex(section.Wall))).ToArray();
        for (var i = 0; i < count; i++)
            patch.Face([patch.Loop([(lower[i], false), (rails[(i + 1) % count], true), (caps[i], true), (rails[i], false)])], WallSurface(outline[i]), true, "BossSide");
        patch.Face([patch.Loop(caps.Select(edge => (edge, false)).ToArray())], SurfaceGeometry.FromPlane(flat), true, "BossTop");
        var seat = lower;
        if (foot > 0)
        {
            seat = outline.Select(side => Traced(side, section => section.Foot)).ToArray();
            var arcs = joints.Select(section =>
            {
                var from = Direction3D.Create(section.Foot - section.Ball);
                var axis = Direction3D.Create((section.Foot - section.Ball).Cross(section.Wall - section.Ball));
                return patch.Circle(section.Ball, axis, foot, from, 0, Angle(section));
            }).ToArray();
            for (var i = 0; i < count; i++)
                patch.Face([patch.Loop([(seat[i], false), (arcs[(i + 1) % count], false), (lower[i], true), (arcs[i], true)])], FootSurface(outline[i]), true, "BossFoot");
        }
        patch.ReplaceFace(host with { LoopIds = [.. host.LoopIds, patch.Loop(seat.Reverse().Select(edge => (edge, true)).ToArray())] });
        return Closed(patch, "The boss did not produce a closed shell.");

        static Range Swollen(Range range) => new(range.Low - 1e-3, range.High + 1e-3);

        double Angle(BossSection s) => double.Atan2((s.Foot - s.Ball).Cross(s.Wall - s.Ball).Length, (s.Foot - s.Ball).Dot(s.Wall - s.Ball));

        // The outline at a parameter and its outward direction in the flat end's plane.
        (Point3D P, Vector3D N) At(BossSide side, double u)
        {
            if (side is BossSide.Straight line)
            {
                var way = x * (line.To.X - line.From.X) + y * (line.To.Y - line.From.Y);
                return (flat.Evaluate(line.From.X, line.From.Y) + way * u, way.Cross(up) * (1 / way.Length));
            }
            var arc = (BossSide.Curved)side;
            var (c, s) = (double.Cos(arc.Start + arc.Sweep * u), double.Sin(arc.Start + arc.Sweep * u));
            var (major, minor) = (x * double.Cos(arc.Turn) + y * double.Sin(arc.Turn), y * double.Cos(arc.Turn) - x * double.Sin(arc.Turn));
            var n = major * (c * arc.B) + minor * (s * arc.A);
            return (flat.Evaluate(arc.Center.X, arc.Center.Y) + major * (arc.A * c) + minor * (arc.B * s), n * (double.Sign(arc.Sweep) / n.Length));
        }

        BossSection Section(BossSide side, double u)
        {
            var (p, n) = At(side, u);
            var wall = n * cos + up * sin;
            var down = n * (sin / cos) - up;
            var ball = p + wall * foot;
            var depth = (foot - (ball - support.Origin).Dot(normal)) / down.Dot(normal);
            ball += down * depth;
            return new(p, p + down * depth, ball - normal * foot, ball, wall, depth);
        }

        CurveGeometry CapCurve(BossSide side, out ParameterInterval trim, out bool along)
        {
            along = true;
            if (side is BossSide.Straight line)
            {
                var (from, to) = (At(line, 0).P, At(line, 1).P);
                trim = new(0, (to - from).Length);
                return CurveGeometry.FromLine(new(from, Direction3D.Create(to - from)));
            }
            var arc = (BossSide.Curved)side;
            along = arc.Sweep > 0;
            trim = along ? new(arc.Start, arc.Start + arc.Sweep) : new(arc.Start + arc.Sweep, arc.Start);
            var major = Direction3D.Create(x * double.Cos(arc.Turn) + y * double.Sin(arc.Turn));
            var center = flat.Evaluate(arc.Center.X, arc.Center.Y);
            return double.Abs(arc.A - arc.B) < 1e-12 ? CurveGeometry.FromCircle(new(center, flat.Normal, arc.A, major))
                : CurveGeometry.FromEllipse(new(center, flat.Normal, arc.A, arc.B, major));
        }

        SurfaceGeometry WallSurface(BossSide side)
        {
            if (side is BossSide.Straight)
            {
                var (p, _) = At(side, 0); var (q, _) = At(side, 1);
                return SurfaceGeometry.FromPlane(new(p, Direction3D.Create(Section(side, 0).Normal), Direction3D.Create(q - p)));
            }
            var arc = (BossSide.Curved)side;
            if (double.Abs(arc.A - arc.B) < 1e-12 && arc.Sweep > 0)
            {
                var center = flat.Evaluate(arc.Center.X, arc.Center.Y);
                return draft == 0 ? SurfaceGeometry.FromCylinder(new(center, flat.Normal, arc.A, flat.UAxis))
                    : SurfaceGeometry.FromCone(new(center + up * (arc.A * cos / sin), Direction3D.Create(-up), draft, flat.UAxis));
            }
            return Skinned(side, [section => (section.Wall, 1), section => (section.Cap, 1)]);
        }

        // The ball's section is a circular arc: a rational quadratic through the crossing of the two contact tangents.
        SurfaceGeometry FootSurface(BossSide side) => Skinned(side, [
            section => (section.Foot, 1),
            section =>
            {
                var (a, b) = (section.Foot - section.Ball, section.Wall - section.Ball);
                var half = double.Cos(Angle(section) / 2);
                return (section.Ball + (a + b) * (1 / (2 * half * half)), half);
            },
            section => (section.Wall, 1)]);

        int Spans(BossSide side) => side is BossSide.Straight ? 1 : int.Max(2, (int)double.Ceiling(double.Abs(((BossSide.Curved)side).Sweep) / double.Pi * 24));

        EdgeId Traced(BossSide side, Func<BossSection, Point3D> of)
        {
            if (side is BossSide.Straight) return patch.Line(patch.Vertex(of(Section(side, 0))), patch.Vertex(of(Section(side, 1))));
            var (controls, multiplicities, knots) = Quintic(Spans(side), u => [.. Numbers(of(Section(side, u)), 1)]);
            var points = controls.Select(c => new Point3D(c[0], c[1], c[2])).ToArray();
            return patch.Edge(patch.Vertex(points[0]), patch.Vertex(points[^1]),
                CurveGeometry.FromBSpline(new(5, points, multiplicities, knots, "UNSPECIFIED", false, false, "UNSPECIFIED")), new(0, 1));
        }

        SurfaceGeometry Skinned(BossSide side, Func<BossSection, (Point3D P, double W)>[] rows)
        {
            var (controls, multiplicities, knots) = Quintic(Spans(side), u =>
            {
                var section = Section(side, u);
                return [.. rows.SelectMany(row => row(section) is var (p, w) ? Numbers(p, w) : [])];
            });
            var points = controls.Select(c => (IReadOnlyList<Point3D>)rows.Select((_, j) => new Point3D(c[4 * j] / c[4 * j + 3], c[4 * j + 1] / c[4 * j + 3], c[4 * j + 2] / c[4 * j + 3])).ToArray()).ToArray();
            var weights = rows.Length == 2 ? null : controls.Select(c => (IReadOnlyList<double>)rows.Select((_, j) => c[4 * j + 3]).ToArray()).ToArray();
            return SurfaceGeometry.FromBSplineSurfaceWithKnots(new(5, rows.Length - 1, points, "UNSPECIFIED", false, false, false,
                multiplicities, [rows.Length, rows.Length], knots, [0, 1], "UNSPECIFIED", weights));
        }

        static double[] Numbers(Point3D p, double w) => [p.X * w, p.Y * w, p.Z * w, w];
    }

    /// <summary>One ruling of a boss's side: where it starts at the flat end, where the ball touches it and the face
    /// below, the ball's centre, and the side's outward normal there.</summary>
    private readonly record struct BossSection(Point3D Cap, Point3D Wall, Point3D Foot, Point3D Ball, Vector3D Normal, double Depth);

    /// <summary>A smooth function of [0, 1] as quintic spans that carry its value and first two derivatives at each knot.</summary>
    private static (double[][] Controls, int[] Multiplicities, double[] Knots) Quintic(int spans, Func<double, double[]> f)
    {
        const double h = 1e-3;
        var size = f(0).Length;
        var stations = Enumerable.Range(0, spans + 1).Select(i =>
        {
            var u = i / (double)spans;
            var (v, a, b, c, d) = (f(u), f(u - 2 * h), f(u - h), f(u + h), f(u + 2 * h));
            return (V: v, D: Each(k => (a[k] - 8 * b[k] + 8 * c[k] - d[k]) / (12 * h) / spans),
                DD: Each(k => (-a[k] + 16 * b[k] - 30 * v[k] + 16 * c[k] - d[k]) / (12 * h * h) / (spans * spans)));
        }).ToArray();
        var controls = new List<double[]> { stations[0].V };
        for (var i = 0; i < spans; i++)
        {
            var (p, q) = (stations[i], stations[i + 1]);
            controls.Add(Each(k => p.V[k] + p.D[k] / 5));
            controls.Add(Each(k => p.V[k] + 2 * p.D[k] / 5 + p.DD[k] / 20));
            controls.Add(Each(k => q.V[k] - 2 * q.D[k] / 5 + q.DD[k] / 20));
            controls.Add(Each(k => q.V[k] - q.D[k] / 5));
            controls.Add(q.V);
        }
        return ([.. controls], [.. Enumerable.Range(0, spans + 1).Select(i => i == 0 || i == spans ? 6 : 5)], [.. Enumerable.Range(0, spans + 1).Select(i => i / (double)spans)]);

        double[] Each(Func<int, double> value) => Enumerable.Range(0, size).Select(value).ToArray();
    }
}
