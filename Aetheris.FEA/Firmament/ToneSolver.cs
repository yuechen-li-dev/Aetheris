using System.Globalization;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.FEA.Firmament;

/// <summary><paramref name="Values"/> are in mm, or degrees or plain numbers, as the Template declares them.</summary>
public sealed record ToneSolution(string Part, string Source, IReadOnlyDictionary<string, double> Values, LinearElasticAnalysisIr? Analysis, VibrationResult? Result, int Solves, string? Problem);

/// <summary>
/// Finds the Template values that give a part its required tones, one value for each <c>==</c>. It writes them into the source:
/// the numbers are stated there afterwards, and nothing is solved when the part is built. Tones follow powers of the
/// dimensions closely, so Newton's method in logarithms needs few steps, and the slopes of one bar serve the next.
/// </summary>
public sealed class ToneSolver(IReadOnlyList<string> names, string path, int budget = 60_000)
{
    /// <summary>Lengths are written to a hundredth of a millimetre.</summary>
    private const int Digits = 2, MaximumSteps = 12, CoarseCells = 250;
    /// <summary>Close enough to check on a fine grid: under one cent.</summary>
    private const double Close = 5e-4;
    private double[,]? slopes;

    public ToneSolution Solve(string source, PartFamilyMember part)
    {
        var solves = 0;
        ToneSolution Fail(string problem) => new(part.Name, source, new Dictionary<string, double>(), null, null, solves, problem);
        var start = names.Select(name => part.Values.FirstOrDefault(v => v.Name == name)).ToArray();
        if (Array.FindIndex(start, v => v?.Number is not > 0) is >= 0 and var unknown) return Fail($"'{names[unknown]}' is not a positive number that the Template takes.");
        var units = start.Select(v => v!.Type switch { "Length" => "mm", "Angle" => "deg", _ => "" }).ToArray();
        string Write(double[] x) => PartFamily.With(source, part.Name, names.Select((name, i) => (name, i)).ToDictionary(p => p.name, p => double.Round(x[p.i], Digits).ToString(CultureInfo.InvariantCulture) + units[p.i]));

        LinearElasticAnalysisIr? Build(double[] x, out string? problem)
        {
            problem = null;
            var compiled = FirmamentAnalysisCompiler.Compile(PartFamily.Read(Write(x)).Single(m => m.Name == part.Name).Source, path, Path.GetDirectoryName(path));
            if (compiled.Analysis is { Vibration: not null } analysis && compiled.IsSuccess) return analysis;
            problem = compiled.Diagnostics.FirstOrDefault(d => d.Severity == AnalysisDiagnosticSeverity.Error)?.Message ?? "It is not a Vibration.";
            return null;
        }
        static ToneRequirement[] Equations(LinearElasticAnalysisIr analysis) => [.. analysis.Vibration!.Requirements.Where(r => r.Comparison == ToneComparison.Within)];
        static double[] Miss(LinearElasticAnalysisIr analysis, IReadOnlyList<double> hertz) => [.. Equations(analysis).Select(r => double.Log(VibrationStudy.Measured(r, hertz) / r.Target))];

        // The search walks on one coarse grid with a fixed number of cells, where neighbouring sizes compare well and a step is
        // quick. What that grid gets wrong is measured against a full study where the search ends, and aimed off by.
        (int X, int Y, int Z)? counts = null;
        double[]? Coarse(double[] x, out string? problem)
        {
            if (Build(x, out problem) is not { } analysis) return null;
            solves++;
            var region = analysis.Body.ContinuumRegion;
            if (counts is null) { var first = AdaptiveRefinement.StartingLattice(region, CoarseCells); counts = (first.CountX, first.CountY, first.CountZ); }
            var said = new List<AnalysisDiagnostic>();
            if (VibrationStudy.Sample(analysis, new(region.Bounds, counts.Value.X, counts.Value.Y, counts.Value.Z), said) is { } solve) return Miss(analysis, solve.Hertz);
            problem = said.FirstOrDefault(d => d.Severity == AnalysisDiagnosticSeverity.Error)?.Message;
            return null;
        }

        var x = start.Select(v => v!.Number!.Value).ToArray();
        if (Build(x, out var why) is not { } original) return Fail(why!);
        if (Equations(original).Length != names.Count)
            return Fail($"{names.Count} value{(names.Count == 1 ? "" : "s")} can be solved from {names.Count} 'Tone … ==', and the Analysis has {Equations(original).Length}.");
        if (Coarse(x, out why) is not { } now) return Fail(why!);
        slopes ??= Slopes(x, now, v => Coarse(v, out _));
        if (slopes is null) return Fail("The part does not build beside its starting size.");
        var aim = new double[names.Count];
        LinearElasticAnalysisIr analysis = original; VibrationResult? result = null;
        for (var round = 0; round < 4; round++)
        {
            for (var step = 0; step < MaximumSteps; step++)
            {
                var miss = now.Zip(aim, (n, a) => n - a).ToArray();
                if (miss.Max(double.Abs) < Close) break;
                if (Linear(slopes, miss) is not { } move) return Fail("These values change the required tones in the same way, or not at all. Solve for others.");
                // At most a third at once, and less while the part refuses to build.
                var scale = Math.Min(1, .33 / Math.Max(1e-12, move.Max(double.Abs)));
                double[]? next = null; var y = x;
                for (var half = 0; half < 5 && next is null; half++, scale /= 2) { y = [.. x.Select((v, i) => v * double.Exp(-scale * move[i]))]; next = Coarse(y, out why); }
                if (next is null) return Fail($"No step from {Write(x).Split('\n').First(l => l.Contains(part.Name)).Trim()} builds. {why}");
                // Broyden's update: the slopes learn from the step just taken.
                var dx = y.Zip(x, (a, b) => double.Log(double.Round(a, Digits) / double.Round(b, Digits))).ToArray(); var length = dx.Sum(v => v * v);
                if (length < 1e-12) break;
                // A step of a few hundredths of a millimetre says more about rounding.
                for (var i = 0; i < dx.Length && length > 1e-5; i++)
                {
                    var surprise = next[i] - now[i] - dx.Select((d, j) => slopes[i, j] * d).Sum();
                    for (var j = 0; j < dx.Length; j++) slopes[i, j] += surprise * dx[j] / length;
                }
                x = y; now = next;
            }
            if (Build(x, out why) is not { } built) return Fail(why!);
            analysis = built; result = VibrationStudy.Run(analysis, budget: budget);
            if (!result.Solved) return Fail(result.Diagnostics.FirstOrDefault()?.Message ?? "The study failed.");
            if (result.IsSuccess) break;
            var fine = Miss(analysis, [.. result.Tones.Select(t => t.Hertz)]);
            aim = [.. now.Zip(fine, (coarse, f) => coarse - f)];
        }
        return new(part.Name, Write(x), names.Zip(x).ToDictionary(p => p.First, p => double.Round(p.Second, Digits)), analysis, result, solves,
            result!.IsSuccess ? null : "The nearest it came: " + string.Join("; ", result.Checks.Where(c => c.Verdict != ToneVerdict.Met).Select(c => FormattableString.Invariant($"{c.Text}, is {c.Measured:0.###}"))));
    }

