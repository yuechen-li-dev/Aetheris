using System.Globalization;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Modules;

/// <summary>
/// Where a part's members are: construction geometry that a part states it has, such as
/// <c>Declare Pedestal: HousingLayout&lt;bore: 30mm, height: 50mm&gt;</c>. The part is lined up with the layout by the
/// frame they share, and each member is then compared with its own place in it. No member is compared with another, and
/// the layout's parameters are stated by the part, never worked out from it, so there is nothing to solve.
/// </summary>
internal static class FirmamentPartLayout
{
    internal const double Same = 1e-6;
    internal readonly record struct Frame(Point3D Origin, Vector3D X, Vector3D Y, Vector3D Z)
    {
        internal Point3D At(double u, double v, double w = 0) => Origin + X * u + Y * v + Z * w;
        internal Vector3D Turn(double u, double v, double w) => X * u + Y * v + Z * w;
        internal (double U, double V, double W) Read(Point3D p) { var d = p - Origin; return (d.Dot(X), d.Dot(Y), d.Dot(Z)); }
        internal (double U, double V, double W) Read(Vector3D d) => (d.Dot(X), d.Dot(Y), d.Dot(Z));
    }
    internal abstract record Item(string Name, Frame On);
    internal sealed record Plane(string Name, Frame On) : Item(Name, On);
    internal sealed record Mount(string Name, Frame On) : Item(Name, On);
    internal sealed record Circle(string Name, Frame On, double U, double V, double Diameter) : Item(Name, On);
    internal sealed record Points(string Name, Frame On, IReadOnlyList<(string Key, double U, double V)> At) : Item(Name, On);

