using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Blends;

/// <summary>
/// Narrow lands: a flat face between two parallel or nearly parallel edges that turn the same way (the flat of a small
/// chamfer), rounded by a ball too large to rest on it. The ball rolls on the faces either side instead, so the land is
/// taken out first: the two faces are carried on to where they meet, and the edge there is rounded. That is the same
/// rounding exactly when the land's plane does not cut the ball, and only then is it done.
/// </summary>
internal static partial class LocalRounding
{
    /// <summary>A selective rounding that may use faces up: as it is first, then without the lands its ball passes over.</summary>
    internal static Outcome RoundSelected(BrepBody body, Func<EdgeQuery, double?> select, double? sourceRound, Func<EdgeId, bool>? flat, bool consume)
    {
        var chosen = new Dictionary<EdgeId, (double? Radius, bool Concave)>();
        var outcome = Round(body, 1, Pass.Selected, trusted: false, q => { var r = select(q); chosen[q.Edge] = (r, q.Concave); return r; }, sourceRound, flat, consume);
        if (outcome.Body is not null || !consume || sourceRound.HasValue || chosen.Values.All(c => c.Radius is null)) return outcome;
        var gone = new List<UsedFace>();
        while (gone.Count < 256 && Land(body, chosen, flat) is { } land) { body = land.Without; gone.Add(land.Face); }
        if (gone.Count == 0) return outcome;
        var past = Round(body, 1, Pass.Selected, trusted: false, q => chosen.TryGetValue(q.Edge, out var c) ? c.Radius : null, sourceRound, flat, consume);
        return past.Body is null ? outcome
            : new Outcome { Body = past.Body, Consumed = [.. past.Consumed.Concat(gone).OrderBy(f => f.Face.Value)], Slivers = past.Slivers };
    }

    private static (BrepBody Without, UsedFace Face)? Land(BrepBody body, Dictionary<EdgeId, (double? Radius, bool Concave)> chosen, Func<EdgeId, bool>? flat)
    {
        var topology = body.Topology; var points = VertexPoints(body);
        var facesOf = topology.Faces.SelectMany(f => f.LoopIds.SelectMany(l => topology.GetLoop(l).CoedgeIds).Select(c => (topology.GetCoedge(c).EdgeId, f.Id))).ToLookup(x => x.EdgeId, x => x.Id);
        var edgesAt = topology.Edges.Where(e => facesOf[e.Id].Any()).SelectMany(e => new[] { (e.StartVertexId, e.Id), (e.EndVertexId, e.Id) }).ToLookup(x => x.Item1, x => x.Id);
        PlaneSurface? Plane(FaceId f) => body.TryGetFaceSurfaceGeometry(f, out var g) ? g?.Plane : null;
        bool Line(EdgeId e) => body.TryGetEdgeCurveGeometry(e, out var c) && c?.Line3 is not null;

        foreach (var face in topology.Faces.OrderBy(f => f.Id.Value))
        {
            if (face.LoopIds is not [var loopId] || Plane(face.Id) is not { } plane) continue;
            var edges = topology.GetLoop(loopId).CoedgeIds.Select(c => topology.GetCoedge(c).EdgeId).ToArray();
            if (edges.Length != 4 || edges.Distinct().Count() != 4 || !edges.All(Line)) continue;
            for (var i = 0; i < 2; i++)
            {
                // One long edge or both are rounded, by one ball; the first keeps its place in the body.
                var (near, far) = (edges[i], edges[i + 2]);
                if (chosen.GetValueOrDefault(near).Radius is null) (near, far) = (far, near);
                if (!chosen.TryGetValue(near, out var one) || !chosen.TryGetValue(far, out var other) || one.Radius is not { } r || one.Concave != other.Concave
                    || other.Radius is { } second && second != r || flat?.Invoke(near) == true || flat?.Invoke(far) == true) continue;
                var ends = new[] { edges[(i + 1) % 4], edges[(i + 3) % 4] };
                FaceId Across(EdgeId e) => facesOf[e].First(f => f != face.Id);
                if (edges.Any(e => facesOf[e].Count() != 2 || facesOf[e].Distinct().Count() != 2)) continue;
                var (n, b) = (Across(near), Across(far));
                if (n == b || Plane(n) is not { } np || Plane(b) is not { } bp) continue;
                var run = np.Normal.ToVector().Cross(bp.Normal.ToVector());
                if (run.Length < 1e-6) continue;
                run = Unit(run);

                // The corner where the two faces and the one at this end of the land meet replaces the land's two there.
                var corners = new List<(VertexId Keep, VertexId Drop, Point3D At)>(); var fits = true;
                foreach (var end in ends)
                {
                    var edge = topology.GetEdge(end); var keep = edgesAt[edge.StartVertexId].Contains(near) ? edge.StartVertexId : edge.EndVertexId;
                    var drop = keep == edge.StartVertexId ? edge.EndVertexId : edge.StartVertexId;
                    if (Plane(Across(end)) is not { } cp || edgesAt[keep].Count() != 3 || edgesAt[drop].Count() != 3
                        || edgesAt[keep].Concat(edgesAt[drop]).Any(e => !Line(e)) || Meeting(np, bp, cp) is not { } at) { fits = false; break; }
                    // The ball touching both faces there: in the plane square to their common line, on the bisector.
                    Vector3D Toward(Point3D p) => Unit(Flatten(p - at, run));
                    var (tn, tb) = (Toward(points[keep]), Toward(points[drop]));
                    var bisector = Unit(tn + tb); var half = double.Acos(double.Clamp(tn.Dot(bisector), -1, 1));
                    var centre = at + bisector * (r / double.Sin(half));
                    var normal = plane.Normal.ToVector(); var outside = (at - plane.Origin).Dot(normal);
                    if (half < 1e-4 || double.Abs(outside) < 1e-12 || -(centre - plane.Origin).Dot(normal) * double.Sign(outside) < r - 1e-9 * (1 + r)) { fits = false; break; }
                    corners.Add((keep, drop, at));
                }
                if (!fits || corners[0].Keep == corners[1].Keep || (corners[1].At - corners[0].At).Dot(points[corners[1].Keep] - points[corners[0].Keep]) <= 0) continue;

                // The radius that touches all three: where the two contacts on the land meet.
                var width = corners.Min(c => Flatten(points[c.Keep] - points[c.Drop], run).Length);
                double Reach(PlaneSurface p)
                {
                    var cos = double.Abs(p.Normal.ToVector().Dot(plane.Normal.ToVector()));
                    return double.Sqrt((1 - cos) / (1 + cos));
                }
                var below = other.Radius is null ? width / Reach(np) : width / (Reach(np) + Reach(bp));
                var middle = points[corners[0].Keep] + ((points[corners[1].Drop] - points[corners[0].Keep]) * 0.5);
                return (Without(body, face, near, far, ends, corners, points), new UsedFace(face.Id, near, SurfaceGeometry.FromPlane(plane), middle, below));
            }
        }
        return null;
    }

