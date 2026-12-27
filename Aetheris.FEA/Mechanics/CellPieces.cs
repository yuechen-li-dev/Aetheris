using Aetheris.Continuum.Cir;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>
/// Where a straight line runs in material. The exact surfaces near a box say where the line can enter or leave it, so a
/// gap is seen however narrow it is. Where a surface has no such form the line is sampled.
/// </summary>
internal sealed class MaterialTrace
{
    private const int CurvedSteps = 8, Samples = 16;
    /// <summary>Stretches shorter than this, in metres, are inside the regions' own boundary band.</summary>
    private const double Shortest = 4e-9;
    private readonly IContinuumRegion region;
    private readonly IReadOnlyList<SurfaceSide> sides;
    private readonly bool sampled;

    private MaterialTrace(IContinuumRegion region, IReadOnlyList<SurfaceSide> sides) => (this.region, this.sides, sampled) = (region, sides, sides.Any(s => s.Distance is null));

    /// <summary>Null when the material in the box is one convex piece: at most one flat face reaches it.</summary>
    public static MaterialTrace? Near(IContinuumRegion region, BoundingBox3D box)
    {
        if ((region as ISurfaceSidesCapability)?.SidesNear(box) is not { } sides) return null;
        return sides.Count == 0 || sides.Count == 1 && sides[0].Flat ? null : new(region, sides);
    }

    public bool Holds(Point3D point) => region.Classify(point) != ContinuumPointClassification.Outside;

    /// <summary>The stretches from <paramref name="a"/> to <paramref name="b"/> that lie in material, as fractions of the way.</summary>
    public List<(double From, double To)> Runs(Point3D a, Point3D b)
    {
        var runs = new List<(double From, double To)>();
        var way = b - a; var shortest = Shortest / way.Length;
        var cuts = Cuts(a, way); var from = 0d;
        foreach (var to in cuts)
        {
            if (to - from <= shortest) continue;
            if (Holds(a + way * ((from + to) / 2)))
            {
                if (runs.Count > 0 && from - runs[^1].To <= shortest) runs[^1] = (runs[^1].From, to); else runs.Add((from, to));
            }
            from = to;
        }
        return runs;
    }

    /// <summary>Whether the whole way between two points of the material lies in it.</summary>
    public bool Clear(Point3D a, Point3D b)
    {
        var way = b - a; var length = way.Length;
        if (length <= Shortest) return true;
        var cuts = Cuts(a, way); var from = 0d;
        if (cuts.Count == 1) return true;
        foreach (var to in cuts)
        {
            if ((to - from) * length <= Shortest) continue;
            if (!Holds(a + way * ((from + to) / 2))) return false;
            from = to;
        }
        return true;
    }

    // Where the line crosses a surface, in order, and its end.
    private List<double> Cuts(Point3D a, Vector3D way)
    {
        var cuts = new List<double>();
        foreach (var side in sides)
        {
            if (side.Distance is not { } distance) continue;
            double F(double t) => distance(a + way * t);
            if (side.Flat)
            {
                double p = F(0), q = F(1);
                if (p > 0 != q > 0) cuts.Add(p / (p - q));
                continue;
            }
            Span<double> f = stackalloc double[CurvedSteps + 1];
            for (var i = 0; i <= CurvedSteps; i++) f[i] = F((double)i / CurvedSteps);
            for (var i = 0; i < CurvedSteps; i++)
            {
                double t0 = (double)i / CurvedSteps, t1 = (double)(i + 1) / CurvedSteps;
                if (f[i] > 0 != f[i + 1] > 0) { cuts.Add(Root(F, t0, t1, f[i] > 0)); continue; }
                // The line may dip through the surface and back between two samples.
                if (i == 0 || f[i - 1] > 0 != f[i] > 0 || !(Math.Abs(f[i]) <= Math.Abs(f[i - 1]) && Math.Abs(f[i]) <= Math.Abs(f[i + 1]))) continue;
                double low = (double)(i - 1) / CurvedSteps, high = t1;
                for (var step = 0; step < 24; step++)
                {
                    double u = low + (high - low) / 3, v = high - (high - low) / 3;
                    if (Math.Abs(F(u)) < Math.Abs(F(v))) high = v; else low = u;
                    var m = (low + high) / 2;
                    if (F(m) > 0 == f[i] > 0) continue;
                    cuts.Add(Root(F, (double)(i - 1) / CurvedSteps, m, f[i] > 0)); cuts.Add(Root(F, m, t1, f[i] <= 0));
                    break;
                }
            }
        }
        if (sampled) for (var i = 1; i < Samples; i++) cuts.Add((double)i / Samples);
        cuts.Sort(); cuts.Add(1);
        return cuts;
        static double Root(Func<double, double> f, double low, double high, bool positive)
        {
            for (var i = 0; i < 40; i++) { var m = (low + high) / 2; if (f(m) > 0 == positive) low = m; else high = m; }
            return (low + high) / 2;
        }
    }
}

