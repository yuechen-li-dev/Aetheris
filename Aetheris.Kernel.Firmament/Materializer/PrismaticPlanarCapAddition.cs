using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Materializer;

internal sealed record PrismaticPlanarCapAddition(string Name, string Profile, string Seat, ConstructionPlane Slope)
{
    internal KernelResult<BrepBody> Apply(BrepBody body, ResolvedProfile2D footprint, FaceId seat, double? rootRadius = null)
    {
        var frame = footprint.EffectiveConstructionPlane;
        var xy = ConstructionPlane.WorldXY;
        if (frame.Origin != xy.Origin || frame.AxisX != xy.AxisX || frame.AxisY != xy.AxisY
            || footprint.Loops is not [{ IsOuter: true, Segments: var segments }]
            || body.GetFaceSurface(seat).Plane is not { } support)
            return Refuse("Use one closed line-and-arc footprint in XY.");
        try
        {
            var outline = segments.Select(segment => ToEdge(segment.Geometry, support.Origin.Z)).ToArray();
            var slope = new PlaneSurface(Slope.Origin, Slope.AxisZ, Slope.AxisX);
            return KernelResult<BrepBody>.Success(BrepImportedEdgeFinish.AddPlanarClippedPrism(body, seat, slope, outline, rootRadius));
        }
        catch (ArgumentException error)
        {
            return Refuse(error.Message);
        }
    }

    /// <summary>The addition as a batch step on the given seat, or null where it cannot be one (the footprint is not
    /// one XY line-and-arc loop); <see cref="Apply"/> then reports why.</summary>
    internal AnalyticPatchStep? Step(BrepBody body, ResolvedProfile2D footprint, FaceId seat)
    {
        var frame = footprint.EffectiveConstructionPlane;
        var xy = ConstructionPlane.WorldXY;
        if (frame.Origin != xy.Origin || frame.AxisX != xy.AxisX || frame.AxisY != xy.AxisY
            || footprint.Loops is not [{ IsOuter: true, Segments: var segments }]
            || body.GetFaceSurface(seat).Plane is not { } support)
            return null;
        try
        {
            var outline = segments.Select(segment => ToEdge(segment.Geometry, support.Origin.Z)).ToArray();
            return new BrepImportedEdgeFinish.ClippedPrismPatchStep(seat, new PlaneSurface(Slope.Origin, Slope.AxisZ, Slope.AxisX), outline, rooted: false);
        }
        catch (ArgumentException) { return null; }
    }

    internal KernelResult<BrepBody> Refuse(string reason) => KernelResult<BrepBody>.Failure([
        new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
            $"compose-planar-cap-add-invalid:{Name}: {reason}", "FirmamentV2.ProfileComposition")]);

    private static BrepImportedEdgeFinish.MarkSegment ToEdge(LineArcProfileCurve2D curve, double z)
    {
        Point3D At((double X, double Y) point) => new(point.X, point.Y, z);
        if (curve is LineArcLineSegment2D line)
        {
            var start = At(line.Start);
            var direction = At(line.End) - start;
            return new(start, CurveGeometry.FromLine(new Line3Curve(start, Direction3D.Create(direction))), new(0, direction.Length));
        }
        if (curve is LineArcCircularArc2D arc)
        {
            var center = At(arc.Center);
            var start = center + new Vector3D(double.Cos(arc.StartAngleRadians) * arc.Radius,
                double.Sin(arc.StartAngleRadians) * arc.Radius, 0);
            var normal = Direction3D.Create(new Vector3D(0, 0, double.Sign(arc.SweepAngleRadians)));
            return new(start, CurveGeometry.FromCircle(new Circle3Curve(center, normal, arc.Radius, Direction3D.Create(start - center))),
                new(0, double.Abs(arc.SweepAngleRadians)));
        }
        throw new ArgumentException("The footprint needs straight spans and circular arcs.");
    }
}
