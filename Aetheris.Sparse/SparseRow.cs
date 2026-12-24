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
