using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public static partial class FirmamentV2Parser
{
    private static KernelResult<BoundaryComposePlan>? BindAxialStack(string name, ExpressionSyntax selection,
        IReadOnlyDictionary<string, BoundaryCylinder> cylinders, IReadOnlyDictionary<string, BoundaryCone> cones,
        IReadOnlyDictionary<string, BoundaryFrustum> frustums, IReadOnlyDictionary<string, BoundarySphere> spheres,
        IReadOnlyDictionary<string, BoundaryPlane> planes)
    {
        if (selection is not CallSyntax { Target: ReferenceSyntax { Name.Text: "AnyOf" }, Arguments.Count: >= 2 } call)
            return null;

        var spans = new List<(string Name, BoundaryFrustum Guide)>();
        AxialSphereCap? lower = null;
        AxialSphereCap? upper = null;
        foreach (var operand in call.Arguments)
        {
            if (PositionalReference(operand) is { } guide)
            {
                if (AxialGuide(guide, cylinders, cones, frustums) is not { } span) return null;
                spans.Add((guide, span));
            }
            else if (operand is { Name: null, Default: null, Value: CallSyntax half }
                && TryHalfRegion(half, out var sphereName, out var planeName, out var above)
                && spheres.TryGetValue(sphereName, out var sphere) && planes.TryGetValue(planeName, out var plane))
            {
                if (above && upper is null) upper = new(sphereName, sphere, plane);
                else if (!above && lower is null) lower = new(sphereName, sphere, plane);
                else return null;
            }
            else return null;
        }

        // Cylinder pairs already belong to the boundary intersection planner.
        var hasTaper = spans.Any(span => span.Guide.BottomRadius != span.Guide.TopRadius);
        return spans.Count > 0 && (hasTaper || upper is not null || lower is not null)
            ? BoundaryComposePlanner.PlanAxialStack(name, spans, lower, upper)
            : null;
    }

    private static BoundaryFrustum? AxialGuide(string guide, IReadOnlyDictionary<string, BoundaryCylinder> cylinders,
        IReadOnlyDictionary<string, BoundaryCone> cones, IReadOnlyDictionary<string, BoundaryFrustum> frustums)
    {
        if (frustums.TryGetValue(guide, out var frustum)) return frustum;
        if (cylinders.TryGetValue(guide, out var cylinder) && cylinder.IsFinite)
            return new(cylinder.Origin, cylinder.Axis, cylinder.Radius, cylinder.Radius, cylinder.From, cylinder.To);
        if (cones.TryGetValue(guide, out var cone))
            return new(cone.Apex, cone.Axis, 0d, cone.Radius, 0d, cone.Height);
        return null;
    }
}
