namespace Aetheris.Sparse;

/// <summary>Fill-reducing symmetric orderings.</summary>
public enum SparseOrdering
{
    /// <summary>Rows in their given order.</summary>
    Natural,
    /// <summary>Minimum degree on the explicit elimination graph. Ties go to the lower index, so the order is deterministic.</summary>
    MinimumDegree,
}

/// <summary>
/// Sparse Cholesky A = P' L L' P for symmetric positive definite matrices. The ordering and the factor's structure are
/// computed once (<see cref="Analyze"/>), and a matrix with the same pattern can be refactored without repeating them.
/// The factorization is multifrontal: columns with the same structure form a supernode, whose rows are gathered into a
/// dense front and factored there, so almost all the arithmetic runs in one dense kernel. A nonpositive pivot is
/// reported instead of repaired. Solves are exact up to rounding: there is no tolerance and no iteration count. The
/// result does not depend on the number of threads.
/// </summary>
public sealed class SparseCholesky
{
    // All structure is in blocks of `block` consecutive rows. Supernode s holds block columns first[s]..first[s+1]-1,
    // and rows[s] lists the block rows below them, ascending.
    private readonly int block;
    private readonly int[] permutation, inverse, first, parent;
    private readonly int[][] rows, children;
    private readonly double[][] panels;      // row-major, (columns + rows below) x columns
    private readonly double[] work;
    private readonly int largestFront;

    private SparseCholesky(int block, int[] permutation, int[] inverse, int[] first, int[] parent, int[][] rows)
    {
        this.block = block;
        this.permutation = permutation;
        this.inverse = inverse;
        this.first = first;
        this.parent = parent;
        this.rows = rows;
        int count = rows.Length;
        var lists = new List<int>[count];
        for (int s = 0; s < count; s++) lists[s] = [];
        long entries = 0;
        for (int s = 0; s < count; s++)
        {
            if (parent[s] >= 0) lists[parent[s]].Add(s);
            long columns = (long)block * (first[s + 1] - first[s]), below = (long)block * rows[s].Length;
            entries += columns * (columns + 1) / 2 + columns * below;
            FactorOperations += columns * (columns + below) * (columns + below);
            largestFront = Math.Max(largestFront, checked((int)(columns + below)));
        }
        FactorNonzeros = entries;
        children = lists.Select(list => list.ToArray()).ToArray();
        panels = new double[count][];
        work = new double[permutation.Length];
    }

    public int Size => permutation.Length;
    /// <summary>Entries stored in L, diagonal included. Blocks and merged supernodes store some zeros.</summary>
    public long FactorNonzeros { get; }
    /// <summary>A bound on the multiply-adds of one factorization, for deciding whether to run it.</summary>
    public double FactorOperations { get; }
    /// <summary>Row i of the factored system is row Permutation[i] of the original.</summary>
    public ReadOnlySpan<int> Permutation => permutation;

    /// <summary>
    /// Order the matrix and size its factor. Nothing numeric is read. <paramref name="blockSize"/> says that rows come in
    /// groups that belong together, such as the three displacements of a node; they are ordered as one.
    /// </summary>
    public static SparseCholesky Analyze(CsrMatrix matrix, SparseOrdering ordering = SparseOrdering.MinimumDegree, int blockSize = 1) =>
        Analyze(matrix, blockSize, ordering == SparseOrdering.MinimumDegree ? MinimumDegreeOrder : null);

    /// <summary>
    /// Order by nested dissection of where the blocks are: each plane is the one across which the fewest
    /// blocks are coupled, and the blocks along it come after both sides. For a solid this gives less fill than minimum degree. One coordinate array per
    /// axis, one value per block.
    /// </summary>
    public static SparseCholesky Analyze(CsrMatrix matrix, int blockSize, double[][] coordinates)
    {
        ArgumentNullException.ThrowIfNull(coordinates);
        if (coordinates.Length == 0 || coordinates.Any(axis => axis.Length * blockSize != matrix.RowCount)) throw new ArgumentException("Expected one coordinate per block on each axis.");
        return Analyze(matrix, blockSize, graph => NestedDissectionOrder(graph, coordinates));
    }

