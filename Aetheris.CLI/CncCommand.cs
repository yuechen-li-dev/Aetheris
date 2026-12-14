using System.Text.Json;
using Aetheris.Firmament.FrictionLab.CamLab;
using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.CLI;

internal static class CncCommand
{
    internal static int Run(string source, bool build, string? output, bool json, TextWriter stdout, TextWriter stderr,
        bool requireComplete, bool verifyStock)
    {
        var result = FirmamentCncCompiler.Compile(source);
        var job = result.Job;
        if (job != null && (verifyStock || build && job.Complete && job.Setups.Any(s => s.Travel != null)))
            job = job with { Verification = StockVerification.Verify(job) };
        var verification = job?.Verification;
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
        bool incomplete = requireComplete && job is { Complete: false };
        var replay = job?.Setups.Select(s => new { setup = s.Name, ready = s.Program!.Ready,
            events = s.Program.Events.Length, errors = s.Program.Errors }).ToArray() ?? [];
        var replayErrors = replay.SelectMany(r => r.errors.Select(error =>
            new FirmamentV2ValidationDiagnostic("cnc-replay", "error", $"{r.setup} · {error}"))).ToArray();
        bool refused = verification is { Verified: false };
        bool success = result.IsSuccess && !incomplete && replayErrors.Length == 0 && !refused;
        var diagnostics = replayErrors.Length > 0 ? replayErrors : incomplete
            ? new[] { new FirmamentV2ValidationDiagnostic("cnc-incomplete", "error",
                "Missing or blocked CNC operations. Resolve prerequisites listed in coverage before requiring completeness.") }
            : refused ? verification!.Findings.Select(f => new FirmamentV2ValidationDiagnostic(f.Code,"error",f.Message)).ToArray()
            : result.Diagnostics;
        var coverage = job?.Coverage;
        bool complete = job?.Complete == true, canPost = job?.CanPost == true;
        if (json)
        {
            var validation = new { source, status = success ? "valid" : incomplete ? "incomplete" : "invalid", domain = "CNC",
                validationLevel = result.IsSuccess ? "Built" : "BuildRejected", parserRoute = "UnifiedCNC", diagnostics,
                planned, pathRefusals, complete, canPost, coverage, replay, verification };
            object response = build
                ? new { command = "build", domain = "CNC", success, job = job?.Name,
                    outputDirectory = directory, planned, pathRefusals, complete, canPost, coverage, replay, verification, diagnostics }
                : new { firmamentV2Validation = validation };
            stdout.WriteLine(JsonSerializer.Serialize(response, CliRunner.JsonOptions));
        }
        else if (job != null)
        {
            stdout.WriteLine($"CNC {job.Name}: {job.Setups.Length} setup(s), {job.Removal.Bands.Length} bands, {planned} milling path group(s). Review only, no machine code.");
            foreach (var review in job.Coverage)
            {
                stdout.WriteLine($"{review.Setup} · {(review.Complete ? "Complete" : "Incomplete")} · {review.Planned} planned, {review.Missing} missing, {review.Blocked} blocked");
                foreach (var op in review.Operations.Where(o => o.Status != "Planned"))
                    stdout.WriteLine($"  {op.Id} · {op.Status} · {op.Reason} {op.Remedy}" +
                        (op.BlockedBy.Length == 0 ? "" : $" Waiting on {string.Join(", ",op.BlockedBy)}."));
            }
            foreach (var run in replay) stdout.WriteLine($"{run.setup} · {run.events} events · {(run.ready ? "replay checked" : "partial or refused replay")}");
            if (verification != null)
                stdout.WriteLine($"Stock · {verification.Status} · {verification.Columns} columns · XY bound {verification.HorizontalBound:0.######} mm");
            foreach (var diagnostic in diagnostics) stderr.WriteLine($"{diagnostic.Code} · {diagnostic.Message}");
            foreach (var item in pathRefusals) stderr.WriteLine($"{item.setup}/{item.feature}: milling path refused. {item.reason}");
            if (directory != null) stdout.WriteLine(directory);
        }
        else foreach (var d in result.Diagnostics)
            stderr.WriteLine($"{d.SourceFile ?? source}:{d.Line ?? 1}:{d.Column ?? 1}: {d.Code}: {d.Message}");
        return success ? 0 : 1;
    }
}
