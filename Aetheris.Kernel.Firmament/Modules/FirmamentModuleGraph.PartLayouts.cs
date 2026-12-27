using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Modules;

internal sealed partial class FirmamentModuleGraph
{
    /// <summary>A layout with the values a part states for it. Two layouts are the same when they put the same members in the same places.</summary>
    internal sealed record StatedLayout(string Name, string Key, string Shown,
        IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> Values, IReadOnlyList<FirmamentPartLayout.Item> Items);

    // Text that names a layout as what a part is. Only such a document needs the graph for it.
    private static bool StatesLayout(string source) => source.Contains("Concept", StringComparison.Ordinal)
        && Regex.Matches(source, @"(?<!\bConcept\s{1,8})\b(?:Struct|Model|Part)\s+\w+\s*:\s*(?<n>[A-Za-z_]\w*)", RegexOptions.CultureInvariant)
            .Any(m => Regex.IsMatch(source, @"\bConcept\s+Struct\s+" + m.Groups["n"].Value + @"\b", RegexOptions.CultureInvariant));

    private static string? Claimed(DeclarationSyntax d) => d.Annotation switch
    { ReferenceSyntax r => r.Name.Text, SpecializationSyntax { Target: ReferenceSyntax r } => r.Name.Text, _ => null };
    private static bool IsAuthoredPart(DeclarationSyntax d) => d.Type.Name.Text is "Struct" or "Model" or "Part" && !d.Occurrence && d.Body is not null && !d.Modifiers.Any(m => m.Name.Text == "Concept");
    private static DeclarationSyntax? LayoutNamed(Module module, string? name) => name is null ? null : module.Syntax.Statements.OfType<DeclarationSyntax>()
        .FirstOrDefault(d => d.Type.Name.Text == "Struct" && d.Modifiers.Any(m => m.Name.Text == "Concept") && d.Name?.Text == name && d.Body is not null);
    private static bool IsLayout(Module module, DeclarationSyntax d) => ReferenceEquals(LayoutNamed(module, d.Name?.Text), d)
        && module.Syntax.Statements.OfType<DeclarationSyntax>().Any(p => (IsAuthoredPart(p) || FirmamentPartDeclaration.IsDeclaration(p)) && Claimed(p) == d.Name!.Text
            || TypeParameters(p).Any(t => t.Constraint is ReferenceSyntax c && c.Name.Text == d.Name!.Text));
    /// <summary>Authored parts of the root document whose stated layout only an assembly can check.</summary>
    internal IReadOnlyList<string> PartsStatingLayouts => Root.Syntax.Statements.OfType<DeclarationSyntax>()
        .Where(d => IsAuthoredPart(d) && LayoutNamed(Root, Claimed(d)) is not null).Select(d => d.Name!.Text).ToArray();

    // The graph owns layouts and what is said about them. Other readers see neither.
    private void TakeLayouts(Module module)
    {
        foreach (var d in module.Syntax.Statements.OfType<DeclarationSyntax>())
            if (IsLayout(module, d)) module.Edits.Add(new(d.Span, Blank(module.Text, d.Span)));
            else if (IsAuthoredPart(d) && LayoutNamed(module, Claimed(d)) is not null)
            {
                var start = d.Name!.Span.Start + d.Name.Span.Length;
                var claim = new FirmamentV2SourceSpan(start, d.Annotation!.Span.Start + d.Annotation.Span.Length - start);
                module.Edits.Add(new(claim, Blank(module.Text, claim)));
            }
    }

    private readonly Dictionary<Module, FirmamentConcepts> concepts = new(ReferenceEqualityComparer.Instance);
    /// <summary>The members a Concept asks for, with those of the Concepts it is composed from.</summary>
    private IReadOnlyDictionary<string, string>? RequiredMembers(Module module, string concept, out string? why)
    {
        if (!concepts.TryGetValue(module, out var known)) concepts[module] = known = new(module.Text);
        // A Concept that is there but cannot be composed says so itself.
        why = known.HasContract(concept) ? known.Diagnostics.FirstOrDefault()?.Message : null;
        return known.Contracts.SingleOrDefault(c => c.Name == concept)?.Members.ToDictionary(m => m.Key, m => m.Value.Type.ToString(), StringComparer.Ordinal);
    }

