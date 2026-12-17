using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Firmament.Assembly;
using static System.FormattableString;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record BoreTrial(BoreCapability Declaration, double? Target, double? Lower, double? Upper,
    double? Margin, ManufacturingVerdict Size, string Advice, string Message,
    double? BoreFeedMinutes = null, double? JobFeedMinutes = null, string? PlanFailure = null);
public sealed record BoreReview(string Aspect, ManufacturingVerdict Verdict, string[] Characteristics);
public sealed record BoreDecision(string Characteristic, string? Feature, string? Operation,
    double? Minimum, double? Maximum, double? Depth, string? Selected, BoreTrial[] Trials,
    BoreReview[] OtherControls, string[] Notes, ManufacturingVerdict Verdict, string Message)
{
    // Replay attaches a receipt to the same plan. A new setup or evidence needs a new judgment.
    internal CncJob? CheckedPlan { get; init; }

    internal bool Current(CncJob job) => CheckedPlan is { } plan &&
        job.Material == plan.Material && ReferenceEquals(job.Removal,plan.Removal) &&
        job.Coverage.SequenceEqual(plan.Coverage,ReferenceEqualityComparer.Instance) && ReferenceEquals(job.InspectionPlan,plan.InspectionPlan) &&
        ReferenceEquals(job.Verification,plan.Verification) && job.Setups.SequenceEqual(plan.Setups,ReferenceEqualityComparer.Instance) &&
        (Selected == null || job.PlanReady);
}

internal static class BorePlanning
{
    private static double Add(double a, double b) => WorstCaseStackup.Sum([a,b]);