    private static Point3D? Meeting(PlaneSurface a, PlaneSurface b, PlaneSurface c)
    {
        var (na, nb, nc) = (a.Normal.ToVector(), b.Normal.ToVector(), c.Normal.ToVector());
        var det = na.Dot(nb.Cross(nc));
        if (double.Abs(det) < 1e-9) return null;
        double At(PlaneSurface p) => (p.Origin - Point3D.Origin).Dot(p.Normal.ToVector());
        return Point3D.Origin + (nb.Cross(nc) * At(a) + nc.Cross(na) * At(b) + na.Cross(nb) * At(c)) * (1 / det);
    }

    /// <summary>The body with the land gone and every other name kept: its far edge's use passes to the near edge.</summary>
    private static BrepBody Without(BrepBody body, Face land, EdgeId near, EdgeId far, EdgeId[] ends,
        List<(VertexId Keep, VertexId Drop, Point3D At)> corners, Dictionary<VertexId, Point3D> points)
    {
        var from = body.Topology; var to = new TopologyModel();
        var merged = corners.ToDictionary(c => c.Drop, c => c.Keep);
        VertexId At(VertexId v) => merged.GetValueOrDefault(v, v);
        foreach (var vertex in from.Vertices) if (!merged.ContainsKey(vertex.Id)) to.AddVertex(vertex);
        foreach (var edge in from.Edges)
            if (edge.Id != far && !ends.Contains(edge.Id)) to.AddEdge(edge with { StartVertexId = At(edge.StartVertexId), EndVertexId = At(edge.EndVertexId) });
        // The near edge runs the far edge's way when both start at the same end of the land.
        var same = At(from.GetEdge(far).StartVertexId) == from.GetEdge(near).StartVertexId;
        foreach (var loop in from.Loops.Where(l => !land.LoopIds.Contains(l.Id)))
        {
            var uses = loop.CoedgeIds.Select(from.GetCoedge).Where(c => !ends.Contains(c.EdgeId)).ToArray();
            for (var i = 0; i < uses.Length; i++)
            {
                var use = uses[i] with { NextCoedgeId = uses[(i + 1) % uses.Length].Id, PrevCoedgeId = uses[(i + uses.Length - 1) % uses.Length].Id };
                to.AddCoedge(use.EdgeId == far ? use with { EdgeId = near, IsReversed = use.IsReversed ^ !same } : use);
            }
            to.AddLoop(new Loop(loop.Id, uses.Select(u => u.Id).ToArray()));
        }
        foreach (var face in from.Faces) if (face.Id != land.Id) to.AddFace(face);
        foreach (var shell in from.Shells) to.AddShell(new Shell(shell.Id, shell.FaceIds.Where(f => f != land.Id).ToArray()));
        foreach (var solid in from.Bodies) to.AddBody(solid);
        var positions = points.Where(p => !merged.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value);
        foreach (var corner in corners) positions[corner.Keep] = corner.At;
        return new BrepBody(to, body.Geometry, body.Bindings, positions);
    }
}
