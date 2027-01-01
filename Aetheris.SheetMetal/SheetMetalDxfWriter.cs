using System.Globalization;
using System.Text;
using Aetheris.Kernel.Firmament.Drafting;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.SheetMetal;

/// <summary>
/// The flat blank at true size for a laser, waterjet or punch. CUT holds each closed contour once, as true lines, arcs and
/// circles; bend lines and their labels are on layers of their own, so a shop can cut one layer and read the others.
/// </summary>
public static class SheetMetalDxfWriter
{
    private static readonly DxfLayer[] Layers = [new("CUT", 7), new("BEND_UP", 3, "HIDDEN"), new("BEND_DOWN", 1, "HIDDEN"), new("BEND", 6, "HIDDEN"), new("NOTES", 8)];

    /// <exception cref="InvalidOperationException">The flat has no exact outline, so there is nothing a shop could cut.</exception>
    public static string Render(SheetMetalPartIr part, SheetMetalFlatPatternIr flat)
    {
        if (flat.ExactBlankContour is null) throw new InvalidOperationException("sheetmetal-dxf-no-exact-outline: this flat pattern has no exact outline to cut.");
        var blank = SheetMetalFabricationArtifacts.Create(part, flat); var dxf = new DxfWriter(Layers);
        foreach (var loop in blank.InnerCutContours.Append(blank.OuterCutContour)) foreach (var segment in loop.Segments)
            switch (segment.Geometry)
            {
                case LineArcLineSegment2D line: dxf.Line("CUT", line.Start.X, line.Start.Y, line.End.X, line.End.Y); break;
                case LineArcCircularArc2D arc: dxf.Arc("CUT", arc.Center.X, arc.Center.Y, arc.Radius, arc.StartAngleRadians, arc.SweepAngleRadians); break;
                case LineArcFullCircle2D circle: dxf.Circle("CUT", circle.Center.X, circle.Center.Y, circle.Radius); break;
                default: throw new InvalidOperationException($"sheetmetal-dxf-curve-unsupported: {segment.Geometry.GetType().Name}.");
            }
        static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        foreach (var bend in flat.BendLines.OrderBy(b => b.BendId, StringComparer.Ordinal))
        {
            dxf.Line(bend.Direction switch { SheetBendDirection.Up => "BEND_UP", SheetBendDirection.Down => "BEND_DOWN", _ => "BEND" }, bend.Start.X, bend.Start.Y, bend.End.X, bend.End.Y);
            var (dx, dy) = (bend.End.X - bend.Start.X, bend.End.Y - bend.Start.Y); if (dx < -1e-9 || Math.Abs(dx) <= 1e-9 && dy < 0) (dx, dy) = (-dx, -dy);
            var length = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1e-9); var turn = Math.Atan2(dy, dx) * 180 / Math.PI;
            dxf.Text("NOTES", (bend.Start.X + bend.End.X) / 2 - dy / length, (bend.Start.Y + bend.End.Y) / 2 + dx / length,
                $"{bend.Direction.ToString().ToUpperInvariant()} {N(bend.BendAngleRadians * 180 / Math.PI)}° R{N(bend.InsideRadius)}", 2.5, turn);
        }
        if (flat.Bounds is { } b) dxf.Text("NOTES", b.MinX, b.MinY - 6, $"{part.StableId}  T {N(flat.BendLines.FirstOrDefault()?.Thickness ?? part.Thickness)} mm  {part.Material ?? "MATERIAL NOT STATED"}  K {N(flat.Policy.KFactor)}", 2.5);
        return dxf.ToString();
    }

    public static void Write(string path, SheetMetalPartIr part, SheetMetalFlatPatternIr flat)
    {
        var text = Render(part, flat); var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, text, Encoding.ASCII);
    }
}