    // The profile cycle has one finish assembly. Changing it must never retarget a second bore.
    internal static CncJob Select(CncJob source, string characteristic, Func<CncJob,CncJob> verify)
    {
        var items = source.InspectionPlan.Items;
        var rows = items.Where(i => i.Name == characteristic).ToArray();
        var row = rows.Length == 1 ? rows[0] : null;
        var feature = row?.Targets is [var name] ? name : null;
        var operation = source.Coverage.SelectMany(c => c.Operations)
            .FirstOrDefault(o => o.Kind == "Shaft" && o.Feature == feature)?.Id;
        var trials = new List<BoreTrial>();
        double? depth = null;
        CncJob? baseline = null;
        CncJob Original() => baseline ??= verify(source);
        CncJob Unknown(string reason) => Report(Original(), null, ManufacturingVerdict.Unknown, reason);

        if (row is not { Kind: "Hole diameter", Quantity: 1, Basic: false, Unresolved: null,
                Requirement: { Minimum: double min, Maximum: double max } limit } || feature == null)
            return Unknown("Choose a single hole diameter with resolved upper and lower limits.");
        if (source.Setups is not [{ PlateCycle: { Profile: { } profile, Drill: not null } cycle } setup] || operation == null ||
            setup.Holes.Where(h => h.SeatDepth == null && !h.MatchingDrills.Contains(cycle.Drill)).ToArray()
                is not [var hole] || hole.Name != feature || hole.Diameter != limit.Nominal)
            return Unknown("Select the one shaft finished by BoreFinish in a profiled plate setup.");
        depth = Add(hole.EntryZ,-hole.EndZ);
        if (source.BoreCapabilities.Length == 0)
            return Unknown("List the approved shop declarations in the job's boreCapabilities field.");

        var choices = new List<JudgmentCandidate<double>>();
        var plans = new Dictionary<string,CncJob>(StringComparer.Ordinal);
        foreach (var cap in source.BoreCapabilities)
        {
            var tool = setup.Tools.SingleOrDefault(t => t.Name == cap.Tool);
            var trial = Assess(cap,setup,source.Material,tool?.Cutter.Diameter,operation,
                hole.Diameter,depth.Value,min,max);
            if (trial.Size.Evidence != null)
            {
                var job = profile.BoreFinish == cap.Tool && hole.Diameter == trial.Target
                    ? Original() : verify(Rebuild(source,setup,hole,cap.Tool,trial.Target!.Value));
                var failure = Failure(job,operation,cap.Tool);
                trial = Timed(trial,job,operation) with { PlanFailure = failure };
                if (failure == null) plans.Add(cap.Name,job);
            }
            else if (cap.Tool == profile.BoreFinish)
                trial = Timed(trial,source,operation);
            trials.Add(trial);
            choices.Add(new(cap.Name, _ => plans.ContainsKey(cap.Name),
                _ => 1 / (1 + trial.JobFeedMinutes!.Value), _ => trial.PlanFailure ?? trial.Message));
        }
        var winner = new JudgmentEngine<double>().Evaluate(0,choices).Selection?.Candidate.Name;
        if (winner != null)
        {
            var best = trials.Single(t => t.Declaration.Name == winner);
            return Report(plans[winner],winner,best.Size,$"{winner} on {best.Declaration.Tool}. {best.Message}");
        }
        var verdict = trials.All(t => t.Size.Refutation != null)
            ? trials.MaxBy(t => t.Margin)!.Size : ManufacturingVerdict.Unknown;
        return Report(Original(),null,verdict,"No eligible bore process. " +
            string.Join(" ", trials.Select(t => $"{t.Declaration.Name} — {t.PlanFailure ?? t.Message}")));

        CncJob Report(CncJob job, string? selected, ManufacturingVerdict verdict, string message)
        {
            BoreReview Review(string aspect, params string[] kinds) => new(aspect,ManufacturingVerdict.Unknown,
                items.Where(i => feature != null && i.Targets.Contains(feature) && kinds.Contains(i.Kind))
                    .Select(i => i.Name).ToArray());
            var decision = new BoreDecision(characteristic,feature,operation,row?.Requirement?.Minimum,
                row?.Requirement?.Maximum,depth,selected,trials.ToArray(),
                [Review("Form","Cylindricity","Circularity","Straightness","Flatness"),
                 Review("Orientation","Perpendicularity","Parallelism","Angularity"),
                 Review("Position","Position"),Review("Finish","Surface finish")],
                items.Where(i => i.Note != null).Select(i => $"{i.Name} — {i.Note}").ToArray(),
                verdict,$"{characteristic} · {operation ?? "unbound"} · {message}")
            {
                CheckedPlan = job with { Setups = [..job.Setups], Coverage = [..job.Coverage], BoreDecision = null }
            };
            return job with { BoreDecision = decision };
        }
    }

    private static BoreTrial Assess(BoreCapability cap, MillingSetup setup, string material, double? target,
        string operation, double nominal, double depth, double min, double max)
    {
        BoreTrial Missing(string field) => new(cap,target,null,null,null,ManufacturingVerdict.Unknown,
            "Evidence",$"Supply matching evidence for {field} on {cap.Tool}.");
        if (cap.Operation != "BoreFinish") return Missing("the BoreFinish stage");
        if (cap.Setup != setup.Name) return Missing($"setup {setup.Name}");
        if (cap.Machine != setup.Machine?.Name) return Missing("the setup machine");
        if (cap.Material != material) return Missing(material);
        if (target is not double d) return Missing("a mounted assembly");
        if (nominal < cap.MinDiameter || nominal > cap.MaxDiameter || d < cap.MinDiameter || d > cap.MaxDiameter)
            return Missing("diameter range");
        if (depth < cap.MinDepth || depth > cap.MaxDepth) return Missing("depth range");
        var adjustment = Add(d,-nominal);
        if (adjustment < cap.MinAdjustment || adjustment > cap.MaxAdjustment) return Missing("authorized target adjustment");
        if (d < min || d > max || d <= Add(nominal,-2 * setup.PlateCycle!.Profile!.BoreAllowance))
            return Missing("a target inside the part limits and above the pilot diameter");

        double low = Add(d,cap.LowerDeviation), high = Add(d,cap.UpperDeviation);
        double lower = Add(low,-min), upper = Add(max,-high), margin = Math.Min(lower,upper);
        var witness = new ManufacturingEvidence(Invariant($"{cap.Source} rev {cap.Revision} · {low}–{high} mm"),
            margin,operation,"BoreFinish",cap.Tool);
        if (margin >= 0)
            return new(cap,d,low,high,margin,ManufacturingVerdict.Proven(witness),"Fits",
                Invariant($"Declared diameter fits with {margin} mm limiting margin."));
        var first = Math.Max(Math.Max(min,Add(min,-cap.LowerDeviation)),Math.Max(cap.MinDiameter,Add(nominal,cap.MinAdjustment)));
        var last = Math.Min(Math.Min(max,Add(max,-cap.UpperDeviation)),Math.Min(cap.MaxDiameter,Add(nominal,cap.MaxAdjustment)));
        string miss = Invariant($"{(lower <= upper ? "Lower" : "Upper")} limit missed by {-margin} mm. ");
        string action = first <= last
            ? Invariant($"Qualify a preset in {first}–{last} mm and reverify.")
            : (Add(high,-low) > Add(max,-min) ? "Spread exceeds the entire tolerance. " : "No authorized target fits. ") +
              "Choose another process. Any tolerance change requires engineering review.";
        return new(cap,d,low,high,margin,ManufacturingVerdict.Disproven(witness,-margin),
            first <= last ? "Retarget" : "ChangeProcess",miss + action);
    }

