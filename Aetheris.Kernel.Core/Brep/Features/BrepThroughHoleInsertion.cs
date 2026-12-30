using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

/// <summary>Dimensions measured into the material from the selected planar face. Blind depths include the recess.</summary>
public sealed record BoreProfile(double? BlindDepth = null, double? MouthDiameter = null,
    double? CounterboreDepth = null, double? IncludedAngle = null)
{
    public string Family => IncludedAngle.HasValue ? "Countersink" : CounterboreDepth.HasValue ? "Counterbore" : "Shaft";

    public double Check(double diameter, double thickness, double clearance)
    {
        var depth = BlindDepth ?? thickness;
        if (!double.IsFinite(depth) || depth <= clearance || BlindDepth.HasValue && depth + clearance >= thickness)
            throw new ArgumentException($"Blind depth must leave more than {clearance:G5} mm of floor in {thickness:G6} mm of stock. Reduce depth or choose Through all.");
        if (MouthDiameter is not { } mouth)
        {
            if (CounterboreDepth.HasValue || IncludedAngle.HasValue) throw new ArgumentException("Set the recess diameter.");
            return 0;
        }
        if (!double.IsFinite(mouth) || mouth <= diameter + 2 * clearance)
            throw new ArgumentException("Increase the recess diameter to leave a positive shoulder around the shaft.");
        if (IncludedAngle.HasValue == CounterboreDepth.HasValue || IncludedAngle is <= 0 or >= 180)
            throw new ArgumentException("Specify a counterbore depth or an included countersink angle between 0 and 180 degrees.");
        var recess = CounterboreDepth ?? (mouth - diameter) / (2 * double.Tan(IncludedAngle!.Value * double.Pi / 360));
        if (!double.IsFinite(recess) || recess <= clearance || depth - recess <= clearance)
            throw new ArgumentException($"The recess must leave more than {clearance:G5} mm of straight shaft. Reduce recess depth or diameter, or increase the included angle.");
        return recess;
    }
}

internal sealed record ThroughHoleInsertionRegion(FaceId Entry, FaceId Exit, ThroughHoleEditBounds Bounds, double ClearanceRadius);
internal sealed record BoreRecessWitness(FaceId Wall, FaceId DepthTarget, double Diameter, double Depth);
internal sealed record ThroughHoleInsertionWitness(BrepBody Body, ThroughHoleInsertionRegion Region, FaceId Wall, BoreRecessWitness? Recess, double Depth);

public static partial class BrepThroughHoleRevision
{
    // Only the first opposite material boundary along the selected normal can
    // terminate a bore. A second solid interval behind it is not a through hole.
    internal static KernelResult<ThroughHoleInsertionWitness> DrillThrough(
        BrepBody source, FaceId entry, Point3D center, double diameter, double tolerance, double clearance, BoreProfile? profile = null)
    {
        KernelResult<ThroughHoleInsertionWitness> Refuse(string message) =>
            KernelResult<ThroughHoleInsertionWitness>.Failure([new(KernelDiagnosticCode.ValidationFailed,
                KernelDiagnosticSeverity.Error, message, "Brep.ThroughHoleInsertion")]);
        if (Surface(source, entry).Plane is not { } a)
            return Refuse("Pick a flat entry face.");
        var normal = a.Normal.ToVector();
        var inward = normal * (source.Bindings.GetFaceBinding(entry).Orientation.IsAlignedWithSurface ? -1 : 1);
        var numeric = new ToleranceContext(tolerance, 1e-9);
        var exits = new List<FaceId>();
        foreach (var face in source.Topology.Faces)
        {
            if (face.Id == entry || Surface(source, face.Id).Plane is not { } plane ||
                normal.Cross(plane.Normal.ToVector()).Length > Tol) continue;
            var depth = (plane.Origin - center).Dot(inward);
            if (depth <= tolerance || plane.Normal.ToVector().Dot(inward) *
                (source.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface ? 1 : -1) <= 0) continue;
            if (AnalyticPlanarFaceDomain.TryContainsInPlanarFace(source, face.Id, center + inward * depth,
                    numeric, default, out var inside) && inside)
                exits.Add(face.Id);
        }
        return exits.Count == 1 ? TryInsert(source, entry, exits[0], center, diameter, tolerance, clearance, profile)
            : Refuse("Choose solid material with one parallel exit face. Avoid openings and stacked walls.");
    }

