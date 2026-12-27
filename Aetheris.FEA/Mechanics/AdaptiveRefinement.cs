using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>Limits of an adaptive solid study.</summary>
public sealed record AdaptiveRefinementOptions(
    int MaximumLevel = 5,
    int MaximumCycles = 8,
    int DegreeOfFreedomBudget = 60_000,
    double PeakTolerance = .02,
    double EnergyTolerance = .005)
{
    /// <summary>How large the stress error in the cells at the peak may be, over the peak.</summary>
    public double LocalErrorTolerance { get; init; } = .03;
}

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
    /// <summary>Root mean square of the stress error in the leaves touching the peak, over the peak.</summary>
    public double PeakErrorIndicator { get; init; }
    /// <summary>The largest stress anywhere, including at the edges of rigid restraints.</summary>
    public double LargestVonMisesPascal { get; init; }
}

/// <summary>An adaptive solid study: the cycles, why it stopped, and the final solve.</summary>
public sealed record AdaptiveStudy(IReadOnlyList<AdaptiveCycle> Cycles, string Status, string StopReason,
    double? LastPeakChange, double? LastEnergyChange, IReadOnlyList<RefinementBox> Refinement, LinearElasticAnalysisResult Final)
{
    /// <summary>The smallest error ever claimed for a peak.</summary>
    internal const double ErrorFloor = .005;

    /// <summary>
    /// Estimated relative error of the peak stress: twice the larger of its last change and the stress error in its cells.
    /// An estimate, not a bound. Null when the study failed or found no stress.
    /// </summary>
    public double? PeakErrorEstimate => Status == "failed" || Cycles.Count == 0 || !(Cycles[^1].PeakVonMisesPascal > 0) ? null
        : Math.Max(ErrorFloor, 2 * Math.Max(LastPeakChange ?? 0, Cycles[^1].PeakErrorIndicator));
}

/// <summary>An adaptive study of several bodies, with one refinement list per body.</summary>
internal sealed record BodiesStudy(IReadOnlyList<AdaptiveCycle> Cycles, string Status, string StopReason, double? LastPeakChange, double? LastEnergyChange,
    IReadOnlyList<IReadOnlyList<RefinementBox>> Refinement, LinearElasticSolver.BodiesResult Final)
{
    /// <summary>As <see cref="AdaptiveStudy.PeakErrorEstimate"/>.</summary>
    public double? PeakErrorEstimate => new AdaptiveStudy(Cycles, Status, StopReason, LastPeakChange, LastEnergyChange, [], Final.Bodies[0]).PeakErrorEstimate;
}

/// <summary>
/// Refines the solid lattice where the solution is least resolved, then solves again. After each solve every
/// occupied leaf is judged: <c>Refine</c> scores its share of the largest Zienkiewicz–Zhu indicator and, squared, its
/// share of the peak recovered stress, so stress concentrations are favoured over smooth regions with large but
/// accurate gradients; <c>Keep</c> scores a fixed threshold. The argmax wins. Refinement is inadmissible at the maximum
/// level or past the degree-of-freedom budget, which leaves are offered in descending refine score. The study
/// converges when the peak recovered stress and the strain energy both change less than their tolerances in a cycle.
/// The edge of a rigid restraint is left out of the peak: stress there grows with every level.
/// A peak that keeps rising while the energy settles marks a singularity, such as a sharp re-entrant corner.
/// </summary>
public static class AdaptiveRefinement
{
    internal const double KeepThreshold = .5;
    internal const double IndicatorWeight = .6;
    internal const double StressWeight = .4;
    internal const double LevelCost = .05;
    /// <summary>A leaf whose stress error is below this share of the peak is resolved.</summary>
    internal const double ResolvedError = .003;
    /// <summary>A peak whose cells have a larger share of error than this is split twice at once.</summary>
    internal const double FarError = .04;
    private sealed record LeafContext(LeafErrorEvidence Leaf, double IndicatorShare, double StressShare, bool HoldsPeak, bool NearSupport, double RelativeError, int MaximumLevel, int RemainingBudget, int SplitCost);

