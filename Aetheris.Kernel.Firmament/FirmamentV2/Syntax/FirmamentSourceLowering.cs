namespace Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

/// <summary>
/// Writes the conveniences of the source language in its core, before any compiler reads it:
/// <list type="bullet">
/// <item>a length in another unit in mm: <c>1.5in</c> is <c>38.1mm</c>;</item>
/// <item>a parameter's range as a Require: <c>width: Length within 20mm..80mm</c>;</item>
/// <item>a point measured from a named one as its coordinates: <c>plate.BottomLeft + [10mm, 5mm]</c>.</item>
/// </list>
/// Each is one local replacement with nothing evaluated or solved. Doing it here means that no reader further in can miss one.
/// <see cref="Authored"/> takes a place in the result back to the source.
/// </summary>
public static class FirmamentSourceLowering
{
    // Origin is where an error in the replacement belongs, when that is not the place it stands in.
    internal sealed record Edit(int Start, int Length, string Text, FirmamentV2SourceSpan? Origin = null);

    /// <summary>The source in the core language. Text that already is comes back as the same instance, unparsed.</summary>
    public static string Canonical(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Apply(source, Edits(source));
    }

    internal static string Apply(string source, IReadOnlyList<Edit> edits)
    {
        if (edits.Count == 0) return source;
        var output = new System.Text.StringBuilder(source.Length + edits.Count * 8);
        var at = 0;
        foreach (var edit in edits)
        {
            output.Append(source, at, edit.Start - at).Append(edit.Text);
            at = edit.Start + edit.Length;
        }
        return output.Append(source, at, source.Length - at).ToString();
    }

    /// <summary>Where a span of <see cref="Canonical"/> text lies in the source it was made from. Drawn Profiles, written out before, are counted as they last were.</summary>
    public static FirmamentV2SourceSpan Authored(string source, FirmamentV2SourceSpan span) =>
        DxfProfiles.Latest(source) is { } drawn ? drawn.Authored(Authored(Edits(drawn.Source), span)) : Authored(Edits(source), span);

    internal static FirmamentV2SourceSpan Authored(IReadOnlyList<Edit> edits, FirmamentV2SourceSpan span)
    {
        if (edits.Count == 0) return span;
        var drift = 0;
        foreach (var edit in edits)
        {
            var written = edit.Start + drift;
            if (edit.Origin is { } origin && span.Start >= written && span.Start + span.Length <= written + edit.Text.Length && span.Length > 0) return origin;
            drift += edit.Text.Length - edit.Length;
        }
        var start = Place(span.Start, false);
        return new(start, Place(span.Start + span.Length, true) - start);

        // Inside a replacement there is no counterpart, so a span grows to hold the whole of it.
        int Place(int position, bool end)
        {
            var moved = 0;
            foreach (var edit in edits)
            {
                var written = edit.Start + moved;
                if (position <= written) break;
                if (position < written + edit.Text.Length) return end ? edit.Start + edit.Length : edit.Start;
                moved += edit.Text.Length - edit.Length;
            }
            return position - moved;
        }
    }

    private static List<Edit> Edits(string source)
    {
        if (!Mentioned(source)) return [];
        var document = FirmamentSyntaxParser.Parse(source).Document;
        var larger = Ranges(document).Concat(Points(document)).ToList();
        var units = Units(source, FirmamentSyntaxTraversal.Expressions(document)).ToList();
        // Text with no statements in it is one value, such as a field's own text.
        if (larger.Count + units.Count == 0 && FirmamentSyntaxParser.ParseExpression(source) is { Expression: { } value, Diagnostics.Count: 0 })
            units = Units(source, FirmamentSyntaxTraversal.Expressions(value)).ToList();
        // What replaces a range or a point is already in mm.
        return [.. units.Where(u => !larger.Any(l => u.Start >= l.Start && u.Start < l.Start + l.Length)).Concat(larger).Distinct().OrderBy(e => e.Start)];
    }

    // Each number and each unit by itself, so that everything between them keeps its place.
    private static IEnumerable<Edit> Units(string source, IEnumerable<ExpressionSyntax> expressions)
    {
        foreach (var quantity in expressions.OfType<QuantitySyntax>())
        {
            var unit = quantity.Unit.Span;
            if (quantity.Unit.Text != "mm" || !FirmamentLengthUnits.IsAlias(source.Substring(unit.Start, unit.Length))) continue;
            yield return new(unit.Start, unit.Length, "mm");
            foreach (var literal in FirmamentSyntaxTraversal.Expressions(quantity.Value).OfType<LiteralSyntax>())
                yield return new(literal.Span.Start, literal.Span.Length, literal.Raw);
        }
    }

