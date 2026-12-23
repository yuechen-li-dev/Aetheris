using System.Globalization;
using System.Text.RegularExpressions;

namespace Aetheris.Partdown;

public sealed record PartdownParameter(string Name, string Kind, string Text, double Value, double? Minimum, double? Maximum);

/// <summary>
/// The declarations of a Partdown part that Aetheris needs: parameters and feature names. This is not a Partdown
/// compiler. ShapeKit owns the language, and everything else in the file is passed to it unread.
/// </summary>
public sealed partial class PartdownSource
{
    private const string Number = @"-?\d+(?:\.\d+)?";
    [GeneratedRegex(@"^(?<head>[ \t]*param[ \t]+(?<name>[a-z_]\w*)[ \t]*:[ \t]*(?<kind>\w+)[ \t]*=[ \t]*)(?<value>[^\r\n""]*?)(?=[ \t]*(?:\bin\b|""|//|\r?$))(?:[ \t]*\bin[ \t]+(?<min>" + Number + @")[ \t]*\.\.[ \t]*(?<max>" + Number + @")(?![ \t]*[a-z]))?", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Param();
    [GeneratedRegex(@"^[ \t]*(?<name>[a-z_]\w*)[ \t]*=[ \t]*(?<kind>[a-z_]+)\(", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Feature();
    [GeneratedRegex(@"^[ \t]*partdown[ \t]+(?<version>\d+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Header();
    [GeneratedRegex(@"^[a-z_]\w*(?:\[\d+\])?(?:\.[a-z_]\w*(?:\[\d+\])?(?:\([A-Za-z_][\w.\[\]]*\))?)*(?:\.near\(\[[-\d., ]+\]\))?$", RegexOptions.CultureInvariant)]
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

    public string Text { get; }
    /// <summary>The file's own text, whatever values it is built with.</summary>
    public string FileText { get; private init; }
    public IReadOnlyList<PartdownParameter> Parameters { get; }
    /// <summary>Every face name the features may have. ShapeKit decides which exist.</summary>
    public IReadOnlyList<string> CandidateFaces { get; }

    public PartdownSource(string text)
    {
        if (Header().Match(text) is not { Success: true } header || header.Groups["version"].Value != "2")
            throw new PartdownException("Expected a 'partdown 2' file.");
        if (!Regex.IsMatch(text, @"^[ \t]*part[ \t]+""", RegexOptions.Multiline))
            throw new PartdownException("Expected a part. An assembly's joints belong to Firmament: declare its parts one by one.");
        Text = FileText = text;
        static double? Bound(Group g) => g.Success ? double.Parse(g.Value, CultureInfo.InvariantCulture) : null;
        Parameters = Param().Matches(text).Where(m => double.TryParse(m.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            .Select(m => new PartdownParameter(m.Groups["name"].Value, m.Groups["kind"].Value, m.Groups["value"].Value,
                double.Parse(m.Groups["value"].Value, CultureInfo.InvariantCulture), Bound(m.Groups["min"]), Bound(m.Groups["max"]))).ToArray();
        CandidateFaces = Feature().Matches(text).Where(m => Words.ContainsKey(m.Groups["kind"].Value))
            .SelectMany(m => Words[m.Groups["kind"].Value].Select(w => w.Length == 0 ? m.Groups["name"].Value : m.Groups["name"].Value + "." + w))
            .Distinct(StringComparer.Ordinal).ToArray();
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
        return new PartdownSource(Param().Replace(Text, m => values.TryGetValue(m.Groups["name"].Value, out var value)
            ? m.Groups["head"].Value + value.ToString("R", CultureInfo.InvariantCulture) + m.Value[(m.Groups["head"].Length + m.Groups["value"].Length)..] : m.Value)) { FileText = FileText };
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
        return Text[..close] + string.Concat(names.Select((n, i) => $"\n  tolerance {ProbePrefix}{i} = profile({n}, within: 1)")) + "\n}\n";
    }
}

public sealed class PartdownException(string message) : Exception(message);
