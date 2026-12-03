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
    internal readonly record struct BlindDrillStep(double Radius, double Depth);

    /// <summary>Cut an enclosed drill from a planar face on the finished solid. Each tool span uses a
    /// conservative clearance box, so the proof also works when the axis crosses a buried stock junction.</summary>
    internal static BrepBody DrillPlanarBlindHole(BrepBody body, Point3D mouth, Direction3D axis, Direction3D radial,
        double radius, double shaftDepth, double pointAngle, BlindDrillStep? counterbore)
    {
        const double tol = 1e-7;
        const double clearance = 1e-5;
        var tipLength = radius / double.Tan(pointAngle / 2);
        if (body.Topology.Shells.Count() != 1 || !(radius > tol) || !(shaftDepth > tol)
            || !(pointAngle > 0 && pointAngle < double.Pi) || !double.IsFinite(tipLength + shaftDepth)
            || counterbore is { } step && (!(step.Radius > radius + tol) || !(step.Depth > tol && step.Depth < shaftDepth - tol)
                || !double.IsFinite(step.Radius)))
            throw new ArgumentException("The drill needs a positive shaft and point, and any counterbore must leave a narrower shaft.");
        var z = axis.ToVector();
        var x = radial.ToVector();
        var y = z.Cross(x);
        var inwardPlane = new PlaneSurface(mouth, axis, radial);
        var numeric = ToleranceContext.Default;
        var candidates = body.Topology.Faces.Where(face => Surface(body, face.Id).Plane is { } plane
            && (plane.Origin - mouth).Dot(z) is var offset && double.Abs(offset) <= tol
            && Outward(body, face.Id).Dot(z) <= -1 + tol
            && AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, face.Id, mouth, numeric, default, out var inside) && inside).ToArray();
        if (candidates is not [var entry])
            throw new ArgumentException("The tool must enter one exposed planar face square to its mouth.");

        var spans = new List<(double Start, double End, double Radius)>();
        if (counterbore is { } recess) spans.Add((0, recess.Depth, recess.Radius));
        spans.Add((counterbore?.Depth ?? 0, shaftDepth + tipLength, radius));
        foreach (var (start, end, size) in spans)
        {
            var width = size + clearance;
            var depth = new Range(start - clearance, end + clearance);
            var lateral = new Range(-width, width);
            var corners = Enumerable.Range(0, 8)
                .Select(i => inwardPlane.Evaluate((i & 1) == 0 ? -width : width, (i & 2) == 0 ? -width : width)
                    + z * ((i & 4) == 0 ? depth.Low : depth.High)).ToArray();
            if (start == 0 && BoundaryMeets(entry, lateral, depth))
                throw new ArgumentException("The drill mouth may reach an existing boundary on its support.");
            foreach (var face in body.Topology.Faces.Where(face => face.Id != entry.Id))
            {
                var surface = Surface(body, face.Id);
                if (FaceRange(body, face, mouth, z).Clears(depth, tol)
                    || FaceRange(body, face, mouth, x).Clears(lateral, tol)
                    || FaceRange(body, face, mouth, y).Clears(lateral, tol)) continue;
                if (surface.Plane is { } plane)
                {
                    if (SectionPoint(corners, plane) is not { } probe) continue;
                    if (!BoundaryMeets(face, lateral, depth)
                        && AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, face.Id, probe, numeric, default, out var inside)
                        && !inside) continue;
                }
                if (surface.Cylinder is { } cylinder && (corners.All(corner =>
                        (corner - cylinder.Origin).Cross(cylinder.Axis.ToVector()).Length < cylinder.Radius - tol)
                    || BoundaryRange(face, z).Clears(depth, tol) || BoundaryRange(face, x).Clears(lateral, tol)
                    || BoundaryRange(face, y).Clears(lateral, tol))) continue;
                if (surface.Torus is { } torus && corners.All(corner =>
                        (corner - torus.Center).Cross(torus.Axis.ToVector()).Length < torus.MajorRadius - torus.MinorRadius - tol)) continue;
                throw new ArgumentException($"The blind drill clearance may reach face {face.Id.Value} ({surface.Kind}).");
            }
        }

        var patch = new AnalyticPatchBuilder(body);
        var entryRing = Ring(0, counterbore?.Radius ?? radius);
        var entryLoop = patch.Loop([(entryRing.A, false), (entryRing.B, false)]);
        patch.ReplaceFace(entry with { LoopIds = [.. entry.LoopIds, entryLoop] });
        var shaftStart = entryRing;
        if (counterbore is { } shoulder)
        {
            var outer = Ring(shoulder.Depth, shoulder.Radius);
            shaftStart = Ring(shoulder.Depth, radius);
            Tube(entryRing, outer, shoulder.Radius);
            patch.Face([
                patch.Loop([(outer.B, true), (outer.A, true)]),
                patch.Loop([(shaftStart.A, false), (shaftStart.B, false)])
            ], SurfaceGeometry.FromPlane(new PlaneSurface(mouth + z * shoulder.Depth, Direction3D.Create(-z), radial)), true, "CounterboreShoulder");
        }
        var endRing = Ring(shaftDepth, radius);
        Tube(shaftStart, endRing, radius);
        var tipPoint = mouth + z * (shaftDepth + tipLength);
        var tip = patch.Vertex(tipPoint);
        var tipA = patch.Line(patch.Start(endRing.A), tip);
        var tipB = patch.Line(patch.Start(endRing.B), tip);
        var cone = SurfaceGeometry.FromCone(new ConeSurface(tipPoint, Direction3D.Create(-z), pointAngle / 2, radial));
        patch.Face([patch.Loop([(endRing.A, true), (tipA, false), (tipB, true)])], cone, false, "DrillPoint");
        patch.Face([patch.Loop([(endRing.B, true), (tipB, false), (tipA, true)])], cone, false, "DrillPoint");
        var result = patch.Build();
        if (!BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true).IsSuccess
            || result.Topology.Coedges.GroupBy(use => use.EdgeId).Any(uses => uses.Count() != 2))
            throw new ArgumentException("The drill did not produce a closed shell.");
        return result;

        (EdgeId A, EdgeId B) Ring(double distance, double size)
        {
            var center = mouth + z * distance;
            return (patch.Circle(center, axis, size, radial, 0, double.Pi),
                patch.Circle(center, axis, size, radial, double.Pi, double.Pi));
        }

        void Tube((EdgeId A, EdgeId B) start, (EdgeId A, EdgeId B) end, double size)
        {
            var a = patch.Line(patch.Start(start.A), patch.Start(end.A));
            var b = patch.Line(patch.Start(start.B), patch.Start(end.B));
            var cylinder = SurfaceGeometry.FromCylinder(new CylinderSurface(mouth, axis, size, radial));
            patch.Face([patch.Loop([(start.A, true), (a, false), (end.A, false), (b, true)])], cylinder, false, "DrillWall");
            patch.Face([patch.Loop([(start.B, true), (b, false), (end.B, false), (a, true)])], cylinder, false, "DrillWall");
        }

        IEnumerable<EdgeId> Edges(Face face) => face.LoopIds.SelectMany(loop => body.Topology.GetLoop(loop).CoedgeIds)
            .Select(id => body.Topology.GetCoedge(id).EdgeId).Distinct();

        // A linear projection on a bounded cylinder attains its extrema on the trims.
        // If the projection is perpendicular to the axis, it is constant down each generator.
        Range BoundaryRange(Face face, Vector3D direction)
        {
            var ranges = Edges(face).Select(edge => CurveRange(body, edge, mouth, direction)).ToArray();
            return ranges.Length == 0 ? new(double.NegativeInfinity, double.PositiveInfinity) :
                new(ranges.Min(range => range.Low), ranges.Max(range => range.High));
        }

        bool BoundaryMeets(Face face, Range lateral, Range depth) => Edges(face).Any(edge =>
        {
            var curve = Curve(body, edge);
            var trim = body.Bindings.GetEdgeBinding(edge).TrimInterval;
            return MayMeet(curve, trim, lateral, depth, 0);
        });

        bool MayMeet(CurveGeometry curve, ParameterInterval? trim, Range lateral, Range depth, int level)
        {
            if (CurveRange(curve, trim, mouth, x).Clears(lateral, tol)
                || CurveRange(curve, trim, mouth, y).Clears(lateral, tol)
                || CurveRange(curve, trim, mouth, z).Clears(depth, tol)) return false;
            if (level == 10 || trim is not { } interval || curve.Kind is not (CurveGeometryKind.Line3 or CurveGeometryKind.Circle3 or CurveGeometryKind.Ellipse3))
                return true;
            var mid = (interval.Start + interval.End) / 2;
            return MayMeet(curve, new ParameterInterval(interval.Start, mid), lateral, depth, level + 1)
                || MayMeet(curve, new ParameterInterval(mid, interval.End), lateral, depth, level + 1);
        }

        Point3D? SectionPoint(Point3D[] corners, PlaneSurface plane)
        {
            var normal = plane.Normal.ToVector();
            var signed = corners.Select(point => (point - plane.Origin).Dot(normal)).ToArray();
            var points = new List<Point3D>();
            for (var i = 0; i < corners.Length; i++)
            {
                if (double.Abs(signed[i]) <= tol) points.Add(corners[i] - normal * signed[i]);
                foreach (var bit in new[] { 1, 2, 4 })
                {
                    var j = i ^ bit;
                    if (i < j && double.Sign(signed[i]) != double.Sign(signed[j]))
                        points.Add(corners[i] + (corners[j] - corners[i]) * (signed[i] / (signed[i] - signed[j])));
                }
            }
            return points.Count == 0 ? null : plane.Origin + points.Select(point => point - plane.Origin)
                .Aggregate(Vector3D.Zero, (sum, offset) => sum + offset) * (1d / points.Count);
        }
    }
}
