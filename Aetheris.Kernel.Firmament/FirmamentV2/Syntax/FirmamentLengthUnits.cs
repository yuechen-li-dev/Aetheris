using System.Globalization;

namespace Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

/// <summary>
/// The spellings of a length other than mm. They exist in source text only: the syntax parser turns each into
/// millimetres, in decimal and so exactly (1.5in is 38.1mm), and nothing after it sees another unit.
/// <see cref="FirmamentSourceLowering"/> does the same to the text.
/// </summary>
public static class FirmamentLengthUnits
{
    /// <summary>One inch is 25.4 mm by definition.</summary>
    private static decimal? Millimetres(string unit) => unit switch { "in" => 25.4m, "cm" => 10m, "m" => 1000m, _ => null };

    public static bool IsAlias(string unit) => Millimetres(unit) is not null;

    /// <summary>The number of millimetres, written as source writes it. False when it has no exact decimal spelling here.</summary>
    internal static bool TryConvert(string number, string unit, out string millimetres)
    {
        millimetres = "";
        if (Millimetres(unit) is not { } scale
            || !decimal.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || decimal.GetBits(value)[3] >> 16 > 24) return false;
        try { millimetres = (value * scale / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture); }
        catch (OverflowException) { return false; }
        return true;
    }

    /// <summary>The same quantity in mm at the same place in the source. Null leaves the unit as written, for its reader to refuse.</summary>
    internal static ExpressionSyntax? Convert(ExpressionSyntax value, IdentifierSyntax unit, FirmamentV2SourceSpan span) =>
        Scale(value, unit.Text) is { } scaled ? new QuantitySyntax(scaled, unit with { Text = "mm" }, span) : null;

    private static ExpressionSyntax? Scale(ExpressionSyntax value, string unit)
    {
        switch (value)
        {
            case LiteralSyntax { Kind: LiteralKind.Number } literal:
                return TryConvert(literal.Raw, unit, out var millimetres) ? literal with { Raw = millimetres } : null;
            case UnarySyntax { Operator: UnaryOperator.Positive or UnaryOperator.Negative } sign:
                return Scale(sign.Operand, unit) is { } operand ? sign with { Operand = operand } : null;
            case SequenceSyntax sequence:
                var items = sequence.Items.Select(i => Scale(i.Value, unit) is { } item ? i with { Value = item } : null).ToArray();
                return items.All(i => i is not null) ? sequence with { Items = items! } : null;
            default: return null;
        }
    }
}
