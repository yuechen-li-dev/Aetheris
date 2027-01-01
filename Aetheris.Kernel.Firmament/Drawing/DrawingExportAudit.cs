using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Aetheris.Kernel.Firmament.Drawing;

/// <summary>Read back the text emitted by our three automatic sheet writers. Geometry
/// recognition establishes what to draw. This separate check catches dropped labels,
/// schedule rows and reference warnings between the plan and the download.</summary>
internal static class DrawingExportAudit
{
    public static int Verify(DrawingIr drawing, string pdf, string svg, string pptx)
    {
        if (drawing.DefinitionEvidence is not { } evidence) return 0; // authored drawings have their own requirements
        var expected = new List<string>();
        if (evidence.NominalGeometryComplete)
        {
            var labels = drawing.Pages.SelectMany(p => p.Annotations).ToDictionary(a => a.Identity);
            foreach (var key in evidence.StockDimensions.Keys)
                Require("dimension:" + key, DrawingAnnotationKind.LinearDimension);
            var rows = drawing.Pages.SelectMany(p => p.Tables).Where(t => t.Kind == DrawingTableKind.HoleCoordinates)
                .SelectMany(t => t.Rows).ToArray();
            if (rows.Length != evidence.Holes.Count) throw Missing("plan", "physical hole count");
            foreach (var hole in evidence.Holes)
            {
                if (rows.Count(row => row.Count == 4 && row[0] == hole.Identity && row[3] == hole.Group) != 1 ||
                    !labels.TryGetValue(hole.Identity, out var tag) || tag.AssignedView != hole.View)
                    throw Missing("plan", hole.Identity);
                Require("group:" + hole.Group, DrawingAnnotationKind.DiameterDimension);
                if (hole.EntryFace is not null) Require("section:" + hole.Group, DrawingAnnotationKind.DiameterDimension);
            }
            void Require(string id, DrawingAnnotationKind kind)
            {
                if (!labels.TryGetValue(id, out var label) || label.Kind != kind || string.IsNullOrWhiteSpace(label.EngineeringDisplay))
                    throw Missing("plan", id);
            }
        }

        foreach (var page in drawing.Pages)
        {
            expected.Add(page.InformationBlock!.Fields["Status"]);
            if (!evidence.NominalGeometryComplete && evidence.Family != FirmamentDrawingCompiler.ModelSheetFamily && !page.Views.Any(v => v.PmiBundle is not null || v.PmiBundles.Count > 0)
                && !page.Tables.Any(t => t.Kind == DrawingTableKind.BasicLocations)) continue;
            expected.AddRange(page.Annotations.Select(a => a.EngineeringDisplay));
            expected.AddRange((page.LocatedNotes ?? []).Select(n => n.Text));
            foreach (var table in page.Tables)
            {
                expected.Add(table.Identity);
                expected.AddRange(table.Columns);
                expected.AddRange(table.Rows.SelectMany(r => r));
            }
        }
        // Keep multiplicities. Two identical sizes or coordinates are two obligations.
        void Check(string format, IEnumerable<string> actual)
        {
            var counts = actual.CountBy(t => t.Trim()).ToDictionary(p => p.Key, p => p.Value);
            foreach (var label in expected.Select(t => t.Trim()).Where(t => t.Length > 0))
            {
                if (counts.GetValueOrDefault(label) == 0) throw Missing(format, label);
                counts[label]--;
            }
        }
        Check("PDF", PdfText(pdf));
        using (var stream = File.OpenRead(svg)) Check("SVG", XmlText(stream, "text"));
        using var zip = ZipFile.OpenRead(pptx);
        Check("PPTX", Enumerable.Range(1, drawing.Pages.Count).SelectMany(i =>
        {
            using var stream = (zip.GetEntry($"ppt/slides/slide{i}.xml") ?? throw Missing("PPTX", $"sheet {i}")).Open();
            return XmlText(stream, "t").ToArray();
        }));
        return expected.Count;
    }

    private static InvalidOperationException Missing(string format, string label) =>
        new($"drawing-export-incomplete: {format} is missing '{label}'. The drawing cannot be released.");

    private static IEnumerable<string> XmlText(Stream stream, string element)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == element)
                yield return reader.ReadString();
    }

    // DrawingVectorPdfWriter emits uncompressed Identity-H text, one Tj per line.
    // Only inspect its own content stream records, never an external PDF.
    private static IEnumerable<string> PdfText(string path)
    {
        foreach (var line in File.ReadLines(path, Encoding.Latin1))
        {
            if (!line.Contains("BT /F1 ", StringComparison.Ordinal) || !line.EndsWith("> Tj ET", StringComparison.Ordinal)) continue;
            var start = line.IndexOf('<') + 1;
            if (start > 0) yield return Encoding.BigEndianUnicode.GetString(Convert.FromHexString(line[start..^7]));
        }
    }
}
