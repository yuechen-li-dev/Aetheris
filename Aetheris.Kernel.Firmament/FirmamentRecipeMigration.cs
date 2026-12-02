using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament;

/// <summary>Mechanical migration for the record-based hole and slot Pattern spelling.</summary>
public static class FirmamentRecipeMigration
{
    public sealed record RewriteResult(string Source, int Patterns)
    {
        internal IReadOnlyList<FirmamentV2SourceSpan> CallSites { get; init; } = [];
    }

    public static RewriteResult Rewrite(string source)
    {
        var parsed = FirmamentSyntaxParser.Parse(source);
        if (!parsed.IsSuccess) return new(source, 0);
        var declarations = FirmamentSyntaxTraversal.Declarations(parsed.Document).ToArray();
        var references = FirmamentSyntaxTraversal.Expressions(parsed.Document).Select(expression => expression switch
        {
            CallSyntax { Target: ReferenceSyntax target } => (Name: (string?)target.Name.Text, expression.Span),
            SpecializationSyntax { Target: ReferenceSyntax target } => (Name: (string?)target.Name.Text, expression.Span),
            _ => (Name: (string?)null, expression.Span),
        }).Where(x => x.Name is not null).ToLookup(x => x.Name, x => x.Span, StringComparer.Ordinal);

        var patterns = declarations.Where(d => d.Type.Name.Text == "Pattern" && d.Body?.Statements.Count == 1
            && d.Clauses is [ClauseSyntax { Kind: ClauseKind.Over }]).Select(d =>
        {
            var statement = d.Body!.Statements[0];
            var mapping = statement as MappingSyntax;
            var expression = ((mapping?.Value ?? statement) as ExpressionStatementSyntax)?.Value;
            var name = expression switch
            {
                SpecializationSyntax { Target: ReferenceSyntax target, Arguments: [ArgumentSyntax { Name: null, Value: ReferenceSyntax { Name.Text: "Current" } }] } => target.Name.Text,
                CallSyntax { Target: ReferenceSyntax target, Arguments: [ArgumentSyntax { Name: null, Value: ReferenceSyntax { Name.Text: "Current" } }] } => target.Name.Text,
                _ => null,
            };
            return (Name: name, Expression: expression, Mapping: mapping);
        }).Where(p => p.Name is not null).ToLookup(p => p.Name, StringComparer.Ordinal);

        var callSites = new List<FirmamentV2SourceSpan>();
        var changes = new List<(FirmamentV2SourceSpan Span, string Text)>();
        foreach (var group in declarations.Where(d => d.Type.Name.Text == "Template" && d.Name is not null).GroupBy(d => d.Name!.Text, StringComparer.Ordinal))
        {
            if (group.ToArray() is not [var template]
                || template.Type.Arguments is not [ArgumentSyntax { Name: { } parameter, Value: ReferenceSyntax record, Default: null }]
                || template.Body?.Statements is not [DeclarationSyntax { Type.Name.Text: "Hole" or "Slot", Body: { } body } feature]
                || declarations.Any(d => d.Type.Name.Text == "Feature" && d.Name?.Text == group.Key))
                continue;
            var uses = patterns[group.Key].ToArray();
            if (uses.Length == 0 || references[group.Key].Any(span => !uses.Any(u => u.Expression!.Span == span))) continue;

            var kind = Text(feature.Type.Span);
            var header = $"Feature {group.Key}({parameter.Text}: {record.Name.Text}) -> {kind}";
            changes.Add((template.Span, header + " {" + BeforeFeature(template.Body!, feature) + "return " + kind + " {" + Text(body.ContentSpan) + "}"
                + AfterFeature(template.Body!, feature) + "}"));
            foreach (var use in uses)
            {
                var binder = use.Mapping?.Key.Text ?? "row";
                changes.Add((use.Expression!.Span, (use.Mapping is null ? binder + " => " : string.Empty)
                    + $"{group.Key}({parameter.Text}: {binder})"));
            }
            callSites.AddRange(uses.Select(use => use.Expression!.Span));
        }

        foreach (var (span, text) in changes.OrderByDescending(c => c.Span.Start))
            source = source.Remove(span.Start, span.Length).Insert(span.Start, text);
        return new(source, callSites.Count) { CallSites = callSites };

        string Text(FirmamentV2SourceSpan span) => source.Substring(span.Start, span.Length);
        string BeforeFeature(BlockSyntax block, DeclarationSyntax feature) => source[block.ContentSpan.Start..feature.Span.Start];
        string AfterFeature(BlockSyntax block, DeclarationSyntax feature) => source[(feature.Span.Start + feature.Span.Length)..(block.ContentSpan.Start + block.ContentSpan.Length)];
    }
}
