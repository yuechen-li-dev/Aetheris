using Aetheris.Kernel.Core.Judgment;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record AirSpan(double From, double To);
public sealed record EngagementLevel(double Z, double FeedLength, double RemovedVolume, AirSpan[] Air,
    double[] VolumeByFeedDistance)
{
    public double AirLength => Air.Sum(a => a.To - a.From);
}

public sealed record RoughMetrics(double TravelLength, double FeedLength, double AirLength, double RemovedVolume);
public sealed record RoughEngagement(string Strategy, double Pitch, double BinLength, RoughMetrics Baseline,
    RoughMetrics Selected, EngagementLevel[] Levels, string? Rejection);

internal static class EngagementPlanner
{
    private const double BinLength = 1;
    private sealed record Replay(MillStage Stage, SweptStock Field, EngagementLevel[] Levels)
    {
        internal RoughMetrics Metrics { get; } = new(Stage.TravelLength, Levels.Sum(l => l.FeedLength),
            Levels.Sum(l => l.AirLength), Levels.Sum(l => l.RemovedVolume));
    }

    internal static MillStage Select(MillStock stock, MillArea area, MillStage original, Func<MillStage> alternative)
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
                options.Add("ShortReturns", Simulate(trimmed, field));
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
        var winner = options[strategy];
        stock.RoughStock = winner.Field;
        return winner.Stage with { Engagement = new(strategy, field.Pitch, BinLength,
            baseline.Metrics, winner.Metrics, winner.Levels, rejection) };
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
