using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public sealed record DimensionalRequirement(string Name, string Kind, double Nominal, double? Plus, double? Minus,
    string Source, string? Policy, string? Rule, int Quantity)
{
    public int? Edition { get; init; }
    public bool EditionPinned { get; init; }
    public ToleranceBand? Band { get; init; }
    public string? Provenance => Policy == null || Source != "General" ? null :
        Policy + (Edition is null ? "" : $"@{Edition}") + "." + Rule +
        (Band is null ? "" : $" ({Band.Table} row {Band.Row})");
    public double? Minimum => Minus is { } m ? Assembly.WorstCaseStackup.Sum([Nominal, -m]) : null;
    public double? Maximum => Plus is { } p ? Assembly.WorstCaseStackup.Sum([Nominal, p]) : null;
}

// Resolve the policy only for published PMI. Construction remains nominal.
internal sealed partial record DimensionalTolerancePolicy(string Name, IReadOnlyDictionary<string, double> Allowances)
{
    private IReadOnlyDictionary<string, ToleranceBand[]> Bands { get; init; } = new Dictionary<string, ToleranceBand[]>();
    private int? Edition { get; init; }
    private bool EditionPinned { get; init; }

    internal string? Summary => Edition == null && Bands.Count == 0 ? null :
        Name.Replace(Module + ".", "", StringComparison.Ordinal) + EditionSuffix(Edition, EditionPinned);

    internal static string EditionSuffix(int? edition, bool pinned) =>
        edition == null ? "" : $" {edition} ({(pinned ? "pinned" : "rolling")})";

