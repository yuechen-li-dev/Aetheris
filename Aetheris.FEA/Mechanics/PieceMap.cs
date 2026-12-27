using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>
/// How the pieces of material in the cells of a mesh hang together. Pieces of two cells that share a face are linked where
/// material goes on through it, and only linked pieces share the nodes there. Elsewhere a node has a copy for each side of
/// the gap. A mesh has a map only if some cell holds several pieces or some face lies in a gap.
/// </summary>
internal sealed class PieceMap
{
    private const int Reach = 3, FineLines = 16;
    private readonly IReadOnlyDictionary<CellIndex, CellPieces> split;
    private readonly Dictionary<CellIndex, List<CellIndex>> links = [];
    private readonly Dictionary<CellIndex, int[]> copies = [];
    private readonly Dictionary<NodeKey, CellIndex[]> around = [];
    private readonly Dictionary<NodeKey, CellIndex> hosts = [];

    private PieceMap(IReadOnlyDictionary<CellIndex, CellPieces> split) => this.split = split;

    /// <summary>Faces no material was seen through that were joined all the same, because a part of the body hung on nothing else.</summary>
    public int Joined { get; private set; }
    public int SplitCells => split.Count;

    public CellIndex Resolve(CellIndex leaf, Point3D point) => split.TryGetValue(leaf, out var pieces) ? leaf with { Piece = pieces.At(point) } : leaf;
    public IContinuumRegion Restrict(IContinuumRegion region, CellIndex cell) => split.TryGetValue(cell with { Piece = 0 }, out var pieces) ? new CellPieces.Region(region, pieces, cell.Piece) : region;
    public int Copy(CellIndex cell, int node) => copies.TryGetValue(cell, out var own) ? own[node] : 0;
    public bool Around(NodeKey key, out CellIndex[] cells) => around.TryGetValue(key, out cells!);
    public CellIndex? Host(NodeKey key) => hosts.TryGetValue(key, out var host) ? host : null;

    /// <summary>The cells a few steps from a node, going only through material.</summary>
    public HashSet<CellIndex> Neighbourhood(IEnumerable<CellIndex> start)
    {
        var seen = start.Where(links.ContainsKey).ToHashSet(); var front = seen.ToArray();
        for (var step = 0; step < Reach; step++) front = front.SelectMany(cell => links[cell]).Where(seen.Add).ToArray();
        return seen;
    }

