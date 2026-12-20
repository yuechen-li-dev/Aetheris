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
/// The factorization reads the lower triangle, including structural zeros, and reports a nonpositive pivot instead of
/// repairing it. Solves are exact up to rounding: there is no tolerance and no iteration count.
/// </summary>
public sealed class SparseCholesky
{
    private readonly int[] permutation, inverse, columnStart, parent;
    private readonly int[] rowIndex;
    private readonly double[] values;
    private readonly double[] work;

    private SparseCholesky(int[] permutation, int[] inverse, int[] parent, int[] columnStart)
    {
        this.permutation = permutation;
        this.inverse = inverse;
        this.parent = parent;
        this.columnStart = columnStart;
        rowIndex = new int[columnStart[^1]];
        values = new double[columnStart[^1]];
        work = new double[permutation.Length];
    }

    public int Size => permutation.Length;
    /// <summary>Entries in L, diagonal included.</summary>
    public int FactorNonzeros => columnStart[^1];
    /// <summary>Row i of the factored system is row Permutation[i] of the original.</summary>
    public ReadOnlySpan<int> Permutation => permutation;

    /// <summary>Order the matrix and size its factor. Nothing numeric is read.</summary>
    public static SparseCholesky Analyze(CsrMatrix matrix, SparseOrdering ordering = SparseOrdering.MinimumDegree)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        if (matrix.RowCount != matrix.ColumnCount) throw new ArgumentException("Expected a square matrix.");
        int n = matrix.RowCount;
        var permutation = ordering == SparseOrdering.MinimumDegree ? MinimumDegreeOrder(matrix) : Enumerable.Range(0, n).ToArray();
        var inverse = new int[n];
        for (int i = 0; i < n; i++) inverse[permutation[i]] = i;

