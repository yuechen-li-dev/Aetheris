using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

public sealed record PlanarOffsetGuide(int Axis, int Sign, double Size, double MinimumSize, double Clearance,
    int Through, int Recesses, int Blind, string Limit, double[] Anchor);
public sealed record PlanarOffsetResult(BrepBody Body, double Offset, IReadOnlySet<FaceId> ExtendedWalls);

public static partial class BrepThroughHoleRevision
{
    private sealed record EndSlice(PlanarOffsetGuide Guide, HashSet<FaceId> Cap, HashSet<FaceId> Walls,
        HashSet<VertexId> Vertices, HashSet<EdgeId> Rigid);

    public sealed record OffsetChoice(int Face, int Entity, PlanarOffsetGuide? Guide, string? Reason);

    // At most six end sections can qualify. Never run a body scan per planar
    // face on a supplier model with thousands of coplanar pads.
    public static IReadOnlyList<OffsetChoice> OffsetChoices(BrepBody body, double tolerance, IReadOnlyList<ImportedBore> bores)
    {
        var ends = new Dictionary<(int Axis, int Sign), (double Z, FaceId Face, int Entity, bool Split)>();
        foreach (var f in body.Topology.Faces)
        {
            if (!body.TryGetFaceSurfaceGeometry(f.Id, out var s) || s?.Plane is not { } plane ||
                !body.Bindings.TryGetFaceBinding(f.Id, out var binding) || binding.SourceStepEntityId is not { } entity) continue;
            var n = plane.Normal.ToVector() * (binding.Orientation.IsAlignedWithSurface ? 1 : -1);
            for (int axis = 0; axis < 3; axis++)
            {
                if (n.Cross(AxisVector(axis)).Length > 1e-10) continue;
                var sign = n.Dot(AxisVector(axis)) > 0 ? 1 : -1;
                var z = Coordinate(plane.Origin, axis) * sign;
                if (!ends.TryGetValue((axis, sign), out var last) || z > last.Z + Tol)
                    ends[(axis, sign)] = (z, f.Id, entity, false);
                else if (double.Abs(z - last.Z) <= Tol)
                    ends[(axis, sign)] = last with { Split = true };
            }
        }
        var result = new List<OffsetChoice>();
        foreach (var end in ends.Values.Where(e => !e.Split))
        {
            try { result.Add(new(end.Face.Value, end.Entity, Slice(body, end.Face, tolerance, bores).Guide, null)); }
            catch (Exception e) when (IsRecognitionFailure(e)) { result.Add(new(end.Face.Value, end.Entity, null, e.Message)); }
        }
        return result;
    }

    public static KernelResult<PlanarOffsetResult> OffsetFace(BrepBody source, FaceId face, double value,
        bool finalSize, double tolerance = .001, double clearance = .1)
    {
        try
        {
            RequireQualified(source, tolerance);
            EndSlice slice;
            try { slice = Slice(source, face, tolerance, null); }
            catch (Exception e) when (!finalSize && Surface(source, face).Plane is not null && IsRecognitionFailure(e))
            { return OffsetAnyPlane(source, face, value, tolerance, clearance); }
            catch (ArgumentException e) when (finalSize && Surface(source, face).Plane is not null)
            { throw new ArgumentException(e.Message + " A finished size needs an opposite face to measure from; state offset instead to move this face by a distance."); }
            var guide = slice.Guide;
            var offset = finalSize ? value - guide.Size : value;
            if (!double.IsFinite(offset) || double.Abs(offset) <= tolerance)
                throw new ArgumentException($"Change the size by more than {tolerance:G5} mm.");
            if (!double.IsFinite(clearance) || clearance <= 0)
                throw new ArgumentException("Choose a positive clearance in mm.");
            var minimum = guide.MinimumSize + double.Max(0, clearance - guide.Clearance);
            if (guide.Size + offset < minimum - 1e-10)
                throw new ArgumentException($"Keep at least {minimum:G8} mm overall to clear {guide.Limit}. Increase the size or edit that feature first.");
            var body = ShiftSlice(source, slice, AxisVector(guide.Axis) * (guide.Sign * offset), tolerance);
            BrepLocalEditValidation.RequireQualified(body, tolerance, source);
            return KernelResult<PlanarOffsetResult>.Success(new(body, offset, slice.Walls));
        }
        catch (Exception e) when (IsRecognitionFailure(e))
        {
            return KernelResult<PlanarOffsetResult>.Failure([new(KernelDiagnosticCode.ValidationFailed,
                KernelDiagnosticSeverity.Error, e.Message, "Brep.PlanarOffset")]);
        }
    }

