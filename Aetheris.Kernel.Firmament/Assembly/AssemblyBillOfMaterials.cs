using System.Text;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record BomOccurrence(string Id, string? ParentId, string Name, string Path, string Definition,
    string DefinitionName, bool IsPart, string? Material, string? PartNumber, string? Revision, bool Unsupported = false);

public sealed record BomItem(int Item, string Definition, string DefinitionName, string Description, string? Material,
    string? PartNumber, string? Revision, int Quantity, IReadOnlyList<string> Occurrences, bool Unsupported);

/// <summary>One assembly, before order scaling. Parent links describe structure. Only leaves contribute to totals.</summary>
public sealed record AssemblyBillOfMaterials(string Name, bool Provisional, IReadOnlyList<BomOccurrence> Structure,
    IReadOnlyList<BomItem> Items)
{
    public string Schema => "aetheris/bom/1";

    public static AssemblyBillOfMaterials Of(AssemblyIr ir)
    {
        var metadata = ir.InventoryBindings.ToLookup(b => b.DefinitionIdentity, StringComparer.Ordinal);
        return Build(ir.Name, false, ir.Instances.Select(i =>
        {
            var bindings = metadata[i.DefinitionIdentity];
            string? Field(string key) => bindings.SelectMany(b => b.Metadata)
                .Where(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Value).Distinct(StringComparer.Ordinal).ToArray() is [var value] ? value : null;
            return new BomOccurrence(i.StableId, i.ParentStableId, i.Path.Segments.Last(), i.Path.ToString(),
                i.DefinitionIdentity, ir.DefinitionName(i.DefinitionIdentity), i.Kind == AssemblyInstanceKind.Part,
                i.MaterialSelection?.Material ?? Field("material"), Field("partNumber"), Field("revision"));
        }).ToArray());
    }

    // An inspection index is evidence of placements only. A failed or deferred
    // preview must not change counts. Equal display packets need not be the same SKU.
    public static AssemblyBillOfMaterials FromInspection(StepInspection index)
    {
        var parts = index.Parts.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var parents = index.Occurrences.Select(o => o.ParentStableId).ToHashSet(StringComparer.Ordinal);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var rows = new List<BomOccurrence>();
        foreach (var o in index.Occurrences)
        {
            var path = o.ParentStableId is null ? o.Name : paths[o.ParentStableId] + " / " + o.Name;
            paths.Add(o.StableId, path);
            var leaf = !parents.Contains(o.StableId);
            parts.TryGetValue(o.DefinitionStableId, out var part);
            rows.Add(new(o.StableId, o.ParentStableId, o.Name, path, o.DefinitionStableId,
                part?.Name ?? o.Name, leaf, null, null, null, leaf && part?.Root == null));
        }
        return Build(rows.FirstOrDefault()?.Name ?? "STEP", true, rows);
    }

    private static AssemblyBillOfMaterials Build(string name, bool provisional, IReadOnlyList<BomOccurrence> rows)
    {
        var items = rows.Where(o => o.IsPart)
            .GroupBy(o => (o.Definition, o.Material, o.PartNumber, o.Revision, o.Unsupported))
            .OrderBy(g => g.First().DefinitionName, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Definition, StringComparer.Ordinal).ThenBy(g => g.Key.Material, StringComparer.Ordinal)
            .ThenBy(g => g.Key.PartNumber, StringComparer.Ordinal).ThenBy(g => g.Key.Revision, StringComparer.Ordinal)
            .Select((g, i) =>
            {
                var first = g.First();
                var label = first.DefinitionName;
                if (!provisional && label.IndexOf('<') is > 0 and var at) label = label[..at];
                return new BomItem(i + 1, first.Definition, first.DefinitionName, label, first.Material,
                    first.PartNumber, first.Revision, g.Count(), g.OrderBy(o => o.Path, StringComparer.Ordinal)
                    .ThenBy(o => o.Id, StringComparer.Ordinal).Select(o => o.Id).ToArray(), first.Unsupported);
            }).ToArray();
        return new(name, provisional, rows, items);
    }

    public string ToCsv()
    {
        static string Cell(string? value)
        {
            var s = value ?? "";
            if (s.TrimStart() is [ ('=' or '+' or '-' or '@'), .. ]) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        var csv = new StringBuilder("Item,Part number,Revision,Description,Material,Qty,Definition,Status\r\n");
        foreach (var i in Items)
            csv.Append($"{i.Item},{Cell(i.PartNumber)},{Cell(i.Revision)},{Cell(i.DefinitionName)},{Cell(i.Material)},{i.Quantity},{Cell(i.Definition)},")
                .Append(i.Unsupported ? "Unsupported leaf" : Provisional ? "Provisional STEP" : "Compiled").Append("\r\n");
        return csv.ToString();
    }
}
