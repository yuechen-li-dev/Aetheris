using Aetheris.Kernel.Core.Judgment;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record AirSpan(double From, double To);
public sealed record EngagementLevel(double Z, double FeedLength, double RemovedVolume, AirSpan[] Air,
    double[] VolumeByFeedDistance)
{
    public double AirLength => Air.Sum(a => a.To - a.From);
}

public sealed record RoughMetrics(double TravelLength, double FeedLength, double AirLength, double RemovedVolume);
public sealed record ClearingTrial(string Strategy, int PeakDegrees, int P95Degrees, RoughMetrics Metrics, int Reductions);
public sealed record RoughEngagement(string Strategy, double Pitch, double BinLength, RoughMetrics Baseline,
    RoughMetrics Selected, EngagementLevel[] Levels, string? Rejection)
{
    public int? FirstDepthPeakDegrees { get; init; }
    public double? ContactPitch { get; init; }
    public ClearingTrial[]? ClearingTrials { get; init; }
}

internal static class EngagementPlanner
{
    private const double BinLength = 1;
    private sealed record Replay(MillStage Stage, SweptStock Field, EngagementLevel[] Levels)
    {
        internal RoughMetrics Metrics { get; } = new(Stage.TravelLength, Levels.Sum(l => l.FeedLength),
            Levels.Sum(l => l.AirLength), Levels.Sum(l => l.RemovedVolume));
    }

