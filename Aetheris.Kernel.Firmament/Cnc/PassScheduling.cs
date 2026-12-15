namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record ScheduleComparison(int OriginalSelections, double OriginalRapidMm, int States, string? Reason);

/// <summary>Sequence whole passes, keeping the tool plan and declared starting pose fixed.</summary>
internal static class PassScheduling
{
    private const int StateLimit = 100_000;
    private readonly record struct Cost(int Changes, double Distance, int Next);

    private static (MachiningOperation Op, MillStage Stage)[] Canonical(MillingSetup setup, SetupCoverage coverage) =>
        coverage.Operations.Where(o => o.PathIndex.HasValue)
            .SelectMany(o => setup.Paths[o.PathIndex!.Value].Stages.Select(stage => (o,stage))).ToArray();

    internal static (MachiningOperation Op, MillStage Stage)[] Sequence(MillingSetup setup, SetupCoverage coverage)
    {
        var passes = Canonical(setup,coverage);
        return setup.ScheduledPasses is { } order ? order.Select(i => passes[i]).ToArray() : passes;
    }

    // Check independently of the optimizer, including during decoded controller replay.
    internal static string? Check(MillingSetup setup, SetupCoverage coverage)
    {
        if (setup.ScheduledPasses is not { } order) return null;
        if (!setup.MinimizeToolChanges || !coverage.Complete) return "Enable scheduling only on a complete setup.";
        var passes = Canonical(setup,coverage);
        if (order.Length != passes.Length || order.Length == 0 || order[0] != 0)
            return "Keep the original starting pass and schedule every pass once.";
        var completed = new HashSet<string>(StringComparer.Ordinal);
        var seen = new bool[passes.Length];
        foreach (int i in order)
        {
            if ((uint)i >= passes.Length || seen[i]) return "Schedule every pass exactly once.";
            var op = passes[i].Op;
            if (i > 0 && passes[i-1].Op == op && !seen[i-1])
                return $"Keep the original stage order within {op.Id}.";
            foreach (var parent in op.Requires)
                if (!completed.Contains(parent.Id)) return $"Complete {parent.Id} before starting {op.Id}.";
            seen[i] = true;
            if (i+1 == passes.Length || passes[i+1].Op != op) completed.Add(op.Id);
        }
        return null;
    }

