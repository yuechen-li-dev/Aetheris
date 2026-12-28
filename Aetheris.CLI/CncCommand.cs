using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.CLI;

internal static class CncCommand
{
    internal static int Propose(string[] args, TextWriter stdout, TextWriter stderr)
    {
        const string usage = "Usage: aetheris cnc-setup <plate.step> --shop <shop.firmament> --output <new-folder> [--profile <floor>] [--vise] [--flip] [--json]";
        if (args is ["--help"] or ["-h"]) { stdout.WriteLine(usage); return 0; }
        bool json = args.Contains("--json");
        string? profile=null;
        var index=Array.IndexOf(args,"--profile");
        if(index>=0)
        {
            if(index+1>=args.Length){stderr.WriteLine(usage); return 2;}
            profile=args[index+1];
            args=[..args[..index],..args[(index+2)..]];
        }
        bool vise = args.Contains("--vise");
        bool flip = args.Contains("--flip");
        if (args.Where(a => a is not ("--json" or "--vise" or "--flip")).ToArray() is not [var file,"--shop",var shop,"--output",var directory])
        { stderr.WriteLine(usage); return 2; }

        try
        {
            var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            if (File.Exists(output) || Directory.Exists(output))
                throw new InvalidDataException("Choose a new output folder. Existing setups are never overwritten.");
            var bytes = File.ReadAllBytes(file);
            using var reader = new StreamReader(new MemoryStream(bytes),new System.Text.UTF8Encoding(false,true));
            var shopBytes = File.ReadAllBytes(shop);
            using var shopReader = new StreamReader(new MemoryStream(shopBytes),new System.Text.UTF8Encoding(false,true));
            var proposal = CncSetupProposal.FromStep(reader.ReadToEnd(),out var part,vise,flip,shopReader.ReadToEnd(),profile);
            var staged = output+"."+Guid.NewGuid().ToString("N")+".tmp";
            Directory.CreateDirectory(staged);
            try
            {
                File.WriteAllBytes(Path.Combine(staged,"supplier.step"),bytes);
                File.WriteAllBytes(Path.Combine(staged,"shop.firmament"),shopBytes);
                File.WriteAllText(Path.Combine(staged,"part.firmament"),part);
                File.WriteAllText(Path.Combine(staged,"review.firmament"),proposal.Source);
                CncPackage.PublishDirectory(staged,output);
            }
            finally { if (Directory.Exists(staged)) Directory.Delete(staged,true); }
            var job = Path.Combine(output,"review.firmament");
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new { command = "cnc-setup", success = true, job, proposal },CliRunner.JsonOptions));
            else stdout.WriteLine($"Draft for review only. Check material, tools and workholding, then lock and verify {job}");
            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or FormatException or UnauthorizedAccessException)
        {
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new { command = "cnc-setup", success = false, message = e.Message },CliRunner.JsonOptions));
            else stderr.WriteLine(e.Message);
            return 1;
        }
    }

    internal static int Run(string source, bool build, string? output, bool json, TextWriter stdout, TextWriter stderr,
        bool requireComplete, bool verifyStock, bool requirePlan, bool post = false, string? replayNc = null)
    {
        var rootBeforeBuild = post ? File.ReadAllBytes(source) : null;
        var lockBeforeBuild = post ? File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source))!,
            FirmamentDependencyLock.FileName)) : null;
        var result = FirmamentCncCompiler.Compile(source);
        var job = result.Job;
        if (job != null && (verifyStock || job.Complete &&
            (job.HasManufacturingAssertions || build && job.Setups.Any(s => s.Travel != null))))
            job = ToolPlanning.VerifyAndSelect(job);
        var verification = job?.Verification;
        string? directory = null;
        if (build && job != null)
        {
            directory = Path.GetFullPath(output ?? Path.Combine("artifacts", "local", "cnc", Path.GetFileNameWithoutExtension(source)));
            if (File.Exists(directory) || post && Directory.Exists(directory) ||
                File.Exists(Path.Combine(directory,"op10.ngc")) || File.Exists(Path.Combine(directory,"op20.ngc")) ||
                File.Exists(Path.Combine(directory,"program.ngc")) || File.Exists(Path.Combine(directory,"replay.json")) ||
                Path.GetExtension(directory).ToLowerInvariant() is ".step" or ".stp" or ".nc" or ".ngc" or ".gcode" or ".json" or ".html")
            {
                const string message = "CNC builds require an output directory. Use --output <new directory> to preserve earlier controller packages.";
                if (json) stdout.WriteLine(JsonSerializer.Serialize(new { command = "build", success = false, diagnostics = new[] { new { code = "cnc-output-directory", message } } }, CliRunner.JsonOptions));
                else stderr.WriteLine(message);
                return 1;
            }
            if (!post || !job.CanAttemptPost) CncPackage.Review(job,directory);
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
        var process = job?.Setups.Select(s => s.Process!).ToArray() ?? [];
        bool planReady = job?.PlanReady == true;
        var processErrors = process.SelectMany(p => p.Findings.Select(f =>
            new FirmamentV2ValidationDiagnostic(f.Code, "error", $"{p.Setup} · {f.Message}"))).ToArray();
        bool success = result.IsSuccess && !incomplete && replayErrors.Length == 0 && !refused &&
            (!requirePlan || planReady);
        var diagnostics = replayErrors.Length > 0 ? replayErrors : incomplete
            ? new[] { new FirmamentV2ValidationDiagnostic("cnc-incomplete", "error",
                "Missing or blocked CNC operations. Resolve prerequisites listed in coverage before requiring completeness.") }
            : refused ? verification!.Findings.Select(f => new FirmamentV2ValidationDiagnostic(f.Code,"error",f.Message)).ToArray()
            : requirePlan && processErrors.Length > 0 ? processErrors
            : result.Diagnostics;
        var coverage = job?.Coverage;
        if (success && (post || replayNc != null) && job!.CanAttemptPost)
        {
            try
            {
                job = post ? CncPackage.Publish(job!,source,directory!,rootBeforeBuild!,lockBeforeBuild!)
                    : CncPackage.Replay(job!,replayNc!);
                if (!job.CanPost)
                    throw new InvalidDataException(job.ReplayFailure ?? "Manufacturing checks prevented package publication.");
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                success = false;
                directory = null;
                diagnostics = new[] { new FirmamentV2ValidationDiagnostic("cnc-controller-replay","error",e.Message) };
            }
        }
        var manufacturing = job?.Manufacturing;
        if (manufacturing is { Satisfied: false })
        {
            success = false;
            diagnostics = diagnostics.Concat(manufacturing.Diagnostics()).ToArray();
        }
        var controller = job?.Controller;
        bool complete = job?.Complete == true, canPost = job?.CanPost == true;
        if (json)
        {
            var validation = new { source, status = success ? "valid" : incomplete ? "incomplete" : "invalid", domain = "CNC",
                validationLevel = result.IsSuccess ? "Built" : "BuildRejected", parserRoute = "UnifiedCNC", diagnostics,
                planned, pathRefusals, complete, canPost, coverage, replay, verification, process, comparison = job?.Comparison, schedule = job?.Schedule, planReady, controller, manufacturing, inspectionPlan = job?.InspectionPlan };
            object response = build
                ? new { command = "build", domain = "CNC", success, job = job?.Name,
                    outputDirectory = directory, planned, pathRefusals, complete, canPost, coverage, replay, verification, process, comparison = job?.Comparison, schedule = job?.Schedule, planReady, controller, manufacturing, inspectionPlan = job?.InspectionPlan, diagnostics }
                : new { firmamentV2Validation = validation };
            stdout.WriteLine(JsonSerializer.Serialize(response, CliRunner.JsonOptions));
        }
        else if (job != null)
        {
            stdout.WriteLine($"CNC {job.Name}: {job.Setups.Length} setup(s), {job.Removal.Bands.Length} bands, {planned} milling path group(s).");
            stdout.WriteLine(controller == null ? "Review only, no machine code." :
                $"LinuxCNC · {controller.Events} events replayed · stock verified · software review only.");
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
            if (job?.Comparison is { } comparison)
                stdout.WriteLine($"Island passes · {comparison.Selected} · original feed {comparison.Baseline.FeedMinutes:0.00} min");
            if (job?.Schedule is { } schedule)
                stdout.WriteLine($"Pass order · {schedule.OriginalSelections} → {job.Setups[0].Process!.ToolChanges} tool selections · {schedule.OriginalRapidMm:0.0} mm rapid before scheduling · {schedule.Reason ?? "Reordered"}");
            foreach (var p in process)
            {
                if (p.Timing is { } time)
                    stdout.WriteLine($"{p.Setup} · Programmed feed {time.FeedMinutes:0.00} min · rapid travel {time.RapidMm:0.0} mm · excludes machine overhead");
                stdout.WriteLine($"{p.Setup} · Process {(p.Ready ? "checked" : "blocked")} · {p.Passes.Length} passes · {p.ToolChanges} tool selections");
                if (!requirePlan) foreach (var issue in p.Findings) stdout.WriteLine($"  {issue.Code} · {issue.Message}");
            }
            if (job?.InspectionPlan is { Items.Length: > 0 } plan)
                stdout.WriteLine($"Inspection · {plan.Assigned}/{plan.Items.Length} assigned · {plan.LimitReviews} limits to review · {plan.NoteReviews} notes");
            foreach (var feature in manufacturing!.Features)
                stdout.WriteLine(FormattableString.Invariant($"  {feature.Setup} · {feature.Feature ?? "Shared work"} · {feature.FeedMinutes:0.##} min ({feature.SharePercent:0.#}%)"));
            foreach (var check in manufacturing.Checks.Where(c => c.Verdict.Evidence != null))
                stdout.WriteLine($"{check.Rule.Field} · Proven · {check.Message}");
            foreach (var diagnostic in diagnostics)
            {
                string location = diagnostic.Line.HasValue ? $"{diagnostic.SourceFile}:{diagnostic.Line}:{diagnostic.Column} · " : "";
                stderr.WriteLine($"{location}{diagnostic.Code} · {diagnostic.Message}");
            }
            foreach (var item in pathRefusals) stderr.WriteLine($"{item.setup}/{item.feature}: milling path refused. {item.reason}");
            if (directory != null) stdout.WriteLine(directory);
        }
        else foreach (var d in result.Diagnostics)
            stderr.WriteLine($"{d.SourceFile ?? source}:{d.Line ?? 1}:{d.Column ?? 1}: {d.Code}: {d.Message}");
        return success ? 0 : 1;
    }
}
