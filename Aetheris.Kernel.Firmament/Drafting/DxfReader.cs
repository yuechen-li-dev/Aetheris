using System.Globalization;

namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>A drawing read from a text DXF file.</summary>
/// <param name="Sheet">The drawing, or null when the file itself cannot be read.</param>
/// <param name="Unit">Millimetres in the file's own unit; null when it does not state one.</param>
/// <param name="Layers">The layers that hold something.</param>
public sealed record DxfDrawing(Sheet? Sheet, double? Unit, IReadOnlyList<string> Layers, string? Problem);

/// <summary>Reads model space of a text DXF: lines, arcs, circles, polylines, dimensions and tolerance frames. The layout of the file is
/// pairs of lines, a group code and its value, described in Autodesk's DXF Reference.</summary>
public static class DxfReader
{
    private readonly record struct Pair(int Code, string Value);
    private sealed class Item(string type)
    {
        public string Type => type;
        public List<Pair> Pairs { get; } = [];
        public string? Text(int code) => Pairs.FirstOrDefault(p => p.Code == code) is { Value: not null } p ? p.Value : null;
        public double Number(int code, double otherwise = 0) => Text(code) is { } t && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : otherwise;
        public int Whole(int code) => (int)Number(code);
        public bool Has(int code) => Pairs.Any(p => p.Code == code);
    }

