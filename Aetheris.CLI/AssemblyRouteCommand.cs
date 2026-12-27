using System.Globalization;
using System.Text;
using System.Text.Json;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.CLI;

/// <summary>Finds a way for a pipe and writes its corners into the source.</summary>
internal static class AssemblyRouteCommand
{
    internal const string Usage = "aetheris asm route <assembly.firmament|assembly.firmasm> <lines.Path> [--clearance 30mm] [--between <step> <step>] [--above 0mm] [--dry-run] [--json]";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { (args.Length == 0 ? stderr : stdout).WriteLine(Usage); return args.Length == 0 ? 1 : 0; }
        try
        {
            if (args.Length < 2 || args[1].StartsWith('-')) throw new ArgumentException("asm route needs a file and a path of a layout, as lines.Supply.");
            double? clearance = null, above = null; (string, string)? between = null; bool dry = false, json = false;
            for (var i = 2; i < args.Length; i++)
                if (args[i] == "--clearance" && i + 1 < args.Length) { clearance = Length(args[++i]); if (clearance < 0) throw new ArgumentException("--clearance cannot be less than zero."); }
                else if (args[i] == "--above" && i + 1 < args.Length) above = Length(args[++i]);
                else if (args[i] == "--between" && i + 2 < args.Length) between = (args[++i], args[++i]);
                else if (args[i] == "--dry-run") dry = true;
                else if (args[i] == "--json") json = true;
                else throw new ArgumentException("Unknown or incomplete route option: " + args[i]);
            var file = Path.GetFullPath(args[0]); var route = AssemblyRoute.Find(file, args[1], clearance, between, above); var write = route.Source is not null && !dry;
            if (write) File.WriteAllText(file, route.Source, new UTF8Encoding(File.ReadAllBytes(file).AsSpan().StartsWith((byte[])[0xEF, 0xBB, 0xBF])));
            if (json)
                stdout.WriteLine(JsonSerializer.Serialize(new { success = route.Source is not null, file, path = args[1], written = write, corners = route.Lines, lengthMm = Math.Round(route.LengthMm, 3), clearanceMm = route.ClearanceMm, leastMm = route.LeastMm, nearest = route.Nearest, notes = route.Notes, error = route.Error }, CliRunner.JsonOptions));
            else
            {
                foreach (var note in route.Notes) stdout.WriteLine("Note: " + note);
                if (route.Source is null) stderr.WriteLine($"No route for {args[1]}: {route.Error}");
                else
                {
                    stdout.WriteLine(FormattableString.Invariant($"{args[1]}: {route.Lines.Count} corner{(route.Lines.Count == 1 ? "" : "s")}, {route.LengthMm:0.#} mm along the centreline")
                        + (route.LeastMm is { } least ? FormattableString.Invariant($", {least:0.##} mm from {route.Nearest} at the nearest ({route.ClearanceMm:0.###} mm asked)") : "") + ".");
                    foreach (var line in route.Lines) stdout.WriteLine("    " + line);
                    stdout.WriteLine(write ? $"Written to {args[0]}." : "Not written, because of --dry-run.");
                }
            }
            return route.Source is null ? 1 : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { stderr.WriteLine("assembly-route-command-invalid: " + e.Message); return 1; }

        static double Length(string text) => FirmamentSyntaxParser.ParseExpression(text).Expression is { } value && FirmamentSyntaxValues.TryMeasure(value, "mm", out var mm) && double.IsFinite(mm) ? mm
            : throw new ArgumentException($"'{text}' is not a length, as 30mm.");
    }
}
