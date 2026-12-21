using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>Limits of an adaptive solid study.</summary>
public sealed record AdaptiveRefinementOptions(
    int MaximumLevel = 4,
    int MaximumCycles = 8,
    int DegreeOfFreedomBudget = 250_000,
    double PeakTolerance = .02,
    double EnergyTolerance = .005);

/// <summary>One leaf's refine-or-keep decision.</summary>
public sealed record RefinementDecision(Aetheris.Continuum.Lattice.CellIndex Leaf, int Level, string Choice, double Score,
    double IndicatorShare, double StressShare, IReadOnlyList<string> Rejections);

/// <summary>One solve of an adaptive study and the refinement chosen after it.</summary>
public sealed record AdaptiveCycle(int Cycle, int DegreesOfFreedom, int Leaves, int DeepestLevel, double PeakVonMisesPascal,
    Point3D? PeakPosition, double StrainEnergyJoule, double MaximumDisplacementMeters, double RelativeErrorEstimate,
    int Refined, int KeptBelowThreshold, int KeptAtMaximumLevel, int KeptOverBudget, IReadOnlyList<RefinementDecision> TopDecisions)
{
    /// <summary>Leaves touching the peak recovered stress, and how many of them this cycle refined.</summary>
    public int PeakLeaves { get; init; }
    public int PeakLeavesRefined { get; init; }
}

/// <summary>An adaptive solid study: the cycles, why it stopped, and the final solve.</summary>
public sealed record AdaptiveStudy(IReadOnlyList<AdaptiveCycle> Cycles, string Status, string StopReason,
    double? LastPeakChange, double? LastEnergyChange, IReadOnlyList<RefinementBox> Refinement, LinearElasticAnalysisResult Final);

/// <summary>
/// Refines the solid lattice where the solution is least resolved, then solves again. After each solve every
/// occupied leaf is judged: <c>Refine</c> scores its share of the largest Zienkiewicz–Zhu indicator and, squared, its
/// share of the peak recovered stress, so stress concentrations are favoured over smooth regions with large but
/// accurate gradients; <c>Keep</c> scores a fixed threshold. The argmax wins. Refinement is inadmissible at the maximum
/// level or past the degree-of-freedom budget, which leaves are offered in descending refine score. The study
/// converges when the peak recovered stress and the strain energy both change less than their tolerances in a cycle.
/// A peak that keeps rising while the energy settles marks a singularity, such as a sharp re-entrant corner.
/// </summary>
public static class AdaptiveRefinement
{
    internal const double KeepThreshold = .5;
    internal const double IndicatorWeight = .6;
    internal const double StressWeight = .4;
    internal const double LevelCost = .05;
    /// <summary>New nodes when one leaf splits into eight, before sharing with neighbours.</summary>
    internal const int DegreesOfFreedomPerSplit = 3 * 19;

    private sealed record LeafContext(LeafErrorEvidence Leaf, double IndicatorShare, double StressShare, bool HoldsPeak, int MaximumLevel, int RemainingBudget);

    private static string Blocked(LeafContext c) => c.Leaf.Level >= c.MaximumLevel ? "The leaf is at the maximum refinement level." : "The degree-of-freedom budget is spent.";

    private static readonly IReadOnlyList<JudgmentCandidate<LeafContext>> Candidates =
    [
        // A leaf touching the peak recovered stress is refined first: the peak is the quantity being resolved.
        new("RefinePeak",
            c => c.HoldsPeak && c.Leaf.Level < c.MaximumLevel && c.RemainingBudget >= DegreesOfFreedomPerSplit,
            _ => 1,
            c => !c.HoldsPeak ? "The leaf does not touch the peak recovered stress." : Blocked(c),
            2),
        new("Refine",
            c => c.Leaf.Level < c.MaximumLevel && c.RemainingBudget >= DegreesOfFreedomPerSplit,
            RefineScore,
            Blocked,
            1),
        new("Keep", _ => true, _ => KeepThreshold, null, 0),
    ];

