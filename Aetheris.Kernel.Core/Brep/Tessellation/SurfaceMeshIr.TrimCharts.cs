using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public static partial class SurfaceMeshIrTessellator
{
    private const string CylinderTrimChart = "CylinderTrim";
    private const string SphereTrimChart = "SphereTrim";

    private static SurfacePatch? TryBuildSphereTrimChart(BrepBody body, FaceId face, bool sameSense, SphereSurface sphere,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId,
        out string? failure)
    {
        failure = null;
        if (body.GetLoopIds(face) is not [var loop]) return null;
        var coedges = body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray();
        if (!coedges.Any(use => plans[use.EdgeId].CurveKind == CurveGeometryKind.BSpline3)) return null;
        var ids = FlattenLoop(coedges, plans);
        if (ids.Count < 3 || ids.Distinct().Count() != ids.Count) return null;
        var positions = vertices.ToDictionary(vertex => vertex.Id, vertex => vertex.Position);
        var directions = ids.Select(id => (positions[id] - sphere.Center) / sphere.Radius).ToArray();
        var pole = sphere.Axis.ToVector();
        var mean = directions.Aggregate(Vector3D.Zero, (sum, direction) => sum + direction);
        foreach (var center in new[] { pole, -pole, mean.TryNormalize(out var average) ? average : pole })
        {
            // The antipodal stereographic pole is outside any such bounded
            // chart. At the equator this chart has no spherical UV singularity.
            if (directions.Any(direction => center.Dot(direction) < -1e-7d)) continue;
            var reference = sphere.XAxis.ToVector();
            if (!(reference - center * reference.Dot(center)).TryNormalize(out var x)) continue;
            var y = center.Cross(x);
            var uv = directions.Select(direction => (U: direction.Dot(x) / (1d + direction.Dot(center)),
                V: direction.Dot(y) / (1d + direction.Dot(center)))).ToArray();
            var area = SignedArea(uv);
            if (double.Abs(area) <= Epsilon || (area > 0d) != sameSense)
            { failure ??= "The spherical trim does not enclose the support side of the chart."; continue; }
            var candidate = TryBuildConformingChart(face, sameSense, new(SurfaceMeshSupportKind.Sphere, Sphere: sphere),
                [new(loop, ids, uv, false, area)], 1d, Evaluate, ExceedsStep,
                policy, vertices, ref nextId, SphereTrimChart, out var chartFailure);
            if (candidate is not null) return candidate;
            failure = chartFailure ?? "The spherical trim could not be lifted in a shared chart.";

            Point3D Evaluate(double u, double v)
            {
                var square = u * u + v * v;
                var unit = (x * (2d * u) + y * (2d * v) + center * (1d - square)) / (1d + square);
                return sphere.Center + unit * sphere.Radius;
            }

            bool ExceedsStep(Point3D a, Point3D b)
            {
                var p = Evaluate(a.X, a.Y);
                var q = Evaluate(b.X, b.Y);
                var midpoint = Evaluate((a.X + b.X) / 2d, (a.Y + b.Y) / 2d);
                return (midpoint - (p + (q - p) * 0.5d)).Length > policy.TargetChordalError
                    || ((p - sphere.Center) / sphere.Radius).Dot((q - sphere.Center) / sphere.Radius) < double.Cos(policy.TargetNormalErrorRadians);
            }
        }
        failure ??= "The trim does not fit a single regular spherical chart.";
        return null;
    }

    private static SurfacePatch? TryBuildCylinderTrimChart(BrepBody body, FaceId face, bool sameSense, CylinderSurface cylinder,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId,
        out string? failure)
    {
        failure = null;
        var loops = body.GetLoopIds(face);
        if (loops.Count is < 1 or > 2) return null;
        var byId = vertices.ToDictionary(vertex => vertex.Id);
        var trims = new List<SurfaceMeshTrimLoop>(loops.Count);
        foreach (var loop in loops)
        {
            var ids = FlattenLoop(body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray(), plans);
            if (ids.Count < 3 || ids.Distinct().Count() != ids.Count) return null;
            var projected = ids.Select(id => TryProjectPointToCylinderUv(cylinder, byId[id].Position)).ToArray();
            if (projected.Any(uv => uv is null)) return null;
            var chart = UnwrapPeriodicU(projected.Select(uv => uv!.Value).ToArray());
            if (double.Abs(chart[0].U - chart[^1].U) >= double.Pi
                || chart.Max(uv => uv.U) - chart.Min(uv => uv.U) >= double.Tau - Epsilon) return null;
            trims.Add(new(loop, ids, chart, false, SignedArea(chart)));
        }
        var outer = trims.MaxBy(trim => double.Abs(trim.SignedArea))!;
        var holes = trims.Where(trim => trim != outer).Select(trim =>
        {
            var shift = double.Tau * double.Round((outer.LocalCoordinates.Average(p => p.U) - trim.LocalCoordinates.Average(p => p.U)) / double.Tau);
            return trim with { IsInner = true, LocalCoordinates = trim.LocalCoordinates.Select(p => (p.U + shift, p.V)).ToArray() };
        }).ToArray();
        var ordered = new[] { outer }.Concat(holes).ToArray();
        var step = double.Tau / ResolveCircleSegments(cylinder.Radius, double.Tau, policy);
        return TryBuildConformingChart(face, sameSense, new(SurfaceMeshSupportKind.Cylinder, Cylinder: cylinder), ordered,
            cylinder.Radius, cylinder.Evaluate, (a, b) => double.Abs(a.X - b.X) > step * cylinder.Radius,
            policy, vertices, ref nextId, CylinderTrimChart, out failure);
    }

    private static SurfacePatch? TryBuildConformingChart(FaceId face, bool sameSense, SurfaceMeshSupport support,
        IReadOnlyList<SurfaceMeshTrimLoop> ordered, double scaleU, Func<double, double, Point3D> evaluate,
        Func<Point3D, Point3D, bool> exceedsStep, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices,
        ref int nextId, string chartId, out string? failure)
    {
        failure = null;
        var byId = vertices.ToDictionary(vertex => vertex.Id);
        var outer = ordered[0];
        var flatById = new Dictionary<int, Point3D>();
        foreach (var trim in ordered)
        for (var i = 0; i < trim.VertexIds.Count; i++)
        {
            var uv = trim.LocalCoordinates[i];
            var id = trim.VertexIds[i];
            if ((evaluate(uv.U, uv.V) - byId[id].Position).Length > policy.TargetChordalError
                || !flatById.TryAdd(id, new(uv.U * scaleU, uv.V, 0d))) return null;
        }
        var idByFlat = new Dictionary<Point3D, int>();
        foreach (var (id, point) in flatById)
            if (!idByFlat.TryAdd(point, id)) return null;
        IReadOnlyList<Point3D> Flatten(SurfaceMeshTrimLoop trim) => trim.VertexIds.Select(id => flatById[id]).ToArray();
        if (!PlanarPolygonTriangulator.TryTriangulateWithHoles(Flatten(outer), ordered.Skip(1).Select(Flatten).ToArray(), new(0d, 0d, 1d),
            out var points, out var indices, out var triangulationFailure) || points.Any(point => !idByFlat.ContainsKey(point)))
        { failure = $"Chart triangulation failed ({triangulationFailure})."; return null; }
        var seed = new List<SurfaceMeshCell>();
        for (var i = 0; i < indices.Count; i += 3)
            seed.Add(new TriangleCell([idByFlat[points[indices[i]]], idByFlat[points[indices[i + 1]]], idByFlat[points[indices[i + 2]]]]));
        var cells = PreserveBoundaryVerticesInParameterSpace(seed, ordered);
        // Keep every shared edge sample. Mark interior diagonals once per
        // round, then split both uses of each marked edge.
        var boundary = new HashSet<(int, int)>();
        foreach (var trim in ordered)
        for (var i = 0; i < trim.VertexIds.Count; i++)
            boundary.Add(Key(trim.VertexIds[i], trim.VertexIds[(i + 1) % trim.VertexIds.Count]));
        var triangles = cells.Select(cell => (A: cell.VertexIds[0], B: cell.VertexIds[1], C: cell.VertexIds[2])).ToList();
        var triangulatedEdges = triangles.SelectMany(t => new[] { Key(t.A, t.B), Key(t.B, t.C), Key(t.C, t.A) }).ToHashSet();
        if (!boundary.IsSubsetOf(triangulatedEdges)) { failure = "Chart triangulation lost a shared boundary sample."; return null; }
        var boundaryVertices = flatById.Keys.ToHashSet();
        var added = new List<SurfaceMeshVertex>();
        var firstNewId = nextId;
        for (var level = 0; ; level++)
        {
            var split = new Dictionary<(int, int), int>();
            foreach (var (a, b, c) in triangles)
            {
                Mark(a, b);
                Mark(b, c);
                Mark(c, a);
            }
            if (split.Count == 0) break;
            if (level >= policy.MaxRefinementDepth || triangles.Count + 2 * split.Count > 65_536)
            { failure = $"Chart did not meet angular tolerance at refinement level {level} with {triangles.Count} triangles."; return null; }
            var refined = new List<(int, int, int)>(triangles.Count + 2 * split.Count);
            foreach (var (a, b, c) in triangles) SplitTriangle(a, b, c);
            triangles = refined;

            void Mark(int a, int b)
            {
                var key = Key(a, b);
                var pa = flatById[a];
                var pb = flatById[b];
                if (boundary.Contains(key) || split.ContainsKey(key)) return;
                // A diagonal joining shared samples must have a face-owned
                // vertex. Otherwise both supports can emit the same chord.
                if (!exceedsStep(pa, pb)
                    && !(boundaryVertices.Contains(a) && boundaryVertices.Contains(b))) return;
                var mid = new Point3D((pa.X + pb.X) / 2d, (pa.Y + pb.Y) / 2d, 0d);
                var id = firstNewId + added.Count;
                split.Add(key, id);
                flatById.Add(id, mid);
                var u = mid.X / scaleU;
                added.Add(new(id, evaluate(u, mid.Y), u, mid.Y));
            }

            void SplitTriangle(int a, int b, int c)
            {
                var ab = split.GetValueOrDefault(Key(a, b), -1);
                var bc = split.GetValueOrDefault(Key(b, c), -1);
                var ca = split.GetValueOrDefault(Key(c, a), -1);
                if (ab >= 0 && bc >= 0 && ca >= 0)
                    refined.AddRange([(a, ab, ca), (ab, b, bc), (ca, bc, c), (ab, bc, ca)]);
                else if (ab >= 0 && bc >= 0) AddTwo(a, b, c, ab, bc);
                else if (bc >= 0 && ca >= 0) AddTwo(b, c, a, bc, ca);
                else if (ca >= 0 && ab >= 0) AddTwo(c, a, b, ca, ab);
                else if (ab >= 0) AddOne(a, b, c, ab);
                else if (bc >= 0) AddOne(b, c, a, bc);
                else if (ca >= 0) AddOne(c, a, b, ca);
                else refined.Add((a, b, c));
            }
            void AddOne(int a, int b, int c, int m) => refined.AddRange([(a, m, c), (m, b, c)]);
            void AddTwo(int a, int b, int c, int ab, int bc)
            {
                if ((flatById[ab] - flatById[c]).LengthSquared <= (flatById[a] - flatById[bc]).LengthSquared)
                    refined.AddRange([(a, ab, c), (ab, bc, c), (ab, b, bc)]);
                else
                    refined.AddRange([(a, ab, bc), (a, bc, c), (ab, b, bc)]);
            }
        }
        vertices.AddRange(added);
        nextId += added.Count;
        var oriented = triangles.Select(t => (SurfaceMeshCell)new TriangleCell(Orient([t.A, t.B, t.C], sameSense))).ToArray();
        return new(face, support, ordered.Select(trim => trim.LoopId).ToArray(), oriented, sameSense,
            TrimLoopData: ordered, ChartId: chartId);

        static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
    }
}
