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
    internal readonly record struct BlindDrill(Point3D Mouth, Direction3D Axis, Direction3D Radial, double Radius, double ShaftDepth,
        double PointAngle, BlindDrillStep? Counterbore);

    /// <summary>Cut an enclosed drill from a planar face on the finished solid.</summary>
    internal static BrepBody DrillPlanarBlindHole(BrepBody body, Point3D mouth, Direction3D axis, Direction3D radial,
        double radius, double shaftDepth, double pointAngle, BlindDrillStep? counterbore)
        => DrillPlanarBlindHoles(body, [new(mouth, axis, radial, radius, shaftDepth, pointAngle, counterbore)]);

    /// <summary>
    /// Cut a set of enclosed drills from the planar faces of the finished solid in one splice. Each drill's entry and
    /// clearance are proved against the solid as it stands, and the drills against each other: tools whose envelopes
    /// keep apart cannot meet one another's walls, so the proofs hold for the solid with all of them cut. Drills that
    /// come close are cut one at a time instead, each proved against the solid the earlier ones left.
    /// </summary>
    internal static BrepBody DrillPlanarBlindHoles(BrepBody body, IReadOnlyList<BlindDrill> drills)
    {
        if (drills.Count == 0) return body;
        if (drills.Count > 1 && !Separated(drills))
        {
            foreach (var drill in drills) body = DrillPlanarBlindHoles(body, [drill]);
            return body;
        }
        // Each drill's entry and clearance read the solid and nothing else: proved concurrently, cut in order.
        var ranges = new System.Collections.Concurrent.ConcurrentDictionary<(FaceId, Vector3D), Range>();
        var entries = Execution.KernelParallel.Map(drills, drill => PlanarBlindDrillEntry(body, drill.Mouth, drill.Axis, drill.Radial, drill.Radius,
            drill.ShaftDepth, drill.PointAngle, drill.Counterbore, ranges));
        var patch = new AnalyticPatchBuilder(body);
        var replaced = new Dictionary<FaceId, Face>();
        for (var i = 0; i < drills.Count; i++)
            EmitPlanarBlindDrill(patch, replaced, entries[i], drills[i].Mouth, drills[i].Axis, drills[i].Radial, drills[i].Radius,
                drills[i].ShaftDepth, drills[i].PointAngle, drills[i].Counterbore);
        var result = patch.Build();
        if (!BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true).IsSuccess
            || result.Topology.Coedges.GroupBy(use => use.EdgeId).Any(uses => uses.Count() != 2))
            throw new ArgumentException("The drill did not produce a closed shell.");
        return result;
    }

    /// <summary>Whether every pair of drills keeps a clear gap between their envelopes: each tool's axis segment, from
    /// its mouth to its point, swollen by its widest radius.</summary>
    private static bool Separated(IReadOnlyList<BlindDrill> drills)
    {
        const double gap = 1e-4;
        var segments = drills.Select(drill =>
        {
            var reach = drill.ShaftDepth + drill.Radius / double.Tan(drill.PointAngle / 2);
            var width = double.Max(drill.Radius, drill.Counterbore?.Radius ?? 0d);
            return (A: drill.Mouth, B: drill.Mouth + drill.Axis.ToVector() * reach, Width: width);
        }).ToArray();
        for (var i = 0; i < segments.Length; i++)
            for (var j = i + 1; j < segments.Length; j++)
                if (SegmentDistance(segments[i].A, segments[i].B, segments[j].A, segments[j].B) <= segments[i].Width + segments[j].Width + gap)
                    return false;
        return true;
    }

    /// <summary>The least distance between two segments.</summary>
    private static double SegmentDistance(Point3D p0, Point3D p1, Point3D q0, Point3D q1)
    {
        var d1 = p1 - p0; var d2 = q1 - q0; var r = p0 - q0;
        double a = d1.Dot(d1), e = d2.Dot(d2), f = d2.Dot(r), s, t;
        var c = d1.Dot(r); var b = d1.Dot(d2); var denominator = a * e - b * b;
        s = denominator > 1e-300 ? double.Clamp((b * f - c * e) / denominator, 0, 1) : 0;
        t = (b * s + f) / e;
        if (t < 0) { t = 0; s = double.Clamp(-c / a, 0, 1); }
        else if (t > 1) { t = 1; s = double.Clamp((b - c) / a, 0, 1); }
        return ((p0 + d1 * s) - (q0 + d2 * t)).Length;
    }

    /// <summary>The planar face a drill enters, after proving its clearance on the solid. Each tool span uses a
    /// conservative clearance box, so the proof also works when the axis crosses a buried stock junction.</summary>
    private static Face PlanarBlindDrillEntry(BrepBody body, Point3D mouth, Direction3D axis, Direction3D radial,
        double radius, double shaftDepth, double pointAngle, BlindDrillStep? counterbore, System.Collections.Concurrent.ConcurrentDictionary<(FaceId, Vector3D), Range> ranges)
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
                if (Ranged(face, z).Clears(depth, tol)
                    || Ranged(face, x).Clears(lateral, tol)
                    || Ranged(face, y).Clears(lateral, tol)) continue;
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

        return entry;

        // A face's extent along a direction, measured from the world origin once for every drill of the set and moved
        // to this drill's mouth: a projection's range shifts with its reference point.
        Range Ranged(Face face, Vector3D direction)
        {
            var range = ranges.GetOrAdd((face.Id, direction), key => FaceRange(body, face, Point3D.Origin, direction));
            var shift = (mouth - Point3D.Origin).Dot(direction);
            return new(range.Low - shift, range.High - shift);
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

    private static void EmitPlanarBlindDrill(AnalyticPatchBuilder patch, Dictionary<FaceId, Face> replaced, Face entry, Point3D mouth,
        Direction3D axis, Direction3D radial, double radius, double shaftDepth, double pointAngle, BlindDrillStep? counterbore)
    {
        var z = axis.ToVector();
        var tipLength = radius / double.Tan(pointAngle / 2);
        var entryRing = Ring(0, counterbore?.Radius ?? radius);
        var entryLoop = patch.Loop([(entryRing.A, false), (entryRing.B, false)]);
        var current = replaced.GetValueOrDefault(entry.Id, entry);
        replaced[entry.Id] = current = current with { LoopIds = [.. current.LoopIds, entryLoop] };
        patch.ReplaceFace(current);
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
    }
}
