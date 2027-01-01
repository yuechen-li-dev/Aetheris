using System.Globalization;
using System.Text;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Decompile;

/// <summary>
/// Landmarks as Concept Structs: construction geometry that a model is written against and that never becomes material. What was
/// measured is in the values. What is only noticed, such as a reflection, is in a comment that starts with "maybe".
/// </summary>
public static class LandmarkWriter
{
    private static readonly string[] Sketch = ["YZ", "XZ", "XY"];

    public static string Write(PartLandmarks part, string source, int faces)
    {
        var text = new StringBuilder(); var c = CultureInfo.InvariantCulture;
        void Line(string line = "") => text.Append(line).Append('\n');
        var (low, high) = (part.Survey.Minimum, part.Survey.Maximum);
        Line($"// Landmarks of {source}, {faces} faces. Construction geometry only: nothing here becomes material.");
        Line($"// Size {N(high.X - low.X)} x {N(high.Y - low.Y)} x {N(high.Z - low.Z)} mm, from ({N(low.X)}, {N(low.Y)}, {N(low.Z)}) to ({N(high.X)}, {N(high.Y)}, {N(high.Z)}).");
        foreach (var (axis, station, matched, of) in part.Mirrors.Where(m => m.Matched >= .9 * m.Of))
            Line($"// maybe symmetric across {"XYZ"[axis]} = {N(station)}: {matched} of {of} faces repeat.");
        for (var a = 2; a >= 0; a--)
        {
            var levels = part.Survey.Planes.Where(p => double.Abs(PartLandmarks.Along(p.Normal, a)) > 1 - 1e-9).Select(p => double.Round(PartLandmarks.Along(p.Inside, a), 3)).Distinct().Order().ToArray();
            if (levels.Length > 0) Line($"// Flat faces at {"XYZ"[a]}: {string.Join(", ", levels.Select(N))}");
        }
        Line($"// Corners are where the walls would meet with their rounds taken off. Ordered from the largest footprint down.");

        foreach (var block in part.Blocks)
        {
            var z = "XYZ"[block.Axis]; var drafts = block.Walls.Select(w => double.Round(w.Draft, 3)).ToArray(); var main = drafts.GroupBy(d => d).MaxBy(g => g.Count())!.Key;
            Line();
            Line($"Concept Struct {block.Name} on {Sketch[block.Axis]} {{");
            Line($"    // {(block.Material ? "MATERIAL inside this outline" : "EMPTY inside this outline")}, drawn at {z} = {N(block.Station)}."
                + (double.Abs(main) < 1e-3 ? " Walls are square." : $" Walls lean {N(double.Abs(main))} deg; the outline gets {((main > 0) == block.Material ? "smaller" : "larger")} toward +{z}."));
            if (drafts.Any(d => double.Abs(d - main) > .01))
                Line($"    // Except: {string.Join(", ", drafts.Select((d, i) => (d, i)).Where(x => double.Abs(x.d - main) > .01).Select(x => $"side {Side(x.i, drafts.Length)} leans {N(double.Abs(x.d))}"))}.");
            foreach (var cap in block.Caps)
                Line(cap.TiltDegrees < 1e-6 ? $"    // Ends at {z} = {N(cap.Station)}{(cap.Round is { } r ? $", R{N(r)} round along the walls" : "")}."
                    : $"    // Ends on a flat tilted {N(cap.TiltDegrees)} deg through ({N(cap.At.X)}, {N(cap.At.Y)}, {N(cap.At.Z)}), outward normal [{U(cap.Normal.X)}, {U(cap.Normal.Y)}, {U(cap.Normal.Z)}]{(cap.Round is { } q ? $", R{N(q)} round along the walls" : "")}.");
            if (block.Offset is { } offset) Line($"    // maybe a {(block.Material ? "fill" : "hollow")}: all {offset.Walls} flat walls run {N(offset.Distance)} mm from the walls of {offset.From}.");
            if (block.Mirror is { } mirror) Line($"    // maybe the reflection of {mirror.Of} across {"XYZ"[mirror.Axis]} = {N(mirror.Station)}.");
            var radii = block.Radii;
            if (radii.Any(r => r.HasValue))
                Line(radii.All(r => r.HasValue && double.Abs(r.Value - radii[0]!.Value) < 5e-3) ? $"    // Corner rounds: all R{N(radii[0]!.Value)}."
                    : $"    // Corner rounds: {string.Join(", ", radii.Select((r, i) => (r, i)).Where(x => x.r.HasValue).GroupBy(x => double.Round(x.r!.Value, 2)).Select(g => $"R{N(g.Key)} at {string.Join(" ", g.Select(x => x.i + 1))}"))}; the others are sharp.");
            if (block.Walls.All(w => w.Arc is null))
            {
                Line($"    Polygon2 {block.Name}Outline {{");
                Line("        points: [");
                for (var i = 0; i < block.Corners.Count; i += 4)
                    Line("            " + string.Join(", ", block.Corners.Skip(i).Take(4).Select(p => $"[{N(p.X)}mm, {N(p.Y)}mm]")) + (i + 4 < block.Corners.Count ? "," : ""));
                Line("        ]");
                Line("    }");
            }
            else
            {
                for (var i = 0; i < block.Corners.Count; i++) Line($"    Point2 {block.Name}P{i + 1} {{ position: [{N(block.Corners[i].X)}mm, {N(block.Corners[i].Y)}mm] }}");
                // Arc2 runs counter-clockwise.
                var turning = Area(block.Corners) > 0;
                for (var i = 0; i < block.Walls.Count; i++)
                {
                    var (from, to) = ((i + block.Corners.Count - 1) % block.Corners.Count + 1, i + 1);
                    if (block.Walls[i].Arc is not { } arc) { Line($"    Line2 {block.Name}S{i + 1} {{ from: {block.Name}P{from}; to: {block.Name}P{to} }}"); continue; }
                    var (u, v) = PartLandmarks.Across(block.Axis);
                    Line($"    Point2 {block.Name}C{i + 1} {{ position: [{N(PartLandmarks.Along(arc.Center, u))}mm, {N(PartLandmarks.Along(arc.Center, v))}mm] }}");
                    Line($"    Arc2 {block.Name}S{i + 1} {{ center: {block.Name}C{i + 1}; from: {block.Name}P{(turning ? from : to)}; to: {block.Name}P{(turning ? to : from)} }} // R{N(arc.Radius)}");
                }
            }
            Line("}");
        }

        foreach (var oval in part.Ovals)
        {
            Line(); Line($"Concept Struct {oval.Name} on {Sketch[oval.Axis]} {{");
            Line($"    // Ellipse at {"XYZ"[oval.Axis]} = {N(oval.Station)}, half axes {N(oval.HalfU)} x {N(oval.HalfV)} (fits to {oval.FitError.ToString("G2", c)} mm). Its wall leans {N(oval.Draft)} deg.");
            Line($"    Point2 {oval.Name}Center {{ position: [{N(oval.Center.X)}mm, {N(oval.Center.Y)}mm] }}"); Line("}");
        }
        foreach (var same in part.Turned.GroupBy(t => (t.Name, t.Axis, D: double.Round(t.CapDiameter, 2), S: double.Round(t.CapStation, 3), A: double.Round(t.Draft, 2), t.Inside)))
        {
            var (u, v) = PartLandmarks.Across(same.Key.Axis); var z = "XYZ"[same.Key.Axis];
            Line(); Line($"Concept Struct {same.First().Name} {{");
            Line($"    // {same.Count()}X round {(same.Key.Inside ? "recess" : "boss")}, dia {N(same.Key.D)} at its flat end {z} = {N(same.Key.S)}{(same.Key.A > .001 ? $", wall leans {N(same.Key.A)} deg" : "")}. Sites are ({(same.Key.Axis == 0 ? "Y, Z" : same.Key.Axis == 1 ? "X, Z" : "X, Y")}).");
            Sites(same.Select(t => (PartLandmarks.Along(t.Center, u), PartLandmarks.Along(t.Center, v)))); Line("}");
        }
        foreach (var (name, kind, type) in part.Holes)
        {
            var first = type.First(); var axis = Enumerable.Range(0, 3).FirstOrDefault(a => double.Abs(PartLandmarks.Along(first.Direction, a)) > 1 - 1e-9, -1);
            Line(); Line($"Concept Struct {name} {{");
            Line($"    // {type.Count}X {kind}.{(axis < 0 ? "" : $" Sites are ({(axis == 0 ? "Y, Z" : axis == 1 ? "X, Z" : "X, Y")}).")}");
            if (axis < 0) foreach (var (h, i) in type.Select((h, i) => (h, i))) Line($"    Point3 M{i + 1} {{ position: [{N(h.Mouth.X)}mm, {N(h.Mouth.Y)}mm, {N(h.Mouth.Z)}mm] }}");
            else
            {
                var (u, v) = PartLandmarks.Across(axis); var at = type.Select(h => (X: PartLandmarks.Along(h.Mouth, u), Y: PartLandmarks.Along(h.Mouth, v))).ToArray();
                // A row that keeps its distance from an outline was most likely laid out from it, and has to move with it.
                var followed = part.Blocks.Where(b => b.Axis == axis && at.Length > 2 && b.Walls.All(w => w.Arc is null)).Select(block =>
                {
                    var reach = at.Select(p => FromOutline(p, block.Corners)).ToArray(); var usual = reach.Order().ElementAt(reach.Length / 2);
                    return (block.Name, Usual: usual, Kept: reach.Count(r => double.Abs(r - usual) < .3));
                }).Where(x => x.Usual > .3 && x.Kept >= .7 * at.Length).OrderBy(x => x.Usual).FirstOrDefault();
                if (followed.Name is not null) Line($"    // maybe laid out from {followed.Name}Outline: {followed.Kept} of {at.Length} sit {N(double.Round(followed.Usual, 1))} mm from its sides.");
                Sites(type.Select(h => (PartLandmarks.Along(h.Mouth, u), PartLandmarks.Along(h.Mouth, v))));
            }
            Line("}");
        }
        Line();
        Line("// ROUNDS, apart from the corner rounds above:");
        foreach (var r in part.Rounds.GroupBy(r => (r.Radius, r.Inside, A: r.Between, B: r.And)).OrderByDescending(g => g.Key.Radius))
            Line($"//   R{N(r.Key.Radius)} {(r.Key.Inside ? "inside" : "outside")}: {r.Key.A} to {r.Key.B}");
        var open = part.Unexplained;
        Line(open.Count == 0 ? "// Every face is explained by something above." : $"// NOT EXPLAINED, {open.Count} faces: " + string.Join("; ", open.Take(40).Select(f => $"{f.Value} {part.Surface(f).Kind} at ({N(part.Inside(f).X)}, {N(part.Inside(f).Y)}, {N(part.Inside(f).Z)})")));
        return text.ToString();

        void Sites(IEnumerable<(double X, double Y)> points)
        {
            Line("    Points<Point2> Sites {");
            foreach (var (p, i) in points.OrderBy(p => double.Round(p.X, 3)).ThenBy(p => p.Y).Select((p, i) => (p, i))) Line($"        S{i + 1}: Point2({N(p.X)}mm, {N(p.Y)}mm);");
            Line("    }");
        }
    }

