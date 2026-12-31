using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>
/// A Concept Struct makes no material, so nothing downstream notices a member it cannot read. Every other declaration is
/// refused by the compiler that owns it; these are refused here, before any of them.
/// </summary>
public static class ConceptLayoutAdmission
{
    // Beside the shapes that Profiles read, which their own compiler lists. ConceptLayoutAdmissionTests holds both against
    // everything the fixtures write.
    private static readonly string[] Known =
    [
        "Point2", "Point3", "Points", "Line2", "Line3", "Arc2", "Circle3", "Curve2", "Curve3", "Outline2", "Surface", "CurveSet3", "Axis", "Axis2", "Plane", "DatumFrame", "Datum", "Path", "Path3", "Span",
        "Box", "Sphere", "Cylinder", "Cone", "Frustum", "Torus", "Ellipsoid", "EllipticCylinder", "Paraboloid", "Hyperboloid", "Coil", "Extrude", "Revolve",
        "Pattern", "Profile", "ProfileDelta", "CornerProfile", "EdgeProfile", "FigureFit", "Static", "Require", "Concept", "Record", "Derive",
        // The commonest closed shapes, so that a misspelling of one can be answered.
        "Rect2", "RoundedRect2", "Circle2", "Ellipse2", "Slot2", "Polygon2", "RegularPolygon2", "Triangle2", "CubicBezier2",
    ];

    private static bool IsKnown(string type) => Known.Contains(type, StringComparer.Ordinal) || ClosedBoundary2Authoring.IsBoundaryType(type) || ProfileAuthoringParser.OwnsConstructionGuide(type);

    public static IReadOnlyList<FirmamentV2ValidationDiagnostic> Check(string source, DocumentSyntax document)
    {
        if (!source.Contains("Concept", StringComparison.Ordinal)) return [];
        // Sheet metal lays out tabs and notches as well, and accounts for every statement of its layouts itself.
        if (FirmamentSyntaxTraversal.Declarations(document).Any(d => d.Type.Name.Text == "SheetMetal")) return [];
        var found = new List<FirmamentV2ValidationDiagnostic>();
        foreach (var layout in FirmamentSyntaxTraversal.Declarations(document).Where(d => d is { Type.Name.Text: "Struct", Body: not null } && d.Modifiers.Any(m => m.Name.Text == "Concept")))
        {
            var members = layout.Body!.Statements.OfType<DeclarationSyntax>().ToArray();
            foreach (var member in members.Where(m => m.Modifiers.Count == 0 && !IsKnown(m.Type.Name.Text)))
                Add("firmament-layout-member-unknown", $"Concept Struct '{layout.Name?.Text}' cannot hold a '{member.Type.Name.Text}'."
                    + (Nearest(member.Type.Name.Text) is { } near ? $" Did you mean {near}?" : ""), member.Type.Name.Span);
            // A line's ends may be written as points of the same layout.
            var points = members.Where(m => m.Name is not null).Select(m => m.Name!.Text).Concat(layout.Body.Statements.OfType<FieldSyntax>().Select(f => f.Name.Text)).ToHashSet(StringComparer.Ordinal);
            foreach (var line in members.Where(m => m is { Type.Name.Text: "Line2" or "Line3" or "Arc2", Body: not null }))
                foreach (var end in line.Body!.Statements.OfType<FieldSyntax>().Where(f => f.Name.Text.Equals("from", StringComparison.OrdinalIgnoreCase) || f.Name.Text.Equals("to", StringComparison.OrdinalIgnoreCase)))
                    if (end.Value is ReferenceSyntax point && !points.Contains(point.Name.Text) && !Declared(document, point.Name.Text))
                        Add("firmament-layout-point-unknown", $"{line.Type.Name.Text} '{line.Name?.Text}' goes {end.Name.Text.ToLowerInvariant()} '{point.Name.Text}', which '{layout.Name?.Text}' does not declare.", point.Span);
        }
        return found;

        void Add(string code, string message, FirmamentV2SourceSpan span) => found.Add(FirmamentFrontendSchemas.Located(source, code, message, span));
    }

    // A Template parameter, a Static, or an enclosing pattern's entry.
    private static bool Declared(DocumentSyntax document, string name) =>
        FirmamentSyntaxTraversal.Declarations(document).Any(d => d.Name?.Text == name || d.Modifiers.Any(m => m.Arguments.Any(a => a.Name?.Text == name)));

    private static string? Nearest(string written) => Known.FirstOrDefault(k => k.Equals(written, StringComparison.OrdinalIgnoreCase))
        ?? Known.FirstOrDefault(k => k.TrimEnd('2', '3') == written.TrimEnd('2', '3'))
        ?? Known.Where(k => Distance(k, written) <= 2 && written.Length > 3).MinBy(k => Distance(k, written));

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0]; row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[^1];
    }
}