    public static PieceMap? Build(LeafMesh mesh, IContinuumRegion region, IReadOnlyList<ContinuumCell> active, IReadOnlyDictionary<CellIndex, CellPieces> split, RefinementCache cache)
    {
        if (region is not ISurfaceSidesCapability) return null;
        var map = new PieceMap(split);
        var pieces = active.GroupBy(cell => cell.Index with { Piece = 0 }).ToDictionary(g => g.Key, g => g.Select(cell => cell.Index).ToArray());
        var kinds = active.GroupBy(cell => cell.Index with { Piece = 0 }).ToDictionary(g => g.Key, g => g.First().Classification);
        // Each pair of leaves that share a face, from the smaller one's side.
        var pairs = new List<(CellIndex Small, int Axis, bool Up, CellIndex Other)>();
        foreach (var leaf in pieces.Keys.OrderBy(c => c.K).ThenBy(c => c.J).ThenBy(c => c.I))
        {
            var size = mesh.SizeOf(leaf);
            for (var axis = 0; axis < 3; axis++) foreach (var up in new[] { false, true })
            {
                var step = up ? size : -1;
                var beyond = new CellIndex(leaf.I + (axis == 0 ? step : 0), leaf.J + (axis == 1 ? step : 0), leaf.K + (axis == 2 ? step : 0));
                if (!mesh.Holds(beyond) || mesh.LeafOver(beyond) is not { } other || !pieces.ContainsKey(other)) continue;
                var against = mesh.SizeOf(other);
                if (against > size || against == size && up) pairs.Add((leaf, axis, up, other));
            }
        }
        var found = new IReadOnlyList<(int A, int B)>[pairs.Count];
        Parallel.For(0, pairs.Count, n =>
        {
            var (small, axis, up, other) = pairs[n];
            found[n] = pieces[small].Length == 1 && pieces[other].Length == 1 && (kinds[small] == CellClassification.Inside || kinds[other] == CellClassification.Inside) ? [(0, 0)]
                : cache.Links.GetOrAdd((mesh.KeyOf(small), axis, up, mesh.KeyOf(other)), _ => Through(region, mesh.BoundsOf(small), mesh.BoundsOf(other), axis, up, split.GetValueOrDefault(small), split.GetValueOrDefault(other)));
        });
        var broken = Enumerable.Range(0, pairs.Count).Where(n => found[n].Count == 0).ToHashSet();
        if (split.Count == 0 && broken.Count == 0) return null;

        var cells = active.Select(cell => cell.Index).ToArray(); var at = cells.Select((cell, i) => (cell, i)).ToDictionary(x => x.cell, x => x.i);
        foreach (var cell in cells) map.links[cell] = [];
        var linked = new HashSet<(CellIndex, CellIndex)>(); var whole = new Sets(cells.Length);
        void Link(CellIndex a, CellIndex b)
        {
            if (!at.TryGetValue(a, out var i) || !at.TryGetValue(b, out var j) || !linked.Add((a, b))) return;
            linked.Add((b, a)); map.links[a].Add(b); map.links[b].Add(a); whole.Join(i, j);
        }
        for (var n = 0; n < pairs.Count; n++) foreach (var (a, b) in found[n]) Link(pairs[n].Small with { Piece = a }, pairs[n].Other with { Piece = b });
        // A body is one solid. If a part of it came loose, a connection was missed: join it where it touches the rest.
        foreach (var n in Enumerable.Range(0, pairs.Count).OrderBy(n => broken.Contains(n) ? 0 : 1).ThenBy(n => n))
            foreach (var a in pieces[pairs[n].Small]) foreach (var b in pieces[pairs[n].Other])
                if (!whole.Same(at[a], at[b])) { Link(a, b); map.Joined++; }

        var suspects = split.Keys.Concat(broken.SelectMany(n => new[] { pairs[n].Small, pairs[n].Other })).ToHashSet();
        // Every node that touches a leaf beside a gap: which pieces share it, and which copy each of them has.
        var positions = new HashSet<NodeKey>();
        foreach (var leaf in pieces.Keys) foreach (var key in mesh.Positions(leaf))
            if (!positions.Contains(key) && mesh.CellsAround(key).Any(cell => mesh.LeafOver(cell) is { } over && suspects.Contains(over))) positions.Add(key);
        foreach (var key in positions)
        {
            var touching = mesh.CellsAround(key).Select(mesh.LeafOver).OfType<CellIndex>().Distinct().Where(pieces.ContainsKey).SelectMany(leaf => pieces[leaf]).ToArray();
            var sets = new Sets(touching.Length);
            for (var i = 0; i < touching.Length; i++) for (var j = i + 1; j < touching.Length; j++) if (linked.Contains((touching[i], touching[j]))) sets.Join(i, j);
            var copy = 0;
            foreach (var group in Enumerable.Range(0, touching.Length).GroupBy(sets.Find))
            {
                var members = group.Select(i => touching[i]).ToArray();
                if (members.All(cell => mesh.LocalNode(cell, key) < 0)) continue;
                var own = key with { Copy = copy };
                map.around[own] = members;
                CellIndex? host = null;
                foreach (var cell in members)
                {
                    var node = mesh.LocalNode(cell, key);
                    if (node < 0) { if (host is null || mesh.SizeOf(cell) > mesh.SizeOf(host.Value)) host = cell; continue; }
                    if (!map.copies.TryGetValue(cell, out var numbers)) map.copies[cell] = numbers = new int[mesh.Basis.Count];
                    numbers[node] = copy;
                }
                if (host is { } larger) map.hosts[own] = larger;
                copy++;
            }
        }
        return map;
    }

