using System.Globalization;
using System.Text;

namespace Aetheris.Kernel.Core.Step242;

internal sealed class Step242TextWriter
{
    private readonly List<string> _entities = [];
    internal int EntityCount => _entities.Count;
    // Export-local, exact serialized equality: no tolerance matching or topology coalescing.
    // Names and references participate in the key; child geometry is interned first.
    private readonly Dictionary<string, string> _immutableGeometry = new(StringComparer.Ordinal);

    public string AddEntity(string entityName, params string[] arguments)
    {
        var instance = $"{entityName}({string.Join(",", arguments)})";
        var share = IsImmutableGeometry(entityName);
        if (share && _immutableGeometry.TryGetValue(instance, out var existing)) return existing;
        var id = $"#{_entities.Count + 1}";
        _entities.Add($"{id}={instance};");
        if (share) _immutableGeometry.Add(instance, id);
        return id;
    }

    // PCURVE/SURFACE_CURVE and representation entities carry associations, not just support
    // geometry. Keep them, all topology, and complex/raw entities independently authored.
    private static bool IsImmutableGeometry(string name) => name is
        "CARTESIAN_POINT" or "DIRECTION" or "VECTOR" or
        "AXIS2_PLACEMENT_2D" or "AXIS2_PLACEMENT_3D" or
        "LINE" or "CIRCLE" or "ELLIPSE" or "PLANE" or
        "CYLINDRICAL_SURFACE" or "CONICAL_SURFACE" or "SPHERICAL_SURFACE" or "TOROIDAL_SURFACE" or
        "B_SPLINE_CURVE_WITH_KNOTS" or "B_SPLINE_SURFACE_WITH_KNOTS";

    public string AddRawEntity(string entityInstance)
    {
        var id = $"#{_entities.Count + 1}";
        _entities.Add($"{id}={entityInstance};");
        return id;
    }

    /// <summary>A complex instance. Part 21 requires its partial records in alphabetical order, and readers rely on it:
    /// OpenCascade drops the units of a context written out of order and then reads cone angles as degrees.</summary>
    public string AddComplexEntity(params string[] partialRecords)
        => AddRawEntity("(" + string.Concat(partialRecords.OrderBy(record => record[..record.IndexOf('(')], StringComparer.Ordinal)) + ")");

    public string Build(Step242HeaderMetadata headerMetadata)
    {
        var sb = new StringBuilder();
        AppendCanonicalLine(sb, "ISO-10303-21;");
        AppendCanonicalLine(sb, "HEADER;");
        AppendCanonicalLine(sb, $"FILE_DESCRIPTION(('{EscapeString(headerMetadata.Description)}'),'2;1');");
        AppendCanonicalLine(sb, $"FILE_NAME('{EscapeString(headerMetadata.FileName)}','{EscapeString(headerMetadata.CreationTimestamp)}',('{EscapeString(headerMetadata.Author)}'),('{EscapeString(headerMetadata.Organization)}'),'{EscapeString(headerMetadata.PreprocessorVersion)}','{EscapeString(headerMetadata.OriginatingSystem)}','{EscapeString(headerMetadata.Authorization)}');");
        AppendCanonicalLine(sb, "FILE_SCHEMA(('AP242_MANAGED_MODEL_BASED_3D_ENGINEERING_MIM_LF'));");
        AppendCanonicalLine(sb, "ENDSEC;");
        AppendCanonicalLine(sb, "DATA;");

        foreach (var entity in _entities)
        {
            AppendCanonicalLine(sb, entity);
        }

        AppendCanonicalLine(sb, "ENDSEC;");
        AppendCanonicalLine(sb, "END-ISO-10303-21;");
        return sb.ToString();
    }

    internal static StringBuilder AppendCanonicalLine(StringBuilder builder, string value)
        => builder.Append(value).Append("\r\n");

    public static string Ref(string entityId) => entityId;

    public static string String(string value) => $"'{EscapeString(value)}'";

    public static string Enum(string value) => $".{value}.";

    // Thirteen fractional digits keep exported geometry well below kernel tolerances while
    // suppressing the final-bit libm variation that can otherwise change STEP bytes by OS.
    public static string Number(double value) => value.ToString("0.#############", CultureInfo.InvariantCulture);
    internal static string PmiNumber(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    public static string BooleanLogical(bool value) => value ? ".T." : ".F.";

    public static string List(params string[] values) => $"({string.Join(",", values)})";

    // ISO 10303-21 strings are ASCII: a run of anything else is written as its UTF-16 code units between \X2\ and \X0\.
    private static string EscapeString(string value)
    {
        value = value.Replace("'", "''", StringComparison.Ordinal);
        if (value.All(char.IsAscii)) return value;
        var text = new System.Text.StringBuilder(value.Length + 16); var encoded = false;
        foreach (var c in value)
        {
            if (char.IsAscii(c) == encoded) { text.Append(encoded ? "\\X0\\" : "\\X2\\"); encoded = !encoded; }
            if (encoded) text.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)); else text.Append(c);
        }
        return (encoded ? text.Append("\\X0\\") : text).ToString();
    }

    internal static string Serialize(Step242Value value, Func<int, string> reference) => value switch
    {
        Step242EntityReference r => reference(r.TargetId),
        Step242StringValue s => Step242TextWriter.String(s.Value),
        Step242NumberValue n => n.Value.ToString("R", CultureInfo.InvariantCulture),
        Step242EnumValue e => Step242TextWriter.Enum(e.Value),
        Step242BooleanValue b => Step242TextWriter.BooleanLogical(b.Value),
        Step242OmittedValue omitted => omitted.IsDerived ? "*" : "$",
        Step242ListValue list => "(" + string.Join(",", list.Items.Select(item => Serialize(item, reference))) + ")",
        Step242TypedValue t => t.Name + "(" + string.Join(",", t.Arguments.Select(item => Serialize(item, reference))) + ")",
        Step242BinaryValue binary => "\"" + binary.Digits + "\"",
        _ => throw new InvalidOperationException("Unsupported STEP value.")
    };
}
