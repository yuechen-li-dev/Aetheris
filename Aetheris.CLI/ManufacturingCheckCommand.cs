using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aetheris.Kernel.Core.Math;
using Aetheris.Modules.BuiltIn.Manufacturing;

namespace Aetheris.CLI;

/// <summary><c>aetheris check part.step</c>: the part against the limits of each manufacturing process.</summary>
internal static class ManufacturingCheckCommand
{
    private const string Usage = "Usage: aetheris check <part.step|part.firmament> [--process machining,sheetmetal,molding,additive] [--shop <shop.firmament>] [--material <resin>] [--pull +Z] [--build +Z] [--require-clean] [--limits] [--json]";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions json)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            CommandHelp.Write(stdout, Usage, "Check any solid against the limits of machining, sheet metal, molding and printing. Limits come from a shop's policy file, else from common starting values; anything the model does not say is reported as not measured.",
                "aetheris check bracket.step --process machining --shop shop.firmament --json");
            return args.Length == 0 ? 1 : 0;
        }
        string? part = null, shop = null; var asJson = false; var requireClean = false; var showLimits = false; var options = new ManufacturingCheckOptions();
        int Bad(string message) { stderr.WriteLine(message); stderr.WriteLine(Usage); return 1; }
        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--json": asJson = true; break;
                case "--require-clean": requireClean = true; break;
                case "--limits": showLimits = true; break;
                case "--shop" when value is not null: shop = value; i++; break;
                case "--material" when value is not null: options = options with { Material = value }; i++; break;
                case "--pull" or "--build" when value is not null:
                    if (Direction(value) is not { } direction) return Bad($"'{value}' is not a direction. Use +X, -Y, +Z or x,y,z.");
                    options = args[i] == "--pull" ? options with { Pull = direction } : options with { Build = direction }; i++; break;
                case "--process" when value is not null:
                    var names = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var chosen = new List<CheckProcess>();
                    foreach (var name in names)
                        if (!int.TryParse(name, out _) && Enum.TryParse<CheckProcess>(name.Replace("-", "", StringComparison.Ordinal), true, out var process)) chosen.Add(process);
                        else return Bad($"'{name}' is not a process. Use machining, sheetmetal, molding or additive.");
                    options = options with { Processes = chosen }; i++; break;
                default:
                    if (args[i].StartsWith('-') || part is not null) return Bad($"Unknown option '{args[i]}'.");
                    part = args[i]; break;
            }
        }
        var writer = new JsonSerializerOptions(json) { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals }; writer.Converters.Add(new JsonStringEnumConverter());
        if (showLimits)
        {
            stdout.WriteLine(asJson ? JsonSerializer.Serialize(ManufacturingCheck.Limits, writer)
                : string.Join("\n", ManufacturingCheck.Limits.Select(l => $"{l.Process,-11} {l.Member,-34} {l.Requirement} {(l.AtLeast ? ">=" : "<=")} {(double.IsNaN(l.Default) ? "(material)" : l.Default.ToString(CultureInfo.InvariantCulture))} {l.Unit}")));
            return 0;
        }
        if (part is null) return Bad("Name the part to check.");
        if (shop is not null && !File.Exists(shop)) { stderr.WriteLine($"Shop file not found: {shop}"); return 1; }
        if (shop is not null) options = options with { ShopSource = File.ReadAllText(shop) };

        if (PartInput.Load(part, stderr) is not { } input) return 1;
        var report = ManufacturingCheck.Run(input.Body, input.Name, input.Requirements, options);
        if (report is null) { stderr.WriteLine("check-part-unreadable: The part's faces could not be meshed, so nothing was measured."); return 1; }
        if (input.RequirementsProblem is { } problem) report = report with { Notes = [.. report.Notes, "The file's tolerances could not be read: " + problem] };
        var clean = report.Processes.Any(p => p.Applies && p.Failures + p.Warnings + p.NotMeasured == 0);
        if (asJson) stdout.WriteLine(JsonSerializer.Serialize(new { success = true, clean, report.Part, report.Processes, report.Results, report.Notes }, writer));
        else Write(report, stdout);
        return requireClean && !clean ? 2 : 0;
    }

    private static Vector3D? Direction(string text)
    {
        if (text.Length == 2 && text[0] is '+' or '-' && "XYZ".IndexOf(char.ToUpperInvariant(text[1])) is var axis and >= 0)
        { var s = text[0] == '-' ? -1d : 1d; return new(axis == 0 ? s : 0, axis == 1 ? s : 0, axis == 2 ? s : 0); }
        var parts = text.Split(','); var v = new double[3];
        for (var i = 0; i < 3; i++) if (parts.Length != 3 || !double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i])) return null;
        var d = new Vector3D(v[0], v[1], v[2]); return d.Length > 1e-9 ? d : null;
    }

    private static void Write(ManufacturingCheckReport report, TextWriter stdout)
    {
        stdout.WriteLine(report.Part);
        foreach (var process in report.Processes)
        {
            stdout.WriteLine(); stdout.WriteLine($"{process.Process}: {process.Verdict}. {char.ToUpperInvariant(process.Basis[0])}{process.Basis[1..]}.");
            foreach (var result in report.Results.Where(r => r.Process == process.Process).OrderBy(r => r.Status switch { CheckStatus.Fail => 0, CheckStatus.Warning => 1, CheckStatus.NotMeasured => 2, _ => 3 }))
            {
                stdout.WriteLine($"  {result.Status switch { CheckStatus.Fail => "FAIL", CheckStatus.Warning => "WARN", CheckStatus.NotMeasured => "not measured", _ => "ok" },-13}{result.Rule}: {result.Requirement}{(result.LimitSource is "rule" ? "" : $" [{result.LimitSource}]")}. {result.Finding}");
                if (result.Outside > 0)
                {
                    foreach (var place in result.Places.Take(4)) stdout.WriteLine($"                 {place.Feature}{(result.Limit is null ? "" : $": {place.Measured.ToString("0.###", CultureInfo.InvariantCulture)} {result.Unit}")} at {place.At}");
                    if (result.Outside > 4) stdout.WriteLine($"                 and {result.Outside - 4} more; use --json for the list");
                    if (result.Change is not null) stdout.WriteLine($"                 {result.Change}");
                }
            }
        }
        stdout.WriteLine(); foreach (var note in report.Notes) stdout.WriteLine(note);
    }
}
