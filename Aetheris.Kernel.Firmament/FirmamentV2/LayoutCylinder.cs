using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary><c>Cylinder Runner { axis: Along; radius: 20mm }</c> of a layout, with its <c>Axis</c>.</summary>
internal sealed record LayoutCylinder(DeclarationSyntax Layout, DeclarationSyntax Declaration)
{
    /// <summary>Null when the name is not a Cylinder of a Concept Struct.</summary>
    internal static LayoutCylinder? Find(string source, string reference)
    {
        if (reference.Split('.') is not [var owner, var member] || !source.Contains("Cylinder", StringComparison.Ordinal)) return null;
        return FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document)
            .Where(d => d is { Type.Name.Text: "Struct", Body: not null } && d.Name?.Text == owner && d.Modifiers.Any(m => m.Name.Text == "Concept"))
            .SelectMany(d => d.Body!.Statements.OfType<DeclarationSyntax>().Where(c => c is { Type.Name.Text: "Cylinder", Body: not null } && c.Name?.Text == member).Select(c => new LayoutCylinder(d, c))).FirstOrDefault();
    }

    internal (Point3D Origin, Vector3D Direction, double Radius)? Read(Func<ExpressionSyntax, ExpressionSyntax>? bind, out string? why)
    {
        ExpressionSyntax? Field(DeclarationSyntax d, string name) => d.Body?.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, name))?.Value is { } value ? bind?.Invoke(value) ?? value : null;
        why = null;
        if (!FirmamentSyntaxValues.TryMeasure(Field(Declaration, "Radius"), "mm", out var radius) || !double.IsFinite(radius) || radius <= 0) { why = "it needs a radius above zero."; return null; }
        var name = FirmamentSyntaxValues.Reference(Field(Declaration, "Axis"));
        var axis = Layout.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d is { Type.Name.Text: "Axis", Body: not null } && d.Name?.Text == name);
        if (axis is null) { why = "its axis must name an Axis of the same layout."; return null; }
        if (!FirmamentSyntaxValues.Vector(Field(axis, "Origin"), "mm", out var o) || o.Length != 3 || !o.All(double.IsFinite)) { why = $"'{name}' needs an origin of three lengths."; return null; }
        if (!FirmamentSyntaxValues.Vector(Field(axis, "Direction"), "", out var d) || d.Length != 3 || !d.All(double.IsFinite) || d.All(c => c == 0)) { why = $"'{name}' needs a direction."; return null; }
        var direction = new Vector3D(d[0], d[1], d[2]);
        return (new(o[0], o[1], o[2]), direction / direction.Length, radius);
    }
}
