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
        IReadOnlyDictionary<string, BoundarySphere> spheres, IReadOnlyDictionary<string, BoundaryPlane> planes, List<string> diagnostics)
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
            spans.Add(new(faceName, support, span));
        }
        return BoundaryComposePlanner.PlanAxialTrace(name, frame, spans);
    }
}
