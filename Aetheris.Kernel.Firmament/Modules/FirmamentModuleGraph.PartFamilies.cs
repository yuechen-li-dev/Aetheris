using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Modules;

/// <summary>One member of a declared family that another tool has to build: where, and with which parameter values.
/// Lengths are in mm and angles in degrees. Paths are relative to the document that asks.</summary>
public sealed record DeclaredPartVariant(string Family, string Name, string Source, string StepFile,
    IReadOnlyDictionary<string, double> Parameters, IReadOnlyList<string> Faces);

/// <summary>What a project needs from other CAD tools before it can compile.</summary>
public static class DeclaredPartFamilies
{
    /// <summary>The variants that are missing or older than their source, and everything the project's declarations report.</summary>
    public static (IReadOnlyList<DeclaredPartVariant> Requested, IReadOnlyList<AssemblyDiagnostic> Diagnostics) Inspect(string path)
    {
        var full = Path.GetFullPath(path);
        return Inspect(FirmamentModuleGraph.Load(File.ReadAllText(full), full, validateLock: false));
    }
    public static (IReadOnlyList<DeclaredPartVariant> Requested, IReadOnlyList<AssemblyDiagnostic> Diagnostics) Inspect(FirmamentProjectSnapshot project) =>
        Inspect(FirmamentModuleGraph.Load(project.Documents[project.RootDocument], project.RootDocument, project, validateLock: false));
    // Parts inside a Template are known once it is expanded, which needs the parts outside it first.
    private static (IReadOnlyList<DeclaredPartVariant>, IReadOnlyList<AssemblyDiagnostic>) Inspect(FirmamentModuleGraph graph)
    {
        IReadOnlyList<AssemblyDiagnostic> diagnostics = graph.Diagnostics.Count > 0 || !graph.HasDeferredParts ? graph.Diagnostics.ToArray() : AssemblyM0Parser.ParseGraph(graph).Diagnostics;
        // A unit that places itself asks for parts without end. None of them is worth building.
        return (diagnostics.Any(d => d.Code == FirmamentModuleGraph.Recursion) ? [] : graph.RequestedVariants.DistinctBy(v => v.StepFile).ToArray(), diagnostics);
    }
}

internal sealed partial class FirmamentModuleGraph
{
    internal const string VariantFolder = ".variants/";
    internal List<DeclaredPartVariant> RequestedVariants { get; } = [];
    private static readonly Dictionary<string, FirmamentNumericEvaluation.Value> NoValues = [];
    private sealed record FamilyParameter(string Name, string Type, ExpressionSyntax? Default);
    private sealed record PartFamily(Module Module, DeclarationSyntax Declaration, IReadOnlyList<StatementSyntax> Statements, IReadOnlyList<FamilyParameter> Parameters)
    {
        internal Dictionary<string, Reference?> Members { get; } = new(StringComparer.Ordinal);
    }

    private void DeclareFamily(Module module, DeclarationSyntax declaration, IReadOnlyList<StatementSyntax> statements, Scope scope)
    {
        var origin = At(module, declaration.Name!.Span);
        module.Edits.Add(new(declaration.Span, Blank(module.Text, declaration.Span)));
        if (ValueParameters(declaration, out var bad) is not { } parameters)
        { Error("firmament-declare-template-invalid", $"A parameter of {declaration.Name.Text} needs its own name and the type Length, Angle, Int or Float.", At(module, bad!.Span)); return; }
        if (!scope.Families.TryAdd(declaration.Name.Text, new(module, declaration, statements, parameters)))
            Error("firmament-inventory-duplicate-name", $"'{declaration.Name.Text}' is declared twice.", origin);
    }

