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

internal sealed record ThroughHoleInsertionRegion(FaceId Entry, FaceId Exit, ThroughHoleEditBounds Bounds, double ClearanceRadius);
internal sealed record ThroughHoleInsertionWitness(BrepBody Body, ThroughHoleInsertionRegion Region, FaceId Wall);

public static partial class BrepThroughHoleRevision
{
    // Only the first opposite material boundary along the selected normal can
    // terminate a bore. A second solid interval behind it is not a through hole.
    internal static KernelResult<ThroughHoleInsertionWitness> DrillThrough(
        BrepBody source, FaceId entry, Point3D center, double diameter, double tolerance, double clearance)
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
        return exits.Count == 1 ? TryInsert(source, entry, exits[0], center, diameter, tolerance, clearance)
            : Refuse("Choose solid material with one parallel exit face. Avoid openings and stacked walls.");
    }

    internal static KernelResult<ThroughHoleInsertionWitness> TryInsert(
        BrepBody source, FaceId entry, FaceId exit, Point3D center, double diameter,
        double tolerance = .001, double clearance = .1)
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
            var span = radius + clearance;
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

            var (body, wall) = GraftBore(source, center, radius, lower, upper, low, high, tolerance, index);
            BrepLocalEditValidation.RequireQualified(body, tolerance, source);
            return KernelResult<ThroughHoleInsertionWitness>.Success(new(body, new(entry, exit, new(box.Min, box.Max), span), wall));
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

    private static (BrepBody Body, FaceId Wall) GraftBore(BrepBody stock, Point3D center, double radius,
        FaceId lower, FaceId upper, double low, double high, double tolerance, int index)
    {
        var wallId = new FaceId(stock.Topology.Faces.Max(item => item.Id.Value) + 1);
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
        var axis = Direction3D.Create(AxisVector(index));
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

        (VertexId Vertex, EdgeId Rim) AddRim(double z)
        {
            var circle = new Circle3Curve(WithCoordinate(center, index, z), axis, radius, radial);
            var vertex = new VertexId(++vertexOffset);
            topology.AddVertex(new(vertex));
            vertices.Add(vertex, circle.Evaluate(0));
            return (vertex, AddEdge(vertex, vertex, CurveGeometry.FromCircle(circle), 2 * double.Pi));
        }

        var loopOwners = new Dictionary<LoopId, FaceId>();
        LoopId AddLoop(FaceId owner, params (EdgeId Edge, bool Reversed)[] edges)
        {
            var loop = new LoopId(++loopOffset);
            var ids = edges.Select(_ => new CoedgeId(++useOffset)).ToArray();
            for (var i = 0; i < ids.Length; i++)
                topology.AddCoedge(new(ids[i], edges[i].Edge, loop, ids[(i + 1) % ids.Length],
                    ids[(i + ids.Length - 1) % ids.Length], edges[i].Reversed));
            topology.AddLoop(new(loop, ids));
            loopOwners.Add(loop, owner);
            bindings.AddFaceBoundaryRoleBinding(new(owner, loop,
                owner == wallId ? FaceBoundaryRole.Outer : FaceBoundaryRole.Inner));
            return loop;
        }

        // Share each rim vertex with the seam. The two uses of the seam close
        // the periodic wall and traverse it in opposite directions.
        var top = AddRim(high);
        var bottom = AddRim(low);
        var seam = AddEdge(top.Vertex, bottom.Vertex, CurveGeometry.FromLine(
            new Line3Curve(vertices[top.Vertex], Direction3D.Create(AxisVector(index) * -1))), high - low);
        var wallLoop = AddLoop(wallId, (seam, false), (bottom.Rim, false), (seam, true), (top.Rim, true));
        var supportLoops = new Dictionary<FaceId, LoopId>
        {
            [lower] = AddLoop(lower, (bottom.Rim, true)),
            [upper] = AddLoop(upper, (top.Rim, false))
        };
        foreach (var face in stock.Topology.Faces)
            topology.AddFace(supportLoops.TryGetValue(face.Id, out var loop)
                ? face with { LoopIds = face.LoopIds.Append(loop).ToArray() } : face);
        topology.AddFace(new(wallId, [wallLoop]));
        foreach (var shell in stock.Topology.Shells)
            topology.AddShell(shell with { FaceIds = shell.FaceIds.Append(wallId).ToArray() });
        foreach (var body in stock.Topology.Bodies) topology.AddBody(body);

        var surfaceId = new SurfaceGeometryId(stock.Geometry.Surfaces.Max(item => item.Key.Value) + 1);
        geometry.AddSurface(surfaceId, SurfaceGeometry.FromCylinder(new CylinderSurface(WithCoordinate(center, index, low), axis, radius, radial)));
        bindings.AddFaceBinding(new(wallId, surfaceId, ResolvedFaceOrientation.Opposed));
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
        return (new(topology, geometry, bindings, vertices, shellRepresentation: stock.ShellRepresentation), wallId);
    }
}
