using Aetheris.Kernel.Core.Brep.Surgery;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

/// <summary>Bounded face deletion on an existing B-rep. The selected features are
/// removed by extending their neighboring analytic supports.</summary>
public static class BrepAnalyticFaceRemoval
{
    private const double Tol = 1e-7;

    /// <summary>Removes a complete exposed cylindrical boss from a planar seat.</summary>
    public static KernelResult<BrepBody> RemoveBoss(BrepBody source, IReadOnlyList<FaceId> wallFaces) => Execute(source, () =>
    {
        var walls = wallFaces.ToHashSet();
        if (walls.Count == 0 || walls.Count != wallFaces.Count
            || source.GetFaceSurface(wallFaces[0]).Cylinder is not { } cylinder)
            throw new ArgumentException("Select the complete distinct cylindrical boss wall group.");
        var axis = cylinder.Axis.ToVector();
        foreach (var wall in walls)
        {
            if (source.GetFaceSurface(wall).Cylinder is not { } support || !source.Bindings.GetFaceBinding(wall).Orientation.IsAlignedWithSurface
                || double.Abs(support.Radius - cylinder.Radius) > Tol || support.Axis.ToVector().Cross(axis).Length > Tol
                || (support.Origin - cylinder.Origin).Cross(axis).Length > Tol)
                throw new ArgumentException("The boss walls must be outward coaxial cylinders of the same radius.");
        }
        var wallEdges = walls.SelectMany(wall => source.Topology.GetFace(wall).LoopIds.SelectMany(loop => Edges(source, loop))).ToHashSet();
        var rims = new List<(FaceId Face, LoopId Loop, PlaneSurface Plane, bool Inner)>();
        foreach (var face in source.Topology.Faces.Where(face => !walls.Contains(face.Id)))
        foreach (var loop in face.LoopIds)
        {
            var edges = Edges(source, loop).ToArray();
            if (!edges.Any(wallEdges.Contains)) continue;
            if (!edges.All(wallEdges.Contains) || source.GetFaceSurface(face.Id).Plane is not { } plane
                || plane.Normal.ToVector().Cross(axis).Length > Tol)
                throw new ArgumentException("The complete boss must meet its seat and cap in standalone circular loops.");
            double turn = 0;
            foreach (var id in edges)
            {
                var circle = Curve(source, id).Circle3 ?? throw new ArgumentException("The boss rim is not circular.");
                if (double.Abs(circle.Radius - cylinder.Radius) > Tol || circle.Normal.ToVector().Cross(axis).Length > Tol
                    || (circle.Center - cylinder.Origin).Cross(axis).Length > Tol)
                    throw new ArgumentException("The boss rim is not coaxial with its walls.");
                var trim = source.Bindings.GetEdgeBinding(id).TrimInterval ?? throw new ArgumentException("The boss rim needs finite trims.");
                turn += trim.End - trim.Start;
            }
            if (double.Abs(turn - double.Tau) > Tol)
                throw new ArgumentException("Each boss rim must cover a complete circle.");
            var inner = source.Bindings.TryGetFaceBoundaryRoleBinding(loop, out var role) && role.Role == FaceBoundaryRole.Inner;
            if (!inner && face.LoopIds.Count != 1)
                throw new ArgumentException("The boss cap must have one unpierced loop.");
            rims.Add((face.Id, loop, plane, inner));
        }
        if (rims.Count != 2 || rims.Count(rim => rim.Inner) != 1 || rims[0].Face == rims[1].Face)
            throw new ArgumentException("Expected one inner loop on the planar seat and one unpierced cap.");
        var seat = rims.Single(rim => rim.Inner);
        var cap = rims.Single(rim => !rim.Inner);
        var seatNormal = Outward(source, seat.Face, seat.Plane);
        if (seatNormal.Dot(Outward(source, cap.Face, cap.Plane)) < 1 - Tol
            || (cap.Plane.Origin - seat.Plane.Origin).Dot(seatNormal) <= Tol)
            throw new ArgumentException("The cap must project outward from the seat with the same normal.");
        walls.Add(cap.Face);
        return BrepLocalBoundaryRewrite.Apply(source, walls, new HashSet<LoopId> { seat.Loop });
    });

