using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public static partial class SurfaceMeshIrTessellator
{
    /// <summary>
    /// The same document with its flat faces filled by graded cells (<see cref="FlatFaceCells"/>), for mesh files.
    /// Faces with a simple outline and curved faces keep their cells, and every existing vertex keeps its place.
    /// Returns the document as given when the result would not be a closed outward shell.
    /// </summary>
    public static SurfaceMeshDocument WithFlatCells(BrepBody body, SurfaceMeshDocument document)
    {
        var flat = Enumerable.Range(0, document.Patches.Count).Where(i => document.Patches[i].Support.Kind == SurfaceMeshSupportKind.Plane
            && document.Patches[i].Cells.Count > 0).ToArray();
        if (flat.Length == 0) return document;
        var before = flat.Select(i => LowerPatch(document, document.Patches[i])).ToArray();
        var after = FlatFaceCells.Apply(body, before, FlatFaceCellSettings.MeshFile);

        var vertices = document.Vertices.ToList();
        var ids = new Dictionary<Point3D, int>();
        foreach (var vertex in vertices) ids.TryAdd(vertex.Position, vertex.Id);
        var next = vertices.Max(v => v.Id) + 1;
        var patches = document.Patches.ToArray();
        var simple = FlatFaceCellSettings.MeshFile.SimpleOutline;
        for (var k = 0; k < flat.Length; k++)
        {
            // Nothing added: the planner's own cells, whole polygons among them, are as good and fewer.
            var had = before[k].Positions.Distinct().Count();
            if (after[k].Cells is not { } cells || (after[k].Positions.Count == had && had <= simple)) continue;
            var map = after[k].Positions.Select(p =>
            {
                if (ids.TryGetValue(p, out var id)) return id;
                ids.Add(p, id = next++);
                vertices.Add(new(id, p));
                return id;
            }).ToArray();
            patches[flat[k]] = patches[flat[k]] with
            {
                Cells = [.. cells.Select(cell => cell with { VertexIds = [.. cell.VertexIds.Select(v => map[v])] })],
                PlanarPlannerPath = "FlatFaceCells", PlanarFeaturePlan = null,
            };
        }

        // A straight edge between two flat faces may have gained samples: read them back along the sides of the cells.
        var known = document.Vertices.Select(v => v.Id).ToHashSet();
        var gained = new Dictionary<int, HashSet<int>>();
        foreach (var i in flat)
            foreach (var cell in patches[i].Cells)
                for (var c = 0; c < cell.VertexIds.Count; c++)
                {
                    var (from, to) = (cell.VertexIds[c], cell.VertexIds[(c + 1) % cell.VertexIds.Count]);
                    if (known.Contains(to)) continue;
                    if (!gained.TryGetValue(from, out var set)) gained[from] = set = [];
                    set.Add(to);
                }
        var place = vertices.ToDictionary(v => v.Id);
        var flatFaces = flat.Select(i => patches[i].FaceId).ToHashSet();
        var boundaries = document.SharedBoundaries.Select(plan =>
        {
            if (!plan.Uses.All(use => flatFaces.Contains(use.FaceId))) return plan;
            var samples = new List<SurfaceMeshVertex> { plan.Samples[0] };
            foreach (var end in plan.Samples.Skip(1))
            {
                while (gained.TryGetValue(samples[^1].Id, out var choices) && Along(samples[^1], end, choices) is { } step) samples.Add(step);
                samples.Add(end);
            }
            return samples.Count == plan.Samples.Count ? plan : plan with { Samples = samples, CurveParameters = null, SplineParameters = null };
        }).ToArray();

        // The nearest of the choices that lies on the way from one sample to the next.
        SurfaceMeshVertex? Along(SurfaceMeshVertex from, SurfaceMeshVertex to, HashSet<int> choices)
        {
            var way = to.Position - from.Position;
            return choices.Select(id => place[id]).Where(v =>
            {
                var step = v.Position - from.Position;
                return step.Dot(way) > 0 && step.Length < way.Length && step.Cross(way).Length <= 1e-9 * way.Length * way.Length;
            }).MinBy(v => (v.Position - from.Position).Length);
        }

        var result = document with
        {
            Vertices = vertices, Patches = patches, SharedBoundaries = boundaries,
            Metrics = ComputeMetrics(vertices, patches, boundaries, patches.Sum(CountLoweredTriangles)),
        };
        return SurfaceMeshIrValidator.TryValidate(result, out _) && TryLowerToTriangleMesh(result, out _, out _, validationOnly: true) ? result : document;
    }
}