    internal static MillStage Select(MillStock stock, MillArea area, MillStage original, Func<MillStage> alternative,
        string? experiment, Func<ContactProbe?,HubReserve,(MillStage Stage,int Reductions)> spiral, bool measureContact)
    {
        var field = stock.Initial(original.Check.GridPitch);
        var baseline = Simulate(original, field.Fork());
        var options = new Dictionary<string,Replay> { ["Raster"] = baseline };
        string? rejection = null;
        try
        {
            var trial = Simulate(alternative(), field.Fork());
            options.Add("ContourReserve", trial);
            if (area.Island && TrimReturns(area, trial) is { } trimmed)
                options.Add("ShortReturns", Simulate(trimmed, experiment == null ? field : field.Fork()));
        }
        catch (InvalidDataException e) { rejection = e.Message; }

        // Never spend more travel to improve a sampled air percentage.
        var candidates = new List<JudgmentCandidate<RoughMetrics>>();
        foreach (var (name, replay) in options)
        {
            var m = replay.Metrics;
            string? reason = null;
            if (name != "Raster")
            {
                var b = baseline.Metrics;
                if (!baseline.Field.Matches(replay.Field)) reason = "Different residual stock.";
                else if (m.TravelLength >= b.TravelLength || m.FeedLength >= b.FeedLength || m.AirLength >= b.AirLength)
                    reason = "No simultaneous reduction in air feed, total feed and travel.";
                if (reason != null) rejection ??= $"{name}: {reason}";
            }
            candidates.Add(new(name, _ => reason == null,
                b => (b.AirLength - m.AirLength) / b.FeedLength,
                _ => reason!));
        }
        var decision = new JudgmentEngine<RoughMetrics>().Evaluate(baseline.Metrics, candidates);
        var strategy = decision.Selection!.Value.Candidate.Name;
        ClearingTrial[]? trials = null;
        double? contactPitch = null;
        int? peakDegrees = null;
        if (experiment != null || measureContact)
        {
            double z = original.Depths[0], radius = original.Diameter/2;
            // A fixed stock pitch loses angular resolution on small cutters.
            // Aim for 30 cells per radius, at most twice the stock resolution.
            // Coverage, residual heights and air bins stay on the original grid.
            double pitch = Math.Clamp(radius/30,field.Pitch/2,field.Pitch);
            // Short returns may have consumed field. Probe a fresh start for the standard path.
            var contact = experiment == null || pitch < field.Pitch ? stock.Initial(pitch) : field;
            contactPitch = pitch;
            ContactProbe Probe() => new(contact.Fork(),radius,z);
            if (experiment == null)
            {
                // Exceeding the sampling budget leaves the assertion unknown. Never change the selected path.
                try { peakDegrees = Measure(strategy, options[strategy], 0).PeakDegrees; }
                catch (InvalidDataException e) { rejection = e.Message; }
            }
            else
            {
                var uniform = spiral(null,HubReserve.None);
                var adaptive = spiral(Probe(),HubReserve.None);
                options.Add("Contour",Simulate(uniform.Stage,field.Fork()));
                options.Add("Adaptive",Simulate(adaptive.Stage,field.Fork()));
                var comparison = new[] { "Raster",strategy,"Contour" }.Distinct()
                    .Select(name => Measure(name,options[name],0)).ToList();
                var selected = Measure("Adaptive",options["Adaptive"],adaptive.Reductions);
                // A large reserve can cost an extra lap with a small cutter.
                // Try one narrower band only if the first did not earn its travel.
                foreach (var reserve in new[] { HubReserve.Tapered, HubReserve.HalfTaper })
                {
                    try
                    {
                        var tapered = spiral(Probe(),reserve);
                        var replay = Simulate(tapered.Stage,field.Fork());
                        var trial = Measure(reserve.ToString(),replay,tapered.Reductions);
                        var choice = new JudgmentEngine<ClearingTrial>().Evaluate(selected,[
                            new("Direct",_ => true,_ => 0),
                            new(trial.Strategy, prior => trial.PeakDegrees <= prior.PeakDegrees &&
                                trial.Metrics.TravelLength < prior.Metrics.TravelLength &&
                                trial.Metrics.FeedLength < prior.Metrics.FeedLength &&
                                trial.Metrics.AirLength < prior.Metrics.AirLength &&
                                baseline.Field.Matches(replay.Field),
                                prior => prior.Metrics.AirLength - trial.Metrics.AirLength)
                        ]);
                        if (choice.Selection!.Value.Candidate.Name == trial.Strategy)
                        {
                            options["Adaptive"] = replay;
                            comparison.Add(selected with { Strategy = "Direct" });
                            selected = trial with { Strategy = "Adaptive" };
                            break;
                        }
                        comparison.Add(trial);
                    }
                    catch (InvalidDataException error)
                    {
                        rejection = $"{reserve} clearing unavailable. {error.Message}";
                    }
                }
                comparison.Add(selected);
                trials = comparison.ToArray();
                if (!baseline.Field.Matches(options[experiment].Field))
                    throw new InvalidDataException("Clearing changed residual stock. Restore the original roughing plan.");
                strategy = experiment;
                peakDegrees = trials.Single(t => t.Strategy == strategy).PeakDegrees;
            }

            ClearingTrial Measure(string name, Replay replay, int reductions)
            {
                var probe = Probe();
                var stage = replay.Stage;
                int peak = 0;
                for (int i = 0; i < stage.Chains.Length; i++)
                {
                    var links = stage.Links.Where(m => m.Level == 0 && m.BeforeChain == i && m.Kind is "SideFeed" or "StayDown")
                        .Select(m => new MillMove(m.Start,m.End));
                    peak = Math.Max(peak,probe.Peak(links.Concat(stage.Chains[i]),true));
                }
                return new ClearingTrial(name,peak,probe.P95,replay.Metrics,reductions);
            }
        }
        var winner = options[strategy];
        stock.RoughStock = winner.Field;
        return winner.Stage with { Engagement = new(strategy, field.Pitch, BinLength,
            baseline.Metrics, winner.Metrics, winner.Levels, rejection) { ClearingTrials = trials, FirstDepthPeakDegrees = peakDegrees, ContactPitch = contactPitch } };
    }

    // A shortened reversal changes only the inside of a chain. Both ends,
    // all approaches and the mandatory compensated wall remain unchanged.
    private static MillStage? TrimReturns(MillArea area, Replay replay)
    {
        var stage = replay.Stage;
        var chains = stage.Chains.Select(c => c.ToArray()).ToList();
        double at = 0;
        bool changed = false;
        var leads = stage.Links.Where(m => m.Level == 0 && m.Kind is "SideFeed" or "StayDown").ToLookup(m => m.BeforeChain);
        for (int i = 0; i < chains.Count - 1; i++)
        {
            at += leads[i].Sum(m => m.Length);
            var chain = chains[i];
            for (int j = 0; j < chain.Length; j++)
            {
                var turn = stage.Chains[i][j];
                at += turn.Length;
                if (j == 0 || j+1 >= chain.Length || turn.Center != null || turn.Start.X != turn.End.X) continue;
                var a = chain[j-1];
                var b = chain[j+1];
                if (a.Center != null || b.Center != null || a.Start.Y != a.End.Y || b.Start.Y != b.End.Y ||
                    (a.End.X-a.Start.X)*(b.End.X-b.Start.X) >= 0) continue;
                double trim = Math.Min(a.Length,b.Length);
                foreach (var level in replay.Levels)
                {
                    var empty = level.Air.FirstOrDefault(s => s.From <= at-turn.Length && s.To >= at);
                    if (empty == null) { trim = 0; break; }
                    trim = Math.Min(trim, Math.Min(at-turn.Length-empty.From, empty.To-at));
                }
                trim -= BinLength; // keep one bin of margin on both legs
                if (trim <= 0) continue;
                double x = turn.Start.X + Math.CopySign(trim,a.Start.X-a.End.X);
                var start = turn.Start with { X = x };
                var end = turn.End with { X = x };
                chain[j-1] = a with { End = start };
                chain[j] = new(start,end);
                chain[j+1] = b with { Start = end };
                changed = true;
            }
        }
        if (!changed) return null;
        var check = MillSweep.Check(area,chains,stage.Diameter/2,stage.WallAllowance,true,null,0,null);
        return stage with { Chains = chains.ToArray(), Check = check };
    }

