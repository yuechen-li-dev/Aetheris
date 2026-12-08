using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry.Planar;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct CoaxialPoint(double Radius, double Station)
{
    internal (double X, double Y) Coordinates => (Radius, Station);
}

internal sealed record BoundaryMeridianSpan(string? Name, string Support, PlanarSpan Geometry,
    double? SeamAngle = null, double? FinishEndSeam = null);
internal sealed record BoundaryMeridianPlan(RevolutionFrame Frame, IReadOnlyList<BoundaryMeridianSpan> Spans);
internal readonly record struct BoundaryFrustum(Point3D Origin, Direction3D Axis, double BottomRadius, double TopRadius, double From, double To);

internal static partial class BoundaryComposePlanner
{
    private static KernelResult<BoundaryComposePlan> AxialPlan(string name, Point3D origin, Direction3D axis, IReadOnlyList<BoundaryMeridianSpan> spans)
    {
        var area = LineArcInset.SignedArea(spans.Select(span => span.Geometry).ToArray());
        if (!(area > 0d) || !double.IsFinite(area))
            return Fail("axial-section-invalid", "The axial section must enclose positive material with outward-oriented faces.");
        var faceNames = spans.Select(span => span.Name).OfType<string>().ToArray();
        if (faceNames.Distinct(StringComparer.Ordinal).Count() != faceNames.Length)
            return Fail("axial-face-name-conflict", "Give axial faces unique names and select each span only once.");
        return KernelResult<BoundaryComposePlan>.Success(new(name, [])
        {
            Meridian = new(new(origin, axis, TransverseReference(axis)), spans),
        });
    }

    private static void AddLine(List<BoundaryMeridianSpan> spans, string? name, string support, CoaxialPoint from, CoaxialPoint to)
    {
        if (from != to) spans.Add(new(name, support, new PlanarLine(from.Coordinates, to.Coordinates)));
    }

    private static void AddSphere(List<BoundaryMeridianSpan> spans, string name, string support, double center, double radius, double start, double end) =>
        spans.Add(new(name, support, new PlanarArc((0d, center), radius, start, end - start)));

    private static double Latitude(CoaxialPoint point, double center) => double.Atan2(point.Station - center, point.Radius);

    private static bool CoaxialStation(Point3D origin, Direction3D axis, Point3D point, out double station)
    {
        var delta = point - origin;
        station = delta.Dot(axis.ToVector());
        return double.IsFinite(station) && (delta - axis.ToVector() * station).Length <= LinearTolerance;
    }
}
