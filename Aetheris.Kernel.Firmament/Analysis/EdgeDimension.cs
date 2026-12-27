using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Analysis;

/// <summary>
/// What an edge measures. A drawing or an inspector holds faces to a size, not edges, so the useful reading is in terms
/// of faces: <c>distance</c>, when the edge runs square from one planar face to another, or <c>diameter</c>, when it is
/// a rim of a complete cylinder. Otherwise it is only the edge's own <c>edge length</c>, <c>radius</c> or
/// <c>diameter</c>, <see cref="Faces"/> is empty and <see cref="Reason"/> says why.
/// </summary>
public sealed record EdgeDimension(string? Kind, double ValueMillimetres, IReadOnlyList<FaceId> Faces, IReadOnlyList<EdgeId> Edges, string? Reason)
{
    private const double Parallel = 1e-9, Near = 1e-6;
    private const double Turn = 2 * System.Math.PI;

    /// <summary>Adjacency of one body, for measuring any of its edges.</summary>
    public sealed class Body
    {
        private readonly BrepBody body;
        private readonly Dictionary<EdgeId, FaceId[]> facesOf;
        private readonly Dictionary<VertexId, FaceId[]> facesAt;
        private readonly ILookup<long, EdgeId> circles; // by radius, so that a pattern's rims are the only candidates

        public Body(BrepBody body)
        {
            this.body = body;
            var faceOfLoop = body.Topology.Faces.SelectMany(f => f.LoopIds.Select(l => (Loop: l, Face: f.Id))).ToDictionary(p => p.Loop, p => p.Face);
            facesOf = body.Topology.Coedges.Where(c => faceOfLoop.ContainsKey(c.LoopId)).GroupBy(c => c.EdgeId)
                .ToDictionary(g => g.Key, g => g.Select(c => faceOfLoop[c.LoopId]).Distinct().ToArray());
            facesAt = body.Topology.Edges.SelectMany(e => new[] { e.StartVertexId, e.EndVertexId }.Distinct().Select(v => (Vertex: v, Edge: e.Id)))
                .GroupBy(p => p.Vertex).ToDictionary(g => g.Key, g => g.SelectMany(p => FacesOf(p.Edge)).Distinct().ToArray());
            circles = body.Topology.Edges.Select(e => e.Id).Where(e => Circle(e) is not null).ToLookup(e => Bucket(Circle(e)!.Value.Radius));
        }

        public IReadOnlyList<FaceId> FacesOf(EdgeId edge) => facesOf.GetValueOrDefault(edge) ?? [];

        /// <summary>The edges in which a face of the first set meets a face of the second.</summary>
        public EdgeId[] Between(IReadOnlyCollection<FaceId> a, IReadOnlyCollection<FaceId> b) => facesOf
            .Where(p => p.Value.Any(a.Contains) && p.Value.Any(b.Contains)).Select(p => p.Key).OrderBy(e => e.Value).ToArray();

        private SurfaceGeometry? Surface(FaceId face) => body.TryGetFaceSurfaceGeometry(face, out var surface) ? surface : null;
        private Circle3Curve? Circle(EdgeId edge) => body.TryGetEdgeCurveGeometry(edge, out var curve) ? curve?.Circle3 : null;
        private static long Bucket(double radius) => (long)System.Math.Round(radius * 1000);
        private double Sweep(EdgeId edge) => body.Bindings.GetEdgeBinding(edge).TrimInterval is { } t ? System.Math.Abs(t.End - t.Start) : Turn;
        private static bool SameCircle(Circle3Curve a, Circle3Curve b) => (a.Center - b.Center).Length <= Near && System.Math.Abs(a.Radius - b.Radius) <= Near
            && a.Normal.ToVector().Cross(b.Normal.ToVector()).Length <= Parallel;

