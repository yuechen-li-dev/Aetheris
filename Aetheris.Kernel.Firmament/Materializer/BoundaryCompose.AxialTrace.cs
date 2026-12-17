using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry.Planar;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static PlanarSpan? TraceAxialSpan((Point3D Origin, Direction3D Axis) frame, BoundaryFrustum guide, double from, double to)
    {
        var direction = frame.Axis.ToVector();
        var supportAxis = guide.Axis.ToVector();
        if (double.Abs(to - from) <= LinearTolerance || supportAxis.Cross(direction).Length > 1e-10d
            || !CoaxialStation(frame.Origin, frame.Axis, guide.Origin, out var origin)) return null;
        var sign = double.Sign(supportAxis.Dot(direction));
        var a = sign * (from - origin);
        var b = sign * (to - origin);
        if (double.Min(a, b) < guide.From - LinearTolerance || double.Max(a, b) > guide.To + LinearTolerance) return null;

        double Radius(double station) => double.Lerp(guide.BottomRadius, guide.TopRadius,
            double.Clamp((station - guide.From) / (guide.To - guide.From), 0d, 1d));
        return new PlanarLine((Radius(a), from), (Radius(b), to));
    }

    internal static PlanarSpan? TraceAxialSphere((Point3D Origin, Direction3D Axis) frame, BoundarySphere sphere, double from, double to)
    {
        if (double.Abs(to - from) <= LinearTolerance || !CoaxialStation(frame.Origin, frame.Axis, sphere.Center, out var center)
            || double.Max(double.Abs(from - center), double.Abs(to - center)) > sphere.Radius + LinearTolerance) return null;
        double Angle(double station) => double.Asin(double.Clamp((station - center) / sphere.Radius, -1d, 1d));
        var start = Angle(from);
        return new PlanarArc((0d, center), sphere.Radius, start, Angle(to) - start);
    }

    internal static PlanarSpan? TraceAxialPlane((Point3D Origin, Direction3D Axis) frame, BoundaryPlane plane, double from, double to)
    {
        var axis = frame.Axis.ToVector();
        if (double.Min(from, to) < 0d || double.Abs(to - from) <= LinearTolerance
            || axis.Cross(plane.Normal.ToVector()).Length > 1e-10d) return null;
        var station = (plane.Origin - frame.Origin).Dot(axis);
        return new PlanarLine((from, station), (to, station));
    }

    internal static KernelResult<BoundaryComposePlan> PlanAxialTrace(string name, (Point3D Origin, Direction3D Axis) frame,
        List<BoundaryMeridianSpan> spans)
    {
        if (spans.Count < 2) return AxialTraceFailure("Trace at least two faces around the axial section.");
        var start = LineArcInset.StartPoint(spans[0].Geometry);
        var end = LineArcInset.EndPoint(spans[^1].Geometry);
        if (double.Abs(start.X) <= LinearTolerance && double.Abs(end.X) <= LinearTolerance
            && double.Abs(end.Y - start.Y) > LinearTolerance)
            AddLine(spans, null, name, new(0d, end.Y), new(0d, start.Y));

        var vertices = spans.Select(span => LineArcInset.StartPoint(span.Geometry)).ToArray();
        if (vertices.Count(point => double.Abs(point.X) <= LinearTolerance) is not (0 or 2))
            return AxialTraceFailure("Keep a through passage open or close the section once along the axis.");
        var section = spans.Select(span => span.Geometry switch
        {
            PlanarLine line => (LineArcProfileCurve2D)new LineArcLineSegment2D(line.Start, line.End),
            PlanarArc arc => new LineArcCircularArc2D(arc.Center, arc.Radius, arc.StartAngle, arc.Sweep),
            _ => throw new InvalidOperationException("An axial trace must be a line or sphere arc."),
        }).ToArray();
        for (var i = 0; i < section.Length; i++)
        {
            var spanEnd = LineArcInset.EndPoint(spans[i].Geometry);
            if (!Near(spanEnd, vertices[(i + 1) % section.Length]))
                return AxialTraceFailure($"Trace '{spans[i].Name}' does not meet the next face.");
            for (var j = i + 1; j < section.Length; j++)
            {
                // Neighbours that are tangent at their shared vertex touch only there. Intersecting tangent
                // carriers numerically is ill-conditioned (the contact splits by about sqrt(eps * R)), so
                // decide it from the carriers instead.
                var adjacent = j == i + 1 || i == 0 && j == section.Length - 1;
                if (adjacent && TangentCarriers(section[i], section[j])) continue;
                var hit = ProfileArrangementBuilder.IntersectBounded(section[i], section[j]);
                if (hit.HasBoundedOverlap || hit.Intersections.Any(contact =>
                    !(j == i + 1 && Near(contact.Point, vertices[j])
                      || i == 0 && j == section.Length - 1 && Near(contact.Point, vertices[0]))))
                    return AxialTraceFailure($"Traces '{spans[i].Name}' and '{spans[j].Name}' cross or overlap.");
            }
        }
        var result = AxialPlan(name, frame.Origin, frame.Axis, spans);
        if (result.IsSuccess && spans.Any(span => span.SeamAngle.HasValue || span.FinishEndSeam.HasValue))
            return TraceAxialSeams(result.Value, result.Value.Meridian!);
        return result;

        static bool Near((double X, double Y) a, (double X, double Y) b) =>
            double.Hypot(a.X - b.X, a.Y - b.Y) <= LinearTolerance;
    }

    /// <summary>Whether two section curves lie on carriers that touch at exactly one point: tangent circles
    /// (distinct centres) or a line tangent to a circle. Two lines never qualify.</summary>
    internal static bool TangentCarriers(LineArcProfileCurve2D a, LineArcProfileCurve2D b)
    {
        switch (a, b)
        {
            case (LineArcCircularArc2D p, LineArcCircularArc2D q):
            {
                var d = double.Hypot(q.Center.X - p.Center.X, q.Center.Y - p.Center.Y);
                return d > LinearTolerance && (double.Abs(d - (p.Radius + q.Radius)) <= LinearTolerance
                    || double.Abs(d - double.Abs(p.Radius - q.Radius)) <= LinearTolerance);
            }
            case (LineArcLineSegment2D line, LineArcCircularArc2D arc): return LineTangent(line, arc);
            case (LineArcCircularArc2D arc, LineArcLineSegment2D line): return LineTangent(line, arc);
            default: return false;
        }

        static bool LineTangent(LineArcLineSegment2D line, LineArcCircularArc2D arc)
        {
            var dx = line.End.X - line.Start.X;
            var dy = line.End.Y - line.Start.Y;
            var length = double.Hypot(dx, dy);
            if (length <= LinearTolerance) return false;
            var distance = double.Abs((arc.Center.X - line.Start.X) * dy - (arc.Center.Y - line.Start.Y) * dx) / length;
            return double.Abs(distance - arc.Radius) <= LinearTolerance;
        }
    }

    internal static KernelResult<BoundaryComposePlan> AxialTraceFailure(string message) => Fail("axial-trace-invalid", message);
}
