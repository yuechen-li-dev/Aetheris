using Aetheris.Kernel.Core.Brep.Features;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static class ClosedGrooveBand
{
    internal static PlanarClosedBand? Plan(string name, IReadOnlyList<LineArcProfileCurve2D> centerline,
        double width, List<string> diagnostics)
    {
        PlanarClosedBand? Reject(string reason) { diagnostics.Add($"firmament-groove-closed-path:{name}: {reason}"); return null; }
        if (centerline.Count < 2 || centerline.Any(curve => curve is not (LineArcLineSegment2D or LineArcCircularArc2D)))
            return Reject("Use a chain of lines and circular arcs.");

        // Normalize a working copy. The authored path keeps its start and traversal.
        var ccw = ResolvedProfile2DValidator.LoopArea(centerline).Area > 0
            ? centerline : centerline.Reverse().Select(Reverse).ToArray();
        var sourceContour = new PlanarContour2(name, "XY", Loop("centerline", true, ccw), [], name);
        var sourceValidation = PlanarContourKernel.Validate(sourceContour);
        if (!sourceValidation.IsValid) return Reject(sourceValidation.Diagnostics[0].Message);
        for (var i = 0; i < ccw.Count; i++)
        {
            var current = ccw[i];
            var next = ccw[(i + 1) % ccw.Count];
            if (!ProfileDraftOffset.IsTangentJunction(current, next))
                return Reject("The closed centerline requires a tangent junction between every pair of segments.");
            if (ProfileArrangementBuilder.IntersectBounded(current, next).HasBoundedOverlap)
                return Reject("Adjacent centerline segments overlap.");
        }

        var source = new LineArcProfileLoop2D(ccw, false);
        if (!ProfileDraftOffset.TryOffset([source], -width / 2, out var outer, out var error)
            || !ProfileDraftOffset.TryOffset([source], width / 2, out var inner, out error))
            return Reject(error!);
        var outerCurves = outer[0].Curves;
        var innerCurves = inner[0].Curves.Reverse().Select(Reverse).ToArray();
        var contour = sourceContour with { OuterLoop = Loop("outer", true, outerCurves), InnerLoops = [Loop("inner", false, innerCurves)] };
        var validation = PlanarContourKernel.Validate(contour);
        if (!validation.IsValid) return Reject(validation.Diagnostics[0].Message);
        foreach (var a in outerCurves)
            foreach (var b in innerCurves)
            {
                var hit = ProfileArrangementBuilder.IntersectBounded(a, b);
                if (hit.HasBoundedOverlap || hit.Intersections.Count > 0)
                    return Reject("The inner and outer groove walls touch or cross.");
            }

        var length = ccw.Sum(curve => curve switch
        {
            LineArcCircularArc2D arc => arc.Radius * Math.Abs(arc.SweepAngleRadians),
            LineArcLineSegment2D line => double.Hypot(line.End.X - line.Start.X, line.End.Y - line.Start.Y),
            _ => throw new InvalidOperationException("Unsupported groove segment."),
        });
        return new(outerCurves.Select(BandSpan).ToArray(), innerCurves.Select(BandSpan).ToArray(), width, length);

        PlanarContourLoop2 Loop(string side, bool isOuter, IReadOnlyList<LineArcProfileCurve2D> curves) =>
            new(side, isOuter, curves.Select((curve, index) =>
            {
                var id = $"{name}.{side}.{index}";
                return new PlanarContourSegment2(id, curve, new(id, name, name, "ClosedGrooveBand", "XY"));
            }).ToArray());
    }

    private static LineArcProfileCurve2D Reverse(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => new LineArcLineSegment2D(line.End, line.Start),
        LineArcCircularArc2D arc => arc with { StartAngleRadians = arc.StartAngleRadians + arc.SweepAngleRadians, SweepAngleRadians = -arc.SweepAngleRadians },
        _ => throw new InvalidOperationException("Unsupported groove segment."),
    };

    private static PlanarBandSpan BandSpan(LineArcProfileCurve2D curve)
    {
        ResolvedProfile2DValidator.Endpoints(curve, out var start, out var end);
        return curve is LineArcCircularArc2D arc
            ? new(new(start.X, start.Y), new(end.X, end.Y), new(arc.Center.X, arc.Center.Y), arc.Radius, arc.StartAngleRadians, arc.SweepAngleRadians)
            : new(new(start.X, start.Y), new(end.X, end.Y), default, 0, 0, 0);
    }
}
