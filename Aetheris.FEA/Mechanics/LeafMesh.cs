using System.Collections;
using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>A box of space whose lattice cells should be split until they reach <see cref="Level"/>.</summary>
public readonly record struct RefinementBox(BoundingBox3D Bounds, int Level);

/// <summary>A node by its place on the node lattice. Where a gap runs through it, each side has a copy of its own.</summary>
internal readonly record struct NodeKey(int I, int J, int K, int Copy = 0)
{
    public static implicit operator NodeKey((int I, int J, int K) at) => new(at.I, at.J, at.K);
    public static implicit operator (int I, int J, int K)(NodeKey key) => (key.I, key.J, key.K);
}

/// <summary>Identity of a leaf that does not change as finer levels are added: its analysis cell, level and position within it.</summary>
internal readonly record struct LeafKey(int I, int J, int K, int Level, int SubI, int SubJ, int SubK, int Piece = 0);

/// <summary>
/// Work that repeated solves of one analysis on one lattice can share: the lattice classification, the classification
/// of split cells, and cut-leaf quadrature. Regions are immutable, so a cached answer is the answer.
/// </summary>
internal sealed class RefinementCache
{
    public ContinuumGridResult? Grid { get; set; }
    public LatticeSpec? GridLattice { get; set; }
    public System.Collections.Concurrent.ConcurrentDictionary<LeafKey, CellClassification> Classifications { get; } = new();
    public System.Collections.Concurrent.ConcurrentDictionary<(LeafKey Leaf, int Samples), MechanicsQuadraturePlan> Plans { get; } = new();
    public System.Collections.Concurrent.ConcurrentDictionary<LeafKey, List<(double Xi, double Eta, double Zeta)>> SurfacePoints { get; } = new();
    /// <summary>Stiffness of cut quadratic cells. The material does not change within a study.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<LeafKey, double[,]> Stiffness { get; } = new();
    /// <summary>The separate pieces of material in cut leaves; null for one piece.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<LeafKey, CellPieces?> Pieces { get; } = new();
    /// <summary>Which pieces of two leaves that share a face are joined through it.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<(LeafKey Small, int Axis, bool Up, LeafKey Other), IReadOnlyList<(int A, int B)>> Links { get; } = new();
}

/// <summary>
/// The cells a solve integrates over: the analysis lattice, optionally split as an octree. Leaves are identified by
/// their minimum corner on the finest lattice, so node keys stay integer lattice coordinates at every level. Without
/// refinement there is one level and every leaf is a lattice cell. Neighbouring leaves differ by at most one level
/// (2:1 balance); a node of a smaller leaf that lies inside a face or edge of a larger one is a hanging node, and
/// follows the larger leaf's field.
/// </summary>
internal sealed class LeafMesh
{
    private readonly Dictionary<CellIndex, int> sizes;

    private LeafMesh(LatticeSpec lattice, int levels, IReadOnlyList<ContinuumCell> leaves, Dictionary<CellIndex, int> sizes, CellBasis? basis)
    {
        Basis = basis ?? CellBasis.Linear;
        Base = lattice;
        Levels = levels;
        Scale = 1 << levels;
        Fine = levels == 0 ? lattice : new LatticeSpec(lattice.Bounds, lattice.CountX * Scale, lattice.CountY * Scale, lattice.CountZ * Scale);
        NodeLattice = Basis.Order == 1 ? Fine : new LatticeSpec(lattice.Bounds, Fine.CountX * Basis.Order, Fine.CountY * Basis.Order, Fine.CountZ * Basis.Order);
        Leaves = leaves;
        this.sizes = sizes;
    }

    /// <summary>The analysis lattice; refinement splits its cells.</summary>
    public LatticeSpec Base { get; }
    /// <summary>The lattice of the smallest leaves; leaf indices are on it.</summary>
    public LatticeSpec Fine { get; }
    /// <summary>The lattice of the nodes: <see cref="Fine"/>, halved for quadratic cells. Node keys are on it.</summary>
    public LatticeSpec NodeLattice { get; }
    public CellBasis Basis { get; }
    public int Levels { get; }
    /// <summary>Finest-lattice cells per analysis-lattice cell along each axis.</summary>
    public int Scale { get; }
    public IReadOnlyList<ContinuumCell> Leaves { get; }
    public bool IsRefined => Levels > 0;
    public int CutLeafCount => Leaves.Count(leaf => leaf.Classification == CellClassification.Cut);

    /// <summary>Which pieces of material the leaves hold and how they join. Null when no gap runs through or between leaves.</summary>
    public PieceMap? Pieces { get; set; }

