using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

/// <summary>Sweeps a semicircular-ended cross-section between the two straight
/// ends of one planar support. The open channel replaces only the support
/// and its two end trims.</summary>
public static class BrepOpenBullNoseGroove
{
    private const double Tol = 1e-7;
    private const double Clearance = 0.01;

    public sealed record Result(BrepBody Body, FaceId LeftWall, FaceId RightWall);
    private sealed record EndTrim(Coedge CapUse, Coedge EndUse, Face EndFace, double Station);

    public static Result Cut(BrepBody body, FaceId support, Point3D start, Point3D end, double radius, double depth)
    {
        if (!(radius > Clearance) || !(depth > radius + Clearance) || !double.IsFinite(radius + depth))
            throw new ArgumentException("The open bull-nose requires a positive radius and straight wall height.");
        var cap = body.Topology.GetFace(support);
        if (body.Topology.Shells.Count() != 1 || cap.LoopIds is not [var capLoop] || body.GetFaceSurface(support).Plane is not { } plane
            || (end - start).Length <= Clearance)
            throw new ArgumentException("The groove needs one simple planar support and a straight guide.");
        var inward = -Outward(body, support, plane);
        if (double.Abs((start - plane.Origin).Dot(inward)) > Tol || double.Abs((end - start).Dot(inward)) > Tol)
            throw new ArgumentException("The guide must lie in the support plane.");
        var along = Direction3D.Create(end - start).ToVector();
        var across = along.Cross(inward);
        double U(Point3D point) => (point - start).Dot(across);
        double V(Point3D point) => (point - start).Dot(along);
        Point3D At(double u, double v, double w) => start + across * u + along * v + inward * w;

        var topology = body.Topology;
        var capUses = topology.GetLoop(capLoop).CoedgeIds.Select(topology.GetCoedge).ToArray();
        var ends = new List<EndTrim>();
        foreach (var use in capUses)
        {
            var interval = Range(body, use.EdgeId, start, across);
            if (interval.Max < -radius - Clearance || interval.Min > radius + Clearance) continue;
            var edge = topology.GetEdge(use.EdgeId);
            var a = Vertex(body, edge.StartVertexId);
            var b = Vertex(body, edge.EndVertexId);
            if (body.GetEdgeCurve(edge.Id).Line3 is null || double.Abs(V(a) - V(b)) > Tol
                || double.Min(U(a), U(b)) >= -radius - Clearance || double.Max(U(a), U(b)) <= radius + Clearance)
                throw new ArgumentException("The opening must cross two straight support edges at right angles and clear their endpoints.");
            var neighbours = topology.Faces.Where(f => f.Id != support).SelectMany(f => Uses(body, f)
                .Where(c => c.EdgeId == edge.Id).Select(c => (Face: f, Use: c))).ToArray();
            if (neighbours is not [var neighbour] || neighbour.Face.LoopIds.Count != 1
                || body.GetFaceSurface(neighbour.Face.Id).Plane is not { } wall
                || double.Abs(Outward(body, neighbour.Face.Id, wall).Dot(along)) < 1 - Tol)
                throw new ArgumentException("An open end needs one adjacent planar support end.");
            if (Uses(body, neighbour.Face).Where(c => c.EdgeId != edge.Id).Any(c =>
                Overlaps(Range(body, c.EdgeId, start, across), -radius, radius) &&
                Overlaps(Range(body, c.EdgeId, start, inward), 0, depth)))
                throw new ArgumentException("The groove profile reaches an existing boundary on its end face.");
            ends.Add(new(use, neighbour.Use, neighbour.Face, V(a)));
        }
        if (ends.OrderBy(e => e.Station).ToArray() is not [var front, var back]
            || front.Station < -Tol || back.Station > V(end) + Tol
            || back.Station - front.Station <= Clearance || front.EndFace.Id == back.EndFace.Id)
            throw new ArgumentException("The open guide must reach both ends of the support.");
        foreach (var face in topology.Faces.Where(f => f.Id != support && f.Id != front.EndFace.Id && f.Id != back.EndFace.Id))
        {
            var edges = Uses(body, face).Select(c => c.EdgeId).Distinct().ToArray();
            if (Overlaps(FaceRange(body, edges, start, across), -radius, radius)
                && Overlaps(FaceRange(body, edges, start, along), front.Station, back.Station)
                && Overlaps(FaceRange(body, edges, start, inward), 0, depth))
                throw new ArgumentException($"The groove reaches another support face ({face.Id.Value}).");
        }

        var patch = new AnalyticPatchBuilder(body);
        var shoulder = depth - radius;
        var sides = new List<(EdgeId Edge, bool Reverse)>();
        (VertexId[] Vertices, EdgeId[] Notch, bool CapReversed) MakeEnd(EndTrim trim)
        {
            var v = trim.Station;
            var arc = patch.Circle(At(0, v, shoulder), Direction3D.Create(along), radius, Direction3D.Create(-across), 0, double.Pi);
            VertexId[] vertices = [patch.Vertex(At(-radius, v, 0)), patch.Start(arc), patch.End(arc), patch.Vertex(At(radius, v, 0))];
            EdgeId[] notch = [patch.Line(vertices[0], vertices[1]), arc, patch.Line(vertices[2], vertices[3])];
            var original = topology.GetEdge(trim.CapUse.EdgeId);
            var oldStart = U(Vertex(body, original.StartVertexId)) < 0 ? original.StartVertexId : original.EndVertexId;
            var oldEnd = oldStart == original.StartVertexId ? original.EndVertexId : original.StartVertexId;
            var left = patch.Line(oldStart, vertices[0]);
            var right = patch.Line(vertices[3], oldEnd);
            bool Reversed(Coedge use) => (use.IsReversed ? original.EndVertexId : original.StartVertexId) != oldStart;
            var capReversed = Reversed(trim.CapUse);
            sides.Add((left, capReversed));
            sides.Add((right, capReversed));
            var endReversed = Reversed(trim.EndUse);
            (EdgeId, bool)[] gap = [(left, false), ..notch.Select(id => (id, false)), (right, false)];
            if (endReversed) gap = Reverse(gap);
            var outline = Uses(body, trim.EndFace).SelectMany(c => c.Id == trim.EndUse.Id ? gap : [(c.EdgeId, c.IsReversed)]).ToArray();
            patch.ReplaceFace(trim.EndFace with { LoopIds = [patch.Loop(outline)] });
            return (vertices, notch, capReversed);
        }
        var aEnd = MakeEnd(front);
        var bEnd = MakeEnd(back);
        var rails = aEnd.Vertices.Zip(bEnd.Vertices).Select(pair => patch.Line(pair.First, pair.Second)).ToArray();
        var capReversedAlong = aEnd.CapReversed;
        sides.Add((rails[0], capReversedAlong));
        sides.Add((rails[3], !capReversedAlong));
        sides.AddRange(capUses.Where(c => c.Id != front.CapUse.Id && c.Id != back.CapUse.Id).Select(c => (c.EdgeId, c.IsReversed)));
        var capLoops = new List<LoopId>();
        while (sides.Count > 0)
        {
            var walk = new List<(EdgeId, bool)>();
            var next = sides[0];
            var first = EndOf(next, false);
            do
            {
                walk.Add(next);
                sides.Remove(next);
                var at = EndOf(next, true);
                if (at == first) break;
                var index = sides.FindIndex(candidate => EndOf(candidate, false) == at);
                if (index < 0) throw new ArgumentException($"The groove does not leave two closed support regions at vertex {at.Value}.");
                next = sides[index];
            } while (true);
            capLoops.Add(patch.Loop(walk.ToArray()));
        }
        if (capLoops.Count != 2) throw new ArgumentException("The groove does not leave two support regions.");
        patch.ReplaceFace(cap with { LoopIds = [capLoops[0]] });
        var alignment = body.Bindings.GetFaceBinding(cap.Id).Orientation.IsAlignedWithSurface;
        patch.Face([capLoops[1]], SurfaceGeometry.FromPlane(plane), alignment, "Support");

        var roof = SurfaceGeometry.FromCylinder(new CylinderSurface(At(0, front.Station, shoulder),
            Direction3D.Create(along), radius, Direction3D.Create(-across)));
        var leftWall = Strip(0, SurfaceGeometry.FromPlane(new PlaneSurface(At(-radius, front.Station, 0),
            Direction3D.Create(across), Direction3D.Create(along))), true);
        Strip(1, roof, false);
        var rightWall = Strip(2, SurfaceGeometry.FromPlane(new PlaneSurface(At(radius, front.Station, 0),
            Direction3D.Create(-across), Direction3D.Create(along))), true);
        var result = patch.Build(discardReplacedBoundaries: true);
        if (!BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true).IsSuccess
            || result.Topology.Coedges.GroupBy(c => c.EdgeId).Any(g => g.Count() != 2))
            throw new ArgumentException("The open groove did not produce a closed shell.");
        return new(result, leftWall, rightWall);