    // Not an end of the part: a step, a pocket floor, a sloped wall, a face among rounds. Its neighbours follow one by one.
    private static KernelResult<PlanarOffsetResult> OffsetAnyPlane(BrepBody source, FaceId face, double offset, double tolerance, double clearance)
    {
        var normal = Surface(source, face).Plane!.Value.Normal.ToVector() * (source.Bindings.GetFaceBinding(face).Orientation.IsAlignedWithSurface ? 1 : -1);
        var carried = new HashSet<FaceId> { face };
        foreach (var bore in DiscoverBores(source, tolerance).Where(b => b.Entry == face)) CarryRecess(source, bore, carried);
        var moved = MoveFaces(source, carried, normal * offset, tolerance, clearance);
        return moved.IsSuccess ? KernelResult<PlanarOffsetResult>.Success(new(moved.Value.Body, offset, moved.Value.Retrimmed)) : KernelResult<PlanarOffsetResult>.Failure(moved.Diagnostics);
    }

    // Carry the complete recess and any blind floor. Only a through
    // shaft changes length, including when its exit is selected.
    private static void CarryRecess(BrepBody body, ImportedBore bore, HashSet<FaceId> with)
    {
        foreach (var id in bore.Faces)
            if (bore.Exit is null || Surface(body, id).Cylinder is not { } c || double.Abs(2 * c.Radius - bore.Diameter) > Tol)
                with.Add(id);
    }

