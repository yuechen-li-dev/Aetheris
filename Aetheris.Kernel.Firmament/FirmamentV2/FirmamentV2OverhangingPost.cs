using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public static partial class FirmamentV2Parser
{
    private static KernelResult<BoundaryComposePlan>? BindOverhangingPostChamfer(string name, ExpressionSyntax selection, BoundaryBoreChamfer chamfer,
        IReadOnlyDictionary<string, BoundaryCylinder> cylinders, IReadOnlyDictionary<string, BoundaryBox> boxes)
    {
        if (selection is CallSyntax { Target: ReferenceSyntax { Name.Text: "Except" }, Arguments: [var stock, var cut] }
            && PositionalReference(cut) is { } boreName && cylinders.TryGetValue(boreName, out var bore)
            && stock is { Name: null, Default: null, Value: CallSyntax { Target: ReferenceSyntax { Name.Text: "AnyOf" }, Arguments: [var part, var boss] } }
            && PositionalReference(part) is { } plateName && boxes.TryGetValue(plateName, out var plate)
            && PositionalReference(boss) is { } postName && cylinders.TryGetValue(postName, out var post))
            return BoundaryComposePlanner.PlanOverhangingPostChamfer(name, plateName, plate, postName, post, boreName, bore, chamfer);
        return null;
    }
}
