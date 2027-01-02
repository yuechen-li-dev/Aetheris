using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Aetheris.Kernel.Firmament.Drawing;

/// <summary>One run of text in a paragraph.</summary>
public sealed record DeckRun(string Text, bool Bold = false, string? Color = null);

/// <summary>A thing on a slide, placed in millimetres from the slide's top left corner.</summary>
public abstract record DeckItem(string Name, double X, double Y, double Width, double Height);

public sealed record DeckText(string Name, double X, double Y, double Width, double Height, IReadOnlyList<IReadOnlyList<DeckRun>> Paragraphs, double Points,
    string Color = "000000", string? Fill = null, string? Border = null, bool Title = false, bool Centered = false, bool Right = false) : DeckItem(Name, X, Y, Width, Height)
{
    /// <summary>Space between the box and its text, when the box is drawn.</summary>
    internal double Padding => Fill is null && Border is null ? 0 : 1.8;
    public static DeckText Of(string name, double x, double y, double width, double height, string text, double points, bool bold = false, string color = "000000",
        string? fill = null, string? border = null, bool title = false, bool centered = false, bool right = false) =>
        new(name, x, y, width, height, text.Split('\n').Select(line => (IReadOnlyList<DeckRun>)[new DeckRun(line, bold)]).ToArray(), points, color, fill, border, title, centered, right);

    /// <summary>The height these paragraphs need at this width, padding included.</summary>
    public static double HeightOf(IReadOnlyList<IReadOnlyList<DeckRun>> paragraphs, double width, double points, bool boxed = true)
    {
        var padding = boxed ? 1.8 : 0;
        return paragraphs.Sum(p => DeckFont.Wrap(p, width - 2 * padding, points).Count) * DeckFont.LineHeight(points) + 2 * padding;
    }
}
public sealed record DeckPicture(string Name, double X, double Y, double Width, double Height, byte[] Png, string Description) : DeckItem(Name, X, Y, Width, Height);
public sealed record DeckStroke(string Name, double X1, double Y1, double X2, double Y2, string Color = "000000", double Thickness = 0.35, bool Arrow = false, bool Dashed = false)
    : DeckItem(Name, double.Min(X1, X2), double.Min(Y1, Y2), double.Abs(X2 - X1), double.Abs(Y2 - Y1));
public sealed record DeckShape(string Name, double X, double Y, double Width, double Height, bool Round = false, string? Fill = null, string? Border = "000000", double Thickness = 0.35) : DeckItem(Name, X, Y, Width, Height);
/// <summary>A native table. Rows grow to fit their text.</summary>
public sealed record DeckTable(string Name, double X, double Y, IReadOnlyList<double> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, double Points, bool Header = true)
    : DeckItem(Name, X, Y, Columns.Sum(), 0)
{
    internal const double Cell = 1.3;
    public IReadOnlyList<double> RowHeights => Rows.Select((row, r) => row.Select((text, c) =>
        text.Split('\n').Sum(line => DeckFont.Wrap([new(line, Header && r == 0)], Columns[c] - 2 * Cell, Points).Count)).Max() * DeckFont.LineHeight(Points) + 2 * Cell).ToArray();
    public double Bottom => Y + RowHeights.Sum();
}

public sealed record DeckSlide(IReadOnlyList<DeckItem> Items);