    /// <summary>Edge length of a leaf, in finest-lattice cells.</summary>
    public int SizeOf(CellIndex leaf) => sizes.TryGetValue(leaf with { Piece = 0 }, out var size) ? size : 1;

    /// <summary>Refinement level of a leaf: 0 for an analysis-lattice cell.</summary>
    public int LevelOf(CellIndex leaf) => Levels - System.Numerics.BitOperations.Log2((uint)SizeOf(leaf));

    /// <summary>A leaf's nodes.</summary>
    public IEnumerable<NodeKey> Keys(CellIndex leaf) => Pieces is { } pieces ? Positions(leaf).Select((key, node) => key with { Copy = pieces.Copy(leaf, node) }) : Positions(leaf);

    /// <summary>Where a leaf's nodes lie.</summary>
    public IEnumerable<NodeKey> Positions(CellIndex leaf)
    {
        var size = SizeOf(leaf);
        int order = Basis.Order;
        foreach (var o in Basis.Offsets) yield return new(leaf.I * order + o.X * size, leaf.J * order + o.Y * size, leaf.K * order + o.Z * size);
    }

    /// <summary>Which of a leaf's nodes a key is, or -1.</summary>
    public int LocalNode(CellIndex leaf, NodeKey key)
    {
        int size = SizeOf(leaf), i = key.I - leaf.I * Basis.Order, j = key.J - leaf.J * Basis.Order, k = key.K - leaf.K * Basis.Order;
        return i % size != 0 || j % size != 0 || k % size != 0 ? -1 : Basis.IndexOf(i / size, j / size, k / size);
    }

    /// <summary>The finest-lattice cells whose closed box holds a node.</summary>
    public IEnumerable<CellIndex> CellsAround(NodeKey key)
    {
        int order = Basis.Order;
        for (int k = Low(key.K); k <= key.K / order; k++) for (int j = Low(key.J); j <= key.J / order; j++) for (int i = Low(key.I); i <= key.I / order; i++)
            if (i >= 0 && j >= 0 && k >= 0 && i < Fine.CountX && j < Fine.CountY && k < Fine.CountZ) yield return new(i, j, k);
        int Low(int at) => at % order == 0 ? at / order - 1 : at / order;
    }

    public bool Holds(CellIndex cell) => cell.I >= 0 && cell.J >= 0 && cell.K >= 0 && cell.I < Fine.CountX && cell.J < Fine.CountY && cell.K < Fine.CountZ;

    /// <summary>The leaves whose closed box holds a node, or on one side of a gap the pieces there.</summary>
    public IEnumerable<CellIndex> Around(NodeKey key) => Pieces is { } pieces && pieces.Around(key, out var cells) ? cells : CellsAround(key).Select(LeafOver).OfType<CellIndex>().Distinct();

    /// <summary>The leaf that holds a finest-lattice cell.</summary>
    public CellIndex? LeafOver(CellIndex cell)
    {
        for (int size = Scale; size >= 1; size >>= 1)
        {
            var candidate = new CellIndex(cell.I / size * size, cell.J / size * size, cell.K / size * size);
            if (sizes.TryGetValue(candidate, out var actual) ? actual == size : size == 1 && !IsRefined) return candidate;
        }
        return null;
    }

    /// <summary>The leaf whose closed box contains a point, preferring the leaf on the low side of shared faces. For a leaf with several pieces, the one that holds the point.</summary>
    public CellIndex? Locate(Point3D point) => Pieces is { } pieces && LeafAt(point) is { } leaf ? pieces.Resolve(leaf, point) : LeafAt(point);

    /// <summary>Whether a leaf's own piece is the one that holds a point in its box.</summary>
    public bool IsAt(CellIndex leaf, Point3D point) => Pieces is not { } pieces || pieces.Resolve(leaf with { Piece = 0 }, point) == leaf;

    /// <summary>The material a leaf stands for: all of it in its box, or its own piece.</summary>
    public IContinuumRegion Material(IContinuumRegion region, CellIndex leaf) => Pieces?.Restrict(region, leaf) ?? region;

    private CellIndex? LeafAt(Point3D point)
    {
        var f = Fine;
        int Floor(double value, double min, double step, int count) => Math.Clamp((int)Math.Floor((value - min) / step), 0, count - 1);
        int i = Floor(point.X, f.Bounds.Min.X, f.CellSize.X, f.CountX), j = Floor(point.Y, f.Bounds.Min.Y, f.CellSize.Y, f.CountY), k = Floor(point.Z, f.Bounds.Min.Z, f.CellSize.Z, f.CountZ);
        for (int size = Scale; size >= 1; size >>= 1)
        {
            var candidate = new CellIndex(i / size * size, j / size * size, k / size * size);
            if (sizes.TryGetValue(candidate, out var actual) ? actual == size : size == 1 && !IsRefined) return candidate;
        }
        return null;
    }