    /// <param name="layer">Read this layer only.</param>
    /// <param name="unit">Millimetres in a unit, for a file that does not say.</param>
    /// <param name="outlineOnly">Take the shape and leave dimensions alone.</param>
    public static DxfDrawing Read(string text, string? layer = null, double? unit = null, bool outlineOnly = false)
    {
        static DxfDrawing Bad(string why) => new(null, null, [], why);
        if (text.StartsWith("AutoCAD Binary DXF", StringComparison.Ordinal)) return Bad("This is a binary DXF. Save it as a text (ASCII) DXF.");
        if (text.StartsWith("AC10", StringComparison.Ordinal)) return Bad("This is a DWG file. Save it as DXF.");
        if (Split(text) is not { } pairs) return Bad("This is not a DXF file: its lines are not pairs of a group code and a value.");

        var sections = Sections(pairs);
        if (!sections.TryGetValue("ENTITIES", out var body)) return Bad("The DXF has no ENTITIES section, so it holds no drawing.");
        var stated = sections.TryGetValue("HEADER", out var header) ? Millimetres(Variable(header, "$INSUNITS")) : null;
        var tables = Items(sections.GetValueOrDefault("TABLES") ?? []);
        var layers = tables.Where(t => t.Type == "LAYER").GroupBy(t => t.Text(2) ?? "", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var styles = tables.Where(t => t.Type == "DIMSTYLE").GroupBy(t => t.Text(2) ?? "", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        bool Hidden(string name) => layers.TryGetValue(name, out var l) && (l.Whole(62) < 0 || (l.Whole(70) & 1) != 0);

        var items = Items(body); var millimetres = stated ?? unit ?? 1; var sheet = new SheetBuilder(outlineOnly); var used = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        // Handles are the file's own names. A file without them (R12) is numbered in order.
        var numbered = items.Select((item, i) => (Item: item, Index: i, Id: item.Text(5) ?? "#" + (i + 1)))
            .Where(e => e.Item.Type is not ("VERTEX" or "SEQEND") && e.Item.Whole(67) == 0 && e.Item.Whole(60) == 0)
            .Select(e => (e.Item, e.Index, e.Id, Layer: e.Item.Text(8) ?? "0")).ToArray();
        foreach (var e in numbered) if (!Hidden(e.Layer)) used.Add(e.Layer);
        if (layer is not null && !used.Contains(layer)) return new(null, stated, [.. used], $"There is nothing to read on layer '{layer}'. The drawing uses {string.Join(", ", used.Select(l => $"'{l}'"))}.");
        foreach (var (item, index, id, on) in numbered.OrderBy(e => long.TryParse(e.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : e.Index))
        {
            if (Hidden(on) || layer is not null && !on.Equals(layer, StringComparison.OrdinalIgnoreCase)) continue;
            if (item.Type is "LINE" or "ARC" or "CIRCLE" or "LWPOLYLINE" or "POLYLINE" or "ELLIPSE" or "SPLINE")
            {
                var type = item.Text(6) is { } own && !own.Equals("BYLAYER", StringComparison.OrdinalIgnoreCase) ? own.Equals("BYBLOCK", StringComparison.OrdinalIgnoreCase) ? null : own
                    : layers.GetValueOrDefault(on)?.Text(6);
                if (!sheet.Solid(type, id)) continue;
            }
            // Most curves are drawn in a plane of their own. Facing down it is mirrored; at any other angle it is not a plan view.
            var up = item.Number(230, 1); var level = Math.Abs(Math.Abs(up) - 1) < 1e-9; var turn = up < 0 ? -1 : 1;
            P2 Local(double x, double y) => new(turn * x, y);
            P2 World(int code) => new(item.Number(code), item.Number(code + 10));
            switch (item.Type)
            {
                case "LINE":
                    if (Math.Abs(item.Number(31) - item.Number(30)) * millimetres > 1e-4) sheet.Unread("A tilted line", id);
                    else sheet.Add(new Stroke(id, World(10), World(11)));
                    break;
                case "ARC" when level:
                {
                    var (cx, cy, r) = (item.Number(10), item.Number(20), item.Number(40)); var (a, b) = (item.Number(50) * Math.PI / 180, item.Number(51) * Math.PI / 180);
                    var sweep = b - a; while (sweep <= 1e-12) sweep += 2 * Math.PI; while (sweep > 2 * Math.PI) sweep -= 2 * Math.PI;
                    if (sweep > 2 * Math.PI - 1e-9) { sheet.Add(new Ring(id, Local(cx, cy), r)); break; }
                    sheet.Add(new Stroke(id, Local(cx + r * Math.Cos(a), cy + r * Math.Sin(a)), Local(cx + r * Math.Cos(b), cy + r * Math.Sin(b)), turn * Math.Tan(sweep / 4)));
                    break;
                }
                case "CIRCLE" when level: sheet.Add(new Ring(id, Local(item.Number(10), item.Number(20)), item.Number(40))); break;
                case "LWPOLYLINE" when level:
                {
                    var points = new List<(P2 At, double Bulge)>(); double x = 0;
                    foreach (var p in item.Pairs)
                        if (p.Code == 10) x = Value(p); else if (p.Code == 20) points.Add((Local(x, Value(p)), 0)); else if (p.Code == 42 && points.Count > 0) points[^1] = (points[^1].At, turn * Value(p));
                    sheet.AddRun(id, points, (item.Whole(70) & 1) != 0, millimetres); break;
                }
                case "POLYLINE" when level && (item.Whole(70) & ~(1 | 128)) == 0:
                    sheet.AddRun(id, [.. items.Skip(index + 1).TakeWhile(v => v.Type == "VERTEX").Select(v => (Local(v.Number(10), v.Number(20)), turn * v.Number(42)))], (item.Whole(70) & 1) != 0, millimetres); break;
                case "DIMENSION": Dimension(sheet, item, id, World, styles.GetValueOrDefault(item.Text(3) ?? "")); break;
                case "TOLERANCE": sheet.AddFrame(id, item.Text(1) ?? ""); break;
                case "LEADER": if (item.Text(340) is { } frame && item.Has(10)) sheet.AddLeader(frame, World(10)); break;
                case "INSERT": sheet.Block(id); break;
                case "MULTILEADER": if (!outlineOnly) sheet.PassOver("A multileader is not read. A tolerance frame needs a plain leader (QLEADER) so far.", id); break;
                case "TEXT" or "MTEXT" or "ATTRIB" or "ATTDEF" or "HATCH" or "POINT" or "XLINE" or "RAY" or "VIEWPORT" or "WIPEOUT" or "IMAGE" or "ACAD_TABLE" or "OLE2FRAME" or "OLEFRAME": break;
                case "ELLIPSE" or "SPLINE" or "MLINE" or "REGION" or "3DSOLID" or "BODY" or "SURFACE" or "ARC" or "CIRCLE" or "LWPOLYLINE" or "POLYLINE" or "SOLID" or "TRACE" or "3DFACE" or "MESH":
                    sheet.Unread((level ? item.Type == "ELLIPSE" ? "An " : "A " : "A tilted ") + item.Type.ToLowerInvariant(), id); break;
                default: sheet.PassOver($"A {item.Type} object is not read.", id); break;
            }
        }
        return new(sheet.Build(millimetres), stated, [.. used], null);
    }

    private static void Dimension(SheetBuilder sheet, Item item, string id, Func<int, P2> at, Item? style)
    {
        // An override on the dimension itself wins over its style.
        var own = new Dictionary<int, double>(); var pairs = item.Pairs; var start = pairs.FindIndex(p => p is { Code: 1000, Value: "DSTYLE" });
        for (var i = start + 2; start >= 0 && i + 1 < pairs.Count && pairs[i].Code == 1070; i += 2) own[(int)Value(pairs[i])] = Value(pairs[i + 1]);
        double Setting(int code, double otherwise) => own.TryGetValue(code, out var v) ? v : style?.Number(code, otherwise) ?? otherwise;
        var shows = Setting(71, 0) != 0 || Setting(72, 0) != 0; double? plus = shows ? Setting(47, 0) : null, minus = shows ? Setting(48, 0) : null;
        var factor = Setting(144, 1) is > 0 and var f ? f : 1; var boxed = Setting(147, 1) < 0; var text = item.Text(1) ?? "";
        Size Sized(SizeKind kind, P2 from, P2 to, double angle = 0) => new(id, kind, from, to, angle, text, plus, minus, factor, boxed);
        switch (item.Whole(70) & 7)
        {
            case 0: sheet.Add(Sized(SizeKind.Linear, at(13), at(14), item.Number(50) * Math.PI / 180)); break;
            case 1: var run = at(14) - at(13); sheet.Add(Sized(SizeKind.Linear, at(13), at(14), Math.Atan2(run.Y, run.X))); break;
            case 3: sheet.Add(Sized(SizeKind.Diameter, (at(10) + at(15)) * 0.5, at(15))); break;
            case 4: sheet.Add(Sized(SizeKind.Radius, at(10), at(15))); break;
            default: sheet.OtherDimension((item.Whole(70) & 7) == 6 ? "ordinate dimension" : "angular dimension", id); break;
        }
    }

    // ---- the file ----------------------------------------------------------------------------------------------

    private static double Value(Pair p) => double.TryParse(p.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static List<Pair>? Split(string text)
    {
        var pairs = new List<Pair>(); using var reader = new StringReader(text);
        while (reader.ReadLine() is { } code)
        {
            if (code.Trim().Length == 0 && pairs.Count > 0 && pairs[^1] is { Code: 0, Value: "EOF" }) break;
            if (!int.TryParse(code.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) || reader.ReadLine() is not { } value) return null;
            // Spaces matter only in text.
            if (number != 999) pairs.Add(new(number, number == 1 ? value : value.Trim()));
        }
        return pairs.Count == 0 ? null : pairs;
    }

    private static Dictionary<string, List<Pair>> Sections(List<Pair> pairs)
    {
        var sections = new Dictionary<string, List<Pair>>(StringComparer.OrdinalIgnoreCase); List<Pair>? current = null;
        for (var i = 0; i < pairs.Count; i++)
            if (pairs[i] is { Code: 0, Value: "SECTION" } && i + 1 < pairs.Count) sections[pairs[++i].Value] = current = [];
            else if (pairs[i] is { Code: 0, Value: "ENDSEC" }) current = null;
            else current?.Add(pairs[i]);
        return sections;
    }

    private static List<Item> Items(List<Pair> pairs)
    {
        var items = new List<Item>();
        foreach (var p in pairs) if (p.Code == 0) items.Add(new(p.Value)); else if (items.Count > 0) items[^1].Pairs.Add(p);
        return items;
    }

    private static int Variable(List<Pair> header, string name) =>
        header.FindIndex(p => p.Code == 9 && p.Value == name) is >= 0 and var i && i + 1 < header.Count ? (int)Value(header[i + 1]) : 0;

    private static double? Millimetres(int unit) => unit switch
    {
        1 => 25.4, 2 => 304.8, 4 => 1, 5 => 10, 6 => 1000, 8 => 0.0000254, 9 => 0.0254, 10 => 914.4, 13 => 0.001, 14 => 100, _ => null,
    };
}