    // The edge of a rigid restraint would take every level it is given. The peak is read clear of it, so its own cells are not held back.
    private static bool Splits(LeafContext c) => c.RelativeError > ResolvedError && c.Leaf.Level < (c.NearSupport && !c.HoldsPeak ? Math.Min(1, c.MaximumLevel) : c.MaximumLevel) && c.RemainingBudget >= c.SplitCost;
    private static string Blocked(LeafContext c) => c.RelativeError <= ResolvedError ? "The leaf's stress error is already small beside the peak." : c.NearSupport && !c.HoldsPeak && c.Leaf.Level >= 1 && c.Leaf.Level < c.MaximumLevel ? "The leaf is beside a rigid restraint, whose edge has no finite stress to resolve." : c.Leaf.Level >= c.MaximumLevel ? "The leaf is at the maximum refinement level." : "The degree-of-freedom budget is spent.";

    private static readonly IReadOnlyList<JudgmentCandidate<LeafContext>> Candidates =
    [
        // A leaf touching the peak recovered stress is refined first: the peak is the quantity being resolved.
        new("RefinePeak",
            c => c.HoldsPeak && Splits(c),
            _ => 1,
            c => !c.HoldsPeak ? "The leaf does not touch the peak recovered stress." : Blocked(c),
            2),
        new("Refine",
            Splits,
            RefineScore,
            Blocked,
            1),
        new("Keep", _ => true, _ => KeepThreshold, null, 0),
    ];

    private static double RefineScore(LeafContext c) =>
        Utility.Weighted((c.IndicatorShare, IndicatorWeight), (c.StressShare * c.StressShare, StressWeight)) - LevelCost * c.Leaf.Level;

    /// <summary>
    /// A grid to start from when the author gives none: near-cubic cells, about <paramref name="cells"/> of them holding
    /// material. A direction thinner than one cell gets one.
    /// </summary>
    public static LatticeSpec StartingLattice(IContinuumRegion region, int cells = 250)
    {
        const int n = 24;
        var size = region.Bounds.Max - region.Bounds.Min;
        var inside = new int[n];
        Parallel.For(0, n, k =>
        {
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
                if (region.Classify(region.Bounds.Min + new Vector3D(size.X * (i + .5) / n, size.Y * (j + .5) / n, size.Z * (k + .5) / n)) != ContinuumPointClassification.Outside) inside[k]++;
        });
        double volume = size.X * size.Y * size.Z * Math.Max(1, inside.Sum()) / (n * n * n), edge = Math.Cbrt(volume / cells);
        int Count(double length) => Math.Max(1, (int)Math.Round(length / edge));
        return new(region.Bounds, Count(size.X), Count(size.Y), Count(size.Z));
    }

    /// <summary>How far from a rigid restraint a study reads its peak: one cell of the starting lattice.</summary>
    public static double SupportClearance(LinearElasticAnalysisIr analysis)
    {
        var cell = analysis.Lattice.CellSize;
        return Math.Cbrt(cell.X * cell.Y * cell.Z);
    }

    public static AdaptiveStudy Run(LinearElasticAnalysisIr analysis, MechanicsSolveOptions? options = null, AdaptiveRefinementOptions? limits = null)
    {
        var study = RunBodies([analysis], [], options, limits);
        return new(study.Cycles, study.Status, study.StopReason, study.LastPeakChange, study.LastEnergyChange, study.Refinement[0], study.Final.Bodies[0]);
    }