    internal static DimensionalTolerancePolicy? Bind(string source, FirmamentCompileTimeValues values,
        List<string> errors, out GeometricTolerancePolicy? geometry)
    {
        geometry = null;
        if (!source.Contains("GeneralTolerance", StringComparison.Ordinal)) return null;
        var declarations = FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document)
            .Where(d => d.Type.Name.Text is "Pmi" or "pmi")
            .SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? [])
            .Where(d => d.Type.Name.Text == "GeneralTolerance").ToArray();
        if (declarations.Length == 0) return null;
        if (declarations is not [{ Name: null, Body: not null } declaration])
        {
            errors.Add($"{Code}: Use one GeneralTolerance {{ policy: recordName }} inside Pmi.");
            return null;
        }
        var fields = new FirmamentSyntaxFields(declaration, errors);
        var policy = fields.Take("policy");
        var requested = fields.Take("edition");
        var rules = fields.Take("geometry");
        var geometryEdition = fields.Take("geometryEdition");
        fields.Complete();
        if (rules != null)
            geometry = GeometricTolerancePolicy.Bind(rules, geometryEdition, values, errors);
        else if (geometryEdition != null)
            errors.Add($"{Code}: Set geometry before pinning geometryEdition.");
        if (policy == null && rules != null)
        {
            if (requested != null) errors.Add($"{Code}: Use geometryEdition to pin geometric rules.");
            return null;
        }
        int? pin = null;
        if (requested != null)
        {
            if (values.NominalExpression(requested) is not LiteralSyntax { Kind: LiteralKind.Number } n ||
                !int.TryParse(n.Raw, out var id) || id <= 0)
            {
                errors.Add($"{Code}: Use a positive integer edition or omit edition for rolling selection.");
                return null;
            }
            pin = id;
        }
        if (policy is MemberSyntax && FirmamentSyntaxValues.Reference(policy) is { } qualified &&
            qualified.StartsWith(Module + ".", StringComparison.Ordinal))
            return Standard(qualified, pin, errors);
        if (policy is ReferenceSyntax r && values.TryTableStruct(r.Name.Text, out var instance))
            return FromStruct(r.Name.Text, instance, values, pin, errors);
        if (policy is not ReferenceSyntax reference || !values.TryRecord(reference.Name.Text, out var record))
        {
            errors.Add($"{Code}: Select a named Static Record, a table policy Concept Struct or Standard.Tolerances.ISO2768m.");
            return null;
        }
        if (pin.HasValue) errors.Add($"{Code}: A fixed Static Record has no edition. Remove the pin or use a versioned policy.");
        var allowances = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in record.Fields.Keys)
        {
            var path = record.Name + "." + key;
            if (!CategoryName(key))
                errors.Add($"{Code}:{path}: Choose linear, location, radius, externalRadius or chamfer. Omit categories without a default.");
            else if (!values.TryValue(path, out var field) || field.Type != FirmamentV2PrimitiveType.Length ||
                field.Tolerance != null || field.Value.NumericValue is not double mm || !double.IsFinite(mm) || mm <= 0)
                errors.Add($"{Code}:{path}: Use a positive Length for the bilateral allowance.");
            else allowances.Add(key, mm);
        }
        return new(record.Name, allowances);
    }

    /// <summary>A rounded outside corner is a broken edge to ISO 2768, not a size. A policy that does not tell the two apart has one rule for both.</summary>
    private string? Category(string kind, bool external) => kind == "radius" && external
        && (Allowances.ContainsKey("externalRadius") || Bands.ContainsKey("externalRadius")) ? "externalRadius" : Category(kind);

    private static string? Category(string kind) => kind switch
    {
        "length" or "width" or "thickness" or "height" or "depth" or "diameter" or "distance"
            or "counterbore diameter" or "counterbore depth" => "linear",
        "radius" => "radius",
        "chamfer" => "chamfer",
        _ when kind.StartsWith("location ", StringComparison.Ordinal) => "location",
        _ => null
    };

    private (double Plus, double Minus, ToleranceBand? Band)? Resolve(string? rule, double nominal)
    {
        if (rule == null) return null;
        if (Allowances.TryGetValue(rule, out var mm)) return (mm, mm, null);
        var band = Bands.GetValueOrDefault(rule)?.FirstOrDefault(b => b.Covers(nominal));
        return band == null ? null : (band.Plus, band.Minus, band);
    }

    internal Step242SemanticPmi Apply(Step242SemanticPmi item,
        IReadOnlyDictionary<string, FirmamentV2BoundPmiRecord> records)
    {
        if (item is Step242SemanticPmiDimension { TolerancePlus: null, ToleranceMinus: null, Reference: false } d &&
            records.GetValueOrDefault(d.Name)?.Basic != true &&
            Resolve(Category(d.DimensionKind, d.External), d.Value) is { } limits)
            return d with { TolerancePlus = limits.Plus, ToleranceMinus = limits.Minus };
        if (item is Step242SemanticPmiHole { TolerancePlus: null, ToleranceMinus: null } h &&
            Resolve("linear", h.Diameter) is { } diameter)
            return h with { TolerancePlus = diameter.Plus, ToleranceMinus = diameter.Minus };
        return item;
    }

    internal static DimensionalRequirement[] Describe(FirmamentV2BoundPmiBlock? block, IReadOnlyList<Step242SemanticPmi>? items)
    {
        if (items == null || block == null) return [];
        var records = block.Dimensions.ToDictionary(d => d.Name, StringComparer.Ordinal);
        var rows = new List<DimensionalRequirement>();
        foreach (var item in items)
        {
            if (item is Step242SemanticPmiDimension { Reference: false } d)
                Add(d.Name, d.DimensionKind, d.Value, d.TolerancePlus, d.ToleranceMinus, d.Quantity, d.External);
            if (item is Step242SemanticPmiHole { Name: { } name } h)
                Add(name, "diameter", h.Diameter, h.TolerancePlus, h.ToleranceMinus, h.Quantity);
        }
        return rows.ToArray();

        void Add(string name, string kind, double value, double? plus, double? minus, int? quantity, bool external = false)
        {
            var record = records.GetValueOrDefault(name);
            var policy = block.GeneralTolerance;
            var rule = policy?.Category(kind, external) ?? Category(kind);
            var match = policy?.Resolve(rule, value);
            string source = record?.Basic == true ? "Basic" : plus == null || minus == null ? "Unresolved"
                : record?.DimensionTolerance == null && match.HasValue ? "General" : "Explicit";
            var selected = source is "General" or "Unresolved" ? policy : null;
            rows.Add(new(name, kind, value, plus, minus, source, selected?.Name,
                selected == null ? null : rule, quantity ?? 1)
            {
                Edition = selected?.Edition, EditionPinned = selected?.EditionPinned == true,
                Band = source == "General" ? match?.Band : null
            });
        }
    }
}