/// <summary>
/// The separate pieces of material in one cell. One polynomial cannot tell the two sides of a slit apart: it would solve
/// the slit as if it were welded shut. So each piece gets shape functions of its own (A. Hansbo and P. Hansbo, Comput.
/// Methods Appl. Mech. Engrg. 193, 2004). Pieces are found on a few lines through the cell: stretches of material are
/// one piece when a straight way between them stays in material. A cell with one piece has no <see cref="CellPieces"/>.
/// </summary>
internal sealed class CellPieces
{
    // Uneven, so that a face in the middle of a cell, or a third of the way, does not run along a line.
    internal static readonly double[] Stations = [0, .2317, .5113, .7639, 1];
    private const int Representatives = 12, Nearest = 8;
    /// <summary>A gap wider than this share of a cell is not a slit if it also narrows or widens this much across the cell; how far past the cell a way round is looked for.</summary>
    private const double Wide = .5, Taper = 1.2, Beyond = .5;

    /// <summary>Whether a gap, by its least and greatest width in cells, is the side of a round void rather than a slit.</summary>
    internal static bool IsRound(double least, double most) => most >= Wide && most >= Taper * least;

    /// <summary>Whether material goes round from one set of points to the other just outside a box.</summary>
    internal static bool MeetBeyond(IContinuumRegion region, BoundingBox3D box, IReadOnlyList<Point3D> a, IReadOnlyList<Point3D> b)
    {
        const int m = 5; var size = box.Max - box.Min;
        if (MaterialTrace.Near(region, new(box.Min - size * Beyond, box.Max + size * Beyond)) is not { } trace) return true;
        var ways = new List<Point3D>();
        for (var k = 0; k < m; k++) for (var j = 0; j < m; j++) for (var i = 0; i < m; i++)
        {
            if (i is not (0 or m - 1) && j is not (0 or m - 1) && k is not (0 or m - 1)) continue;
            var way = new Point3D(box.Min.X + size.X * (1.9 * i / (m - 1) - .45), box.Min.Y + size.Y * (1.9 * j / (m - 1) - .45), box.Min.Z + size.Z * (1.9 * k / (m - 1) - .45));
            if (trace.Holds(way)) ways.Add(way);
        }
        // From one point to the next that can be seen from it.
        var open = new Queue<Point3D>(ways.Where(way => a.Any(p => trace.Clear(p, way))));
        ways.RemoveAll(open.Contains);
        while (open.TryDequeue(out var at))
        {
            if (b.Any(q => trace.Clear(at, q))) return true;
            for (var n = ways.Count - 1; n >= 0; n--) if (trace.Clear(at, ways[n])) { open.Enqueue(ways[n]); ways.RemoveAt(n); }
        }
        return false;
    }

    private readonly MaterialTrace trace;
    private readonly (Point3D At, int Piece)[] samples;

    private CellPieces(MaterialTrace trace, (Point3D, int)[] samples, int count) => (this.trace, this.samples, Count) = (trace, samples, count);