    /// <summary>The same study over several bodies in contact: one peak, one energy, one budget. The stress where a contact ends is left out of the peak like that at a rigid restraint.</summary>
    internal static BodiesStudy RunBodies(IReadOnlyList<LinearElasticAnalysisIr> analyses, IReadOnlyList<ContactCoupling> couplings, MechanicsSolveOptions? options = null, AdaptiveRefinementOptions? limits = null)
    {
        options ??= new MechanicsSolveOptions();
        limits ??= new AdaptiveRefinementOptions();
        // A linear cell's own stress is always far from the recovered one, so there only the change between cycles is tested.
        if (options.CellOrder == SolidCellOrder.Linear) limits = limits with { LocalErrorTolerance = double.PositiveInfinity };
        analyses = analyses.Select(a => a.RequestedFields.Contains(AnalysisResultField.Stress) ? a
            : a with { RequestedFields = new HashSet<AnalysisResultField>(a.RequestedFields) { AnalysisResultField.Stress } }).ToArray();
        var clearances = analyses.Select(a => options.SupportClearance == 0 ? SupportClearance(a) : options.SupportClearance).ToArray();
        var boxes = analyses.Select(_ => new List<RefinementBox>(options.Refinement ?? [])).ToArray();
        var cycles = new List<AdaptiveCycle>();
        var splitCost = CellBasis.Of(options.CellOrder).DegreesOfFreedomPerSplit;
        var engine = new JudgmentEngine<LeafContext>();
        var caches = analyses.Select(_ => new RefinementCache()).ToArray();
        LinearElasticSolver.BodiesResult result;
        string stop;
        double? peakChange = null, energyChange = null;
        bool peakTested = false, resolvedEverywhere = false;
        LinearElasticSolver.BodiesResult Solve() => LinearElasticSolver.SolveBodies(analyses, analyses.Select((_, i) => options with
                { Refinement = boxes[i].Count == 0 ? null : boxes[i].ToArray(), Cache = caches[i], SupportClearance = clearances[i], CheckYield = false }).ToArray(), couplings);
        bool ResolveSupports()
        {
            var wanted = result.Bodies.SelectMany((body, index) => body.NarrowSupports.Select(support => (support, index))).ToArray();
            if (wanted.Length == 0) return false;
            // Half of what is left for the supports, the rest for the peak. They get the same number of levels.
            double budget = (limits.DegreeOfFreedomBudget - result.Bodies[0].System.DegreesOfFreedom) / 2d;
            int most = Math.Min(limits.MaximumLevel, wanted.Max(w => w.support.Levels));
            while (most > 0 && wanted.Sum(w => w.support.Splits(Math.Min(most, w.support.Levels))) * splitCost > budget) most--;
            if (most == 0) return false;
            foreach (var (support, index) in wanted) boxes[index].Add(new RefinementBox(support.Footprint, Math.Min(most, support.Levels)));
            return true;
        }
        for (int cycle = 0; ; cycle++)
        {
            result = Solve();
            // A support narrower than the cells is a clamp to them. Its cells are split before anything is judged.
            if (cycle == 0 && result.IsSuccess && ResolveSupports()) result = Solve();
            if (!result.IsSuccess || result.Bodies.All(body => body.Leaves.Count == 0))
            {
                stop = result.IsSuccess ? "The formulation reports no leaf evidence." : "Solve failed: " + string.Join("; ", result.Diagnostics.Where(d => d.Severity == AnalysisDiagnosticSeverity.Error).Select(d => d.Code));
                break;
            }
            var resolved = Highest(result.Bodies.Select(body => body.PeakClearOfSupports)) ?? Highest(result.Bodies.Select(body => body.RecoveredPeakStress));
            var peak = resolved?.VonMisesPascal ?? 0;
            var energy = result.Bodies.Sum(body => body.StrainEnergy?.AlgebraicJoule ?? 0);
            var leaves = result.Bodies.SelectMany(body => body.Leaves).ToArray();
            var owner = result.Bodies.SelectMany((body, index) => body.Leaves.Select(leaf => (leaf, index))).ToDictionary(pair => pair.leaf, pair => pair.index, ReferenceEqualityComparer.Instance);
            var maxIndicator = leaves.Where(l => !l.NearSupport).Select(l => l.Indicator).DefaultIfEmpty(leaves.Max(l => l.Indicator)).Max();
            var totalError = Math.Sqrt(leaves.Sum(l => l.Indicator * l.Indicator));
            var totalEnergy = Math.Sqrt(leaves.Sum(l => l.Energy * l.Energy));
            if (cycles.Count > 0)
            {
                var previous = cycles[^1];
                peakChange = previous.PeakVonMisesPascal > 0 ? Math.Abs(peak - previous.PeakVonMisesPascal) / previous.PeakVonMisesPascal : null;
                energyChange = previous.StrainEnergyJoule > 0 ? Math.Abs(energy - previous.StrainEnergyJoule) / previous.StrainEnergyJoule : null;
            }

            // Decide in descending refine score so the budget goes to the most valuable leaves.
            var peakPosition = resolved?.Position;
            // The cell at the peak and those within its size: refining one cell alone would leave the peak beside a jump in cell size.
            double reach = leaves.Where(l => peakPosition is { } p && Contains(l.Bounds, p, 1e-9 * (l.Bounds.Max - l.Bounds.Min).Length)).Select(l => (l.Bounds.Max - l.Bounds.Min)).Select(d => Math.Min(d.X, Math.Min(d.Y, d.Z))).DefaultIfEmpty(0).Min();
            bool Touches(BoundingBox3D b)
            {
                if (peakPosition is not { } p) return false;
                return Contains(b, p, Math.Max(reach, 1e-9 * (b.Max - b.Min).Length));
            }
            LeafContext Context(LeafErrorEvidence leaf, int budget) => new(leaf,
                maxIndicator > 0 ? Math.Min(1, leaf.Indicator / maxIndicator) : 0, peak > 0 ? Math.Min(1, leaf.PeakVonMisesPascal / peak) : 0, Touches(leaf.Bounds), leaf.NearSupport, peak > 0 ? leaf.StressErrorPascal / peak : 1, limits.MaximumLevel, budget, splitCost);
            var remaining = limits.DegreeOfFreedomBudget - result.Bodies[0].System.DegreesOfFreedom;
            var ordered = leaves.OrderByDescending(leaf => Touches(leaf.Bounds)).ThenByDescending(leaf => RefineScore(Context(leaf, int.MaxValue))).ThenBy(leaf => leaf.Leaf.K).ThenBy(leaf => leaf.Leaf.J).ThenBy(leaf => leaf.Leaf.I).ToArray();
            var decisions = new List<RefinementDecision>(ordered.Length);
            int refined = 0, belowThreshold = 0, atMaximum = 0, overBudget = 0, peakRefined = 0, peakLeaves = 0;
            foreach (var leaf in ordered)
            {
                var context = Context(leaf, remaining);
                var judgment = engine.Evaluate(context, Candidates);
                var choice = judgment.Selection!.Value;
                var rejections = judgment.Rejections.Select(r => r.CandidateName + ": " + r.Reason).ToArray();
                // A resolved leaf has nothing to test.
                bool tests = context.HoldsPeak;
                if (tests) peakLeaves++;
                if (tests && context.RelativeError <= ResolvedError) peakRefined++;
                if (choice.Candidate.Name is "Refine" or "RefinePeak")
                {
                    refined++; remaining -= splitCost;
                    if (tests && choice.Candidate.Name == "RefinePeak") peakRefined++;
                    // Halving a cell cuts a smooth stress error to about a quarter, so a peak far from resolved is halved twice.
                    bool far = options.CellOrder == SolidCellOrder.Quadratic && context.HoldsPeak && context.RelativeError > FarError && leaf.Level + 2 <= limits.MaximumLevel && remaining >= 8 * splitCost;
                    if (far) remaining -= 8 * splitCost;
                    boxes[owner[leaf]].Add(new RefinementBox(leaf.Bounds, leaf.Level + (far ? 2 : 1)));
                }
                else if (context.RelativeError <= ResolvedError || !context.HoldsPeak && RefineScore(context) <= KeepThreshold || context.NearSupport) belowThreshold++;
                else if (leaf.Level >= limits.MaximumLevel) atMaximum++;
                else overBudget++;
                decisions.Add(new(leaf.Leaf, leaf.Level, choice.Candidate.Name, choice.Score, context.IndicatorShare, context.StressShare, rejections));
            }
            // A converged verdict needs the previous cycle to have refined the leaves holding the peak: a peak that did
            // not move because nothing near it was refined says nothing about resolution.
            var peakWasRefined = cycles.Count > 0 && cycles[^1].PeakLeavesRefined == cycles[^1].PeakLeaves;
            cycles.Add(new(cycle, result.Bodies[0].System.DegreesOfFreedom, leaves.Length, leaves.Max(l => l.Level), peak, peakPosition,
                energy, result.Bodies.Max(body => body.MaximumDisplacementMeters), totalEnergy > 0 ? totalError / totalEnergy : 0, refined, belowThreshold, atMaximum, overBudget,
                decisions.Take(8).ToArray()) { PeakLeaves = peakLeaves, PeakLeavesRefined = peakRefined,
                    PeakErrorIndicator = peak > 0 ? Local(leaves.Where(l => Touches(l.Bounds)).ToArray()) / peak : 0, LargestVonMisesPascal = Highest(result.Bodies.Select(body => body.RecoveredPeakStress))?.VonMisesPascal ?? 0 });
            peakTested = peakWasRefined;

            if (peakWasRefined && peakChange is double dp && energyChange is double de && dp <= limits.PeakTolerance && de <= limits.EnergyTolerance && cycles[^1].PeakErrorIndicator <= limits.LocalErrorTolerance)
            { stop = "Peak stress and strain energy changed less than their tolerances after the peak's leaves were refined."; break; }
            if (peakLeaves > 0 && peakRefined < peakLeaves && atMaximum > 0 && peakChange is double)
            { stop = "The peak lies on leaves at the maximum refinement level."; break; }
            if (refined == 0 && peakLeaves == peakRefined && atMaximum == 0 && overBudget == 0)
            { resolvedEverywhere = true; stop = "No leaf worth refining has a stress error above " + ResolvedError.ToString("P1", System.Globalization.CultureInfo.InvariantCulture) + " of the peak."; break; }
            if (refined == 0) { stop = atMaximum > 0 ? "Every leaf worth refining is at the maximum level." : overBudget > 0 ? "The degree-of-freedom budget is spent." : "No leaf scored above the keep threshold."; break; }
            if (cycle + 1 >= limits.MaximumCycles) { stop = "The cycle limit was reached."; break; }
        }
        static bool Contains(BoundingBox3D b, Point3D p, double tolerance) => p.X >= b.Min.X - tolerance && p.X <= b.Max.X + tolerance && p.Y >= b.Min.Y - tolerance && p.Y <= b.Max.Y + tolerance && p.Z >= b.Min.Z - tolerance && p.Z <= b.Max.Z + tolerance;
        static double Local(LeafErrorEvidence[] at) => Math.Sqrt(at.Sum(l => l.StressErrorPascal * l.StressErrorPascal * l.Volume) / at.Sum(l => l.Volume));
        var converged = resolvedEverywhere || peakTested && peakChange is double p && energyChange is double e && p <= limits.PeakTolerance && e <= limits.EnergyTolerance && cycles[^1].PeakErrorIndicator <= limits.LocalErrorTolerance;
        var status = !result.IsSuccess ? "failed" : converged ? "converged" : "unresolved";
        bool singular = false;
        if (status == "unresolved" && cycles.Count >= 3)
        {
            double Rise(int i) => cycles[i - 1].PeakVonMisesPascal > 0 ? (cycles[i].PeakVonMisesPascal - cycles[i - 1].PeakVonMisesPascal) / cycles[i - 1].PeakVonMisesPascal : 0;
            int n = cycles.Count - 1;
            // A singular peak grows by a roughly constant factor per halving of the leaf; a converging one by shrinking steps.
            if (Rise(n) > 2 * limits.PeakTolerance && Rise(n - 1) > 2 * limits.PeakTolerance && Rise(n) >= .75 * Rise(n - 1)
                && energyChange is double settled && settled <= limits.EnergyTolerance)
            { singular = true; stop += " The peak keeps rising under refinement while the strain energy has settled: a stress singularity (a sharp re-entrant corner, a point load or the edge of a clamped face) or a feature the lattice still under-resolves. Check the peak location; read stress a short distance from a singular point."; }
        }
        // A stress that has no finite value cannot say whether the part yields.
        if (result.IsSuccess && cycles.Count > 0)
        {
            var found = analyses.Zip(result.Bodies, (a, body) => AnalysisChecks.YieldExceeded(a, analyses.Count == 1 ? cycles[^1].PeakVonMisesPascal : (body.PeakClearOfSupports ?? body.RecoveredPeakStress)?.VonMisesPascal ?? 0) is not { } yielded ? null
                : singular ? yielded with { Severity = AnalysisDiagnosticSeverity.Warning, Message = "The stress at a sharp corner exceeds catalog yield, but it rises without limit as the grid is refined, so its value says nothing about yielding. Round the corner in the model, or read the stress a short distance away." } : yielded).ToArray();
            if (found.Any(d => d is not null))
                result = result with { Bodies = result.Bodies.Select(body => body with { IsSuccess = singular, Diagnostics = [.. body.Diagnostics, .. found.Where(d => d is not null).Select(d => d!)] }).ToArray() };
        }
        return new(cycles, status, stop, peakChange, energyChange, boxes.Select(b => (IReadOnlyList<RefinementBox>)b.ToArray()).ToArray(), result);

        static RecoveredStressPeak? Highest(IEnumerable<RecoveredStressPeak?> peaks) => peaks.Where(p => p is not null).MaxBy(p => p!.VonMisesPascal);
    }
}
