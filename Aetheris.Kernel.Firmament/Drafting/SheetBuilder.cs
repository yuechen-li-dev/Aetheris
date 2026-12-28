namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>Collects a <see cref="Sheet"/> from a file format, and words what could not be collected the same way for each of them.</summary>
/// <param name="outlineOnly">Only the shape is wanted. Whatever might belong to it and cannot be read then refuses the drawing.</param>
public sealed class SheetBuilder(bool outlineOnly = false)
{
    private readonly List<Stroke> _strokes = [];
    private readonly List<Ring> _rings = [];
    private readonly List<Size> _sizes = [];
    private readonly List<(string Id, string Text)> _frames = [];
    private readonly Dictionary<string, P2> _tips = [];
    private readonly List<Finding> _noted = [];
    private readonly SortedDictionary<string, List<string>> _dashed = new(StringComparer.OrdinalIgnoreCase);

    public void Add(Stroke stroke) => _strokes.Add(stroke);
    public void Add(Ring ring) => _rings.Add(ring);
    public void Add(Size size) { if (!outlineOnly) _sizes.Add(size); }
    public void AddFrame(string id, string text) { if (!outlineOnly) _frames.Add((id, text)); }
    public void AddLeader(string frame, P2 tip) => _tips[frame] = tip;

    /// <summary>One run of a polyline. A repeated point adds no edge.</summary>
    public void AddRun(string id, IReadOnlyList<(P2 At, double Bulge)> points, bool closed, double millimetres)
    {
        for (var i = 0; i < points.Count - (closed ? 0 : 1); i++)
        {
            var (from, to) = (points[i].At, points[(i + 1) % points.Count].At);
            if ((to - from).Length * millimetres > 1e-4) _strokes.Add(new(id, from, to, points[i].Bulge));
        }
    }

    /// <summary>Whether a line of this type can be an outline. Centre lines never are; other broken lines are reported.</summary>
    public bool Solid(string? linetype, string id)
    {
        if (string.IsNullOrEmpty(linetype) || linetype.Equals("Continuous", StringComparison.OrdinalIgnoreCase)) return true;
        if (!_dashed.TryGetValue(linetype, out var list)) _dashed.Add(linetype, list = []);
        list.Add(id); return false;
    }

    /// <summary>A curve or solid that would be part of the outline if it could be read.</summary>
    public void Unread(string what, string id) => _noted.Add(new(FindingKind.Refused, $"{what} cannot be read as part of an outline yet.", id));
    /// <summary>Something that may or may not belong to the part.</summary>
    public void PassOver(string message, string id) => _noted.Add(new(outlineOnly ? FindingKind.Refused : FindingKind.LeftOut, message, id));
    public void Block(string id) => PassOver("A block is not read. Explode it if it belongs to the part" + (outlineOnly ? ", or name the layer to read." : "."), id);
    public void OtherDimension(string what, string id)
    { if (!outlineOnly) _noted.Add(new(FindingKind.LeftOut, $"A {what} is not used. Only linear, diameter and radius dimensions are read so far.", id)); }

    public Sheet Build(double millimetresPerUnit)
    {
        foreach (var (type, list) in _dashed.Where(d => !d.Key.StartsWith("CENTER", StringComparison.OrdinalIgnoreCase)))
            _noted.Add(new(outlineOnly ? FindingKind.Refused : FindingKind.LeftOut, $"{list.Count} {type} {(list.Count == 1 ? "object is" : "objects are")} not part of the outline. "
                + (outlineOnly ? "Name the layer to read, so that it is clear they are left out." : "If they show a hidden feature, the part does not have it."), [.. list]));
        return new(_strokes, _rings, _sizes, [.. _frames.Select(f => new Frame(f.Id, f.Text, _tips.TryGetValue(f.Id, out var tip) ? tip : null))], millimetresPerUnit, _noted);
    }
}
