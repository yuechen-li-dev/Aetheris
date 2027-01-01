using System.Globalization;
using System.Text;

namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>A layer: its AutoCAD color index, and CONTINUOUS, HIDDEN or CENTER lines.</summary>
public sealed record DxfLayer(string Name, int Color, string LineType = "CONTINUOUS");

/// <summary>ASCII DXF R12 in millimetres, the version every CAD and CAM program reads. Y points up.</summary>
public sealed class DxfWriter
{
    private const string Style = "AETHERIS";
    private static readonly (string Name, string Looks, double[] Dashes)[] LineTypes =
        [("CONTINUOUS", "Solid line", []), ("HIDDEN", "__ __ __ __", [1.76, -1.06]), ("CENTER", "____ _ ____ _", [6, -1.2, 1.2, -1.2])];
    private readonly StringBuilder entities = new();
    private readonly IReadOnlyList<DxfLayer> layers;
    private double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

    public DxfWriter(IReadOnlyList<DxfLayer> layers) => this.layers = layers;

    public void Line(string layer, double x1, double y1, double x2, double y2) { Open("LINE", layer); At(10, x1, y1); At(11, x2, y2); }

    public void Circle(string layer, double x, double y, double radius)
    { Open("CIRCLE", layer); At(10, x, y); Number(entities, 40, radius); Reach(x - radius, y - radius); Reach(x + radius, y + radius); }

    /// <summary>An arc from one angle, counterclockwise for a positive sweep; radians.</summary>
    public void Arc(string layer, double x, double y, double radius, double start, double sweep)
    {
        if (sweep < 0) (start, sweep) = (start + sweep, -sweep);
        static double Degrees(double a) { var d = a * 180 / Math.PI % 360; return d < 0 ? d + 360 : d; }
        Open("ARC", layer); At(10, x, y); Number(entities, 40, radius); Number(entities, 50, Degrees(start)); Number(entities, 51, Degrees(start + sweep));
        foreach (var a in new[] { start, start + sweep / 2, start + sweep }) Reach(x + radius * Math.Cos(a), y + radius * Math.Sin(a));
    }

    public void Path(string layer, IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 2) return;
        if (points.Count == 2) { Line(layer, points[0].X, points[0].Y, points[1].X, points[1].Y); return; }
        Open("POLYLINE", layer); Put(entities, 66, "1"); Number(entities, 10, 0); Number(entities, 20, 0); Number(entities, 30, 0); Put(entities, 70, "0");
        foreach (var (x, y) in points) { Open("VERTEX", layer); At(10, x, y); }
        Open("SEQEND", layer);
    }

    /// <param name="height">Height of a capital letter.</param>
    public void Text(string layer, double x, double y, string value, double height, double degrees = 0)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        Open("TEXT", layer); At(10, x, y); Number(entities, 40, height); Put(entities, 1, Escape(value)); if (degrees != 0) Number(entities, 50, degrees); Put(entities, 7, Style);
    }

    public override string ToString()
    {
        var text = new StringBuilder(entities.Length + 4096); var none = minX > maxX;
        void P(int code, string value) => Put(text, code, value);
        void N(int code, double value) => Number(text, code, value);
        P(0, "SECTION"); P(2, "HEADER"); P(9, "$ACADVER"); P(1, "AC1009"); P(9, "$INSUNITS"); P(70, "4"); P(9, "$MEASUREMENT"); P(70, "1");
        P(9, "$EXTMIN"); N(10, none ? 0 : minX); N(20, none ? 0 : minY); N(30, 0); P(9, "$EXTMAX"); N(10, none ? 0 : maxX); N(20, none ? 0 : maxY); N(30, 0); P(0, "ENDSEC");
        P(0, "SECTION"); P(2, "TABLES"); P(0, "TABLE"); P(2, "LTYPE"); P(70, Count(LineTypes.Length));
        foreach (var (name, looks, dashes) in LineTypes)
        {
            P(0, "LTYPE"); P(2, name); P(70, "0"); P(3, looks); P(72, "65"); P(73, Count(dashes.Length)); N(40, dashes.Sum(Math.Abs));
            foreach (var dash in dashes) N(49, dash);
        }
        P(0, "ENDTAB"); P(0, "TABLE"); P(2, "LAYER"); P(70, Count(layers.Count));
        foreach (var layer in layers) { P(0, "LAYER"); P(2, layer.Name); P(70, "0"); P(62, Count(layer.Color)); P(6, layer.LineType); }
        P(0, "ENDTAB"); P(0, "TABLE"); P(2, "STYLE"); P(70, "1"); P(0, "STYLE"); P(2, Style); P(70, "0"); N(40, 0); N(41, 1); N(50, 0); P(71, "0"); N(42, 2.5); P(3, "arial.ttf"); P(4, "");
        P(0, "ENDTAB"); P(0, "ENDSEC"); P(0, "SECTION"); P(2, "ENTITIES"); text.Append(entities); P(0, "ENDSEC"); P(0, "EOF");
        return text.ToString();
    }

    // R12 text is ASCII. The three drafting signs have control codes; anything else is written by its code point.
    internal static string Escape(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (var c in value.ReplaceLineEndings(" "))
            text.Append(c switch { 'Ø' or '⌀' or 'ø' => "%%c", '°' => "%%d", '±' => "%%p", '%' => "%%%", >= ' ' and <= '~' => c.ToString(), _ => $"\\U+{(int)c:X4}" });
        return text.ToString();
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static void Put(StringBuilder text, int code, string value) => text.Append(code).Append("\r\n").Append(value).Append("\r\n");
    private static void Number(StringBuilder text, int code, double value) => Put(text, code, value.ToString("0.0#####", CultureInfo.InvariantCulture));
    private void Open(string entity, string layer) { Put(entities, 0, entity); Put(entities, 8, layer); }
    private void At(int code, double x, double y) { Number(entities, code, x); Number(entities, code + 10, y); Number(entities, code + 20, 0); Reach(x, y); }
    private void Reach(double x, double y) { minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }
}
