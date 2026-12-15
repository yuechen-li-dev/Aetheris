using Aetheris.Kernel.Core.Judgment;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record PassTime(string Operation, string Stage, string Tool, double FeedMm, double FeedMinutes, double RapidMm)
{
    public bool SelectsTool { get; init; }
}

/// <summary>Programmed feed only. Rapid distances and tool counts are separate until machine timing is known.</summary>
public sealed record FeedEstimate(PassTime[] Passes)
{
    public double FeedMinutes => Passes.Sum(p => p.FeedMinutes);
    public double FeedMm => Passes.Sum(p => p.FeedMm);
    public double RapidMm => Passes.Sum(p => p.RapidMm);

    internal static FeedEstimate? Measure(MotionEvent[] events)
    {
        var passes = new List<PassTime>();
        double length = 0, minutes = 0, rapid = 0;
        bool selectsTool = false;
        foreach (var e in events)
        {
            if (e.Kind == "ToolChange") selectsTool = true;
            else if (e.Mode == "Feed")
            {
                if (e.FeedMmPerMin is not double rate || !(rate > 0 && double.IsFinite(rate))) return null;
                length += e.Length;
                minutes += e.Length / rate;
                if (!double.IsFinite(minutes)) return null;
            }
            else if (e.Mode == "Rapid") rapid += e.Length;
            else if (e.Kind == "End")
            {
                passes.Add(new(e.Operation!,e.Stage!,e.Tool!,length,minutes,rapid) { SelectsTool = selectsTool });
                selectsTool = false;
                length = minutes = rapid = 0;
            }
        }
        return passes.Count > 0 ? new(passes.ToArray()) : null;
    }
}

public sealed record ToolTrial(string Name, string RoughTool, string FloorTool, double? FeedMinutes,
    int? ToolSelections, double? RapidMm, string? Rejection);
public sealed record ToolComparison(string Selected, FeedEstimate Baseline, ToolTrial[] Trials);

/// <summary>Compare explicitly permitted island passes against a verified job. Keep the
/// original program intact when a faster proposal cannot pass the same replay.</summary>
public static class ToolPlanning
{
    public static CncJob VerifyAndSelect(CncJob source)
        => source.Rules.FirstOrDefault(r => r.Field == "requireBoreCapability") is { } rule
            ? BorePlanning.Select(source, rule.Expected, VerifyPlan) : VerifyPlan(source);

    private static CncJob VerifyPlan(CncJob source) => PassScheduling.Optimize(SelectTools(source));

    private static CncJob SelectTools(CncJob source)
    {
        var baseline = source with { Verification = StockVerification.Verify(source), Controller = null, ReplayFailure = null };
        if (!baseline.PlanReady || baseline.Setups is not [var setup] ||
            setup.ScheduledPasses != null || setup.IslandRoughing != null || setup.IslandFloor != null ||
            setup.Process?.Timing is not { FeedMinutes: > 0 } original ||
            setup.IslandRoughingOptions.Length + setup.IslandFloorOptions.Length == 0 ||
            !setup.Paths.Any(p => p.Kind == "Island")) return baseline;

        var inventory = MachiningInventory.Derive(source.Removal);
        var choices = new List<JudgmentCandidate<double>>();
        var trials = new List<ToolTrial>();
        var jobs = new Dictionary<string,CncJob>();
        Add("Original",baseline,null,setup.Roughing,setup.Finishing);
        foreach (var rough in setup.IslandRoughingOptions.Where(x => x != setup.Roughing).OrderBy(x => x.Name,StringComparer.Ordinal).Prepend(null))
        foreach (var floor in setup.IslandFloorOptions.OrderBy(x => x.Name,StringComparer.Ordinal).Prepend(null))
        {
            if (rough == null && floor == null) continue;
            var bulk = rough ?? setup.Roughing;
            var skin = floor ?? setup.Finishing;
            var name = $"{bulk.Name} / {skin.Name}";
            if (bulk.WallAllowance != setup.Roughing.WallAllowance || bulk.FloorAllowance != setup.Roughing.FloorAllowance)
            {
                Add(name,null,"Match the original roughing allowances.",bulk,skin);
                continue;
            }
            var candidate = setup with { IslandRoughing = rough, IslandFloor = floor, Program = null, Process = null, Paths = [] };
            var paths = PlatePlanning.Plan(candidate,source.Removal,inventory.Assess(candidate));
            if (paths.FirstOrDefault(p => p.Refusal != null)?.Refusal is string reason)
            {
                Add(name,null,reason,bulk,skin);
                continue;
            }
            candidate = candidate with { Paths = MillLinking.Connect(paths,candidate.ClearanceZ) };
            var coverage = inventory.Assess(candidate);
            candidate = candidate with { Program = MotionProgram.Build(candidate,coverage,source.Removal.Blank) };
            var process = ProcessPlan.Assess(candidate,coverage,source.Material);
            var trial = source with { Setups = [candidate with { Process = process }], Coverage = [coverage],
                Verification = null, Controller = null, Comparison = null };
            var issue = candidate.Program.Errors.FirstOrDefault() ?? process.Findings.FirstOrDefault()?.Message;
            if (!process.Ready || !trial.Complete || process.Timing == null)
                issue ??= "Resolve coverage, motion and cutting data before comparing.";
            if (issue == null)
            {
                var verification = StockVerification.Verify(trial);
                if (!verification.Verified) issue = verification.Findings.FirstOrDefault()?.Message ?? "Stock verification failed.";
                trial = trial with { Verification = verification };
            }
            Add(name,trial,issue,bulk,skin);
        }
        var result = new JudgmentEngine<double>().Evaluate(original.FeedMinutes,choices);
        var selected = result.Selection!.Value.Candidate.Name;
        return jobs[selected] with { Comparison = new(selected,original,trials.ToArray()) };

        void Add(string name, CncJob? job, string? reason, MillingPolicy rough, MillingPolicy floor)
        {
            var process = job?.Setups[0].Process;
            var time = process?.Timing;
            if (!ReferenceEquals(job,baseline) && time?.FeedMinutes >= original.FeedMinutes - 1e-8)
                reason ??= "No programmed feed time saved.";
            if (reason == null) jobs.Add(name,job!);
            trials.Add(new(name,rough.Tool,floor.Tool,time?.FeedMinutes,process?.ToolChanges,time?.RapidMm,reason));
            choices.Add(new(name,_ => reason == null, minutes => (minutes - time!.FeedMinutes) / minutes, _ => reason!));
        }
    }
}
