using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Drawing;

/// <summary>Presentation intent. A bundle owns named requirements, never copies their values.</summary>
public sealed record DrawingPmiBundle(string Name, string? View, IReadOnlyList<string> Records)
{
    internal const string Invalid = "firmament-v2-pmi-bundle-invalid";

    internal static IReadOnlyList<DrawingPmiBundle> Read(string source, IReadOnlySet<string> names,
        IReadOnlyList<DrawingLabelDirectives.Directive> labels, List<string> diagnostics)
    {
        if (!source.Contains("Bundle", StringComparison.Ordinal)) return [];
        var bundles = new List<DrawingPmiBundle>();
        var claimed = new Dictionary<string, string>(StringComparer.Ordinal);
        var document = FirmamentSyntaxParser.Parse(source).Document;
        var declarations = FirmamentSyntaxTraversal.Declarations(document)
            .Where(d => d.Type.Name.Text is "Pmi" or "pmi" && d.Name is null)
            .SelectMany(d => (d.Body?.Statements ?? []).OfType<DeclarationSyntax>())
            .Where(d => d.Type.Name.Text == "Bundle");
        foreach (var declaration in declarations)
        {
            var name = declaration.Name?.Text ?? "";
            void Error(string message) => diagnostics.Add($"{Invalid}:{name}: {message}");
            if (name.Length == 0 || bundles.Any(b => b.Name == name)) Error("Give each Bundle a unique name.");
            var fields = new Dictionary<string, string>();
            foreach (var statement in declaration.Body?.Statements ?? [])
            {
                if (statement is not FieldSyntax f || f.Name.Text is not ("view" or "records")
                    || !fields.TryAdd(f.Name.Text, source.Substring(f.Value.Span.Start, f.Value.Span.Length).Trim().TrimEnd(';').Trim()))
                    Error("Use records and an optional view once each.");
            }
            var view = fields.GetValueOrDefault("view");
            if (view is not null && !DrawingLabelDirectives.Views.ContainsKey(view))
                Error("Choose Top, Front or Right, or omit view for automatic placement.");
            var target = view is null ? null : DrawingLabelDirectives.Views.GetValueOrDefault(view);
            var list = fields.GetValueOrDefault("records") ?? "";
            if (list.Length < 3 || list[0] != '[' || list[^1] != ']')
            {
                Error("List one or more PMI names in records, for example [A, BoreSize].");
                continue;
            }
            var records = list[1..^1].Split(',', StringSplitOptions.TrimEntries);
            foreach (var record in records)
            {
                if (!names.Contains(record)) Error($"'{record}' is not a named PMI record of this part.");
                if (!claimed.TryAdd(record, name)) Error($"'{record}' already belongs to {claimed[record]}. Move it instead of copying it.");
                if (target is not null && labels.Any(l => l.Record == record && l.View is { } v && DrawingLabelDirectives.Views.GetValueOrDefault(v) != target))
                    Error($"The Label for '{record}' selects another view. Match its view or remove the Label view.");
            }
            bundles.Add(new(name, target, records));
        }
        return bundles;
    }

    internal static Dictionary<int, DrawingPmiBundle> Resolve(IReadOnlyList<DrawingPmiBundle>? bundles,
        IReadOnlyList<Step242SemanticPmiInspectionItem> items)
    {
        var result = new Dictionary<int, DrawingPmiBundle>();
        foreach (var bundle in bundles ?? [])
        foreach (var record in bundle.Records)
        {
            var matches = items.Where(i => (i.AuthoredName ?? i.Name) == record).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException($"drawing-bundle-unresolved: {bundle.Name} needs one exported record named '{record}', found {matches.Length}.");
            // HoleCallout expands into related AP242 size/depth records. Keep the whole callout together.
            foreach (var item in items.Where(i => i.EntityId == matches[0].EntityId ||
                         (i.AuthoredName ?? i.Name).StartsWith(record + ".Counterbore", StringComparison.Ordinal) ||
                         (i.AuthoredName ?? i.Name).StartsWith(record + ".Countersink", StringComparison.Ordinal)))
                if (!result.TryAdd(item.EntityId, bundle))
                    throw new InvalidOperationException($"drawing-bundle-ambiguous: '{record}' is assigned more than once.");
        }
        return result;
    }
}
