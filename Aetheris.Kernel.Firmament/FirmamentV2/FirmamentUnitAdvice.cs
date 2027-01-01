using System.Globalization;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>
/// Explains a rejected source whose units are the likely reason, with the correction written out. It only reads source
/// that has already been rejected, so it never decides what is admitted.
/// </summary>
public static class FirmamentUnitAdvice
{
    private const string Missing = "firmament-unit-missing", Unknown = "firmament-unit-unknown";
    // Fields that hold a length wherever they occur. A bare number in one is reported only when its owner was rejected.
    private static readonly HashSet<string> Lengths = new(StringComparer.OrdinalIgnoreCase)
        { "size", "center", "position", "radius", "diameter", "width", "height", "depth", "length", "distance", "thickness" };

    /// <param name="source">The source as authored.</param>
    /// <param name="rejected">The messages it was rejected with; the names in them say which declarations are at fault.</param>
    public static IReadOnlyList<FirmamentV2ValidationDiagnostic> For(string source, IEnumerable<string> rejected)
    {
        var parsed = FirmamentSyntaxParser.Parse(source);
        if (!parsed.IsSuccess) return [];
        var found = new List<FirmamentV2ValidationDiagnostic>();
        var kinds = Kinds(parsed.Document);
        // Roughness is the one length written in micrometres or microinches.
        var roughness = FirmamentSyntaxTraversal.Declarations(parsed.Document).SelectMany(d => d.Body?.Statements.OfType<FieldSyntax>() ?? [])
            .Where(f => f.Name.Text is "roughness" or "Roughness").Select(f => f.Value.Span).ToHashSet();
        foreach (var expression in FirmamentSyntaxTraversal.Expressions(parsed.Document).Where(e => !roughness.Contains(e.Span)))
            switch (expression)
            {
                case QuantitySyntax { Value: LiteralSyntax { Kind: LiteralKind.Number } number } quantity when Spelling(number.Raw, quantity.Unit.Text) is { } known:
                    Add(Unknown, $"`{Text(quantity)}`: a length is written in mm, cm, m or in. Write `{known}`?", quantity.Span);
                    break;
                case BinarySyntax { Operator: BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Less or BinaryOperator.LessEqual
                    or BinaryOperator.Greater or BinaryOperator.GreaterEqual or BinaryOperator.Equal or BinaryOperator.NotEqual } both:
                    var (left, right) = (Unit(both.Left, kinds), Unit(both.Right, kinds));
                    if (left is null || right is null || left == right || left.Length > 0 && right.Length > 0) break;
                    var (bare, unit) = left.Length == 0 ? (both.Left, right) : (both.Right, left);
                    var verb = both.Operator is BinaryOperator.Add or BinaryOperator.Subtract ? "combines" : "compares";
                    Add(Missing, $"`{Text(both)}` {verb} {Name(unit)} and a plain number." + (Literal(bare) ? $" Write `{Text(bare)}{unit}`?" : ""), bare.Span);
                    break;
                case SequenceSyntax { Kind: SequenceKind.List } list:
                    var units = list.Items.Select(i => Unit(i.Value, kinds)).ToArray();
                    if (units.Contains(null) || units.Where(u => u!.Length > 0).Distinct().ToArray() is not [{ } shared]) break;
                    foreach (var item in list.Items.Where((_, i) => units[i]!.Length == 0))
                        Add(Missing, $"`{Text(list)}` has {Name(shared)} beside a plain number." + (Literal(item.Value) ? $" Write `{Text(item.Value)}{shared}`?" : ""), item.Value.Span);
                    break;
            }
        // `rect2-invalid-size:plate` says that plate was refused; a size without units is then the reason.
        foreach (var parameter in FirmamentSyntaxTraversal.Declarations(parsed.Document).SelectMany(d => d.Modifiers).SelectMany(m => m.Arguments))
            if (parameter is { Range: { } range } && Declared(parameter.Value) is { Length: > 0 } unit)
                foreach (var limit in new[] { range.Minimum, range.Maximum }.Where(Literal))
                    Add(Missing, $"'{parameter.Name!.Text}' is {Name(unit)}, and its limit `{Text(limit)}` has no unit. Write `{Text(limit)}{unit}`?", limit.Span);
        // `firmament-v2-hole-diameter-invalid` names only the field, and a malformed primitive neither.
        var codes = rejected.Select(m => m.Split(' ')[0].TrimEnd(':')).ToArray();
        var names = codes.SelectMany(c => c.Split(':', '.', '\'').Skip(1)).ToHashSet(StringComparer.Ordinal);
        bool Refused(DeclarationSyntax owner, FieldSyntax field) => owner.Name is { } name && names.Contains(name.Text)
            || codes.Any(c => c.EndsWith($"-{owner.Type.Name.Text}-{field.Name.Text}-invalid", StringComparison.OrdinalIgnoreCase)
                || c == FirmamentV2Parser.CanonicalPrimitiveMalformed && field.Name.Text is "size" or "Size" or "radius" or "Radius" or "height" or "Height");
        foreach (var declaration in FirmamentSyntaxTraversal.Declarations(parsed.Document).Where(d => d.Name is not null))
            foreach (var field in declaration.Body?.Statements.OfType<FieldSyntax>().Where(f => Lengths.Contains(f.Name.Text) && Refused(declaration, f)) ?? [])
            {
                var values = field.Value is SequenceSyntax { Kind: SequenceKind.List } vector ? vector.Items.Select(i => i.Value).ToArray() : [field.Value];
                if (values.Length == 0 || !values.All(Literal)) continue;
                var corrected = field.Value is SequenceSyntax ? $"[{string.Join(", ", values.Select(v => Text(v) + "mm"))}]" : Text(field.Value) + "mm";
                Add(Missing, $"'{field.Name.Text}' of '{declaration.Name!.Text}' is a length, and `{Text(field.Value)}` has no unit. Write `{corrected}`?", field.Value.Span);
            }
        return found.DistinctBy(d => d.SourceSpan).OrderBy(d => d.SourceSpan!.Start).ToArray();

        string Text(ExpressionSyntax e) => source.Substring(e.Span.Start, e.Span.Length).Trim();
        void Add(string code, string message, FirmamentV2SourceSpan span) =>
            found.Add(new(code, "error", message) { SourceSpan = span, IsOriginalSource = true, Stage = "Units" });
    }

