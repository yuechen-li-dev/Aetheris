using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static class ChamferDistanceSyntax
{
    internal static bool TryRead(ExpressionSyntax? expression, out double start, out double? end)
    {
        end = null;
        if (FirmamentSyntaxValues.TryMeasure(expression, "mm", out start)) return true;
        if (expression is not CallSyntax { Target: ReferenceSyntax { Name.Text: "Linear" },
            Arguments: [{ Name: null, Default: null, Value: var first }, { Name: null, Default: null, Value: var last }] }
            || !FirmamentSyntaxValues.TryMeasure(first, "mm", out start) || !FirmamentSyntaxValues.TryMeasure(last, "mm", out var finish)
            || !double.IsFinite(start) || !double.IsFinite(finish) || start <= 0d || finish <= 0d) return false;
        end = finish;
        return true;
    }
}
