using Aetheris.Kernel.Firmament.Drafting;

namespace Aetheris.Kernel.Firmament.Drawing;

/// <summary>
/// Drawing sheets as DXF. Sheets sit one below another in paper millimetres, so a view is at the scale its label states.
/// Each kind of line has its own layer.
/// </summary>
internal static class DrawingDxfWriter
{
    private const double Gap = 8, CapitalHeight = .727; // of the nominal text size; DXF measures capitals
    private static readonly DxfLayer[] Layers =
    [
        new("VISIBLE", 7), new("HIDDEN", 8, "HIDDEN"), new("CENTER", 1, "CENTER"), new("GRID", 9), new("SECTION", 7), new("HATCH", 8), new("CUTTING_PLANE", 1, "CENTER"),
        new("DIMENSIONS", 150), new("PMI", 30), new("TABLES", 8), new("TEXT", 7), new("BORDER", 8)
    ];

    public static string Render(DrawingIr drawing)
    {
        var dxf = new DxfWriter(Layers); var top = drawing.Pages.Sum(p => p.HeightMillimetres + Gap) - Gap;
        void Line(string layer, DrawingPoint2 a, DrawingPoint2 b) => dxf.Line(layer, a.X, top - a.Y, b.X, top - b.Y);
        void Path(string layer, IReadOnlyList<DrawingPoint2> points) => dxf.Path(layer, points.Select(p => (p.X, top - p.Y)).ToArray());
        void Box(string layer, DrawingRect r) => Path(layer, [new(r.X, r.Y), new(r.Right, r.Y), new(r.Right, r.Bottom), new(r.X, r.Bottom), new(r.X, r.Y)]);
        void Text(string layer, double x, double y, string value, double size, bool turned = false) => dxf.Text(layer, x, top - y, value, size * CapitalHeight, turned ? 90 : 0);

        foreach (var page in drawing.Pages)
        {
            Box("BORDER", new(0, 0, page.WidthMillimetres, page.HeightMillimetres));
            if (page.ZoneScheme is { } scheme)
            {
                var zones = scheme.Zones; var (left, upper, right, lower) = (zones.Min(z => z.Bounds.X), zones.Min(z => z.Bounds.Y), zones.Max(z => z.Bounds.Right), zones.Max(z => z.Bounds.Bottom));
                Box("BORDER", new(left, upper, right - left, lower - upper));
                for (var c = 0; c < scheme.Columns; c++) { var x = zones[c].Bounds.Center.X - 1; Text("BORDER", x, upper - 2, scheme.ColumnLabels[c], 1.94); Text("BORDER", x, lower + 4, scheme.ColumnLabels[c], 1.94); }
                for (var r = 0; r < scheme.Rows; r++) { var y = zones[r * scheme.Columns].Bounds.Center.Y + 1; Text("BORDER", left - 3.5, y, scheme.RowLabels[r], 1.94); Text("BORDER", right + 1.5, y, scheme.RowLabels[r], 1.94); }
            }
            Text("TEXT", 10, 9, drawing.Metadata.Title, 3.5);
            Text("TEXT", page.WidthMillimetres - 50, 9, $"SHEET {page.PageNumber} OF {drawing.Pages.Count}", 2.5);
            foreach (var view in page.Views)
            {
                Text("TEXT", view.Viewport.X, view.Viewport.Y + 3.5, $"{view.Identity}  SCALE {DrawingScaleText.Ratio(view.Scale)}", 2.5);
                foreach (var primitive in view.Primitives)
                    Path(primitive.Kind switch
                    {
                        DrawingPrimitiveKind.Hidden => "HIDDEN", DrawingPrimitiveKind.CenterMark => "CENTER", DrawingPrimitiveKind.SurfaceGrid => "GRID", DrawingPrimitiveKind.CutEdge => "SECTION",
                        DrawingPrimitiveKind.Hatch => "HATCH", DrawingPrimitiveKind.CuttingPlane => "CUTTING_PLANE", _ => "VISIBLE"
                    }, primitive.Points);
            }
            foreach (var annotation in page.Annotations)
            {
                var layer = annotation.Kind is DrawingAnnotationKind.Datum or DrawingAnnotationKind.FeatureControlFrame ? "PMI" : "DIMENSIONS"; var body = annotation.SelectedCandidate.Body;
                foreach (var stroke in DrawingAnnotationGeometry.Strokes(annotation)) Line(layer, stroke.Start, stroke.End);
                if (annotation.Plain)
                {
                    var size = annotation.TextSizeMillimetres ?? 3.2; var (x, y) = DrawingAnnotationGeometry.Baseline(annotation, size);
                    Text(layer, x, y, annotation.EngineeringDisplay, size, annotation.Rotated); continue;
                }
                if (annotation.Shape == DrawingAnnotationShape.DatumFeature || annotation.Shape == DrawingAnnotationShape.Box && layer == "PMI") Box(layer, body);
                Text(layer, body.X + 1, body.Y + 4.2, annotation.EngineeringDisplay, 3.2);
            }
            foreach (var table in page.Tables)
            {
                var bounds = table.Bounds.Width > 0 ? table.Bounds : new DrawingRect(page.ContentRect.X, page.ContentRect.Y + 10, page.ContentRect.Width, 60);
                Text("TEXT", bounds.X, bounds.Y - 3, table.Identity, 3.2); var y = bounds.Y;
                foreach (var row in table.Rows.Prepend(table.Columns))
                {
                    for (var c = 0; c < table.Columns.Count; c++)
                    {
                        var cell = new DrawingRect(bounds.X + table.CellOffset(c, bounds.Width), y, table.CellWidth(c, bounds.Width), table.RowHeight);
                        Box("TABLES", cell); Text("TABLES", cell.X + 1, y + table.RowHeight / 2 + 1, row[c], table.ColumnWidths is null ? 2.47 : 2.79);
                    }
                    y += table.RowHeight;
                }
            }
            foreach (var note in page.LocatedNotes ?? []) Text("TEXT", note.Bounds.X, note.Bounds.Y + 3, note.Text, 2.75);
            if (page.InformationBlock is { } block)
            {
                Box("BORDER", block.Bounds);
                foreach (var cell in block.Table?.Rows.SelectMany(r => r.Cells) ?? [])
                {
                    Box("BORDER", cell.Bounds); Text("BORDER", cell.Bounds.X + 1, cell.Bounds.Y + 2.2, cell.Label, 1.8);
                    for (var i = 0; i < cell.ValueLines.Count; i++) Text("TEXT", cell.Bounds.X + 1, cell.Bounds.Y + 3 + cell.ValueSizeMillimetres * (1 + i * 1.15), cell.ValueLines[i], cell.ValueSizeMillimetres);
                }
                if (block.Table is null)
                {
                    var fields = block.Fields.ToArray(); var (width, height) = (block.Bounds.Width / 3, block.Bounds.Height / Math.Ceiling(fields.Length / 3d));
                    for (var i = 0; i < fields.Length; i++) { var (x, y) = (block.Bounds.X + i % 3 * width, block.Bounds.Y + i / 3 * height); Text("BORDER", x + .8, y + 2.2, fields[i].Key.ToUpperInvariant(), 1.7); Text("TEXT", x + .8, y + 5, fields[i].Value, 2.2); }
                }
            }
            top -= page.HeightMillimetres + Gap;
        }
        return dxf.ToString();
    }
}