    private static string Name(string unit) => unit == "mm" ? "a length" : "an angle";
    private static bool Literal(ExpressionSyntax e) => e is LiteralSyntax { Kind: LiteralKind.Number }
        || e is UnarySyntax { Operator: UnaryOperator.Negative or UnaryOperator.Positive, Operand: LiteralSyntax { Kind: LiteralKind.Number } };

    /// <summary>What a length in a unit Firmament does not have would be in one that it has.</summary>
    private static string? Spelling(string number, string unit)
    {
        if (!decimal.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
        string Plain(decimal d) => (d / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
        try
        {
            return unit switch
            {
                "inch" or "inches" or "IN" or "In" => number + "in",
                "ft" or "feet" or "foot" => Plain(value * 12) + "in",
                "thou" or "mil" => Plain(value / 1000) + "in",
                "um" or "micron" or "microns" => Plain(value / 1000) + "mm",
                "MM" or "Mm" or "millimeters" or "millimetres" => number + "mm",
                "CM" or "Cm" => number + "cm",
                _ => null
            };
        }
        catch (OverflowException) { return null; }
    }

    // The unit an expression has: "mm", "deg", "" for a plain number, null when it cannot be told from the syntax.
    private static string? Unit(ExpressionSyntax? e, IReadOnlyDictionary<string, string?> kinds, int depth = 0) => depth > 32 ? null : e switch
    {
        LiteralSyntax { Kind: LiteralKind.Number } => "",
        QuantitySyntax { Unit.Text: "mm" } => "mm",
        QuantitySyntax { Unit.Text: "deg" or "rad" } => "deg",
        ReferenceSyntax r => kinds.GetValueOrDefault(r.Name.Text),
        UnarySyntax { Operator: UnaryOperator.Negative or UnaryOperator.Positive } u => Unit(u.Operand, kinds, depth + 1),
        SequenceSyntax { Kind: SequenceKind.Tuple, Items: [{ Name: null } only] } => Unit(only.Value, kinds, depth + 1),
        BinarySyntax b => (b.Operator, Unit(b.Left, kinds, depth + 1), Unit(b.Right, kinds, depth + 1)) switch
        {
            (_, null, _) or (_, _, null) => null,
            (BinaryOperator.Add or BinaryOperator.Subtract, var l, var r) => l == r ? l : null,
            (BinaryOperator.Multiply, "", var r) => r,
            (BinaryOperator.Multiply or BinaryOperator.Divide, var l, "") => l,
            (BinaryOperator.Divide, var l, var r) when l == r => "",
            _ => null
        },
        ToleranceSyntax t => Unit(t.Nominal, kinds, depth + 1),
        _ => null
    };

    private static string? Declared(ExpressionSyntax? type) => FirmamentSyntaxValues.Reference(type) switch
        { "Length" => "mm", "Angle" => "deg", "Int" or "Float" or "int" or "float" => "", _ => null };

    private static IReadOnlyDictionary<string, string?> Kinds(DocumentSyntax document)
    {
        var kinds = new Dictionary<string, string?>(StringComparer.Ordinal);
        void Define(string name, string? kind) => kinds[name] = kinds.TryGetValue(name, out var other) && other != kind ? null : kind;
        foreach (var d in FirmamentSyntaxTraversal.Declarations(document))
        {
            if (d.Name is { } name && d.Type.Name.Text == "Static") Define(name.Text, Declared(d.Annotation) ?? Unit(d.Initializer, kinds));
            foreach (var parameter in d.Parameters.Concat(d.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments)))
                if (parameter.Name is { } own) Define(own.Text, Declared(parameter.Value));
        }
        return kinds;
    }
}