    internal static CncJob Optimize(CncJob job)
    {
        if (!job.PlanReady || job.Setups is not [{ MinimizeToolChanges: true, ScheduledPasses: null } setup] ||
            setup.Process?.Timing is not { } original) return job;
        var coverage = job.Coverage.Single();
        var passes = Canonical(setup,coverage);
        var memo = new Dictionary<(ulong Done,int Last),Cost>();
        ScheduleComparison Result(string? reason) => new(setup.Process.ToolChanges,original.RapidMm,memo.Count,reason);
        CncJob Keep(string reason) => job with { Schedule = Result(reason) };
        if (passes.Length > 64) return Keep("Kept the original order. Exact scheduling supports up to 64 passes.");

        var required = new ulong[passes.Length];
        var toolBits = new ulong[passes.Length];
        var tools = new Dictionary<string,ulong>(StringComparer.Ordinal);
        var lastStage = new Dictionary<string,int>(StringComparer.Ordinal);
        var stages = new MillStage[passes.Length];
        var indices = new int[passes.Length];
        for (int i = 0; i < passes.Length; i++)
        {
            var (op,stage) = passes[i];
            tools.TryAdd(stage.Tool,1UL << i);
            toolBits[i] = tools[stage.Tool];
            if (lastStage.TryGetValue(op.Id,out int previous))
            {
                required[i] = 1UL << previous;
                indices[i] = indices[previous]+1;
            }
            else foreach (var parent in op.Requires) required[i] |= 1UL << lastStage[parent.Id];
            lastStage[op.Id] = i;
            // Only the leading clearance traverse belongs to the old predecessor.
            // Retain all internal traverses, entries, cutting moves and retracts.
            stages[i] = stage.Links[0].Kind == "Traverse" ? stage with { Links = stage.Links[1..] } : stage;
        }

        ulong all = ulong.MaxValue >> (64-passes.Length);
        var order = new int[passes.Length];
        ulong done = 1;
        if (Solve(done,0) == null)
            return Keep($"Kept the original order. Scheduling exceeded {StateLimit} search states.");
        for (int k = 1; k < order.Length; k++)
        {
            order[k] = memo[(done,order[k-1])].Next;
            done |= 1UL << order[k];
        }
        if (order.SequenceEqual(Enumerable.Range(0,order.Length))) return Keep("The original order is already optimal.");

        var paths = setup.Paths.Select(p => p with { Stages = p.Stages.ToArray() }).ToArray();
        MillPoint? end = null;
        foreach (int i in order)
        {
            var path = paths[passes[i].Op.PathIndex!.Value];
            path.Stages[indices[i]] = MillLinking.ConnectStage(stages[i],end,setup.ClearanceZ);
            end = stages[i].Links[^1].End;
        }
        var candidate = setup with { Paths = paths, ScheduledPasses = order, Process = null, Program = null };
        if (Check(candidate,coverage) is { } issue) return Keep(issue);
        var program = MotionProgram.Build(candidate,coverage,job.Removal.Blank);
        if (!program.Ready) return Keep(program.Errors.FirstOrDefault() ?? "Motion replay failed.");
        candidate = candidate with { Program = program };
        var process = ProcessPlan.Assess(candidate,coverage,job.Material);
        if (!process.Ready || process.Timing is not { } timing ||
            Math.Abs(timing.FeedMinutes-original.FeedMinutes) > 1e-8)
            return Keep("The proposed sequence failed the process or feed-time check.");
        if (process.ToolChanges > setup.Process.ToolChanges ||
            process.ToolChanges == setup.Process.ToolChanges && timing.RapidMm >= original.RapidMm-1e-7)
            return Keep("The original order is already optimal.");
        var trial = job with { Setups = [candidate with { Process = process }], Verification = null, Controller = null };
        var stock = StockVerification.Verify(trial);
        if (!stock.Verified) return Keep(stock.Findings.FirstOrDefault()?.Message ?? "Stock replay failed.");
        return trial with { Verification = stock, Schedule = Result(null) };

        // For a fixed completed set and last pass, all future choices and costs
        // are identical. Minimize tool transitions, then clearance travel. Equal
        // costs prefer keeping the current tool, then canonical index.
        Cost? Solve(ulong mask,int last)
        {
            if (mask == all) return new Cost(0,0,-1);
            if (memo.TryGetValue((mask,last),out var known)) return known;
            // If any passes remain, visiting their D distinct tools requires at
            // least D-1 changes after choosing the next tool. Try staying first.
            // Prune only a strict loss so all equal-cost routes compete on travel.
            ulong remainingTools = 0;
            for (int i = 1; i < passes.Length; i++)
                if ((mask & (1UL << i)) == 0) remainingTools |= toolBits[i];
            int lowerBound = System.Numerics.BitOperations.PopCount(remainingTools)-1;
            Cost? best = null;
            for (int change = 0; change <= 1; change++)
            {
                if (best is { } incumbent && lowerBound + change > incumbent.Changes) break;
                for (int i = 1; i < passes.Length; i++)
                {
                    ulong bit = 1UL << i;
                    if ((mask & bit) != 0 || (mask & required[i]) != required[i]) continue;
                    if ((toolBits[last] == toolBits[i] ? 0 : 1) != change) continue;
                    if (Solve(mask | bit,i) is not { } tail) return null;
                    int changes = tail.Changes + change;
                    double travel = tail.Distance + stages[last].Links[^1].End.Distance(stages[i].Links[0].Start);
                    if (best is not { } b || changes < b.Changes ||
                        changes == b.Changes && travel < b.Distance-1e-9)
                        best = new(changes,travel,i);
                }
            }
            if (memo.Count >= StateLimit || best == null) return null;
            memo.Add((mask,last),best.Value);
            return best;
        }
    }
}
