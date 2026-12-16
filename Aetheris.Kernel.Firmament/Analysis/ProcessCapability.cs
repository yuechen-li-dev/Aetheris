namespace Aetheris.Kernel.Firmament.Analysis;

public sealed record ProcessReading(double? Value, string Stream);
public sealed record CapabilityPolicy(double MinimumIndex, int MinimumCount, bool RequireLower95);
public sealed record CapabilityStudy(ProcessReading[] Readings, int Size, double? Lower, double? Upper,
    double? Target, bool CorrectBias, CapabilityPolicy Policy, bool Ordered, bool Independent,
    bool DistributionReviewed, string? Sampling, string? MeasurementReview, string? Reviewer, double? Resolution);
public sealed record CapabilityIndices(double Sigma, double? Potential, double? Lower, double? Upper,
    double? Critical, double? Lower95, double? BelowPpm, double? AbovePpm);
public sealed record ProcessChart(string Name, int Start, double[] Points, double Center, double Lcl, double Ucl,
    int[] Outside, int[] Runs, int[] Trends);
public sealed record CapabilityResult(int Count, double Mean, int Below, int Above, double? Cpm, double? AdjustedAd,
    double? LagOne, CapabilityIndices Within, CapabilityIndices Overall, ProcessChart Location,
    ProcessChart Spread, string[] Holds, string Decision);

/// <summary>Retrospective normal capability, one continuous ordered stream with equal subgroups.
/// Limits are estimated from this run. No automatic exclusions or production release.</summary>
public static class ProcessCapability
{
    public static CapabilityResult Analyze(CapabilityStudy study)
    {
        var size = study.Size;
        var policy = study.Policy;
        if (study.Readings is not { Length: >= 2 and <= 5000 } input ||
            size is < 1 or > 100 || input.Length % size != 0 || input.Length / size < 2)
            throw new ArgumentException("Supply 2–5000 readings in at least two complete subgroups of size 1–100.");
        if (policy == null || !double.IsFinite(policy.MinimumIndex) || policy.MinimumIndex <= 0 ||
            policy.MinimumCount is < 2 or > 5000)
            throw new ArgumentException("Specify a positive index threshold and a sample minimum of 2–5000.");
        var lo = study.Lower;
        var hi = study.Upper;
        static bool Valid(double x) => double.IsFinite(x) && Math.Abs(x) <= 1e9;
        if ((lo == null && hi == null) || lo >= hi || new[] { lo, hi, study.Target, study.Resolution }.Any(x => x.HasValue && !Valid(x.Value))
            || study.Target < lo || study.Target > hi || study.Resolution <= 0)
            throw new ArgumentException("Check specification order, target and positive resolution. Supply at least one finite limit.");
        if (input.Any(r => r == null || r.Value is not double v || !Valid(v) || string.IsNullOrWhiteSpace(r.Stream)))
            throw new ArgumentException("Each row needs a finite reading and process stream.");
        var n = input.Length;
        var x = input.Select(r => r.Value!.Value).ToArray();
        var origin = x[0];
        var offsets = x.Select(v => v - origin).ToArray();
        var avg = offsets.Average();
        var mean = origin + avg;
        var ss = offsets.Sum(v => Sq(v - avg));
        var overall = Math.Sqrt(ss / (n - 1));
        var singles = size == 1;
        var df = n - n/size;
        // Differences at the rounding scale of the original measurements are ties.
        // In particular identical spreads can differ by ulps at a large nominal.
        var noise = 8 * Math.ScaleB(x.Max(v => Math.Abs(v)), -52);
        double within;
        ProcessChart location, spread;
        if (singles)
        {
            var ranges = x.Skip(1).Select((v,i) => Math.Abs(v - x[i])).ToArray();
            var mr = ranges.Average();
            within = mr / 1.128;
            location = Chart("Individuals", x, mean, 3*within, noise);
            spread = Chart("Moving range", ranges, mr, 2.267*mr, noise, spread: true, start: 2);
        }
        else
        {
            var groups = offsets.Chunk(size).ToArray();
            var means = groups.Select(g => g.Average()).ToArray();
            var squares = groups.Select((g,i) => g.Sum(v => Sq(v - means[i]))).ToArray();
            within = Math.Sqrt(squares.Sum()/df) / (study.CorrectBias ? C4(df+1) : 1);
            // Xbar-S uses the standard S-bar control chart, independent of capability estimator.
            var sd = squares.Select(v => Math.Sqrt(v/(size-1))).ToArray();
            var sbar = sd.Average();
            var c4 = C4(size);
            var chartSigma = sbar/c4;
            location = Chart("Subgroup mean", means.Select(v => origin + v).ToArray(), mean, 3*chartSigma/Math.Sqrt(size), noise);
            spread = Chart("Subgroup SD", sd, sbar, 3*chartSigma*Math.Sqrt(1-c4*c4), noise, spread: true);
        }
        CapabilityIndices Indices(double sigma, int degrees)
        {
            if (sigma == 0) return new(0,null,null,null,null,null,null,null);
            var lower = (mean-lo)/(3*sigma);
            var upper = (hi-mean)/(3*sigma);
            var critical = Math.Min(lower ?? double.PositiveInfinity, upper ?? double.PositiveInfinity);
            // Large sample one-sided normal approximation. No independent variance df for overlapping MR.
            double? bound = n >= 25 && degrees >= 25
                ? critical - 1.6448536269514722*Math.Sqrt(1d/(9*n)+Sq(critical)/(2*degrees)) : null;
            return new(sigma, (hi-lo)/(6*sigma), lower, upper, critical, bound,
                lower.HasValue ? 1e6*Tail(3*lower.Value) : null, upper.HasValue ? 1e6*Tail(3*upper.Value) : null);
        }
        var shortTerm = Indices(within, df);
        var longTerm = Indices(overall, n-1);
        var below = x.Count(v => v < lo);
        var above = x.Count(v => v > hi);
        double? cpm = null;
        if (study.Target is double t && lo.HasValue && hi.HasValue && ss > 0)
            cpm = Math.Min(t-lo.Value,hi.Value-t)/(3*Math.Sqrt(ss/n+Sq(mean-t)));
        double? ad = overall > 0 && n >= 8 ? AndersonDarling(offsets,avg,overall) : null;
        double? lag = ss > 0 ? offsets.Skip(1).Select((v,i) => (v-avg)*(offsets[i]-avg)).Sum()/ss : null;
        var holds = new List<string>();
        if (input.Select(r => r.Stream.Trim()).Distinct(StringComparer.Ordinal).Skip(1).Any())
            holds.Add("Mixed process streams. Separate machines, cavities or setups and analyze each continuous run.");
        if (n < Math.Max(25,policy.MinimumCount) || location.Points.Length < 20)
            holds.Add($"Collect at least {Math.Max(25,policy.MinimumCount)} readings and 20 chart points.");
        if (!study.Ordered || string.IsNullOrWhiteSpace(study.Sampling))
            holds.Add("Confirm time order and document sampling and subgroup rationale.");
        if (!study.Independent || Math.Abs(lag ?? 0) > 1.96/Math.Sqrt(n))
            holds.Add("Review independence and lag-one correlation before using the sample size.");
        if (within == 0 || overall == 0) holds.Add("Zero variation. Check gage resolution and subgroup design.");
        if (new[] { location, spread }.Any(c => c.Outside.Length + c.Runs.Length + c.Trends.Length > 0))
            holds.Add("Control chart signal. Investigate the marked samples and collect a stable run.");
        if (ad > .752) holds.Add("Normality screen failed. Review the distribution and use a suitable model.");
        if (!study.DistributionReviewed || ad == null) holds.Add("Review the distribution and confirm the normal model applies.");
        if (study.Resolution == null || study.Resolution > 0.6*within || study.Resolution > (hi-lo)/10 || x.Distinct().Count() < 5)
            holds.Add("Check resolution. Require five distinct readings and a gage increment ≤ 10% of both 6σ within and available tolerance width.");
        if (string.IsNullOrWhiteSpace(study.MeasurementReview) || string.IsNullOrWhiteSpace(study.Reviewer))
            holds.Add("Identify the reviewer and document applicable gage and method evidence.");
        if (policy.RequireLower95 && (shortTerm.Lower95 == null || longTerm.Lower95 == null))
            holds.Add("95% lower bounds require grouped data with at least 25 within degrees of freedom.");
        bool Meets(CapabilityIndices v) => (policy.RequireLower95 ? v.Lower95 : v.Critical) >= policy.MinimumIndex;
        var decision = holds.Count > 0 ? "Hold" : below+above > 0 || !Meets(shortTerm) || !Meets(longTerm)
            ? "Does not meet policy" : "Meets policy";
        return new(n,mean,below,above,cpm,ad,lag,shortTerm,longTerm,location,spread,holds.ToArray(),decision);
    }

