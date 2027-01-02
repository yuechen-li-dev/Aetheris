using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    /// <summary>
    /// A square closed groove sunk into one flat face of a finished solid. The groove parts that face in two: what lies
    /// inside its inner wall becomes a face of its own and takes the openings there with it. The band, in the
    /// coordinates of <paramref name="frame"/> (whose normal leaves the material), runs clear of every boundary.
    /// </summary>
    internal static BrepBody CutClosedChannel(BrepBody body, PlaneSurface frame, PlanarClosedBand band, double depth)
    {
        const double tol = 1e-7;
        if (!(depth > 1e-6) || !double.IsFinite(depth)) throw new ArgumentException("A groove needs a positive depth.");
        var (up, x, y) = (frame.Normal.ToVector(), frame.UAxis.ToVector(), frame.VAxis.ToVector());
        var onGroove = At(band.Outer[0].Start, 0);
        var hosts = body.Topology.Faces.Where(face => Surface(body, face.Id).Plane is { } plane
            && double.Abs((plane.Origin - frame.Origin).Dot(up)) <= tol && Outward(body, face.Id).Dot(up) >= 1 - 1e-12
            && AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, face.Id, onGroove, ToleranceContext.Default, default, out var inside) && inside).ToArray();
        if (hosts is not [var host]) throw new ArgumentException("The groove must start on one exposed flat face.");

        // The band piece by piece as convex plates: a straight length, or a fan of at most 15 degrees of an arc.
        var width = band.Width;
        var plates = new List<Point3D[]>();
        foreach (var span in band.Outer)
        {
            if (span.Radius == 0)
            {
                var (dx, dy) = (span.End.X - span.Start.X, span.End.Y - span.Start.Y);
                var length = double.Hypot(dx, dy);
                var (ix, iy) = (-dy / length * width, dx / length * width);
                plates.Add([At(span.Start, 0), At(span.End, 0), At(new(span.Start.X + ix, span.Start.Y + iy), 0), At(new(span.End.X + ix, span.End.Y + iy), 0)]);
                continue;
            }
            // Turning left the far wall is the larger circle; turning right, the smaller one.
            var (big, small) = span.Sweep > 0 ? (span.Radius, double.Max(0, span.Radius - width)) : (span.Radius + width, span.Radius);
            var fans = int.Max(1, (int)double.Ceiling(double.Abs(span.Sweep) / (double.Pi / 12)));
            for (var i = 0; i < fans; i++)
            {
                var (a, b) = (span.StartAngle + span.Sweep * i / fans, span.StartAngle + span.Sweep * (i + 1) / fans);
                var over = big / double.Cos((b - a) / 2);
                plates.Add([Polar(a, small), Polar(b, small), Polar(a, big), Polar(b, big), Polar((a + b) / 2, over)]);
            }
            Point3D Polar(double angle, double r) => At(new(span.Center.X + r * double.Cos(angle), span.Center.Y + r * double.Sin(angle)), 0);
        }
        var across = Enumerable.Range(0, 24).Select(i => x * double.Cos(i * double.Pi / 24) + y * double.Sin(i * double.Pi / 24)).ToArray();
        var columns = plates.Select(plate => across.Select(direction => Project(plate, frame.Origin, direction)).ToArray()).ToArray();
        var edges = host.LoopIds.ToDictionary(loop => loop, loop => body.Topology.GetLoop(loop).CoedgeIds.Select(use => body.Topology.GetCoedge(use).EdgeId).ToArray());
        foreach (var edge in edges.Values.SelectMany(e => e).Distinct())
        {
            var ranges = across.Select(direction => CurveRange(body, edge, frame.Origin, direction)).ToArray();
            if (columns.Any(column => !across.Where((_, i) => ranges[i].Clears(column[i], tol)).Any()))
                throw new ArgumentException("The groove runs over a boundary of the face it is cut in.");
        }
        foreach (var face in body.Topology.Faces.Where(face => face.Id != host.Id))
        {
            if (FaceRange(body, face, frame.Origin, up).Clears(new(-depth, 0), tol)) continue;
            var ranges = across.Select(direction => FaceRange(body, face, frame.Origin, direction)).ToArray();
            if (columns.Any(column => !across.Where((_, i) => ranges[i].Clears(column[i], tol)).Any()))
                throw new ArgumentException($"The groove would break into face {face.Id.Value} of the body.");
        }

        var patch = new AnalyticPatchBuilder(body);
        var outer = Walls(band.Outer); var inner = Walls(band.Inner);
        patch.Face([patch.Loop(Forward(outer.Floor)), patch.Loop(Forward(inner.Floor))],
            SurfaceGeometry.FromPlane(new(frame.Origin - up * depth, frame.Normal, frame.UAxis)), true, "GrooveFloor");
        var island = edges.Where(loop => WithinIsland(loop.Value[0])).Select(loop => loop.Key).ToArray();
        // The inner wall runs clockwise round the groove's floor, so backwards it is the island's own outline.
        patch.Face([patch.Loop(Backward(inner.Mouth)), .. island], Surface(body, host.Id), body.Bindings.GetFaceBinding(host.Id).Orientation.IsAlignedWithSurface, "GrooveIsland");
        patch.ReplaceFace(host with { LoopIds = [.. host.LoopIds.Except(island), patch.Loop(Backward(outer.Mouth))] });
        return Closed(patch, "The groove did not produce a closed shell.");

        Point3D At(ProfilePoint2D p, double below) => frame.Evaluate(p.X, p.Y) - up * below;
        static (EdgeId, bool)[] Forward(EdgeId[] loop) => [.. loop.Select(edge => (edge, false))];
        static (EdgeId, bool)[] Backward(EdgeId[] loop) => [.. loop.Reverse().Select(edge => (edge, true))];

        // Loops clear the band, so one point of a loop tells its side: by turns of the inner wall about it.
        bool WithinIsland(EdgeId edge)
        {
            var trim = body.Bindings.GetEdgeBinding(edge).TrimInterval!.Value;
            var q = BrepPcurveValidator.Evaluate(Curve(body, edge), (trim.Start + trim.End) / 2)!.Value - frame.Origin;
            var (u, v) = (q.Dot(x), q.Dot(y));
            var turn = 0d;
            foreach (var span in band.Inner)
            {
                var steps = span.Radius == 0 ? 1 : 32;
                var from = span.Start;
                for (var i = 1; i <= steps; i++)
                {
                    var angle = span.StartAngle + span.Sweep * i / steps;
                    var to = span.Radius == 0 || i == steps ? span.End : new ProfilePoint2D(span.Center.X + span.Radius * double.Cos(angle), span.Center.Y + span.Radius * double.Sin(angle));
                    turn += double.Ieee754Remainder(double.Atan2(to.Y - v, to.X - u) - double.Atan2(from.Y - v, from.X - u), double.Tau);
                    from = to;
                }
            }
            return double.Abs(turn) > double.Pi;
        }

        (EdgeId[] Mouth, EdgeId[] Floor) Walls(IReadOnlyList<PlanarBandSpan> spans)
        {
            var mouth = spans.Select(span => Rim(span, 0)).ToArray();
            var floor = spans.Select(span => Rim(span, depth)).ToArray();
            var rails = spans.Select(span => patch.Line(patch.Vertex(At(span.Start, 0)), patch.Vertex(At(span.Start, depth)))).ToArray();
            for (var i = 0; i < spans.Count; i++)
            {
                var span = spans[i];
                // Floor outline counter-clockwise about the outward normal: the groove is on the left, so the wall looks left.
                var (surface, aligned) = span.Radius > 0
                    ? (SurfaceGeometry.FromCylinder(new(At(span.Center, 0), frame.Normal, span.Radius, frame.UAxis)), span.Sweep < 0)
                    : (SurfaceGeometry.FromPlane(new(At(span.Start, 0), Direction3D.Create(up.Cross(At(span.End, 0) - At(span.Start, 0))), frame.Normal)), true);
                patch.Face([patch.Loop([(mouth[i], false), (rails[(i + 1) % spans.Count], false), (floor[i], true), (rails[i], true)])], surface, aligned, "GrooveWall");
            }
            return (mouth, floor);
        }

        EdgeId Rim(PlanarBandSpan span, double below) => span.Radius == 0
            ? patch.Line(patch.Vertex(At(span.Start, below)), patch.Vertex(At(span.End, below)))
            : patch.Circle(At(span.Center, below), frame.Normal, span.Radius, frame.UAxis, span.StartAngle, span.Sweep);
    }
}
