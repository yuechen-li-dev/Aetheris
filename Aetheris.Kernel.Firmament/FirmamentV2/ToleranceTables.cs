using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public sealed record ToleranceBand(string Table, int Row, double Lower, bool IncludesLower, double Through,
    double Plus, double Minus)
{
    internal bool Covers(double nominal) => (nominal > Lower || IncludesLower && nominal == Lower) && nominal <= Through;
}

internal sealed partial record DimensionalTolerancePolicy
{
    internal const string Module = "Standard.Tolerances";
    private const string Code = "firmament-v2-pmi-general-tolerance";
    private static bool CategoryName(string name) => name is "linear" or "location" or "radius" or "externalRadius" or "chamfer";

    // Resolve in the shipped module's own scope. A local table cannot change
    // the data behind a qualified or pinned standard-library reference.
    private static DimensionalTolerancePolicy? Standard(string name, int? pin, List<string> errors)
    {
        const string prefix = "Aetheris.Standard.Tolerances.ISO2768.";
        var assembly = typeof(DimensionalTolerancePolicy).Assembly;
        var editions = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".firmament", StringComparison.Ordinal))
            .Select(n => n[prefix.Length..^".firmament".Length])
            .Select(s => int.TryParse(s, out var i) ? i : 0).Where(i => i > 0).Order().ToArray();
        var selected = pin ?? editions.LastOrDefault();
        if (!editions.Contains(selected))
        {
            errors.Add($"{Code}:{name}: Edition {selected} is unavailable. Shipped editions: {string.Join(", ", editions)}.");
            return null;
        }
        using var input = assembly.GetManifestResourceStream($"{prefix}{selected}.firmament")!;
        using var reader = new StreamReader(input);
        var text = reader.ReadToEnd();
        var values = new FirmamentCompileTimeValues(text);
        var catalog = FirmamentV2TemplateExpansion.ReadDataCatalog(text, errors, values, initialize: true);
        values.BindTableStructs(text, catalog, errors);
        var symbol = name[(Module.Length + 1)..];
        if (!values.TryTableStruct(symbol, out var policy))
        {
            errors.Add($"{Code}:{name}: Select ISO2768f, ISO2768m, ISO2768c or ISO2768v from {Module}.");
            return null;
        }
        var result = FromStruct(name, policy, values, pin, errors);
        if (result.Edition != selected) errors.Add($"{Code}:{name}: The declared library edition must match {selected}.");
        return result;
    }

    private static DimensionalTolerancePolicy FromStruct(string name, BoundTableStruct instance,
        FirmamentCompileTimeValues values, int? pin, List<string> errors)
    {
        var fixedLimits = new Dictionary<string, double>(StringComparer.Ordinal);
        var ranges = new Dictionary<string, ToleranceBand[]>(StringComparer.Ordinal);
        int? edition = null;
        foreach (var (key, expression) in instance.Scalars)
        {
            var value = values.NominalExpression(expression);
            if (key == "edition")
            {
                if (value is LiteralSyntax { Kind: LiteralKind.Number } n && int.TryParse(n.Raw, out var id) && id > 0)
                    edition = id;
                else errors.Add($"{Code}:{name}: Use a positive integer edition.");
            }
            else if (!CategoryName(key) || !FirmamentSyntaxValues.TryMeasure(value, "mm", out var mm) ||
                !double.IsFinite(mm) || mm <= 0 || values.TryValue(FirmamentSyntaxValues.Reference(expression) ?? "", out var bound) && bound.Tolerance != null)
                errors.Add($"{Code}:{name}.{key}: Use a positive untoleranced Length for linear, location, radius, externalRadius or chamfer.");
            else fixedLimits.Add(key, mm);
        }
        if (pin is not null && pin != edition)
            errors.Add($"{Code}:{name}: Edition {pin} requested, but the policy declares {edition?.ToString() ?? "no edition"}. Select the matching policy or remove the pin.");
        foreach (var (key, table) in instance.Tables)
        {
            if (!CategoryName(key))
                errors.Add($"{Code}:{name}.{key}: Choose linear, location, radius, externalRadius or chamfer.");
            else ranges.Add(key, ReadBands(table, values, errors));
        }
        return new(name, fixedLimits) { Bands = ranges, Edition = edition, EditionPinned = pin.HasValue };
    }

    private static ToleranceBand[] ReadBands(TemplateStaticTableIr table, FirmamentCompileTimeValues values,
        List<string> errors)
    {
        var columns = table.Columns;
        bool inclusive = columns.ContainsKey("from"), symmetric = columns.ContainsKey("allowance");
        var start = inclusive ? "from" : "over";
        string[] required = symmetric ? [start, "through", "allowance"] : [start, "through", "plus", "minus"];
        if (columns.Count != required.Length || required.Any(k => !columns.ContainsKey(k) ||
            values.RecordFieldType(table.RowType, k) != "Length") || columns[start].Length == 0 ||
            columns.Values.Any(c => c.Length != columns[start].Length))
        {
            errors.Add($"{Code}:{table.Name}: Use nonempty Length columns from (or over), through and allowance (or plus and minus).");
            return [];
        }
        var bands = new List<ToleranceBand>();
        for (int i = 0; i < columns[start].Length; i++)
        {
            double Cell(string key)
            {
                var text = columns[key][i];
                if (values.TryValue(text, out var field) && field.Tolerance != null) return double.NaN;
                return FirmamentNumericEvaluation.TryEvaluate(values.NominalExpression(text), out var v) &&
                    v.Unit == "mm" && double.IsFinite(v.Number) ? v.Number : double.NaN;
            }
            var lower = Cell(start);
            var upper = Cell("through");
            var plus = Cell(symmetric ? "allowance" : "plus");
            var minus = symmetric ? plus : Cell("minus");
            if (!(lower >= 0 && upper > lower && plus >= 0 && minus >= 0 && (plus > 0 || minus > 0)) ||
                i > 0 && lower != bands[^1].Through)
            {
                errors.Add($"{Code}:{table.Name} row {i + 1}: Use increasing contiguous ranges and nonnegative allowances with a positive total width.");
                return [];
            }
            bands.Add(new(table.Name, i + 1, lower, inclusive && i == 0, upper, plus, minus));
        }
        return bands.ToArray();
    }
}
