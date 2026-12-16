namespace Aetheris.Kernel.Firmament.Analysis;

public sealed record GageReading(string Part, string Operator, int Trial, double? Value);
public sealed record CrossedStudy(string[] Parts, string[] Operators, int Trials, double Tolerance,
    GageReading[] Readings, bool KeepInteraction = false);
public sealed record GageAnovaRow(string Source, int Df, double Ss, double? Ms, double? F = null, double? P = null);
public sealed record GageComponent(string Source, double RawVariance, double Variance, double? Contribution,
    double Sd, double StudyVariation, double? PercentStudy, double PercentTolerance);
public sealed record GageCell(string Part, string Operator, double Mean, double Range);
public sealed record CrossedResult(GageAnovaRow[] Full, GageAnovaRow[]? Reduced, GageComponent[] Components,
    double? Ndc, GageCell[] Cells, double MeanRange, double LowerRange, double UpperRange, string[] Warnings);

/// <summary>Balanced, fully crossed, two-way random effects ANOVA. Tolerance is the full specification width.
/// The default profile pools nonsignificant interaction at alpha .05. No suitability verdict is implied.</summary>
public static class CrossedGage
{
    public static CrossedResult Analyze(CrossedStudy study)
    {
        if (study.Parts is not { Length: >= 2 and <= 100 } parts || study.Operators is not { Length: >= 2 and <= 10 } operators ||
            study.Trials is < 2 or > 10 || study.Readings is null)
            throw new ArgumentException("Use 2–100 parts, 2–10 operators and 2–10 trials.");
        if (!double.IsFinite(study.Tolerance) || study.Tolerance is < 1e-12 or > 1e12)
            throw new ArgumentException("Provide a positive, finite specification width from 1e-12 to 1e12.");
        var a = parts.Length;
        var b = operators.Length;
        var r = study.Trials;
        var partIndex = Index(parts);
        var opIndex = Index(operators);
        var values = new double?[a,b,r];
        foreach (var x in study.Readings)
        {
            if (x == null || x.Part == null || !partIndex.TryGetValue(x.Part, out var i) ||
                x.Operator == null || !opIndex.TryGetValue(x.Operator, out var j) || x.Trial < 1 || x.Trial > r)
                throw new ArgumentException("Check the part, operator and trial against this study.");
            if (x.Value is not double v || !double.IsFinite(v) || Math.Abs(v) > 1e12)
                throw new ArgumentException("Provide a finite reading within ±1e12 for every trial.");
            if (values[i,j,x.Trial-1] != null) throw new ArgumentException($"Duplicate reading for {x.Part}, {x.Operator}, trial {x.Trial}.");
            values[i,j,x.Trial-1] = v;
        }

        // Work in deviations from a fixed observation, preserving small differences at a large nominal.
        var origin = values[0,0,0] ?? 0;
        var means = new double[a,b];
        var partMeans = new double[a];
        var opMeans = new double[b];
        var cells = new List<GageCell>();
        double error = 0;
        for (int j = 0; j < b; j++)
        for (int i = 0; i < a; i++)
        {
            var cell = new double[r];
            for (int k = 0; k < r; k++)
                cell[k] = (values[i,j,k] ?? throw new ArgumentException($"Missing {parts[i]}, {operators[j]}, trial {k+1}.")) - origin;
            var mean = cell[0] + cell.Average(x => x - cell[0]);
            means[i,j] = mean;
            partMeans[i] += mean;
            opMeans[j] += mean;
            error += cell.Sum(x => Square(x - mean));
            cells.Add(new(parts[i], operators[j], origin + mean, cell.Max() - cell.Min()));
        }
        var grand = partMeans.Sum() / (a*b);
        var ssPart = b*r*partMeans.Sum(x => Square(x/b - grand));
        var ssOp = a*r*opMeans.Sum(x => Square(x/a - grand));
        double interaction = 0;
        for (int j = 0; j < b; j++)
        for (int i = 0; i < a; i++)
            interaction += r*Square(means[i,j] - partMeans[i]/b - opMeans[j]/a + grand);

        var total = ssPart + ssOp + interaction + error;
        // Suppress round-off in exactly additive designs, including zero-error studies.
        if (interaction <= 1e-26 * total) interaction = 0;
        if (ssOp <= 1e-26 * total) ssOp = 0;
        if (ssPart <= 1e-26 * total) ssPart = 0;
        int dfInteraction = (a-1)*(b-1), dfError = a*b*(r-1);
        var msInteraction = interaction/dfInteraction;
        var msError = error/dfError;
        var cross = Test("Part × operator", interaction, dfInteraction, msError, dfError);
        GageAnovaRow[] Table(bool pool)
        {
            int df = pool ? dfError + dfInteraction : dfError;
            double ss = pool ? error + interaction : error;
            double denominator = pool ? ss/df : msInteraction;
            int dfDenominator = pool ? df : dfInteraction;
            var rows = new List<GageAnovaRow> {
                Test("Part", ssPart, a-1, denominator, dfDenominator),
                Test("Operator", ssOp, b-1, denominator, dfDenominator)
            };
            if (!pool) rows.Add(cross);
            rows.Add(new("Repeatability", df, ss, ss/df));
            rows.Add(new("Total", a*b*r-1, total, null));
            return rows.ToArray();
        }

        bool pooled = !study.KeepInteraction && cross.P >= 0.05;
        var repeat = pooled ? (error+interaction)/(dfError+dfInteraction) : msError;
        var denominator = pooled ? repeat : msInteraction;
        var op = (ssOp/(b-1)-denominator)/(a*r);
        var part = (ssPart/(a-1)-denominator)/(b*r);
        var joint = pooled ? 0 : (msInteraction-repeat)/r;
        var repro = Math.Max(0, op) + Math.Max(0, joint);
        var gage = repeat + repro;
        var variance = gage + Math.Max(0, part);
        var components = new List<GageComponent>();
        void Add(string name, double raw)
        {
            var v = Math.Max(0, raw);
            var sd = Math.Sqrt(v);
            components.Add(new(name, raw, v, variance > 0 ? 100*v/variance : null, sd, 6*sd,
                variance > 0 ? 100*Math.Sqrt(v/variance) : null, 600*sd/study.Tolerance));
        }
        Add("Total Gage R&R", gage);
        Add("Repeatability", repeat);
        Add("Reproducibility", repro);
        Add("Operator", op);
        if (!pooled) Add("Part × operator", joint);
        Add("Part-to-part", part);
        Add("Total variation", variance);
        double? ndc = gage > 0 ? Math.Max(1, Math.Floor(1.41*Math.Sqrt(Math.Max(0,part)/gage))) : null;
        // D3 and D4 for subgroup sizes 2..10, NIST e-Handbook 6.3.2.1.
        double[] d3 = [0,0,0,0,0,.076,.136,.184,.223];
        double[] d4 = [3.267,2.575,2.282,2.115,2.004,1.924,1.864,1.816,1.777];
        var meanRange = cells.Average(c => c.Range);
        double low = meanRange*d3[r-2], high = meanRange*d4[r-2];
        var warnings = new List<string>();
        if (a < 10) warnings.Add("Fewer than ten parts. Review representativeness and precision.");
        if (cross.P is null) warnings.Add("No within-cell variation. The interaction test is undefined. Check instrument resolution.");
        if (gage == 0) warnings.Add("No measurable gage variation. Distinct categories are undefined.");
        if (part <= 0) warnings.Add("No estimated part-to-part variation. Check the sampled range.");
        if (components.Any(c => c.RawVariance < 0)) warnings.Add("Negative component estimates were set to zero before combining variances.");
        foreach (var cell in cells.Where(c => c.Range < low || c.Range > high))
            warnings.Add($"Range outside control limits for {cell.Operator} on part {cell.Part}.");
        return new(Table(false), pooled ? Table(true) : null, components.ToArray(), ndc, cells.ToArray(),
            meanRange, low, high, warnings.ToArray());
    }

