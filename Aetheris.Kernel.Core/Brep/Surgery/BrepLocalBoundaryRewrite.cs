using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Surgery;

/// <summary>Copies the retained boundary and rebinds only the edges changed by a proved local edit.</summary>
internal static class BrepLocalBoundaryRewrite
{
    internal sealed record SharpEdgeEdit(IReadOnlySet<EdgeId> RemovedArcs, IReadOnlySet<EdgeId> MergedRails,
        Edge Sharp, IReadOnlyDictionary<VertexId, VertexId> Corners, IReadOnlyDictionary<VertexId, Point3D> Points);

    internal static BrepBody Apply(BrepBody source, IReadOnlySet<FaceId> removedFaces, IReadOnlySet<LoopId> removedLoops,
        SharpEdgeEdit? sharpen = null)
    {
        var topology = new TopologyModel();
        var geometry = new BrepGeometryStore();
        var bindings = new BrepBindingModel();
        var points = new Dictionary<VertexId, Point3D>();
        var rebound = new HashSet<EdgeId>();
        var nextCurve = source.Geometry.Curves.Select(pair => pair.Key.Value).DefaultIfEmpty().Max();
        VertexId Vertex(VertexId old) => sharpen?.Corners.GetValueOrDefault(old, old) ?? old;
        Point3D Point(VertexId id) => sharpen is not null && sharpen.Points.TryGetValue(id, out var corner)
            ? corner : source.TryGetVertexPoint(id, out var point) ? point : throw new ArgumentException("Missing boundary vertex.");

        void RetainVertex(VertexId id)
        {
            if (!points.TryAdd(id, Point(id))) return;
            topology.AddVertex(new(id));
        }

        Edge RetainEdge(EdgeId id)
        {
            if (topology.TryGetEdge(id, out var existing)) return existing!;
            var sharp = sharpen is not null && id == sharpen.Sharp.Id;
            var original = sharp ? sharpen!.Sharp : source.Topology.GetEdge(id);
            var edge = original with { StartVertexId = Vertex(original.StartVertexId), EndVertexId = Vertex(original.EndVertexId) };
            RetainVertex(edge.StartVertexId);
            RetainVertex(edge.EndVertexId);
            topology.AddEdge(edge);
            if (sharp || edge != original)
            {
                var start = points[edge.StartVertexId];
                var end = points[edge.EndVertexId];
                var delta = end - start;
                if (!delta.TryNormalizeNonzero(out var axis))
                    throw new ArgumentException("The local edit would collapse a retained edge.");
                if (!sharp && !ExtendsOriginalLine())
                    throw new ArgumentException("A retained edge must extend along its original line without reversing.");
                var curve = new CurveGeometryId(++nextCurve);
                geometry.AddCurve(curve, CurveGeometry.FromLine(new Line3Curve(start, Direction3D.Create(axis))));
                bindings.AddEdgeBinding(new(id, curve, new(0, delta.Length)));
                rebound.Add(id);

                bool ExtendsOriginalLine() =>
                    source.Geometry.GetCurve(source.Bindings.GetEdgeBinding(id).CurveGeometryId).Line3 is { } line
                    && (start - line.Origin).Cross(line.Direction.ToVector()).Length <= 1e-7
                    && (end - line.Origin).Cross(line.Direction.ToVector()).Length <= 1e-7
                    && (Point(original.EndVertexId) - Point(original.StartVertexId)).Dot(delta) > 0;
            }
            else
            {
                var binding = source.Bindings.GetEdgeBinding(id);
                if (!geometry.TryGetCurve(binding.CurveGeometryId, out _))
                    geometry.AddCurve(binding.CurveGeometryId, source.Geometry.GetCurve(binding.CurveGeometryId));
                bindings.AddEdgeBinding(binding);
            }
            return edge;
        }

        foreach (var face in source.Topology.Faces.Where(face => !removedFaces.Contains(face.Id)))
        {
            var loops = face.LoopIds.Where(id => !removedLoops.Contains(id)).ToArray();
            foreach (var id in loops)
            {
                var loop = source.Topology.GetLoop(id);
                if (loop.VertexLoopVertexId is { } pole)
                {
                    RetainVertex(pole);
                    if (!source.Bindings.TryGetVertexLoopParameterBinding(id, out var parameter))
                        throw new ArgumentException("The retained pole has no parameter binding.");
                    bindings.AddVertexLoopParameterBinding(parameter);
                }
                var uses = loop.CoedgeIds.Select(source.Topology.GetCoedge)
                    .Where(use => sharpen?.RemovedArcs.Contains(use.EdgeId) != true).ToArray();
                for (var i = 0; i < uses.Length; i++)
                {
                    var use = uses[i];
                    var edgeId = sharpen?.MergedRails.Contains(use.EdgeId) == true ? sharpen.Sharp.Id : use.EdgeId;
                    var edge = RetainEdge(edgeId);
                    var directed = DirectedEdgeUse.Resolve(source.Topology.GetEdge(use.EdgeId), use.IsReversed);
                    var from = Vertex(directed.StartVertexId);
                    var to = Vertex(directed.EndVertexId);
                    var reversed = from == edge.EndVertexId && to == edge.StartVertexId;
                    if (from != edge.StartVertexId || to != edge.EndVertexId)
                    {
                        if (!reversed) throw new ArgumentException("A changed coedge cannot be joined to the retained boundary.");
                    }
                    topology.AddCoedge(use with { EdgeId = edgeId, IsReversed = edge.StartVertexId == edge.EndVertexId ? use.IsReversed : reversed,
                        NextCoedgeId = uses[(i + 1) % uses.Length].Id, PrevCoedgeId = uses[(i + uses.Length - 1) % uses.Length].Id });
                    if (!rebound.Contains(edgeId) && source.Bindings.TryGetPcurveBinding(use.Id, out var pcurve))
                        bindings.AddPcurveBinding(pcurve);
                }
                topology.AddLoop(loop with { CoedgeIds = uses.Select(use => use.Id).ToArray() });
                if (source.Bindings.TryGetFaceBoundaryRoleBinding(id, out var role))
                    bindings.AddFaceBoundaryRoleBinding(role);
            }
            topology.AddFace(face with { LoopIds = loops });
            var support = source.Bindings.GetFaceBinding(face.Id);
            if (!geometry.TryGetSurface(support.SurfaceGeometryId, out _))
                geometry.AddSurface(support.SurfaceGeometryId, source.Geometry.GetSurface(support.SurfaceGeometryId));
            bindings.AddFaceBinding(support);
        }
        foreach (var shell in source.Topology.Shells)
            topology.AddShell(shell with { FaceIds = shell.FaceIds.Where(id => !removedFaces.Contains(id)).ToArray() });
        foreach (var body in source.Topology.Bodies) topology.AddBody(body);
        return new(topology, geometry, bindings, points, null, source.ShellRepresentation);
    }
}
