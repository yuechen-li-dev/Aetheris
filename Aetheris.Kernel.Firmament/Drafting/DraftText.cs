using System.Globalization;
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>What a drafter typed over a dimension.</summary>
internal sealed record Typed(string? Name, int? Count, bool Reference, double? Value, int Decimals, double? Plus, double? Minus, string Rest);

internal static class DraftText
{
    public static string Number(double v) => (Math.Round(v, 6) + 0d).ToString("0.######", CultureInfo.InvariantCulture);
    /// <summary>A length as a person would write it. One that is not short, such as a corner of a turned slot, keeps its digits: rounded, its arcs would no longer meet their lines.</summary>
    public static string Length(double v) => (Math.Abs(v - Math.Round(v, 6)) < 1e-9 ? Number(v) : (Math.Round(v, 12) + 0d).ToString("0.############", CultureInfo.InvariantCulture)) + "mm";

    public static string Identifier(string text, string otherwise)
    {
        var words = Regex.Split(text, "[^A-Za-z0-9]+").Where(w => w.Length > 0).Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
        var name = string.Concat(words);
        return name.Length == 0 ? otherwise : char.IsAsciiDigit(name[0]) ? otherwise + name : name;
    }

    /// <summary>Text without its formatting codes. A stacked fraction or tolerance keeps its two halves, separated by <c>^</c>.</summary>
    public static string Plain(string text)
    {
        text = Regex.Replace(text, @"\\S([^;]*);", m => " " + m.Groups[1].Value.Replace('#', '/') + " ");
        text = Regex.Replace(text, @"\\[ACFHQTWacfhqtwp][^;\\{}]*;", "").Replace(@"\P", " ").Replace(@"\X", " ").Replace(@"\~", " ");
        text = Regex.Replace(text, @"\\[LlOoKkNn]", "").Replace("{", "").Replace("}", "");
        text = Regex.Replace(text, @"\\U\+([0-9A-Fa-f]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        text = Regex.Replace(text, "%%[cC]", "Ø"); text = Regex.Replace(text, "%%[pP]", "±"); text = Regex.Replace(text, "%%[dD]", "°");
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    public static Typed Read(string text)
    {
        var rest = Plain(text); string? name = null; int? count = null; double? value = null, plus = null, minus = null; var decimals = 0;
        // A dimensional constraint shows its own name: width=120, or fx: width=120.
        if (Regex.Match(rest, @"^(?:fx:\s*)?([A-Za-z_]\w*)\s*=\s*") is { Success: true } named) { name = named.Groups[1].Value; rest = rest[named.Length..]; }
        if (Regex.Match(rest, @"^(\d+)\s*[xX×]\s*(?=[^\d]|\d)") is { Success: true } times && !Regex.IsMatch(rest, @"^\d+\s*[xX×]\s*\d+\s*°"))
        { count = int.Parse(times.Groups[1].Value, CultureInfo.InvariantCulture); rest = rest[times.Length..]; }
        var reference = Regex.IsMatch(rest, @"^\(.*\)$"); if (reference) rest = rest[1..^1].Trim();
        if (Regex.Match(rest, @"±\s*(\d*\.?\d+)") is { Success: true } both) { plus = minus = Parse(both.Groups[1].Value); rest = rest.Remove(both.Index, both.Length); }
        else if (Regex.Match(rest, @"\+\s*(\d*\.?\d+)\s*[\^/]?\s*-?\s*(\d*\.?\d+)") is { Success: true } pair)
        { plus = Parse(pair.Groups[1].Value); minus = Parse(pair.Groups[2].Value); rest = rest.Remove(pair.Index, pair.Length); }
        if (rest.Contains("<>")) rest = rest.Replace("<>", "");
        else if (Regex.Match(rest, @"^[ØR]?\s*(\d*\.?\d+)(?![\d.]*\s*[xX×])") is { Success: true } number)
        {
            var digits = number.Groups[1].Value; value = Parse(digits); decimals = digits.Contains('.') ? digits.Length - digits.IndexOf('.') - 1 : 0;
            rest = rest[number.Length..];
        }
        rest = Regex.Replace(rest, @"^[ØR]\s*|\s*[ØR]$", "").Trim();
        return new(name, count, reference, value, decimals, plus, minus, rest);
    }
    private static double Parse(string s) => double.Parse(s, CultureInfo.InvariantCulture);
}

/// <summary>A tolerance frame as AutoCAD stores it: cells split by %%v, symbols as letters in its gdt font.</summary>
internal sealed record ToleranceFrame(string? Control, double Value, bool Cylindrical, string? Modifier, IReadOnlyList<char> Datums, char? Datum, string? Problem)
{
    private static readonly Dictionary<char, string> Controls = new()
    {
        ['u'] = "Straightness", ['c'] = "Flatness", ['e'] = "Roundness", ['g'] = "Cylindricity", ['f'] = "Parallelism", ['b'] = "Perpendicularity",
        ['a'] = "Angularity", ['h'] = "CircularRunout", ['t'] = "TotalRunout", ['j'] = "Position", ['k'] = "LineProfile", ['d'] = "SurfaceProfile",
    };

    public static ToleranceFrame Read(string text)
    {
        static ToleranceFrame Bad(string why) => new(null, 0, false, null, [], null, why);
        var rows = Regex.Split(text, @"\^J|\\P|\n").Where(r => Regex.Replace(r, "%%[vV]", "").Trim().Length > 0).ToArray();
        if (rows.Length == 0) return Bad("it is empty");
        if (rows.Length > 1) return Bad("it has more than one row");
        // Symbols become private marks so that a datum letter is never mistaken for one.
        var row = Regex.Replace(rows[0], @"\{\\F\s*gdt(?:\.shx)?;\s*([A-Za-z])\s*\}", m => ((char)(0xE000 + char.ToLowerInvariant(m.Groups[1].Value[0]))).ToString(), RegexOptions.IgnoreCase);
        var cells = Regex.Split(row, "%%[vV]").Select(c => c.Trim()).ToArray(); var filled = cells.Where(c => c.Length > 0).ToArray();
        if (filled is [var only] && Regex.Match(only, @"^[-\[]?\s*([A-Z])\s*[-\]]?$") is { Success: true } letter)
            return new(null, 0, false, null, [], letter.Groups[1].Value[0], null);
        if (filled.Length < 2 || filled[0].Length != 1 || filled[0][0] < 0xE000) return Bad("its symbol is not one I know");
        var symbol = (char)(filled[0][0] - 0xE000);
        if (!Controls.TryGetValue(symbol, out var control)) return Bad(symbol is 'i' or 'r' ? "symmetry and concentricity are not supported" : "its symbol is not one I know");
        var body = filled[1]; string? modifier = null; var round = false; var digits = "";
        foreach (var c in body)
        {
            if (c < 0xE000) { digits += c; continue; }
            switch ((char)(c - 0xE000))
            {
                case 'n': round = true; break;
                case 'm': modifier = "MaximumMaterial"; break;
                case 'l': modifier = "LeastMaterial"; break;
                case 's': break; // regardless of feature size, which is the rule anyway
                default: return Bad("it has a modifier I cannot carry");
            }
        }
        digits = Regex.Replace(digits, "%%[cC]", _ => { round = true; return ""; }).Trim();
        if (!double.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return Bad($"its tolerance '{digits}' is not a number");
        var datums = new List<char>();
        foreach (var cell in filled.Skip(2))
        {
            if (cell.Length != 1 || cell[0] is < 'A' or > 'Z') return Bad(cell.Any(c => c >= 0xE000) ? "a datum has a material modifier" : "a second tolerance or a shared datum is not supported");
            datums.Add(cell[0]);
        }
        return new(control, value, round, modifier, datums, null, null);
    }
}
