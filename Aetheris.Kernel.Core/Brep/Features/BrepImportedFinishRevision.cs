using Aetheris.Kernel.Core.Brep.Surgery;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

public sealed record StepFinish(int Entity, int[] Faces, string Kind, double Size, bool Rim);

internal static partial class BrepImportedEdgeFinish
{
    private sealed record Strip(FaceId Face, EdgeId A, EdgeId B, FaceId SupportA, FaceId SupportB,
        EdgeId[] Ends, ImportedEdgeFinishKind Kind, double Size, int Entity);
    private sealed record Group(Strip[] Strips, FaceId? Cap)
    {
        internal StepFinish Describe() => new(Strips.Min(s => s.Entity), Strips.Select(s => s.Face.Value).ToArray(),
            Strips[0].Kind.ToString(), Strips[0].Size, Cap.HasValue);
    }

    internal static IReadOnlyList<StepFinish> Discover(BrepBody body, double tolerance)
        => Groups(body, tolerance).Select(g => g.Describe()).OrderBy(g => g.Entity).ToArray();

    // Look for a pair of rails on perpendicular, exterior planar supports.
    // A convex strip must either stop at two flat ends or participate in
    // the *whole* outer wire of one support, with shared mitres throughout.
    private static IEnumerable<Group> Groups(BrepBody body, double tolerance)
    {
        var t = body.Topology;
        var owners = t.Faces.SelectMany(f => f.LoopIds.Select(l => (l, f.Id))).ToDictionary(p => p.l, p => p.Id);
        var uses = t.Coedges.ToLookup(c => c.EdgeId);
        FaceId Other(FaceId face, EdgeId edge) => uses[edge].Select(c => owners[c.LoopId]).Single(id => id != face);
        var strips = new Dictionary<FaceId, Strip>();
        const double eps = 1e-7;
        foreach (var face in t.Faces)
        {
            var binding = body.Bindings.GetFaceBinding(face.Id);
            if ((binding.FinishGroupSeed ?? binding.SourceStepEntityId) is not { } entity ||
                face.LoopIds is not [var loop] || t.GetLoop(loop).CoedgeIds.Count != 4) continue;
            try
            {
                var surface = Surface(body, face.Id);
                if (surface.Plane is null && (surface.Cylinder is null || !binding.Orientation.IsAlignedWithSurface)) continue;
                var edges = body.GetCoedgeIds(loop).Select(body.GetCoedgeEdgeId).ToArray();
                if (edges.Distinct().Count() != 4) continue;
                for (var i = 0; i < 2; i++)
                {
                    var a = edges[i]; var b = edges[i + 2];
                    if (Curve(body, a).Line3 is not { } line || Curve(body, b).Line3 is not { } other ||
                        line.Direction.ToVector().Cross(other.Direction.ToVector()).Length > eps) continue;
                    var left = Other(face.Id, a); var right = Other(face.Id, b);
                    if (Surface(body, left).Plane is null || Surface(body, right).Plane is null) continue;
                    var na = Outward(body, left); var nb = Outward(body, right);
                    if (double.Abs(na.Dot(nb)) > AngularTolerance) continue;
                    var pa = Point(body, t.GetEdge(a).StartVertexId);
                    var pb = Point(body, t.GetEdge(b).StartVertexId);
                    var size = (pa - pb).Dot(na);
                    if (size <= tolerance || double.Abs((pb - pa).Dot(nb) - size) > eps) continue;
                    var kind = ImportedEdgeFinishKind.Chamfer;
                    if (surface.Cylinder is { } cylinder)
                    {
                        if (double.Abs(size - cylinder.Radius) > eps ||
                            line.Direction.ToVector().Cross(cylinder.Axis.ToVector()).Length > eps ||
                            (pa - cylinder.Origin - na * size).Cross(cylinder.Axis.ToVector()).Length > eps ||
                            (pb - cylinder.Origin - nb * size).Cross(cylinder.Axis.ToVector()).Length > eps) continue;
                        kind = ImportedEdgeFinishKind.Fillet;
                    }
                    else if ((Outward(body, face.Id) - Direction3D.Create(na + nb).ToVector()).Length > eps) continue;
                    var ends = new[] { edges[i + 1], edges[(i + 3) % 4] };
                    if (kind == ImportedEdgeFinishKind.Chamfer && ends.Any(e => Curve(body, e).Line3 is null)) continue;
                    if (kind == ImportedEdgeFinishKind.Fillet && ends.Any(e =>
                        body.Bindings.GetEdgeBinding(e).TrimInterval is not { } trim ||
                        double.Abs(double.Abs(trim.End - trim.Start) - double.Pi / 2) > eps)) continue;
                    strips.Add(face.Id, new(face.Id, a, b, left, right, ends, kind, size, entity));
                    break;
                }
            }
            catch (Exception error) when (IsPlanFailure(error)) { /* Non-manifold or incomplete candidate. */ }
        }

        if (strips.Count == 0) yield break;
        var incident = t.Edges.SelectMany(e => new[] { (Vertex: e.StartVertexId, Edge: e), (Vertex: e.EndVertexId, Edge: e) })
            .ToLookup(p => p.Vertex, p => p.Edge);
        foreach (var strip in strips.Values)
        {
            // A remaining wall between two chamfers can itself look like a
            // larger chamfer. Both endpoint spokes must extend to the corner.
            bool Extends(VertexId vertex, EdgeId rail, EdgeId end, Vector3D direction)
            {
                var spokes = incident[vertex].Where(e => e.Id != rail && e.Id != end).ToArray();
                if (spokes is not [var spoke] || Curve(body, spoke.Id).Line3 is null) return false;
                var other = spoke.StartVertexId == vertex ? spoke.EndVertexId : spoke.StartVertexId;
                var delta = Point(body, vertex) - Point(body, other);
                return delta.Dot(direction) > tolerance && delta.Cross(direction).Length < eps;
            }
            var axis = Curve(body, strip.A).Line3!.Value.Direction.ToVector();
            bool IsEnd(EdgeId edge)
            {
                if (uses[edge].Count() != 2 || uses[edge].All(c => owners[c.LoopId] == strip.Face)) return false;
                var adjacent = Other(strip.Face, edge);
                var a = t.GetEdge(strip.A);
                var end = t.GetEdge(edge);
                var u = end.StartVertexId; var v = end.EndVertexId;
                if (u != a.StartVertexId && u != a.EndVertexId) (u, v) = (v, u);
                if (!Extends(u, strip.A, edge, Outward(body, strip.SupportB)) ||
                    !Extends(v, strip.B, edge, Outward(body, strip.SupportA))) return false;
                return Surface(body, adjacent).Plane is not null && Outward(body, adjacent).Cross(axis).Length < eps &&
                    (strip.Kind == ImportedEdgeFinishKind.Chamfer || Curve(body, edge).Circle3 is not null);
            }
            if (strip.Ends.All(IsEnd)) yield return new([strip], null);
        }
        foreach (var cap in strips.Values.SelectMany(s => new[] { s.SupportA, s.SupportB }).Distinct())
        {
            var outer = t.GetFace(cap).LoopIds.Where(l => body.Bindings.TryGetFaceBoundaryRoleBinding(l, out var role)
                && role.Role == FaceBoundaryRole.Outer).ToArray();
            if (outer.Length != 1) continue;
            var boundary = body.GetCoedgeIds(outer[0]).Select(body.GetCoedgeEdgeId).ToArray();
            var group = new List<Strip>();
            foreach (var e in boundary)
            {
                if (uses[e].Count() != 2 || uses[e].All(c => owners[c.LoopId] == cap) ||
                    !strips.TryGetValue(Other(cap, e), out var s) || e != s.A && e != s.B) break;
                group.Add(s);
            }
            if (group.Count != boundary.Length || group.Count < 3 || group.Distinct().Count() != group.Count ||
                group.Any(s => s.Kind != group[0].Kind || double.Abs(s.Size - group[0].Size) > eps)) continue;
            var mitres = group.SelectMany(s => s.Ends).GroupBy(id => id).ToArray();
            if (mitres.Length == group.Count && mitres.All(m => m.Count() == 2 &&
                (group[0].Kind == ImportedEdgeFinishKind.Chamfer || Curve(body, m.Key).Ellipse3 is not null)))
                yield return new(group.ToArray(), cap);
        }
    }