    private static double[,]? Slopes(double[] x, double[] at, Func<double[], double[]?> miss)
    {
        const double push = .02;
        var result = new double[x.Length, x.Length];
        for (var j = 0; j < x.Length; j++)
        {
            double[]? moved = null; var by = 0d;
            foreach (var way in new[] { push, -push })
            {
                by = way; moved = miss([.. x.Select((v, i) => i == j ? v * double.Exp(way) : v)]);
                if (moved is not null) break;
            }
            if (moved is null) return null;
            for (var i = 0; i < x.Length; i++) result[i, j] = (moved[i] - at[i]) / by;
        }
        return result;
    }

    /// <summary>Gaussian elimination with row exchange; null when the system says the same thing twice.</summary>
    private static double[]? Linear(double[,] matrix, double[] right)
    {
        var n = right.Length; var a = (double[,])matrix.Clone(); var b = (double[])right.Clone();
        for (var c = 0; c < n; c++)
        {
            var pivot = Enumerable.Range(c, n - c).MaxBy(r => double.Abs(a[r, c]));
            if (double.Abs(a[pivot, c]) < 1e-4) return null;
            for (var j = 0; j < n; j++) (a[c, j], a[pivot, j]) = (a[pivot, j], a[c, j]);
            (b[c], b[pivot]) = (b[pivot], b[c]);
            for (var r = c + 1; r < n; r++) { var f = a[r, c] / a[c, c]; for (var j = c; j < n; j++) a[r, j] -= f * a[c, j]; b[r] -= f * b[c]; }
        }
        for (var r = n - 1; r >= 0; r--) { for (var j = r + 1; j < n; j++) b[r] -= a[r, j] * b[j]; b[r] /= a[r, r]; }
        return b;
    }
}