/// <summary>Arial's widths, which are Helvetica's: text measures the same in PowerPoint, in the PDF and here.</summary>
internal static class DeckFont
{
    private static readonly int[] Regular =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584
    ];
    private static readonly int[] Heavy =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584
    ];
    internal static double LineHeight(double points) => points * 1.2 * 25.4 / 72;
    internal static double Width(string text, bool bold, double points) =>
        text.Sum(c => c is >= ' ' and <= '~' ? (bold ? Heavy : Regular)[c - ' '] : c is '°' ? 400 : c is '²' or '³' ? 333 : 640) / 1000d * points * 25.4 / 72;

    /// <summary>The runs broken into lines no wider than <paramref name="width"/>, at spaces where there are any.</summary>
    internal static IReadOnlyList<IReadOnlyList<DeckRun>> Wrap(IReadOnlyList<DeckRun> runs, double width, double points)
    {
        var lines = new List<IReadOnlyList<DeckRun>>(); var line = new List<DeckRun>(); var used = 0d;
        void Put(string word, DeckRun of)
        {
            if (line.Count > 0 && line[^1].Bold == of.Bold && line[^1].Color == of.Color) line[^1] = line[^1] with { Text = line[^1].Text + word };
            else line.Add(of with { Text = word });
            used += Width(word, of.Bold, points);
        }
        void Break() { lines.Add(line); line = []; used = 0; }
        foreach (var run in runs)
            foreach (var word in System.Text.RegularExpressions.Regex.Matches(run.Text, @" *[^ ]+| +").Select(m => m.Value))
            {
                if (used > 0 && used + Width(word, run.Bold, points) > width) { Break(); Put(word.TrimStart(), run); }
                else Put(word, run);
            }
        Break();
        return lines;
    }
}

public static partial class DrawingPptxWriter
{
    /// <summary>Writes slides of native text boxes, arrows, tables and pictures. <paramref name="manifest"/> travels in the
    /// package as custom XML, so that an edited copy can be compared with what was sent.</summary>
    public static void WriteDeck(IReadOnlyList<DeckSlide> slides, string path, double width, double height, DrawingMetadataIr metadata, string? manifest = null)
    {
        if (slides.Count == 0) throw new ArgumentException("A deck needs a slide.");
        WritePackage(path, slides.Select(slide => { var builder = new SlideBuilder(width, height); var next = 2; foreach (var item in slide.Items) builder.Item(item, () => $"rId{next++}"); return builder.Build(); }).ToArray(),
            width, height, metadata.Title, metadata);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
        void Replace(string name, string old, string with)
        {
            var text = Read(archive.GetEntry(name)!);
            if (!text.Contains(old, StringComparison.Ordinal)) throw new InvalidOperationException($"The package part {name} is not what the deck writer expects.");
            archive.GetEntry(name)!.Delete(); Add(archive, name, text.Replace(old, with, StringComparison.Ordinal));
        }
        Replace("[Content_Types].xml", "<Default Extension=\"xml\"", "<Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"xml\"");
        for (var s = 0; s < slides.Count; s++)
        {
            var relations = new StringBuilder(); var next = 2;
            foreach (var picture in slides[s].Items.OfType<DeckPicture>())
            {
                var name = $"picture-{s + 1}-{next}.png";
                AddBinary(archive, "ppt/media/" + name, picture.Png);
                relations.Append($"<Relationship Id=\"rId{next++}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"../media/{name}\"/>");
            }
            if (relations.Length > 0) Replace($"ppt/slides/_rels/slide{s + 1}.xml.rels", "</Relationships>", relations + "</Relationships>");
        }
        if (manifest is null) return;
        Add(archive, "customXml/item1.xml", manifest);
        Replace("ppt/_rels/presentation.xml.rels", "</Relationships>", "<Relationship Id=\"rIdManifest\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXml\" Target=\"../customXml/item1.xml\"/></Relationships>");
    }