    private static double FromOutline((double X, double Y) p, IReadOnlyList<(double X, double Y)> outline) => Enumerable.Range(0, outline.Count).Min(i =>
    {
        var (a, b) = (outline[i], outline[(i + 1) % outline.Count]); var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var t = double.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / double.Max(dx * dx + dy * dy, 1e-12), 0, 1);
        return double.Hypot(p.X - a.X - t * dx, p.Y - a.Y - t * dy);
    });

    private static string Side(int i, int count) => $"{(i + count - 1) % count + 1}-{i + 1}";
    private static double Area(IReadOnlyList<(double X, double Y)> p) => Enumerable.Range(0, p.Count).Sum(i => p[i].X * p[(i + 1) % p.Count].Y - p[(i + 1) % p.Count].X * p[i].Y) / 2;

    internal static string Kind(SurveyedHole h)
    {
        var axis = Enumerable.Range(0, 3).FirstOrDefault(a => double.Abs(PartLandmarks.Along(h.Direction, a)) > 1 - 1e-9, -1);
        var way = axis < 0 ? $"along [{U(h.Direction.X)}, {U(h.Direction.Y)}, {U(h.Direction.Z)}]" : $"from {"XYZ"[axis]} = {N(PartLandmarks.Along(h.Mouth, axis))} toward {(PartLandmarks.Along(h.Direction, axis) > 0 ? "+" : "-")}{"XYZ"[axis]}";
        var steps = string.Join(", then ", h.Segments.Select(s => s.Shape == SurveyedBoreShape.Cylinder ? $"dia {N(s.FromDiameter)} for {N(s.Length)}" : s.Shape == SurveyedBoreShape.Cone
            ? $"{N(s.IncludedAngleDegrees)} deg cone dia {N(s.FromDiameter)} to {N(s.ToDiameter)}" : $"{s.Shape.ToString().ToLowerInvariant()} end"));
        return $"hole {way}{(h.Through ? ", through" : "")}: {steps}";
    }

    /// <summary>A measured length without the dust of its computation.</summary>
    private static string N(double value)
    {
        var rounded = double.Round(value, 3);
        return (rounded == 0 ? 0 : rounded).ToString("0.###", CultureInfo.InvariantCulture);
    }
    private static string U(double value) => (double.Abs(value) < 1e-9 ? 0 : double.Round(value, 8)).ToString("0.########", CultureInfo.InvariantCulture);
}