    internal static void SweepFloor(MillStock stock, MillStage stage) =>
        Simulate(stage, stock.RoughStock ?? throw new InvalidDataException("Rough the region before clearing its floor."));

    private static Replay Simulate(MillStage stage, SweptStock field)
    {
        var levels = new List<EngagementLevel>();
        var radius = stage.Diameter / 2;
        var links = stage.Links.ToLookup(m => (m.Level, m.BeforeChain));
        if (stage.TravelLength / BinLength > 2_000_000 ||
            (long)stage.Depths.Length * stage.Chains.Sum(c => c.Length) > 100_000)
            throw new InvalidDataException("Roughing exceeds the sweep review budget. Increase the increments or use a larger cutter.");
        for (int level = 0; level < stage.Depths.Length; level++)
        {
            var z = stage.Depths[level];
            var samples = new List<(double End, double Volume)>();
            double feed = 0;
            for (int i = 0; i < stage.Chains.Length; i++)
            {
                foreach (var link in links[(level,i)])
                {
                    if (link.Kind is "Outside" or "Approach" or "OpenCore" or "Retract" or "Traverse") continue;
                    if (link.Kind != "Ramp") Cut(new(link.Start, link.End), z, z);
                    else
                    {
                        // A column can keep losing height throughout a sloped stroke.
                        // Split by distance, then compute the exact lowest contact in each bin.
                        int n = (int)Math.Ceiling(link.Length / BinLength);
                        var p = link.Start;
                        double h = link.StartZ;
                        for (int k = 1; k <= n; k++)
                        {
                            double t = (double)k/n;
                            var q = new MillPoint(double.Lerp(link.Start.X, link.End.X, t), double.Lerp(link.Start.Y, link.End.Y, t));
                            double next = double.Lerp(link.StartZ, link.EndZ, t);
                            Cut(new(p,q), h, next);
                            (p,h) = (q,next);
                        }
                    }
                }
                foreach (var stroke in stage.Chains[i]) Cut(stroke,z,z);
            }

            var air = new List<AirSpan>();
            double from = 0, volume = 0;
            var chart = new double[128];
            foreach (var (end, removed) in samples)
            {
                if (removed <= 1e-10)
                {
                    if (air.Count > 0 && air[^1].To == from) air[^1] = new(air[^1].From, end);
                    else air.Add(new(from,end));
                }
                // Resample by length for the small browser graph. Preserve the volume integral.
                for (int k = Math.Min(chart.Length-1,(int)(from*chart.Length/feed)); k < chart.Length; k++)
                {
                    double start = k*feed/chart.Length;
                    if (start >= end) break;
                    var overlap = Math.Min(end,(k+1)*feed/chart.Length) - Math.Max(from,start);
                    chart[k] += removed * Math.Max(0,overlap)/(end-from);
                }
                volume += removed;
                from = end;
            }
            levels.Add(new(z,feed,volume,air.ToArray(),chart));

            void Cut(MillMove move, double start, double end)
            {
                var stroke = new CutterStroke(move,start,end,radius);
                if (stroke.Length <= 1e-10) return;
                var bins = new double[start == end ? (int)Math.Ceiling(stroke.Length/BinLength) : 1];
                field.Subtract(stroke,bins);
                for (int j = 0; j < bins.Length; j++)
                    samples.Add((feed + stroke.Length * (j+1) / bins.Length, bins[j]));
                feed += stroke.Length;
            }
        }
        return new(stage,field,levels.ToArray());
    }
}
