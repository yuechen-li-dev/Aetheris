using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal sealed record AxialSphereCap(string Name, BoundarySphere Sphere, BoundaryPlane Plane);

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanAxialStack(string name,
        IReadOnlyList<(string Name, BoundaryFrustum Guide)> guides,
        AxialSphereCap? lower, AxialSphereCap? upper)
    {
        var origin = guides[0].Guide.Origin;
        var axis = upper?.Plane.Normal ?? lower?.Plane.Normal ?? guides[0].Guide.Axis;
        var direction = axis.ToVector();
        var linear = new List<(string Name, CoaxialPoint Start, CoaxialPoint End)>();
        foreach (var (guideName, guide) in guides)
        {
            var guideAxis = guide.Axis.ToVector();
            if (guideAxis.Cross(direction).Length > 1e-10d || !CoaxialStation(origin, axis, guide.Origin, out var offset))
                return Fail("axial-stack-axis-mismatch", "Use spans on the same axis. Opposite axis directions are allowed.");
            var sign = guideAxis.Dot(direction) > 0d ? 1d : -1d;
            var bottom = new CoaxialPoint(guide.BottomRadius, offset + sign * guide.From);
            var top = new CoaxialPoint(guide.TopRadius, offset + sign * guide.To);
            linear.Add(sign > 0d ? (guideName, bottom, top) : (guideName, top, bottom));
        }

        var ordered = linear.OrderBy(span => span.Start.Station).ToArray();
        var basePoint = ordered[0].Start;
        var current = basePoint;
        var spans = new List<BoundaryMeridianSpan>();
        var bottomStation = basePoint.Station;
        if (lower is { } foot)
        {
            if (!MatchesCap(foot, basePoint, out var center)) return CapMismatch();
            AddSphere(spans, foot.Name + ".LowerCap", foot.Name, center, foot.Sphere.Radius, -double.Pi / 2d, Latitude(basePoint, center));
            bottomStation = center - foot.Sphere.Radius;
        }
        else AddLine(spans, "Bottom", ordered[0].Name, new(0d, basePoint.Station), basePoint);
        for (var index = 0; index < ordered.Length; index++)
        {
            var (support, start, end) = ordered[index];
            if (double.Abs(current.Station - start.Station) > LinearTolerance
                || end.Station <= current.Station + LinearTolerance
                || index > 0 && double.Min(current.Radius, start.Radius) <= LinearTolerance)
                return Fail("axial-stack-rim-mismatch", "Adjacent spans must meet at the same station and share a disk of positive radius.");
            if (double.Abs(current.Radius - start.Radius) > LinearTolerance)
            {
                var shoulder = start with { Station = current.Station };
                AddLine(spans, support + ".Shoulder", support, current, shoulder);
                current = shoulder;
            }
            AddLine(spans, support + ".Wall", support, current, end);
            current = end;
        }

        var lastSupport = ordered[^1].Name;
        if (upper is { } dome)
        {
            if (!MatchesCap(dome, current, out var center)) return CapMismatch();
            AddSphere(spans, dome.Name + ".Cap", dome.Name, center, dome.Sphere.Radius, Latitude(current, center), double.Pi / 2d);
            current = new(0d, center + dome.Sphere.Radius);
        }
        AddLine(spans, "Top", lastSupport, current, new(0d, current.Station));
        AddLine(spans, null, lastSupport, new(0d, current.Station), new(0d, bottomStation));
        return AxialPlan(name, origin, axis, spans);

        bool MatchesCap(AxialSphereCap cap, CoaxialPoint rim, out double center)
        {
            var station = (cap.Plane.Origin - origin).Dot(direction);
            return CoaxialStation(origin, axis, cap.Sphere.Center, out center)
                && (cap.Plane.Normal.ToVector() - direction).Length <= 1e-10d
                && double.Abs(station - rim.Station) <= LinearTolerance
                && rim.Radius > LinearTolerance
                // Measure the rim point against the sphere directly. Recovering
                // its radius from the axial station is ill-conditioned near a pole.
                && double.Abs(double.Hypot(rim.Radius, rim.Station - center) - cap.Sphere.Radius) <= LinearTolerance;
        }

        static KernelResult<BoundaryComposePlan> CapMismatch() =>
            Fail("axial-stack-cap-mismatch", "The sphere must be coaxial and its clipping plane must share its adjacent span's rim.");
    }
}
