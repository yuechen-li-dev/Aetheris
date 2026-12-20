using System.Numerics;

namespace Aetheris.Sparse;

/// <summary>Mutable additive assembly. Freeze after imposing boundary conditions.</summary>
public sealed class SparseBuilder
{
    private readonly SparseRow[] rows;

    public SparseBuilder(int rowCount, int columnCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rowCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columnCount);
        ColumnCount = columnCount;
        rows = new SparseRow[rowCount];
        for (int i = 0; i < rows.Length; i++) rows[i] = new();
    }

    public int RowCount => rows.Length;
    public int ColumnCount { get; }
    public IReadOnlyList<SparseRow> Rows => rows;

    // Accumulate in submission order. Cancellation keeps the structural entry for IC(0).
    public void Add(int row, int column, double value)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)row, (uint)RowCount, nameof(row));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)column, (uint)ColumnCount, nameof(column));
        var entries = rows[row];
        double sum = entries.TryGetValue(column, out var previous) ? value + previous : value;
        if (!double.IsFinite(sum)) throw new ArithmeticException("Non-finite sparse coefficient.");
        entries[column] = sum;
    }

    public CsrMatrix Freeze() => CsrMatrix.Pack(rows, ColumnCount);
}

/// <summary>Immutable compressed sparse rows. Store both triangles for symmetric operators.</summary>
public sealed class CsrMatrix
{
    private readonly int[] offsets;
    private readonly int[] indices;
    private readonly double[] values;

    private CsrMatrix(int columnCount, int[] offsets, int[] indices, double[] values)
    {
        ColumnCount = columnCount;
        this.offsets = offsets;
        this.indices = indices;
        this.values = values;
    }

    public int RowCount => offsets.Length - 1;
    public int ColumnCount { get; }
    public int Nonzeros => values.Length;
    public ReadOnlySpan<int> RowOffsets => offsets;
    public ReadOnlySpan<int> ColumnIndices => indices;
    public ReadOnlySpan<double> Values => values;

