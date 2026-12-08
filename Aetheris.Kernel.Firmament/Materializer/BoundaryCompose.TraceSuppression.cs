using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Planar;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> RestoreSuppressedTrace(BoundaryComposePlan plan, string kind, string target)
    {
        if (kind == "Cut" && plan.PlaneCut is { } cut && cut.Name == target)
            return KernelResult<BoundaryComposePlan>.Success(cut.Stock);

        if (plan.Meridian is not { } meridian)
            return Fail("trace-suppression-unsupported", "Choose a named plane cut or a supported axial face trace.");

        var spans = meridian.Spans.Where(span => span.Name is not null).ToList();
        var index = spans.FindIndex(span => span.Name == target);
        if (index < 0 || spans[index].Geometry is not PlanarLine selected)
            return Fail("trace-suppression-unsupported", "Select a planar cap or a conical bevel trace.");

        if (kind == "Cut" && spans.Count == 2 && Radial(selected)
            && (OnAxis(selected.Start.X) || OnAxis(selected.End.X))
            && spans[1 - index] is { Geometry: PlanarArc ball } wall && OnAxis(ball.Center.X)
            && (OnAxis(LineArcInset.StartPoint(ball).X) || OnAxis(LineArcInset.EndPoint(ball).X)))
        {
            var frame = meridian.Frame;
            var sphere = plan.Faces.FirstOrDefault(face => face.Name == wall.Name)?.Support.Sphere
                ?? new SphereSurface(frame.Origin + frame.Axis.ToVector() * ball.Center.Y, frame.Axis, ball.Radius, frame.Radial);
            return KernelResult<BoundaryComposePlan>.Success(new(plan.Name,
                [new(wall.Name!, wall.Support, SurfaceGeometry.FromSphere(sphere), [])]));
        }

        if (kind != "Chamfer" || spans.Count < 3 || Radial(selected)
            || double.Abs(selected.Start.X - selected.End.X) <= LinearTolerance)
            return Fail("trace-suppression-unsupported", "Use a spherical clipping disk or an axial bevel between a seat plane and a sphere.");

        var before = (index + spans.Count - 1) % spans.Count;
        var after = (index + 1) % spans.Count;
        if (spans[before].Geometry is not PlanarLine seat || !Radial(seat)
            || spans[after].Geometry is not PlanarArc dome || !OnAxis(dome.Center.X))
            return Fail("trace-suppression-unsupported", "The bevel must connect an inward radial seat to a coaxial sphere.");

        var join = CircleRadius(dome.Radius, seat.End.Y - dome.Center.Y);
        var latitude = double.Atan2(seat.End.Y - dome.Center.Y, join);
        if (!double.IsFinite(join) || join <= LinearTolerance || join >= seat.End.X - LinearTolerance
            || seat.Start.X <= seat.End.X + LinearTolerance || !(dome.Sweep > 0d) || latitude >= dome.StartAngle)
            return Fail("trace-suppression-unsupported", "The seat and sphere must meet inside the bevel at a positive-radius ring.");

        spans[before] = spans[before] with { Geometry = seat with { End = (join, seat.End.Y) } };
        spans[after] = spans[after] with { Geometry = dome with
        {
            StartAngle = latitude,
            Sweep = dome.StartAngle + dome.Sweep - latitude,
        } };
        spans.RemoveAt(index);
        return PlanAxialTrace(plan.Name, (meridian.Frame.Origin, meridian.Frame.Axis), spans);

        static bool OnAxis(double radius) => double.Abs(radius) <= LinearTolerance;
        static bool Radial(PlanarLine line) => double.Abs(line.Start.Y - line.End.Y) <= LinearTolerance;
    }
}
