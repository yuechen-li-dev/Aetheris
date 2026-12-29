using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Reader = Aetheris.Kernel.Firmament.Assembly.AssemblyMotionAuthoring.Reader;

namespace Aetheris.Kernel.Firmament.Assembly;

internal static class AssemblyToolInventoryAuthoring
{
    internal static Dictionary<string, AssemblyToolInventory> Bind(AssemblySource source, List<AssemblyDiagnostic> diagnostics)
    {
        var inventories = new Dictionary<string, AssemblyToolInventory>(StringComparer.Ordinal);
        foreach (var d in source.MotionSyntax.Where(s => s.Type.Name.Text == "ToolInventory"))
        {
            var owner = new Reader(d, source.SourceIdentity, diagnostics, "Tool");
            var name = d.Name?.Text ?? "";
            var entries = new List<AssemblyToolEntry>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in d.Body?.Statements.OfType<DeclarationSyntax>().Where(s => s.Type.Name.Text == "Tool") ?? [])
            {
                var item = new Reader(child, source.SourceIdentity, diagnostics);
                var id = child.Name?.Text ?? "";
                if (!names.Add(id)) item.Error("tool-duplicate", $"Give each tool in {name} a unique name. Repeated '{id}'.");
                var fields = item.Fields;
                var kind = fields.Reference("Kind") ?? "";
                bool wrench = kind == "BoxWrench";
                var entry = new AssemblyToolEntry(id, kind, fields.Number("AcrossFlats","mm"), fields.Number("OuterDiameter","mm"),
                    wrench ? fields.Number("HandleLength","mm") : 0, wrench ? fields.Number("HandleWidth","mm") : 0,
                    wrench ? fields.Number("Thickness","mm") : 0, wrench ? Starts(item) : [0]);
                if (entry.InvalidReason is { } reason) item.Error("tool-invalid", $"{id}: {reason}");
                entries.Add(entry);
                item.Complete();
            }
            var inventory = new AssemblyToolInventory(name, entries);
            if (!inventories.TryAdd(name, inventory)) owner.Error("inventory-duplicate", $"Duplicate ToolInventory '{name}'.");
            if (inventory.InvalidReason is { } reasonText) owner.Error("inventory-invalid", reasonText);
            owner.Complete();
        }
        return inventories;
    }

    private static double[] Starts(Reader item)
    {
        if (item.Fields.Take("Starts") is SequenceSyntax { Kind: SequenceKind.List, Items.Count: > 0 and <= 24 } list)
        {
            var angles = new List<double>();
            foreach (var element in list.Items)
            {
                if (!FirmamentSyntaxValues.TryMeasure(element.Value, "deg", out var angle)) break;
                angles.Add(angle);
            }
            if (angles.Count == list.Items.Count) return angles.ToArray();
        }
        item.Error("tool-starts", "Declare 1–24 permitted wrench starts in degrees, e.g. starts: [-45deg, 45deg].");
        return [];
    }

    internal static AssemblyToolSearch? Resolve(Reader item, Dictionary<string, AssemblyToolInventory> inventories, string name)
    {
        if (!inventories.TryGetValue(name, out var inventory))
        {
            item.Error("inventory-unknown", $"Declare ToolInventory {name} in this assembly module.");
            return null;
        }
        var search = new AssemblyToolSearch(inventory, item.Fields.Number("Engagement","mm"),
            item.Fields.Number("Clearance","mm"), item.Fields.Number("Swing","deg", 0));
        if (search.InvalidReason is { } reason) item.Error("inventory-request", reason);
        return search;
    }
}
