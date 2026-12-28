using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public static partial class SurfaceMeshIrTessellator
{
    private const string ConeAnyTrimChart = "ConeAnyTrim";

    /// <summary>
    /// The chart for a face on a round surface that no planner for a known shape takes: any loop with any openings, as long as it does
    /// not go round the surface. A cone is laid out flat as it is, so its apex may be a corner of the face, and a sphere is seen from the
    /// point opposite the middle of the face.
    /// </summary>
    private static SurfacePatch? TryBuildAnyTrimChart(BrepBody body, FaceId face, bool sameSense, SurfaceGeometry surface,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId,
        out string? failure)
    {
        failure = null;
        var loops = body.GetLoopIds(face); if (loops.Count == 0) return null;
        var positions = ChartBoundaryPositions(body, loops, plans);
        var rings = loops.Select(loop => (Loop: loop, Ids: FlattenLoop(body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray(), plans))).ToArray();
        if (rings.Any(ring => ring.Ids.Count < 3)) return null;

        Func<Point3D, (double U, double V)?> project; Func<double, double, Point3D> evaluate; Func<Point3D, Vector3D> normal; SurfaceMeshSupport support; string chart;
        double scaleU, scaleV; var period = 0d; var periodV = 0d; var turn = double.Cos(policy.TargetNormalErrorRadians);
        switch (surface.Kind)
        {
            case SurfaceGeometryKind.Plane when surface.Plane is { } flatSurface:
                (support, chart) = (new(SurfaceMeshSupportKind.Plane, Plane: flatSurface), SphereTrimChart);
                project = p => ToPlaneLocal(flatSurface, p); evaluate = flatSurface.Evaluate; normal = _ => flatSurface.Normal.ToVector(); scaleU = scaleV = 1d;
                break;
            case SurfaceGeometryKind.Cylinder when surface.Cylinder is { } c:
                (support, chart) = (new(SurfaceMeshSupportKind.Cylinder, Cylinder: c), CylinderTrimChart);
                project = p => TryProjectPointToCylinderUv(c, p); evaluate = c.Evaluate; period = double.Tau; scaleU = c.Radius; scaleV = 1d;
                normal = p => { var v = p - c.Origin; var a = c.Axis.ToVector(); return Unit(v - a * v.Dot(a)); };
                break;
            case SurfaceGeometryKind.Torus when surface.Torus is { } t:
                (support, chart) = (new(SurfaceMeshSupportKind.Torus, Torus: t), TorusTrimChart);
                project = p => TryProjectPointToTorusUv(t, p); evaluate = t.Evaluate; period = periodV = double.Tau; scaleU = t.MajorRadius; scaleV = t.MinorRadius;
                normal = p => { var v = p - t.Center; var a = t.Axis.ToVector(); return Unit(p - (t.Center + Unit(v - a * v.Dot(a)) * t.MajorRadius)); };
                break;
            case SurfaceGeometryKind.Cone when surface.Cone is { } k:
            {
                (support, chart) = (new(SurfaceMeshSupportKind.Cone, Cone: k), ConeAnyTrimChart);
                Vector3D? middleway = null; var axis = k.Axis.ToVector(); var (sine, cosine) = double.SinCos(k.SemiAngleRadians); var x = Unit(k.ReferenceAxis.ToVector() - axis * k.ReferenceAxis.ToVector().Dot(axis)); var y = axis.Cross(x);
                // The middle of the angles that the face takes up, so that the cut of the flat cone lies behind it. At the apex there is no angle.
                var most = 0d;
                foreach (var ring in rings)
                {
                    var angles = ring.Ids.Select(id => positions[id] - k.Apex).Where(v => v.Length > 1e-7).Select(v => double.Atan2(v.Dot(y), v.Dot(x))).ToArray();
                    for (var i = 1; i < angles.Length; i++) angles[i] = Near(angles[i], angles[i - 1], double.Tau);
                    if (angles.Length == 0 || angles.Max() - angles.Min() is var wide && wide <= most) continue;
                    if (wide > double.Tau - 1e-6) { failure = "The face goes round the cone."; return null; }
                    most = wide; var (sin, cos) = double.SinCos((angles.Max() + angles.Min()) / 2); middleway = x * cos + y * sin;
                }
                if (middleway is { } m) { x = m; y = axis.Cross(x); }
                project = p => { var v = p - k.Apex; var u = double.Atan2(v.Dot(y), v.Dot(x)) * sine; return v.Length < 1e-9 ? (0d, 0d) : (v.Length * double.Cos(u), -v.Length * double.Sin(u)); };
                evaluate = (a, b) => { var s = double.Hypot(a, b); if (s < 1e-12) return k.Apex; var u = double.Atan2(-b, a) / sine; return k.Apex + axis * (s * cosine) + (x * double.Cos(u) + y * double.Sin(u)) * (s * sine); };
                normal = p => { var v = p - k.Apex; var r = v - axis * v.Dot(axis); return r.Length < 1e-9 ? Vector3D.Zero : Unit(r) * cosine - axis * sine; };
                scaleU = scaleV = 1d;
                break;
            }
            case SurfaceGeometryKind.Sphere when surface.Sphere is { } s:
            {
                (support, chart) = (new(SurfaceMeshSupportKind.Sphere, Sphere: s), SphereTrimChart);
                var sum = rings.SelectMany(ring => ring.Ids).Aggregate(Vector3D.Zero, (a, id) => a + (positions[id] - s.Center)); if (sum.Length < Epsilon) { failure = "The face has no middle."; return null; }
                var middle = Unit(sum); var x = Unit(double.Abs(middle.X) > 0.8 ? new Vector3D(0, 1, 0) - middle * middle.Y : new Vector3D(1, 0, 0) - middle * middle.X); var y = middle.Cross(x);
                if (rings.SelectMany(ring => ring.Ids).Any(id => Unit(positions[id] - s.Center).Dot(middle) < -0.8)) { failure = "The face goes round the sphere."; return null; }
                project = p => { var d = Unit(p - s.Center); var w = 1 + d.Dot(middle); return (d.Dot(x) / w, d.Dot(y) / w); };
                evaluate = (u, v) => { var q = u * u + v * v; return s.Center + (x * (2 * u) + y * (2 * v) + middle * (1 - q)) * (s.Radius / (1 + q)); };
                normal = p => Unit(p - s.Center); scaleU = scaleV = 2 * s.Radius;
                break;
            }
            default: return null;
        }

        var trims = new List<SurfaceMeshTrimLoop>();
        foreach (var (loop, ids) in rings)
        {
            var at = ids.Select(id => project(positions[id])).ToArray(); if (at.Any(p => p is null)) { failure = "A corner has no place in the chart."; return null; }
            var flat = at.Select(p => p!.Value).ToArray();
            for (var i = 1; i < flat.Length; i++) flat[i] = (Near(flat[i].U, flat[i - 1].U, period), Near(flat[i].V, flat[i - 1].V, periodV));
            if (period > 0 && double.Abs(Near(flat[0].U, flat[^1].U, period) - flat[0].U) > 1e-6 || periodV > 0 && double.Abs(Near(flat[0].V, flat[^1].V, periodV) - flat[0].V) > 1e-6) { failure = "A loop goes round the surface."; return null; }
            trims.Add(new(loop, ids, flat, false, SignedArea(flat)));
        }
        var outer = trims.MaxBy(trim => double.Abs(trim.SignedArea))!; var (midU, midV) = (outer.LocalCoordinates.Average(p => p.U), outer.LocalCoordinates.Average(p => p.V));
        var ordered = trims.Where(trim => trim != outer).Select(trim =>
        {
            var (du, dv) = (Near(trim.LocalCoordinates[0].U, midU, period) - trim.LocalCoordinates[0].U, Near(trim.LocalCoordinates[0].V, midV, periodV) - trim.LocalCoordinates[0].V);
            return trim with { IsInner = true, LocalCoordinates = trim.LocalCoordinates.Select(p => (p.U + du, p.V + dv)).ToArray() };
        }).Prepend(outer).ToArray();

        // Loops that touch at a corner, or one that comes by twice, have it more than once. Each time it gets a name of its own, a hair inside the face.
        var often = ordered.SelectMany(trim => trim.VertexIds).GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(); var twins = new Dictionary<int, int>();
        if (often.Count > 0)
            ordered = ordered.Select(trim =>
            {
                var ids = trim.VertexIds.ToArray(); var at = trim.LocalCoordinates.ToArray(); var left = trim.SignedArea > 0 == !trim.IsInner ? 1 : -1;
                for (var i = 0; i < ids.Length; i++)
                {
                    if (!often.Contains(ids[i])) continue;
                    Vector3D To((double U, double V) q) => Unit(new((q.U - trim.LocalCoordinates[i].U) * scaleU, (q.V - trim.LocalCoordinates[i].V) * scaleV, 0));
                    var back = To(trim.LocalCoordinates[(i + ids.Length - 1) % ids.Length]); var ahead = To(trim.LocalCoordinates[(i + 1) % ids.Length]);
                    var inward = (ahead + back) * (ahead.Cross(back).Z * left >= 0 ? 1 : -1); inward = inward.Length < 1e-3 ? new(-ahead.Y * left, ahead.X * left, 0) : Unit(inward);
                    var twin = -2 - twins.Count; twins[twin] = ids[i]; positions[twin] = positions[ids[i]]; ids[i] = twin; at[i] = (at[i].U + inward.X * 1e-6 / scaleU, at[i].V + inward.Y * 1e-6 / scaleV);
                }
                return trim with { VertexIds = ids, LocalCoordinates = at };
            }).ToArray();

        var patch = TryBuildConformingChart(face, sameSense, support, ordered, positions, new(scaleU, scaleV, SeedInterior: true), evaluate, TooLong, policy, vertices, ref nextId, chart, out failure)
            ?? TryBuildConformingChart(face, sameSense, support, ordered, positions, new(scaleU, scaleV), evaluate, TooLong, policy, vertices, ref nextId, chart, out failure);
        // Where curves touch, their chords may cross. With more samples they no longer do.
        if (patch is null && (failure?.Contains(nameof(PlanarPolygonTriangulationFailure.NonSimple)) == true || failure?.Contains(nameof(PlanarPolygonTriangulationFailure.TriangulationFailed)) == true))
            foreach (var id in rings.SelectMany(ring => ring.Ids)) policy.Rims?.Stalled.Add(id);
        if (patch is null || twins.Count == 0) return patch;
        int Real(int id) => twins.GetValueOrDefault(id, id);
        return patch with { TrimLoopData = ordered.Select(trim => trim with { VertexIds = trim.VertexIds.Select(Real).ToArray() }).ToArray(), Cells = patch.Cells.Select(cell => (SurfaceMeshCell)new TriangleCell(cell.VertexIds.Select(Real).ToArray())).ToArray() };

        bool TooLong(Point3D a, Point3D b)
        {
            var (p, q) = (evaluate(a.X / scaleU, a.Y / scaleV), evaluate(b.X / scaleU, b.Y / scaleV)); var middle = evaluate((a.X + b.X) / (2 * scaleU), (a.Y + b.Y) / (2 * scaleV));
            if ((middle - (p + (q - p) * 0.5)).Length > policy.TargetChordalError) return true;
            // Next to an apex the normal turns however short the edge is.
            return surface.Kind != SurfaceGeometryKind.Cone && normal(p).Dot(normal(q)) < turn;
        }

        static Vector3D Unit(Vector3D v) => v.TryNormalize(out var unit) ? unit : Vector3D.Zero;
        static double Near(double value, double to, double period) => period > 0 ? value + period * double.Round((to - value) / period) : value;
    }

    /// <summary>
    /// The faces on round surfaces whose patch runs along an edge twice the same way, or does not have the loops of the face as its rim. Where
    /// the mesh has an edge that two faces run along the same way, also those whose rim runs against their loops.
    /// </summary>
    private static List<FaceId> UnsoundPatches(BrepBody body, IReadOnlyList<SurfacePatch> patches, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans)
    {
        var rims = new Dictionary<FaceId, HashSet<(int, int)>>(); var unsound = new HashSet<FaceId>(); var all = new HashSet<(int, int)>(); var doubled = new HashSet<(int, int)>();
        foreach (var group in patches.GroupBy(patch => patch.FaceId))
        {
            var edges = new HashSet<(int, int)>(); var once = true;
            foreach (var cell in group.SelectMany(patch => patch.Cells))
                for (var i = 0; i < cell.VertexIds.Count; i++) once &= edges.Add((cell.VertexIds[i], cell.VertexIds[(i + 1) % cell.VertexIds.Count]));
            edges = edges.Where(edge => !edges.Contains((edge.Item2, edge.Item1))).ToHashSet();
            foreach (var edge in edges) if (!all.Add(edge)) doubled.Add(edge);
            if (group.First().Support.Kind is not (SurfaceMeshSupportKind.Plane or SurfaceMeshSupportKind.Cylinder or SurfaceMeshSupportKind.Cone or SurfaceMeshSupportKind.Sphere or SurfaceMeshSupportKind.Torus)) continue;
            rims[group.Key] = edges; if (!once) unsound.Add(group.Key);
        }
        foreach (var (face, rim) in rims)
        {
            if (unsound.Contains(face)) continue;
            // The loops as edges with how often they run each way. One that comes twice is a seam and no rim.
            var loops = new Dictionary<(int, int), (int Along, int Against)>();
            foreach (var use in body.GetLoopIds(face).SelectMany(body.GetCoedgeIds).Select(body.Topology.GetCoedge))
            {
                var ids = plans[use.EdgeId].Samples.Select(sample => sample.Id).ToArray(); if (use.IsReversed) Array.Reverse(ids);
                for (var i = 0; i + 1 < ids.Length; i++)
                {
                    var (a, b) = (ids[i], ids[i + 1]); var key = a < b ? (a, b) : (b, a); var (along, against) = loops.GetValueOrDefault(key);
                    loops[key] = a < b ? (along + 1, against) : (along, against + 1);
                }
            }
            var outline = loops.Where(edge => edge.Value.Along + edge.Value.Against == 1).ToArray();
            if (outline.Length != rim.Count || outline.Any(edge => !rim.Contains(edge.Key) && !rim.Contains((edge.Key.Item2, edge.Key.Item1)))
                || rim.Overlaps(doubled) && outline.Any(edge => !rim.Contains(edge.Value.Along == 1 ? edge.Key : (edge.Key.Item2, edge.Key.Item1)))) unsound.Add(face);
        }
        return patches.Select(patch => patch.FaceId).Distinct().Where(unsound.Contains).ToList();
    }
}
