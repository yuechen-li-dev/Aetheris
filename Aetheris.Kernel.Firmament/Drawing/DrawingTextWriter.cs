using System.Text;

namespace Aetheris.Kernel.Firmament.Drawing;

/// <summary>A drawing's words without its picture: title block, notes, views and every table, as Markdown.</summary>
public static class DrawingTextWriter
{
    public static string Render(DrawingIr drawing)
    {
        var text = new StringBuilder();
        text.Append("# ").Append(Cell(drawing.Metadata.Title)).Append("\n\n");
        foreach (var (label, value) in new[] { ("Part number", drawing.Metadata.PartNumber), ("Revision", drawing.Metadata.Revision?.ToString()), ("Material", drawing.Metadata.Material ?? "not stated"),
            ("Status", drawing.Pages.FirstOrDefault()?.InformationBlock?.Fields.GetValueOrDefault("Status")), ("Sheets", drawing.Pages.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)) })
            if (!string.IsNullOrWhiteSpace(value)) text.Append("- ").Append(label).Append(": ").Append(Cell(value)).Append('\n');
        var said = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in drawing.Pages)
        {
            text.Append("\n## Sheet ").Append(page.PageNumber).Append("\n");
            var views = page.Views.Where(v => !v.Identity.StartsWith("TYPE ", StringComparison.Ordinal)).ToArray();
            if (views.Length > 0) text.Append("\nViews: ").AppendJoin(", ", views.Select(v => $"{Cell(v.Identity)} {DrawingScaleText.Ratio(v.Scale)}")).Append('\n');
            // Notes repeat on every sheet of a set; say each once.
            var notes = (page.Notes ?? []).Where(said.Add).ToArray();
            if (notes.Length > 0) { text.Append("\nNotes:\n\n"); foreach (var note in notes) text.Append("- ").Append(Cell(note)).Append('\n'); }
            var types = page.Annotations.Where(a => a.AssignedView.StartsWith("TYPE ", StringComparison.Ordinal) && !a.Identity.Contains(":depth:", StringComparison.Ordinal)).GroupBy(a => a.AssignedView).ToArray();
            if (types.Length > 0)
            {
                text.Append("\n### HOLE TYPES (mm)\n\n| TYPE | MAKE | STEPS AND LIMITS |\n| --- | --- | --- |\n");
                foreach (var type in types) text.Append("| ").Append(Cell(type.Key[5..])).Append(" | ").Append(Cell(type.First().EngineeringDisplay)).Append(" | ").AppendJoin("; ", type.Skip(1).Select(a => Cell(a.EngineeringDisplay))).Append(" |\n");
            }
            var model = drawing.DefinitionEvidence?.Family == FirmamentDrawingCompiler.ModelSheetFamily;
            if (!model && page.Annotations.Count > 0)
            {
                text.Append("\nDimensions and labels:\n\n");
                foreach (var label in page.Annotations) text.Append("- ").Append(Cell(label.AssignedView)).Append(": ").Append(Cell(label.EngineeringDisplay)).Append('\n');
            }
            foreach (var table in page.Tables)
            {
                text.Append("\n### ").Append(Cell(table.Identity)).Append("\n\n| ").AppendJoin(" | ", table.Columns.Select(Cell)).Append(" |\n|").Append(string.Concat(table.Columns.Select(_ => " --- |"))).Append('\n');
                foreach (var row in table.Rows) text.Append("| ").AppendJoin(" | ", row.Select(Cell)).Append(" |\n");
            }
        }
        return text.ToString();
    }

    private static string Cell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
}