    private sealed partial class SlideBuilder
    {
        private static string Paint(string? color) => color is null ? "<a:noFill/>" : $"<a:solidFill><a:srgbClr val=\"{color}\"/></a:solidFill>";
        private static string Runs(IReadOnlyList<DeckRun> runs, double points, string color)
        {
            var size = (int)Math.Round(points * 100);
            return string.Concat(runs.Where(r => r.Text.Length > 0).Select(r => $"<a:r><a:rPr lang=\"en-US\" sz=\"{size}\"{(r.Bold ? " b=\"1\"" : "")} dirty=\"0\">{Paint(r.Color ?? color)}<a:latin typeface=\"Arial\"/><a:cs typeface=\"Arial\"/></a:rPr><a:t>{X(r.Text)}</a:t></a:r>"))
                + $"<a:endParaRPr lang=\"en-US\" sz=\"{size}\" dirty=\"0\"/>";
        }

        public void Item(DeckItem item, Func<string> relation)
        {
            string Frame(string prefix = "a") => $"<{prefix}:xfrm><a:off x=\"{Mm(item.X)}\" y=\"{Mm(item.Y)}\"/><a:ext cx=\"{Mm(item.Width)}\" cy=\"{Mm(item.Height)}\"/></{prefix}:xfrm>";
            switch (item)
            {
                case DeckStroke s: Line(s.Name, s.X1, s.Y1, s.X2, s.Y2, s.Color, s.Thickness, s.Dashed, arrowEnd: s.Arrow); break;
                case DeckShape s: Shape(s.Name, s.Round ? "ellipse" : "rect", s.X, s.Y, s.Width, s.Height, s.Fill, s.Border, s.Thickness); break;
                case DeckText t:
                    var line = t.Border is null ? "<a:ln><a:noFill/></a:ln>" : $"<a:ln w=\"{Mm(.35)}\">{Paint(t.Border)}</a:ln>";
                    var align = t.Centered ? "ctr" : t.Right ? "r" : "l";
                    shapes.Append($"<p:sp><p:nvSpPr><p:cNvPr id=\"{id++}\" name=\"{X(t.Name)}\"/><p:cNvSpPr{(t.Title ? "><a:spLocks noGrp=\"1\"/></p:cNvSpPr>" : " txBox=\"1\"/>")}{(t.Title ? "<p:nvPr><p:ph type=\"title\"/></p:nvPr>" : "<p:nvPr/>")}</p:nvSpPr>"
                        + $"<p:spPr>{Frame()}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>{Paint(t.Fill)}{line}</p:spPr>"
                        + $"<p:txBody><a:bodyPr wrap=\"square\" lIns=\"{Mm(t.Padding)}\" tIns=\"{Mm(t.Padding)}\" rIns=\"{Mm(t.Padding)}\" bIns=\"{Mm(t.Padding)}\" anchor=\"t\"><a:noAutofit/></a:bodyPr><a:lstStyle/>"
                        + string.Concat(t.Paragraphs.Select(p => $"<a:p><a:pPr algn=\"{align}\"/>{Runs(p, t.Points, t.Color)}</a:p>")) + "</p:txBody></p:sp>");
                    break;
                case DeckPicture p:
                    shapes.Append($"<p:pic><p:nvPicPr><p:cNvPr id=\"{id++}\" name=\"{X(p.Name)}\" descr=\"{X(p.Description)}\"/><p:cNvPicPr><a:picLocks noChangeAspect=\"1\"/></p:cNvPicPr><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed=\"{relation()}\"/><a:stretch><a:fillRect/></a:stretch></p:blipFill><p:spPr>{Frame()}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr></p:pic>");
                    break;
                case DeckTable t:
                    var heights = t.RowHeights;
                    var edges = string.Concat("LRTB".Select(edge => $"<a:ln{edge} w=\"6350\">{Paint("000000")}</a:ln{edge}>"));
                    string Cell(string text, bool header) => $"<a:tc><a:txBody><a:bodyPr/><a:lstStyle/>{string.Concat(text.Split('\n').Select(l => $"<a:p>{Runs([new(l, header)], t.Points, "000000")}</a:p>"))}</a:txBody>"
                        + $"<a:tcPr marL=\"{Mm(DeckTable.Cell)}\" marR=\"{Mm(DeckTable.Cell)}\" marT=\"{Mm(DeckTable.Cell)}\" marB=\"{Mm(DeckTable.Cell)}\">{edges}{Paint(header ? "E6E6E6" : "FFFFFF")}</a:tcPr></a:tc>";
                    shapes.Append($"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"{id++}\" name=\"{X(t.Name)}\"/><p:cNvGraphicFramePr><a:graphicFrameLocks noGrp=\"1\"/></p:cNvGraphicFramePr><p:nvPr/></p:nvGraphicFramePr>"
                        + $"<p:xfrm><a:off x=\"{Mm(t.X)}\" y=\"{Mm(t.Y)}\"/><a:ext cx=\"{Mm(t.Width)}\" cy=\"{Mm(heights.Sum())}\"/></p:xfrm><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/table\"><a:tbl><a:tblPr{(t.Header ? " firstRow=\"1\"" : "")}/>"
                        + $"<a:tblGrid>{string.Concat(t.Columns.Select(c => $"<a:gridCol w=\"{Mm(c)}\"/>"))}</a:tblGrid>"
                        + string.Concat(t.Rows.Select((row, r) => $"<a:tr h=\"{Mm(heights[r])}\">{string.Concat(row.Select(text => Cell(text, t.Header && r == 0)))}</a:tr>")) + "</a:tbl></a:graphicData></a:graphic></p:graphicFrame>");
                    break;
            }
        }
    }
}