    internal static KernelResult<ThroughHoleInsertionWitness> TryInsert(
        BrepBody source, FaceId entry, FaceId exit, Point3D center, double diameter,
        double tolerance = .001, double clearance = .1, BoreProfile? profile = null)
    {
        try
        {
            RequireQualified(source, tolerance);
            if (!Finite(center) || !double.IsFinite(diameter) || diameter <= 2 * tolerance
                || !double.IsFinite(clearance) || clearance <= tolerance)
                throw new ArgumentException("The bore and clearance must exceed import uncertainty.");

            var entryPlane = Surface(source, entry).Plane;
            var exitPlane = Surface(source, exit).Plane;
            if (entryPlane is not { } a || exitPlane is not { } b)
                throw new ArgumentException("Select a planar face for a through hole.");
            var index = Array.FindIndex(new[] { 0, 1, 2 }, i => a.Normal.ToVector().Cross(AxisVector(i)).Length <= Tol);
            if (index < 0
                || b.Normal.ToVector().Cross(AxisVector(index)).Length > Tol
                || double.Abs(Coordinate(center, index) - Coordinate(a.Origin, index)) > Tol)
                throw new ArgumentException("Select two parallel X, Y or Z planar supports and place the center on the entry plane.");

            var low = double.Min(Coordinate(a.Origin, index), Coordinate(b.Origin, index));
            var high = double.Max(Coordinate(a.Origin, index), Coordinate(b.Origin, index));
            var lower = Coordinate(a.Origin, index) == low ? entry : exit;
            var upper = lower == entry ? exit : entry;
            if (high - low <= 2 * tolerance || Outward(lower, index) >= 0 || Outward(upper, index) <= 0)
                throw new ArgumentException("The supports must bound positive stock thickness and face outward.");

            var radius = diameter / 2;
            profile ??= new();
            var recess = profile.Check(diameter, high - low, clearance);
            var depth = profile.BlindDepth ?? (high - low);
            // Conservatively authorize the entire column at the widest radius,
            // including the stock that must remain under a blind floor.
            var span = (profile.MouthDiameter ?? diameter) / 2 + clearance;
            var box = new Box(WithCoordinate(center - new Vector3D(span, span, span), index, low),
                WithCoordinate(center + new Vector3D(span, span, span), index, high));
            var numeric = new ToleranceContext(tolerance, 1e-9);
            foreach (var (faceId, z) in new[] { (lower, low), (upper, high) })
            {
                var point = WithCoordinate(center, index, z);
                if (!AnalyticPlanarFaceDomain.TryContainsInPlanarFace(source, faceId, point, numeric, default, out var inside) || !inside)
                    throw new ArgumentException("The region center must lie in the material domain of both support faces.");
                if (Edges(source, source.Topology.GetFace(faceId)).Any(edge => BoundaryMayReachRegion(source, edge, point, box, span, tolerance, index)))
                    throw new ArgumentException("The region reaches an existing support boundary or opening.");
            }
            foreach (var face in source.Topology.Faces.Where(face => face.Id != entry && face.Id != exit))
                if (box.Overlaps(FaceBounds(source, face), tolerance) &&
                    !CylinderClearsRegion(source, face.Id, center, box, span, tolerance, index))
                    throw new ArgumentException($"The region may intersect unrelated face {face.Id.Value}.");

            var (body, wall, seatEvidence) = GraftBore(source, center, radius, entry, exit, depth, tolerance, index,
                entry == upper ? 1 : -1, profile, recess);
            BrepLocalEditValidation.RequireQualified(body, tolerance, source);
            return KernelResult<ThroughHoleInsertionWitness>.Success(new(body, new(entry, exit, new(box.Min, box.Max), span), wall, seatEvidence, depth));
        }
        catch (Exception error) when (IsRecognitionFailure(error))
        {
            return KernelResult<ThroughHoleInsertionWitness>.Failure([new(KernelDiagnosticCode.ValidationFailed,
                KernelDiagnosticSeverity.Error, error.Message, "Brep.ThroughHoleInsertion.Region")]);
        }

        double Outward(FaceId id, int index) => Surface(source, id).Plane!.Value.Normal.ToVector().Dot(AxisVector(index))
            * (source.Bindings.GetFaceBinding(id).Orientation.IsAlignedWithSurface ? 1 : -1);
    }

