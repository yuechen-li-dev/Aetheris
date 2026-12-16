using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

/// <summary>Presentation-only boundaries. Keep all BRep edges and their samples for
/// conforming adjacent triangles, inspection, and STEP round trips.</summary>
public static class DisplayEdgeVisibility
{
    public static IEnumerable<DisplayEdgePolyline> Visible(BrepBody body, IReadOnlyList<DisplayEdgePolyline> edges,
        bool drawing = false)
    {
        if (!drawing && !body.Geometry.Surfaces.Any(s => s.Value.Cylinder is not null)) return edges;
        var owners = new Dictionary<EdgeId, (FaceId First, FaceId Second, int Count)>();
        foreach (var face in body.Topology.Faces)
        foreach (var loop in face.LoopIds)
        foreach (var use in body.Topology.GetLoop(loop).CoedgeIds)
        {
            var id = body.Topology.GetCoedge(use).EdgeId;
            owners[id] = owners.TryGetValue(id, out var pair) ? (pair.First, face.Id, pair.Count + 1) : (face.Id, default, 1);
        }
        return edges.Where(edge => !IsSeam(edge.EdgeId));

        bool IsSeam(EdgeId edge)
        {
            // Open and non-manifold boundaries remain visible. A periodic wall may
            // use the same edge twice, or be split into several coaxial patches.
            if (!owners.TryGetValue(edge, out var pair) || pair.Count != 2) return false;
            if (!body.TryGetFaceSurfaceGeometry(pair.First, out var first) ||
                !body.TryGetFaceSurfaceGeometry(pair.Second, out var second)) return false;
            if (pair.First == pair.Second) return drawing || first?.Cylinder is not null;
            if (first?.Cylinder is { } a && second?.Cylinder is { } b)
                return BrepSplitFaceMerge.SameCylinder(a, b, 1e-7);
            if (drawing && first?.Plane is { } p && second?.Plane is { } q)
                return p.Normal.ToVector().Cross(q.Normal.ToVector()).Length < 1e-7
                    && double.Abs((q.Origin - p.Origin).Dot(p.Normal.ToVector())) < 1e-7;
            return false;
        }
    }
}
