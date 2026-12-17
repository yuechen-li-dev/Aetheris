using Aetheris.Kernel.Core.Geometry.Planar;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public static partial class FirmamentV2Parser
{
    private static KernelResult<BoundaryComposePlan> BindAxialTrace(string name, (Point3D Origin, Direction3D Axis) frame,
        IReadOnlyList<DeclarationSyntax> faces, IReadOnlyDictionary<string, BoundaryCylinder> cylinders,
        IReadOnlyDictionary<string, BoundaryCone> cones, IReadOnlyDictionary<string, BoundaryFrustum> frustums,
        IReadOnlyDictionary<string, BoundarySphere> spheres, IReadOnlyDictionary<string, BoundaryPlane> planes,
        IReadOnlyDictionary<string, double> seamAngles, BoundaryJunctionRound? round, List<string> diagnostics)
    {
        var spans = new List<BoundaryMeridianSpan>();
        foreach (var face in faces)
        {
            if (face is not { Type.Name.Text: "Face", Type.Arguments.Count: 0, Modifiers.Count: 0, Name.Text: { } faceName, Body: not null })
                return BoundaryComposePlanner.AxialTraceFailure("Use named Face declarations in boundary order.");
            var fields = new FirmamentSyntaxFields(face, diagnostics);
            var support = fields.Reference("Trace");
            var from = fields.Number("From", "mm");
            var to = fields.Number("To", "mm");
            fields.Complete();
            if (support is null || !double.IsFinite(from) || !double.IsFinite(to))
                return BoundaryComposePlanner.AxialTraceFailure($"Face '{faceName}' needs a trace and two finite length bounds.");
            var span = AxialGuide(support, cylinders, cones, frustums) is { } linear
                ? BoundaryComposePlanner.TraceAxialSpan(frame, linear, from, to)
                : spheres.TryGetValue(support, out var sphere)
                    ? BoundaryComposePlanner.TraceAxialSphere(frame, sphere, from, to)
                    : planes.TryGetValue(support, out var plane)
                        ? BoundaryComposePlanner.TraceAxialPlane(frame, plane, from, to)
                        : null;
            if (span is null)
                return BoundaryComposePlanner.AxialTraceFailure($"Face '{faceName}' needs an aligned support and distinct bounds within its extent.");
            spans.Add(new(faceName, support, span, seamAngles.TryGetValue(support, out var angle) ? angle : null));
        }
        if (round is null) return BoundaryComposePlanner.PlanAxialTrace(name, frame, spans);

        var position = spans.FindIndex(span => span.Name == round.Left || span.Name == round.Right);
        if (position < 0 || position + 1 >= spans.Count
            || !(spans[position + 1].Name == round.Left || spans[position + 1].Name == round.Right))
            return BoundaryComposePlanner.AxialTraceFailure("Select two adjoining axial faces for the junction round.");
        var before = spans[position];
        var after = spans[position + 1];
        var previous = ToProfile(before.Geometry);
        var next = ToProfile(after.Geometry);
        // A tangent point within the section tolerance of a neighbour's far end consumes that neighbour.
        if (ProfileCornerRound.TryRound(previous, next, round.Radius, out var reason,
                endConsumption: BoundaryComposePlanner.LinearTolerance) is not { } rounded)
            return BoundaryComposePlanner.AxialTraceFailure($"The junction round '{round.Name}' could not be traced: {reason}"
                + LimitHint(previous, next, round.Radius) + ".");

        // A neighbour left shorter than this cannot be told apart from its ends at the section tolerance; say so
        // rather than fail later with a crossing or closure message about geometry the author never wrote.
        foreach (var (kept, face) in new[] { (rounded.Previous, before.Name), (rounded.Next, after.Name) })
            if (kept is not null && Length(kept) < SliverLength)
                return BoundaryComposePlanner.AxialTraceFailure($"The junction round '{round.Name}' leaves {Length(kept):G3} mm of '{face}', "
                    + $"too little to keep at the {BoundaryComposePlanner.LinearTolerance:G1} mm section tolerance"
                    + LimitHint(previous, next, round.Radius) + $", where the round replaces '{face}'.");

        // At the limit radius the round takes a declared face's whole extent. Every declared face must be built,
        // so say what the author can write instead of building a body without it.
        if (rounded.Previous is null || rounded.Next is null)
        {
            var consumed = rounded.Previous is null ? before.Name : after.Name;
            var centre = rounded.Arc.Center;
            return BoundaryComposePlanner.AxialTraceFailure($"At {round.Radius:G9} mm the junction round '{round.Name}' replaces '{consumed}' entirely. "
                + $"Trace the round as '{consumed}' itself (a {(double.Abs(centre.X) <= 10 * BoundaryComposePlanner.LinearTolerance ? "sphere" : "torus")} "
                + $"of radius {round.Radius:G9} mm centred at {centre.Y:G9} mm on the axis), or use a smaller radius"
                + LimitHint(previous, next, round.Radius) + ".");
        }

        var replacement = new List<BoundaryMeridianSpan>
        {
            before with { Geometry = ToSpan(rounded.Previous) },
            new(round.Name, round.Name, ToSpan(rounded.Arc),
                before.SeamAngle, before.SeamAngle.HasValue || after.SeamAngle.HasValue ? after.SeamAngle ?? 0d : null),
            after with { Geometry = ToSpan(rounded.Next) },
        };
        spans.RemoveRange(position, 2);
        spans.InsertRange(position, replacement);
        var result = BoundaryComposePlanner.PlanAxialTrace(name, frame, spans);
        return result.IsSuccess ? KernelResult<BoundaryComposePlan>.Success(result.Value with { RimFinish = round.Name }) : result;
    }

    /// <summary>Ten times the section tolerance: shorter remnants are indistinguishable from their ends.</summary>
    private const double SliverLength = 10 * BoundaryComposePlanner.LinearTolerance;

    /// <summary>For a round that cannot be traced or leaves a sliver: the radius at which it exactly consumes a
    /// neighbour, found by bisection, so the author can use the limit or stay clear of it.</summary>
    private static string LimitHint(LineArcProfileCurve2D previous, LineArcProfileCurve2D next, double radius)
    {
        double? Remainder(double r)
        {
            var result = ProfileCornerRound.TryRound(previous, next, r, out _);
            return result is { Previous: { } p, Next: { } n } ? double.Min(Length(p), Length(n)) : null;
        }
        if (Remainder(1e-6 * radius) is null) return "";
        double low = 1e-6 * radius, high = radius;
        if (Remainder(high) is { } left && left >= SliverLength) return "";
        for (var i = 0; i < 200 && high - low > 1e-13 * radius; i++)
        {
            var middle = (low + high) / 2;
            if (Remainder(middle) is { } m && m >= SliverLength) low = middle; else high = middle;
        }
        return $"; radii up to {low:G9} mm leave a usable span, and {Limit(low, radius):G9} mm is the limit";

        double Limit(double from, double to)
        {
            // The requested radius may still leave a remnant; step past it until the round no longer fits.
            for (var step = double.Max(to - from, 1e-9 * to); Remainder(to) is not null && step < to; step *= 2) (from, to) = (to, to + step);
            for (var i = 0; i < 200 && to - from > 1e-13 * to; i++)
            {
                var middle = (from + to) / 2;
                if (Remainder(middle) is not null) from = middle; else to = middle;
            }
            return from;
        }
    }

    private static double Length(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => double.Hypot(line.End.X - line.Start.X, line.End.Y - line.Start.Y),
        LineArcCircularArc2D arc => double.Abs(arc.SweepAngleRadians) * arc.Radius,
        _ => throw new InvalidOperationException(),
    };

    private static LineArcProfileCurve2D ToProfile(PlanarSpan span) => span switch
    {
        PlanarLine line => new LineArcLineSegment2D(line.Start, line.End),
        PlanarArc arc => new LineArcCircularArc2D(arc.Center, arc.Radius, arc.StartAngle, arc.Sweep),
        _ => throw new InvalidOperationException("An axial span must be a line or arc."),
    };

    private static PlanarSpan ToSpan(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => new PlanarLine(line.Start, line.End),
        LineArcCircularArc2D arc => new PlanarArc(arc.Center, arc.Radius, arc.StartAngleRadians, arc.SweepAngleRadians),
        _ => throw new InvalidOperationException("An axial junction must be traced with lines and arcs."),
    };
}