    private static ProcessChart Chart(string name, double[] points, double center, double half, double noise, bool spread = false, int start = 1)
    {
        double low = center-half, high = center+half;
        if (spread) low = Math.Max(0,low);
        int Sign(double d) => Math.Abs(d) <= noise ? 0 : Math.Sign(d);
        var outside = new List<int>();
        var runs = new List<int>();
        var trends = new List<int>();
        int side = 0, direction = 0;
        static int Extend(int length,int sign) => Math.Sign(length) == sign ? length+sign : sign;
        for (int i=0; i<points.Length; i++)
        {
            if (points[i] < low-noise || points[i] > high+noise) outside.Add(i+start);
            side = Extend(side,Sign(points[i]-center));
            if (Math.Abs(side) >= 9) runs.Add(i+start);
            if (i == 0) continue;
            direction = Extend(direction,Sign(points[i]-points[i-1]));
            if (Math.Abs(direction) >= 5) trends.Add(i+start);
        }
        return new(name,start,points,center,low,high,outside.ToArray(),runs.ToArray(),trends.ToArray());
    }

    private static double Sq(double v) => v*v;

    private static double C4(int n)
    {
        double c = n%2 == 0 ? Math.Sqrt(2/Math.PI) : Math.Sqrt(Math.PI)/2;
        for (int i = n%2 == 0 ? 2 : 3; i < n; i+=2) c *= i/Math.Sqrt(i*i-1);
        return c;
    }

    // Upper normal tail. Taylor expansion near zero, Laplace continued fraction away from zero.
    private static double Tail(double z)
    {
        if (z < 0) return 1-Tail(-z);
        double density = Math.Exp(-z*z/2)/Math.Sqrt(2*Math.PI);
        if (z >= 2)
        {
            double f = 0;
            for (int i=120;i>0;i--) f=i/(z+f);
            return density/(z+f);
        }
        double term=z, sum=z;
        for (int k=1;k<=32;k++) sum += term *= z*z/(2*k+1);
        return .5-density*sum;
    }

    private static double AndersonDarling(double[] values,double mean,double sigma)
    {
        var sorted = values.Order().ToArray();
        var n = sorted.Length;
        double sum = 0;
        for (int i=0;i<n;i++)
        {
            double log = Math.Log(Math.Max(double.Epsilon,Tail((mean-sorted[i])/sigma))) +
                         Math.Log(Math.Max(double.Epsilon,Tail((sorted[n-1-i]-mean)/sigma)));
            sum += (2*i+1)*log;
        }
        return (-n - sum/n)*(1 + .75/n + 2.25/(n*n));
    }
}