    private static double Square(double x) => x*x;
    private static Dictionary<string,int> Index(string[] labels)
    {
        var index = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        for (int i=0; i<labels.Length; i++)
            if (string.IsNullOrWhiteSpace(labels[i]) || labels[i] != labels[i].Trim() || !index.TryAdd(labels[i], i))
                throw new ArgumentException("Supply distinct, nonempty part and operator names.");
        return index;
    }

    private static GageAnovaRow Test(string name, double ss, int df, double denominator, int dfDenominator)
    {
        var ms = ss/df;
        if (denominator <= 0 || !double.IsFinite(ms/denominator)) return new(name, df, ss, ms);
        var f = ms/denominator;
        return new(name, df, ss, ms, f, Survival(f, df, dfDenominator));
    }

    // Upper F tail via the regularized incomplete beta. Evaluate the smaller tail directly.
    // Both half-degrees of freedom are integers or half-integers, so gamma needs only recurrence.
    internal static double Survival(double f, int numerator, int denominator)
    {
        if (f == 0) return 1;
        var x = denominator/(denominator + numerator*f);
        if (x is 0 or 1) return x;
        double a = denominator/2d, b = numerator/2d;
        var factor = Math.Exp(LogGamma(a+b)-LogGamma(a)-LogGamma(b)+a*Math.Log(x)+b*Math.Log(1-x));
        return Math.Clamp(x < (a+1)/(a+b+2) ? factor*Fraction(a,b,x)/a
            : 1-factor*Fraction(b,a,1-x)/b, 0, 1);
    }

    private static double LogGamma(double x)
    {
        double sum = 0;
        while (x > 1) sum += Math.Log(--x);
        return x == 1 ? sum : sum + Math.Log(Math.PI)/2;
    }

    // Modified Lentz recurrence, two beta continued-fraction coefficients per iteration.
    private static double Fraction(double a, double b, double x)
    {
        static double Safe(double v) => Math.Abs(v) < 1e-280 ? Math.CopySign(1e-280,v) : v;
        double c = 1, d = 1/Safe(1-(a+b)*x/(a+1)), h = d;
        double Step(double coefficient)
        {
            d = 1/Safe(1 + coefficient*d);
            c = Safe(1 + coefficient/c);
            return c*d;
        }
        for (int m=1; m<=512; m++)
        {
            var k = a+2*m;
            h *= Step(m*(b-m)*x/((k-1)*k));
            var delta = Step(-(a+m)*(a+b+m)*x/(k*(k+1)));
            h *= delta;
            if (Math.Abs(1-delta)<1e-14) return h;
        }
        throw new ArithmeticException("The F probability calculation did not converge.");
    }
}