    public LeafKey KeyOf(CellIndex leaf)
    {
        var size = SizeOf(leaf);
        return new(leaf.I / Scale, leaf.J / Scale, leaf.K / Scale, LevelOf(leaf), leaf.I % Scale / size, leaf.J % Scale / size, leaf.K % Scale / size, leaf.Piece);
    }

    public BoundingBox3D BoundsOf(CellIndex leaf)
    {
        var size = SizeOf(leaf); var step = Fine.CellSize; var origin = Fine.Bounds.Min;
        var min = new Point3D(origin.X + leaf.I * step.X, origin.Y + leaf.J * step.Y, origin.Z + leaf.K * step.Z);
        return new(min, min + step * size);
    }

    public static LeafMesh Uniform(LatticeSpec lattice, ContinuumGridResult grid, CellBasis? basis = null) => new(lattice, 0, grid.Cells, [], basis);

    /// <summary>
    /// Split the cells of <paramref name="grid"/> that overlap a refinement box below its level, then split further
    /// until neighbouring occupied leaves differ by at most one level. A child of an inside cell is inside; a child of
    /// a cut cell is classified again.
    /// </summary>
    public static LeafMesh Build(IContinuumRegion region, LatticeSpec lattice, ContinuumGridResult grid, IReadOnlyList<RefinementBox> boxes, RefinementCache? cache = null, CellBasis? basis = null)
    {
        var levels = boxes.Count == 0 ? 0 : boxes.Max(box => box.Level);
        if (levels <= 0) return Uniform(lattice, grid, basis);
        int scale = 1 << levels;
        var fine = new LatticeSpec(lattice.Bounds, lattice.CountX * scale, lattice.CountY * scale, lattice.CountZ * scale);
        var leaves = new Dictionary<CellIndex, (int Size, CellClassification Classification)>();
        foreach (var cell in grid.Cells)
            leaves[new CellIndex(cell.Index.I * scale, cell.Index.J * scale, cell.Index.K * scale)] = (scale, cell.Classification);

        BoundingBox3D Box(CellIndex index, int size)
        {
            var step = fine.CellSize; var origin = fine.Bounds.Min;
            var min = new Point3D(origin.X + index.I * step.X, origin.Y + index.J * step.Y, origin.Z + index.K * step.Z);
            return new(min, min + step * size);
        }
        int LevelOfSize(int size) => levels - System.Numerics.BitOperations.Log2((uint)size);
        void Split(CellIndex index)
        {
            var (size, classification) = leaves[index];
            leaves.Remove(index);
            int half = size / 2;
            for (int c = 0; c < 2; c++) for (int b = 0; b < 2; b++) for (int a = 0; a < 2; a++)
            {
                var child = new CellIndex(index.I + a * half, index.J + b * half, index.K + c * half);
                var level = levels - System.Numerics.BitOperations.Log2((uint)half);
                var key = new LeafKey(child.I / scale, child.J / scale, child.K / scale, level, child.I % scale / half, child.J % scale / half, child.K % scale / half);
                var kind = classification != CellClassification.Cut ? classification
                    : cache is null ? ContinuumGridClassifier.ClassifyCell(region, Box(child, half))
                    : cache.Classifications.GetOrAdd(key, _ => ContinuumGridClassifier.ClassifyCell(region, Box(child, half)));
                leaves[child] = (half, kind);
            }
        }
        static bool Overlaps(BoundingBox3D a, BoundingBox3D b) =>
            a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Y < b.Max.Y && b.Min.Y < a.Max.Y && a.Min.Z < b.Max.Z && b.Min.Z < a.Max.Z;

        for (int level = 0; level < levels; level++)
        {
            int size = scale >> level;
            var split = leaves.Where(pair => pair.Value.Size == size && pair.Value.Classification != CellClassification.Outside &&
                    boxes.Any(box => box.Level > level && Overlaps(box.Bounds, Box(pair.Key, size))))
                .Select(pair => pair.Key).OrderBy(k => k.K).ThenBy(k => k.J).ThenBy(k => k.I).ToArray();
            foreach (var index in split) Split(index);
        }

        // 2:1 balance across faces, edges and corners between occupied leaves.
        CellIndex? Find(int i, int j, int k)
        {
            if (i < 0 || j < 0 || k < 0 || i >= fine.CountX || j >= fine.CountY || k >= fine.CountZ) return null;
            for (int size = scale; size >= 1; size >>= 1)
            {
                var candidate = new CellIndex(i / size * size, j / size * size, k / size * size);
                if (leaves.TryGetValue(candidate, out var value) && value.Size == size) return candidate;
            }
            return null;
        }
        for (bool changed = true; changed;)
        {
            changed = false;
            var toSplit = new SortedSet<(int K, int J, int I)>();
            foreach (var (index, (size, classification)) in leaves)
            {
                if (classification == CellClassification.Outside || size == scale) continue;
                for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0 && dz == 0) continue;
                    int i = dx < 0 ? index.I - 1 : dx > 0 ? index.I + size : index.I;
                    int j = dy < 0 ? index.J - 1 : dy > 0 ? index.J + size : index.J;
                    int k = dz < 0 ? index.K - 1 : dz > 0 ? index.K + size : index.K;
                    if (Find(i, j, k) is not { } neighbour) continue;
                    var other = leaves[neighbour];
                    if (other.Classification != CellClassification.Outside && LevelOfSize(other.Size) < LevelOfSize(size) - 1)
                        toSplit.Add((neighbour.K, neighbour.J, neighbour.I));
                }
            }
            foreach (var (k, j, i) in toSplit) { Split(new CellIndex(i, j, k)); changed = true; }
        }

        var ordered = leaves.OrderBy(pair => pair.Key.K).ThenBy(pair => pair.Key.J).ThenBy(pair => pair.Key.I)
            .Select(pair => new ContinuumCell(pair.Key, Box(pair.Key, pair.Value.Size), pair.Value.Classification,
                pair.Value.Classification == CellClassification.Inside ? 1 : pair.Value.Classification == CellClassification.Outside ? 0 : .5))
            .ToArray();
        return new(lattice, levels, ordered, leaves.ToDictionary(pair => pair.Key, pair => pair.Value.Size), basis);
    }

    /// <summary>
    /// Hanging nodes among <paramref name="nodeKeys"/>: a node of an occupied leaf that lies on the boundary of a
    /// larger occupied leaf without being one of its nodes. Each maps to the larger leaf's nodes with that leaf's
    /// weights at the node. Those nodes may themselves hang; callers resolve the chain.
    /// </summary>
    public Dictionary<NodeKey, NodeKey[]> HangingNodes(IEnumerable<NodeKey> nodeKeys, IReadOnlySet<CellIndex> occupied, out Dictionary<NodeKey, double[]> weights)
    {
        var result = new Dictionary<NodeKey, NodeKey[]>();
        weights = new();
        if (!IsRefined) return result;
        foreach (var key in nodeKeys)
        {
            CellIndex? host = null; int hostSize = 0;
            if (Pieces is { } pieces && pieces.Around(key, out _)) { host = pieces.Host(key); if (host is { } own) hostSize = SizeOf(own); }
            else foreach (var cell in CellsAround(key))
            {
                if (LeafOver(cell) is not { } found || !occupied.Contains(found)) continue;
                var s = SizeOf(found);
                if (s > hostSize && LocalNode(found, key) < 0) { host = found; hostSize = s; }
            }
            if (host is not { } h) continue;
            double span = hostSize * Basis.Order;
            result[key] = Keys(h).ToArray();
            weights[key] = Basis.Shape(2 * (key.I - h.I * Basis.Order) / span - 1, 2 * (key.J - h.J * Basis.Order) / span - 1, 2 * (key.K - h.K * Basis.Order) / span - 1);
        }
        return result;
    }
}

/// <summary>Node ids keyed by finest-lattice coordinates, together with the leaves that own them.</summary>
internal sealed class NodeTable(LeafMesh mesh, Dictionary<NodeKey, int> ids) : IReadOnlyDictionary<NodeKey, int>
{
    public LeafMesh Mesh { get; } = mesh;
    public IEnumerable<NodeKey> CellKeys(CellIndex leaf) => Mesh.Keys(leaf);
    public int this[NodeKey key] => ids[key];
    public IEnumerable<NodeKey> Keys => ids.Keys;
    public IEnumerable<int> Values => ids.Values;
    public int Count => ids.Count;
    public bool ContainsKey(NodeKey key) => ids.ContainsKey(key);
    public bool TryGetValue(NodeKey key, out int value) => ids.TryGetValue(key, out value);
    public IEnumerator<KeyValuePair<NodeKey, int>> GetEnumerator() => ids.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