        /// <summary>The edges themselves: one straight edge, or arcs of one circle. A <see cref="Kind"/> of null has the reason.</summary>
        public EdgeDimension Own(IReadOnlyList<EdgeId> edges, string? reason = null)
        {
            static EdgeDimension No(string reason) => new(null, 0, [], [], reason);
            if (edges.Count == 0) return No("no edge of the part matches.");
            if (Circle(edges[0]) is { } circle)
            {
                if (edges.Any(e => Circle(e) is not { } other || !SameCircle(circle, other))) return No($"{edges.Count} different edges match; name one.");
                return edges.Sum(Sweep) >= Turn - Near ? new("diameter", 2 * circle.Radius, [], edges, reason) : new("radius", circle.Radius, [], edges, reason);
            }
            if (edges.Count > 1) return No($"{edges.Count} different edges match; name one.");
            if (!body.TryGetEdgeCurveGeometry(edges[0], out var curve) || curve?.Line3 is null) return No("only straight and circular edges can be measured.");
            var edge = body.Topology.GetEdge(edges[0]);
            return body.TryGetVertexPoint(edge.StartVertexId, out var a) && body.TryGetVertexPoint(edge.EndVertexId, out var b)
                ? new("edge length", (b - a).Length, [], edges, reason) : No("the edge has no end points.");
        }

        /// <summary>What a picked edge measures. <paramref name="usable"/> prefers faces a requirement can name.</summary>
        public EdgeDimension Measure(EdgeId id, Func<FaceId, bool>? usable = null)
        {
            var sides = FacesOf(id);
            FaceId? Best(IEnumerable<FaceId> faces) => faces.OrderByDescending(f => usable?.Invoke(f) ?? true).Cast<FaceId?>().FirstOrDefault();
            if (Circle(id) is { } circle)
            {
                // A rim is often split into arcs; the arcs that lie between the same kind of faces are one rim.
                var at = Bucket(circle.Radius);
                var rim = new[] { at - 1, at, at + 1 }.SelectMany(b => circles[b]).Where(e => Circle(e) is { } other && SameCircle(circle, other)).ToArray();
                var own = Own(rim.Sum(Sweep) >= Turn - Near ? rim : [id], "This edge is not the rim of a cylinder.");
                if (own.Kind != "diameter") return own with { Reason = "This arc is not a complete circle." };
                if (Best(sides.Where(f => Surface(f)?.Cylinder is { } c && System.Math.Abs(c.Radius - circle.Radius) <= Near
                    && c.Axis.ToVector().Cross(circle.Normal.ToVector()).Length <= Parallel)) is not { } wall) return own;
                var walls = rim.SelectMany(FacesOf).Distinct().Where(f => OneCylinder([wall, f])).OrderByDescending(f => f == wall).ThenBy(f => f.Value).ToArray();
                return new("diameter", 2 * circle.Radius, walls, rim, null);
            }
            var length = Own([id]);
            if (length.Kind is null) return length;
            var along = body.TryGetEdgeCurveGeometry(id, out var curve) ? curve!.Line3!.Value.Direction.ToVector() : default;
            var edge = body.Topology.GetEdge(id);
            var ends = new[] { edge.StartVertexId, edge.EndVertexId }.Select(vertex =>
            {
                var beyond = (facesAt.GetValueOrDefault(vertex) ?? []).Except(sides).ToArray();
                var stop = Best(beyond.Where(f => Surface(f)?.Plane is { } p && p.Normal.ToVector().Cross(along).Length <= Parallel));
                var kind = beyond.Select(f => Surface(f)?.Kind).FirstOrDefault(k => k is not null);
                return (Face: stop, Why: kind is null ? "no other face" : kind == SurfaceGeometryKind.Plane ? "a slanted face" : $"a {kind.ToString()!.ToLowerInvariant()} face");
            }).ToArray();
            if (ends.FirstOrDefault(e => e.Face is null) is { Why: { } why }) return length with { Reason = $"One end of this edge meets {why}, so its length is not a distance between two faces." };
            return new("distance", length.ValueMillimetres, ends.Select(e => e.Face!.Value).ToArray(), [id], null);
        }

        /// <summary>Whether the faces all lie on one cylinder.</summary>
        public bool OneCylinder(IReadOnlyList<FaceId> faces)
        {
            if (faces.Count == 0 || Surface(faces[0])?.Cylinder is not { } first) return false;
            var axis = first.Axis.ToVector();
            return faces.All(f => Surface(f)?.Cylinder is { } c && System.Math.Abs(c.Radius - first.Radius) <= Near
                && c.Axis.ToVector().Cross(axis).Length <= Parallel && (c.Origin - first.Origin).Cross(axis).Length <= Near);
        }
        public double? Diameter(IReadOnlyList<FaceId> faces) => OneCylinder(faces) ? 2 * Surface(faces[0])!.Cylinder!.Value.Radius : null;
    }
}
