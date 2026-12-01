using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public static partial class FirmamentV2Parser
{
    private static KernelResult<BoundaryComposePlan>? BindSpherePostRound(string name, ExpressionSyntax selection, BoundaryJunctionRound round,
        IReadOnlyDictionary<string, BoundarySphere> spheres, IReadOnlyDictionary<string, BoundaryCylinder> cylinders)
    {
        if (selection is not CallSyntax { Target: ReferenceSyntax { Name.Text: "AnyOf" }, Arguments: [var a, var b] }
            || PositionalReference(a) is not { } first || PositionalReference(b) is not { } second)
            return null;
        var left = first[(first.LastIndexOf('.') + 1)..];
        var right = second[(second.LastIndexOf('.') + 1)..];
        if (left == right || !(round.Left == left && round.Right == right || round.Right == left && round.Left == right))
            return null;
        if (spheres.TryGetValue(first, out var sphere) && cylinders.TryGetValue(second, out var post))
            return BoundaryComposePlanner.PlanSpherePostRound(name, first, sphere, second, post, round);
        if (spheres.TryGetValue(second, out sphere) && cylinders.TryGetValue(first, out post))
            return BoundaryComposePlanner.PlanSpherePostRound(name, second, sphere, first, post, round);
        return null;
    }

    private static KernelResult<BoundaryComposePlan>? BindToroidalBore(string name, ExpressionSyntax selection,
        IReadOnlyDictionary<string, BoundaryBox> boxes, IReadOnlyDictionary<string, BoundaryTorus> tori)
    {
        if (selection is CallSyntax { Target: ReferenceSyntax { Name.Text: "Except" }, Arguments: [var stock, var cut] }
            && PositionalReference(stock) is { } boxName && boxes.TryGetValue(boxName, out var box)
            && cut is { Name: null, Default: null, Value: CallSyntax { Target: ReferenceSyntax { Name.Text: "Bore" }, Arguments: [var operand] } }
            && PositionalReference(operand) is { } torusName && tori.TryGetValue(torusName, out var torus))
            return BoundaryComposePlanner.PlanToroidalBore(name, boxName, box, torusName, torus);
        return null;
    }
}