    /// <summary>Restores the sharp intersection of two perpendicular planes on a singly rounded block.</summary>
    public static KernelResult<BrepBody> RemoveBlockRound(BrepBody source, FaceId round) => Execute(source, () =>
    {
        if (source.GetFaceSurface(round).Cylinder is not { } cylinder || !source.Bindings.GetFaceBinding(round).Orientation.IsAlignedWithSurface
            || source.Topology.GetFace(round).LoopIds is not [var loop] || source.Topology.Faces.Count() != 7)
            throw new ArgumentException("Select one outward quarter-cylinder on a block with six planar supports.");
        var planeFaces = source.Topology.Faces.Where(face => face.Id != round).Select(face =>
        {
            if (source.GetFaceSurface(face.Id).Plane is not { } plane || face.LoopIds.Count != 1)
                throw new ArgumentException("The six remaining supports must be single-loop planes.");
            return (Face: face, Plane: plane, Normal: Outward(source, face.Id, plane));
        }).ToArray();
        if (source.Topology.Vertices.Any(vertex => !source.TryGetVertexPoint(vertex.Id, out var point)
            || planeFaces.Any(support => (point - support.Plane.Origin).Dot(support.Normal) > Tol)))
            throw new ArgumentException("The six supports must bound the predecessor block.");
        var edges = Edges(source, loop).ToArray();
        var rails = edges.Where(id => Curve(source, id).Line3 is not null).ToArray();
        var arcs = edges.Where(id => Curve(source, id).Circle3 is not null).ToArray();
        if (edges.Length != 4 || rails.Length != 2 || arcs.Length != 2)
            throw new ArgumentException("The round must have two straight rails and two circular end arcs.");
        var axis = cylinder.Axis.ToVector();
        (Face Face, PlaneSurface Plane, Vector3D Normal) Neighbor(EdgeId edge) =>
            planeFaces.Single(face => face.Face.LoopIds.Any(id => Edges(source, id).Contains(edge)));
        var a = Neighbor(rails[0]);
        var b = Neighbor(rails[1]);
        var ends = arcs.Select(Neighbor).ToArray();
        if (ends.Select(end => end.Face.Id).Append(a.Face.Id).Append(b.Face.Id).Distinct().Count() != 4
            || double.Abs(a.Normal.Dot(b.Normal)) > Tol || double.Abs(a.Normal.Dot(axis)) > Tol || double.Abs(b.Normal.Dot(axis)) > Tol
            || ends.Any(end => end.Normal.Cross(axis).Length > Tol) || ends[0].Normal.Dot(ends[1].Normal) > Tol - 1
            || planeFaces.Any(face => planeFaces.Count(other => other.Normal.Dot(face.Normal) < Tol - 1) != 1))
            throw new ArgumentException("The round must be bounded by the two perpendicular side planes and two opposite end planes of a block.");
        var offsetA = (a.Plane.Origin - cylinder.Origin).Dot(a.Normal);
        var offsetB = (b.Plane.Origin - cylinder.Origin).Dot(b.Normal);
        if (double.Abs(offsetA - cylinder.Radius) > Tol || double.Abs(offsetB - cylinder.Radius) > Tol
            || rails.Any(id => Curve(source, id).Line3!.Value.Direction.ToVector().Cross(axis).Length > Tol))
            throw new ArgumentException("The cylindrical walls must be convex and tangent to both planes along axial rails.");
        var lineOrigin = cylinder.Origin + a.Normal * offsetA + b.Normal * offsetB;
        var nextVertex = source.Topology.Vertices.Max(vertex => vertex.Id.Value);
        var remapped = new Dictionary<VertexId, VertexId>();
        var corners = new Dictionary<VertexId, Point3D>();
        for (var i = 0; i < arcs.Length; i++)
        {
            var arc = Curve(source, arcs[i]).Circle3!.Value;
            var trim = source.Bindings.GetEdgeBinding(arcs[i]).TrimInterval ?? throw new ArgumentException("An end arc has no trim.");
            if (double.Abs(trim.End - trim.Start - double.Pi / 2) > Tol || double.Abs(arc.Radius - cylinder.Radius) > Tol
                || arc.Normal.ToVector().Cross(axis).Length > Tol || (arc.Center - cylinder.Origin).Cross(axis).Length > Tol)
                throw new ArgumentException("The end arcs must be coaxial quarter circles.");
            var end = ends[i];
            var corner = lineOrigin + axis * ((end.Plane.Origin - lineOrigin).Dot(end.Normal) / axis.Dot(end.Normal));
            if (planeFaces.Any(support => (corner - support.Plane.Origin).Dot(support.Normal) > Tol))
                throw new ArgumentException("The sharp corner would extend outside the supporting block.");
            var id = new VertexId(++nextVertex);
            var edge = source.Topology.GetEdge(arcs[i]);
            if (!remapped.TryAdd(edge.StartVertexId, id) || !remapped.TryAdd(edge.EndVertexId, id))
                throw new ArgumentException("The terminal arcs must have four distinct endpoints.");
            corners.Add(id, corner);
        }
        var endsOfSharp = corners.Keys.ToArray();
        var sharp = new Edge(new(source.Topology.Edges.Max(edge => edge.Id.Value) + 1), endsOfSharp[0], endsOfSharp[1]);
        var edit = new BrepLocalBoundaryRewrite.SharpEdgeEdit(arcs.ToHashSet(), rails.ToDictionary(id => id, _ => sharp), remapped, corners);
        return BrepLocalBoundaryRewrite.Apply(source, new HashSet<FaceId> { round }, new HashSet<LoopId>(), edit);
    });

    private static KernelResult<BrepBody> Execute(BrepBody source, Func<BrepBody> edit)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            BrepLocalEditValidation.RequireQualified(source, Tol);
            var revised = edit();
            var pcurves = BrepPcurveRecovery.Populate(revised.Topology, revised.Geometry, revised.Bindings);
            if (!pcurves.IsSuccess)
                throw new ArgumentException(string.Join("; ", pcurves.Diagnostics.Select(diagnostic => diagnostic.Message)));
            BrepLocalEditValidation.RequireQualified(revised, Tol, source);
            return KernelResult<BrepBody>.Success(revised);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            return KernelResult<BrepBody>.Failure([new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
                "firmament-analytic-face-removal-rejected: " + error.Message, "Brep.AnalyticFaceRemoval")]);
        }
    }

    private static IEnumerable<EdgeId> Edges(BrepBody body, LoopId loop) =>
        body.Topology.GetLoop(loop).CoedgeIds.Select(id => body.Topology.GetCoedge(id).EdgeId);

    private static CurveGeometry Curve(BrepBody body, EdgeId edge) =>
        body.Geometry.GetCurve(body.Bindings.GetEdgeBinding(edge).CurveGeometryId);

    private static Vector3D Outward(BrepBody body, FaceId face, PlaneSurface surface) =>
        surface.Normal.ToVector() * (body.Bindings.GetFaceBinding(face).Orientation.IsAlignedWithSurface ? 1 : -1);
}
