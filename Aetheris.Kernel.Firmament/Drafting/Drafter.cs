using System.Text;
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>Reads one plan view as a flat part and writes it as a Firmament Template: every dimension on the drawing is a parameter,
/// and every size, tolerance and tolerance frame that Firmament can state is a requirement on the finished faces.</summary>
public sealed class Drafter
{
    /// <summary>Points closer than this, in mm, are one point.</summary>
    private const double Same = 1e-4;

    private sealed record Parameter(string Name, double Value, (double Plus, double Minus)? Tolerance);
    private sealed class Hole { public required string Id, Name; public required P2 Center; public required double Radius; public string? Size; public Group? Group; }
    private sealed record Group(string Size, Hole[] Holes);
    private readonly record struct End(Hole? Hole, Edge? Wall, Outline? Of, int Rung);

    private readonly List<Finding> _findings = [];
    private readonly List<Parameter> _parameters = [];
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase) { "thickness" };
    private readonly HashSet<string> _records = new(StringComparer.Ordinal);
    private readonly List<string> _sizes = [], _controls = [], _datums = [];
    private readonly Ladder _x = new(Same), _y = new(Same);
    private readonly PartRequest _part;
    private readonly double _mm;
    private List<Outline> _outlines = [];
    private Hole? _rim;
    private readonly List<Hole> _holes = [];
    private P2 _origin, _far;

    private Drafter(PartRequest part, double millimetres) { _part = part; _mm = millimetres; }

    public static Draft Read(Sheet drawing, PartRequest part)
    {
        var factors = drawing.Sizes.Select(s => Math.Round(s.Factor > 0 ? s.Factor : 1, 9)).Distinct().ToArray();
        var scale = drawing.MillimetresPerUnit * (factors is [var one] ? one : 1);
        var draft = new Drafter(part, scale);
        draft._findings.AddRange(drawing.Noted ?? []);
        if (factors.Length > 1) draft.Refuse($"The dimensions use different scale factors ({string.Join(", ", factors.Select(DraftText.Number))}), so the drawing has no single true size.");
        if (!(part.Thickness > 0)) draft.Refuse("The thickness must be more than zero.");
        // A tolerance is written in the units shown and is not scaled by the factor.
        draft.Run(drawing, drawing.MillimetresPerUnit);
        var source = draft.Failed ? null : draft.Write();
        return new(source, draft._origin * (1 / scale), scale, draft._findings);
    }

    private bool Failed => _findings.Any(f => f.Kind == FindingKind.Refused);
    private void Refuse(string message, params string[] ids) => _findings.Add(new(FindingKind.Refused, message, ids));
    private void Leave(string message, params string[] ids) => _findings.Add(new(FindingKind.LeftOut, message, ids));
    private string Show(P2 p) => $"({DraftText.Number(p.X / _mm)}, {DraftText.Number(p.Y / _mm)})";

    /// <summary>Find the outline, place it and name its edges.</summary>
    private bool Lay(Sheet drawing)
    {
        _outlines = Outline.Chain(drawing.Strokes.Select(s => s with { From = s.From * _mm, To = s.To * _mm }), Same, _findings, Show);
        var rings = drawing.Rings.Select(r => r with { Center = r.Center * _mm, Radius = r.Radius * _mm }).ToList();
        for (var i = 0; i < rings.Count; i++)
            if (rings.Take(i).FirstOrDefault(r => (r.Center - rings[i].Center).Length <= Same && Math.Abs(r.Radius - rings[i].Radius) <= Same) is { } twin)
                Refuse($"Two identical circles lie on each other at {Show(twin.Center)}. Delete one.", twin.Id, rings[i].Id);
        if (Failed || !Nest(rings)) return false;

        foreach (var o in _outlines) o.RestoreCorners();
        Place();
        Name();
        return true;
    }

    private void Run(Sheet drawing, double shown)
    {
        if (!Lay(drawing)) return;
        var sizes = drawing.Sizes.Select(s => (Size: s with { From = s.From * _mm - _origin, To = s.To * _mm - _origin }, Typed: DraftText.Read(s.Text))).ToArray();
        foreach (var (size, typed) in sizes) Check(size, typed, shown);
        if (Failed) return;
        if (_part.BackDatum is { } back) { _datums.Add($"Datum {back} {{ target: face(-Z) }}"); _records.Add(back.ToString()); }
        // A size that somebody toleranced drives the part before one that repeats it.
        foreach (var (size, typed) in sizes.OrderBy(s => s.Size.Kind == SizeKind.Radius ? 3 : s.Typed.Reference ? 2 : Limits(s.Size, s.Typed, shown) is null ? 1 : 0))
            switch (size.Kind)
            {
                case SizeKind.Linear: Linear(size, typed, shown); break;
                case SizeKind.Diameter: Across(size, typed, shown); break;
                default: Corner(size, typed, shown); break;
            }
        Frames(drawing.Frames, shown);
        Undimensioned();
    }

    // ---- shape -------------------------------------------------------------------------------------------------

    private bool Nest(List<Ring> rings)
    {
        var shapes = _outlines.Select(o => (Loop: (Outline?)o, Ring: (Ring?)null)).Concat(rings.Select(r => (Loop: (Outline?)null, Ring: (Ring?)r))).ToArray();
        if (shapes.Length == 0) { Refuse("Nothing here forms a closed outline."); return false; }
        static P2 On((Outline? Loop, Ring? Ring) s) => s.Loop is { } l ? l.Edges[0].From : s.Ring!.Center + new P2(s.Ring.Radius, 0);
        static bool Holds((Outline? Loop, Ring? Ring) s, P2 p) => s.Loop is { } l ? l.Contains(p) : (p - s.Ring!.Center).Length < s.Ring.Radius;
        static string[] Ids((Outline? Loop, Ring? Ring) s) => s.Loop is { } l ? [.. l.Edges.Select(e => e.Id).Distinct()] : [s.Ring!.Id];
        var depth = shapes.Select((s, i) => shapes.Where((o, j) => i != j && Holds(o, On(s))).Count()).ToArray();
        if (depth.Count(d => d == 0) != 1)
        { Refuse($"{depth.Count(d => d == 0)} separate outlines are drawn here. Take one view of one part.", [.. shapes.Where((_, i) => depth[i] == 0).SelectMany(Ids)]); return false; }
        for (var i = 0; i < shapes.Length; i++)
            if (depth[i] > 1) Refuse($"The shape at {Show(On(shapes[i]))} lies inside another opening. A plan view does not say whether that is a counterbore, a boss or a separate part.", Ids(shapes[i]));
        if (Failed) return false;
        var outer = shapes[Array.IndexOf(depth, 0)];
        if (outer.Loop is { } loop) { _outlines.Remove(loop); _outlines.Insert(0, loop); }
        foreach (var ring in rings)
        {
            var hole = new Hole { Id = ring.Id, Name = ring == outer.Ring ? "Rim" : $"Hole{_holes.Count + 1}", Center = ring.Center, Radius = ring.Radius };
            if (ring == outer.Ring) _rim = hole; else _holes.Add(hole);
        }
        return true;
    }

    /// <summary>The origin is the lower left corner of the part's box, or the centre of a round part.</summary>
    private void Place()
    {
        if (_rim is { } rim) { _origin = rim.Center; _far = new(rim.Radius, rim.Radius); }
        else
        {
            double x0 = double.MaxValue, y0 = x0, x1 = -x0, y1 = -x0;
            void Grow(P2 p) { x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); }
            foreach (var e in _outlines[0].Edges)
            {
                Grow(e.From); Grow(e.To); if (e.Straight) continue;
                foreach (var q in new P2[] { new(1, 0), new(0, 1), new(-1, 0), new(0, -1) })
                {
                    // The quarter point lies on the arc when it is on the arc's side of the chord.
                    var p = e.Center + q * e.Radius;
                    if (P2.Cross(e.To - e.From, p - e.From) * e.Bulge < 0) Grow(p);
                }
            }
            (_origin, _far) = (new(x0, y0), new(x1 - x0, y1 - y0));
        }
        foreach (var e in _outlines.SelectMany(o => o.Edges)) { e.From -= _origin; e.To -= _origin; if (e.Round is { } r) e.Round = r with { Center = r.Center - _origin }; }
        foreach (var h in _holes) h.Center -= _origin;
        if (_rim is not null) _rim.Center = new(0, 0);
    }

    private void Name()
    {
        for (var n = 0; n < _outlines.Count; n++)
        {
            var o = _outlines[n]; var outer = n == 0 && _rim is null; if (!outer) o.Name = $"Window{(_rim is null ? n : n + 1)}";
            var prefix = outer ? "" : o.Name; var number = 0;
            foreach (var e in o.Edges)
            {
                number++;
                e.Name = prefix + (e.Straight ? "Side" : "Arc") + number;
                if (!outer || !e.Straight) continue;
                bool Lies(Func<P2, double> of, double at) => Math.Abs(of(e.From) - at) <= Same && Math.Abs(of(e.To) - at) <= Same;
                var name = Lies(p => p.X, 0) ? "Left" : Lies(p => p.X, _far.X) ? "Right" : Lies(p => p.Y, 0) ? "Bottom" : Lies(p => p.Y, _far.Y) ? "Top" : null;
                if (name is not null && o.Edges.All(other => other.Name != name)) e.Name = name;
            }
        }
        // Walls first, so that a position is called after the wall that lies there.
        foreach (var e in _outlines.SelectMany(o => o.Edges).Where(e => e.Straight))
        {
            if (Math.Abs(e.Along.X) < 1e-9) _x.Add(e.From.X, e.Name);
            if (Math.Abs(e.Along.Y) < 1e-9) _y.Add(e.From.Y, e.Name);
        }
        foreach (var h in _rim is null ? _holes : _holes.Prepend(_rim)) { _x.Add(h.Center.X, h.Name); _y.Add(h.Center.Y, h.Name); }
        foreach (var e in _outlines.SelectMany(o => o.Edges))
        {
            _x.Add(e.From.X, e.Name + "Start"); _y.Add(e.From.Y, e.Name + "Start");
            if (!e.Straight) { _x.Add(e.Center.X, e.Name + "Center"); _y.Add(e.Center.Y, e.Name + "Center"); }
        }
        foreach (var e in _outlines.SelectMany(o => o.Edges).Where(Half)) { _x.Middle(e.Center.X, e.From.X, e.To.X); _y.Middle(e.Center.Y, e.From.Y, e.To.Y); }
        _x.Add(0, "Left"); _y.Add(0, "Bottom");
    }

    private static bool Half(Edge e) => Math.Abs(Math.Abs(e.Bulge) - 1) < 1e-6;

    // ---- dimensions --------------------------------------------------------------------------------------------

    private static readonly Regex Deeper = new(@"DEEP|\bDP\b|DEPTH|↧|⌴|⌵|C'?BORE|CSK|C'?SINK|SPOT ?FACE|\bSF\b", RegexOptions.IgnoreCase);
    private static double Measure(Size s) => s.Kind switch
    {
        SizeKind.Linear => Math.Abs(P2.Dot(s.To - s.From, new(Math.Cos(s.Angle), Math.Sin(s.Angle)))),
        SizeKind.Diameter => 2 * (s.To - s.From).Length,
        _ => (s.To - s.From).Length,
    };

    /// <summary>Refuse text that says something else than the geometry. Nobody can tell from the file which one is right.</summary>
    private void Check(Size size, Typed typed, double shown)
    {
        var drawn = Measure(size) / shown;
        if (typed.Value is { } value && Math.Abs(value - drawn) > 0.5 * Math.Pow(10, -typed.Decimals) + 1e-6)
            Refuse($"A dimension says {DraftText.Number(value)}, but it is drawn {DraftText.Number(drawn)}. Correct the geometry or remove the typed text.", size.Id);
        if (Deeper.IsMatch(typed.Rest))
            Refuse($"\"{DraftText.Plain(size.Text)}\" asks for a depth or a second diameter. Only through holes are read so far, and drilling it through would be wrong.", size.Id);
    }

    private static (double Plus, double Minus)? Limits(Size size, Typed typed, double shown)
    {
        if (size.Basic) return null;
        var (plus, minus) = typed.Plus is null ? (size.Plus, size.Minus) : (typed.Plus, typed.Minus);
        if (plus is not { } p || minus is not { } m || p == 0 && m == 0) return null;
        return (p * shown, m * shown);
    }

    /// <summary>Limits Firmament can hold, or null with the reason noted.</summary>
    private (double Plus, double Minus)? Usable(Size size, Typed typed, double shown)
    {
        if (Limits(size, typed, shown) is not { } l) return null;
        if (l is { Plus: >= 0, Minus: >= 0 }) return l;
        Leave($"The {DraftText.Number(Measure(size))} mm dimension has both limits on the same side of its size. Its size is used and its tolerance is not.", size.Id);
        return null;
    }

    private string Declare(string wanted, double value, (double, double)? limits, Typed typed)
    {
        wanted = typed.Name is { } own ? char.ToLowerInvariant(own[0]) + own[1..] : wanted;
        var name = wanted; for (var i = 2; !_names.Add(name); i++) name = wanted + i;
        _parameters.Add(new(name, value, limits)); return name;
    }
    private string Record(string wanted)
    {
        wanted = char.ToUpperInvariant(wanted[0]) + wanted[1..];
        var name = wanted; for (var i = 2; !_records.Add(name); i++) name = wanted + i; return name;
    }

    private static string Join(string a, string b) => char.ToLowerInvariant(a[0]) + a[1..] + "To" + b;
    private static string Side(Outline o, Edge e) => $"face(Body.Side(\"profile:Outline.{o.Name}.{e.Name}\"))";
    private bool General => _part.GeneralTolerance is not null;

    private End Touch(P2 p, bool acrossX)
    {
        var at = acrossX ? p.X : p.Y; var rung = (acrossX ? _x : _y).Find(at);
        if (rung < 0) return new(null, null, null, -1);
        var hole = _holes.Prepend(_rim).FirstOrDefault(h => h is not null && (h.Center - p).Length <= Same);
        if (hole is not null) return new(hole, null, null, rung);
        double Off(Edge e) { var (a, b, v) = acrossX ? (e.From.Y, e.To.Y, p.Y) : (e.From.X, e.To.X, p.X); return Math.Max(0, Math.Max(Math.Min(a, b) - v, v - Math.Max(a, b))); }
        var walls = _outlines.SelectMany(o => o.Edges.Select(e => (o, e)))
            .Where(w => w.e.Straight && Math.Abs(acrossX ? w.e.Along.X : w.e.Along.Y) < 1e-9 && Math.Abs((acrossX ? w.e.From.X : w.e.From.Y) - at) <= Same)
            .OrderBy(w => Off(w.e)).ToArray();
        return walls.Length > 0 ? new(null, walls[0].e, walls[0].o, rung) : new(null, null, null, rung);
    }

    private void Linear(Size size, Typed typed, double shown)
    {
        var acrossX = Math.Abs(Math.Sin(size.Angle)) < 1e-9;
        if (!acrossX && Math.Abs(Math.Cos(size.Angle)) > 1e-9)
        { Leave($"The slanted {DraftText.Number(Measure(size))} mm dimension is not used. Only horizontal and vertical ones set positions so far.", size.Id); return; }
        var ladder = acrossX ? _x : _y; var a = Touch(size.From, acrossX); var b = Touch(size.To, acrossX);
        if (a.Rung < 0 || b.Rung < 0 || a.Rung == b.Rung)
        { Leave($"The {DraftText.Number(Measure(size))} mm dimension does not run between two edges or centres of the part. Snap its ends to them.", size.Id); return; }
        if (ladder.At(a.Rung) > ladder.At(b.Rung)) (a, b) = (b, a);
        var value = ladder.At(b.Rung) - ladder.At(a.Rung);
        var overall = _rim is null && Math.Abs(ladder.At(a.Rung)) <= Same && Math.Abs(ladder.At(b.Rung) - (acrossX ? _far.X : _far.Y)) <= Same;
        var called = overall ? acrossX ? "width" : "height" : Join(End(a), End(b));
        string End(End e) => e.Hole?.Name ?? e.Wall?.Name ?? ladder.Name(e.Rung);
        if (typed.Rest.Length > 0 && !Through(typed.Rest)) Leave($"The words \"{typed.Rest}\" beside {DraftText.Number(value)} mm are not used.", size.Id);
        var walls = a.Wall is not null && b.Wall is not null ? $"[{Side(a.Of!, a.Wall)}, {Side(b.Of!, b.Wall)}]" : null;
        if (typed.Reference || ladder.Linked(a.Rung, b.Rung))
        {
            if (!typed.Reference) Leave($"The {DraftText.Number(value)} mm dimension repeats what the others already say, so it is kept as a reference. Put it in brackets, or remove one of them.", size.Id);
            if (walls is not null) _sizes.Add($"Reference {Record(called)} {{ between: {walls} }}");
            return;
        }
        var limits = Usable(size, typed, shown); var name = Declare(called, value, limits, typed); ladder.Link(a.Rung, b.Rung, name);
        var tolerance = limits is null ? "" : $" dimension: {name}";
        if (walls is not null)
        {
            if (limits is not null) _sizes.Add($"Distance {Record(name)} {{ between: {walls}{tolerance} }}");
            else if (General && !size.Basic) _sizes.Add($"Distance {Record(name)} {{ between: {walls} value: {name} }}");
            else Leave($"{name} ({DraftText.Number(value)} mm) has no tolerance, so it sets the shape and is not a requirement.", size.Id);
            return;
        }
        // A hole at one end: from the wall to the hole, or from hole to hole along this axis.
        if (a.Hole is null && b.Hole is null || !Stated(a) || !Stated(b))
        { Leave($"{name} ({DraftText.Number(value)} mm) sets the shape and is not a requirement: one of its ends is not a hole or a flat edge.", size.Id); return; }
        var (origin, to) = b.Hole is not null ? (a, b.Hole.Name) : (b, a.Hole!.Name);
        var start = origin.Hole?.Name ?? (origin.Of == _outlines[0] && _rim is null ? origin.Wall!.Name switch { "Left" => "face(-X)", "Right" => "face(+X)", "Bottom" => "face(-Y)", "Top" => "face(+Y)", _ => null } : null)
            ?? Side(origin.Of!, origin.Wall!);
        _sizes.Add($"Location {Record(name)} {{ origin: {start} to: {to}{(origin.Hole is null ? "" : acrossX ? " along: X" : " along: Y")}{(size.Basic ? " basic: true" : tolerance)} }}");
    }

    /// <summary>A size can start or end here: a flat edge or a drilled hole. The rim of a round part is its outside, not a hole.</summary>
    private bool Stated(End e) => e.Hole is { } h ? h != _rim : e.Wall is not null;

    private static bool Through(string text) => Regex.IsMatch(text, @"^(THRU|THROUGH)( ALL)?$", RegexOptions.IgnoreCase);

    /// <summary>The features one callout covers: the one it touches, or all of the same size when it gives their number.</summary>
    private T[]? Counted<T>(Size size, Typed typed, T touched, T[] alike, string what, double value)
    {
        if (typed.Count is not { } count) return [touched];
        if (count == alike.Length) return alike;
        Refuse($"A callout says {count}X {what}{DraftText.Number(value)}, but {alike.Length} of that size are drawn.", size.Id); return null;
    }

    private void Across(Size size, Typed typed, double shown)
    {
        var radius = Measure(size) / 2;
        var hole = _holes.Prepend(_rim).FirstOrDefault(h => h is not null && (h.Center - size.From).Length <= Same && Math.Abs(h.Radius - radius) <= Same);
        if (hole is null) { Leave($"The Ø{DraftText.Number(2 * radius)} dimension is not on a hole of the part.", size.Id); return; }
        if (typed.Rest.Length > 0 && !Through(typed.Rest)) Leave($"The words \"{typed.Rest}\" beside Ø{DraftText.Number(2 * radius)} are not used.", size.Id);
        if (hole.Size is not null || typed.Reference)
        {
            if (!typed.Reference) Leave($"Ø{DraftText.Number(2 * radius)} is given twice for {hole.Name}.", size.Id);
            else if (hole != _rim) _sizes.Add($"Reference {Record(hole.Name + "Diameter")} {{ target: face({hole.Name}.Wall) }}");
            return;
        }
        if (Counted(size, typed, hole, hole == _rim ? [hole] : [.. _holes.Where(h => h.Size is null && Math.Abs(h.Radius - hole.Radius) <= Same)], "Ø", 2 * radius) is not { } holes) return;
        var limits = Usable(size, typed, shown); var name = Declare(hole == _rim ? "diameter" : "hole" + hole.Name[4..] + "Diameter", 2 * radius, limits, typed);
        var group = new Group(name, holes); foreach (var h in holes) { h.Size = name; h.Group = group; }
        if (hole == _rim)
        {
            // The kernel measures a round face itself; only the limits come from here.
            if (limits is not null) _sizes.Add($"Dimension {Record(name)} {{ target: {Rim} dimension: {name} }}");
            else if (General) _sizes.Add($"Dimension {Record(name)} {{ target: {Rim} }}");
            return;
        }
        _sizes.Add($"HoleDiameter {Record(name)} {{ target: {List(holes)} {(limits is null ? "value" : "dimension")}: {name} }}");
    }
    private const string Rim = "face(Body.Side(\"profile:Outline.Outer.Rim.Boundary\"))";
    private static string List(Hole[] holes) => holes.Length == 1 ? holes[0].Name : $"[{string.Join(", ", holes.Select(h => h.Name))}]";

    private void Corner(Size size, Typed typed, double shown)
    {
        var radius = Measure(size); var edges = _outlines.SelectMany(o => o.Edges).ToArray();
        var edge = edges.FirstOrDefault(e => e.Round is { } r && (r.Center - size.From).Length <= Same && Math.Abs(r.Radius - radius) <= Same);
        if (edge is null && edges.FirstOrDefault(e => Half(e) && (e.Center - size.From).Length <= Same && Math.Abs(e.Radius - radius) <= Same) is { } end) { SlotEnd(size, typed, end, edges, radius, shown); return; }
        if (edge is null) { Leave($"The R{DraftText.Number(radius)} dimension is not on a rounded corner of the part, so its arc keeps the drawn radius.", size.Id); return; }
        if (edge.RoundSize is not null || typed.Reference) { if (!typed.Reference) Leave($"R{DraftText.Number(radius)} is given twice for one corner.", size.Id); return; }
        if (Counted(size, typed, edge, [.. edges.Where(e => e.Round is { } r && e.RoundSize is null && Math.Abs(r.Radius - radius) <= Same)], "R", radius) is not { } rounds) return;
        var limits = Usable(size, typed, shown); var name = Declare("cornerRadius", radius, limits, typed);
        foreach (var e in rounds) e.RoundSize = name;
        Radii(name, limits, rounds.Select(e => e.Name + "Round"));
    }

    /// <summary>The radius of a slot's round end places both sides of the slot from its centre line.</summary>
    private void SlotEnd(Size size, Typed typed, Edge end, Edge[] edges, double radius, double shown)
    {
        if (typed.Reference || Counted(size, typed, end, [.. edges.Where(e => Half(e) && Math.Abs(e.Radius - radius) <= Same)], "R", radius) is not { } ends) return;
        var free = new List<(Ladder, int Center, int From, int To)>();
        foreach (var e in ends)
            foreach (var (ladder, at) in new (Ladder, Func<P2, double>)[] { (_x, p => p.X), (_y, p => p.Y) })
            {
                var (center, from, to) = (ladder.Find(at(e.Center)), ladder.Find(at(e.From)), ladder.Find(at(e.To)));
                if (Math.Abs(Math.Abs(ladder.At(from) - ladder.At(to)) - 2 * radius) <= Same && !ladder.Linked(from, to)) free.Add((ladder, center, from, to));
            }
        if (free.Count == 0) { Leave($"The R{DraftText.Number(radius)} dimension repeats what the others already say, or its slot is slanted. It is not used.", size.Id); return; }
        var limits = Usable(size, typed, shown); var name = Declare("slotRadius", radius, limits, typed);
        foreach (var (ladder, center, from, to) in free.Distinct())
        {
            if (!ladder.Linked(center, from)) ladder.Link(center, from, name);
            if (!ladder.Linked(center, to)) ladder.Link(center, to, name);
        }
        Radii(name, limits, ends.Select(e => e.Name));
    }

    private void Radii(string name, (double, double)? limits, IEnumerable<string> segments)
    {
        var targets = segments.Select(s => $"Outline.{s}.Radius").ToArray();
        _sizes.Add($"Dimension {Record(name)} {{ target: {(targets is [var one] ? one : $"[{string.Join(", ", targets)}]")}{(limits is null ? "" : $" dimension: {name}")} }}");
    }

    // ---- tolerance frames --------------------------------------------------------------------------------------

    private void Frames(IReadOnlyList<Frame> frames, double shown)
    {
        var read = frames.Select(f => (Frame: f, Text: ToleranceFrame.Read(f.Text), At: f.At is { } p ? p * _mm - _origin : (P2?)null)).ToArray();
        foreach (var (frame, text, at) in read.OrderBy(f => f.Text.Datum is null))
        {
            if (text.Problem is { } problem) { Leave($"A tolerance frame is not used: {problem}.", frame.Id); continue; }
            var what = text.Datum is { } letter ? $"Datum {letter}" : text.Control!;
            if (at is not { } tip) { Leave($"{what} is not used: its frame has no leader, so the drawing does not say what it is for.", frame.Id); continue; }
            var hole = _holes.FirstOrDefault(h => Math.Abs((h.Center - tip).Length - h.Radius) <= 0.01);
            var wall = _outlines.SelectMany(o => o.Edges.Select(e => (o, e))).Where(w => w.e.Straight && Distance(w.e, tip) <= 0.01).ToArray();
            if (hole is null && wall.Length != 1) { Leave($"{what} is not used: its leader does not end on {(wall.Length > 1 ? "one edge" : "a straight edge or a hole")}.", frame.Id); continue; }
            var target = hole is not null ? hole.Name : Side(wall[0].o, wall[0].e);
            if (text.Datum is { } datum)
            {
                if (!_records.Add(datum.ToString())) { Leave($"Datum {datum} is given twice.", frame.Id); continue; }
                _datums.Add($"Datum {datum} {{ target: {(hole is null ? target : $"face({target}.Wall)")} }}"); continue;
            }
            if (text.Datums.FirstOrDefault(d => !_records.Contains(d.ToString())) is var missing and not '\0')
            { Leave($"{what} is not used: datum {missing} is not on this view. If it is the back face, say so when you make the part.", frame.Id); continue; }
            // A frame under a counted callout holds for every hole the callout counts.
            if (hole?.Group is { } group) target = List(group.Holes);
            var line = $"{text.Control} {Record(text.Control!)} {{ target: {target} tolerance: {DraftText.Length(text.Value * shown)}";
            if (text.Cylindrical) line += " zone: Cylindrical";
            if (text.Datums.Count > 0) line += $" datumRefs: [{string.Join(", ", text.Datums)}]";
            if (text.Modifier is { } modifier) line += $" modifiers: [{modifier}]";
            _controls.Add(line + " }");
        }
    }
    private static double Distance(Edge e, P2 p)
    {
        var t = Math.Clamp(P2.Dot(p - e.From, e.Along), 0, (e.To - e.From).Length);
        return (e.From + e.Along * t - p).Length;
    }

    // ---- what nobody dimensioned -------------------------------------------------------------------------------

    private void Undimensioned()
    {
        void Report(Ladder ladder, string way)
        {
            var loose = ladder.Resolve(ladder.Find(0)).Where(i => Math.Abs(ladder.At(i)) > Same).ToArray();
            if (loose.Length > 0) _findings.Add(new(FindingKind.NotDimensioned,
                $"No dimension says where these are {way}: {string.Join(", ", loose.Select(i => $"{ladder.Name(i)} ({DraftText.Number(ladder.At(i))} mm)"))}."));
        }
        Report(_x, "across"); Report(_y, "up");
        foreach (var alike in _holes.Prepend(_rim).Where(h => h is { Size: null }).GroupBy(h => DraftText.Number(2 * h!.Radius)))
            _findings.Add(new(FindingKind.NotDimensioned, $"No dimension gives the Ø{alike.Key} of {string.Join(", ", alike.Select(h => h!.Name))}."
                + (_holes.Any(h => h.Size is not null && DraftText.Number(2 * h.Radius) == alike.Key) ? $" If the callout on the others covers {(alike.Count() == 1 ? "it" : "them")}, write how many: {_holes.Count(h => DraftText.Number(2 * h.Radius) == alike.Key)}X." : ""), [.. alike.Select(h => h!.Id)]));
        foreach (var alike in _outlines.SelectMany(o => o.Edges).Where(e => e.Round is not null && e.RoundSize is null).GroupBy(e => DraftText.Number(e.Round!.Value.Radius)))
            _findings.Add(new(FindingKind.NotDimensioned, $"No dimension gives the R{alike.Key} of {alike.Count()} corner{(alike.Count() == 1 ? "" : "s")}.", [.. alike.Select(e => e.Round!.Value.Id)]));
    }

    // ---- Firmament ---------------------------------------------------------------------------------------------

    /// <summary>The outline alone: the guides of a layout and the loops of a Profile on it. Every circle inside is an opening.</summary>
    /// <param name="origin">The point of the drawing, in mm, that becomes [0, 0].</param>
    public static (string Guides, string Loops, IReadOnlyList<Finding> Findings) Shape(Sheet drawing, P2 origin)
    {
        var draft = new Drafter(new("", 1), drawing.MillimetresPerUnit); draft._findings.AddRange(drawing.Noted ?? []);
        var guides = new StringBuilder(); var loops = new StringBuilder();
        if (draft.Lay(drawing)) { draft._shift = draft._origin - origin; draft.Shapes(guides, loops); }
        return (guides.ToString(), loops.ToString(), draft._findings);
    }

    private P2? _shift;
    private string At(P2 p) => _shift is { } by ? $"[{DraftText.Length(p.X + by.X)}, {DraftText.Length(p.Y + by.Y)}]" : $"[{_x.Write(p.X)}, {_y.Write(p.Y)}]";

    private void Shapes(StringBuilder guides, StringBuilder loops)
    {
        void Guide(string text) => guides.Append("        ").Append(text).Append('\n');
        if (_rim is { } rim)
        {
            Guide($"Circle2 Rim {{ center: {(_shift is null ? "[0mm, 0mm]" : At(rim.Center))}; diameter: {rim.Size ?? DraftText.Length(2 * rim.Radius)} }}");
            loops.Append("        Loop Outer { Rim |> TraceLoop }\n");
        }
        foreach (var o in _outlines)
        {
            var stages = new List<string>(); var count = o.Edges.Count; var simple = o.Edges.All(e => e.Straight);
            if (simple) Guide($"Polygon2 {o.Name}Edge {{ points: [{string.Join(", ", o.Edges.Select(e => At(e.From)))}] }}");
            else for (var i = 0; i < count; i++) Guide($"Point2 {o.Name}P{i} {{ position: {At(o.Edges[i].From)} }}");
            for (var i = 0; i < count; i++)
            {
                var e = o.Edges[i]; var next = (i + 1) % count;
                if (simple) stages.Add($"{o.Name}Edge.Vertex{i}_Vertex{next} as {e.Name}");
                else
                {
                    var guide = $"{o.Name}{(e.Straight ? "Line" : "Arc")}{i}";
                    if (e.Straight) Guide($"Line2 {guide} {{ from: {o.Name}P{i}; to: {o.Name}P{next} }}");
                    else
                    {
                        // Arc2 always runs counter-clockwise; the trace turns it round where the outline needs it.
                        var (from, to) = e.Bulge > 0 ? (i, next) : (next, i);
                        Guide($"Point2 {o.Name}C{i} {{ position: {At(e.Center)} }}");
                        Guide($"Arc2 {guide} {{ center: {o.Name}C{i}; from: {o.Name}P{from}; to: {o.Name}P{to} }}");
                    }
                    stages.Add($"{guide} as {e.Name}");
                }
                if (e.Round is { } round) stages.Add($"Round({e.RoundSize ?? DraftText.Length(round.Radius)}) as {e.Name}Round");
            }
            loops.Append($"        Loop {(o == _outlines[0] && _rim is null ? "Outer" : o.Name)} {{\n            {string.Join("\n            |> ", stages)}\n            |> Close\n        }}\n");
        }
        if (_shift is null) return;
        foreach (var h in _holes)
        {
            Guide($"Circle2 {h.Name} {{ center: {At(h.Center)}; diameter: {DraftText.Length(2 * h.Radius)} }}");
            loops.Append($"        Loop {h.Name} {{ {h.Name} |> TraceLoop }}\n");
        }
    }

    private string Write()
    {
        var name = DraftText.Identifier(_part.Name, "Part"); var s = new StringBuilder(); var guides = new StringBuilder(); var loops = new StringBuilder();
        void Line(int depth, string text) => s.Append(' ', 4 * depth).Append(text).Append('\n');
        Shapes(guides, loops);
        Line(0, "// Read from a drawing. Every dimension on the drawing is a parameter below.");
        foreach (var f in _findings) Line(0, $"// {(f.Kind == FindingKind.LeftOut ? "Left out" : "Not dimensioned")}: {f.Message.ReplaceLineEndings(" ")}");
        Line(0, "Template<");
        foreach (var p in _parameters)
            Line(1, $"{p.Name}: Length = {DraftText.Length(p.Value)}{(p.Tolerance is { } t ? t.Plus == t.Minus ? $" tol {DraftText.Length(t.Plus)}" : $" tol +{DraftText.Length(t.Plus)} -{DraftText.Length(t.Minus)}" : "")},");
        Line(1, $"thickness: Length = {DraftText.Length(_part.Thickness)}>");
        Line(0, $"Model {name}Family {{"); Line(1, "units: mm");
        Line(1, "Concept Struct View on XY {"); s.Append(guides); Line(1, "}");
        Line(1, "Profile Outline using View {"); s.Append(loops); Line(1, "}");
        Line(1, "Compose Body {"); Line(2, "Base Plate { profile: Outline; from: 0mm; to: thickness; role: Stock }");
        foreach (var h in _holes) Line(2, $"Hole<Shaft> {h.Name} {{ on: +Z; center: {At(h.Center)}; diameter: {h.Size ?? DraftText.Length(2 * h.Radius)}; end: ThroughAll }}");
        Line(1, "}");
        if (General) _sizes.Add($"Dimension {Record("thickness")} {{ target: Plate.Height }}");
        if (_datums.Count + _sizes.Count + _controls.Count > 0)
        {
            Line(1, "Pmi {");
            if (General) Line(2, $"GeneralTolerance {{ policy: Standard.Tolerances.ISO2768{char.ToLowerInvariant(_part.GeneralTolerance!.Value)} }}");
            foreach (var line in _datums.Concat(_sizes).Concat(_controls)) Line(2, line);
            Line(1, "}");
        }
        Line(0, "}"); Line(0, $"Model {name} = {name}Family<>");
        return s.ToString();
    }
}
