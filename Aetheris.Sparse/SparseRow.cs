using System.Collections;

namespace Aetheris.Sparse;

/// <summary>
/// One assembly row: columns kept sorted in parallel arrays. Finding an entry is a binary search and a new entry is an
/// in-place insert, so assembly allocates only when a row grows, unlike a tree per row. Enumerates in column order.
/// </summary>
public sealed class SparseRow : IEnumerable<KeyValuePair<int, double>>
{
    private int[] columns = [];
    private double[] values = [];

    public int Count { get; private set; }
    public ReadOnlySpan<int> Columns => columns.AsSpan(0, Count);
    public ReadOnlySpan<double> ValueSpan => values.AsSpan(0, Count);
    /// <summary>The stored values in column order.</summary>
    public IEnumerable<double> Values => this.Select(entry => entry.Value);

    /// <summary>Get or set the entry in a column; a get of an absent column is 0, a set adds it.</summary>
    public double this[int column]
    {
        get => TryGetValue(column, out var value) ? value : 0;
        set
        {
            int k = Find(column);
            if (k >= 0) values[k] = value;
            else Insert(~k, column, value);
        }
    }

    public bool TryGetValue(int column, out double value)
    {
        int k = Find(column);
        value = k >= 0 ? values[k] : 0;
        return k >= 0;
    }

    /// <summary>Add to the entry in a column, creating it if absent, and return the sum. A sum that is not finite is returned but not stored.</summary>
    public double Add(int column, double value)
    {
        int k = Find(column);
        double sum = k >= 0 ? value + values[k] : value;
        if (!double.IsFinite(sum)) return sum;
        if (k >= 0) values[k] = sum;
        else Insert(~k, column, sum);
        return sum;
    }

    /// <summary>
    /// Add values at ascending columns in one pass, leaving out those smaller than <paramref name="least"/>. False if a sum is not finite.
    /// </summary>
    public bool AddSorted(ReadOnlySpan<int> added, ReadOnlySpan<double> amounts, double least = 0)
    {
        bool finite = true; int missing = 0;
        for (int i = 0, k = 0; i < added.Length; i++)
        {
            if (Math.Abs(amounts[i]) < least) continue;
            k = Seek(k, added[i]);
            if (k == Count || columns[k] != added[i]) { missing++; finite &= double.IsFinite(amounts[i]); continue; }
            values[k] += amounts[i]; finite &= double.IsFinite(values[k]);
        }
        if (missing == 0 || !finite) return finite;
        int size = Count + missing;
        if (size > columns.Length) { Array.Resize(ref columns, Math.Max(size, Count * 3 / 2)); Array.Resize(ref values, columns.Length); }
        // From the back, so that nothing is overwritten before it has moved.
        for (int i = added.Length - 1, from = Count - 1, to = size - 1; to > from; i--)
        {
            if (Math.Abs(amounts[i]) < least) continue;
            while (from >= 0 && columns[from] > added[i]) { columns[to] = columns[from]; values[to--] = values[from--]; }
            if (from >= 0 && columns[from] == added[i]) continue;
            columns[to] = added[i]; values[to--] = amounts[i];
        }
        Count = size;
        return true;

        // The first place from k on whose column is not below the wanted one, by growing steps.
        int Seek(int k, int column)
        {
            int step = 1, low = k;
            while (low + step <= Count && columns[low + step - 1] < column) { low += step; step *= 2; }
            int high = Math.Min(low + step, Count);
            while (low < high) { int mid = (low + high) / 2; if (columns[mid] < column) low = mid + 1; else high = mid; }
            return low;
        }
    }

    public bool Remove(int column, out double value)
    {
        int k = Find(column);
        if (k < 0) { value = 0; return false; }
        value = values[k];
        Array.Copy(columns, k + 1, columns, k, Count - k - 1);
        Array.Copy(values, k + 1, values, k, Count - k - 1);
        Count--;
        return true;
    }

    public void Clear() => Count = 0;

    /// <summary>Replace this row's entries with another's.</summary>
    public void CopyFrom(SparseRow other)
    {
        columns = other.columns.AsSpan(0, other.Count).ToArray();
        values = other.values.AsSpan(0, other.Count).ToArray();
        Count = other.Count;
    }

    private int Find(int column) => Array.BinarySearch(columns, 0, Count, column);

    private void Insert(int at, int column, double value)
    {
        if (Count == columns.Length)
        {
            int size = Math.Max(4, Count * 2);
            Array.Resize(ref columns, size);
            Array.Resize(ref values, size);
        }
        Array.Copy(columns, at, columns, at + 1, Count - at);
        Array.Copy(values, at, values, at + 1, Count - at);
        columns[at] = column;
        values[at] = value;
        Count++;
    }

    public Enumerator GetEnumerator() => new(this);
    IEnumerator<KeyValuePair<int, double>> IEnumerable<KeyValuePair<int, double>>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator(SparseRow row) : IEnumerator<KeyValuePair<int, double>>
    {
        private int index = -1;
        public readonly KeyValuePair<int, double> Current => new(row.columns[index], row.values[index]);
        readonly object IEnumerator.Current => Current;
        public bool MoveNext() => ++index < row.Count;
        public void Reset() => index = -1;
        public readonly void Dispose() { }
    }
}
