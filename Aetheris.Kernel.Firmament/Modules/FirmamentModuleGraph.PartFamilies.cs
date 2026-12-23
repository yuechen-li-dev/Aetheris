using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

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
    private static (IReadOnlyList<DeclaredPartVariant>, IReadOnlyList<AssemblyDiagnostic>) Inspect(FirmamentModuleGraph graph) =>
        (graph.RequestedVariants.DistinctBy(v => v.StepFile).ToArray(), graph.Diagnostics.ToArray());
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
        var parameters = new List<FamilyParameter>();
        foreach (var parameter in declaration.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments))
        {
            if (parameter.Name is null || parameter.Value is not ReferenceSyntax { Name.Text: "Length" or "Angle" or "Int" or "Float" } type || parameters.Any(p => p.Name == parameter.Name.Text))
            { Error("firmament-declare-template-invalid", $"A parameter of {declaration.Name.Text} needs its own name and the type Length, Angle, Int or Float.", At(module, parameter.Span)); return; }
            parameters.Add(new(parameter.Name.Text, type.Name.Text, parameter.Default));
        }
        if (!scope.Families.TryAdd(declaration.Name.Text, new(module, declaration, statements, parameters)))
            Error("firmament-inventory-duplicate-name", $"'{declaration.Name.Text}' is declared twice.", origin);
    }

    private Reference? Specialize(Module module, PartFamily family, ExpressionSyntax use)
    {
        var name = family.Declaration.Name!.Text;
        var origin = At(module, use.Span);
        Reference? Refuse(string message) { Error("firmament-declare-template-argument", message, origin); return null; }
        var given = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var argument in use is SpecializationSyntax s ? s.Arguments : [])
        {
            if (argument.Name is null || family.Parameters.All(p => p.Name != argument.Name.Text))
                return Refuse($"{name} takes {string.Join(", ", family.Parameters.Select(p => $"{p.Name}: {p.Type}"))}, each by name.");
            if (!given.TryAdd(argument.Name.Text, argument.Value)) return Refuse($"{argument.Name.Text} is given twice.");
        }
        var constants = Constants(module);
        var values = new Dictionary<string, FirmamentNumericEvaluation.Value>(StringComparer.Ordinal);
        foreach (var parameter in family.Parameters)
        {
            var isGiven = given.TryGetValue(parameter.Name, out var expression);
            if (!isGiven && (expression = parameter.Default) is null) return Refuse($"{name} needs {parameter.Name}: {parameter.Type}.");
            // An argument means what it says where it is written, a default what it says in the family.
            var known = new Dictionary<string, FirmamentNumericEvaluation.Value>(isGiven ? constants : Constants(family.Module), StringComparer.Ordinal);
            if (!isGiven) foreach (var (earlier, earlierValue) in values) known[earlier] = earlierValue;
            if (!FirmamentNumericEvaluation.TryEvaluate(expression, out var value, known))
                return Refuse($"{parameter.Name} = {FirmamentSyntaxWriter.Expression(expression!)} must be a number known here: a literal, a Static or arithmetic on them.");
            if (value.Unit != parameter.Type switch { "Length" => "mm", "Angle" => "deg", _ => "" } || parameter.Type == "Int" && value.Number != double.Round(value.Number))
                return Refuse($"{parameter.Name} is {FirmamentPartDeclaration.Show(value)}, but {name} takes {parameter.Name}: {parameter.Type}.");
            values[parameter.Name] = value with { Number = double.Round(value.Number, 9) + 0d };
        }
        var variant = $"{name}<{string.Join(", ", values.Select(v => $"{v.Key}: {FirmamentPartDeclaration.Show(v.Value)}"))}>";
        var key = string.Join(",", values.Select(v => v.Value.Number.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
        if (!family.Members.TryGetValue(key, out var member))
            family.Members[key] = member = BindDeclaredPart(family.Module, family.Declaration, family.Statements, origin, variant, values);
        return member;
    }

    private static Dictionary<string, FirmamentNumericEvaluation.Value> Constants(Module module)
    {
        var result = new Dictionary<string, FirmamentNumericEvaluation.Value>(StringComparer.Ordinal);
        foreach (var constant in module.Syntax.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Static" && d.Name is not null))
            if (FirmamentNumericEvaluation.TryEvaluate(constant.Initializer, out var value, result)) result.TryAdd(constant.Name!.Text, value);
        return result;
    }
}
