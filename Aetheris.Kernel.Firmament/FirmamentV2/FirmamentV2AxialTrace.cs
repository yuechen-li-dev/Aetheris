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
        if (ProfileCornerRound.TryRound(ToProfile(before.Geometry), ToProfile(after.Geometry), round.Radius, out var reason)
            is not { Previous: { } trimmedBefore, Next: { } trimmedAfter } rounded)
            return BoundaryComposePlanner.AxialTraceFailure($"The junction round '{round.Name}' could not be traced: {reason}.");

        spans[position] = before with { Geometry = ToSpan(trimmedBefore) };
        spans[position + 1] = after with { Geometry = ToSpan(trimmedAfter) };
        spans.Insert(position + 1, new(round.Name, round.Name, ToSpan(rounded.Arc),
            before.SeamAngle, before.SeamAngle.HasValue || after.SeamAngle.HasValue ? after.SeamAngle ?? 0d : null));
        var result = BoundaryComposePlanner.PlanAxialTrace(name, frame, spans);
        return result.IsSuccess ? KernelResult<BoundaryComposePlan>.Success(result.Value with { RimFinish = round.Name }) : result;
    }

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
