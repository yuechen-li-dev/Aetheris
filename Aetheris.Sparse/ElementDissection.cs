namespace Aetheris.Sparse;

/// <summary>
/// Nested dissection by elements. Each cut is the one across an axis that shares the fewest blocks among those that leave
/// each side a third of the elements. The rule for the cut follows FieldCraft's element_dissection
/// (github.com/tangency-labs/fieldcraft, MIT or Apache-2.0).
/// </summary>
internal static class ElementDissection
{
    public static int[] Order(int blocks, IReadOnlyList<int[]> elements, IReadOnlyList<(double X, double Y, double Z)> centres)
    {
        var order = new List<int>(blocks);
        var placed = new bool[blocks];
        int[] total = new int[blocks], before = new int[blocks];   // how many elements of the part, and of its first half, hold a block
        void Divide(int[] part)
        {
            if (part.Length == 0) return;
            if (part.Length == 1)
            {
                foreach (int v in elements[part[0]]) if (!placed[v]) { placed[v] = true; order.Add(v); }
                return;
            }
            var touched = new List<int>();
            foreach (int e in part) foreach (int v in elements[e]) if (!placed[v] && total[v]++ == 0) touched.Add(v);
            int n = part.Length, third = (n + 2) / 3, least = Math.Clamp(third, 1, n - 1), most = Math.Max(least, n - third);
            (int Shared, int Uneven, int At, int[] Sorted) best = (int.MaxValue, 0, 0, part);
            for (int axis = 0; axis < 3; axis++)
            {
                var keys = part.Select(e => axis == 0 ? centres[e].X : axis == 1 ? centres[e].Y : centres[e].Z).Select((at, i) => (at, part[i])).ToArray();
                var sorted = (int[])part.Clone();
                Array.Sort(keys, sorted);
                foreach (int v in touched) before[v] = 0;
                int shared = 0;
                for (int i = 0; i < n; i++)
                {
                    foreach (int v in elements[sorted[i]])
                    {
                        if (placed[v] || total[v] == 1) continue;
                        if (++before[v] == 1) shared++;
                        if (before[v] == total[v]) shared--;
                    }
                    int first = i + 1, uneven = Math.Abs(2 * first - n);
                    if (first >= least && first <= most && (shared, uneven).CompareTo((best.Shared, best.Uneven)) < 0) best = (shared, uneven, first, sorted);
                }
            }
            foreach (int v in touched) before[v] = 0;
            int[] left = best.Sorted[..best.At], right = best.Sorted[best.At..];
            foreach (int e in left) foreach (int v in elements[e]) if (!placed[v]) before[v]++;
            var separator = touched.Where(v => before[v] > 0 && before[v] < total[v]).Order().ToArray();
            foreach (int v in touched) total[v] = before[v] = 0;
            foreach (int v in separator) placed[v] = true;
            Divide(left);
            Divide(right);
            order.AddRange(separator);
        }
        Divide(Enumerable.Range(0, elements.Count).ToArray());
        for (int v = 0; v < blocks; v++) if (!placed[v]) order.Add(v);
        return order.ToArray();
    }
}
