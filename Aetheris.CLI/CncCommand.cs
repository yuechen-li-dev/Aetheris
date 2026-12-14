using System.Text.Json;
using Aetheris.Firmament.FrictionLab.CamLab;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI;

internal static class CncCommand
{
    internal static int Run(string source, bool build, string? output, bool json, TextWriter stdout, TextWriter stderr)
    {
        var result = FirmamentCncCompiler.Compile(source);
        var job = result.Job;
        string? directory = null;
        if (build && job != null)
        {
            directory = Path.GetFullPath(output ?? Path.Combine("artifacts", "local", "cnc", Path.GetFileNameWithoutExtension(source)));
            if (File.Exists(directory) || Path.GetExtension(directory).ToLowerInvariant() is ".step" or ".stp" or ".nc" or ".gcode" or ".json" or ".html")
            {
                const string message = "CNC builds require an output directory. Use --output <directory> for job.json and review.html.";
                if (json) stdout.WriteLine(JsonSerializer.Serialize(new { command = "build", success = false, diagnostics = new[] { new { code = "cnc-output-directory", message } } }, CliRunner.JsonOptions));
                else stderr.WriteLine(message);
                return 1;
            }
            var text = JsonSerializer.Serialize(job, CliRunner.JsonOptions);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "job.json"), text);
            File.WriteAllText(Path.Combine(directory, "review.html"), RemovalView.Render(job));
        }
        var pathRefusals = job?.Setups.SelectMany(s => s.Paths.Where(p => p.Refusal != null)
            .Select(p => new { setup = s.Name, feature = p.Feature, reason = p.Refusal })).ToArray() ?? [];
        var planned = job?.Setups.Sum(s => s.Paths.Count(p => p.Refusal == null)) ?? 0;
        if (json)
        {
            var validation = new { source, status = result.IsSuccess ? "valid" : "invalid", domain = "CNC",
                validationLevel = result.IsSuccess ? "Built" : "BuildRejected", parserRoute = "UnifiedCNC", diagnostics = result.Diagnostics,
                planned, pathRefusals };
            object response = build
                ? new { command = "build", domain = "CNC", success = result.IsSuccess, job = job?.Name,
                    outputDirectory = directory, planned, pathRefusals, diagnostics = result.Diagnostics }
                : new { firmamentV2Validation = validation };
            stdout.WriteLine(JsonSerializer.Serialize(response, CliRunner.JsonOptions));
        }
        else if (job != null)
        {
            stdout.WriteLine($"CNC {job.Name}: {job.Setups.Length} setup(s), {job.Removal.Bands.Length} bands, {planned} milling path group(s). Review only, no machine code.");
            foreach (var item in pathRefusals) stderr.WriteLine($"{item.setup}/{item.feature}: milling path refused. {item.reason}");
            if (directory != null) stdout.WriteLine(directory);
        }
        else foreach (var d in result.Diagnostics)
            stderr.WriteLine($"{d.SourceFile ?? source}:{d.Line ?? 1}:{d.Column ?? 1}: {d.Code}: {d.Message}");
        return result.IsSuccess ? 0 : 1;
    }
}