    private static double RefineScore(LeafContext c) =>
        Utility.Weighted((c.IndicatorShare, IndicatorWeight), (c.StressShare * c.StressShare, StressWeight)) - LevelCost * c.Leaf.Level;

    public static AdaptiveStudy Run(LinearElasticAnalysisIr analysis, MechanicsSolveOptions? options = null, AdaptiveRefinementOptions? limits = null)
    {
        options ??= new MechanicsSolveOptions();
        limits ??= new AdaptiveRefinementOptions();
        if (!analysis.RequestedFields.Contains(AnalysisResultField.Stress))
            analysis = analysis with { RequestedFields = new HashSet<AnalysisResultField>(analysis.RequestedFields) { AnalysisResultField.Stress } };
        var boxes = new List<RefinementBox>(options.Refinement ?? []);
        var cycles = new List<AdaptiveCycle>();
        var engine = new JudgmentEngine<LeafContext>();
        var cache = new RefinementCache();
        LinearElasticAnalysisResult result;
        string stop;
        double? peakChange = null, energyChange = null;
        bool peakTested = false;
        for (int cycle = 0; ; cycle++)
        {
            result = LinearElasticSolver.Solve(analysis, options with { Refinement = boxes.Count == 0 ? null : boxes.ToArray(), Cache = cache });
            if (!result.IsSuccess || result.Leaves.Count == 0)
            {
                stop = result.IsSuccess ? "The formulation reports no leaf evidence." : "Solve failed: " + string.Join("; ", result.Diagnostics.Where(d => d.Severity == AnalysisDiagnosticSeverity.Error).Select(d => d.Code));
                break;
            }
            var peak = result.RecoveredPeakStress?.VonMisesPascal ?? 0;
            var energy = result.StrainEnergy?.AlgebraicJoule ?? 0;
            var leaves = result.Leaves;
            var maxIndicator = leaves.Max(l => l.Indicator);
            var totalError = Math.Sqrt(leaves.Sum(l => l.Indicator * l.Indicator));
            var totalEnergy = Math.Sqrt(leaves.Sum(l => l.Energy * l.Energy));
            if (cycles.Count > 0)
            {
                var previous = cycles[^1];
                peakChange = previous.PeakVonMisesPascal > 0 ? Math.Abs(peak - previous.PeakVonMisesPascal) / previous.PeakVonMisesPascal : null;
                energyChange = previous.StrainEnergyJoule > 0 ? Math.Abs(energy - previous.StrainEnergyJoule) / previous.StrainEnergyJoule : null;
            }

            // Decide in descending refine score so the budget goes to the most valuable leaves.
            var peakPosition = result.RecoveredPeakStress?.Position;
            bool Touches(BoundingBox3D b)
            {
                if (peakPosition is not { } p) return false;
                var tolerance = 1e-9 * (b.Max - b.Min).Length;
                return p.X >= b.Min.X - tolerance && p.X <= b.Max.X + tolerance && p.Y >= b.Min.Y - tolerance && p.Y <= b.Max.Y + tolerance && p.Z >= b.Min.Z - tolerance && p.Z <= b.Max.Z + tolerance;
            }
            LeafContext Context(LeafErrorEvidence leaf, int budget) => new(leaf,
                maxIndicator > 0 ? leaf.Indicator / maxIndicator : 0, peak > 0 ? Math.Min(1, leaf.PeakVonMisesPascal / peak) : 0, Touches(leaf.Bounds), limits.MaximumLevel, budget);
            var remaining = limits.DegreeOfFreedomBudget - result.System.DegreesOfFreedom;
            var ordered = leaves.OrderByDescending(leaf => Touches(leaf.Bounds)).ThenByDescending(leaf => RefineScore(Context(leaf, int.MaxValue))).ThenBy(leaf => leaf.Leaf.K).ThenBy(leaf => leaf.Leaf.J).ThenBy(leaf => leaf.Leaf.I).ToArray();
            var decisions = new List<RefinementDecision>(ordered.Length);
            int refined = 0, belowThreshold = 0, atMaximum = 0, overBudget = 0, peakRefined = 0, peakLeaves = 0;
            foreach (var leaf in ordered)
            {
                var context = Context(leaf, remaining);
                var judgment = engine.Evaluate(context, Candidates);
                var choice = judgment.Selection!.Value;
                var rejections = judgment.Rejections.Select(r => r.CandidateName + ": " + r.Reason).ToArray();
                if (context.HoldsPeak) peakLeaves++;
                if (choice.Candidate.Name is "Refine" or "RefinePeak")
                {
                    refined++; remaining -= DegreesOfFreedomPerSplit;
                    if (choice.Candidate.Name == "RefinePeak") peakRefined++;
                    boxes.Add(new RefinementBox(leaf.Bounds, leaf.Level + 1));
                }
                else if (!context.HoldsPeak && RefineScore(context) <= KeepThreshold) belowThreshold++;
                else if (leaf.Level >= limits.MaximumLevel) atMaximum++;
                else overBudget++;
                decisions.Add(new(leaf.Leaf, leaf.Level, choice.Candidate.Name, choice.Score, context.IndicatorShare, context.StressShare, rejections));
            }
            // A converged verdict needs the previous cycle to have refined the leaves holding the peak: a peak that did
            // not move because nothing near it was refined says nothing about resolution.
            var peakWasRefined = cycles.Count > 0 && cycles[^1].PeakLeavesRefined > 0 && cycles[^1].PeakLeavesRefined == cycles[^1].PeakLeaves;
            cycles.Add(new(cycle, result.System.DegreesOfFreedom, leaves.Count, leaves.Max(l => l.Level), peak, result.RecoveredPeakStress?.Position,
                energy, result.MaximumDisplacementMeters, totalEnergy > 0 ? totalError / totalEnergy : 0, refined, belowThreshold, atMaximum, overBudget,
                decisions.Take(8).ToArray()) { PeakLeaves = peakLeaves, PeakLeavesRefined = peakRefined });
            peakTested = peakWasRefined;

            if (peakWasRefined && peakChange is double dp && energyChange is double de && dp <= limits.PeakTolerance && de <= limits.EnergyTolerance)
            { stop = "Peak stress and strain energy changed less than their tolerances after the peak's leaves were refined."; break; }
            if (peakLeaves > 0 && peakRefined < peakLeaves && atMaximum > 0 && peakChange is double)
            { stop = "The peak lies on leaves at the maximum refinement level."; break; }
            if (refined == 0) { stop = atMaximum > 0 ? "Every leaf worth refining is at the maximum level." : overBudget > 0 ? "The degree-of-freedom budget is spent." : "No leaf scored above the keep threshold."; break; }
            if (cycle + 1 >= limits.MaximumCycles) { stop = "The cycle limit was reached."; break; }
        }
        var converged = peakTested && peakChange is double p && energyChange is double e && p <= limits.PeakTolerance && e <= limits.EnergyTolerance;
        var status = !result.IsSuccess ? "failed" : converged ? "converged" : "unresolved";
        if (status == "unresolved" && cycles.Count >= 3)
        {
            double Rise(int i) => cycles[i - 1].PeakVonMisesPascal > 0 ? (cycles[i].PeakVonMisesPascal - cycles[i - 1].PeakVonMisesPascal) / cycles[i - 1].PeakVonMisesPascal : 0;
            int n = cycles.Count - 1;
            // A singular peak grows by a roughly constant factor per halving of the leaf; a converging one by shrinking steps.
            if (Rise(n) > 2 * limits.PeakTolerance && Rise(n - 1) > 2 * limits.PeakTolerance && Rise(n) >= .75 * Rise(n - 1)
                && energyChange is double settled && settled <= limits.EnergyTolerance)
                stop += " The peak keeps rising under refinement while the strain energy has settled: a stress singularity (a sharp re-entrant corner, a point load or the edge of a clamped face) or a feature the lattice still under-resolves. Check the peak location; read stress a short distance from a singular point.";
        }
        return new(cycles, status, stop, peakChange, energyChange, boxes.ToArray(), result);
    }
}
