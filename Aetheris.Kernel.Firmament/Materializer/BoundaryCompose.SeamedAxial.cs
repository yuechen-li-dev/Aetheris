using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Planar;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> TraceAxialSeams(BoundaryComposePlan plan, BoundaryMeridianPlan meridian)
    {
        const double angleTolerance = 1e-10;
        var spans = meridian.Spans;
        var frame = meridian.Frame;
        var axis = frame.Axis.ToVector();
        var reference = frame.Radial.ToVector();
        var u = Direction3D.Create(reference - axis * reference.Dot(axis));
        var v = axis.Cross(u.ToVector());
        var points = spans.Select(span => LineArcInset.StartPoint(span.Geometry)).ToArray();
        var rims = new BoundaryEdge[spans.Count][];
        var phases = new double[spans.Count][];
        for (var i = 0; i < spans.Count; i++)
        {
            if (IsAxis(points[i]))
            {
                rims[i] = [];
                phases[i] = [];
                continue;
            }
            var previous = spans[(i + spans.Count - 1) % spans.Count];
            var cuts = SupportAngles(previous).Concat(SupportAngles(spans[i])).Select(Normalize).DefaultIfEmpty(0d)
                .Order().ToArray();
            var angles = cuts.Where((angle, index) => index == 0 || angle - cuts[index - 1] > angleTolerance).ToArray();
            phases[i] = angles;
            var point = points[i];
            var circle = new Circle3Curve(frame.Origin + axis * point.Y, frame.Axis, point.X, u);
            var crossings = angles.Select(circle.Evaluate).ToArray();
            rims[i] = angles.Select((angle, index) => new BoundaryEdge(null, CurveGeometry.FromCircle(circle),
                new(angle, index + 1 < angles.Length ? angles[index + 1] : angles[0] + double.Tau),
                crossings[index], crossings[(index + 1) % angles.Length])).ToArray();
        }

        var faces = new List<BoundaryComposeFace>();
        for (var i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            var next = (i + 1) % spans.Count;
            if (span.Name is not { } name) continue;
            var supportFrame = frame with { Radial = Radial(Normalize(span.SeamAngle ?? 0d)) };
            var support = BrepRevolvedShell.ResolveSpanSurface(span.Geometry, points[i], points[next], supportFrame,
                allowBoundedRimLimits: true, i);
            if (!support.IsSuccess) return KernelResult<BoundaryComposePlan>.Failure(support.Diagnostics);
            var (surface, sameSense) = support.Value;
            var lower = rims[i];
            var upper = rims[next];
            if (span.FinishEndSeam is not null && lower.Length > 1)
            {
                if (span.Geometry is not PlanarArc arc || surface.Torus is null || !phases[i].SequenceEqual(phases[next]))
                    return Fail("axial-seam-round-invalid", "A split round needs a regular torus and matching angular cuts on its two contact rings.");
                var rails = phases[i].Select((angle, index) => RoundRail(arc, angle, lower[index].Start, upper[index].Start)).ToArray();
                for (var sector = 0; sector < rails.Length; sector++)
                {
                    faces.Add(new(name + "." + (sector + 1), span.Support, surface, [],
                        [lower[sector].Forward, rails[(sector + 1) % rails.Length].Forward,
                            upper[sector].Backward, rails[sector].Backward],
                        ReverseSurface: !sameSense, AuthoredName: name));
                }
                continue;
            }

            var start = lower.Select(edge => edge.Forward).ToArray();
            var end = upper.Reverse().Select(edge => edge.Backward).ToArray();
            if (start.Length == 0 && end.Length == 0)
                return Fail("axial-seam-ring-invalid", "A seamed trace needs at least one positive-radius boundary ring.");
            // For a planar annulus the larger ring must be the outer bound.
            if (surface.Plane is not null && start.Length > 0 && end.Length > 0 && points[i].X < points[next].X)
                (start, end) = (end, start);
            faces.Add(new(name, span.Support, surface, [], start.Length == 0 ? end : start,
                ReverseSurface: !sameSense, SecondTrim: start.Length > 0 && end.Length > 0 ? end : null));
        }
        return KernelResult<BoundaryComposePlan>.Success(plan with { Faces = faces });

        Direction3D Radial(double angle) => Direction3D.Create(u.ToVector() * double.Cos(angle) + v * double.Sin(angle));
        static bool IsAxis((double X, double Y) point) => double.Abs(point.X) <= LinearTolerance;

        static double Normalize(double angle)
        {
            angle %= double.Tau;
            if (angle < 0d) angle += double.Tau;
            return angle < angleTolerance || double.Tau - angle < angleTolerance ? 0d : angle;
        }

        static IEnumerable<double> SupportAngles(BoundaryMeridianSpan span)
        {
            if (span.Geometry is PlanarLine line && double.Abs(line.Start.Y - line.End.Y) <= LinearTolerance) yield break;
            yield return span.SeamAngle ?? 0d;
            if (span.FinishEndSeam is { } end) yield return end;
        }

        BoundaryEdge RoundRail(PlanarArc arc, double angle, Point3D start, Point3D end)
        {
            var radial = Radial(angle);
            var sign = double.Sign(arc.Sweep);
            var normal = Direction3D.Create(radial.ToVector().Cross(axis) * sign);
            var center = frame.Origin + axis * arc.Center.Y + radial.ToVector() * arc.Center.X;
            var section = new Circle3Curve(center, normal, arc.Radius, radial);
            var from = sign * arc.StartAngle;
            return new(null, CurveGeometry.FromCircle(section), new(from, from + double.Abs(arc.Sweep)), start, end);
        }
    }
}