    // The pieces on either side of a shared face that material joins through it.
    private static IReadOnlyList<(int, int)> Through(IContinuumRegion region, BoundingBox3D small, BoundingBox3D other, int axis, bool up, CellPieces? a, CellPieces? b)
    {
        var both = new BoundingBox3D(new(Math.Min(small.Min.X, other.Min.X), Math.Min(small.Min.Y, other.Min.Y), Math.Min(small.Min.Z, other.Min.Z)),
            new(Math.Max(small.Max.X, other.Max.X), Math.Max(small.Max.Y, other.Max.Y), Math.Max(small.Max.Z, other.Max.Z)));
        if (MaterialTrace.Near(region, both) is not { } trace) return [(0, 0)];
        double[] low = [small.Min.X, small.Min.Y, small.Min.Z], high = [small.Max.X, small.Max.Y, small.Max.Z];
        var inset = CellPieces.Inset(high[axis] - low[axis]); int p = (axis + 1) % 3, q = (axis + 2) % 3;
        foreach (var d in new[] { p, q }) { var edge = CellPieces.Inset(high[d] - low[d]); low[d] += edge; high[d] -= edge; }
        var plane = up ? high[axis] - inset : low[axis] + inset;
        var across = new Vector3D(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0) * (up ? 2 * inset : -2 * inset);
        Point3D At(double s, double t)
        {
            Span<double> c = stackalloc double[3]; c[axis] = plane; c[p] = low[p] + s * (high[p] - low[p]); c[q] = low[q] + t * (high[q] - low[q]);
            return new(c[0], c[1], c[2]);
        }
        var result = new SortedSet<(int, int)>();
        bool Look(IEnumerable<double> stations)
        {
            var seen = false;
            foreach (var station in stations) foreach (var turned in new[] { false, true })
            {
                Point3D Along(double t) => turned ? At(station, t) : At(t, station);
                foreach (var (from, to) in trace.Runs(Along(0), Along(1))) foreach (var share in new[] { .5, .1, .9 })
                {
                    seen = true; var here = Along(from + (to - from) * share); var there = here + across;
                    if (!trace.Holds(there)) continue;
                    result.Add((a?.At(here) ?? 0, b?.At(there) ?? 0));
                    if (a is null && b is null) return true;
                    break;
                }
            }
            return seen;
        }
        // Material narrower than the spacing of the lines may still cross a face that looks empty.
        if (!Look(CellPieces.Stations)) Look(Enumerable.Range(0, FineLines).Select(i => (i + .5) / FineLines));
        if (result.Count == 0 && a is null && b is null)
        {
            // The whole face lies in a void. Beside a round one the two cells' material meets again just past the face, and the
            // void is wide there or has material facing across it along one side of the face only.
            double from = up ? low[axis] : (axis == 0 ? other.Min.X : axis == 1 ? other.Min.Y : other.Min.Z), to = up ? (axis == 0 ? other.Max.X : axis == 1 ? other.Max.Y : other.Max.Z) : high[axis], face = up ? high[axis] : low[axis];
            double least = double.PositiveInfinity, most = 0; var rows = new HashSet<double>(); var columns = new HashSet<double>(); var near = new List<Point3D>(); var far = new List<Point3D>();
            foreach (var s in CellPieces.Stations) foreach (var t in CellPieces.Stations)
            {
                Point3D Deep(double x) { Span<double> c = stackalloc double[3]; c[axis] = x; c[p] = low[p] + s * (high[p] - low[p]); c[q] = low[q] + t * (high[q] - low[q]); return new(c[0], c[1], c[2]); }
                var runs = trace.Runs(Deep(from), Deep(to)); var split = (face - from) / (to - from);
                var before = runs.Where(r => r.To <= split).Select(r => ((double, double)?)r).LastOrDefault(); var after = runs.Where(r => r.From >= split).Select(r => ((double, double)?)r).FirstOrDefault();
                if (before is { } x0) (up ? near : far).Add(Deep(from + (to - from) * (x0.Item1 + x0.Item2) / 2));
                if (after is { } x1) (up ? far : near).Add(Deep(from + (to - from) * (x1.Item1 + x1.Item2) / 2));
                if (before is null && after is null) continue;
                // On one side only: the void is wider than a cell there.
                if (before is not { } l || after is not { } r) { most = Math.Max(most, 1); continue; }
                var gap = (r.Item1 - l.Item2) * (to - from) / (high[axis] - low[axis]); rows.Add(s); columns.Add(t); least = Math.Min(least, gap); most = Math.Max(most, gap);
            }
            // A gap has material facing material. Without that there are no two sides to tell apart.
            if (rows.Count == 0 || (CellPieces.IsRound(least, most) || rows.Count == 1 || columns.Count == 1) && CellPieces.MeetBeyond(region, both, near, far)) return [(0, 0)];
        }
        return result.ToArray();
    }
}