/// <summary>The same slides as a PDF: text stays text, in the standard Helvetica that every reader has.</summary>
public static class SlideDeckPdf
{
    public static void Write(IReadOnlyList<DeckSlide> slides, string path, double width, double height, string title)
    {
        using var file = new MemoryStream(); var offsets = new List<long>();
        void Raw(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        int Object(string head, byte[]? stream = null)
        {
            offsets.Add(file.Position); Raw($"{offsets.Count} 0 obj\n");
            if (stream is null) Raw(head);
            else { Raw(head.Insert(head.Length - 2, $" /Length {stream.Length}") + "\nstream\n"); file.Write(stream); Raw("\nendstream"); }
            Raw("\nendobj\n");
            return offsets.Count;
        }
        Raw("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
        var fonts = new[] { "Helvetica", "Helvetica-Bold" }.Select(name => Object($"<< /Type /Font /Subtype /Type1 /BaseFont /{name} /Encoding /WinAnsiEncoding >>")).ToArray();
        // The page tree is written last; its number is known from what each slide adds.
        var tree = fonts.Length + slides.Sum(s => 2 + s.Items.OfType<DeckPicture>().Count()) + 1;
        var pages = new List<int>();
        foreach (var slide in slides)
        {
            var images = new List<int>();
            foreach (var picture in slide.Items.OfType<DeckPicture>())
            {
                var (w, h, rgb) = DeckPng.Read(picture.Png);
                images.Add(Object($"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode >>", Deflate(rgb)));
            }
            var content = Object("<< /Filter /FlateDecode >>", Deflate(Encoding.Latin1.GetBytes(Content(slide, height))));
            pages.Add(Object($"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 {F(width)} {F(height)}] /Contents {content} 0 R /Resources << /Font << /R {fonts[0]} 0 R /B {fonts[1]} 0 R >> /XObject << {string.Concat(images.Select((n, i) => $"/I{i} {n} 0 R "))}>> >> >>"));
        }
        Object($"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(' ', pages.Select(p => p + " 0 R"))}] >>");
        var catalog = Object($"<< /Type /Catalog /Pages {tree} 0 R >>"); var info = Object($"<< /Title ({Escape(title)}) /Producer (Aetheris) >>");
        var start = file.Position;
        Raw($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n" + string.Concat(offsets.Select(o => $"{o:0000000000} 00000 n \n")));
        Raw($"trailer\n<< /Size {offsets.Count + 1} /Root {catalog} 0 R /Info {info} 0 R >>\nstartxref\n{start}\n%%EOF\n");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, file.ToArray());
    }

    private static string F(double millimetres) => (millimetres * 72 / 25.4).ToString("0.###", CultureInfo.InvariantCulture);
    private static string Rgb(string hex) => string.Join(' ', Enumerable.Range(0, 3).Select(i => (Convert.ToInt32(hex.Substring(2 * i, 2), 16) / 255d).ToString("0.###", CultureInfo.InvariantCulture)));
    private static byte[] Deflate(byte[] data) { using var to = new MemoryStream(); using (var zlib = new ZLibStream(to, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data); return to.ToArray(); }
    /// <summary>WinAnsi, which Latin-1 covers but for a few marks. What it has no sign for is spelled out.</summary>
    private static string Escape(string text) => string.Concat(text.Select(c => c switch
    {
        '\\' or '(' or ')' => "\\" + c, '–' => "\\226", '—' => "\\227", '‘' => "\\221", '’' => "\\222", '“' => "\\223", '”' => "\\224", '•' => "\\225", '…' => "\\205",
        '≤' => "<=", '≥' => ">=", 'Ø' => "Ø", '⌀' => "Ø", '→' => "->", '−' => "-", <= 'ÿ' => c.ToString(), _ => "?"
    }));

    private static string Content(DeckSlide slide, double height)
    {
        var page = new StringBuilder(); var image = 0;
        string Y(double y) => F(height - y);
        void Words(IReadOnlyList<IReadOnlyList<DeckRun>> paragraphs, double x, double y, double width, double points, string color, bool centered, bool right)
        {
            foreach (var line in paragraphs.SelectMany(p => DeckFont.Wrap(p, width, points)))
            {
                var length = line.Sum(r => DeckFont.Width(r.Text, r.Bold, points));
                var at = x + (centered ? (width - length) / 2 : right ? width - length : 0);
                foreach (var run in line)
                {
                    page.Append($"BT /{(run.Bold ? 'B' : 'R')} {points.ToString("0.##", CultureInfo.InvariantCulture)} Tf {Rgb(run.Color ?? color)} rg {F(at)} {Y(y + points * 0.95 * 25.4 / 72)} Td ({Escape(run.Text)}) Tj ET\n");
                    at += DeckFont.Width(run.Text, run.Bold, points);
                }
                y += DeckFont.LineHeight(points);
            }
        }
        void Box(double x, double y, double w, double h, string? fill, string? border, double thickness)
        {
            if (fill is not null) page.Append($"{Rgb(fill)} rg {F(x)} {Y(y + h)} {F(w)} {F(h)} re f\n");
            if (border is not null) page.Append($"{Rgb(border)} RG {F(thickness)} w {F(x)} {Y(y + h)} {F(w)} {F(h)} re S\n");
        }
        foreach (var item in slide.Items)
            switch (item)
            {
                case DeckPicture p: page.Append($"q {F(p.Width)} 0 0 {F(p.Height)} {F(p.X)} {Y(p.Y + p.Height)} cm /I{image++} Do Q\n"); break;
                case DeckShape { Round: false } s: Box(s.X, s.Y, s.Width, s.Height, s.Fill, s.Border, s.Thickness); break;
                case DeckShape s:
                    const double k = 0.5522847498; var (cx, cy, rx, ry) = (s.X + s.Width / 2, s.Y + s.Height / 2, s.Width / 2, s.Height / 2);
                    var path = $"{F(cx + rx)} {Y(cy)} m " + string.Concat(new[] { (1, 0, 0, -1), (0, -1, -1, 0), (-1, 0, 0, 1), (0, 1, 1, 0) }.Select(q =>
                        $"{F(cx + rx * (q.Item1 + k * q.Item3))} {Y(cy + ry * (q.Item2 + k * q.Item4))} {F(cx + rx * (q.Item3 + k * q.Item1))} {Y(cy + ry * (q.Item4 + k * q.Item2))} {F(cx + rx * q.Item3)} {Y(cy + ry * q.Item4)} c "));
                    if (s.Fill is not null) page.Append($"{Rgb(s.Fill)} rg {path} f\n");
                    if (s.Border is not null) page.Append($"{Rgb(s.Border)} RG {F(s.Thickness)} w {path} s\n");
                    break;
                case DeckStroke s:
                    page.Append($"{Rgb(s.Color)} RG {F(s.Thickness)} w {(s.Dashed ? "[4 3] 0 d" : "[] 0 d")} {F(s.X1)} {Y(s.Y1)} m {F(s.X2)} {Y(s.Y2)} l S [] 0 d\n");
                    if (!s.Arrow) break;
                    var (dx, dy) = (s.X2 - s.X1, s.Y2 - s.Y1); var length = double.Max(1e-9, double.Hypot(dx, dy)); (dx, dy) = (dx / length, dy / length); var size = 2.2 + 2 * s.Thickness;
                    page.Append($"{Rgb(s.Color)} rg {F(s.X2)} {Y(s.Y2)} m {F(s.X2 - size * dx + size * .4 * dy)} {Y(s.Y2 - size * dy - size * .4 * dx)} l {F(s.X2 - size * dx - size * .4 * dy)} {Y(s.Y2 - size * dy + size * .4 * dx)} l f\n");
                    break;
                case DeckText t:
                    Box(t.X, t.Y, t.Width, t.Height, t.Fill, t.Border, .35);
                    Words(t.Paragraphs, t.X + t.Padding, t.Y + t.Padding, t.Width - 2 * t.Padding, t.Points, t.Color, t.Centered, t.Right);
                    break;
                case DeckTable t:
                    var y = t.Y; var heights = t.RowHeights;
                    for (var r = 0; r < t.Rows.Count; r++)
                    {
                        var x = t.X; var header = t.Header && r == 0;
                        for (var c = 0; c < t.Columns.Count; c++)
                        {
                            Box(x, y, t.Columns[c], heights[r], header ? "E6E6E6" : null, "000000", .18);
                            Words(t.Rows[r][c].Split('\n').Select(line => (IReadOnlyList<DeckRun>)[new DeckRun(line, header)]).ToArray(), x + DeckTable.Cell, y + DeckTable.Cell, t.Columns[c] - 2 * DeckTable.Cell, t.Points, "000000", false, false);
                            x += t.Columns[c];
                        }
                        y += heights[r];
                    }
                    break;
            }
        return page.ToString();
    }
}

/// <summary>PNG, 8 bits of red, green and blue.</summary>
public static class DeckPng
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static byte[] Write(int width, int height, byte[] rgb)
    {
        // Each row as its difference from the one above: a shaded picture is mostly smooth, and that packs small.
        var stride = 3 * width; var rows = new byte[height * (stride + 1)];
        for (var y = 0; y < height; y++)
        {
            rows[y * (stride + 1)] = 2;
            for (var i = 0; i < stride; i++) rows[y * (stride + 1) + 1 + i] = (byte)(rgb[y * stride + i] - (y == 0 ? 0 : rgb[(y - 1) * stride + i]));
        }
        using var packed = new MemoryStream(); using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(rows);
        using var file = new MemoryStream(); file.Write(Signature);
        byte[] Big(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
        void Chunk(string kind, byte[] data)
        {
            byte[] body = [.. Encoding.ASCII.GetBytes(kind), .. data];
            file.Write(Big(data.Length)); file.Write(body); file.Write(Big(unchecked((int)Crc(body))));
        }
        Chunk("IHDR", [.. Big(width), .. Big(height), 8, 2, 0, 0, 0]); Chunk("IDAT", packed.ToArray()); Chunk("IEND", []);
        return file.ToArray();
    }

    /// <summary>Reads back what <see cref="Write"/> made.</summary>
    internal static (int Width, int Height, byte[] Rgb) Read(byte[] png)
    {
        int Big(int at) => png[at] << 24 | png[at + 1] << 16 | png[at + 2] << 8 | png[at + 3];
        var (width, height) = (Big(16), Big(20)); var length = Big(33);
        using var zlib = new ZLibStream(new MemoryStream(png, 41, length), CompressionMode.Decompress);
        var stride = 3 * width; var rgb = new byte[stride * height]; var row = new byte[stride + 1];
        for (var y = 0; y < height; y++)
        {
            zlib.ReadExactly(row);
            for (var i = 0; i < stride; i++) rgb[y * stride + i] = (byte)(row[i + 1] + (y == 0 ? 0 : rgb[(y - 1) * stride + i]));
        }
        return (width, height, rgb);
    }

    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n => { var c = (uint)n; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xedb88320u ^ c >> 1 : c >> 1; return c; }).ToArray();
    private static uint Crc(byte[] data) { var c = 0xffffffffu; foreach (var b in data) c = Table[(c ^ b) & 255] ^ c >> 8; return ~c; }
}
