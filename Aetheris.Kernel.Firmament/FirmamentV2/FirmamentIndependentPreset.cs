using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public static partial class FirmamentLanguageOutlineService
{
    // Copy only the path from the selected argument to its row. Keep the schema,
    // table, sibling references and any authored 'with' overrides shared as written.
    internal static (string, string?) IndependentPreset(string text, string document, string revision, FirmamentLanguageEditOperation op)
    {
        var outline = Outline(text, document, revision);
        var preset = outline.Nodes.FirstOrDefault(n => n.Id == op.Node)?.TemplateControls?.Presets
            .SingleOrDefault(p => p.Path == op.Field);
        if (preset is not { Editable: true }) throw Unsupported();
        var selector = FirmamentLanguageEditService.CheckOption(preset, op);
        if (preset.Options[preset.Row].Selector == selector) return (text, op.Node);

        var roots = new List<Entry>();
        Collect(FirmamentSyntaxParser.Parse(text, document).Document.Statements, null, roots);
        var entries = Flatten(roots).ToList();
        var names = entries.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        var instance = entries.Single(e => e.Id == op.Node);
        var path = preset.Path.Split('.');
        if (instance.Syntax.Initializer is not SpecializationSyntax call ||
            call.Arguments.FirstOrDefault(a => a.Name?.Text == path[0])?.Value is not ReferenceSyntax argument)
            throw Unsupported();

        var edits = new List<(FirmamentOutlineSpan Span, string Value)>();
        var visited = new HashSet<Entry>();
        edits.Add((Span(argument.Span), Copy(instance, argument, 1)));
        foreach (var (span, value) in edits.OrderByDescending(e => e.Span.Start))
            text = text.Remove(span.Start, span.Length).Insert(span.Start, value);

        var updated = Outline(text, document, revision).Nodes.FirstOrDefault(n => n.Id == op.Node)?.TemplateControls?.Presets
            .SingleOrDefault(p => p.Path == op.Field);
        if (updated is null || updated.Owner == preset.Owner || updated.SelectorText != selector || updated.Table != preset.Table)
            throw Unsupported();
        return (text, instance.Id);

        string Copy(Entry from, ReferenceSyntax reference, int depth)
        {
            var resolution = Lookup(from, roots, [reference.Name.Text], from, openUsing: true);
            if (resolution.Ambiguous || resolution.Entry is not { Kind: "Static" } entry || !visited.Add(entry))
                throw Unsupported();
            var declaration = entry.Syntax;
            var name = declaration.Name ?? throw Unsupported();
            var stem = name.Text + "For" + instance.Name;
            var fresh = stem;
            for (var i = 2; !names.Add(fresh); ++i) fresh = stem + i;

            var slot = preset.SelectorSpan;
            var value = selector;
            if (entry.Id != preset.Owner)
            {
                var init = declaration.Initializer;
                var body = (init as WithSyntax)?.Body ?? (init as ObjectSyntax)?.Body ?? declaration.Body;
                var field = depth < path.Length ? body?.Statements.OfType<FieldSyntax>()
                    .FirstOrDefault(f => f.Name.Text == path[depth]) : null;
                var next = field is null ? ((init as WithSyntax)?.Target ?? init) as ReferenceSyntax : field.Value as ReferenceSyntax;
                if (next is null) throw Unsupported();
                slot = Span(next.Span);
                value = Copy(entry, next, field is null ? depth : depth + 1);
            }

            var start = declaration.Span.Start;
            var end = start + declaration.Span.Length;
            if (end < text.Length && text[end] == ';') ++end;
            var line = text.LastIndexOf('\n', start) + 1;
            var indent = text[line..start];
            var separator = string.IsNullOrWhiteSpace(indent) ? (text.Contains("\r\n") ? "\r\n" : "\n") + indent : " ";
            var copy = text[start..end].Remove(slot.Start - start, slot.Length).Insert(slot.Start - start, value)
                .Remove(name.Span.Start - start, name.Span.Length).Insert(name.Span.Start - start, fresh);
            edits.Add((new(end, 0), separator + copy));
            return fresh;
        }

        static FirmamentLanguageEditException Unsupported() => new("edit-preset-independent",
            "To change only this instance, use a named template argument referencing a local Static with a literal table selection.");
    }
}
