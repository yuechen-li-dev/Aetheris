using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

// Canonical section plus a sequence of rails, split at the original face boundaries.
// Four scalars per column: x, y and the forward tangent in the section plane.
internal sealed record PrismPlan(DisplayFaceMeshPatch Cap, FaceId Top, double TopZ,
    IReadOnlyList<DisplayEdgePolyline> Edges, IReadOnlyList<(FaceId Face, int Count)> Bands, double[] Columns);

public static partial class BrepDisplayTessellator
{
    // Admit a complete, unmodified XY profile extrusion only. The two caps must
    // share every span in projection. Preserve the normal mesher for other trims.
    internal static PrismPlan? PlanPrism(BrepBody body, DisplayTessellationOptions options)
    {
        if (!body.Geometry.Surfaces.Any(s => s.Value.LinearExtrusion.HasValue)) return null;
        using var prismPhase = BuildPerfTrace.Phase("mesh.prism");
        var caps = new List<(FaceId Face, double Z)>();
        var sides = new List<FaceId>();
        foreach (var face in body.Topology.Faces.OrderBy(f => f.Id.Value))
        {
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var surface) || surface is null) return null;
            if (surface.Plane is { } plane && double.Abs(plane.Normal.ToVector().Z) == 1)
                caps.Add((face.Id, plane.Origin.Z));
            else if (surface.Plane is { } wall && wall.Normal.ToVector().Z == 0
                || surface.Cylinder is { } cylinder && double.Abs(cylinder.Axis.ToVector().Z) == 1
                || surface.LinearExtrusion is { Directrix.BSpline3: { Degree: 3, KnotMultiplicities: [4, 4] },
                    ExtrusionVector.X: 0, ExtrusionVector.Y: 0 }) sides.Add(face.Id);
            else return null;
        }
        if (caps.Count != 2 || sides.Count == 0) return null;
        double NormalZ(FaceId face) => body.GetFaceSurface(face).Plane!.Value.Normal.ToVector().Z
            * (body.Bindings.GetFaceBinding(face).Orientation.IsAlignedWithSurface ? 1 : -1);
        caps.Sort((a, b) => a.Z.CompareTo(b.Z));
        var (bottom, z0) = caps[0];
        var (top, z1) = caps[1];
        if (NormalZ(bottom) != -1 || NormalZ(top) != 1) return null;
        if (!float.IsFinite((float)z0) || !float.IsFinite((float)z1) || (float)z1 <= (float)z0) return null;

        var budget = DisplayTessellationExecutionBudget.CreateDefault();
        try
        {
            IEnumerable<EdgeId> Edges(FaceId face) => body.GetLoopIds(face).SelectMany(body.GetCoedgeIds)
                .Select(id => body.Topology.GetCoedge(id).EdgeId);
            var lower = Edges(bottom).ToHashSet();
            var upper = Edges(top).ToHashSet();
            if (lower.Count != sides.Count || upper.Count != sides.Count) return null;
            var samples = new Dictionary<EdgeId, DisplayEdgePolyline>();
            using (BuildPerfTrace.Phase("mesh.prism.edges"))
            foreach (var edge in body.Topology.Edges.OrderBy(e => e.Id.Value))
            {
                budget.ThrowIfExpired("PrismEdges");
                var result = TessellateEdge(body, edge.Id, options);
                if (!result.IsSuccess || result.Diagnostics.Count != 0 || result.Value.Points.Count < 2) return null;
                samples.Add(edge.Id, result.Value);
            }
            KernelResult<DisplayFaceMeshPatch> cap;
            using (BuildPerfTrace.Phase("mesh.prism.cap"))
                cap = TessellateFace(body, bottom, options, budget);
            if (!cap.IsSuccess || cap.Diagnostics.Count != 0 || cap.Value.Normals.Any(n => n.Z != -1)) return null;
            // Alone, the cap has no flat neighbour to split an edge with, so its rim still matches the side strips.
            if (FlatFaceCellSettings.For(options.FlatFaces) is { } cells)
                cap = KernelResult<DisplayFaceMeshPatch>.Success(FlatFaceCells.Apply(body, [cap.Value], cells)[0]);
            // Cancel interior half-edges. The reversed cap perimeter gives the
            // required direction of the bottom row of every outward side strip.
            // Arc evaluation from opposite ends can differ by a few ulps near
            // zero. Snap to the actual cap sample only when the key is unique.
            static (double, double) Key(Point3D p) => (double.Round(p.X, 9), double.Round(p.Y, 9));
            var canonical = new Dictionary<(double, double), Point3D>();
            var boundary = new HashSet<((double, double), (double, double))>();
            using (BuildPerfTrace.Phase("mesh.prism.boundary"))
            {
                foreach (var p in cap.Value.Positions)
                    if (!canonical.TryAdd(Key(p), p) && canonical[Key(p)] != p) return null;
                var tris = cap.Value.TriangleIndices;
                var points = cap.Value.Positions;
                for (int i = 0; i < tris.Count; i += 3)
                {
                    // Reject sections that collapse or change winding at WebGPU precision.
                    var a = points[tris[i]];
                    var b = points[tris[i + 1]];
                    var c = points[tris[i + 2]];
                    var cross = ((float)b.X - (float)a.X) * ((float)c.Y - (float)a.Y)
                        - ((float)b.Y - (float)a.Y) * ((float)c.X - (float)a.X);
                    if (!float.IsFinite(cross) || cross >= 0) return null;
                    for (int j = 0; j < 3; j++)
                    {
                        var from = Key(points[tris[i + j]]);
                        var to = Key(points[tris[i + (j + 1) % 3]]);
                        if (from == to || !boundary.Remove((from, to)) && !boundary.Add((to, from))) return null;
                    }
                }
            }
            using var bandPhase = BuildPerfTrace.Phase("mesh.prism.bands");
            var bands = new List<(FaceId, int)>();
            var columns = new List<double>();
            foreach (var face in sides)
            {
                budget.ThrowIfExpired("PrismBands");
                var edges = Edges(face).ToArray();
                if (edges.Length is not (2 or 4)) return null;
                if (edges.Where(lower.Contains).ToArray() is not [var lo] ||
                    edges.Where(upper.Contains).ToArray() is not [var hi]) return null;
                lower.Remove(lo);
                upper.Remove(hi);
                var rail = samples[lo].Points;
                var other = samples[hi].Points;
                if (rail.Count != other.Count || !body.TryGetEdgeCurveGeometry(lo, out var curve) || curve is null) return null;
                foreach (var id in edges.Where(id => id != lo && id != hi))
                {
                    var generator = samples[id].Points;
                    if (generator.Count != 2 || Key(generator[0]) != Key(generator[1])
                        || double.Min(generator[0].Z, generator[1].Z) != z0
                        || double.Max(generator[0].Z, generator[1].Z) != z1) return null;
                }
                var derivatives = new List<Vector3D>();
                if (curve.BSpline3 is { Degree: 3, KnotMultiplicities: [4, 4] } spline)
                {
                    var actual = CurveSampler.SampleBezier(spline.ControlPoints, options, derivatives);
                    if (actual.Count != rail.Count || !actual.Select(Key).SequenceEqual(rail.Select(Key))) return null;
                }
                else if (curve.Kind is not (CurveGeometryKind.Line3 or CurveGeometryKind.Circle3)) return null;
                var forward = boundary.Contains((Key(rail[0]), Key(rail[1])));
                var step = forward ? 1 : -1;
                for (int i = 0; i < rail.Count; i++)
                {
                    var k = forward ? i : rail.Count - 1 - i;
                    var p = rail[k];
                    if (Key(p) != Key(other[k]) || p.Z != z0 || other[k].Z != z1) return null;
                    var delta = i == 0 ? rail[k + step] - p : p - rail[k - step];
                    if (i > 0 && !boundary.Remove((Key(rail[k - step]), Key(p)))) return null;
                    var tangent = delta;
                    if (derivatives.Count > 0) tangent = derivatives[k];
                    if (curve.Circle3 is { } arc) tangent = new(arc.Center.Y - p.Y, p.X - arc.Center.X, 0);
                    if (tangent.Dot(delta) < 0) tangent = -tangent;
                    if (!(tangent.Dot(delta) > 0) || tangent.Length is < 1e-12 or > 1e18) return null;
                    if (!canonical.TryGetValue(Key(p), out var sample)) return null;
                    columns.AddRange([sample.X, sample.Y, tangent.X, tangent.Y]);
                }
                bands.Add((face, rail.Count));
            }
            return boundary.Count == 0 ? new(cap.Value, top, z1, samples.Values.ToArray(), bands, columns.ToArray()) : null;
        }
        catch (DisplayTessellationTimeoutException) { return null; }
    }
}
