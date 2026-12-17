using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Brep.Interchange;

/// <summary>Per-entity streams of ints, doubles and strings with offsets, so each
/// record reads back by kind without a schema per geometry type.</summary>
internal sealed class RecordWriter
{
    private readonly List<int> ints = [], intOffsets = [];
    private readonly List<double> doubles = [];
    private readonly List<int> doubleOffsets = [];
    private readonly List<string> texts = [];
    private readonly List<int> textOffsets = [];

    public void Begin() { intOffsets.Add(ints.Count); doubleOffsets.Add(doubles.Count); textOffsets.Add(texts.Count); }
    public void Int(params int[] values) => ints.AddRange(values);
    public void Double(params double[] values) => doubles.AddRange(values);
    public void Text(string value) => texts.Add(value);
    // Null and empty differ: "-" is null, "=" prefixes a present value.
    public void OptionalText(string? value) => texts.Add(value is null ? "-" : "=" + value);
    public void Point(Point3D p) => Double(p.X, p.Y, p.Z);
    public void Direction(Direction3D d) => Double(d.X, d.Y, d.Z);

    public void Flush(BrepColumns c, string name)
    {
        c.Set(name + "IntOffsets", [.. intOffsets, ints.Count]);
        c.Set(name + "Ints", ints.ToArray());
        c.Set(name + "DoubleOffsets", [.. doubleOffsets, doubles.Count]);
        c.Set(name + "Doubles", doubles.ToArray());
        c.Set(name + "TextOffsets", [.. textOffsets, texts.Count]);
        c.Set(name + "Texts", texts.ToArray());
    }
}

internal sealed class RecordReader(BrepColumns c, string name, int count)
{
    private readonly int[] intOffsets = Check(c.Ints(name + "IntOffsets"), c.Ints(name + "Ints").Length, count, name + "IntOffsets");
    private readonly int[] ints = c.Ints(name + "Ints");
    private readonly int[] doubleOffsets = Check(c.Ints(name + "DoubleOffsets"), c.Doubles(name + "Doubles").Length, count, name + "DoubleOffsets");
    private readonly double[] doubles = c.Doubles(name + "Doubles");
    private readonly int[] textOffsets = Check(c.Ints(name + "TextOffsets"), c.Strings(name + "Texts").Length, count, name + "TextOffsets");
    private readonly string[] texts = c.Strings(name + "Texts");
    private int record, i, d, s;

    public void Seek(int index) { record = index; i = intOffsets[index]; d = doubleOffsets[index]; s = textOffsets[index]; }

    // Every value of a record must be consumed: a short read means a layout mismatch.
    public void End()
    {
        if (i != intOffsets[record + 1] || d != doubleOffsets[record + 1] || s != textOffsets[record + 1])
            throw RecordReader.Bad(name, $"record {record} does not match its layout");
    }

    public int Int() => i < intOffsets[record + 1] ? ints[i++] : throw RecordReader.Bad(name, $"record {record} ends early");
    public int[] Ints(int n) => Enumerable.Range(0, n).Select(_ => Int()).ToArray();
    public double Double() => d < doubleOffsets[record + 1] ? doubles[d++] : throw RecordReader.Bad(name, $"record {record} ends early");
    public double[] Doubles(int n) => Enumerable.Range(0, n).Select(_ => Double()).ToArray();
    public string Text() => s < textOffsets[record + 1] ? texts[s++] : throw RecordReader.Bad(name, $"record {record} ends early");
    public string? OptionalText() => Text() is var t && t == "-" ? null : t.StartsWith('=') ? t[1..] : throw RecordReader.Bad(name, $"record {record} has a malformed text value");
    public Point3D Point() => new(Double(), Double(), Double());
    public Direction3D Direction() => StoredFrame.Direction(Double(), Double(), Double());

    internal static InvalidDataException Bad(string name, string problem) => new($"usd-brep-invalid: '{name}' {problem}.");

    private static int[] Check(int[] offsets, int length, int count, string column) =>
        offsets.Length == count + 1 && offsets[0] == 0 && offsets[^1] == length && offsets.Zip(offsets.Skip(1)).All(p => p.First <= p.Second)
            ? offsets : throw RecordReader.Bad(column, $"does not index {count} records");
}