        // Elimination tree of C = P A P' with path compression (Liu), then the row structure of L by walking each
        // row's subtree once to count its columns.
        var parent = new int[n];
        var ancestor = new int[n];
        var counts = new int[n];
        var mark = new int[n];
        for (int k = 0; k < n; k++)
        {
            parent[k] = -1;
            ancestor[k] = -1;
            foreach (int i in LowerNeighbours(matrix, permutation, inverse, k))
            {
                for (int j = i; j != -1 && j < k; )
                {
                    int next = ancestor[j];
                    ancestor[j] = k;
                    if (next == -1) { parent[j] = k; break; }
                    j = next;
                }
            }
        }
        Array.Fill(mark, -1);
        for (int k = 0; k < n; k++)
        {
            counts[k]++;                 // the diagonal
            mark[k] = k;
            foreach (int i in LowerNeighbours(matrix, permutation, inverse, k))
                for (int j = i; mark[j] != k; j = parent[j])
                {
                    mark[j] = k;
                    counts[j]++;         // L(k, j) is nonzero
                }
        }
        var columnStart = new int[n + 1];
        for (int j = 0; j < n; j++) columnStart[j + 1] = checked(columnStart[j] + counts[j]);
        return new SparseCholesky(permutation, inverse, parent, columnStart);
    }

    /// <summary>Analyze and factor in one step.</summary>
    public static SparseCholesky Factor(CsrMatrix matrix, SparseOrdering ordering = SparseOrdering.MinimumDegree)
    {
        var factor = Analyze(matrix, ordering);
        factor.Refactor(matrix);
        return factor;
    }

    /// <summary>
    /// Compute L for a matrix with the analyzed pattern, row by row (up-looking): row k of L solves a sparse triangular
    /// system whose structure is the reach of row k's entries in the elimination tree.
    /// </summary>
    public void Refactor(CsrMatrix matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        int n = Size;
        if (matrix.RowCount != n || matrix.ColumnCount != n) throw new ArgumentException("Matrix size differs from the analysis.");
        var next = new int[n];
        var mark = new int[n];
        var stack = new int[n];
        var x = work;
        Array.Fill(mark, -1);
        for (int j = 0; j < n; j++)
        {
            next[j] = columnStart[j] + 1;    // slot 0 of each column is its diagonal
            rowIndex[columnStart[j]] = j;
        }
        for (int k = 0; k < n; k++)
        {
            // Scatter row k of C's lower triangle into x and find the reach in topological order.
            int top = n;
            mark[k] = k;
            x[k] = 0;
            int original = permutation[k];
            var offsets = matrix.RowOffsets;
            var columns = matrix.ColumnIndices;
            var entries = matrix.Values;
            for (int e = offsets[original]; e < offsets[original + 1]; e++)
            {
                int i = inverse[columns[e]];
                if (i > k) continue;
                x[i] += entries[e];
                int length = 0;
                for (int j = i; mark[j] != k; j = parent[j])
                {
                    stack[length++] = j;
                    mark[j] = k;
                }
                while (length > 0) stack[--top] = stack[--length];
            }
            double diagonal = x[k];
            x[k] = 0;
            for (; top < n; top++)
            {
                int i = stack[top];
                double lki = x[i] / values[columnStart[i]];
                x[i] = 0;
                for (int p = columnStart[i] + 1; p < next[i]; p++) x[rowIndex[p]] -= values[p] * lki;
                diagonal -= lki * lki;
                int slot = next[i]++;
                if (slot >= columnStart[i + 1]) throw new InvalidOperationException("Sparse Cholesky analysis undercounted a column.");
                rowIndex[slot] = k;
                values[slot] = lki;
            }
            if (!(diagonal > 0) || !double.IsFinite(diagonal))
                throw new InvalidOperationException($"Sparse Cholesky met a nonpositive or invalid pivot at row {permutation[k]} ({diagonal:R}); the matrix is not positive definite.");
            values[columnStart[k]] = Math.Sqrt(diagonal);
        }
        for (int j = 0; j < n; j++)
            if (next[j] != columnStart[j + 1]) throw new InvalidOperationException("Sparse Cholesky analysis overcounted a column.");
    }

    /// <summary>Solve A x = b. Reuse sequentially; each concurrent solve needs its own factor.</summary>
    public void Solve(ReadOnlySpan<double> rhs, Span<double> solution)
    {
        int n = Size;
        if (rhs.Length != n || solution.Length != n || rhs.Overlaps(solution))
            throw new ArgumentException("Expected disjoint vectors matching the factor.");
        var y = work;
        for (int i = 0; i < n; i++) y[i] = rhs[permutation[i]];
        for (int j = 0; j < n; j++)
        {
            double value = y[j] /= values[columnStart[j]];
            for (int p = columnStart[j] + 1; p < columnStart[j + 1]; p++) y[rowIndex[p]] -= values[p] * value;
        }
        for (int j = n - 1; j >= 0; j--)
        {
            double value = y[j];
            for (int p = columnStart[j] + 1; p < columnStart[j + 1]; p++) value -= values[p] * y[rowIndex[p]];
            y[j] = value / values[columnStart[j]];
        }
        for (int i = 0; i < n; i++) solution[permutation[i]] = y[i];
    }

    // Columns i < k of row k of C = P A P', in permuted numbering. Structural zeros count.
    private static IEnumerable<int> LowerNeighbours(CsrMatrix matrix, int[] permutation, int[] inverse, int k)
    {
        int original = permutation[k];
        int start = matrix.RowOffsets[original], end = matrix.RowOffsets[original + 1];
        for (int e = start; e < end; e++)
        {
            int i = inverse[matrix.ColumnIndices[e]];
            if (i < k) yield return i;
        }
    }

    /// <summary>
    /// Minimum degree on the quotient graph, with approximate external degrees (Amestoy, Davis and Duff, 1996). An
    /// eliminated vertex becomes an element that stands for its clique, so fill is never formed explicitly; elements
    /// covered by a new one are absorbed, and edges inside it are pruned. The degree bound is the published one:
    /// min(remaining, d + |Lp|, |Ai| + |Lp| + sum over other elements e of |Le \ Lp|). Deterministic for a given matrix.
    /// </summary>
    internal static int[] MinimumDegreeOrder(CsrMatrix matrix)
    {
        int n = matrix.RowCount;
        var variables = new List<int>[n];        // Ai: variable neighbours
        var elements = new List<int>[n];         // Ei: adjacent elements
        var members = new List<int>?[n];         // Le: variables of element e
        for (int i = 0; i < n; i++) { variables[i] = []; elements[i] = []; }
        var seen = new int[n];
        Array.Fill(seen, -1);
        for (int i = 0; i < n; i++)               // symmetric pattern, no diagonal, no duplicates
        {
            for (int e = matrix.RowOffsets[i]; e < matrix.RowOffsets[i + 1]; e++)
            {
                int j = matrix.ColumnIndices[e];
                if (j == i) continue;
                if (seen[j] != i) { seen[j] = i; variables[i].Add(j); }
            }
        }
        for (int i = 0; i < n; i++)
            foreach (int j in variables[i].ToArray())
                if (!variables[j].Contains(i)) variables[j].Add(i);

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