    private static BoreTrial Timed(BoreTrial trial, CncJob job, string operation)
    {
        var timing = job.Setups[0].Process?.Timing;
        return trial with { JobFeedMinutes = timing?.FeedMinutes,
            BoreFeedMinutes = timing?.Passes.FirstOrDefault(p => p.Operation == operation &&
                p.Stage == "BoreFinish" && p.Tool == trial.Declaration.Tool)?.FeedMinutes };
    }

    private static string? Failure(CncJob job, string operation, string tool)
    {
        var setup = job.Setups[0];
        if (!job.PlanReady) return setup.Paths.FirstOrDefault(p => p.Refusal != null)?.Refusal ??
            setup.Program?.Errors.FirstOrDefault() ?? setup.Process?.Findings.FirstOrDefault()?.Message ??
            job.Verification?.Findings.FirstOrDefault()?.Message ?? "Complete coverage and verify the process and stock.";
        if (setup.Process?.Timing?.Passes.Count(p => p.Operation == operation &&
            p.Stage == "BoreFinish" && p.Tool == tool) != 1) return "Verify the selected BoreFinish pass and feed.";
        return job.Manufacturing.Checks.FirstOrDefault(c => c.Rule.Field is not ("requireBoreCapability" or "controllerReplay")
            && c.Verdict.Evidence == null)?.Message;
    }

    private static CncJob Rebuild(CncJob source, MillingSetup setup, WorkHole hole, string tool, double diameter)
    {
        var cycle = setup.PlateCycle!;
        var candidate = setup with
        {
            PlateCycle = cycle with { Profile = cycle.Profile! with { BoreFinish = tool } },
            Holes = setup.Holes.Select(h => h == hole ? h with { FinishTarget = diameter } : h).ToArray(),
            Program = null, Process = null, Paths = [], ScheduledPasses = null, IslandRoughing = null, IslandFloor = null
        };
        var inventory = MachiningInventory.Derive(source.Removal);
        var paths = PlatePlanning.Plan(candidate,source.Removal,inventory.Assess(candidate));
        candidate = candidate with { Paths = MillLinking.Connect(paths,candidate.ClearanceZ) };
        var coverage = inventory.Assess(candidate);
        candidate = candidate with { Program = MotionProgram.Build(candidate,coverage,source.Removal.Blank) };
        candidate = candidate with { Process = ProcessPlan.Assess(candidate,coverage,source.Material) };
        return source with { Setups = [candidate], Coverage = [coverage], Verification = null, Controller = null,
            ReplayFailure = null, Comparison = null, Schedule = null, BoreDecision = null };
    }
}
