namespace Aetheris.Kernel.Firmament.Drawing;

public static partial class FirmamentDrawingCompiler
{
    // Bundle membership controls visibility, not pagination. Pack the registers of an
    // orthographic reference drawing around two shared projections of the top face.
    // Keep the independent A4 plan whenever content cannot be carried over intact.
    private static IReadOnlyList<DrawingPageIr>? CompactReferenceSheets(IReadOnlyList<DrawingPageIr> pages,
        DrawingMetadataIr metadata, string name, IReadOnlyList<BasicAxis> axes)
    {
        var overview = pages[0].Views;
        var axisPages = pages.Where(p => p.Tables.Any(t => t.Kind == DrawingTableKind.BasicLocations)).ToArray();
        if (axisPages.Length != 1 || !overview.Any(v => v.Identity == "ISOMETRIC")) return null;
        var axisPage = axisPages[0];
        var bundles = new List<(DrawingViewIr View, DrawingTableIr Table)>();
        var notes = new List<string>();
        foreach (var page in pages.Skip(1))
        {
            if (page == axisPage) continue;
            if (page.Tables is not [var table]) return null;
            if (page.Views is [var view] && view.PmiBundle is not null) bundles.Add((view, table));
            else if (page.Views.Count == 0 && table.Rows.All(r => r[4] == "GENERAL NOTE"))
                notes.AddRange(table.Rows.Select(r => r[2]));
            else return null;
        }
        if (bundles.Count < 4) return null;
        // Keep whole notes together. A short policy annotation can use spare
        // space on the axis sheet without forcing a separate sheet per bundle.
        static int Lines(IEnumerable<string> entries) => entries.Sum(n => DrawingTitleBlockLayout.Wrap(n, 229, 2.8).Count);
        var continued = new List<string>();
        while (notes.Count > 0 && Lines(notes) > 8)
        {
            continued.Insert(0, notes[^1]);
            notes.RemoveAt(notes.Count - 1);
        }
        if (Lines(axisPage.Notes) + Lines(continued) + 2 > 9) return null;

        // Position controls travel with their axis register. Elevations stay with the
        // parent views. Move whole top-view bundles to balance remaining paper space.
        var controls = axes.Select(a => a.Control).ToHashSet();
        var drilling = bundles.Where(b => b.Table.Rows.Any(r => controls.Contains(r[0]))).ToList();
        if (drilling.Count == 0 || drilling.Any(b => b.View.Identity != "TOP")) return null;
        // A separately bundled process note can span both view columns between
        // the top and elevation rows. It stays with its authored view and ID.
        var wide = bundles.Where(b => b.View.AssignedPmi.Count == 0
            && MinimumColumnWidths(b.Table.Columns, b.Table.Rows).Sum() > 116).ToArray();
        if (wide.Length > 1 || wide.Any(b => b.Table.Rows.Count != 1 || drilling.Contains(b)
            || MinimumColumnWidths(b.Table.Columns, b.Table.Rows).Sum() > 281)) return null;
        var body = bundles.Except(drilling).Except(wide).ToList();
        static double Height(DrawingTableIr t) => t.Bounds.Height + 8;
        while (body.Sum(b => Height(b.Table)) > 222)
        {
            var index = body.FindLastIndex(b => b.View.Identity == "TOP");
            if (index < 0) return null;
            drilling.Add(body[index]);
            body.RemoveAt(index);
        }
        if (!body.Any(b => b.View.Identity == "TOP")) return null;

        const double width = 420, height = 297;
        var scheme = Zones(width, height);
        var result = new List<DrawingPageIr>();
        for (var page = 1; page <= 2; page++)
        {
            bool first = page == 1;
            var selected = first ? body : drilling;
            var registers = selected.Select(b => b.Table).ToList();
            if (!first) registers.Add(axisPage.Tables.Single());
            var tableWidth = first ? 116 : 151;
            var sum = registers.Sum(t => t.Bounds.Height);
            var gap = registers.Count == 1 ? 0 : Math.Min(16, (215 - sum) / (registers.Count - 1));
            if (sum > 215 || registers.Count > 1 && gap < 8) return null;
            var tables = new List<DrawingTableIr>();
            var y = 24d;
            foreach (var table in registers)
            {
                var minimum = MinimumColumnWidths(table.Columns, table.Rows);
                if (minimum.Sum() > tableWidth || DrawingInterFont.Load().MeasureMillimetres(table.Identity, 3.4) > tableWidth)
                    return null;
                var bounds = new DrawingRect(410 - tableWidth, y, tableWidth, table.Bounds.Height);
                tables.Add(table with { Bounds = bounds, ColumnWidths = FitColumns(minimum, tableWidth),
                    Location = new(page, ZoneAt(scheme, bounds.Center)) });
                y = bounds.Bottom + gap;
            }

            var spanning = first && wide.Length == 1;
            if (spanning)
            {
                var t = wide[0].Table;
                var bounds = new DrawingRect(10, 160, 281, 14);
                tables.Add(t with { Bounds = bounds, ColumnWidths = FitColumns(MinimumColumnWidths(t.Columns, t.Rows), bounds.Width),
                    Location = new(page, ZoneAt(scheme, bounds.Center)) });
            }
            var views = new List<DrawingViewIr>();
            var tags = new List<DrawingAnnotationIr>();
            foreach (var template in overview)
            {
                if (!first && template.Identity != "TOP") continue;
                var slot = !first ? new DrawingRect(10, 20, 241, 219) : template.Identity switch
                {
                    "TOP" => new DrawingRect(10, 20, 160, spanning ? 130 : 137),
                    "FRONT" => new DrawingRect(10, spanning ? 176 : 162, 160, spanning ? 64 : 77),
                    "RIGHT" => new DrawingRect(171, spanning ? 176 : 162, 120, spanning ? 64 : 77),
                    _ => new DrawingRect(171, 20, 120, spanning ? 130 : 137)
                };
                var group = selected.Concat(spanning ? wide : []).Where(b => b.View.Identity == template.Identity).ToArray();
                var original = group.Length > 0 ? group[0].View : template;
                var margin = group.Length > 0 ? 26 : 4;
                var fit = Math.Min((slot.Width - margin) / original.GeometryBounds.Width,
                    (slot.Height - margin - 10) / original.GeometryBounds.Height) * original.Scale;
                var scaled = AtScale(original, !first && fit is >= 1.5 and < 2 ? 1.5 : StandardScale(fit));
                var placed = Translate(scaled, slot.Center.X - scaled.GeometryBounds.Center.X,
                    slot.Center.Y + 4 - scaled.GeometryBounds.Center.Y) with
                {
                    Viewport = slot, Location = new(page, ZoneAt(scheme, slot.Center)),
                    PmiBundle = group.Length == 1 ? original.PmiBundle : null,
                    PmiBundles = group.Select(b => b.View.PmiBundle!).Distinct().ToArray(),
                    AssignedPmi = group.SelectMany(b => b.View.AssignedPmi).ToArray()
                };
                views.Add(first ? placed : MarkBasicAxes(placed, name, axes, tags, out _));
            }
            if (selected.Concat(spanning ? wide : []).Any(b => !views.Any(v => v.Identity == b.View.Identity))) return null;
            string[] lines = first ? ["GENERAL NOTES   /   mm   /   REFERENCE ONLY - NOT FOR MANUFACTURE", .. notes]
                : [.. axisPage.Notes, .. continued, "SEE SHEET 1 FOR DATUM FEATURES AND GENERAL NOTES.", "REFERENCE ONLY - NOT FOR MANUFACTURE."];
            var fields = new Dictionary<string, string> { ["Product"] = name, ["Units"] = "mm", ["Scale"] = "SEE VIEWS",
                ["Sheet"] = $"{page}/2", ["Status"] = "REFERENCE ONLY" };
            var title = metadata with { Title = name + (first ? " / Form and dimensions" : " / Axis locations and controls") };
            result.Add(new(page, DrawingPageOrientation.Landscape, width, height, new(10, 18, 400, 222),
                views, tags, tables, lines, scheme,
                DrawingTitleBlockLayout.Create(title, fields, width, height, new(page, "D5")),
                LocateNotes(lines, page, scheme, DrawingTitleBlockLayout.NotesArea(width, height))));
        }
        return result;
    }
}
