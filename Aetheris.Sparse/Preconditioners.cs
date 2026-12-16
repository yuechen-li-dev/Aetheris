namespace Aetheris.Sparse;

public sealed class Jacobi
{
    private readonly double[] inverse;

    public Jacobi(CsrMatrix matrix)
    {
        if (matrix.ColumnCount != matrix.RowCount) throw new ArgumentException("Expected a square matrix.");
        inverse = new double[matrix.RowCount];
        for (int i = 0; i < inverse.Length; i++)
        {
            double pivot = matrix[i, i];
            if (!(pivot > 0) || !double.IsFinite(1 / pivot))
                throw new InvalidOperationException($"Jacobi requires a positive invertible diagonal at row {i}.");
            inverse[i] = 1 / pivot;
        }
    }

    public void Apply(ReadOnlySpan<double> residual, Span<double> result)
    {
        if (residual.Length != inverse.Length || result.Length != inverse.Length || residual.Overlaps(result))
            throw new ArgumentException("Expected disjoint vectors matching the factor.");
        for (int i = 0; i < inverse.Length; i++) result[i] = residual[i] * inverse[i];
    }
}

/// <summary>Natural-order IC(0). Uses the lower triangle, including structural zeros.
/// A nonnegative shift affects only the preconditioner. No implicit pivot repair.</summary>
public sealed class IncompleteCholeskyZero
{
    private readonly int[] offsets, columns, transposeOffsets, rows;
    private readonly double[] lower, upper, diagonal;

    public IncompleteCholeskyZero(CsrMatrix matrix, double diagonalShift = 0)
    {
        if (matrix.ColumnCount != matrix.RowCount) throw new ArgumentException("Expected a square matrix.");
        if (!double.IsFinite(diagonalShift) || diagonalShift < 0)
            throw new ArgumentOutOfRangeException(nameof(diagonalShift));
        int n = matrix.RowCount;
        var source = matrix.RowOffsets;
        var indices = matrix.ColumnIndices;
        var values = matrix.Values;
        diagonal = new double[n];
        offsets = new int[n + 1];
        transposeOffsets = new int[n + 1];
        for (int i = 0; i < n; i++)
        {
            int k = source[i];
            while (k < source[i + 1] && indices[k] < i) transposeOffsets[indices[k++] + 1]++;
            offsets[i + 1] = offsets[i] + (k - source[i]);
            diagonal[i] = diagonalShift + (k < source[i + 1] && indices[k] == i ? values[k] : 0);
        }

        columns = new int[offsets[n]];
        lower = new double[offsets[n]];
        for (int i = 0; i < n; i++)
        {
            double pivot = diagonal[i];
            for (int k = offsets[i]; k < offsets[i + 1]; k++)
            {
                int entry = source[i] + (k - offsets[i]);
                int j = columns[k] = indices[entry];
                double t = values[entry];
                // Intersect the two sorted row prefixes. Never introduce fill.
                int a = offsets[i], b = offsets[j];
                while (a < k && b < offsets[j + 1])
                {
                    if (columns[a] < columns[b]) a++;
                    else if (columns[a] > columns[b]) b++;
                    else t -= lower[a++] * lower[b++];
                }
                lower[k] = t / diagonal[j];
                pivot -= lower[k] * lower[k];
            }
            if (!(pivot > 0) || !double.IsFinite(pivot))
                throw new InvalidOperationException($"IC(0) encountered a nonpositive or invalid pivot at row {i} ({pivot:R}).");
            diagonal[i] = Math.Sqrt(pivot);
        }

        // Keep the same ascending summation order in both triangular solves.
        for (int i = 0; i < n; i++) transposeOffsets[i + 1] += transposeOffsets[i];
        var next = (int[])transposeOffsets.Clone();
        rows = new int[lower.Length];
        upper = new double[lower.Length];
        for (int i = 0; i < n; i++)
            for (int k = offsets[i]; k < offsets[i + 1]; k++)
            {
                int slot = next[columns[k]]++;
                rows[slot] = i;
                upper[slot] = lower[k];
            }
    }

    public void Apply(ReadOnlySpan<double> residual, Span<double> result)
    {
        if (residual.Length != diagonal.Length || result.Length != diagonal.Length || residual.Overlaps(result))
            throw new ArgumentException("Expected disjoint vectors matching the factor.");
        for (int i = 0; i < result.Length; i++)
        {
            double value = residual[i];
            for (int k = offsets[i]; k < offsets[i + 1]; k++) value -= lower[k] * result[columns[k]];
            result[i] = value / diagonal[i];
        }
        for (int i = result.Length - 1; i >= 0; i--)
        {
            double value = result[i];
            for (int k = transposeOffsets[i]; k < transposeOffsets[i + 1]; k++) value -= upper[k] * result[rows[k]];
            result[i] = value / diagonal[i];
        }
    }
}