    public static CsrMatrix FromArrays(int columnCount, ReadOnlySpan<int> rowOffsets,
        ReadOnlySpan<int> columnIndices, ReadOnlySpan<double> values)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columnCount);
        if (rowOffsets.Length < 2 || rowOffsets[0] != 0 || rowOffsets[^1] != values.Length ||
            columnIndices.Length != values.Length)
            throw new ArgumentException("Inconsistent CSR lengths or endpoints.");
        for (int row = 0; row < rowOffsets.Length - 1; row++)
        {
            int start = rowOffsets[row], end = rowOffsets[row + 1];
            if (end < start || end > values.Length) throw new ArgumentException("Invalid CSR row offsets.");
            int previous = -1;
            for (int k = start; k < end; k++)
            {
                int column = columnIndices[k];
                if (column <= previous || column >= columnCount || !double.IsFinite(values[k]))
                    throw new ArgumentException($"Expected increasing in-range columns and finite values in row {row}.");
                previous = column;
            }
        }
        return new(columnCount, rowOffsets.ToArray(), columnIndices.ToArray(), values.ToArray());
    }

    internal static CsrMatrix Pack(SparseRow[] rows, int columnCount)
    {
        var offsets = new int[rows.Length + 1];
        for (int i = 0; i < rows.Length; i++) offsets[i + 1] = checked(offsets[i] + rows[i].Count);
        var indices = new int[offsets[^1]];
        var values = new double[indices.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            var columns = rows[i].Columns;
            var entries = rows[i].ValueSpan;
            int previous = -1;
            for (int k = 0; k < columns.Length; k++)
            {
                if (columns[k] <= previous || columns[k] >= columnCount || !double.IsFinite(entries[k]))
                    throw new ArgumentException("Invalid sparse row entry.");
                previous = columns[k];
            }
            columns.CopyTo(indices.AsSpan(offsets[i]));
            entries.CopyTo(values.AsSpan(offsets[i]));
        }
        return new(columnCount, offsets, indices, values);
    }

    public double this[int row, int column]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)row, (uint)RowCount, nameof(row));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)column, (uint)ColumnCount, nameof(column));
            int k = Array.BinarySearch(indices, offsets[row], offsets[row + 1] - offsets[row], column);
            return k < 0 ? 0 : values[k];
        }
    }

    public void Multiply(ReadOnlySpan<double> x, Span<double> result)
    {
        if (x.Length != ColumnCount || result.Length != RowCount || x.Overlaps(result))
            throw new ArgumentException("Expected disjoint vectors matching the matrix dimensions.");
        var a = values;
        var columns = indices;
        for (int row = 0; row < result.Length; row++)
        {
            double sum = 0;
            int end = offsets[row + 1];
            for (int k = offsets[row]; k < end; k++) sum += a[k] * x[columns[k]];
            result[row] = sum;
        }
    }

    /// <summary>Compute Y = A X. Dense blocks are row-major with adjacent load cases per DOF.</summary>
    public void MultiplyMany(ReadOnlySpan<double> x, int loads, Span<double> result)
    {
        ValidateBlock(x, loads, result);
        if (loads == 1) Multiply(x, result);
        else MultiplyRows(x, loads, result, 0, RowCount);
    }

    private void ValidateBlock(ReadOnlySpan<double> x, int loads, Span<double> result)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(loads);
        if ((long)ColumnCount * loads != x.Length || (long)RowCount * loads != result.Length || x.Overlaps(result))
            throw new ArgumentException("Expected disjoint row-major blocks matching the matrix and load count.");
    }

    private void MultiplyRows(ReadOnlySpan<double> x, int loads, Span<double> result, int start, int end)
    {
        // Accumulate in registers. Every lane follows the scalar CSR summation order.
        int lanes = Vector<double>.Count;
        for (int row = start; row < end; row++)
        {
            int first = offsets[row], last = offsets[row + 1], j = 0;
            int output = row * loads;
            if (Vector.IsHardwareAccelerated)
            {
                for (; j <= loads - 2 * lanes; j += 2 * lanes)
                {
                    var lo = Vector<double>.Zero;
                    var hi = Vector<double>.Zero;
                    for (int k = first; k < last; k++)
                    {
                        int input = indices[k] * loads + j;
                        var scale = new Vector<double>(values[k]);
                        lo += scale * new Vector<double>(x[input..]);
                        hi += scale * new Vector<double>(x[(input + lanes)..]);
                    }
                    lo.CopyTo(result[(output + j)..]);
                    hi.CopyTo(result[(output + j + lanes)..]);
                }
                if (j <= loads - lanes)
                {
                    var sum = Vector<double>.Zero;
                    for (int k = first; k < last; k++)
                        sum += values[k] * new Vector<double>(x[(indices[k] * loads + j)..]);
                    sum.CopyTo(result[(output + j)..]);
                    j += lanes;
                }
            }
            for (; j < loads; j++)
            {
                double sum = 0;
                for (int k = first; k < last; k++) sum += values[k] * x[indices[k] * loads + j];
                result[output + j] = sum;
            }
        }
    }

    /// <summary>Explicit parallel variant for large blocks. Partitions by cumulative entries.</summary>
    public void MultiplyManyParallel(double[] x, int loads, double[] result, int workers)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers);
        ValidateBlock(x, loads, result);
        if (workers == 1 || Nonzeros == 0)
        {
            MultiplyMany(x, loads, result);
            return;
        }
        int chunks = Math.Min(RowCount, checked(workers * 4));
        int Boundary(int chunk)
        {
            if (chunk == 0) return 0;
            if (chunk == chunks) return RowCount;
            int target = (int)((long)Nonzeros * chunk / chunks);
            int index = Array.BinarySearch(offsets, target);
            return index < 0 ? ~index : index;
        }
        Parallel.For(0, chunks, new ParallelOptions { MaxDegreeOfParallelism = workers },
            chunk => MultiplyRows(x, loads, result, Boundary(chunk), Boundary(chunk + 1)));
    }
}