    private static bool BoundaryMayReachRegion(BrepBody body, EdgeId edge, Point3D center, Box envelope,
        double clearanceRadius, double tolerance, int index)
    {
        if (!envelope.Overlaps(Bounds(CurveHull(body, edge).ToArray()), tolerance)) return false;

        return !(BoundaryDistance(body, edge, center, tolerance, index) > clearanceRadius + tolerance);
    }

    // A lower bound in the plane of the opening. Unknown trims never prove clearance.
    private static double? BoundaryDistance(BrepBody body, EdgeId edge, Point3D center, double tolerance, int index)
    {
        var curve = Curve(body, edge);
        if (body.Bindings.GetEdgeBinding(edge).TrimInterval is not { } trim) return null;
        if (curve.Line3 is { } line)
        {
            var start = line.Evaluate(trim.Start);
            var direction = line.Evaluate(trim.End) - start;
            var offset = center - start;
            var projected = Radial(direction, index);
            var lengthSquared = projected.Dot(projected);
            var fraction = lengthSquared == 0 ? 0 : double.Clamp(
                offset.Dot(projected) / lengthSquared, 0, 1);
            return Radial(center - (start + direction * fraction), index).Length;
        }

        if (curve.Circle3 is { } circle)
        {
            var start = double.Min(trim.Start, trim.End);
            var end = double.Max(trim.Start, trim.End);
            var offset = center - circle.Center;
            var u = offset.Dot(circle.XAxis.ToVector());
            var v = offset.Dot(circle.YAxis.ToVector());
            var angle = double.Atan2(v, u);
            // Include the closest radial point if it lies on this periodic trim.
            // Otherwise the closest point is an endpoint. Extend the angular
            // interval by import uncertainty before deciding to use endpoints.
            var slack = tolerance / circle.Radius;
            var first = start - slack;
            var radialParameter = angle + double.Tau * double.Ceiling((first - angle) / double.Tau);
            var distance = radialParameter <= end + slack
                ? double.Hypot(double.Hypot(u, v) - circle.Radius, offset.Dot(circle.Normal.ToVector()))
                : double.Min((center - circle.Evaluate(start)).Length, (center - circle.Evaluate(end)).Length);
            // Bound how much of the 3D distance can be vertical. This also
            // covers imported circles whose normals carry rounding-scale tilt.
            var verticalReach = double.Abs(offset.Dot(AxisVector(index))) + circle.Radius * circle.Normal.ToVector().Cross(AxisVector(index)).Length;
            return double.Sqrt(double.Max(0, (distance - verticalReach) * (distance + verticalReach)));
        }

        return null;
    }

    private static bool CylinderClearsRegion(BrepBody body, FaceId face, Point3D center, Box envelope,
        double clearanceRadius, double tolerance, int index)
    {
        if (Surface(body, face).Cylinder is not { } cylinder) return false;

        var axis = cylinder.Axis;
        var radialGap = double.Abs((center - cylinder.Origin).Cross(axis.ToVector()).Length - cylinder.Radius);
        // Varying the station moves the proposed axis by at most this much in the
        // cylinder's radial plane. The entire surface is outside the region
        // if that drift and the horizontal clearance cannot close the gap.
        var axialReach = double.Max(double.Abs(Coordinate(envelope.Min, index) - Coordinate(center, index)), double.Abs(Coordinate(envelope.Max, index) - Coordinate(center, index)));
        var radialDrift = (axialReach + tolerance) * axis.ToVector().Cross(AxisVector(index)).Length;
        return radialGap > clearanceRadius + tolerance + radialDrift;
    }

