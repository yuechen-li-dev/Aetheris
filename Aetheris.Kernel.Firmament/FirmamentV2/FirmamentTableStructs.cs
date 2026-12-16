using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal sealed record BoundTableStruct(string Name, IReadOnlyDictionary<string, TemplateStaticTableIr> Tables,
    IReadOnlyDictionary<string, ExpressionSyntax> Scalars);

internal sealed partial class FirmamentCompileTimeValues
{
    private readonly Dictionary<string, BoundTableStruct> tableStructs = new(StringComparer.Ordinal);
    internal bool TryTableStruct(string name, out BoundTableStruct instance) => tableStructs.TryGetValue(name, out instance!);

    // Columnar data disappears before the geometry pass. Check its structural
    // contract while the nominal row types and the original tables are available.
    internal IReadOnlyList<FirmamentV2SourceSpan> BindTableStructs(string text,
        FirmamentV2TemplateExpansion.DataCatalog catalog, List<string> errors)
    {
        if (catalog.Tables.Count == 0 && !text.Contains("GeneralTolerance", StringComparison.Ordinal)) return [];
        var spans = new List<FirmamentV2SourceSpan>();
        var declarations = FirmamentV2Parser.MechanicalDeclarations(FirmamentSyntaxParser.Parse(text).Document.Statements).ToArray();
        var policies = declarations.Where(d => d.Type.Name.Text is "Pmi" or "pmi")
            .SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? [])
            .Where(d => d.Type.Name.Text == "GeneralTolerance")
            .SelectMany(d => d.Body?.Statements.OfType<FieldSyntax>() ?? [])
            .Where(f => FirmamentSyntaxFields.SameField(f.Name.Text, "policy") || FirmamentSyntaxFields.SameField(f.Name.Text, "geometry"))
            .Select(f => FirmamentSyntaxValues.Reference(f.Value)).ToHashSet(StringComparer.Ordinal);
        var concepts = new FirmamentConcepts(text, this);
        foreach (var d in declarations)
        {
            if (d.Type.Name.Text != "Struct" || !d.Modifiers.Any(m => m.Name.Text == "Concept") ||
                d.Name == null || d.Body == null || d.Annotation is not ReferenceSyntax claim ||
                !policies.Contains(d.Name.Text) && !d.Body.Statements.OfType<FieldSyntax>().Any(f =>
                    f.Value is ReferenceSyntax r && catalog.Tables.ContainsKey(r.Name.Text))) continue;

            if (d.Modifiers.Count != 1 || d.Parameters.Count != 0 || d.Clauses.Count != 0 || d.Initializer != null)
            {
                errors.Add($"firmament-concept-table-member:{d.Name.Text}: Use Concept Struct Name: Contract with named fields.");
                continue;
            }
            var contract = concepts.Contracts.FirstOrDefault(c => c.Name == claim.Name.Text);
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            var tables = new Dictionary<string, TemplateStaticTableIr>(StringComparer.Ordinal);
            var members = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
            foreach (var statement in d.Body.Statements)
            {
                if (statement is not FieldSyntax f || fields.ContainsKey(f.Name.Text))
                {
                    errors.Add($"firmament-concept-table-member:{d.Name.Text}: Use unique named table or scalar fields.");
                    continue;
                }
                var key = f.Name.Text;
                if (f.Value is ReferenceSyntax reference && catalog.Tables.TryGetValue(reference.Name.Text, out var table))
                {
                    fields.Add(key, table.RowType + "[]");
                    tables.Add(key, table);
                }
                else
                {
                    var value = NominalExpression(f.Value);
                    fields.Add(key, value switch
                    {
                        LiteralSyntax { Kind: LiteralKind.Number } n when int.TryParse(n.Raw, out _) =>
                            contract?.Members.GetValueOrDefault(key)?.Type.Name == "Int" ? "Int" : "int",
                        _ when FirmamentSyntaxValues.TryMeasure(value, "mm", out _) => "Length",
                        _ => "unresolved"
                    });
                    members.Add(key, f.Value);
                }
            }
            if (!concepts.CheckMembers(claim.Name.Text, fields, d.Name.Text, d.Span, exact: true)) continue;
            if (catalog.Records.ContainsKey(d.Name.Text) || catalog.Tables.ContainsKey(d.Name.Text) ||
                !tableStructs.TryAdd(d.Name.Text, new(d.Name.Text, tables, members)))
                errors.Add($"{FirmamentV2Parser.DuplicateName}:Concept Struct:{d.Name.Text}");
            spans.Add(d.Span);
        }
        errors.AddRange(concepts.Diagnostics.Select(d => d.Code + ": " + d.Message));
        return spans;
    }
}