    private StatedLayout? StateLayout(Module module, DeclarationSyntax part, IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> known, SemanticSourceSpan? origin,
        Action<string, string, SemanticSourceSpan?> report)
    {
        if (LayoutNamed(module, Claimed(part)) is not { } layout) return null;
        var name = layout.Name!.Text;
        var at = origin ?? At(module, part.Annotation!.Span);
        if (layout.Annotation is not ReferenceSyntax { Name.Text: var concept } || RequiredMembers(module, concept, out _) is not { } members)
        { report("firmament-layout-invalid", $"{name}: a part layout names the Concept whose members it places: Concept Struct {name}: BearingHousing.", At(module, layout.Name.Span)); return null; }
        if (ValueParameters(layout, out _) is not { } parameters)
        { report("firmament-layout-invalid", $"{name}: a layout's parameters are Length, Angle, Int or Float.", At(module, layout.Name.Span)); return null; }
        var environment = new Dictionary<string, FirmamentNumericEvaluation.Value>(Constants(module), StringComparer.Ordinal);
        foreach (var (key, value) in known) environment[key] = value;
        if (BindValues(name, parameters, part.Annotation!, environment, Constants(module), out var refusal) is not { } values)
        { report("firmament-layout-argument", $"{part.Name!.Text}: {refusal}", at); return null; }
        return ReadLayout(module, layout, values, members, report);
    }

    private StatedLayout? ReadLayout(Module module, DeclarationSyntax layout, IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> values,
        IReadOnlyDictionary<string, string> members, Action<string, string, SemanticSourceSpan?> report)
    {
        var name = layout.Name!.Text;
        var visible = Constants(module);
        foreach (var (key, value) in values) visible[key] = value;
        var items = FirmamentPartLayout.Read(layout, members, visible, (message, span) => report("firmament-layout-invalid", message, At(module, span)));
        return items is null ? null : new(name, FirmamentPartLayout.Key(items),
            values.Count == 0 ? name : $"{name}<{string.Join(", ", values.Select(v => $"{v.Key}: {FirmamentPartDeclaration.Show(v.Value)}"))}>", values, items);
    }
    private static string Mismatch(string part, StatedLayout layout, IReadOnlyList<string> differences) =>
        $"{part} is not the {layout.Shown} it says it is: {string.Join("; ", differences)}.";

    /// <summary>The layout a part states, or null when it states none.</summary>
    private StatedLayout? LayoutOf(string identity, Action<string, string, SemanticSourceSpan?> report)
    {
        var known = references.TryGetValue(Base(identity), out var reference);
        if (known && reference!.Layout is { } stated) return stated;
        if (known && (reference!.Module is null || reference.Kind != "Part")) return null;
        var module = known ? reference!.Module! : Root;
        var name = known ? reference!.Definition : Base(identity);
        var part = module.Syntax.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => IsAuthoredPart(d) && d.Name?.Text == name);
        if (part is null || LayoutNamed(module, Claimed(part)) is null) return null;
        // What the layout is given may use the part's own numbers. Its other parameters are no business of the layout.
        var values = new Dictionary<string, FirmamentNumericEvaluation.Value>(StringComparer.Ordinal);
        var given = identity.Contains('<') && FirmamentSyntaxParser.ParseExpression(identity).Expression is SpecializationSyntax use ? use.Arguments : [];
        foreach (var parameter in part.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments).Where(a => a.Name is not null))
        {
            var environment = Constants(module);
            foreach (var (key, earlier) in values) environment[key] = earlier;
            if (FirmamentNumericEvaluation.TryEvaluate(given.FirstOrDefault(a => a.Name?.Text == parameter.Name!.Text)?.Value ?? parameter.Default, out var value, environment))
                values[parameter.Name!.Text] = value with { Number = double.Round(value.Number, 9) + 0d };
        }
        return StateLayout(module, part, values, null, report);
    }

    /// <summary>Checks a built part against the layout it states. True when it states none.</summary>
    internal bool CheckLayout(string identity, BrepBody body, IReadOnlyList<SemanticValue> published, List<AssemblyDiagnostic> diagnostics, SemanticSourceSpan? origin = null)
    {
        var before = diagnostics.Count;
        void Report(string code, string message, SemanticSourceSpan? at) => diagnostics.Add(new(code, message) { SourceSpan = at });
        var layout = LayoutOf(identity, Report);
        if (diagnostics.Count > before) return false;
        // A declared part was checked when it was bound.
        if (layout is null || references.TryGetValue(Base(identity), out var declared) && declared.Layout is not null) return true;
        var differences = FirmamentPartLayout.Differences(layout.Items, body, published);
        if (differences.Count > 0) Report("firmament-layout-mismatch", Mismatch(NameOf(identity), layout, differences), origin);
        return differences.Count == 0;
    }
}
