using System.Globalization;
using System.Text.RegularExpressions;

namespace Aetheris.Partdown;

/// <summary>A parameter whose value is a plain number. Lengths are in mm and angles in degrees, whatever unit the part writes.</summary>
public sealed record PartdownParameter(string Name, string Kind, double Value, double? Minimum, double? Maximum);

/// <summary>
/// The declarations of a Partdown part that Aetheris needs: parameters and feature names. This is not a Partdown
/// compiler. ShapeKit owns the language, and everything else in the file is passed to it unread.
/// </summary>
public sealed partial class PartdownSource
{
    // `in` is also a spelling of inch, so a range begins only where something other than a label or another `in` follows it.
    private const string Range = @"\bin[ \t]+(?!in\b|""|//)";
    [GeneratedRegex(@"^(?<head>[ \t]*param[ \t]+(?<name>[a-z_]\w*)[ \t]*(?::[ \t]*(?<kind>\w+)[ \t]*)?=[ \t]*)(?<value>[^\r\n""]*?)(?=[ \t]*(?:" + Range + @"|""|//|\r?$))(?:[ \t]*" + Range + @"(?<min>[^\r\n""]*?)\.\.(?<max>[^\r\n""]*?)(?=[ \t]*(?:""|//|\r?$)))?", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Param();
    [GeneratedRegex(@"^(?:(?<whole>-?\d+)[ \t]+(?=\d+/))?(?<number>-?\d+(?:\.\d+)?)(?:/(?<under>\d+))?(?:[ \t]*(?<unit>[a-z]+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Quantity();
    [GeneratedRegex(@"^[ \t]*(?<name>[a-z_]\w*)[ \t]*=[ \t]*(?<kind>[a-z_]+)\(", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Feature();
    [GeneratedRegex(@"^[ \t]*partdown[ \t]+(?<version>\d+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Header();
    [GeneratedRegex(@"^[a-z_]\w*(?:\[\d+\])?(?:\.[a-z_]\w*(?:\[\d+\])?(?:\([A-Za-z_][\w.\[\]]*\))?)*(?:\.near\(\[[-\w./, ]+\]\))?$", RegexOptions.CultureInvariant)]
    private static partial Regex FaceName();

    // The faces the published language gives each feature.
    private static readonly string[] Sides = ["top", "bottom", "left", "right", "front", "back"];
    private static readonly Dictionary<string, string[]> Words = new(StringComparer.Ordinal)
    {
        ["extrude"] = [.. Sides, "sides", "start", "end"], ["revolve"] = [.. Sides, "sides", "start", "end"],
        ["loft"] = [.. Sides, "sides", "start", "end"], ["tube"] = ["sides", "start", "end"],
        ["cut"] = ["floor", "walls"], ["hole"] = ["wall", "floor", "counterbore_wall", "counterbore_floor", "countersink"],
        ["shell"] = ["floor", "walls"], ["fillet"] = [""], ["chamfer"] = [""], ["import"] = Sides
    };

    private static readonly Dictionary<string, (string Kind, double Scale)> Units = new(StringComparer.Ordinal)
    {
        ["mm"] = ("length", 1), ["cm"] = ("length", 10), ["m"] = ("length", 1000), ["inch"] = ("length", 25.4), ["in"] = ("length", 25.4), ["ft"] = ("length", 304.8),
        ["deg"] = ("angle", 1), ["rad"] = ("angle", 180 / Math.PI)
    };

    public string Text { get; }
    /// <summary>2 or 3. Version 3 writes every size with its unit.</summary>
    public int Version { get; }
    /// <summary>The file's own text, whatever values it is built with.</summary>
    public string FileText { get; private init; }
    public IReadOnlyList<PartdownParameter> Parameters { get; }
    /// <summary>Every face name the features may have. ShapeKit decides which exist.</summary>
    public IReadOnlyList<string> CandidateFaces { get; }

    public PartdownSource(string text)
    {
        if (Header().Match(text) is not { Success: true } header || header.Groups["version"].Value is not ("2" or "3"))
            throw new PartdownException("Expected a 'partdown 3' or 'partdown 2' file.");
        Version = header.Groups["version"].Value[0] - '0';
        if (!Regex.IsMatch(text, @"^[ \t]*part[ \t]+""", RegexOptions.Multiline))
            throw new PartdownException("Expected a part. An assembly's joints belong to Firmament: declare its parts one by one.");
        Text = FileText = text;
        Parameters = Param().Matches(text).Select(Read).OfType<PartdownParameter>().ToArray();
        CandidateFaces = Feature().Matches(text).Where(m => Words.ContainsKey(m.Groups["kind"].Value))
            .SelectMany(m => Words[m.Groups["kind"].Value].Select(w => w.Length == 0 ? m.Groups["name"].Value : m.Groups["name"].Value + "." + w))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    private PartdownParameter? Read(Match line)
    {
        var declared = line.Groups["kind"] is { Success: true } kind ? kind.Value : null;
        var value = Read(line.Groups["value"].Value, declared, null);
        if (value is not { } own || declared is not null && own.Kind != declared) return null;
        // A range may write its unit once, at its end.
        var maximum = line.Groups["max"].Success ? Read(line.Groups["max"].Value, declared, null) : null;
        var minimum = line.Groups["min"].Success ? Read(line.Groups["min"].Value, declared, maximum?.Unit) : null;
        return new(line.Groups["name"].Value, own.Kind, own.Value, minimum?.Value, maximum?.Value);
    }

    // Null for a formula, and for a unit Firmament has no use for.
    private (string Kind, double Value, string? Unit)? Read(string text, string? declared, string? unitAtEnd)
    {
        if (Quantity().Match(text.Trim()) is not { Success: true } match) return null;
        double Part(string group) => match.Groups[group].Success ? double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : double.NaN;
        var number = match.Groups["under"].Success ? Part("number") / Part("under") : Part("number");
        if (match.Groups["whole"].Success) number = Part("whole") + (match.Groups["whole"].Value[0] == '-' ? -number : number);
        var unit = match.Groups["unit"].Success ? match.Groups["unit"].Value : unitAtEnd;
        // A bare number is a count or a ratio. Version 2 also leaves the unit off a length and an angle.
        if (unit is null) return declared is not null && (Version == 2 || declared is "count" or "ratio") ? (declared, number, null) : null;
        // Twelve digits, so that 3/4 inch is 19.05 mm.
        return Units.TryGetValue(unit, out var known) ? (known.Kind, double.Parse((number * known.Scale).ToString("G12", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), unit) : null;
    }

    /// <summary>The same part with other parameter values. A value outside the part's own range is refused.</summary>
    public PartdownSource With(IReadOnlyDictionary<string, double> values)
    {
        foreach (var (name, value) in values)
        {
            var parameter = Parameters.SingleOrDefault(p => p.Name == name)
                ?? throw new PartdownException($"The part has no plain-number parameter '{name}'. It has {string.Join(", ", Parameters.Select(p => p.Name))}.");
            if (value < parameter.Minimum || value > parameter.Maximum)
                throw new PartdownException(FormattableString.Invariant($"{name} = {value} is outside the part's range {parameter.Minimum}..{parameter.Maximum}."));
        }
        string Written(string name, double value) => value.ToString("R", CultureInfo.InvariantCulture)
            + (Version == 2 ? "" : Parameters.Single(p => p.Name == name).Kind switch { "length" => " mm", "angle" => " deg", _ => "" });
        return new PartdownSource(Param().Replace(Text, m => values.TryGetValue(m.Groups["name"].Value, out var value)
            ? m.Groups["head"].Value + Written(m.Groups["name"].Value, value) + m.Value[(m.Groups["head"].Length + m.Groups["value"].Length)..] : m.Value)) { FileText = FileText };
    }

    internal const string ProbePrefix = "zz_aetheris_";

    /// <summary>
    /// A private copy with one throwaway profile tolerance per name. Tolerances change no shape, and a STEP export holds
    /// each one on its face, so ShapeKit itself says which face a name means. A name that is not there is left out.
    /// </summary>
    internal string Probe(IReadOnlyList<string> names)
    {
        if (names.FirstOrDefault(n => !FaceName().IsMatch(n)) is { } bad) throw new PartdownException($"'{bad}' is not a Partdown face name.");
        var close = Text.TrimEnd().LastIndexOf('}');
        if (close < 0 || Text.Contains(ProbePrefix, StringComparison.Ordinal)) throw new PartdownException("The part's closing brace was not found.");
        return Text[..close] + string.Concat(names.Select((n, i) => $"\n  tolerance {ProbePrefix}{i} = profile({n}, within: 1{(Version == 2 ? "" : " mm")})")) + "\n}\n";
    }
}

public sealed class PartdownException(string message) : Exception(message);
