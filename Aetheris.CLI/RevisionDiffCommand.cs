using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aetheris.Kernel.Firmament.Compare;

namespace Aetheris.CLI;

/// <summary><c>aetheris diff old.step new.step</c>: what changed between two revisions of a part.</summary>
internal static class RevisionDiffCommand
{
    private const string Usage = "Usage: aetheris diff <before.step|.firmament> <after.step|.firmament> [--tolerance <mm>] [--exit-code] [--json]";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions json)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            CommandHelp.Write(stdout, Usage, "Compare two revisions of a part by their holes, faces, datums and tolerances. Entity numbers, face order and face splits do not count as changes. With --exit-code, 2 means they differ.", "aetheris diff bracket-revA.step bracket-revB.step");
            return args.Length == 0 ? 1 : 0;
        }
        var files = new List<string>(); var tolerance = PartRevisionCompare.DefaultTolerance; var asJson = false; var exitCode = false;
        for (var i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "--json": asJson = true; break;
                case "--exit-code": exitCode = true; break;
                case "--tolerance" when i + 1 < args.Length && double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) && t > 0 && double.IsFinite(t): tolerance = t; i++; break;
                default: if (args[i].StartsWith('-')) { stderr.WriteLine($"Unknown option or missing value: '{args[i]}'."); stderr.WriteLine(Usage); return 1; } files.Add(args[i]); break;
            }
        if (files.Count != 2) { stderr.WriteLine("Name two parts: the older, then the newer."); stderr.WriteLine(Usage); return 1; }
        if (PartInput.Load(files[0], stderr) is not { } before || PartInput.Load(files[1], stderr) is not { } after) return 1;
        var report = PartRevisionCompare.Compare(new(Path.GetFileName(files[0]), before.Body, before.Requirements), new(Path.GetFileName(files[1]), after.Body, after.Requirements), tolerance);
        if (report is null) { stderr.WriteLine("diff-part-unreadable: One of the parts could not be meshed, so nothing was compared."); return 1; }
        var problems = new[] { before, after }.Where(p => p.RequirementsProblem is not null).Select(p => $"The tolerances of {p.Name} could not be read: {p.RequirementsProblem}").ToArray();
        if (problems.Length > 0) report = report with { Notes = [.. report.Notes, .. problems] };
        if (asJson)
        {
            var options = new JsonSerializerOptions(json); options.Converters.Add(new JsonStringEnumConverter());
            stdout.WriteLine(JsonSerializer.Serialize(new { success = true, report }, options));
        }
        else stdout.Write(PartRevisionCompare.Patch(report));
        return exitCode && !report.Same ? 2 : 0;
    }
}