    public int Count { get; }

    /// <summary>Just inside a box, clear of the regions' boundary band: a face that lies in a side of the cell bounds it.</summary>
    internal static double Inset(double edge) => Math.Max(1e-5 * edge, 4e-9);

    public static CellPieces? Create(IContinuumRegion region, BoundingBox3D box)
    {
        if (MaterialTrace.Near(region, box) is not { } trace) return null;
        double[] low = [box.Min.X, box.Min.Y, box.Min.Z], high = [box.Max.X, box.Max.Y, box.Max.Z];
        for (var d = 0; d < 3; d++) { var inset = Inset(high[d] - low[d]); low[d] += inset; high[d] -= inset; }
        var n = Stations.Length;
        Point3D At(int axis, double t, int u, int v)
        {
            Span<double> c = stackalloc double[3];
            int a = (axis + 1) % 3, b = (axis + 2) % 3;
            c[axis] = low[axis] + t * (high[axis] - low[axis]); c[a] = low[a] + Stations[u] * (high[a] - low[a]); c[b] = low[b] + Stations[v] * (high[b] - low[b]);
            return new(c[0], c[1], c[2]);
        }
        var lines = new List<(double From, double To, int Id)>[3, n, n]; var middles = new List<Point3D>();
        for (var axis = 0; axis < 3; axis++) for (var u = 0; u < n; u++) for (var v = 0; v < n; v++)
        {
            var line = lines[axis, u, v] = [];
            foreach (var (from, to) in trace.Runs(At(axis, 0, u, v), At(axis, 1, u, v))) { line.Add((from, to, middles.Count)); middles.Add(At(axis, (from + to) / 2, u, v)); }
        }
        if (middles.Count == 0) return null;
        var sets = new Sets(middles.Count); var crossings = new List<(Point3D At, int Id)>();
        // Lines that cross in material.
        for (var k = 0; k < n; k++) for (var j = 0; j < n; j++) for (var i = 0; i < n; i++)
        {
            int Id(List<(double From, double To, int Id)> line, double t) { foreach (var run in line) if (t >= run.From && t <= run.To) return run.Id; return -1; }
            int x = Id(lines[0, j, k], Stations[i]), y = Id(lines[1, k, i], Stations[j]), z = Id(lines[2, i, j], Stations[k]);
            if (x >= 0) crossings.Add((At(0, Stations[i], j, k), x));
            if (x >= 0 && y >= 0) sets.Join(x, y);
            if (y >= 0 && z >= 0) sets.Join(y, z);
            if (x >= 0 && z >= 0) sets.Join(x, z);
        }
        // Lines side by side: a wall thinner than their spacing is crossed by them and holds none of their meeting points.
        for (var axis = 0; axis < 3; axis++) for (var u = 0; u < n; u++) for (var v = 0; v < n; v++)
        {
            if (u + 1 < n) Beside(axis, u, v, u + 1, v);
            if (v + 1 < n) Beside(axis, u, v, u, v + 1);
        }
        void Beside(int axis, int u, int v, int u2, int v2)
        {
            foreach (var p in lines[axis, u, v]) foreach (var q in lines[axis, u2, v2])
            {
                if (sets.Same(p.Id, q.Id)) continue;
                double from = Math.Max(p.From, q.From), to = Math.Min(p.To, q.To), t = (from + to) / 2;
                if (to > from ? trace.Clear(At(axis, t, u, v), At(axis, t, u2, v2)) : trace.Clear(middles[p.Id], middles[q.Id])) sets.Join(p.Id, q.Id);
            }
        }
        // What is still apart is tried once more, from points spread over each piece.
        var groups = Enumerable.Range(0, middles.Count).GroupBy(sets.Find).OrderBy(g => g.Min()).Select(g => g.ToArray()).ToArray();
        for (var a = 0; a < groups.Length; a++) for (var b = a + 1; b < groups.Length; b++)
        {
            if (sets.Same(groups[a][0], groups[b][0])) continue;
            if (Spread(groups[a]).Any(p => Spread(groups[b]).Any(q => trace.Clear(middles[p], middles[q])))) sets.Join(groups[a][0], groups[b][0]);
        }
        static IEnumerable<int> Spread(int[] ids) => ids.Length <= Representatives ? ids : Enumerable.Range(0, Representatives).Select(i => ids[i * (ids.Length - 1) / (Representatives - 1)]);
        // A round void that bulges through the cell leaves corners that meet again just past its side. The field is smooth round
        // it, and corners of their own would only be slivers. A slit is narrow, or as wide at one end of the cell as at the other.
        var gaps = new Dictionary<(int, int), (double Least, double Most)>();
        for (var axis = 0; axis < 3; axis++) foreach (var line in Enumerable.Range(0, n * n).Select(i => lines[axis, i / n, i % n]))
            for (var i = 0; i + 1 < line.Count; i++)
            {
                int a = sets.Find(line[i].Id), b = sets.Find(line[i + 1].Id); if (a == b) continue;
                var gap = line[i + 1].From - line[i].To; var key = (Math.Min(a, b), Math.Max(a, b));
                gaps[key] = gaps.TryGetValue(key, out var known) ? (Math.Min(known.Least, gap), Math.Max(known.Most, gap)) : (gap, gap);
            }
        var round = gaps.Where(g => IsRound(g.Value.Least, g.Value.Most)).Select(g => g.Key).Order().ToArray();
        if (round.Length > 0)
        {
            var members = Enumerable.Range(0, middles.Count).GroupBy(sets.Find).ToDictionary(g => g.Key, g => Spread(g.ToArray()).Select(id => middles[id]).ToArray());
            foreach (var (a, b) in round) if (!sets.Same(a, b) && MeetBeyond(region, box, members[a], members[b])) sets.Join(a, b);
        }
        var number = Enumerable.Range(0, middles.Count).Select(sets.Find).Distinct().Select((root, i) => (root, i)).ToDictionary(x => x.root, x => x.i);
        if (number.Count == 1) return null;
        return new(trace, middles.Select((at, id) => (at, number[sets.Find(id)])).Concat(crossings.Select(c => (c.At, number[sets.Find(c.Id)]))).ToArray(), number.Count);
    }