    /// <summary>Reads a layout with its parameters bound. Everything it draws must be a member of the Concept it claims.</summary>
    internal static IReadOnlyList<Item>? Read(DeclarationSyntax layout, IReadOnlyDictionary<string, string> members,
        IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> values, Action<string, FirmamentV2SourceSpan> error)
    {
        var failed = false;
        void Fail(string message, FirmamentV2SourceSpan at) { failed = true; error($"{layout.Name!.Text}: {message}", at); }
        var planes = new Dictionary<string, Frame>(StringComparer.Ordinal);
        var items = new List<Item>();
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in layout.Body!.Statements)
        {
            if (statement is not DeclarationSyntax { Name: { } id, Body: { } body, Initializer: null } d
                || d.Type.Name.Text is not ("Plane" or "DatumFrame" or "Circle2" or "Points"))
            { Fail("a part layout holds Plane, DatumFrame, Circle2 and Points<Point2>.", statement.Span); continue; }
            var name = id.Text;
            if (!drawn.Add(name)) { Fail($"{name} is drawn twice.", d.Span); continue; }
            var expected = d.Type.Name.Text switch { "Plane" => "Plane", "DatumFrame" => "DatumFrame", "Circle2" => "Cylinder", _ => "Cylinder[]" };
            if (!members.TryGetValue(name, out var type)) { Fail($"{name} is not a member of its Concept, so no part has it.", d.Span); continue; }
            if (type != expected) { Fail($"{name} is a {type}, which is drawn as a {(type switch { "Plane" => "Plane", "DatumFrame" => "DatumFrame", "Cylinder" => "Circle2", _ => "Points<Point2>" })}, not a {d.Type.Name.Text}.", d.Span); continue; }
            var fields = body.Statements.OfType<FieldSyntax>().ToArray();
            foreach (var odd in body.Statements.Where(s => s is not FieldSyntax)) Fail($"{name} takes fields only.", odd.Span);
            var used = new HashSet<FieldSyntax>(ReferenceEqualityComparer.Instance);
            FieldSyntax? Field(string wanted)
            {
                var found = fields.Where(f => FirmamentSyntaxFields.SameField(f.Name.Text, wanted)).ToArray();
                if (found is not [var one]) { Fail($"{name} needs one {wanted}.", d.Span); return null; }
                used.Add(one); return one;
            }
            double[]? Numbers(FieldSyntax? field, int count, string unit)
            {
                if (field is null) return null;
                var parts = field.Value switch
                {
                    SequenceSyntax s when s.Items.All(i => i.Name is null && i.Default is null) => s.Items.Select(i => i.Value).ToArray(),
                    CallSyntax { Target: ReferenceSyntax { Name.Text: "Point2" } } c when count == 2 && c.Arguments.All(a => a.Name is null) => c.Arguments.Select(a => a.Value).ToArray(),
                    _ when count == 1 => [field.Value], _ => []
                };
                var result = new double[count];
                if (parts.Length == count)
                {
                    for (var i = 0; i < count; i++)
                        // Zero needs no unit, as in other layouts.
                        if (!FirmamentNumericEvaluation.TryEvaluate(parts[i], out var v, values) || v.Unit != unit && !(v.Unit == "" && v.Number == 0) || !double.IsFinite(v.Number)) goto bad;
                        else result[i] = v.Number;
                    return result;
                }
                bad: Fail($"{name}.{field.Name.Text} needs {(count == 1 ? "a length" : $"{count} {(unit == "mm" ? "lengths" : "numbers")}")} known here: literals, the layout's parameters or arithmetic on them.", field.Span);
                return null;
            }
            Frame? On()
            {
                if (Field("On") is not { } on) return null;
                if (on.Value is ReferenceSyntax r && planes.TryGetValue(r.Name.Text, out var frame)) return frame;
                Fail($"{name}.On must name a Plane drawn above it.", on.Span); return null;
            }

            switch (d.Type.Name.Text)
            {
                case "Plane":
                    // Every field is read before any is judged, so that one mistake is reported once.
                    var (origin, outward, upward) = (Numbers(Field("Origin"), 3, "mm"), Numbers(Field("Normal"), 3, ""), Numbers(Field("Up"), 3, ""));
                    if (origin is { } o && outward is { } n && upward is { } u)
                    {
                        var z = new Vector3D(n[0], n[1], n[2]); var up = new Vector3D(u[0], u[1], u[2]);
                        if (z.Length < 1e-12 || up.Length < 1e-12 || (up - z * (up.Dot(z) / z.Dot(z))).Length < 1e-9 * up.Length) { Fail($"{name} needs a Normal and an Up that is not parallel to it.", d.Span); break; }
                        z /= z.Length; var y = up - z * up.Dot(z); y /= y.Length;
                        planes[name] = new(new(o[0], o[1], o[2]), y.Cross(z), y, z);
                        items.Add(new Plane(name, planes[name]));
                    }
                    break;
                case "DatumFrame":
                    var (under, spot, along) = (On(), Numbers(Field("At"), 2, "mm"), Numbers(Field("X"), 2, ""));
                    if (under is { } seat && spot is { } at && along is { } dx)
                    {
                        var x = seat.X * dx[0] + seat.Y * dx[1];
                        if (x.Length < 1e-12) { Fail($"{name}.X must not be zero.", d.Span); break; }
                        x /= x.Length;
                        items.Add(new Mount(name, new(seat.At(at[0], at[1]), x, seat.Z.Cross(x), seat.Z)));
                    }
                    break;
                case "Circle2":
                    var (plane, center, diameter) = (On(), Numbers(Field("Center"), 2, "mm"), Numbers(Field("Diameter"), 1, "mm"));
                    if (plane is { } face && center is { } c && diameter is { } size)
                    {
                        if (size[0] <= 0) { Fail($"{name}.Diameter must be positive.", d.Span); break; }
                        items.Add(new Circle(name, face, c[0], c[1], size[0]));
                    }
                    break;
                default:
                    if (FirmamentSyntaxWriter.Type(d.Type) != "Points<Point2>") { Fail($"{name} must be Points<Point2>.", d.Span); break; }
                    var holder = On();
                    var points = new List<(string, double, double)>();
                    foreach (var f in fields.Where(f => !used.Contains(f)))
                    {
                        used.Add(f);
                        if (f.Value is not CallSyntax { Target: ReferenceSyntax { Name.Text: "Point2" } }) Fail($"{name}.{f.Name.Text} must be a Point2(x, y).", f.Span);
                        else if (points.Any(p => p.Item1 == f.Name.Text)) Fail($"{name}.{f.Name.Text} is repeated.", f.Span);
                        else if (Numbers(f, 2, "mm") is { } p) points.Add((f.Name.Text, p[0], p[1]));
                    }
                    if (points.Count == 0) Fail($"{name} needs points, such as A: Point2(10mm, 0mm).", d.Span);
                    else if (points.SelectMany((p, i) => points.Skip(i + 1).Select(q => (p, q))).Any(t => double.Hypot(t.p.Item2 - t.q.Item2, t.p.Item3 - t.q.Item3) <= Same)) Fail($"two points of {name} are in one place.", d.Span);
                    else if (holder is { } h) items.Add(new Points(name, h, points));
                    break;
            }
            foreach (var extra in fields.Where(f => !used.Contains(f))) Fail($"{name} has no field '{extra.Name.Text}'.", extra.Span);
        }
        if (!failed && items.Count(i => i is Mount) != 1) Fail("a part layout needs exactly one DatumFrame, by which a part is lined up with it.", layout.Span);
        return failed ? null : items;
    }

    /// <summary>Equal for layouts that put the same members in the same places, however they are written.</summary>
    internal static string Key(IReadOnlyList<Item> layout) => string.Join("\n", layout.OrderBy(i => i.Name, StringComparer.Ordinal).Select(i =>
    {
        static string N(params double[] v) => string.Join(",", v.Select(x => (double.Round(x, 6) + 0d).ToString("R", CultureInfo.InvariantCulture)));
        var place = N(i.On.Origin.X, i.On.Origin.Y, i.On.Origin.Z, i.On.X.X, i.On.X.Y, i.On.X.Z, i.On.Y.X, i.On.Y.Y, i.On.Y.Z);
        return $"{i.GetType().Name} {i.Name} {place} " + i switch
        {
            Circle c => N(c.U, c.V, c.Diameter),
            Points p => string.Join(" ", p.At.Select(a => N(a.U, a.V)).Order(StringComparer.Ordinal)), _ => ""
        };
    }));

    /// <summary>What is not where the layout puts it. Empty when the part is what it says.</summary>
    internal static IReadOnlyList<string> Differences(IReadOnlyList<Item> layout, BrepBody body, IReadOnlyList<SemanticValue> published)
    {
        var members = published.Where(v => v.ExposedName is not null).ToDictionary(v => v.ExposedName!, StringComparer.Ordinal);
        var mount = layout.OfType<Mount>().Single();
        if (!members.TryGetValue(mount.Name, out var seat) || !seat.ExposedMembers.TryGetValue("Frame", out var published3) || !published3.TryBinding<ExactDatumFrameBinding>(out var f))
            return [$"it publishes no {mount.Name}: DatumFrame"];
        var part = new Frame(new(f!.OriginX, f.OriginY, f.OriginZ), new(f.XAxisX, f.XAxisY, f.XAxisZ), new(f.YAxisX, f.YAxisY, f.YAxisZ), new(f.ZAxisX, f.ZAxisY, f.ZAxisZ));
        Point3D Place(Point3D p) { var (u, v, w) = part.Read(p); return mount.On.At(u, v, w); }
        Vector3D Turn(Vector3D d) { var (u, v, w) = part.Read(d); return mount.On.Turn(u, v, w); }

        var found = new List<string>();
        foreach (var item in layout.Where(i => i is not Mount))
        {
            if (!members.TryGetValue(item.Name, out var value) || !value.TryBinding<ExactBrepRegionBinding>(out var region)) { found.Add($"it publishes no {item.Name}"); continue; }
            var z = item.On.Z;
            if (item is Plane)
            {
                if (FirmamentPartDeclaration.PlaneOf(body, region!.Faces) is not { } plane) { found.Add($"{item.Name} is not one plane"); continue; }
                var normal = Turn(plane.Outward);
                if (Tilt(normal, z) is { } tilt) { found.Add(tilt > 179.999 ? $"{item.Name} faces the other way" : $"{item.Name} is tilted by {Number(tilt)}°"); continue; }
                var off = (Place(plane.Origin) - item.On.Origin).Dot(z);
                if (double.Abs(off) > Same) found.Add($"{item.Name} is {Number(double.Abs(off))} mm {(off < 0 ? "short of" : "beyond")} its plane");
                continue;
            }
            var axes = FirmamentPartDeclaration.CylindersOf(body, region!.Faces);
            if (axes.Count == 0) { found.Add($"{item.Name} is not made of cylinders"); continue; }
            // A hole through a plane is a circle on it, whichever way its axis is written.
            var placed = axes.Select(a => (Origin: Place(a.Origin), Axis: Turn(a.Axis), a.Diameter)).ToArray();
            if (placed.Select(a => Tilt(a.Axis, a.Axis.Dot(z) < 0 ? z * -1 : z)).FirstOrDefault(t => t is not null) is { } lean) { found.Add($"{item.Name} is tilted by {Number(lean)}°"); continue; }
            var spots = placed.Select(a => { var (u, v, _) = item.On.Read(a.Origin + a.Axis * ((item.On.Origin - a.Origin).Dot(z) / a.Axis.Dot(z))); return (U: u, V: v); }).ToArray();
            if (item is Circle circle)
            {
                if (spots.Length != 1) { found.Add($"{item.Name} is {spots.Length} cylinders, not one"); continue; }
                var miss = double.Hypot(spots[0].U - circle.U, spots[0].V - circle.V);
                if (miss > Same) found.Add($"{item.Name} is at {Spot(spots[0].U, spots[0].V)}, not {Spot(circle.U, circle.V)}");
                if (double.Abs(placed[0].Diameter - circle.Diameter) > Same) found.Add($"{item.Name} is {Number(placed[0].Diameter)} mm in diameter, not {Number(circle.Diameter)} mm");
            }
            else if (item is Points points)
            {
                var left = spots.ToList();
                var empty = new List<string>();
                foreach (var (key, u, v) in points.At)
                {
                    var hit = left.FindIndex(s => double.Hypot(s.U - u, s.V - v) <= Same);
                    if (hit < 0) empty.Add($"{key} {Spot(u, v)}"); else left.RemoveAt(hit);
                }
                if (empty.Count > 0) found.Add($"{item.Name} has nothing at {string.Join(", ", empty)}");
                if (left.Count > 0) found.Add($"{item.Name} {(empty.Count > 0 ? "has" : "also has")} {left.Count} at {string.Join(", ", left.Select(s => Spot(s.U, s.V)))}, where the layout has none");
            }
        }
        return found;
    }

    private static double? Tilt(Vector3D a, Vector3D b)
    {
        var angle = double.Atan2(a.Cross(b).Length, a.Dot(b));
        return angle <= Same ? null : angle * 180 / double.Pi;
    }
    private static string Number(double v) => (double.Round(v, 4) + 0d).ToString("0.####", CultureInfo.InvariantCulture);
    private static string Spot(double u, double v) => $"({Number(u)}, {Number(v)})";
}