    // Certify a cut across the entire body. Every surface crossing it must
    // extrude parallel to the motion. Above the cut, translate rigidly. Below
    // it, leave everything fixed. The remaining band must stay positive.
    private static EndSlice Slice(BrepBody body, FaceId face, double tolerance, IReadOnlyList<ImportedBore>? known)
    {
        const string choose = "Choose an outside planar face perpendicular to X, Y or Z, with a parallel opposite face.";
        if (Surface(body, face).Plane is not { } plane) throw new ArgumentException(choose);
        var normal = plane.Normal.ToVector() * (body.Bindings.GetFaceBinding(face).Orientation.IsAlignedWithSurface ? 1 : -1);
        var axis = Array.FindIndex(new[] { 0, 1, 2 }, i => normal.Cross(AxisVector(i)).Length < 1e-10);
        if (axis < 0) throw new ArgumentException(choose);
        int sign = normal.Dot(AxisVector(axis)) > 0 ? 1 : -1;
        double Z(Point3D p) => sign * Coordinate(p, axis);
        var top = Z(plane.Origin);
        var caps = new HashSet<FaceId> { face };
        var openings = new HashSet<LoopId>();
        var through = 0;
        var blind = 0;
        var recesses = 0;
        foreach (var bore in known ?? DiscoverBores(body, tolerance))
        {
            if (bore.Entry != face && bore.Exit != face) continue;
            openings.UnionWith(bore.Openings);
            if (bore.Exit is null) blind++;
            else through++;
            if (bore.Entry != face) continue;
            if (bore.Profile.MouthDiameter.HasValue) recesses++;
            CarryRecess(body, bore, caps);
        }
        var incidence = Incidence(body);
        foreach (var loop in body.Topology.GetFace(face).LoopIds)
        {
            if (body.Bindings.GetFaceBoundaryRoleBinding(loop).Role != FaceBoundaryRole.Inner || openings.Contains(loop)) continue;
            var edge = body.Topology.GetCoedge(body.Topology.GetLoop(loop).CoedgeIds.First()).EdgeId;
            var adjacent = incidence[edge].Single(id => id != face);
            if (Surface(body, adjacent).Cylinder is null || !Recognize(body, adjacent).Openings.Any(o => o.Loop.Id == loop))
                throw new ArgumentException("This opening has no proved depth. Choose another face or simplify the opening first.");
            through++;
        }

        var points = Points(body);
        var rigid = caps.SelectMany(id => Edges(body, body.Topology.GetFace(id))).ToHashSet();
        var moved = rigid.SelectMany(id => { var e = body.Topology.GetEdge(id); return new[] { e.StartVertexId, e.EndVertexId }; }).ToHashSet();
        var low = points.Values.Min(Z);
        if (top <= low + tolerance || points.Values.Max(Z) > top + Tol ||
            !body.Topology.Faces.Any(f => Surface(body, f.Id).Plane is { } p &&
                p.Normal.ToVector().Cross(normal).Length < 1e-10 && double.Abs(Z(p.Origin) - low) <= Tol))
            throw new ArgumentException(choose);
        var walls = new HashSet<FaceId>();
        var movingLow = moved.Min(v => Z(points[v]));
        var fixedHigh = low;
        var stop = "the opposite face";
        foreach (var f in body.Topology.Faces)
        {
            if (caps.Contains(f.Id)) continue;
            var edges = Edges(body, f).ToArray();
            var support = Surface(body, f.Id);
            if (!edges.Any(rigid.Contains))
            {
                var box = FaceBounds(body, f);
                var high = double.Max(Z(box.Max), Z(box.Min));
                if (double.Min(Z(box.Max), Z(box.Min)) < low - Tol) throw new ArgumentException(choose);
                if (high > fixedHigh + Tol)
                {
                    fixedHigh = high;
                    stop = support.Cylinder.HasValue || support.Cone.HasValue ? "the nearest round feature" : "a fixed feature";
                }
                continue;
            }
            if (!(support.Plane is { } p && double.Abs(p.Normal.ToVector().Dot(normal)) < 1e-10 ||
                support.Cylinder is { } c && c.Axis.ToVector().Cross(normal).Length < 1e-10))
                throw new ArgumentException("A sloped or rounded transition meets this face. Choose a face with straight, perpendicular walls.");
            walls.Add(f.Id);
            foreach (var id in edges.Where(e => !rigid.Contains(e)))
            {
                var edge = body.Topology.GetEdge(id);
                var a = moved.Contains(edge.StartVertexId);
                var b = moved.Contains(edge.EndVertexId);
                if (a || b)
                {
                    if (a == b || Curve(body, id).Line3 is not { } line || line.Direction.ToVector().Cross(normal).Length > 1e-10)
                        throw new ArgumentException("A neighboring edge cannot extend straight. Choose a different face.");
                    fixedHigh = double.Max(fixedHigh, Z(points[a ? edge.EndVertexId : edge.StartVertexId]));
                }
                else
                {
                    var high = CurveHull(body, id).Max(Z);
                    if (high > fixedHigh + Tol) { fixedHigh = high; stop = "an opening or edge"; }
                }
            }
        }
        if (walls.Count == 0 || movingLow - fixedHigh <= tolerance)
            throw new ArgumentException("No clear section separates this face from other features. Choose the opposite side or move the nearby feature first.");
        var clearance = double.Max(.1, 2 * tolerance);
        var minimum = top - low - (movingLow - fixedHigh) + clearance;
        if (movingLow < top - Tol) stop = blind > 0 ? "the blind floor" : "the recessed seat";
        var extent = FaceBounds(body, body.Topology.GetFace(face));
        var mid = extent.Min + (extent.Max - extent.Min) * .5;
        return new(new(axis, sign, top - low, minimum, clearance, through, recesses, blind, stop,
            [mid.X, mid.Y, mid.Z]), caps, walls, moved, rigid);
    }

