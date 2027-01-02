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
    /// Cut a set of enclosed drills from the planar faces of the finished solid, in one splice when their tools keep
    /// apart (<see cref="AnalyticPatchBatch"/>).
    /// </summary>
    internal static BrepBody DrillPlanarBlindHoles(BrepBody body, IReadOnlyList<BlindDrill> drills)
        => AnalyticPatchBatch.Apply(body, drills.Select(drill => (AnalyticPatchStep)new BlindDrillPatchStep(drill)).ToArray());

    /// <summary>A blind drill as a batch step: its envelope is its axis segment, mouth to point, swollen by its widest
    /// radius; two drills keep apart when those segments do.</summary>
    internal sealed class BlindDrillPatchStep(BlindDrill drill) : AnalyticPatchStep
    {
        public BlindDrill Drill { get; } = drill;
        private (Point3D A, Point3D B, double Width) Segment
        {
            get
            {
                var reach = Drill.ShaftDepth + Drill.Radius / double.Tan(Drill.PointAngle / 2);
                return (Drill.Mouth, Drill.Mouth + Drill.Axis.ToVector() * reach, double.Max(Drill.Radius, Drill.Counterbore?.Radius ?? 0d));
            }
        }

        internal override (Point3D Low, Point3D High) Envelope
        {
            get { var (a, b, width) = Segment; return AnalyticPatchBatch.Box([a, b], width); }
        }

        internal override bool KeepsApartFrom(AnalyticPatchStep other)
        {
            if (other is not BlindDrillPatchStep drill) return base.KeepsApartFrom(other);
            var (a, b, w) = Segment; var (c, d, v) = drill.Segment;
            return SegmentDistance(a, b, c, d) > w + v + 1e-4;
        }

        internal override object Prove(BrepBody body, AnalyticPatchBatch.Context context) =>
            PlanarBlindDrillEntry(body, Drill.Mouth, Drill.Axis, Drill.Radial, Drill.Radius, Drill.ShaftDepth, Drill.PointAngle, Drill.Counterbore, context);

        internal override void Emit(AnalyticPatchBuilder patch, AnalyticPatchBatch.Faces faces, object proof) =>
            EmitPlanarBlindDrill(patch, faces, (Face)proof, Drill.Mouth, Drill.Axis, Drill.Radial, Drill.Radius, Drill.ShaftDepth, Drill.PointAngle, Drill.Counterbore);

        internal override string OpenShellReason => "The drill did not produce a closed shell.";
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
        double radius, double shaftDepth, double pointAngle, BlindDrillStep? counterbore, AnalyticPatchBatch.Context context)
    {
        const double tol = 1e-7;
        const double clearance = 1e-5;
        var tipLength = radius / double.Tan(pointAngle / 2);
        if (body.Topology.Shells.Count() != 1 || !(radius > tol) || !(shaftDepth > tol)
            || !(pointAngle > 0 && pointAngle < double.Pi) || !double.IsFinite(tipLength + shaftDepth)
            || counterbore is { } step && (!(step.Radius > radius + tol) || !(step.Depth > tol && step.Depth < shaftDepth - tol)
                || !double.IsFinite(step.Radius)))
            throw new ArgumentException("The drill needs a positive shaft and point, and any counterbore must leave a narrower shaft.");
        var spans = new List<(double Start, double End, double Radius)>();
        if (counterbore is { } recess) spans.Add((0, recess.Depth, recess.Radius));
        spans.Add((counterbore?.Depth ?? 0, shaftDepth + tipLength, radius));
        return ClearedToolEntry(body, mouth, axis, radial, spans, null, context).Entry;
    }

    /// <summary>A round stepped tool's way into the solid: the one exposed flat it enters square to its mouth, and,
    /// for a tool that goes through, the one flat (at any tilt) its last span comes out of. Everything else has to keep
    /// clear of every span. <paramref name="exit"/> names the radius that comes out; the last span then ends there.</summary>
    private static (Face Entry, Face? Exit, Range ExitDepth) ClearedToolEntry(BrepBody body, Point3D mouth, Direction3D axis, Direction3D radial,
        List<(double Start, double End, double Radius)> spans, double? exit, AnalyticPatchBatch.Context context)
    {
        const double tol = 1e-7;
        const double clearance = 1e-5;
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

        Face? leaving = null;
        Range leavingDepth = default;
        if (exit is { } bore)
        {
            var from = spans[^1].Start;
            var hit = body.Topology.Faces.Where(face => face.Id != entry.Id && Surface(body, face.Id).Plane is not null)
                .Select(face => (Face: face, Plane: Surface(body, face.Id).Plane!.Value, Out: Outward(body, face.Id)))
                .Where(item => item.Out.Dot(z) > 1e-3)
                .Select(item => (item.Face, item.Out, Depth: (item.Plane.Origin - mouth).Dot(item.Out) / z.Dot(item.Out)))
                .Where(item => item.Depth > from + tol && AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, item.Face.Id, mouth + z * item.Depth, numeric, default, out var inside) && inside)
                .OrderBy(item => item.Depth).FirstOrDefault();
            if (hit.Face is null) throw new ArgumentException("The bore does not come out of one flat face along its axis.");
            var slope = bore * double.Sqrt(double.Max(0, 1 - hit.Out.Dot(z) * hit.Out.Dot(z))) / hit.Out.Dot(z);
            leaving = hit.Face;
            leavingDepth = new(hit.Depth - slope, hit.Depth + slope);
            if (leavingDepth.Low <= from + tol) throw new ArgumentException("The bore comes out before its last step begins.");
            spans[^1] = (from, leavingDepth.High, spans[^1].Radius);
            // The opening keeps off the exit face's own boundary: every edge is clear across some direction in that plane,
            // or piece by piece where it runs round the opening.
            foreach (var edge in Edges(leaving))
                if (!Around().Any(direction => CurveRange(body, edge, mouth, direction).Clears(new(-bore - clearance, bore + clearance), tol))
                    && MayMeet(Curve(body, edge), body.Bindings.GetEdgeBinding(edge).TrimInterval, new(-bore - clearance, bore + clearance), leavingDepth, 0))
                    throw new ArgumentException("The bore may reach a boundary of the face it comes out of.");
        }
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
            foreach (var face in body.Topology.Faces.Where(face => face.Id != entry.Id && face.Id != leaving?.Id))
            {
                var surface = Surface(body, face.Id);
                if (Ranged(face, z).Clears(depth, tol)
                    || Ranged(face, x).Clears(lateral, tol)
                    || Ranged(face, y).Clears(lateral, tol)
                    || Slants().Any(direction => Ranged(face, direction).Clears(lateral, tol))) continue;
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
                // Inside a bored boss: every corner of the span's box within the (convex) cone is within its wall.
                if (surface.Cone is { } cone && corners.All(corner =>
                    {
                        var along = (corner - cone.Apex).Dot(cone.Axis.ToVector());
                        return along > tol && (corner - cone.Apex - cone.Axis.ToVector() * along).Length < along * double.Tan(cone.SemiAngleRadians) - tol;
                    })) continue;
                // A spline face is held by its control net strip by strip; each strip only has to clear in its own direction.
                if (surface.BSplineSurfaceWithKnots is { } net && (net.Weights is null || net.Weights.All(row => row.All(w => w > 0)))
                    && Enumerable.Range(0, net.ControlPoints.Count - net.DegreeU).All(strip =>
                    {
                        var hull = net.ControlPoints.Skip(strip).Take(net.DegreeU + 1).SelectMany(row => row).ToArray();
                        return Project(hull, mouth, z).Clears(depth, tol) || Around().Any(direction => Project(hull, mouth, direction).Clears(lateral, tol));
                    })) continue;
                if (surface.Torus is { } torus && corners.All(corner =>
                        (corner - torus.Center).Cross(torus.Axis.ToVector()).Length < torus.MajorRadius - torus.MinorRadius - tol)) continue;
                throw new ArgumentException($"The blind drill clearance may reach face {face.Id.Value} ({surface.Kind}).");
            }
        }

        return (entry, leaving, leavingDepth);

        // The tool is round, so its width is the same across every direction square to its axis: a face that stands
        // clear along any of them is clear. These find the gap beside a wall that runs at an angle to the tool's frame.
        IEnumerable<Vector3D> Around() => [x, y, .. Slants()];

        IEnumerable<Vector3D> Slants()
        {
            for (var i = 1; i < 12; i++)
                if (i != 6) yield return x * double.Cos(i * double.Pi / 12) + y * double.Sin(i * double.Pi / 12);
        }

        // A face's extent along a direction, measured from the world origin once for every drill of the set and moved
        // to this drill's mouth: a projection's range shifts with its reference point.
        Range Ranged(Face face, Vector3D direction)
        {
            var range = (Range)context.Measurements.GetOrAdd((face.Id, direction), key => FaceRange(body, face, Point3D.Origin, direction));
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
            if (curve.BSpline3 is { } spline)
                return Enumerable.Range(0, spline.ControlPoints.Count - spline.Degree).Any(strip =>
                {
                    var hull = spline.ControlPoints.Skip(strip).Take(spline.Degree + 1).ToArray();
                    return !Project(hull, mouth, z).Clears(depth, tol) && !Around().Any(direction => Project(hull, mouth, direction).Clears(lateral, tol));
                });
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

    private static void EmitPlanarBlindDrill(AnalyticPatchBuilder patch, AnalyticPatchBatch.Faces faces, Face entry, Point3D mouth,
        Direction3D axis, Direction3D radial, double radius, double shaftDepth, double pointAngle, BlindDrillStep? counterbore)
    {
        var z = axis.ToVector();
        var tipLength = radius / double.Tan(pointAngle / 2);
        var entryRing = Ring(0, counterbore?.Radius ?? radius);
        var entryLoop = patch.Loop([(entryRing.A, false), (entryRing.B, false)]);
        faces.AppendLoop(entry, entryLoop);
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
