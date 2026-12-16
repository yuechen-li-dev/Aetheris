using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Aetheris.Kernel.Core.Brep.Interchange;

/// <summary>What the Part prim and layer header say about a stored body.</summary>
public sealed record BrepUsdaHeader(string FormatVersion, string KernelVersion, string SourceName,
    IReadOnlyDictionary<string, string> PartStrings)
{
    public BrepUsdaHeader(string kernelVersion, string sourceName)
        : this(BrepColumnCodec.FormatVersion, kernelVersion, sourceName, new Dictionary<string, string>(StringComparer.Ordinal)) { }
}

public sealed record BrepUsdaDocument(BrepUsdaHeader Header, BrepColumns Columns, string ContentSha256)
{
    /// <summary>The parsed layer, for scopes other than the B-rep.</summary>
    public UsdaLayer? Layer { get; init; }
}

/// <summary>
/// Writes and reads the Aetheris B-rep layer of a USDA file. Other USD tools see
/// an Xform named Part; Aetheris data lives in custom attributes of an untyped
/// Scope, which tools without an Aetheris plugin keep. The content hash covers
/// column names, types and values in name order, so re-saving with different
/// whitespace or attribute order does not change it.
/// </summary>
public static class BrepUsda
{
    public const string ScopeName = "AetherisBrep";
    private const string Prefix = "aetheris:brep:";
    private const int ValuesPerLine = 12;

    public static string Write(BrepColumns columns, BrepUsdaHeader header, Action<StringBuilder>? extraPrims = null)
    {
        var text = new StringBuilder();
        text.Append("#usda 1.0\n(\n    defaultPrim = \"Part\"\n    metersPerUnit = 0.001\n    upAxis = \"Z\"\n")
            .Append("    customLayerData = {\n        dictionary aetheris = {\n")
            .Append($"            string formatVersion = {Quote(header.FormatVersion)}\n")
            .Append($"            string kernelVersion = {Quote(header.KernelVersion)}\n")
            .Append("        }\n    }\n)\n\n");
        text.Append("def Xform \"Part\" (\n    kind = \"component\"\n)\n{\n");
        text.Append($"    custom string aetheris:sourceName = {Quote(header.SourceName)}\n");
        foreach (var (name, value) in header.PartStrings.OrderBy(p => p.Key, StringComparer.Ordinal))
            text.Append($"    custom string aetheris:{name} = {Quote(value)}\n");
        extraPrims?.Invoke(text);
        text.Append($"\n    def Scope \"{ScopeName}\"\n    {{\n");
        text.Append($"        custom string {Prefix}contentSha256 = {Quote(ContentSha256(columns))}\n");
        foreach (var name in columns.Names)
        {
            switch (columns.TypeOf(name))
            {
                case ColumnType.Int: Array(text, "int[]", name, columns.Ints(name).Select(v => v.ToString(CultureInfo.InvariantCulture))); break;
                case ColumnType.Double: Array(text, "double[]", name, columns.Doubles(name).Select(Number)); break;
                default: Array(text, "string[]", name, columns.Strings(name).Select(Quote)); break;
            }
        }
        text.Append("    }\n}\n");
        return text.ToString();
    }