    private static BrepBody ShiftSlice(BrepBody body, EndSlice slice, Vector3D shift, double tolerance)
    {
        var points = Points(body);
        foreach (var vertex in slice.Vertices) points[vertex] += shift;
        // A STEP support or curve can be shared. Keep the topology and all
        // selection IDs, and give changed uses private geometry.
        var geometry = body.Geometry.Clone();
        var nextCurve = geometry.Curves.Max(p => p.Key.Value);
        var nextSurface = geometry.Surfaces.Max(p => p.Key.Value);
        var bindings = new BrepBindingModel();
        var changed = new HashSet<EdgeId>();
        foreach (var binding in body.Bindings.FaceBindings)
        {
            if (!slice.Cap.Contains(binding.FaceId)) { bindings.AddFaceBinding(binding); continue; }
            var s = Surface(body, binding.FaceId);
            var replacement = s.Plane is { } p ? SurfaceGeometry.FromPlane(new(p.Origin + shift, p.Normal, p.UAxis))
                : s.Cylinder is { } c ? SurfaceGeometry.FromCylinder(new(c.Origin + shift, c.Axis, c.Radius, c.XAxis))
                : s.Cone is { } cone ? SurfaceGeometry.FromCone(new(cone.PlacementOrigin + shift, cone.Axis, cone.PlacementRadius, cone.SemiAngleRadians, cone.ReferenceAxis))
                : throw new ArgumentException("The face includes an unsupported recess.");
            var id = new SurfaceGeometryId(++nextSurface);
            geometry.AddSurface(id, replacement);
            bindings.AddFaceBinding(binding with { SurfaceGeometryId = id });
        }
        foreach (var binding in body.Bindings.EdgeBindings)
        {
            var edge = body.Topology.GetEdge(binding.EdgeId);
            var start = slice.Vertices.Contains(edge.StartVertexId);
            var end = slice.Vertices.Contains(edge.EndVertexId);
            if (!start && !end) { bindings.AddEdgeBinding(binding); continue; }
            var curve = Curve(body, edge.Id);
            var interval = binding.TrimInterval ?? throw new ArgumentException("Missing trim.");
            CurveGeometry next;
            if (slice.Rigid.Contains(edge.Id))
            {
                next = curve.Circle3 is { } arc ? CurveGeometry.FromCircle(new(arc.Center + shift, arc.Normal, arc.Radius, arc.XAxis))
                    : curve.Line3 is { } l ? CurveGeometry.FromLine(new(l.Origin + shift, l.Direction))
                    : throw new ArgumentException("Use a face bounded by lines and circular arcs.");
            }
            else
            {
                if (start == end || curve.Line3 is null) throw new ArgumentException("The side wall cannot extend straight.");
                var a = points[edge.StartVertexId];
                var b = points[edge.EndVertexId];
                if (!binding.OrientedEdgeSense) (a,b) = (b,a);
                next = CurveGeometry.FromLine(new(a, Direction3D.Create(b - a)));
                interval = new(0, (b - a).Length);
            }
            var id = new CurveGeometryId(++nextCurve);
            geometry.AddCurve(id, next);
            bindings.AddEdgeBinding(binding with { CurveGeometryId = id, TrimInterval = interval });
            changed.Add(edge.Id);
        }
        foreach (var b in body.Bindings.FaceBoundaryRoleBindings) bindings.AddFaceBoundaryRoleBinding(b);
        foreach (var b in body.Bindings.VertexLoopParameterBindings) bindings.AddVertexLoopParameterBinding(b);
        foreach (var b in body.Bindings.PcurveBindings)
        {
            var edge = body.Topology.GetCoedge(b.CoedgeId).EdgeId;
            if (!changed.Contains(edge)) { bindings.AddPcurveBinding(b); continue; }
            var surface = bindings.GetFaceBinding(b.FaceId).SurfaceGeometryId;
            if (slice.Cap.Contains(b.FaceId))
            {
                bindings.AddPcurveBinding(new(b.CoedgeId, b.FaceId, surface, b.Pcurve, b.SameSense));
                continue;
            }
            var e = bindings.GetEdgeBinding(edge);
            var trim = BrepPcurveRecovery.TryBuildAtEdgeParameter(geometry.GetSurface(surface),
                geometry.GetCurve(e.CurveGeometryId), e.TrimInterval!.Value, tolerance)
                ?? throw new ArgumentException("The revised wall trim could not be verified. Choose another face.");
            bindings.AddPcurveBinding(new(b.CoedgeId, b.FaceId, surface, trim));
        }
        return new(body.Topology.Clone(), geometry, bindings, points, body.ShellRepresentation);
    }
}