    internal static (BrepBody Body, FaceId[] Removed) Revise(BrepBody body, int entity, string? kind,
        double size, double clearance, double tolerance, bool edgeSelector = false, bool add = false)
    {
        body = OrientCircularBands(body, tolerance);
        BrepLocalEditValidation.RequireQualified(body, tolerance);
        if (EditRing(body, entity, edgeSelector, add, kind, size, clearance, tolerance) is { } ring) return ring;
        var group = Groups(body, tolerance).SingleOrDefault(g => g.Strips.Any(s => s.Entity == entity))
            ?? throw new ArgumentException("Pick an isolated straight fillet or equal-leg chamfer, or a strip on a complete uniform outer rim. Use the original STEP face number.");
        var t = body.Topology;
        var nextVertex = t.Vertices.Max(v => v.Id.Value);
        var nextEdge = t.Edges.Max(e => e.Id.Value);
        var points = new Dictionary<VertexId, Point3D>();
        var corners = new Dictionary<VertexId, VertexId>();
        var rails = new Dictionary<EdgeId, Edge>();
        var ends = new HashSet<EdgeId>();
        foreach (var strip in group.Strips)
        {
            var a = t.GetEdge(strip.A);
            var b = t.GetEdge(strip.B);
            VertexId Corner(EdgeId id)
            {
                ends.Add(id);
                var end = t.GetEdge(id);
                var u = end.StartVertexId; var v = end.EndVertexId;
                if (u != a.StartVertexId && u != a.EndVertexId) (u, v) = (v, u);
                if ((u != a.StartVertexId && u != a.EndVertexId) || (v != b.StartVertexId && v != b.EndVertexId))
                    throw new ArgumentException("The finish has split rails. Choose a complete edge.");
                // On a mitre only the shoulder is directly below the sharp corner.
                var fromB = Point(body, v) + Outward(body, strip.SupportA) * strip.Size;
                var fromA = Point(body, u) + Outward(body, strip.SupportB) * strip.Size;
                var p = group.Cap == strip.SupportA ? fromB : fromA;
                if (group.Cap is null && (fromA - fromB).Length > 1e-7)
                    throw new ArgumentException("This finish needs perpendicular end faces.");
                if (corners.TryGetValue(u, out var existing))
                {
                    if (corners.GetValueOrDefault(v) != existing || (points[existing] - p).Length > 1e-7)
                        throw new ArgumentException("The neighboring finishes do not meet at one sharp corner.");
                    return existing;
                }
                var vertex = new VertexId(++nextVertex);
                points.Add(vertex, p);
                corners.Add(u, vertex);
                corners.Add(v, vertex);
                return vertex;
            }
            var sharp = new Edge(new(++nextEdge), Corner(strip.Ends[0]), Corner(strip.Ends[1]));
            rails.Add(strip.A, sharp);
            rails.Add(strip.B, sharp);
        }
        var removed = group.Strips.Select(s => s.Face).ToHashSet();
        var restored = BrepLocalBoundaryRewrite.Apply(body, removed, new HashSet<LoopId>(), new(ends, rails, corners, points));
        var recovery = BrepPcurveRecovery.Populate(restored.Topology, restored.Geometry, restored.Bindings);
        if (!recovery.IsSuccess) throw new ArgumentException(string.Join(" ", recovery.Diagnostics.Select(d => d.Message)));
        BrepLocalEditValidation.RequireQualified(restored, tolerance, body);

        // Prove the inverse in the same guarded region as a new finish. This
        // checks retained trims, nearby holes, convexity and endpoint spokes.
        var old = group.Strips[0];
        var edge = rails[old.A].Id;
        if (group.Cap is { } cap) PlanPolygonRim(restored, cap, old.Kind, old.Size, tolerance, tolerance);
        else PlanRegion(restored, edge, old.Kind, old.Size, tolerance, tolerance);
        if (kind is null) return (restored, removed.ToArray());

        var replacement = Enum.Parse<ImportedEdgeFinishKind>(kind);
        if (replacement == old.Kind && double.Abs(size - old.Size) <= 1e-7)
            throw new ArgumentException("Change the finish size or kind, or choose Remove.");
        if (!double.IsFinite(size) || !double.IsFinite(clearance) || size <= tolerance || clearance <= tolerance)
            throw new ArgumentException("Finish size and clearance must exceed the import tolerance.");
        var result = group.Cap is { } support
            ? TryApplyBoundary(restored, support, replacement, size, tolerance, clearance)
            : TryApply(restored, edge, replacement, size, tolerance, clearance);
        if (!result.IsSuccess)
        {
            var message = result.Diagnostics[0].Message;
            var prefix = group.Cap.HasValue ? "polygon-rim: " : "straight-edge: ";
            var relevant = message.Split(" | ").FirstOrDefault(reason => reason.StartsWith(prefix, StringComparison.Ordinal));
            throw new ArgumentException(relevant is null ? message : relevant[prefix.Length..]);
        }
        foreach (var id in result.Value.FinishFaces)
            result.Value.Body.Bindings.SetFinishGroupSeed(id, entity);
        return (result.Value.Body, removed.ToArray());
    }
}