    public static BrepUsdaDocument Read(string text)
    {
        if (text.StartsWith("PXR-USDC", StringComparison.Ordinal))
            throw new InvalidDataException("usd-binary-unsupported: this is a binary USD (crate) file. Export it as USDA.");
        if (!text.StartsWith("#usda", StringComparison.Ordinal))
            throw new InvalidDataException("usd-brep-not-usda: the file does not start with '#usda'.");
        // Build only Aetheris attribute values; display meshes are read past.
        var layer = UsdaParser.Parse(text, name => name.StartsWith("aetheris:", StringComparison.Ordinal)
            && !name.StartsWith("aetheris:display:", StringComparison.Ordinal));
        var aetheris = layer.Metadata.TryGetValue("customLayerData", out var data) && data is Dictionary<string, object?> custom
            && custom.TryGetValue("aetheris", out var a) && a is Dictionary<string, object?> dict ? dict : null;
        var version = aetheris?.GetValueOrDefault("formatVersion") as string
            ?? throw new InvalidDataException("usd-brep-missing: the layer has no aetheris formatVersion.");
        var major = version.Split('.')[0];
        if (major != BrepColumnCodec.FormatVersion.Split('.')[0])
            throw new InvalidDataException($"usd-brep-version-unsupported: format {version} is not readable by format {BrepColumnCodec.FormatVersion} readers.");
        var part = layer.Prims.FirstOrDefault(p => p.Name == "Part") ?? layer.Prims.FirstOrDefault()
            ?? throw new InvalidDataException("usd-brep-missing: the layer has no prims.");
        var scope = Find(part, ScopeName) ?? throw new InvalidDataException($"usd-brep-missing: no '{ScopeName}' scope under '{part.Name}'.");

        var columns = new BrepColumns();
        string? stored = null;
        foreach (var attribute in scope.Attributes.Where(x => x.Name.StartsWith(Prefix, StringComparison.Ordinal)))
        {
            var name = attribute.Name[Prefix.Length..];
            if (name == "contentSha256") { stored = attribute.Value as string; continue; }
            var values = attribute.Value as List<object?> ?? throw new InvalidDataException($"usd-brep-invalid: '{name}' is not an array.");
            switch (attribute.Type)
            {
                case "int[]": columns.Set(name, values.Select(v => int.Parse(Token(v, name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)).ToArray()); break;
                case "double[]": columns.Set(name, values.Select(v => double.Parse(Token(v, name), NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray()); break;
                case "string[]": columns.Set(name, values.Select(v => v as string ?? throw new InvalidDataException($"usd-brep-invalid: '{name}' holds a non-string value.")).ToArray()); break;
                // A later minor version may add attributes of other types; an older reader skips them.
                default: break;
            }
        }
        var actual = ContentSha256(columns);
        if (stored is null) throw new InvalidDataException("usd-brep-missing: the scope has no contentSha256.");
        if (!string.Equals(stored, actual, StringComparison.Ordinal))
            throw new InvalidDataException($"usd-brep-content-mismatch: stored {stored}, computed {actual}. The B-rep was changed after it was written.");

        var strings = part.Attributes.Where(x => x.Name.StartsWith("aetheris:", StringComparison.Ordinal) && x.Type == "string" && x.Value is string)
            .ToDictionary(x => x.Name["aetheris:".Length..], x => (string)x.Value!, StringComparer.Ordinal);
        var sourceName = strings.Remove("sourceName", out var source) ? source : "";
        var header = new BrepUsdaHeader(version, aetheris.GetValueOrDefault("kernelVersion") as string ?? "", sourceName, strings);
        return new BrepUsdaDocument(header, columns, actual) { Layer = layer };
    }

    /// <summary>SHA-256 over columns in ordinal name order: name, type, count, then values.</summary>
    public static string ContentSha256(BrepColumns columns)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var scratch = new byte[8];
        void Int(long value) { System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(scratch, value); hash.AppendData(scratch); }
        void Text(string value) { var bytes = Encoding.UTF8.GetBytes(value); Int(bytes.Length); hash.AppendData(bytes); }
        foreach (var name in columns.Names.Order(StringComparer.Ordinal))
        {
            Text(name);
            switch (columns.TypeOf(name))
            {
                case ColumnType.Int: Int(0); Int(columns.Ints(name).Length); foreach (var v in columns.Ints(name)) Int(v); break;
                case ColumnType.Double: Int(1); Int(columns.Doubles(name).Length); foreach (var v in columns.Doubles(name)) Int(BitConverter.DoubleToInt64Bits(v)); break;
                default: Int(2); Int(columns.Strings(name).Length); foreach (var v in columns.Strings(name)) Text(v); break;
            }
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static UsdaPrim? Find(UsdaPrim prim, string name) =>
        prim.Name == name ? prim : prim.Children.Select(child => Find(child, name)).FirstOrDefault(found => found is not null);

    private static string Token(object? value, string name) => value as UsdaNumber is { } n ? n.Text
        : throw new InvalidDataException($"usd-brep-invalid: '{name}' holds a non-numeric value.");

    private static void Array(StringBuilder text, string type, string name, IEnumerable<string> values)
    {
        var items = values.ToArray();
        text.Append($"        custom {type} {Prefix}{name} = [");
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0) text.Append(i % ValuesPerLine == 0 ? ",\n            " : ", ");
            text.Append(items[i]);
        }
        text.Append("]\n");
    }

    // Shortest text that parses back to the same bits.
    private static string Number(double value) => double.IsFinite(value)
        ? value.ToString("R", CultureInfo.InvariantCulture)
        : throw new InvalidDataException("usd-brep-invalid: a stored value is not finite.");

    internal static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': text.Append("\\\\"); break;
                case '"': text.Append("\\\""); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default:
                    if (char.IsControl(ch)) throw new InvalidDataException("usd-brep-invalid: a stored string contains a control character.");
                    text.Append(ch); break;
            }
        }
        return text.Append('"').ToString();
    }
}
