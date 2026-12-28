using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>
/// An Axis is a value: a point and a direction. <c>Axis(point, direction)</c> may stand wherever a field takes the name of an Axis.
/// It means the same as an <c>Axis</c> declared next to the owner of the field, and that is what it becomes here, once, for all
/// owners. It has a sense: stations are measured and turns are counted along the direction.
/// </summary>
internal static class AxisValueAuthoring
{
    internal const string Prefix = "firmament-axis-value-";

    /// <summary>The point and direction of <c>Axis(point, direction)</c>. <c>Axis(+Z)</c> names a world direction and is not one.</summary>
    internal static bool TryParts(ExpressionSyntax? value, out ExpressionSyntax point, out ExpressionSyntax direction)
    {
        point = direction = null!;
        if (value is not CallSyntax { Target: ReferenceSyntax { Name.Text: "Axis" }, Arguments: [{ Name: null, Default: null } at, { Name: null, Default: null } along] }) return false;
        (point, direction) = (at.Value, along.Value);
        return true;
    }

    internal static string Lower(string source, List<string> diagnostics)
    {
        if (!source.Contains("Axis(", StringComparison.Ordinal) && !source.Contains("Axis (", StringComparison.Ordinal)) return source;
        var document = FirmamentSyntaxParser.Parse(source).Document;
        var names = FirmamentSyntaxTraversal.Declarations(document).Select(d => d.Name?.Text).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var edits = new List<(int Start, int Length, string Text)>();
        Visit(document.Statements, null, null);
        foreach (var edit in edits.OrderByDescending(e => e.Start).ThenByDescending(e => e.Length)) source = source.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text);
        return source;

        // home: the statement of the nearest layout or Model that holds the field. A Pattern's body waits until its element is known.
        void Visit(IEnumerable<StatementSyntax> statements, DeclarationSyntax? owner, StatementSyntax? home)
        {
            var scope = owner is { Type.Name.Text: "Model" } || owner is { Type.Name.Text: "Struct" } && owner.Modifiers.Any(m => m.Name.Text == "Concept");
            foreach (var statement in statements)
            {
                var at = scope ? statement : home;
                if (statement is DeclarationSyntax { Body: { } body } declaration) Visit(body.Statements, declaration, at);
                else if (statement is FieldSyntax field && owner is not null && at is not null) Lower(field, owner, at);
            }
        }

        void Lower(FieldSyntax field, DeclarationSyntax owner, StatementSyntax home)
        {
            if (!TryParts(field.Value, out var point, out var direction))
            {
                if (field.Value is CallSyntax { Target: ReferenceSyntax { Name.Text: "Axis" }, Arguments: var given } && given is not [{ Value: ReferenceSyntax or MemberSyntax or UnarySyntax }])
                    diagnostics.Add($"{Prefix}invalid:{owner.Type.Name.Text}:{owner.Name?.Text}: Write an axis as Axis(point, direction), for example Axis([10mm, 0mm, 0mm], +Z).");
                return;
            }
            var stem = (owner.Name?.Text ?? owner.Type.Name.Text) + "_" + field.Name.Text;
            var name = stem;
            for (var i = 2; !names.Add(name); i++) name = stem + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            edits.Add((field.Value.Span.Start, field.Value.Span.Length, name));
            edits.Add((home.Span.Start, 0, $"Axis {name} {{ Origin: {Vector(point)}; Direction: {Vector(direction)} }}\n"));
        }

        string Vector(ExpressionSyntax value) => FirmamentSyntaxValues.WorldDirection(value) is [var x, var y, var z]
            ? FormattableString.Invariant($"[{x}, {y}, {z}]")
            : source.Substring(value.Span.Start, value.Span.Length);
    }

    /// <summary>The Axis that a field names, from a declaration <paramref name="beside"/> it, from the Model, or as Layout.Name.</summary>
    internal static DeclarationSyntax? Find(IReadOnlyList<DeclarationSyntax> declarations, string? reference, DeclarationSyntax beside)
    {
        if (reference?.Split('.') is not { Length: 1 or 2 } path) return null;
        bool Is(StatementSyntax s) => s is DeclarationSyntax { Type.Name.Text: "Axis", Body: not null } d && d.Name?.Text == path[^1];
        DeclarationSyntax? Only(IEnumerable<StatementSyntax> from) => from.Where(Is).Take(2).ToArray() is [DeclarationSyntax one] ? one : null;
        if (path.Length == 2) return Only(declarations.Where(d => d.Type.Name.Text == "Struct" && d.Name?.Text == path[0]).SelectMany(d => d.Body?.Statements ?? []));
        return Only(declarations.FirstOrDefault(d => d.Body?.Statements.Contains(beside) == true)?.Body?.Statements ?? []) ?? Only(declarations);
    }

    internal static SemanticSymmetryTransform.Axis? Read(DeclarationSyntax? axis, List<string> diagnostics, Func<ExpressionSyntax, ExpressionSyntax>? bind = null)
    {
        if (axis is null) return null;
        var fields = new FirmamentSyntaxFields(axis, diagnostics, null, bind);
        var valid = fields.Vector("Origin", "mm", out var o) & fields.Vector("Direction", "", out var d);
        fields.Take("Reference"); fields.Complete();
        return valid && o.Length == 3 && d.Length == 3 && Direction3D.TryCreate(new(d[0], d[1], d[2]), out var direction) ? new(new(o[0], o[1], o[2]), direction) : null;
    }
}
