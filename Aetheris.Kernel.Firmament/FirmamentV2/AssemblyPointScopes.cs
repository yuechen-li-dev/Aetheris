using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>
/// Whose point layouts are whose, in a document with parts and Assemblies. The Patterns and Points of a part belong to the part and are left
/// for its own build. A layout from a Template is written out where an Assembly names it, and layouts of one name in two Assemblies
/// are kept apart.
/// </summary>
internal static class AssemblyPointScopes
{
    internal sealed record Scoped(string Source, IReadOnlyList<(string Mark, string Text)> Kept)
    {
        internal string Restore(string source) => Kept.Aggregate(source, (text, kept) => text.Replace(kept.Mark, kept.Text, StringComparison.Ordinal));
    }

    internal static Scoped Of(string source, List<string> diagnostics)
    {
        var document = FirmamentSyntaxParser.Parse(source).Document;
        source = Apply(source, Layouts(source, document, diagnostics)); document = FirmamentSyntaxParser.Parse(source).Document;
        source = Apply(source, Renames(document));

        var kept = new List<(string, string)>(); var marks = new List<(FirmamentV2SourceSpan, string)>();
        document = FirmamentSyntaxParser.Parse(source).Document;
        foreach (var part in document.Statements.OfType<DeclarationSyntax>().Where(d => d is { Type.Name.Text: "Struct", Body: not null, Name: not null }))
        {
            var generic = part.Modifiers.Any(m => m.Name.Text == "Template"); var concept = part.Modifiers.Any(m => m.Name.Text == "Concept");
            // A Concept Struct of the document without parameters is for both.
            if (concept && !generic || !Inside(part).Any(d => d.Type.Name.Text == "Points" || d.Type.Name.Text == "Pattern" && d.Clauses.Any(c => c.Kind == ClauseKind.Over))) continue;
            // What it takes from the document comes with it, since the layout itself is written out below for the Assembly.
            var text = source.Substring(part.Span.Start, part.Span.Length); var names = FirmamentSyntaxParser.Parse(text).Document.Tokens.Select(t => t.Text).ToHashSet(StringComparer.Ordinal);
            var taken = document.Statements.OfType<DeclarationSyntax>().Where(d => IsLayout(d) && names.Contains(d.Name!.Text) && !Inside(part).Any(own => own.Name?.Text == d.Name.Text)).Select(d => source.Substring(d.Span.Start, d.Span.Length)).ToArray();
            if (taken.Length > 0) text = text.Insert(part.Body!.ContentSpan.Start - part.Span.Start, string.Join(" ", taken));
            var mark = $"Struct __PartOfItsOwn{kept.Count} {{ }}";
            kept.Add((mark, text)); marks.Add((part.Span, mark));
        }
        return new(Apply(source, marks), kept);
    }

    private static IEnumerable<DeclarationSyntax> Inside(DeclarationSyntax owner) => FirmamentSyntaxTraversal.Declarations(new DocumentSyntax("inside", owner.Body!.Statements, [], owner.Span));
    private static string Apart(string owner, string name) => $"__{owner}_{name}";
    /// <summary>The name that a layout was written with.</summary>
    internal static string Authored(string name, string? owner) => owner is not null && name.StartsWith(Apart(owner, ""), StringComparison.Ordinal) ? name[Apart(owner, "").Length..] : name;
    private static bool IsLayout(DeclarationSyntax d) => d is { Type.Name.Text: "Struct", Body: not null, Name: not null } && d.Modifiers.All(m => m.Name.Text == "Concept") && d.Modifiers.Count > 0 && Inside(d).Any(p => p.Type.Name.Text == "Points");
    private static bool IsAssembly(StatementSyntax s) => s is DeclarationSyntax { Type.Name.Text: "Assembly" or "Subassembly", Body: not null, Occurrence: false };
    private static string Apply(string source, IEnumerable<(FirmamentV2SourceSpan Span, string Text)> changes)
    {
        foreach (var (span, text) in changes.OrderByDescending(c => c.Span.Start)) source = source.Remove(span.Start, span.Length).Insert(span.Start, text);
        return source;
    }

    // Concept Struct Ring = BoltCircle<across: 68mm, count: 4>; in an Assembly.
    private static List<(FirmamentV2SourceSpan, string)> Layouts(string source, DocumentSyntax document, List<string> diagnostics)
    {
        var families = document.Statements.OfType<DeclarationSyntax>().Where(d => d is { Type.Name.Text: "Struct", Body: not null, Name: not null }
            && d.Modifiers.Any(m => m.Name.Text == "Template") && d.Modifiers.Any(m => m.Name.Text == "Concept")).ToDictionary(d => d.Name!.Text, StringComparer.Ordinal);
        var changes = new List<(FirmamentV2SourceSpan, string)>();
        if (families.Count == 0) return changes;
        string Text(FirmamentV2SourceSpan span) => source.Substring(span.Start, span.Length);
        var data = string.Join("\n", FirmamentSyntaxTraversal.Declarations(document).Where(d => d.Type.Name.Text is "Record" or "Static" or "Enum" || d.Modifiers.Any(m => m.Name.Text == "Static")).Select(d => Text(d.Span)));
        foreach (var use in document.Statements.Where(IsAssembly).Cast<DeclarationSyntax>().SelectMany(Inside))
        {
            if (use is not { Type.Name.Text: "Struct", Name: { } name, Initializer: SpecializationSyntax { Target: ReferenceSyntax family } } || !families.TryGetValue(family.Name.Text, out var definition)) continue;
            var written = FirmamentV2TemplateExpansion.Expand(data + "\n" + Text(definition.Span) + "\n" + Text(use.Span), diagnostics)?.Source;
            if (written is null) return changes;
            var result = FirmamentSyntaxParser.Parse(written).Document.Statements.OfType<DeclarationSyntax>().Single(d => d.Type.Name.Text == "Struct" && d.Name?.Text == name.Text);
            changes.Add((use.Span, written.Substring(result.Span.Start, result.Span.Length)));
        }
        return changes;
    }

    private static List<(FirmamentV2SourceSpan, string)> Renames(DocumentSyntax document)
    {
        var layouts = document.Statements.Where(IsAssembly).Cast<DeclarationSyntax>().SelectMany(owner => owner.Body!.Statements.OfType<DeclarationSyntax>()
            .Where(d => d is { Type.Name.Text: "Struct", Body: not null, Name: not null } && Inside(d).Any(p => p.Type.Name.Text == "Points")).Select(d => (Owner: owner, d.Name!.Text))).ToArray();
        var changes = new List<(FirmamentV2SourceSpan, string)>(); var tokens = document.Tokens.Where(t => t.Kind is not (SyntaxTokenKind.Whitespace or SyntaxTokenKind.Comment)).ToArray();
        foreach (var (owner, name) in layouts.GroupBy(l => l.Text).Where(g => g.Count() > 1).SelectMany(g => g.Skip(1)))
            for (var i = 1; i < tokens.Length; i++)
                if (tokens[i].Text == name && tokens[i - 1].Text != "." && tokens[i].Span.Start > owner.Span.Start && tokens[i].Span.Start < owner.Span.Start + owner.Span.Length)
                    changes.Add((tokens[i].Span, Apart(owner.Name!.Text, name)));
        return changes;
    }
}