    private static IReadOnlyList<FamilyParameter>? ValueParameters(DeclarationSyntax declaration, out ArgumentSyntax? bad)
    {
        var parameters = new List<FamilyParameter>();
        foreach (var parameter in declaration.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments))
        {
            bad = parameter;
            if (parameter.Name is null || parameter.Value is not ReferenceSyntax { Name.Text: "Length" or "Angle" or "Int" or "Float" } type || parameters.Any(p => p.Name == parameter.Name.Text)) return null;
            parameters.Add(new(parameter.Name.Text, type.Name.Text, parameter.Default));
        }
        bad = null;
        return parameters;
    }

    private static bool IsTemplateUnit(DeclarationSyntax d) => d.Type.Name.Text == "Subassembly" && d.Modifiers.Any(m => m.Name.Text == "Template");
    private Reference? LocalTemplate(Module module, string name)
    {
        if (module.Syntax.Statements.OfType<DeclarationSyntax>().Where(d => IsTemplateUnit(d) && d.Name?.Text == name).ToArray() is not [var unit]) return null;
        var identity = "__Module_" + Hash(IdentityPath(module.Path) + "\0local-unit\0" + name)[..20];
        var reference = new Reference(identity, "Subassembly", module.Path, module, unit, name, At(module, unit.Name!.Span));
        return references.TryAdd(identity, reference) ? reference : references[identity];
    }

    // Inside a Template the arguments are not known until the Template is used. The occurrence then keeps its argument
    // list and names the family, and the member is bound when the expanded text asks for it.
    private readonly Dictionary<string, (PartFamily Family, SemanticSourceSpan Origin)> deferred = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Reference?> members = new(StringComparer.Ordinal);
    internal bool HasDeferredParts => deferred.Count > 0;
    private bool checkedLock, rootIsKnown;
    /// <summary>The parts an expanded Template brought in are dependencies like any other.</summary>
    internal void CheckExpandedLock() { if (checkedLock && HasDeferredParts && Diagnostics.Count == 0) CheckLock(rootIsKnown); }
    private static bool UsesTemplateParameter(ExpressionSyntax use, Scope scope) => use is SpecializationSyntax s
        && s.Arguments.SelectMany(a => FirmamentSyntaxTraversal.Expressions(a.Value)).OfType<ReferenceSyntax>().Any(r => scope.IsTemplateParameter(r.Name.Text));
    private string Defer(PartFamily family, SemanticSourceSpan origin)
    {
        var identity = "__Family_" + Hash(IdentityPath(origin.Source) + "\0" + family.Declaration.Name!.Text + "\0" + origin.Start)[..20];
        deferred[identity] = (family, origin);
        return identity;
    }
    private bool TryMember(string identity, out Reference? reference)
    {
        reference = null;
        if (deferred.Count == 0 || !deferred.TryGetValue(Base(identity), out var use)) return false;
        if (!members.TryGetValue(identity, out reference))
            members[identity] = reference = Specialize(use.Family.Module, use.Family, FirmamentSyntaxParser.ParseExpression(identity).Expression!, use.Origin)
                // The reason is already reported. The occurrence still has a definition, so nothing else is said about it.
                ?? new("__Unbuilt_" + Hash(identity)[..20], "Part", use.Origin.Source, null, null, use.Family.Declaration.Name!.Text, use.Origin);
        references.TryAdd(reference!.Identity, reference);
        return true;
    }
    /// <summary>One identity for a member, however its arguments were written.</summary>
    internal string Definition(string identity) => deferred.ContainsKey(Base(identity)) && TryReference(identity, out var member) ? member.Identity : identity;

    private readonly Dictionary<string, string> unitNames = new(StringComparer.Ordinal);
    internal void NameUnit(string identity, string use) => unitNames[identity] = NameOf(use);
    /// <summary>The names of every definition that a module supplied, by identity.</summary>
    internal IReadOnlyDictionary<string, string> Names(IEnumerable<string> identities)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var identity in identities.Distinct(StringComparer.Ordinal))
            if (unitNames.TryGetValue(identity, out var name) || (name = NameOf(identity)) != identity) result[identity] = name;
        return result;
    }
    private string NameOf(string identity)
    {
        if (!references.TryGetValue(Base(identity), out var reference)) return identity;
        if (!identity.Contains('<')) return reference.Definition;
        // Arguments that are numbers are shown as their value: 23.96mm rather than 24mm - 0.04mm.
        return FirmamentSyntaxParser.ParseExpression(identity).Expression is not SpecializationSyntax use ? reference.Definition
            : $"{reference.Definition}<{string.Join(", ", use.Arguments.Select(a => (a.Name is null ? "" : a.Name.Text + ": ")
                + (FirmamentNumericEvaluation.TryEvaluate(a.Value, out var value) ? FirmamentPartDeclaration.Show(value) : NameOf(Definition(FirmamentSyntaxWriter.Expression(a.Value))))))}>";
    }

    private Reference? Specialize(Module module, PartFamily family, ExpressionSyntax use, SemanticSourceSpan origin)
    {
        var name = family.Declaration.Name!.Text;
        if (BindValues(name, family.Parameters, use, Constants(module), Constants(family.Module), out var refusal) is not { } values)
        { Error("firmament-declare-template-argument", refusal!, origin); return null; }
        var variant = $"{name}<{string.Join(", ", values.Select(v => $"{v.Key}: {FirmamentPartDeclaration.Show(v.Value)}"))}>";
        var key = string.Join(",", values.Select(v => v.Value.Number.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
        if (!family.Members.TryGetValue(key, out var member))
            family.Members[key] = member = BindDeclaredPart(family.Module, family.Declaration, family.Statements, origin, variant, values);
        return member;
    }

    /// <summary>The value of each parameter, given by name or by default. Arguments mean what they say where they are written.</summary>
    private static Dictionary<string, FirmamentNumericEvaluation.Value>? BindValues(string name, IReadOnlyList<FamilyParameter> parameters, ExpressionSyntax use,
        IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> constants, IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> declared, out string? refusal)
    {
        refusal = null;
        var given = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var argument in use is SpecializationSyntax s ? s.Arguments : [])
        {
            if (argument.Name is null || parameters.All(p => p.Name != argument.Name.Text))
                { refusal = $"{name} takes {string.Join(", ", parameters.Select(p => $"{p.Name}: {p.Type}"))}, each by name."; return null; }
            if (!given.TryAdd(argument.Name.Text, argument.Value)) { refusal = $"{argument.Name.Text} is given twice."; return null; }
        }
        var values = new Dictionary<string, FirmamentNumericEvaluation.Value>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            var isGiven = given.TryGetValue(parameter.Name, out var expression);
            if (!isGiven && (expression = parameter.Default) is null) { refusal = $"{name} needs {parameter.Name}: {parameter.Type}."; return null; }
            // An argument means what it says where it is written, a default what it says in the family.
            var known = new Dictionary<string, FirmamentNumericEvaluation.Value>(isGiven ? constants : declared, StringComparer.Ordinal);
            if (!isGiven) foreach (var (earlier, earlierValue) in values) known[earlier] = earlierValue;
            if (!FirmamentNumericEvaluation.TryEvaluate(expression, out var value, known))
                { refusal = $"{parameter.Name} = {FirmamentSyntaxWriter.Expression(expression!)} must be a number known here: a literal, a Static or arithmetic on them."; return null; }
            if (value.Unit != parameter.Type switch { "Length" => "mm", "Angle" => "deg", _ => "" } || parameter.Type == "Int" && value.Number != double.Round(value.Number))
                { refusal = $"{parameter.Name} is {FirmamentPartDeclaration.Show(value)}, but {name} takes {parameter.Name}: {parameter.Type}."; return null; }
            values[parameter.Name] = value with { Number = double.Round(value.Number, 9) + 0d };
        }
        return values;
    }

    private static Dictionary<string, FirmamentNumericEvaluation.Value> Constants(Module module)
    {
        var result = new Dictionary<string, FirmamentNumericEvaluation.Value>(StringComparer.Ordinal);
        foreach (var constant in module.Syntax.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Static" && d.Name is not null))
            if (FirmamentNumericEvaluation.TryEvaluate(constant.Initializer, out var value, result)) result.TryAdd(constant.Name!.Text, value);
        return result;
    }
}
