using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Aetheris.Sparse;

/// <summary>
/// The dense arithmetic of a sparse factorization: a partial Cholesky of a row-major front, blocked so that the work is a
/// matrix product in a small vectorized kernel. Large products are split over threads by tile; each tile's arithmetic is
/// the same whoever computes it.
/// </summary>
internal sealed class DenseKernel
{
    private const int Block = 64, TileRows = 4;
    private const double ParallelWork = 4e6;
    private static readonly int TileColumns = 2 * Vector<double>.Count;
    private double[] packed = [];

    /// <summary>
    /// Factor the first <paramref name="pivots"/> columns of the lower triangle in place and subtract their product from
    /// the rest. Entries above the diagonal are scratch. Returns the failing pivot, or -1.
    /// </summary>
    public int Factor(double[] a, int order, int pivots)
    {
        for (int k = 0; k < pivots; k += Block)
        {
            int width = Math.Min(Block, pivots - k), end = k + width;
            for (int i = k; i < end; i++)
            {
                var row = a.AsSpan(i * order + k, width);
                for (int j = k; j <= i; j++)
                {
                    double value = row[j - k] - Dot(row[..(j - k)], a.AsSpan(j * order + k, j - k));
                    if (i == j)
                    {
                        if (!(value > 0) || !double.IsFinite(value)) { a[i * order + i] = value; return i; }
                        row[j - k] = Math.Sqrt(value);
                    }
                    else row[j - k] = value / a[j * order + j];
                }
            }
            void Solve(int i)
            {
                var row = a.AsSpan(i * order + k, width);
                for (int j = 0; j < width; j++) row[j] = (row[j] - Dot(row[..j], a.AsSpan((k + j) * order + k, j))) / a[(k + j) * order + k + j];
            }
            int rest = order - end;
            if ((double)rest * width * width > ParallelWork) Parallel.For(end, order, Solve);
            else for (int i = end; i < order; i++) Solve(i);
            if (rest > 0) Subtract(a, order, k, width, end);
        }
        return -1;
    }

    // a[end.., end..] -= P P' on the lower triangle, with P = a[end.., k..k+width].
    private void Subtract(double[] a, int order, int k, int width, int end)
    {
        int rest = order - end, tile = TileColumns, tiles = (rest + tile - 1) / tile;
        if (packed.Length < tiles * tile * width) packed = new double[tiles * tile * width];
        var store = packed;
        // P by tiles of columns of P': for each tile, `width` groups of `tile` values.
        void Pack(int t)
        {
            int from = end + t * tile, count = Math.Min(tile, order - from), at = t * tile * width;
            for (int c = 0; c < tile; c++)
                if (c < count) { int source = (from + c) * order + k; for (int q = 0; q < width; q++) store[at + q * tile + c] = a[source + q]; }
                else for (int q = 0; q < width; q++) store[at + q * tile + c] = 0;
        }
        void Column(int t)
        {
            int from = end + t * tile;
            for (int i = from; i < order; i += TileRows)
                Tile(a, order, i, Math.Min(TileRows, order - i), k, width, from, Math.Min(tile, order - from), store.AsSpan(t * tile * width, tile * width));
        }
        if ((double)rest * rest * width / 2 > ParallelWork)
        {
            Parallel.For(0, tiles, Pack);
            Parallel.For(0, tiles, Column);
        }
        else
        {
            for (int t = 0; t < tiles; t++) Pack(t);
            for (int t = 0; t < tiles; t++) Column(t);
        }
    }

    // Up to four rows by two vectors of columns.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Tile(double[] a, int order, int row, int rows, int k, int width, int column, int columns, ReadOnlySpan<double> pack)
    {
        int size = Vector<double>.Count;
        Vector<double> c00 = default, c01 = default, c10 = default, c11 = default, c20 = default, c21 = default, c30 = default, c31 = default;
        ref double p = ref MemoryMarshal.GetReference(pack);
        ref double origin = ref MemoryMarshal.GetArrayDataReference(a);
        // A missing row repeats the last one; its result is dropped.
        ref double r0 = ref Unsafe.Add(ref origin, row * order + k);
        ref double r1 = ref Unsafe.Add(ref origin, (row + Math.Min(1, rows - 1)) * order + k);
        ref double r2 = ref Unsafe.Add(ref origin, (row + Math.Min(2, rows - 1)) * order + k);
        ref double r3 = ref Unsafe.Add(ref origin, (row + Math.Min(3, rows - 1)) * order + k);
        for (int q = 0; q < width; q++)
        {
            var b0 = Vector.LoadUnsafe(ref p, (nuint)(2 * size * q));
            var b1 = Vector.LoadUnsafe(ref p, (nuint)(2 * size * q + size));
            var x = new Vector<double>(Unsafe.Add(ref r0, q));
            c00 = Vector.MultiplyAddEstimate(x, b0, c00); c01 = Vector.MultiplyAddEstimate(x, b1, c01);
            x = new Vector<double>(Unsafe.Add(ref r1, q));
            c10 = Vector.MultiplyAddEstimate(x, b0, c10); c11 = Vector.MultiplyAddEstimate(x, b1, c11);
            x = new Vector<double>(Unsafe.Add(ref r2, q));
            c20 = Vector.MultiplyAddEstimate(x, b0, c20); c21 = Vector.MultiplyAddEstimate(x, b1, c21);
            x = new Vector<double>(Unsafe.Add(ref r3, q));
            c30 = Vector.MultiplyAddEstimate(x, b0, c30); c31 = Vector.MultiplyAddEstimate(x, b1, c31);
        }
        Store(a, row * order + column, columns, c00, c01);
        if (rows > 1) Store(a, (row + 1) * order + column, columns, c10, c11);
        if (rows > 2) Store(a, (row + 2) * order + column, columns, c20, c21);
        if (rows > 3) Store(a, (row + 3) * order + column, columns, c30, c31);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(double[] a, int at, int columns, Vector<double> low, Vector<double> high)
    {
        int size = Vector<double>.Count;
        if (columns == 2 * size)
        {
            (new Vector<double>(a, at) - low).CopyTo(a, at);
            (new Vector<double>(a, at + size) - high).CopyTo(a, at + size);
            return;
        }
        for (int c = 0; c < columns; c++) a[at + c] -= c < size ? low[c] : high[c - size];
    }

    public static double Dot(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        int size = Vector<double>.Count, i = 0;
        double sum = 0;
        if (x.Length >= size)
        {
            var total = Vector<double>.Zero;
            for (; i <= x.Length - size; i += size) total += new Vector<double>(x.Slice(i, size)) * new Vector<double>(y.Slice(i, size));
            sum = Vector.Sum(total);
        }
        for (; i < x.Length; i++) sum += x[i] * y[i];
        return sum;
    }

    /// <summary>y -= scale x, over the length of x.</summary>
    public static void SubtractScaled(ReadOnlySpan<double> x, double scale, Span<double> y)
    {
        int size = Vector<double>.Count, i = 0;
        var factor = new Vector<double>(scale);
        for (; i <= x.Length - size; i += size) (new Vector<double>(y.Slice(i, size)) - factor * new Vector<double>(x.Slice(i, size))).CopyTo(y[i..]);
        for (; i < x.Length; i++) y[i] -= scale * x[i];
    }

    public static void Add(ReadOnlySpan<double> x, Span<double> y)
    {
        int size = Vector<double>.Count, i = 0;
        for (; i <= x.Length - size; i += size) (new Vector<double>(y.Slice(i, size)) + new Vector<double>(x.Slice(i, size))).CopyTo(y[i..]);
        for (; i < x.Length; i++) y[i] += x[i];
    }
}
