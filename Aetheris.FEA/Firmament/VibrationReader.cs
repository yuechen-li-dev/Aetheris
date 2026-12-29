using System.Globalization;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.FEA.Firmament;

/// <summary>The fields that only an <c>Analysis Vibration</c> has.</summary>
internal static class VibrationReader
{
    private const string Forms = "Write Tone(1) == A5 tol 5cents, Tone(1) >= 200Hz, or Tone(2) / Tone(1) == 4 tol 0.05.";

    public static VibrationSettings Read(FirmamentSyntaxScope block, FirmamentDomainBinding binding, string source, List<AnalysisDiagnostic> diagnostics)
    {
        var modes = VibrationSettings.DefaultModes; var loss = VibrationSettings.DefaultLossFactor;
        if (block.Raw("modes") is { } many && (!int.TryParse(many, NumberStyles.None, CultureInfo.InvariantCulture, out modes) || modes is < 1 or > VibrationSettings.MaximumModes))
        { block.Invalid("modes", $"Ask for 1 to {VibrationSettings.MaximumModes} tones."); modes = 1; }
        var said = block.Raw("lossFactor");
        if (said is not null && (!double.TryParse(said, NumberStyles.Float, CultureInfo.InvariantCulture, out loss) || loss is not (> 0 and < .5)))
        { block.Invalid("lossFactor", "The loss factor is a number between 0 and 0.5: about 0.001 for a metal bar, 0.01 for hardwood."); loss = VibrationSettings.DefaultLossFactor; }
        var requirements = new List<ToneRequirement>();
        foreach (var child in block.Children("Require"))
        {
            child.AdmitInitializer();
            var span = binding.OriginalSpan(child.Span) ?? child.Span;
            var at = new AnalysisProvenance(source, span.Start, span.Length, "Require " + child.Name);
            if (child.Declaration.Name is not null && child.Declaration.Initializer is { } predicate && Requirement(child.Name, predicate, binding, at) is { } made) requirements.Add(made);
            else diagnostics.Add(new("vibration-requirement", AnalysisDiagnosticSeverity.Error, $"'Require {child.Name}' is not about a tone. {Forms}", at));
        }
        (Point3D, Vector3D)? strike = null;
        foreach (var child in block.Children("Strike"))
        {
            if (strike is not null) { child.Invalid("Strike", "A part has one Strike."); continue; }
            var place = Numbers(child.Take("at"), "mm"); var along = child.Raw("along");
            var axis = along is ['+' or '-', 'X' or 'Y' or 'Z'] ? "XYZ".IndexOf(along[1]) : -1; var sign = along is ['-', ..] ? -1 : 1;
            if (place is null) child.Invalid("at", "Give a point on the part, such as [120mm, 0mm, 8mm].");
            if (axis < 0) child.Invalid("along", "Give the direction of the blow: +X, -X, +Y, -Y, +Z or -Z.");
            if (place is not null && axis >= 0) strike = (new(place[0], place[1], place[2]), new(axis == 0 ? sign : 0, axis == 1 ? sign : 0, axis == 2 ? sign : 0));
        }
        return new(modes, loss, said is null, requirements) { Strike = strike };
    }

    private static double[]? Numbers(ExpressionSyntax? value, string unit) => value is not null && FirmamentSyntaxValues.Vector(value, unit, out var numbers) && numbers.Length == 3 && numbers.All(double.IsFinite) ? numbers : null;

    private static ToneRequirement? Requirement(string name, ExpressionSyntax predicate, FirmamentDomainBinding binding, AnalysisProvenance at)
    {
        // tol binds more loosely than ==, so it holds the whole comparison.
        var allowed = predicate as ToleranceSyntax;
        if ((allowed?.Nominal ?? predicate) is not BinarySyntax { Operator: BinaryOperator.Equal or BinaryOperator.GreaterEqual or BinaryOperator.LessEqual } said) return null;
        var comparison = said.Operator switch { BinaryOperator.Equal => ToneComparison.Within, BinaryOperator.GreaterEqual => ToneComparison.AtLeast, _ => ToneComparison.AtMost };
        int tone; int? over = null;
        if (said.Left is BinarySyntax { Operator: BinaryOperator.Divide } ratio)
        {
            if (Tone(ratio.Left) is not { } upper || Tone(ratio.Right) is not { } lower) return null;
            (tone, over) = (upper, lower);
        }
        else if (Tone(said.Left) is { } only) tone = only;
        else return null;
        // An equation needs room around it, and a limit has none.
        if ((allowed is null) == (comparison == ToneComparison.Within) || allowed?.Minus is not null) return null;
        if (Value(said.Right) is not { } target || target.Number <= 0 || (over is null) != (target.Unit is "Hz")) return null;
        var width = (Number: 0d, Unit: "");
        if (allowed is not null)
        {
            if (Value(allowed.Plus) is not { } given || given.Number <= 0 || given.Unit != "cents" && given.Unit != target.Unit) return null;
            width = given;
        }
        return new(name, tone, over, comparison, target.Number, width.Number, width.Unit == "cents", string.Join(' ', binding.Source.Substring(predicate.Span.Start, predicate.Span.Length).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("\"", ""), at);

        static int? Tone(ExpressionSyntax value) => value is CallSyntax { Arguments: [{ Name: null, Value: LiteralSyntax { Kind: LiteralKind.Number } number }] } call
            && FirmamentSyntaxValues.Reference(call.Target) == "Tone" && int.TryParse(number.Raw, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= VibrationSettings.MaximumModes ? n : null;

        (double Number, string Unit)? Value(ExpressionSyntax value)
        {
            // A Template may hand over the note as text.
            value = binding.Nominal(value);
            if (FirmamentSyntaxValues.Reference(value) is { } word && MusicalNote.TryParse(word, out var midi)) return (MusicalNote.Hertz(midi), "Hz");
            return value switch
            {
                QuantitySyntax { Value: LiteralSyntax number, Unit.Text: "Hz" or "kHz" or "cents" } quantity when double.TryParse(number.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    => quantity.Unit.Text == "kHz" ? (1000 * n, "Hz") : (n, quantity.Unit.Text),
                LiteralSyntax { Kind: LiteralKind.Number } plain when double.TryParse(plain.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => (n, ""),
                _ => null,
            };
        }
    }
}
