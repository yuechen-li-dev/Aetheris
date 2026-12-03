using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    internal readonly record struct PocketRimSpan(Point3D Start, Point3D Middle, Point3D End, bool Circular);

    /// <summary>Replace an exposed pocket rim by a 45 degree band of planes and cones.
    /// The selected rim is bounded by tangent line/arc spans and perpendicular walls.</summary>
    internal static BrepBody ChamferPocketMouth(BrepBody body, Point3D mouth, Direction3D inward, Direction3D across,
        IReadOnlyList<PocketRimSpan> outline, double distance)
    {
        const double tolerance = 1e-7;
        var u = across.ToVector();
        var z = inward.ToVector();
        var v = z.Cross(u);
        var topology = body.Topology;
        if (!(distance > tolerance) || !double.IsFinite(distance) || outline.Count < 2 || topology.Shells.Count() != 1)
            throw new ArgumentException("The mouth chamfer needs a positive distance and a closed line-and-arc pocket in one shell.");

        var candidates = (from face in topology.Faces
                          where Surface(body, face.Id).Plane is { } plane && System.Math.Abs((plane.Origin - mouth).Dot(z)) < tolerance
                              && Outward(body, face.Id).Dot(z) < -1 + tolerance
                          from loopId in face.LoopIds
                          where body.Bindings.TryGetFaceBoundaryRoleBinding(loopId, out var role) && role.Role == FaceBoundaryRole.Inner
                          let uses = topology.GetLoop(loopId).CoedgeIds.Select(topology.GetCoedge).ToArray()
                          where uses.Length == outline.Count && outline.All(span => uses.Count(use => Matches(use, span)) == 1)
                          select (face, loopId, uses)).ToArray();
        if (candidates is not [var selected])
            throw new ArgumentException("The pocket profile must identify exactly one exposed inner rim.");
        var (cap, rim, ring) = selected;
        // Native Compose emitters can store either loop direction. Walk the
        // opening with the cavity on the left about the inward axis.
        var rimPoints = ring.SelectMany(use => new[] { Point(body, Direction(use).StartVertexId), Midpoint(use)!.Value }).ToArray();
        var winding = rimPoints.Select((point, i) => (point - mouth).Cross(rimPoints[(i + 1) % rimPoints.Length] - mouth).Dot(z)).Sum();
        if (double.Abs(winding) <= tolerance)
            throw new ArgumentException("The pocket mouth must enclose a finite opening.");
        if (winding < 0d) ring = ring.Reverse().Select(use => use with { IsReversed = !use.IsReversed }).ToArray();
        var vertices = ring.Select(use => Direction(use).StartVertexId).ToArray();
        var oldPoints = vertices.Select(vertex => Point(body, vertex)).ToArray();
        var shoulderPoints = oldPoints.Select(point => point + z * distance).ToArray();
        var rails = new Dictionary<VertexId, EdgeId>();
        var walls = new (FaceId Id, Coedge Mouth)[ring.Length];
        var facesUsingLoop = topology.Faces.SelectMany(face => face.LoopIds.Select(loop => (loop, face.Id))).ToDictionary();
        var usesByEdge = topology.Coedges.ToLookup(use => use.EdgeId);
        var circles = new Circle3Curve?[ring.Length];
        var radial = new Vector3D[ring.Length];

        for (var i = 0; i < ring.Length; i++)
        {
            var next = (i + 1) % ring.Length;
            if (usesByEdge[ring[i].EdgeId].Where(use => use.LoopId != rim).ToArray() is not [var wallUse])
                throw new ArgumentException("Each mouth edge must be shared with one pocket wall.");
            var wall = topology.GetFace(facesUsingLoop[wallUse.LoopId]);
            var support = Surface(body, wall.Id);
            var curve = Curve(body, ring[i].EdgeId);
            if (wall.LoopIds.Count != 1 || topology.GetLoop(wallUse.LoopId).CoedgeIds.Count != 4)
                throw new ArgumentException("Each pocket wall must have two uninterrupted rails at the mouth.");
            if (curve.Circle3 is { } circle && support.Cylinder is { } cylinder
                && System.Math.Abs(cylinder.Axis.ToVector().Dot(z)) > 1 - tolerance
                && System.Math.Abs(circle.Radius - cylinder.Radius) < tolerance
                && (circle.Center - cylinder.Origin).Cross(z).Length < tolerance)
                circles[i] = circle;
            else if (curve.Line3 is null || support.Plane is not { } wallPlane || System.Math.Abs(wallPlane.Normal.ToVector().Dot(z)) > tolerance)
                throw new ArgumentException("The mouth must be bounded by perpendicular planar or cylindrical walls.");

            walls[i] = (wall.Id, wallUse);
            var followsRim = wallUse.IsReversed == ring[i].IsReversed;
            RegisterRail(vertices[i], topology.GetCoedge(followsRim ? wallUse.PrevCoedgeId : wallUse.NextCoedgeId).EdgeId);
            RegisterRail(vertices[next], topology.GetCoedge(followsRim ? wallUse.NextCoedgeId : wallUse.PrevCoedgeId).EdgeId);
            radial[i] = OutwardAt(i, oldPoints[i]);
        }
        if (walls.Select(wall => wall.Id).Distinct().Count() != ring.Length)
            throw new ArgumentException("Each mouth span must bound a separate wall patch.");
        for (var i = 0; i < ring.Length; i++)
        {
            var previous = (i + ring.Length - 1) % ring.Length;
            if ((OutwardAt(previous, oldPoints[i]) - radial[i]).Length > tolerance)
                throw new ArgumentException("The pocket mouth needs tangent line-and-arc corners.");
        }

        var retiredEdges = ring.Select(use => use.EdgeId).Concat(rails.Values).ToHashSet();
        var retainedEnds = topology.Edges.Where(edge => !retiredEdges.Contains(edge.Id));
        if (retainedEnds.Any(edge => rails.ContainsKey(edge.StartVertexId) || rails.ContainsKey(edge.EndVertexId)))
            throw new ArgumentException("An unrelated edge joins a vertex of the pocket mouth.");

        var wide = oldPoints.Zip(radial, (point, offset) => point + offset * distance).ToArray();
        var expanded = new (CurveGeometry Curve, ParameterInterval Trim)[ring.Length];
        var throat = new (CurveGeometry Curve, ParameterInterval Trim)[ring.Length];
        for (var i = 0; i < ring.Length; i++)
        {
            var next = (i + 1) % ring.Length;
            if (circles[i] is { } arc)
            {
                var binding = body.Bindings.GetEdgeBinding(ring[i].EdgeId);
                var trim = binding.TrimInterval!.Value;
                var sweep = trim.End - trim.Start;
                if (!(sweep > tolerance && sweep <= 2 * double.Pi)
                    || (binding.OrientedEdgeSense != ring[i].IsReversed) != (arc.Normal.ToVector().Dot(z) > 0d))
                    throw new ArgumentException("The pocket mouth's arc corners must be convex.");
                var reference = Direction3D.Create(radial[i]);
                expanded[i] = (CurveGeometry.FromCircle(new(arc.Center, inward, arc.Radius + distance, reference)), new(0, sweep));
                throat[i] = (CurveGeometry.FromCircle(new(arc.Center + z * distance, inward, arc.Radius, reference)), new(0, sweep));
            }
            else
            {
                expanded[i] = Span(wide[i], wide[next]);
                throat[i] = Span(shoulderPoints[i], shoulderPoints[next]);
            }
        }

        // The widened boundary must fit on the entry cap with the chosen hole filled.
        // Its vertical envelope must also clear every face except its own walls.
        var uRange = Extent(mouth, u);
        var vRange = Extent(mouth, v);
        var probe = mouth + oldPoints.Aggregate(Vector3D.Zero, (sum, point) => sum + (point - mouth)) * (1d / oldPoints.Length);
        if (!AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, cap.Id, probe, ToleranceContext.Default, rim, out var inside) || !inside
            || cap.LoopIds.Where(loop => loop != rim).SelectMany(loop => topology.GetLoop(loop).CoedgeIds).Select(topology.GetCoedge).Any(use => !ClearsCap(use.EdgeId)))
            throw new ArgumentException("The widened mouth must clear the cap's other boundaries.");
        var wallIds = walls.Select(wall => wall.Id).ToHashSet();
        var depth = new Range(0d, distance);
        foreach (var other in topology.Faces.Where(face => face.Id != cap.Id && !wallIds.Contains(face.Id)))
        {
            if (FaceRange(body, other, mouth, z).Clears(depth, tolerance)
                || FaceRange(body, other, mouth, u).Clears(uRange, tolerance)
                || FaceRange(body, other, mouth, v).Clears(vRange, tolerance)) continue;
            var support = Surface(body, other.Id);
            if (support.Plane is { } plane)
            {
                var normal = plane.Normal.ToVector();
                var projection = Extent(plane.Origin, normal);
                var rise = distance * normal.Dot(z);
                if (new Range(projection.Low + double.Min(0, rise), projection.High + double.Max(0, rise))
                    .Clears(new(0, 0), tolerance)) continue;
            }
            if (support.Cylinder is { } cylinder && Direction3D.TryCreate(cylinder.Axis.ToVector().Cross(z), out var side))
            {
                // An oblique fillet cylinder's world-axis bounds can straddle a pocket
                // far from its actual location. Test across the cylinder in the cap plane.
                var transverse = side.ToVector();
                if (FaceRange(body, other, mouth, transverse).Clears(Extent(mouth, transverse), tolerance)) continue;
            }
            throw new ArgumentException($"The chamfer clearance may reach face {other.Id.Value} ({support.Kind}).");
        }

        var patch = new Patch(body, tolerance, vertices.ToHashSet());
        var mouthVertices = wide.Select(patch.Vertex).ToArray();
        var shoulders = shoulderPoints.Select(patch.Vertex).ToArray();
        var connectors = mouthVertices.Zip(shoulders, patch.Line).ToArray();
        var trimmedRails = vertices.Select((vertex, i) => (vertex, shorter: patch.Shorten(rails[vertex], vertex, shoulders[i])))
            .ToDictionary(item => rails[item.vertex], item => item.shorter);
        var replacementMouth = new Use[ring.Length];
        for (var i = 0; i < ring.Length; i++)
        {
            var next = (i + 1) % ring.Length;
            var outer = patch.Edge(mouthVertices[i], mouthVertices[next], expanded[i].Curve, expanded[i].Trim);
            var lower = patch.Edge(shoulders[i], shoulders[next], throat[i].Curve, throat[i].Trim);
            replacementMouth[i] = new(outer, false);
            var wall = walls[i];
            var wallBoundary = topology.GetLoop(wall.Mouth.LoopId).CoedgeIds.Select(topology.GetCoedge).Select(use =>
                use.Id == wall.Mouth.Id ? new Use(lower, use.IsReversed != ring[i].IsReversed)
                : trimmedRails.TryGetValue(use.EdgeId, out var shorter) ? new Use(shorter, use.IsReversed)
                : new Use(use.EdgeId, use.IsReversed, use.Id)).ToArray();
            patch.Loop(wall.Mouth.LoopId, wall.Id, wallBoundary, storePcurves: false);

            var tangent = Direction3D.Create(wide[next] - wide[i]);
            var chamfer = circles[i] is { } arc
                ? SurfaceGeometry.FromCone(new(arc.Center + z * (arc.Radius + distance), Direction3D.Create(-z), double.Pi / 4, across))
                : SurfaceGeometry.FromPlane(new(wide[i], Direction3D.Create((shoulderPoints[i] - wide[i]).Cross(tangent.ToVector())), tangent));
            patch.Finish(chamfer, [new(outer, true), new(connectors[i], false), new(lower, false), new(connectors[next], true)],
                sameSense: circles[i] is null, storePcurves: false);
        }
        patch.Loop(rim, cap.Id, replacementMouth, storePcurves: false);
        var result = patch.Build(retiredEdges);
        if (!BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true).IsSuccess
            || !TopologyGraphValidator.Validate(result.Topology).IsSuccess
            || result.Topology.Coedges.GroupBy(use => use.EdgeId).Any(uses => uses.Count() != 2))
            throw new ArgumentException("The chamfer did not close the shared pocket boundaries.");
        return result;

        DirectedEdgeUse Direction(Coedge use) => DirectedEdgeUse.Resolve(topology.GetEdge(use.EdgeId), use);

        Point3D? Midpoint(Coedge use) => body.Bindings.GetEdgeBinding(use.EdgeId).TrimInterval is { } trim
            ? BrepPcurveValidator.Evaluate(Curve(body, use.EdgeId), (trim.Start + trim.End) / 2) : null;

        bool Matches(Coedge use, PocketRimSpan span)
        {
            var curve = Curve(body, use.EdgeId);
            if (curve.Kind != (span.Circular ? CurveGeometryKind.Circle3 : CurveGeometryKind.Line3) || Midpoint(use) is not { } mid) return false;
            var ends = Direction(use);
            var a = Point(body, ends.StartVertexId);
            var b = Point(body, ends.EndVertexId);
            return (mid - span.Middle).Length < tolerance
                && ((a - span.Start).Length < tolerance && (b - span.End).Length < tolerance
                    || (b - span.Start).Length < tolerance && (a - span.End).Length < tolerance);
        }

        void RegisterRail(VertexId vertex, EdgeId rail)
        {
            var edge = topology.GetEdge(rail);
            var tip = edge.StartVertexId == vertex ? edge.EndVertexId : edge.StartVertexId;
            var delta = Point(body, tip) - Point(body, vertex);
            if (Curve(body, rail).Line3 is null || (edge.StartVertexId != vertex && edge.EndVertexId != vertex)
                || delta.Cross(z).Length > tolerance || delta.Dot(z) <= distance + tolerance
                || rails.TryGetValue(vertex, out var other) && other != rail)
                throw new ArgumentException("The chamfer distance must leave a shared straight wall rail at every corner.");
            rails[vertex] = rail;
        }

        Vector3D OutwardAt(int index, Point3D point) => circles[index] is { } arc
            ? Direction3D.Create(point - arc.Center).ToVector()
            : Direction3D.Create((oldPoints[(index + 1) % ring.Length] - oldPoints[index]).Cross(z)).ToVector();

        Range Extent(Point3D origin, Vector3D direction)
        {
            var ranges = expanded.Select(span => CurveRange(span.Curve, span.Trim, origin, direction)).ToArray();
            return new(ranges.Min(range => range.Low), ranges.Max(range => range.High));
        }

        bool ClearsCap(EdgeId edge)
        {
            if (CurveRange(body, edge, mouth, u).Clears(uRange, tolerance) || CurveRange(body, edge, mouth, v).Clears(vRange, tolerance)) return true;
            return Curve(body, edge).Line3 is { } line && Extent(line.Origin, line.Direction.ToVector().Cross(z)).Clears(new(0, 0), tolerance);
        }

        static (CurveGeometry, ParameterInterval) Span(Point3D a, Point3D b) =>
            (CurveGeometry.FromLine(new(a, Direction3D.Create(b - a))), new(0, (b - a).Length));
    }
}
