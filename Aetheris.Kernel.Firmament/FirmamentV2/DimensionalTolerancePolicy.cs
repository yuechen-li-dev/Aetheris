using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public sealed record DimensionalRequirement(string Name, string Kind, double Nominal, double? Plus, double? Minus,
    string Source, string? Policy, string? Rule, int Quantity)
{
    public double? Minimum => Minus is { } m ? Assembly.WorstCaseStackup.Sum([Nominal, -m]) : null;
    public double? Maximum => Plus is { } p ? Assembly.WorstCaseStackup.Sum([Nominal, p]) : null;
}

// Policy values come from the ordinary typed Static Record graph. No default
// allowances, inference from free text or propagation into construction arithmetic.
internal sealed record DimensionalTolerancePolicy(string Name, IReadOnlyDictionary<string, double> Allowances)
{
    internal static DimensionalTolerancePolicy? Bind(string source, FirmamentCompileTimeValues values, List<string> errors)
    {
        if (!source.Contains("GeneralTolerance", StringComparison.Ordinal)) return null;
        var declarations = FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document)
            .Where(d => d.Type.Name.Text is "Pmi" or "pmi")
            .SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? [])
            .Where(d => d.Type.Name.Text == "GeneralTolerance").ToArray();
        if (declarations.Length == 0) return null;
        const string code = "firmament-v2-pmi-general-tolerance";
        if (declarations is not [{ Name: null, Body: not null } declaration])
        {
            errors.Add($"{code}: Use one GeneralTolerance {{ policy: recordName }} inside Pmi.");
            return null;
        }
        var fields = new FirmamentSyntaxFields(declaration, errors);
        var policy = fields.Take("policy");
        fields.Complete();
        if (policy is not ReferenceSyntax reference || !values.TryRecord(reference.Name.Text, out var record))
        {
            errors.Add($"{code}: Select a named Static Record for policy.");
            return null;
        }
        var allowances = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in record.Fields.Keys)
        {
            var path = record.Name + "." + key;
            if (key is not ("linear" or "location" or "radius" or "chamfer"))
                errors.Add($"{code}:{path}: Choose linear, location, radius or chamfer. Omit categories without a default.");
            else if (!values.TryValue(path, out var field) || field.Type != FirmamentV2PrimitiveType.Length ||
                field.Tolerance != null || field.Value.NumericValue is not double mm || !double.IsFinite(mm) || mm <= 0)
                errors.Add($"{code}:{path}: Use a positive Length for the bilateral allowance.");
            else allowances.Add(key, mm);
        }
        return new(record.Name, allowances);
    }

    private static string? Category(string kind) => kind switch
    {
        "length" or "width" or "thickness" or "height" or "depth" or "diameter" or "distance"
            or "counterbore diameter" or "counterbore depth" => "linear",
        "radius" => "radius",
        "chamfer" => "chamfer",
        _ when kind.StartsWith("location ", StringComparison.Ordinal) => "location",
        _ => null
    };

    internal Step242SemanticPmi Apply(Step242SemanticPmi item,
        IReadOnlyDictionary<string, FirmamentV2BoundPmiRecord> records)
    {
        if (item is Step242SemanticPmiDimension { TolerancePlus: null, ToleranceMinus: null } d &&
            records.GetValueOrDefault(d.Name)?.Basic != true &&
            Category(d.DimensionKind) is { } rule && Allowances.TryGetValue(rule, out var mm))
            return d with { TolerancePlus = mm, ToleranceMinus = mm };
        if (item is Step242SemanticPmiHole { TolerancePlus: null, ToleranceMinus: null } h &&
            Allowances.TryGetValue("linear", out var diameter))
            return h with { TolerancePlus = diameter, ToleranceMinus = diameter };
        return item;
    }

    internal static DimensionalRequirement[] Describe(FirmamentV2BoundPmiBlock? block, IReadOnlyList<Step242SemanticPmi>? items)
    {
        if (items == null || block == null) return [];
        var records = block.Dimensions.ToDictionary(d => d.Name, StringComparer.Ordinal);
        var rows = new List<DimensionalRequirement>();
        foreach (var item in items)
        {
            if (item is Step242SemanticPmiDimension d)
                Add(d.Name, d.DimensionKind, d.Value, d.TolerancePlus, d.ToleranceMinus, d.Quantity);
            if (item is Step242SemanticPmiHole { Name: { } name } h)
                Add(name, "diameter", h.Diameter, h.TolerancePlus, h.ToleranceMinus, h.Quantity);
        }
        return rows.ToArray();

        void Add(string name, string kind, double value, double? plus, double? minus, int? quantity)
        {
            var record = records.GetValueOrDefault(name);
            var rule = Category(kind);
            var policy = block.GeneralTolerance;
            bool inherited = record?.DimensionTolerance == null && rule != null && policy?.Allowances.ContainsKey(rule) == true;
            string source = record?.Basic == true ? "Basic" : plus == null || minus == null ? "Unresolved"
                : inherited ? "General" : "Explicit";
            rows.Add(new(name, kind, value, plus, minus, source, source == "General" ? policy!.Name : null,
                source == "General" ? rule : null, quantity ?? 1));
        }
    }
}
