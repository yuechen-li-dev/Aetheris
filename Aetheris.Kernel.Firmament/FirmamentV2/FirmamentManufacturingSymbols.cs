using System.Globalization;
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>
/// Surface finish and weld requirements: their fields, and the one line of words each becomes. The line is what the STEP
/// file, drawings and notes carry, so a person or a program reads the same requirement without decoding a symbol.
/// </summary>
internal static partial class FirmamentManufacturingSymbols
{
    private static readonly string[] Parameters = ["Ra", "Rz", "Rq", "Rt", "Rmax"];
    private static readonly string[] Lays = ["Parallel", "Perpendicular", "Crossed", "Multidirectional", "Circular", "Radial", "Particulate"];
    private static readonly string[] Welds = ["Fillet", "Square", "V", "Bevel", "U", "J", "Flare", "Plug", "Slot", "Spot", "Seam", "Edge"];

    public static readonly (string[] Needed, string[] Known) FinishFields = (["target", "roughness"], ["target", "roughness", "parameter", "process", "lay"]);
    // 'between' names the two faces that meet at the joint; 'target' one face, for plug, slot and spot welds.
    public static readonly (string[] Needed, string[] Known) WeldFields = (["type"], ["between", "target", "type", "size", "length", "pitch", "allAround", "field", "process"]);

    public static string? Finish(Func<string, string?> field, out string? text)
    {
        text = null;
        var match = Roughness().Match(field("roughness")?.Trim() ?? "");
        if (!match.Success || !double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return "roughness is a length in micrometres or microinches, such as 1.6um or 63uin";
        var micrometres = match.Groups["unit"].Value switch { "uin" => value * 0.0254, "mm" => value * 1000, _ => value };
        if (!(micrometres is > 0 and <= 1000)) return "roughness is between 0 and 1000 um";
        var parameter = field("parameter")?.Trim() ?? "Ra";
        if (!Parameters.Contains(parameter)) return $"parameter is one of {string.Join(", ", Parameters)}";
        var process = field("process")?.Trim() switch { null or "Any" => "", "MaterialRemoval" => ", MATERIAL REMOVAL REQUIRED", "NoMaterialRemoval" => ", MATERIAL REMOVAL NOT ALLOWED", _ => null };
        if (process is null) return "process is Any, MaterialRemoval or NoMaterialRemoval";
        var lay = field("lay")?.Trim();
        if (lay is not null && !Lays.Contains(lay)) return $"lay is one of {string.Join(", ", Lays)}";
        text = $"{parameter} {N(micrometres)} µm{process}{(lay is null ? "" : $", LAY {lay.ToUpperInvariant()}")}";
        return null;
    }

    public static string? Weld(Func<string, string?> field, out string? text)
    {
        text = null;
        var type = field("type")?.Trim();
        if (type is null || !Welds.Contains(type)) return $"type is one of {string.Join(", ", Welds)}";
        if (field("between") is null == field("target") is null) return "name the joint once: between: [face, face] for two faces that meet, or target: for a plug, slot or spot weld on one face";
        string? problem = null;
        double? Length(string name)
        {
            if (field(name) is not { } raw) return null;
            var match = Size().Match(raw.Trim());
            if (match.Success && double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0) return match.Groups["unit"].Value == "in" ? v * 25.4 : v;
            problem ??= $"{name} is a positive length, such as 5mm"; return null;
        }
        bool Flag(string name) { var raw = field(name)?.Trim(); if (raw is not (null or "true" or "false")) problem ??= $"{name} is true or false"; return raw == "true"; }
        var (size, length, pitch) = (Length("size"), Length("length"), Length("pitch")); var (around, site) = (Flag("allAround"), Flag("field"));
        if (problem is not null) return problem;
        if (type == "Fillet" && size is null) return "a fillet weld needs its leg size";
        if (pitch is not null && length is null) return "pitch spaces welds of a stated length. Add length";
        if (pitch <= length) return "pitch is measured centre to centre and must exceed length";
        if (around && length is not null) return "allAround runs the whole joint and takes no length";
        string process = "";
        if (field("process")?.Trim() is { } quoted)
        {
            if (quoted.Length < 3 || quoted[0] != '"' || quoted[^1] != '"' || quoted[1..^1].Any(c => c is '"' or '\\' || char.IsControl(c))) return "process is a quoted name, such as \"GMAW\"";
            process = ", " + quoted[1..^1].ToUpperInvariant();
        }
        text = $"{type.ToUpperInvariant()} WELD{(size is { } s ? $" {N(s)} mm" : "")}{(length is { } l ? $" × {N(l)} mm LONG" : "")}{(pitch is { } p ? $" AT {N(p)} mm PITCH" : "")}{(around ? ", ALL AROUND" : "")}{(site ? ", FIELD WELD" : "")}{process}";
        return null;
    }

    private static string N(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(?<value>\d+(?:\.\d+)?)\s*(?<unit>um|µm|μm|uin|mm)$", RegexOptions.CultureInvariant)]
    private static partial Regex Roughness();
    [GeneratedRegex(@"^(?<value>\d+(?:\.\d+)?)\s*(?<unit>mm|in)$", RegexOptions.CultureInvariant)]
    private static partial Regex Size();
}
