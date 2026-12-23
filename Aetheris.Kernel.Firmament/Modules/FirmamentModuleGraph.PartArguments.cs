using System.Globalization;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Modules;

/// <summary>
/// Parts as arguments: <c>Template&lt;type H satisfies BearingHousing&gt; Subassembly DriveUnit</c>. Any part that has the
/// members the Concept names fits, whichever tool built it and whatever else it has. The members are measured on the
/// part's own body, and the unit may read sizes from them: <c>H.Bore.Diameter</c>.
/// </summary>
internal sealed partial class FirmamentModuleGraph
{
    // Where each part argument was written, by its expression after the part's name became an identity.
    private readonly Dictionary<string, SemanticSourceSpan> argumentOrigins = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MaterializedAssemblyDefinition?> measuredParts = new(StringComparer.Ordinal);

    private static IEnumerable<TypeParameterSyntax> TypeParameters(DeclarationSyntax? declaration) =>
        declaration?.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments).Select(a => a.Value).OfType<TypeParameterSyntax>() ?? [];

    /// <summary>Replaces the name of each part that a unit is given by what it means where it is written.</summary>
    private void BindPartArguments(Module module, Scope scope, IReadOnlyList<StatementSyntax> statements, ExpressionSyntax use, DeclarationSyntax? unit)
    {
        var expected = TypeParameters(unit).Select(p => p.Name.Text).ToHashSet(StringComparer.Ordinal);
        if (expected.Count == 0 || use is not SpecializationSyntax application) return;
        foreach (var argument in application.Arguments.Where(a => a.Name is not null && expected.Contains(a.Name.Text)))
        {
            var origin = At(module, argument.Value.Span);
            var target = argument.Value is SpecializationSyntax s ? s.Target : argument.Value;
            if (target is ReferenceSyntax { Name.Text: var name })
            {
                if (scope.IsTemplateParameter(name)) continue; // passed on; it is known once this unit is expanded
                if (scope.ResolveFamily(name) is { } family)
                {
                    if (UsesTemplateParameter(argument.Value, scope)) Name(Defer(family, origin));
                    else if (Specialize(module, family, argument.Value, origin) is { } member)
                    { module.Edits.Add(new(argument.Value.Span, member.Identity)); argumentOrigins.TryAdd(member.Identity, origin); }
                    continue;
                }
                if (scope.ResolveDirect(name) is { Kind: "Part" } direct) { Name(direct.Identity); continue; }
                if (module.Syntax.Statements.Concat(statements).OfType<DeclarationSyntax>().Any(d => d.Name?.Text == name && d.Type.Name.Text is "Struct" or "Model" or "Part"
                    && !d.Occurrence && d.Name?.Text == name && d.Modifiers.All(m => m.Name.Text == "Template")))
                { Name(LocalPart(module, name).Identity); continue; }
            }
            else if (target is MemberSyntax { Target: ReferenceSyntax owner } member && scope.Resolve(owner.Name.Text)?.GetValueOrDefault(member.Member.Text) is { Kind: "Part" } imported)
            { Name(imported.Identity); continue; }
            // A declaration that was refused has said why.
            if (Diagnostics.Count > 0 && target is ReferenceSyntax refused && statements.Concat(module.Syntax.Statements).OfType<DeclarationSyntax>()
                .Any(d => FirmamentPartDeclaration.IsDeclaration(d) && d.Name!.Text == refused.Name.Text)) continue;
            Error("firmament-part-argument-unresolved", $"{argument.Name!.Text} needs a part, and '{FirmamentSyntaxWriter.Expression(target)}' is not one that is visible here.", origin);

            void Name(string identity)
            {
                module.Edits.Add(new(target.Span, identity));
                var named = new ReferenceSyntax(new(identity, target.Span), target.Span);
                argumentOrigins.TryAdd(FirmamentSyntaxWriter.Expression(argument.Value is SpecializationSyntax application ? application with { Target = named } : named), origin);
            }
        }
    }

    /// <summary>Puts the given parts and the sizes read from them into the unit's text. What is left has only values to bind.</summary>
    private string? BindTypeParameters(Reference unit, string text, SpecializationSyntax application, List<AssemblyDiagnostic> diagnostics)
    {
        var document = FirmamentSyntaxParser.Parse(text).Document;
        var declaration = document.Statements.OfType<DeclarationSyntax>().Single(d => d.Name?.Text == unit.Definition && d.Type.Name.Text == "Subassembly");
        var edits = new List<Edit>();
        var given = new Dictionary<string, (string Identity, IReadOnlyDictionary<string, FirmamentPartDeclaration.PartMember> Members, StatedLayout? Layout)>(StringComparer.Ordinal);
        foreach (var parameter in TypeParameters(declaration))
        {
            var arguments = application.Arguments.Where(a => a.Name?.Text == parameter.Name.Text).ToArray();
            void Refuse(string code, string message, SemanticSourceSpan? at = null) => diagnostics.Add(new(code, message) { SourceSpan = at ?? unit.Origin });
            if (arguments is not [var argument])
            { Refuse("firmament-part-argument-missing", $"{unit.Definition} needs one part for {parameter.Name.Text}, such as {parameter.Name.Text}: Housing."); continue; }
            var identity = Definition(FirmamentSyntaxWriter.Expression(argument.Value));
            var origin = argumentOrigins.GetValueOrDefault(FirmamentSyntaxWriter.Expression(argument.Value)) ?? argumentOrigins.GetValueOrDefault(identity);
            if (parameter.Constraint is not ReferenceSyntax { Name.Text: var conceptName })
            { Refuse("firmament-part-argument-contract-missing", $"{parameter.Name.Text} needs a contract: type {parameter.Name.Text} satisfies BearingHousing."); continue; }
            var layout = LayoutNamed(unit.Module!, conceptName);
            var claimed = layout is null ? conceptName : layout.Annotation is ReferenceSyntax r ? r.Name.Text : "";
            if (RequiredMembers(unit.Module!, claimed, out var why) is not { } required)
            { Refuse("firmament-part-argument-contract-missing", why ?? $"Concept '{claimed}' is not declared beside {unit.Definition}."); continue; }
            if (!TryReference(identity, out var part) || part.Kind != "Part")
            { Refuse("firmament-part-argument-unresolved", $"{parameter.Name.Text} needs a part.", origin); continue; }
            if (Diagnostics.Count > 0) return null; // the part itself is refused, and says why

            if (!measuredParts.TryGetValue(identity, out var built))
                measuredParts[identity] = built = AssemblyDefinitionMaterializer.MaterializeModule(this, part, identity, diagnostics);
            if (built is null) continue;
            var members = FirmamentPartDeclaration.Members(built.Body, built.Semantics);
            var missing = FirmamentPartDeclaration.Unsatisfied(required, members);
            if (missing.Count > 0)
                Refuse("firmament-part-argument-unsatisfied", $"{NameOf(identity)} does not satisfy {conceptName}: {string.Join("; ", missing)}.", origin);
            void Report(string code, string message, SemanticSourceSpan? at) => Refuse(code, message, at ?? origin);
            var before = diagnostics.Count;
            var stated = LayoutOf(identity, Report);
            if (layout is not null && missing.Count == 0 && diagnostics.Count == before)
            {
                if (stated?.Name != conceptName)
                    Refuse("firmament-part-argument-layout-missing", $"{NameOf(identity)} does not say that it is laid out as {conceptName}. State it where the part is declared: {part.Definition.Split('<')[0]}: {conceptName}{(layout.Modifiers.Any(m => m.Name.Text == "Template") ? "<…>" : "")}.", origin);
                else if (ReadLayout(unit.Module!, layout, stated.Values, required, Report) is { } expected && expected.Key != stated.Key)
                    Refuse("firmament-part-argument-layout-differs", $"{NameOf(identity)} states another {conceptName} than the one beside {unit.Definition}.", origin);
            }
            if (diagnostics.Count == before) CheckLayout(identity, built.Body, built.Semantics, diagnostics, origin);
            given[parameter.Name.Text] = (identity, members, layout is null ? null : stated);
        }
        if (diagnostics.Count > 0) return null;

        var modifier = declaration.Modifiers.Single(m => m.Name.Text == "Template");
        var kept = modifier.Arguments.Where(a => a.Value is not TypeParameterSyntax).Select(a => text.Substring(a.Span.Start, a.Span.Length));
        edits.Add(new(modifier.Span, $"Template<{string.Join(", ", kept)}>"));
        foreach (var expression in Outermost(document with { Statements = declaration.Body!.Statements }, given.ContainsKey))
        {
            if (expression is ReferenceSyntax whole) { edits.Add(new(expression.Span, given[whole.Name.Text].Identity)); continue; }
            var path = FirmamentSyntaxWriter.Expression(expression).Split('.');
            var (identity, members, layout) = given[path[0]];
            if (path is [_, var member, "Diameter"] && members.TryGetValue(member, out var measured) && measured.Diameter is { } diameter)
                edits.Add(new(expression.Span, double.Round(diameter, 9).ToString("0.#########", CultureInfo.InvariantCulture) + "mm"));
            else if (path is [_, var parameter] && layout?.Values.TryGetValue(parameter, out var value) == true)
                edits.Add(new(expression.Span, value.Number.ToString("0.#########", CultureInfo.InvariantCulture) + value.Unit));
            else
                diagnostics.Add(new("firmament-part-argument-member-unknown", $"'{string.Join(".", path)}' is not a size of {NameOf(identity)}. A unit can read the Diameter of a Cylinder member{(layout is null || layout.Values.Count == 0 ? "" : $" and {string.Join(", ", layout.Values.Keys)} of {layout.Name}")}.") { SourceSpan = unit.Origin });
        }
        return diagnostics.Count > 0 ? null : Apply(text, edits);
    }

    private static string Apply(string text, IEnumerable<Edit> edits)
    {
        foreach (var edit in edits.OrderByDescending(e => e.Span.Start)) text = text.Remove(edit.Span.Start, edit.Span.Length).Insert(edit.Span.Start, edit.Text);
        return text;
    }

    // H, or the whole of H.Bore.Diameter, wherever the unit's body uses the parameter.
    private static IEnumerable<ExpressionSyntax> Outermost(DocumentSyntax document, Func<string, bool> isParameter)
    {
        static ExpressionSyntax Root(ExpressionSyntax e) => e is MemberSyntax m ? Root(m.Target) : e;
        var uses = FirmamentSyntaxTraversal.Expressions(document).Where(e => e is ReferenceSyntax or MemberSyntax && Root(e) is ReferenceSyntax r && isParameter(r.Name.Text)).ToArray();
        return uses.Where(e => !uses.Any(o => !ReferenceEquals(o, e) && o.Span.Start <= e.Span.Start && o.Span.Start + o.Span.Length >= e.Span.Start + e.Span.Length && o.Span.Length > e.Span.Length))
            .DistinctBy(e => e.Span.Start);
    }
}