    private static SparseCholesky Analyze(CsrMatrix matrix, int blockSize, Func<int[][], int[]>? ordering)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        if (matrix.RowCount != matrix.ColumnCount) throw new ArgumentException("Expected a square matrix.");
        if (blockSize < 1 || matrix.RowCount % blockSize != 0) throw new ArgumentException("The block size must divide the number of rows.");
        var graph = BlockGraph(matrix, blockSize);
        int n = graph.Length;
        var order = ordering is not null ? ordering(graph) : Enumerable.Range(0, n).ToArray();
        var place = new int[n];
        var tree = EliminationTree(graph, order, place);
        if (ordering is not null)
        {
            // An equivalent order in which every subtree is contiguous, so supernodes are too.
            order = Postorder(tree).Select(i => order[i]).ToArray();
            tree = EliminationTree(graph, order, place);
        }

        // Column counts of L by walking each row's subtree once.
        var counts = new int[n];
        var mark = new int[n];
        var childCount = new int[n];
        Array.Fill(mark, -1);
        for (int k = 0; k < n; k++)
        {
            if (tree[k] >= 0) childCount[tree[k]]++;
            counts[k]++;
            mark[k] = k;
            foreach (int neighbour in graph[order[k]])
                for (int j = place[neighbour]; j < k && mark[j] != k; j = tree[j]) { mark[j] = k; counts[j]++; }
        }

        // Fundamental supernodes, then merges into the parent where few zeros are added.
        var starts = new List<int>();
        for (int j = 0; j < n; j++)
            if (j == 0 || tree[j - 1] != j || counts[j - 1] != counts[j] + 1 || childCount[j] != 1) starts.Add(j);
        var merged = new List<(int First, int Columns, int Height, long Zeros)>();
        foreach (var (start, index) in starts.Select((start, index) => (start, index)))
        {
            int end = index + 1 < starts.Count ? starts[index + 1] : n;
            var current = (First: start, Columns: end - start, Height: counts[start], Zeros: 0L);
            // Only the supernode that ends just before this one can join it, and only if this one is its parent.
            while (merged.Count > 0)
            {
                var last = merged[^1];
                if (last.First + last.Columns != current.First || tree[current.First - 1] < current.First || tree[current.First - 1] >= current.First + current.Columns) break;
                int columns = last.Columns + current.Columns, height = last.Columns + current.Height;
                long stored = (long)columns * height - (long)columns * (columns - 1) / 2;
                long zeros = last.Zeros + current.Zeros + (long)last.Columns * (height - last.Height);
                double share = (double)zeros / stored;
                int width = columns * blockSize;
                if (!(width <= 8 || width <= 24 && share < .5 || width <= 96 && share < .12 || share < .04)) break;
                current = (last.First, columns, height, zeros);
                merged.RemoveAt(merged.Count - 1);
            }
            merged.Add(current);
        }

        int nodes = merged.Count;
        var first = new int[nodes + 1];
        first[nodes] = n;
        var owner = new int[n];
        for (int s = 0; s < nodes; s++)
        {
            first[s] = merged[s].First;
            for (int j = 0; j < merged[s].Columns; j++) owner[first[s] + j] = s;
        }
        var rows = new int[nodes][];
        var parent = new int[nodes];
        var pending = new List<int>[nodes];
        var found = new List<int>();
        Array.Fill(mark, -1);
        for (int s = 0; s < nodes; s++)
        {
            found.Clear();
            int last = first[s + 1];
            void Add(int row) { if (row >= last && mark[row] != s) { mark[row] = s; found.Add(row); } }
            for (int j = first[s]; j < last; j++) foreach (int neighbour in graph[order[j]]) Add(place[neighbour]);
            if (pending[s] is { } from) foreach (int child in from) foreach (int row in rows[child]) Add(row);
            var below = found.ToArray();
            Array.Sort(below);
            rows[s] = below;
            parent[s] = below.Length == 0 ? -1 : owner[below[0]];
            if (parent[s] >= 0) (pending[parent[s]] ??= []).Add(s);
        }

