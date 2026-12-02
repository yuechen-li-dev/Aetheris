using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    /// <summary>Fills a complete cylinder foot on a plane with an exact torus. The circular rim may be split.</summary>
    internal static (BrepBody? Body, string? Error) RoundCylinderRoot(BrepBody source,
        IReadOnlyList<EdgeId> selected, double radius)
    {
        try { return (SpliceCylinderRoot(source, selected, radius), null); }
        catch (ArgumentException error) { return (null, error.Message); }
    }

    private static BrepBody SpliceCylinderRoot(BrepBody source, IReadOnlyList<EdgeId> selected, double radius)
    {
        const double tolerance = 1e-6;
        var topology = source.Topology;
        if (selected.Count == 0 || !(radius > tolerance) || !double.IsFinite(radius))
            throw new ArgumentException("A cylinder root needs a selected rim and a finite positive radius.");

        var owner = topology.Faces.SelectMany(face => face.LoopIds.Select(loop => (loop, face.Id)))
            .ToDictionary(item => item.loop, item => item.Id);
        var usesByEdge = owner.Keys.SelectMany(loop => topology.GetLoop(loop).CoedgeIds.Select(topology.GetCoedge)).ToLookup(use => use.EdgeId);
        var rim = selected.Select(edge =>
        {
            var uses = usesByEdge[edge].ToArray();
            if (uses.Length != 2 || Curve(source, edge).Circle3 is not { } ring)
                throw new ArgumentException("A cylinder root needs a closed chain of circular edges, each with two uses.");
            var floor = uses.Where(use => Surface(source, owner[use.LoopId]).Plane.HasValue).ToArray();
            if (floor is not [var cap]) throw new ArgumentException("The root must separate a planar floor from a cylinder.");
            return (Edge: edge, Ring: ring, Cap: cap, Wall: uses.Single(use => use.Id != cap.Id));
        }).ToArray();
        var capLoop = rim[0].Cap.LoopId;
        var capFace = owner[capLoop];
        if (rim.Any(edge => edge.Cap.LoopId != capLoop || edge.Cap.IsReversed == edge.Wall.IsReversed)
            || !source.Bindings.TryGetFaceBoundaryRoleBinding(capLoop, out var loopRole) || loopRole.Role != FaceBoundaryRole.Inner
            || topology.GetLoop(capLoop).CoedgeIds.Count != rim.Length)
            throw new ArgumentException("The cylinder root must own one complete inner loop of the floor.");

        var center = rim[0].Ring.Center;
        var shaftRadius = rim[0].Ring.Radius;
        var axis = Outward(source, capFace);
        var direction = Direction3D.Create(axis);
        var wallFaces = rim.Select(item => owner[item.Wall.LoopId]).ToHashSet();
        var roundedRadius = shaftRadius + radius;
        foreach (var item in rim)
        {
            var wallFace = owner[item.Wall.LoopId];
            if (Surface(source, wallFace).Cylinder is not { } cylinder || !source.Bindings.GetFaceBinding(wallFace).Orientation.IsAlignedWithSurface
                || (item.Ring.Center - center).Length > tolerance || double.Abs(item.Ring.Radius - shaftRadius) > tolerance
                || item.Ring.Normal.ToVector().Cross(axis).Length > tolerance || cylinder.Axis.ToVector().Cross(axis).Length > tolerance
                || (cylinder.Origin - center).Cross(axis).Length > tolerance || double.Abs(cylinder.Radius - shaftRadius) > tolerance)
                throw new ArgumentException("Every rim segment must lie on the same perpendicular exterior cylinder and floor.");
        }

        var x = rim[0].Ring.XAxis.ToVector();
        var y = axis.Cross(x);
        foreach (var face in topology.Faces.Where(face => face.Id != capFace && !wallFaces.Contains(face.Id)))
        {
            var surface = Surface(source, face.Id);
            var faceAxis = surface.Cone?.Axis ?? surface.Cylinder?.Axis;
            if (faceAxis is { } along && along.ToVector().Cross(axis).Length < 1e-12)
            {
                // A finite axial face extremizes its axial station at a trim, including when the support's apex lies elsewhere.
                var edgeRanges = face.LoopIds.SelectMany(loop => topology.GetLoop(loop).CoedgeIds)
                    .Select(id => CurveRange(source, topology.GetCoedge(id).EdgeId, center, axis)).ToArray();
                if (edgeRanges.Length > 0 && (edgeRanges.Max(r => r.High) <= tolerance || edgeRanges.Min(r => r.Low) > radius + tolerance)) continue;
            }
            if (!Clears(v => FaceRange(source, face, center, v)))
                throw new ArgumentException($"The root fillet would reach the bounds of {surface.Kind} face {face.Id.Value}. Reduce the radius.");
        }
        foreach (var loop in topology.GetFace(capFace).LoopIds.Where(loop => loop != capLoop))
            foreach (var id in topology.GetLoop(loop).CoedgeIds)
                if (!ClearsRadial(v => CurveRange(source, topology.GetCoedge(id).EdgeId, center, v)))
                    throw new ArgumentException("The root fillet would reach another floor boundary. Reduce the radius.");

        var rootEdges = selected.ToHashSet();
        var corners = selected.Select(topology.GetEdge).SelectMany(edge => new[] { edge.StartVertexId, edge.EndVertexId }).ToHashSet();
        var patch = new Patch(source, tolerance, corners);
        var capVertices = new Dictionary<VertexId, VertexId>();
        var wallVertices = new Dictionary<VertexId, VertexId>();
        var meridians = new Dictionary<VertexId, EdgeId>();
        var shortened = new Dictionary<EdgeId, EdgeId>();
        foreach (var vertex in corners)
        {
            var point = Point(source, vertex);
            var radial = (point - center) / shaftRadius;
            var floor = point + radial * radius;
            var shoulder = point + axis * radius;
            capVertices.Add(vertex, patch.Vertex(floor));
            wallVertices.Add(vertex, patch.Vertex(shoulder));
            var arc = new Circle3Curve(floor + axis * radius, Direction3D.Create(axis.Cross(radial)), radius, Direction3D.Create(-axis));
            meridians.Add(vertex, patch.Edge(capVertices[vertex], wallVertices[vertex], CurveGeometry.FromCircle(arc), new(0, double.Pi / 2)));
            var rails = topology.Edges.Where(edge => !rootEdges.Contains(edge.Id) && (edge.StartVertexId == vertex || edge.EndVertexId == vertex)).ToArray();
            if (rails is not [var rail] || Curve(source, rail.Id).Line3 is not { } line || line.Direction.ToVector().Cross(axis).Length > tolerance
                || (Point(source, rail.StartVertexId == vertex ? rail.EndVertexId : rail.StartVertexId) - point).Dot(axis) <= radius + tolerance
                || usesByEdge[rail.Id].Any(use => !wallFaces.Contains(owner[use.LoopId])))
                throw new ArgumentException("Each rim vertex needs one axial shaft rail with clearance above the fillet.");
            shortened.Add(rail.Id, patch.Shorten(rail.Id, vertex, wallVertices[vertex]));
        }

        var capEdges = new Dictionary<EdgeId, EdgeId>();
        var wallEdges = new Dictionary<EdgeId, EdgeId>();
        foreach (var item in rim)
        {
            var edge = topology.GetEdge(item.Edge);
            var binding = source.Bindings.GetEdgeBinding(item.Edge);
            var floor = new Circle3Curve(center, item.Ring.Normal, roundedRadius, item.Ring.XAxis);
            var shoulder = new Circle3Curve(center + axis * radius, item.Ring.Normal, shaftRadius, item.Ring.XAxis);
            capEdges.Add(item.Edge, patch.Edge(capVertices[edge.StartVertexId], capVertices[edge.EndVertexId], CurveGeometry.FromCircle(floor), binding.TrimInterval!.Value, binding.OrientedEdgeSense));
            wallEdges.Add(item.Edge, patch.Edge(wallVertices[edge.StartVertexId], wallVertices[edge.EndVertexId], CurveGeometry.FromCircle(shoulder), binding.TrimInterval.Value, binding.OrientedEdgeSense));
            var (start, end) = item.Cap.IsReversed ? (edge.EndVertexId, edge.StartVertexId) : (edge.StartVertexId, edge.EndVertexId);
            patch.Finish(SurfaceGeometry.FromTorus(new(center + axis * radius, direction, roundedRadius, radius, rim[0].Ring.XAxis)),
                [new(capEdges[item.Edge], !item.Cap.IsReversed), new(meridians[start], false),
                 new(wallEdges[item.Edge], !item.Wall.IsReversed), new(meridians[end], true)], sameSense: false, storePcurves: false);
        }

        patch.Loop(capLoop, capFace, topology.GetLoop(capLoop).CoedgeIds.Select(topology.GetCoedge)
            .Select(use => new Use(capEdges[use.EdgeId], use.IsReversed)).ToArray(), storePcurves: false);
        foreach (var loop in rim.Select(item => item.Wall.LoopId).Distinct())
            patch.Loop(loop, owner[loop], topology.GetLoop(loop).CoedgeIds.Select(topology.GetCoedge)
                .Select(use => wallEdges.TryGetValue(use.EdgeId, out var edge) || shortened.TryGetValue(use.EdgeId, out edge)
                    ? new Use(edge, use.IsReversed) : new Use(use.EdgeId, use.IsReversed, use.Id)).ToArray(), storePcurves: false);
        return patch.Build(selected.Concat(shortened.Keys));

        bool Clears(Func<Vector3D, Range> project)
        {
            var z = project(axis);
            return z.High <= tolerance || z.Low > radius + tolerance || ClearsRadial(project);
        }

        bool ClearsRadial(Func<Vector3D, Range> project)
        {
            static double MinimumAbsolute(Range a) => double.Max(0, double.Max(a.Low, -a.High));
            return double.Hypot(MinimumAbsolute(project(x)), MinimumAbsolute(project(y))) > roundedRadius + tolerance;
        }
    }
}
