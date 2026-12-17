namespace Aetheris.Kernel.Core.Brep.Interchange;

/// <summary>
/// A B-rep as named, typed columns: the normative content of the Aetheris
/// layer in OpenUSD. Column order is part of the format, so a writer emits
/// columns in insertion order and the same body always yields the same text.
/// </summary>
public sealed class BrepColumns
{
    private readonly List<string> order = [];
    private readonly Dictionary<string, int[]> ints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double[]> doubles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> strings = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Names => order;

    public void Set(string name, int[] values) { Claim(name); ints[name] = values; }
    public void Set(string name, double[] values) { Claim(name); doubles[name] = values; }
    public void Set(string name, string[] values) { Claim(name); strings[name] = values; }

    public bool TryGetInts(string name, out int[] values) => ints.TryGetValue(name, out values!);
    public bool TryGetDoubles(string name, out double[] values) => doubles.TryGetValue(name, out values!);
    public bool TryGetStrings(string name, out string[] values) => strings.TryGetValue(name, out values!);

    public int[] Ints(string name) => ints.TryGetValue(name, out var v) ? v : throw Missing(name);
    public double[] Doubles(string name) => doubles.TryGetValue(name, out var v) ? v : throw Missing(name);
    public string[] Strings(string name) => strings.TryGetValue(name, out var v) ? v : throw Missing(name);

    public ColumnType TypeOf(string name) =>
        ints.ContainsKey(name) ? ColumnType.Int : doubles.ContainsKey(name) ? ColumnType.Double :
        strings.ContainsKey(name) ? ColumnType.String : throw Missing(name);

    private void Claim(string name)
    {
        if (ints.ContainsKey(name) || doubles.ContainsKey(name) || strings.ContainsKey(name))
            throw new InvalidDataException($"usd-brep-duplicate-column: '{name}' is written twice.");
        order.Add(name);
    }

    private static InvalidDataException Missing(string name) => new($"usd-brep-missing-column: '{name}' is required.");
}

public enum ColumnType { Int, Double, String }