    /// <summary>The piece a point of the material belongs to.</summary>
    public int At(Point3D point)
    {
        Span<double> distance = stackalloc double[samples.Length];
        for (var i = 0; i < samples.Length; i++) distance[i] = (samples[i].At - point).LengthSquared;
        var first = -1;
        for (var tries = 0; tries < Nearest; tries++)
        {
            var best = 0;
            for (var i = 1; i < distance.Length; i++) if (distance[i] < distance[best]) best = i;
            if (distance[best] == double.PositiveInfinity) break;
            if (first < 0) first = best;
            if (trace.Clear(point, samples[best].At)) return samples[best].Piece;
            distance[best] = double.PositiveInfinity;
        }
        return samples[first].Piece;
    }

    /// <summary>One piece of a cell on its own.</summary>
    public sealed class Region(IContinuumRegion whole, CellPieces pieces, int piece) : IContinuumRegion
    {
        public RegionId Id => whole.Id;
        public BoundingBox3D Bounds => whole.Bounds;
        public ContinuumPointClassification Classify(Point3D point, double tolerance = 1e-9)
        {
            var found = whole.Classify(point, tolerance);
            return found == ContinuumPointClassification.Outside || pieces.At(point) != piece ? ContinuumPointClassification.Outside : found;
        }
    }
}

/// <summary>Disjoint sets of the numbers below a count.</summary>
internal sealed class Sets(int count)
{
    private readonly int[] parent = Enumerable.Range(0, count).ToArray();
    /// <summary>The lowest number of the set.</summary>
    public int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
    public bool Same(int a, int b) => Find(a) == Find(b);
    public void Join(int a, int b) { a = Find(a); b = Find(b); if (a < b) parent[b] = a; else parent[a] = b; }
}