    private static (BrepBody Body, FaceId Wall, BoreRecessWitness? Recess) GraftBore(BrepBody stock, Point3D center, double radius,
        FaceId entry, FaceId exit, double depth, double tolerance, int index, int sign, BoreProfile profile, double recess)
    {
        var faceOffset = stock.Topology.Faces.Max(item => item.Id.Value);
        var surfaceOffset = stock.Geometry.Surfaces.Max(item => item.Key.Value);
        var added = new List<FaceId>();
        var topology = new TopologyModel();
        foreach (var vertex in stock.Topology.Vertices) topology.AddVertex(vertex);
        foreach (var edge in stock.Topology.Edges) topology.AddEdge(edge);
        foreach (var use in stock.Topology.Coedges) topology.AddCoedge(use);
        foreach (var loop in stock.Topology.Loops) topology.AddLoop(loop);
        var vertexOffset = stock.Topology.Vertices.Max(item => item.Id.Value);
        var edgeOffset = stock.Topology.Edges.Max(item => item.Id.Value);
        var useOffset = stock.Topology.Coedges.Max(item => item.Id.Value);
        var loopOffset = stock.Topology.Loops.Max(item => item.Id.Value);
        var vertices = Points(stock);
        var geometry = stock.Geometry.Clone();
        var bindings = stock.Bindings.Clone();
        var curveOffset = stock.Geometry.Curves.Max(item => item.Key.Value);
        var axis = Direction3D.Create(AxisVector(index) * sign);
        Point3D At(double d) => center - axis.ToVector() * d;
        var radial = Direction3D.Create(AxisVector((index + 1) % 3));

        EdgeId AddEdge(VertexId from, VertexId to, CurveGeometry curve, double end)
        {
            var id = new EdgeId(++edgeOffset);
            var curveId = new CurveGeometryId(++curveOffset);
            topology.AddEdge(new(id, from, to));
            geometry.AddCurve(curveId, curve);
            bindings.AddEdgeBinding(new(id, curveId, new ParameterInterval(0, end)));
            return id;
        }

        (VertexId Vertex, EdgeId Rim) AddRim(double z, double r)
        {
            var circle = new Circle3Curve(At(z), axis, r, radial);
            var vertex = new VertexId(++vertexOffset);
            topology.AddVertex(new(vertex));
            vertices.Add(vertex, circle.Evaluate(0));
            return (vertex, AddEdge(vertex, vertex, CurveGeometry.FromCircle(circle), 2 * double.Pi));
        }

        var loopOwners = new Dictionary<LoopId, FaceId>();
        LoopId AddLoop(FaceId owner, FaceBoundaryRole role, params (EdgeId Edge, bool Reversed)[] edges)
        {
            var loop = new LoopId(++loopOffset);
            var ids = edges.Select(_ => new CoedgeId(++useOffset)).ToArray();
            for (var i = 0; i < ids.Length; i++)
                topology.AddCoedge(new(ids[i], edges[i].Edge, loop, ids[(i + 1) % ids.Length],
                    ids[(i + ids.Length - 1) % ids.Length], edges[i].Reversed));
            topology.AddLoop(new(loop, ids));
            loopOwners.Add(loop, owner);
            bindings.AddFaceBoundaryRoleBinding(new(owner, loop, role));
            return loop;
        }

        FaceId Bind(SurfaceGeometry surface, ResolvedFaceOrientation sense)
        {
            var id = new FaceId(++faceOffset);
            var support = new SurfaceGeometryId(++surfaceOffset);
            geometry.AddSurface(support, surface);
            bindings.AddFaceBinding(new(id, support, sense));
            added.Add(id);
            return id;
        }

        FaceId Wall((VertexId Vertex, EdgeId Rim) top, (VertexId Vertex, EdgeId Rim) bottom, SurfaceGeometry surface)
        {
            var id = Bind(surface, ResolvedFaceOrientation.Opposed);
            var delta = vertices[bottom.Vertex] - vertices[top.Vertex];
            var seam = AddEdge(top.Vertex, bottom.Vertex, CurveGeometry.FromLine(
                new Line3Curve(vertices[top.Vertex], Direction3D.Create(delta))), delta.Length);
            var loop = AddLoop(id, FaceBoundaryRole.Outer, (seam, false), (bottom.Rim, false), (seam, true), (top.Rim, true));
            topology.AddFace(new(id, [loop]));
            return id;
        }

        FaceId Floor(double station, EdgeId outer, EdgeId? inner = null)
        {
            var id = Bind(SurfaceGeometry.FromPlane(new PlaneSurface(At(station), axis, radial)), ResolvedFaceOrientation.Aligned);
            var disk = AddLoop(id, FaceBoundaryRole.Outer, (outer, true));
            topology.AddFace(new(id, inner is { } rim ? [disk, AddLoop(id, FaceBoundaryRole.Inner, (rim, false))] : [disk]));
            return id;
        }

        var shaft = AddRim(recess, radius);
        var bottom = AddRim(depth, radius);
        var wallId = Wall(shaft, bottom, SurfaceGeometry.FromCylinder(new CylinderSurface(At(depth), axis, radius, radial)));
        BoreRecessWitness? seatEvidence = null;
        var mouth = shaft;
        if (profile.MouthDiameter is { } diameter)
        {
            mouth = AddRim(0, diameter / 2);
            if (profile.IncludedAngle is { } angle)
            {
                var cone = Wall(mouth, shaft, SurfaceGeometry.FromCone(new ConeSurface(At(recess), axis, radius, angle * double.Pi / 360, radial)));
                seatEvidence = new(cone, cone, diameter, recess);
            }
            else
            {
                var seat = AddRim(recess, diameter / 2);
                var barrel = Wall(mouth, seat, SurfaceGeometry.FromCylinder(new CylinderSurface(At(recess), axis, diameter / 2, radial)));
                seatEvidence = new(barrel, Floor(recess, seat.Rim, shaft.Rim), diameter, recess);
            }
        }
        var supportLoops = new Dictionary<FaceId, LoopId> { [entry] = AddLoop(entry, FaceBoundaryRole.Inner, (mouth.Rim, false)) };
        if (profile.BlindDepth.HasValue) Floor(depth, bottom.Rim);
        else supportLoops[exit] = AddLoop(exit, FaceBoundaryRole.Inner, (bottom.Rim, true));
        foreach (var face in stock.Topology.Faces)
            topology.AddFace(supportLoops.TryGetValue(face.Id, out var loop)
                ? face with { LoopIds = face.LoopIds.Append(loop).ToArray() } : face);
        foreach (var shell in stock.Topology.Shells)
            topology.AddShell(shell with { FaceIds = shell.FaceIds.Concat(added).ToArray() });
        foreach (var body in stock.Topology.Bodies) topology.AddBody(body);

        // Only build trims for the new uses. Retained trims can have their own
        // parameter sense and qualification, which the complete-body gate checks.
        foreach (var (loopId, owner) in loopOwners)
        {
            var supportId = bindings.GetFaceBinding(owner).SurfaceGeometryId;
            var support = geometry.GetSurface(supportId);
            foreach (var use in topology.GetLoop(loopId).CoedgeIds.Select(topology.GetCoedge))
            {
                var edge = bindings.GetEdgeBinding(use.EdgeId);
                var curve = geometry.GetCurve(edge.CurveGeometryId);
                if (edge.TrimInterval is not { } interval
                    || BrepPcurveRecovery.TryBuildAtEdgeParameter(support, curve, interval, tolerance) is not { } trim)
                    throw new ArgumentException($"The new trim on support {owner.Value} did not qualify.");
                bindings.AddPcurveBinding(new(use.Id, owner, supportId, trim));
            }
        }
        return (new(topology, geometry, bindings, vertices, shellRepresentation: stock.ShellRepresentation), wallId, seatEvidence);
    }
}
