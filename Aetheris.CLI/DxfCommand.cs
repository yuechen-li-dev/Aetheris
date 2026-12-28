using System.Globalization;
using System.Text;
using System.Text.Json;
using Aetheris.Kernel.Firmament.Drafting;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.CLI;

/// <summary><c>aetheris dxf</c>: a dimensioned plan view becomes a parametric part.</summary>
internal static class DxfCommand
{
    private const string Usage = "Usage: aetheris dxf <drawing.dxf> --thickness <length> [--name <part>] [--layer <layer>] [--units mm|inch] [--tolerance f|m|c|v] [--back <datum>] [--out part.firmament] [--force] [--json]";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions options)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            CommandHelp.Write(args.Length == 0 ? stderr : stdout, Usage, "Read a dimensioned plan view as a flat part. Its dimensions become parameters and its tolerances requirements.", "aetheris dxf plate.dxf --thickness 14mm --tolerance m --back A");
            return args.Length == 0 ? 1 : 0;
        }
        string? name = null, layer = null, output = null; double? thickness = null, unit = null; char? grade = null, back = null; var force = false; var json = false;
        for (var i = 1; i < args.Length; i++)
            switch (args[i])
            {
                case "--json": json = true; break;
                case "--force": force = true; break;
                case "--name" when i + 1 < args.Length: name = args[++i]; break;
                case "--layer" when i + 1 < args.Length: layer = args[++i]; break;
                case "--out" when i + 1 < args.Length: output = args[++i]; break;
                case "--thickness" when i + 1 < args.Length && Length(args[i + 1]) is > 0 and var t: thickness = t; i++; break;
                case "--units" when i + 1 < args.Length && args[i + 1] is ("mm" or "inch"): unit = args[++i] == "inch" ? 25.4 : 1; break;
                case "--tolerance" when i + 1 < args.Length && args[i + 1] is ("f" or "m" or "c" or "v"): grade = args[++i][0]; break;
                case "--back" when i + 1 < args.Length && args[i + 1] is [>= 'A' and <= 'Z']: back = args[++i][0]; break;
                default: stderr.WriteLine($"Unexpected or incomplete option '{args[i]}'."); stderr.WriteLine(Usage); return 1;
            }
        int Fail(params string[] problems)
        {
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new { success = false, input = args[0], problems }, options)); else foreach (var p in problems) stderr.WriteLine(p);
            return 1;
        }
        if (thickness is null) return Fail("A plan view does not show how thick the part is. Add --thickness, for example --thickness 14mm.");
        if (!File.Exists(args[0])) return Fail($"There is no file {args[0]}.");
        var read = DxfReader.Read(DxfText.Decode(File.ReadAllBytes(args[0])), layer, unit);
        if (read.Sheet is not { } sheet) return Fail(read.Problem!);
        if (read.Unit is null && unit is null) return Fail("The drawing does not state its unit. Add --units mm or --units inch.");
        if (read.Unit is { } stated && unit is { } said && stated != said) return Fail($"The drawing states its own unit, {DraftUnits(stated)}. Remove --units.");

        name ??= Path.GetFileNameWithoutExtension(args[0]); output ??= Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, name + ".firmament");
        if (File.Exists(output) && !force) return Fail($"{output} already exists. Choose another file with --out, or replace it with --force.");
        var part = DraftedPart.Build(sheet, new(name, thickness.Value, grade, back));
        if (!part.Built) return Fail([.. part.Errors]);
        File.WriteAllText(output, part.Draft.Source, new UTF8Encoding(false));
        if (json) stdout.WriteLine(JsonSerializer.Serialize(new { success = true, input = args[0], output, findings = part.Draft.Findings.Select(f => new { kind = f.Kind.ToString(), f.Message, f.Ids }) }, options));
        else
        {
            stdout.WriteLine($"Wrote {output}");
            foreach (var f in part.Draft.Findings) stdout.WriteLine((f.Kind == FindingKind.LeftOut ? "Left out: " : "Not dimensioned: ") + f.Message);
        }
        return 0;
    }

    private static string DraftUnits(double mm) => mm switch { 1 => "mm", 25.4 => "inch", 10 => "cm", 1000 => "m", 304.8 => "foot", _ => mm.ToString(CultureInfo.InvariantCulture) + " mm" };

    private static double? Length(string text)
    {
        var mm = FirmamentSourceLowering.Canonical(text); if (mm.EndsWith("mm", StringComparison.Ordinal)) mm = mm[..^2];
        return double.TryParse(mm, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