        var permutation = new int[matrix.RowCount];
        var inverse = new int[matrix.RowCount];
        for (int i = 0; i < n; i++)
            for (int c = 0; c < blockSize; c++)
            {
                permutation[i * blockSize + c] = order[i] * blockSize + c;
                inverse[order[i] * blockSize + c] = i * blockSize + c;
            }
        return new SparseCholesky(blockSize, permutation, inverse, first, parent, rows);
    }

    /// <summary>Analyze and factor in one step.</summary>
    public static SparseCholesky Factor(CsrMatrix matrix, SparseOrdering ordering = SparseOrdering.MinimumDegree, int blockSize = 1)
    {
        var factor = Analyze(matrix, ordering, blockSize);
        factor.Refactor(matrix);
        return factor;
    }

    /// <summary>Compute L for a matrix with the analyzed pattern.</summary>
    public void Refactor(CsrMatrix matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        if (matrix.RowCount != Size || matrix.ColumnCount != Size) throw new ArgumentException("Matrix size differs from the analysis.");
        var pool = System.Buffers.ArrayPool<double>.Shared;
        var fronts = new double[]?[rows.Length];
        var local = new int[Size / block];           // block row -> position in the current front
        Array.Fill(local, -1);
        var offsets = matrix.RowOffsets;
        var columns = matrix.ColumnIndices;
        var entries = matrix.Values;
        var kernel = new DenseKernel();
        try
        {
            for (int s = 0; s < rows.Length; s++)
            {
                int start = first[s], width = first[s + 1] - start, below = rows[s].Length, order = block * (width + below), pivots = block * width;
                for (int j = 0; j < width; j++) local[start + j] = j;
                for (int r = 0; r < below; r++) local[rows[s][r]] = width + r;
                var front = fronts[s] = pool.Rent(checked(order * order));
                Array.Clear(front, 0, order * order);

                // The matrix's own entries of these columns, on and below the diagonal.
                for (int c = 0; c < pivots; c++)
                {
                    int column = start * block + c, original = permutation[column];
                    for (int e = offsets[original]; e < offsets[original + 1]; e++)
                    {
                        int row = inverse[columns[e]];
                        if (row < column) continue;
                        int position = local[row / block];
                        if (position < 0) throw new InvalidOperationException("The matrix has entries outside the analyzed pattern.");
                        front[(position * block + row % block) * order + c] += entries[e];
                    }
                }
                foreach (int child in children[s])
                {
                    ExtendAdd(child, fronts[child]!, front, order, local);
                    pool.Return(fronts[child]!);
                    fronts[child] = null;
                }
                int failed = kernel.Factor(front, order, pivots);
                if (failed >= 0)
                    throw new InvalidOperationException($"Sparse Cholesky met a nonpositive or invalid pivot at row {permutation[start * block + failed]} ({front[failed * order + failed]:R}); the matrix is not positive definite.");

                var panel = panels[s] ??= new double[checked(order * pivots)];
                for (int r = 0; r < order; r++) Array.Copy(front, r * order, panel, r * pivots, pivots);
                for (int j = 0; j < width; j++) local[start + j] = -1;
                foreach (int r in rows[s]) local[r] = -1;
                if (parent[s] < 0) { pool.Return(front); fronts[s] = null; }
            }
        }
        finally
        {
            foreach (var front in fronts) if (front is not null) pool.Return(front);
        }
    }

    // Add the child's remaining lower triangle to the rows of the parent's front that it belongs to.
    private void ExtendAdd(int child, double[] source, double[] target, int targetOrder, int[] local)
    {
        int skip = first[child + 1] - first[child], below = rows[child].Length, order = block * (skip + below);
        var place = rows[child];
        for (int r = 0; r < below; r++)
        {
            int targetRow = local[place[r]] * block, sourceRow = (skip + r) * block;
            for (int q = 0; q <= r; q++)
            {
                // Runs of neighbouring blocks move together.
                int run = q, column = local[place[q]];
                while (run < r && local[place[run + 1]] == column + (run + 1 - q)) run++;
                int length = (run - q + 1) * block;
                for (int c = 0; c < block; c++)
                    DenseKernel.Add(source.AsSpan((sourceRow + c) * order + (skip + q) * block, length), target.AsSpan((targetRow + c) * targetOrder + column * block, length));
                q = run;
            }
        }
    }

    /// <summary>Solve A x = b. Reuse sequentially; each concurrent solve needs its own factor.</summary>
    public void Solve(ReadOnlySpan<double> rhs, Span<double> solution)
    {
        int n = Size;
        if (rhs.Length != n || solution.Length != n || rhs.Overlaps(solution))
            throw new ArgumentException("Expected disjoint vectors matching the factor.");
        var y = work;
        var gathered = new double[largestFront];
        for (int i = 0; i < n; i++) y[i] = rhs[permutation[i]];
        for (int s = 0; s < rows.Length; s++)
        {
            int start = first[s] * block, pivots = first[s + 1] * block - start;
            var panel = panels[s];
            var x = y.AsSpan(start, pivots);
            for (int r = 0; r < pivots; r++) x[r] = (x[r] - DenseKernel.Dot(panel.AsSpan(r * pivots, r), x)) / panel[r * pivots + r];
            for (int r = 0; r < rows[s].Length; r++)
                for (int c = 0; c < block; c++)
                    y[rows[s][r] * block + c] -= DenseKernel.Dot(panel.AsSpan((pivots + r * block + c) * pivots, pivots), x);
        }
        for (int s = rows.Length - 1; s >= 0; s--)
        {
            int start = first[s] * block, pivots = first[s + 1] * block - start;
            var panel = panels[s];
            var x = y.AsSpan(start, pivots);
            for (int r = 0; r < rows[s].Length; r++)
                for (int c = 0; c < block; c++)
                    DenseKernel.SubtractScaled(panel.AsSpan((pivots + r * block + c) * pivots, pivots), y[rows[s][r] * block + c], x);
            for (int r = pivots - 1; r >= 0; r--)
            {
                x[r] /= panel[r * pivots + r];
                DenseKernel.SubtractScaled(panel.AsSpan(r * pivots, r), x[r], x);
            }
        }
        for (int i = 0; i < n; i++) solution[permutation[i]] = y[i];
    }

    // Neighbours of each block, symmetric, without the block itself. Structural zeros count.
    private static int[][] BlockGraph(CsrMatrix matrix, int block)
    {
        int n = matrix.RowCount / block;
        var lists = new List<int>[n];
        var seen = new int[n];
        Array.Fill(seen, -1);
        bool symmetric = true;
        for (int i = 0; i < n; i++)
        {
            var list = lists[i] = [];
            for (int row = i * block; row < (i + 1) * block; row++)
                for (int e = matrix.RowOffsets[row]; e < matrix.RowOffsets[row + 1]; e++)
                {
                    int j = matrix.ColumnIndices[e] / block;
                    if (j != i && seen[j] != i) { seen[j] = i; list.Add(j); }
                }
            list.Sort();
        }
        for (int i = 0; i < n && symmetric; i++)
            foreach (int j in lists[i]) if (lists[j].BinarySearch(i) < 0) { symmetric = false; break; }
        if (!symmetric)
        {
            var union = lists.Select(list => new SortedSet<int>(list)).ToArray();
            for (int i = 0; i < n; i++) foreach (int j in lists[i]) union[j].Add(i);
            return union.Select(set => set.ToArray()).ToArray();
        }
        return lists.Select(list => list.ToArray()).ToArray();
    }

    // Liu's algorithm with path compression. Fills `place`, the inverse of `order`.
    private static int[] EliminationTree(int[][] graph, int[] order, int[] place)
    {
        int n = order.Length;
        for (int i = 0; i < n; i++) place[order[i]] = i;
        var parent = new int[n];
        var ancestor = new int[n];
        for (int k = 0; k < n; k++)
        {
            parent[k] = ancestor[k] = -1;
            foreach (int neighbour in graph[order[k]])
                for (int j = place[neighbour]; j != -1 && j < k; )
                {
                    int next = ancestor[j];
                    ancestor[j] = k;
                    if (next == -1) { parent[j] = k; break; }
                    j = next;
                }
        }
        return parent;
    }

    private static int[] Postorder(int[] parent)
    {
        int n = parent.Length;
        var head = new int[n];
        var next = new int[n];
        Array.Fill(head, -1);
        var stack = new Stack<int>();
        for (int i = n - 1; i >= 0; i--) if (parent[i] >= 0) { next[i] = head[parent[i]]; head[parent[i]] = i; }
        var order = new int[n];
        int count = 0;
        for (int root = 0; root < n; root++)
        {
            if (parent[root] >= 0) continue;
            stack.Push(root);
            while (stack.Count > 0)
            {
                int i = stack.Peek();
                if (head[i] >= 0) { int child = head[i]; head[i] = next[child]; stack.Push(child); }
                else { stack.Pop(); order[count++] = i; }
            }
        }
        return order;
    }

    private static int[] NestedDissectionOrder(int[][] graph, double[][] coordinates)
    {
        const int leaf = 64;
        int n = graph.Length;
        var order = new int[n];
        var side = new int[n];                   // which part each block is in; parts are numbered as they are made
        int parts = 0;
        var local = new int[n];
        // Work with the positions of the final order from the back: separators first.
        void Divide(int[] blocks, int end)
        {
            int part = ++parts;
            foreach (int i in blocks) side[i] = part;
            if (blocks.Length > leaf)
            {
                var (axis, middle) = Plane(blocks, part);
                var right = blocks.Where(i => axis[i] > middle).ToArray();
                if (right.Length > 0 && right.Length < blocks.Length)
                {
                    int other = ++parts;
                    foreach (int i in right) side[i] = other;
                    var cut = blocks.Where(i => side[i] == part && graph[i].Any(j => side[j] == other)).ToArray();
                    foreach (int i in cut) side[i] = 0;
                    var left = blocks.Where(i => side[i] == part).ToArray();
                    if (cut.Length < blocks.Length / 2)
                    {
                        Array.Copy(cut, 0, order, end - cut.Length, cut.Length);
                        Divide(right, end - cut.Length);
                        Divide(left, end - cut.Length - right.Length);
                        return;
                    }
                    foreach (int i in blocks) side[i] = part;
                }
            }
            for (int i = 0; i < blocks.Length; i++) local[blocks[i]] = i;
            var inner = blocks.Select(i => graph[i].Where(j => side[j] == part).Select(j => local[j]).ToArray()).ToArray();
            var within = MinimumDegreeOrder(inner);
            for (int i = 0; i < blocks.Length; i++) order[end - blocks.Length + i] = blocks[within[i]];
        }
        // The plane that separates the blocks with the fewest coupled across it, of all those along the three axes that
        // leave at least three tenths on each side. A block is in the separator when its farthest neighbour is past the plane.
        (double[] Axis, double At) Plane(int[] blocks, int part)
        {
            var best = (Axis: coordinates[0], At: 0d);
            double lowest = double.PositiveInfinity;
            foreach (var axis in coordinates)
            {
                var values = blocks.Select(i => axis[i]).ToArray();
                Array.Sort(values);
                int distinct = 0;
                var below = new List<int>();            // how many blocks lie at or before each distinct value
                for (int i = 0; i < values.Length; i++)
                {
                    if (i == 0 || values[i] != values[distinct - 1]) { values[distinct++] = values[i]; below.Add(0); }
                    below[^1] = i + 1;
                }
                var crossing = new int[distinct + 1];
                foreach (int i in blocks)
                {
                    double far = axis[i];
                    foreach (int j in graph[i]) if (side[j] == part && axis[j] > far) far = axis[j];
                    if (far == axis[i]) continue;
                    crossing[Array.BinarySearch(values, 0, distinct, axis[i])]++;
                    crossing[Array.BinarySearch(values, 0, distinct, far)]--;
                }
                for (int k = 0, open = 0; k + 1 < distinct; k++)
                {
                    open += crossing[k];
                    double share = (double)below[k] / blocks.Length, uneven = Math.Abs(share - .5);
                    double cost = open * (1 + 2 * uneven) + (uneven > .2 ? blocks.Length * (1 + uneven) : 0);
                    if (cost < lowest) { lowest = cost; best = (axis, values[k]); }
                }
            }
            return best;
        }
        Divide(Enumerable.Range(0, n).ToArray(), n);
        return order;
    }

    /// <summary>
    /// Minimum degree on the quotient graph, with approximate external degrees (Amestoy, Davis and Duff, 1996). An
    /// eliminated vertex becomes an element that stands for its clique, so fill is never formed explicitly; elements
    /// covered by a new one are absorbed, and edges inside it are pruned. The degree bound is the published one:
    /// min(remaining, d + |Lp|, |Ai| + |Lp| + sum over other elements e of |Le \ Lp|). Deterministic for a given matrix.
    /// </summary>
    private static int[] MinimumDegreeOrder(int[][] graph)
    {
        int n = graph.Length;
        var variables = new List<int>[n];        // Ai: variable neighbours
        var elements = new List<int>[n];         // Ei: adjacent elements
        var members = new List<int>?[n];         // Le: variables of element e
        for (int i = 0; i < n; i++) { variables[i] = [.. graph[i]]; elements[i] = []; }

        var state = new byte[n];                 // 0 variable, 1 element, 2 absorbed element
        var degree = new int[n];
        var head = new int[n + 1];
        var next = new int[n];
        var previous = new int[n];
        Array.Fill(head, -1);
        void Insert(int i)
        {
            int d = degree[i];
            next[i] = head[d];
            previous[i] = -1;
            if (head[d] != -1) previous[head[d]] = i;
            head[d] = i;
        }
        void Remove(int i)
        {
            if (previous[i] != -1) next[previous[i]] = next[i];
            else head[degree[i]] = next[i];
            if (next[i] != -1) previous[next[i]] = previous[i];
        }
        for (int i = n - 1; i >= 0; i--)        // so the lowest index heads each bucket
        {
            degree[i] = variables[i].Count;
            Insert(i);
        }

        var order = new int[n];
        var inPivot = new int[n];
        var w = new int[n];
        var touched = new int[n];
        Array.Fill(inPivot, -1);
        Array.Fill(touched, -1);
        int minimum = 0;
        for (int k = 0; k < n; k++)
        {
            while (head[minimum] == -1) minimum++;
            int p = head[minimum];
            Remove(p);
            order[k] = p;

            // Lp: the pivot's variables plus the members of every element it touches (all absorbed into p).
            var pivotMembers = new List<int>();
            inPivot[p] = k;
            foreach (int e in elements[p])
            {
                if (state[e] != 1) continue;
                foreach (int v in members[e]!)
                    if (state[v] == 0 && inPivot[v] != k) { inPivot[v] = k; pivotMembers.Add(v); }
                state[e] = 2;
                members[e] = null;
            }
            foreach (int v in variables[p])
                if (state[v] == 0 && inPivot[v] != k) { inPivot[v] = k; pivotMembers.Add(v); }
            state[p] = 1;
            members[p] = pivotMembers;
            variables[p] = [];
            elements[p] = [];

            // Update each member's lists: drop the pivot, absorbed elements and edges now inside Lp; add element p.
            foreach (int i in pivotMembers)
            {
                Remove(i);
                variables[i].RemoveAll(j => j == p || inPivot[j] == k);
                elements[i].RemoveAll(e => state[e] != 1);
                elements[i].Add(p);
            }

            // |Le \ Lp| for every other element next to Lp, by subtracting the members it shares with Lp.
            foreach (int i in pivotMembers)
                foreach (int e in elements[i])
                {
                    if (e == p) continue;
                    if (touched[e] != k) { touched[e] = k; w[e] = members[e]!.Count; }
                    w[e]--;
                }

            int remaining = n - k - 1, external = pivotMembers.Count;
            foreach (int i in pivotMembers)
            {
                long bound = variables[i].Count + external - 1;
                foreach (int e in elements[i]) if (e != p) bound += w[e];
                long d = Math.Min(Math.Min((long)remaining, (long)degree[i] + external - 1), bound);
                degree[i] = (int)Math.Max(0, d);
                Insert(i);
                if (degree[i] < minimum) minimum = degree[i];
            }
        }
        return order;
    }
}