    // `Template<width: Length = 40mm within 20mm..80mm> Model P {` keeps its signature and gains
    // `Require widthMinimum => width >= 20mm; Require widthMaximum => width <= 80mm;` on the line of its brace.
    private static IEnumerable<Edit> Ranges(DocumentSyntax document)
    {
        foreach (var declaration in FirmamentSyntaxTraversal.Declarations(document).Where(d => d.Body is not null))
        {
            var ranged = declaration.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments)
                .Where(a => a is { Name: not null, Range: not null }).ToArray();
            if (ranged.Length == 0) continue;
            var taken = declaration.Body!.Statements.OfType<DeclarationSyntax>().Select(d => d.Name?.Text).ToHashSet();
            foreach (var parameter in ranged) yield return new(parameter.Range!.Span.Start, parameter.Range.Span.Length, "");
            foreach (var parameter in ranged)
                foreach (var (bound, relation, limit) in new[] { ("Minimum", ">=", parameter.Range!.Minimum), ("Maximum", "<=", parameter.Range.Maximum) })
                {
                    var name = parameter.Name!.Text + bound;
                    while (taken.Contains(name)) name += "_";
                    yield return new(declaration.Body.Span.Start + 1, 0, $" Require {name} => {parameter.Name.Text} {relation} {FirmamentSyntaxWriter.Expression(limit)};", limit.Span);
                }
        }
    }

    private static IEnumerable<Edit> Points(DocumentSyntax document)
    {
        var declarations = FirmamentSyntaxTraversal.Declarations(document).Where(d => d.Body is not null).ToArray();
        foreach (var layout in declarations)
        {
            var guides = Guides(layout);
            foreach (var guide in guides.Values)
                foreach (var field in Fields(guide).Where(f => Is(f, "Position") || Is(f, "Center")))
                    if (Measured(field.Value) && Coordinates(field.Value, guides, []) is var (x, y))
                        yield return new(field.Value.Span.Start, field.Value.Span.Length, $"[{x}, {y}]", field.Value.Span);
        }
        // A hole in the top of a Compose has the frame of a layout on XY, so a point of the layout is its own coordinates there.
        var layouts = declarations.Where(d => d is { Name: not null, Type.Name.Text: "Struct" } && d.Modifiers.Any(m => m.Name.Text == "Concept")
                && d.Clauses.All(c => c.Kind == ClauseKind.On && FirmamentSyntaxValues.Reference(c.Value) == "XY"))
            .GroupBy(d => d.Name!.Text).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        if (layouts.Count == 0) yield break;
        foreach (var hole in declarations.Where(d => d.Type.Name.Text == "Compose").SelectMany(d => d.Body!.Statements.OfType<DeclarationSyntax>())
            .Where(d => d is { Type.Name.Text: "Hole", Body: not null } && Fields(d).Any(f => Is(f, "On") && FirmamentSyntaxValues.Reference(f.Value) is "Top" or "+Z")))
            foreach (var field in Fields(hole).Where(f => Is(f, "Center")))
                if (Within(field.Value) is var (layout, point) && Coordinates(point, Guides(layout), []) is var (x, y))
                    yield return new(field.Value.Span.Start, field.Value.Span.Length, $"[{x}, {y}]", field.Value.Span);

        // `layout.plate.TopLeft + [..]` as the layout, and the point as the layout itself would write it.
        (DeclarationSyntax Layout, ExpressionSyntax Point)? Within(ExpressionSyntax value) => value switch
        {
            MemberSyntax { Target: ReferenceSyntax owner } m when layouts.TryGetValue(owner.Name.Text, out var layout) => (layout, new ReferenceSyntax(m.Member, m.Span)),
            MemberSyntax { Target: MemberSyntax { Target: ReferenceSyntax owner } inner } m when layouts.TryGetValue(owner.Name.Text, out var layout) =>
                (layout, new MemberSyntax(new ReferenceSyntax(inner.Member, inner.Span), m.Member, m.Span)),
            BinarySyntax { Operator: BinaryOperator.Add or BinaryOperator.Subtract, Right: SequenceSyntax } sum when Within(sum.Left) is var (layout, point) => (layout, sum with { Left = point }),
            _ => null
        };
    }

    private static IEnumerable<FieldSyntax> Fields(DeclarationSyntax declaration) => declaration.Body!.Statements.OfType<FieldSyntax>();

    private static Dictionary<string, DeclarationSyntax> Guides(DeclarationSyntax layout) => layout.Body!.Statements.OfType<DeclarationSyntax>()
        .Where(d => d is { Name: not null, Body: not null, Type.Name.Text: "Point2" or "Rect2" or "Circle2" })
        .GroupBy(d => d.Name!.Text).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);

    private static bool Is(FieldSyntax field, string name) => FirmamentSyntaxFields.SameField(field.Name.Text, name);

    /// <summary>A named point, or one with an offset. A plain vector is left as it is.</summary>
    private static bool Measured(ExpressionSyntax value) => value is MemberSyntax
        || value is BinarySyntax { Operator: BinaryOperator.Add or BinaryOperator.Subtract, Left: ReferenceSyntax or MemberSyntax or BinarySyntax, Right: SequenceSyntax { Kind: SequenceKind.List } };

    // Null when the point is not one these guides define; its reader then refuses it as before.
    private static (string X, string Y)? Coordinates(ExpressionSyntax value, IReadOnlyDictionary<string, DeclarationSyntax> guides, HashSet<string> active)
    {
        switch (value)
        {
            case SequenceSyntax { Kind: SequenceKind.List, Items: [{ Name: null } x, { Name: null } y] }:
                return (FirmamentSyntaxWriter.Expression(x.Value), FirmamentSyntaxWriter.Expression(y.Value));
            case CallSyntax { Target: ReferenceSyntax { Name.Text: "Point2" }, Arguments: [{ Name: null } x, { Name: null } y] }:
                return (FirmamentSyntaxWriter.Expression(x.Value), FirmamentSyntaxWriter.Expression(y.Value));
            case BinarySyntax { Operator: BinaryOperator.Add or BinaryOperator.Subtract } sum:
                var sign = sum.Operator == BinaryOperator.Add ? "+" : "-";
                return Coordinates(sum.Left, guides, active) is var (a, b) && Coordinates(sum.Right, guides, active) is var (c, d)
                    ? ($"({a} {sign} {c})", $"({b} {sign} {d})") : null;
            case ReferenceSyntax name when guides.TryGetValue(name.Name.Text, out var point) && point.Type.Name.Text == "Point2":
                return Of(point, "Position");
            case MemberSyntax { Target: ReferenceSyntax owner } corner when guides.TryGetValue(owner.Name.Text, out var shape):
                if (corner.Member.Text is "Center" or "center" && shape.Type.Name.Text is "Rect2" or "Circle2") return Of(shape, "Center");
                if (shape.Type.Name.Text != "Rect2" || Sides(corner.Member.Text) is not var (right, up)
                    || shape.Body!.Statements.OfType<FieldSyntax>().SingleOrDefault(f => Is(f, "Size"))?.Value is not { } size
                    || Coordinates(size, guides, active) is not var (width, height) || Of(shape, "Center") is not var (cx, cy)) return null;
                return ($"({cx} {right} {width} / 2)", $"({cy} {up} {height} / 2)");
            default: return null;
        }

        (string, string)? Of(DeclarationSyntax guide, string field)
        {
            // Two points measured from each other have no position.
            if (!active.Add(guide.Name!.Text)) return null;
            try { return guide.Body!.Statements.OfType<FieldSyntax>().SingleOrDefault(f => Is(f, field)) is { } center ? Coordinates(center.Value, guides, active) : null; }
            finally { active.Remove(guide.Name.Text); }
        }
        static (string Right, string Up)? Sides(string corner) => corner switch
            { "BottomLeft" => ("-", "-"), "BottomRight" => ("+", "-"), "TopLeft" => ("-", "+"), "TopRight" => ("+", "+"), _ => null };
    }

    // Cheap: most source uses none of them, and then it is not parsed here.
    private static bool Mentioned(string source)
    {
        for (var i = 1; i < source.Length; i++)
            switch (source[i])
            {
                case 'i' or 'c' or 'm':
                    if (source[i] == 'i' && !Next(i, 'n') || source[i] == 'c' && !Next(i, 'm') || source[i] == 'm' && i + 1 < source.Length && char.IsLetterOrDigit(source[i + 1])) break;
                    if (Before(i) is var c && (char.IsDigit(c) || c is '.' or ']' or ')')) return true;
                    break;
                case '.' when source[i - 1] == '.': return true;
                case '[' when Before(i) is '+' or '-': return true;
                case ':' when source.AsSpan(0, i).EndsWith("enter") && i + 2 < source.Length && Named(i + 1): return true;
                case 'C' or 'T' or 'B' when source[i - 1] == '.' && (source.AsSpan(i).StartsWith("Center") || source.AsSpan(i).StartsWith("Top") || source.AsSpan(i).StartsWith("Bottom")): return true;
            }
        return false;

        // `center: layout.point`
        bool Named(int i)
        {
            while (i < source.Length && char.IsWhiteSpace(source[i])) i++;
            var start = i;
            while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) i++;
            return i > start && char.IsLetter(source[start]) && i < source.Length && source[i] == '.';
        }
        bool Next(int i, char c) => i + 1 < source.Length && source[i + 1] == c;
        char Before(int i) { while (--i > 0 && char.IsWhiteSpace(source[i])) { } return i >= 0 ? source[i] : ' '; }
    }
}