        FaceId Strip(int i, SurfaceGeometry surface, bool aligned)
        {
            (EdgeId, bool)[] uses = [(aEnd.Notch[i], false), (rails[i + 1], false), (bEnd.Notch[i], true), (rails[i], true)];
            return patch.Face([patch.Loop(Reverse(uses))], surface, aligned, "Groove");
        }
        VertexId EndOf((EdgeId Edge, bool Reverse) use, bool finish)
        {
            var edge = topology.TryGetEdge(use.Edge, out var original) ? original! : null;
            return finish != use.Reverse ? edge?.EndVertexId ?? patch.End(use.Edge) : edge?.StartVertexId ?? patch.Start(use.Edge);
        }
    }

    /// <summary>One tool axis across a channel, with two proven material intervals.</summary>
    public static BrepBody CrossDrill(BrepBody body, IReadOnlyList<(FaceId Left, FaceId Right)> channels,
        Point3D mouth, Direction3D direction, double radius)
    {
        if (!(radius > Clearance) || !double.IsFinite(radius))
            throw new ArgumentException("Use a positive cross-drill diameter.");
        var axis = direction.ToVector();
        var normal = Direction3D.Create(-axis);
        var radial = Direction3D.Create(double.Abs(axis.Z) < .9 ? axis.Cross(new Vector3D(0, 0, 1)) : axis.Cross(new Vector3D(1, 0, 0)));
        var u = radial.ToVector();
        var v = axis.Cross(u);
        var numeric = new ToleranceContext(Tol, 1e-9);
        var crossings = new List<(Face Face, double Station, bool Entry)>();
        foreach (var face in body.Topology.Faces)
        {
            if (body.GetFaceSurface(face.Id).Plane is not { } plane
                || double.Abs(plane.Normal.ToVector().Dot(axis)) < 1 - Tol) continue;
            var station = (plane.Origin - mouth).Dot(axis);
            if (station < -Tol) continue;
            var center = mouth + axis * station;
            if (!AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, face.Id, center, numeric, default, out var inside) || !inside) continue;
            if (Uses(body, face).Any(c => Overlaps(Range(body, c.EdgeId, mouth, u), -radius, radius)
                && Overlaps(Range(body, c.EdgeId, mouth, v), -radius, radius)))
                throw new ArgumentException("The cross-drill opening reaches a boundary on its support.");
            crossings.Add((face, station, Outward(body, face.Id, plane).Dot(axis) < 0));
        }
        if (crossings.OrderBy(c => c.Station).ToArray() is not [var first, var near, var far, var last]
            || double.Abs(first.Station) > Tol || !first.Entry || near.Entry || !far.Entry || last.Entry
            || near.Station - first.Station <= Clearance || far.Station - near.Station <= Clearance || last.Station - far.Station <= Clearance
            || !channels.Any(channel => channel == (near.Face.Id, far.Face.Id) || channel == (far.Face.Id, near.Face.Id)))
            throw new ArgumentException("The drill must start on an outside wall and cross both groove walls and one opposite outside wall.");
        var touched = crossings.Select(c => c.Face.Id).ToHashSet();
        foreach (var face in body.Topology.Faces.Where(f => !touched.Contains(f.Id)))
        {
            var edges = Uses(body, face).Select(c => c.EdgeId).Distinct().ToArray();
            if (Overlaps(FaceRange(body, edges, mouth, u), -radius, radius)
                && Overlaps(FaceRange(body, edges, mouth, v), -radius, radius)
                && Overlaps(FaceRange(body, edges, mouth, axis), first.Station, last.Station))
                throw new ArgumentException($"The cross-drill may reach another face ({face.Id.Value}).");
        }

        var patch = new AnalyticPatchBuilder(body);
        void Bore(Face entry, double from, Face exit, double to)
        {
            var a = mouth + axis * from;
            var b = mouth + axis * to;
            var a0 = patch.Circle(a, normal, radius, radial, 0, double.Pi);
            var a1 = patch.Circle(a, normal, radius, radial, double.Pi, double.Pi);
            var b0 = patch.Circle(b, normal, radius, radial, 0, double.Pi);
            var b1 = patch.Circle(b, normal, radius, radial, double.Pi, double.Pi);
            var seam0 = patch.Line(patch.Start(a0), patch.Start(b0));
            var seam1 = patch.Line(patch.Start(a1), patch.Start(b1));
            patch.ReplaceFace(entry with { LoopIds = [.. entry.LoopIds, patch.Loop([(a1, true), (a0, true)])] });
            patch.ReplaceFace(exit with { LoopIds = [.. exit.LoopIds, patch.Loop([(b0, false), (b1, false)])] });
            var cylinder = SurfaceGeometry.FromCylinder(new CylinderSurface(a, normal, radius, radial));
            patch.Face([patch.Loop([(a0, false), (seam1, false), (b0, true), (seam0, true)])], cylinder, false, "CrossDrill");
            patch.Face([patch.Loop([(a1, false), (seam0, false), (b1, true), (seam1, true)])], cylinder, false, "CrossDrill");
        }
        Bore(first.Face, first.Station, near.Face, near.Station);
        Bore(far.Face, far.Station, last.Face, last.Station);
        var result = patch.Build();
        if (!BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true).IsSuccess
            || result.Topology.Coedges.GroupBy(c => c.EdgeId).Any(g => g.Count() != 2))
            throw new ArgumentException("The interrupted drill did not produce a closed shell.");
        return result;
    }

    private static (EdgeId Edge, bool Reverse)[] Reverse((EdgeId Edge, bool Reverse)[] loop) =>
        loop.Reverse().Select(c => (c.Edge, !c.Reverse)).ToArray();

    private static IEnumerable<Coedge> Uses(BrepBody body, Face face) =>
        face.LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).Select(body.Topology.GetCoedge);

    private static Vector3D Outward(BrepBody body, FaceId face, PlaneSurface plane) =>
        plane.Normal.ToVector() * (body.Bindings.GetFaceBinding(face).Orientation.IsAlignedWithSurface ? 1 : -1);

    private static Point3D Vertex(BrepBody body, VertexId id) => body.TryGetVertexPoint(id, out var point)
        ? point : throw new ArgumentException("An edited topology vertex has no point.");

    private static bool Overlaps((double Min, double Max) bounds, double low, double high) =>
        bounds.Max >= low - Clearance && bounds.Min <= high + Clearance;

    private static (double Min, double Max) FaceRange(BrepBody body, EdgeId[] edges, Point3D anchor, Vector3D direction)
    {
        var ranges = edges.Select(e => Range(body, e, anchor, direction)).ToArray();
        return (ranges.Min(r => r.Min), ranges.Max(r => r.Max));
    }

    private static (double Min, double Max) Range(BrepBody body, EdgeId id, Point3D anchor, Vector3D direction)
    {
        var edge = body.Topology.GetEdge(id);
        var curve = body.GetEdgeCurve(id);
        if (curve.Line3 is not null)
        {
            var x = (Vertex(body, edge.StartVertexId) - anchor).Dot(direction);
            var y = (Vertex(body, edge.EndVertexId) - anchor).Dot(direction);
            return (double.Min(x, y), double.Max(x, y));
        }
        if (curve.Circle3 is { } circle && body.Bindings.GetEdgeBinding(id).TrimInterval is { } trim)
        {
            var center = (circle.Center - anchor).Dot(direction);
            var a = circle.Radius * circle.XAxis.ToVector().Dot(direction);
            var b = circle.Radius * circle.YAxis.ToVector().Dot(direction);
            double Project(double t) => center + a * double.Cos(t) + b * double.Sin(t);
            bool Includes(double t) => t + double.Tau * double.Ceiling((trim.Start - t) / double.Tau) <= trim.End + Tol;
            var first = Project(trim.Start);
            var last = Project(trim.End);
            var peak = double.Atan2(b, a);
            var reach = double.Hypot(a, b);
            return (Includes(peak + double.Pi) ? center - reach : double.Min(first, last),
                Includes(peak) ? center + reach : double.Max(first, last));
        }
        throw new ArgumentException("The bounded groove supports line and circular trim curves.");
    }
}
