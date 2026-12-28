namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>The positions along one axis, and the dimensions that link them. Walking out from the origin writes every position as a
/// sum of dimensions. A position no dimension reaches keeps its drawn value. Nothing is solved, so nothing can move by surprise.</summary>
internal sealed class Ladder(double same)
{
    private sealed class Rung { public double At; public string? Text; public string? Name; public List<(int To, string Parameter)> Links = []; }
    private readonly List<Rung> _rungs = [];
    private readonly List<(int Middle, int A, int B)> _middles = [];

    /// <summary>The position's number, added with the name of what lies there when it is new.</summary>
    public int Add(double at, string name)
    {
        var i = Find(at);
        if (i < 0) { _rungs.Add(new() { At = at }); i = _rungs.Count - 1; }
        _rungs[i].Name ??= name;
        return i;
    }
    public int Find(double at) => _rungs.FindIndex(r => Math.Abs(r.At - at) <= same);
    public string Name(int i) => _rungs[i].Name!;
    public double At(int i) => _rungs[i].At;
    public double Max => _rungs.Max(r => r.At);

    /// <summary>Whether dimensions already lead from one position to the other; one more would say it twice.</summary>
    public bool Linked(int a, int b)
    {
        var seen = new HashSet<int> { a }; var open = new Stack<int>([a]);
        while (open.TryPop(out var i)) { if (i == b) return true; foreach (var (to, _) in _rungs[i].Links) if (seen.Add(to)) open.Push(to); }
        return false;
    }
    public void Link(int a, int b, string parameter) { _rungs[a].Links.Add((b, parameter)); _rungs[b].Links.Add((a, parameter)); }

    /// <summary>A half circle's centre lies midway between its ends, whichever dimensions place those.</summary>
    public void Middle(double middle, double a, double b)
    {
        if (Find(a) != Find(b) && !_middles.Contains((Find(middle), Find(a), Find(b)))) _middles.Add((Find(middle), Find(a), Find(b)));
    }

    /// <summary>Write every position. Returns the ones that no dimension states.</summary>
    public List<int> Resolve(int origin)
    {
        var loose = new List<int>();
        Walk(origin, ""); Halve();
        foreach (var i in Enumerable.Range(0, _rungs.Count).OrderBy(i => _middles.Any(m => m.Middle == i)).ThenBy(i => _rungs[i].At))
            if (_rungs[i].Text is null) { loose.Add(i); Walk(i, DraftText.Length(_rungs[i].At)); Halve(); }
        return loose;
    }
    private void Halve()
    {
        for (var again = true; again;)
        {
            again = false;
            foreach (var (middle, a, b) in _middles)
                if (_rungs[middle].Text is null && _rungs[a].Text is { } from && _rungs[b].Text is { } to)
                { Walk(middle, from.Length == 0 ? $"({to}) / 2" : to.Length == 0 ? $"({from}) / 2" : $"({from} + {to}) / 2"); again = true; }
        }
    }
    private void Walk(int start, string text)
    {
        var open = new Queue<int>([start]); _rungs[start].Text = text;
        while (open.TryDequeue(out var i))
            foreach (var (to, parameter) in _rungs[i].Links)
            {
                if (_rungs[to].Text is not null) continue;
                var from = _rungs[i].Text!; var up = _rungs[to].At > _rungs[i].At;
                _rungs[to].Text = from.Length == 0 ? up ? parameter : "0mm - " + parameter : $"{from} {(up ? '+' : '-')} {parameter}";
                open.Enqueue(to);
            }
    }
    public string Write(double at) => _rungs[Find(at)].Text is { Length: > 0 } text ? text : "0mm";
}
