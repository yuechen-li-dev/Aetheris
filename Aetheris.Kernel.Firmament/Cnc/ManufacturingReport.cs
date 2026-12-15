using System.Text.Json.Serialization;
using Aetheris.Kernel.Firmament.FirmamentV2;
using static System.FormattableString;

namespace Aetheris.Kernel.Firmament.Cnc;

// The selected payload is the proof or the counterexample. Missing evidence has
// neither. Recovery advice belongs to the check and can change independently.
public sealed record ManufacturingEvidence(string Observed, double? Value = null, string? Operation = null,
    string? Stage = null, string? Tool = null, double? PitchMm = null, string? Sha256 = null);
public sealed record ManufacturingRefutation(ManufacturingEvidence Witness, double? Excess);

public sealed record ManufacturingVerdict
{
    private ManufacturingVerdict(ManufacturingEvidence? proof, ManufacturingRefutation? refutation)
        => (Evidence, Refutation) = (proof, refutation);

    public string Outcome => Evidence != null ? "Proven" : Refutation != null ? "Disproven" : "Unknown";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ManufacturingEvidence? Evidence { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ManufacturingRefutation? Refutation { get; }
    internal static ManufacturingVerdict Proven(ManufacturingEvidence value) => new(value, null);
    internal static ManufacturingVerdict Disproven(ManufacturingEvidence witness, double? excess = null)
        => new(null, new(witness, excess));
    internal static ManufacturingVerdict Unknown { get; } = new(null, null);
}

public sealed record ManufacturingCheck(ManufacturingRule Rule, ManufacturingVerdict Verdict, string Scope, string Message)
{
    internal FirmamentV2ValidationDiagnostic Diagnostic(string job) =>
        new(Verdict.Refutation != null ? "cnc-assertion-disproven" : "cnc-assertion-unknown",
            "error", Rule.Note == null ? Message : $"{Message} {Rule.Note}", Rule.Field, job)
        {
            SourceFile = Rule.File, SourceSpan = Rule.Span, Line = Rule.Line, Column = Rule.Column,
            Stage = "Manufacturing"
        };
}

public sealed record ManufacturingPass(int Index, string Operation, string Stage, string Tool, bool SelectsTool,
    double FeedMinutes, double FeedMm, double RapidMm);
public sealed record FeatureTime(string Setup, string? Feature, ManufacturingPass[] Passes,
    double FeedMinutes, double SharePercent, double? BaselineMinutes)
{
    public double? SavedMinutes => BaselineMinutes - FeedMinutes;
}
public sealed record IslandContact(string Setup, string Feature, string Strategy, double DepthZ,
    int PeakDegrees, double PitchMm);

/// <summary>Project measurements from the current job after each transformation.
/// Never cache a verdict across tool selection, scheduling or controller replay.</summary>
public sealed record ManufacturingReport(string Job, ManufacturingInput[] Inputs, double? FeedMinutes,
    int? ToolSelections, FeatureTime[] Features, IslandContact[] IslandContacts, ManufacturingCheck[] Checks)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BoreDecision? BoreCapability { get; init; }
    public bool PlanSatisfied => Checks.All(c => c.Rule.Field == "controllerReplay" || c.Verdict.Evidence != null);
    public bool Satisfied => Checks.All(c => c.Verdict.Evidence != null);
    public FirmamentV2ValidationDiagnostic[] Diagnostics() => Checks.Where(c => c.Verdict.Evidence == null)
        .Select(c => c.Diagnostic(Job)).ToArray();

    internal static ManufacturingReport Evaluate(CncJob job)
    {
        bool ready = job.Complete && job.Setups.All(s => s.Process != null);
        int? selections = ready ? job.Setups.Sum(s => s.Process!.ToolChanges) : null;
        double? minutes = ready && job.Setups.All(s => s.Process!.Timing != null)
            ? job.Setups.Sum(s => s.Process!.Timing!.FeedMinutes) : null;
        var features = minutes.HasValue ? Attribute(job, minutes.Value) : [];
        var islands = job.Setups.SelectMany(s => s.Paths.Where(p => p.Kind == "Island")
            .Select(p => (Setup:s.Name, Path:p))).ToArray();
        var contacts = new List<IslandContact>();
        foreach (var (setup,path) in islands)
        {
            if (path.Stages.FirstOrDefault(s => s.Kind == "Rough") is
                { Depths: [var z, ..], Engagement: { FirstDepthPeakDegrees: int peak, ContactPitch: double pitch } e })
                contacts.Add(new(setup, path.Feature, e.Strategy, z, peak, pitch));
        }
        var bore = job.BoreDecision?.Current(job) == true ? job.BoreDecision : null;
        var checks = new List<ManufacturingCheck>();
        foreach (var rule in job.Rules.Where(r => r.Field != "controllerReplay")) checks.Add(Check(rule));
        if (job.Rules.FirstOrDefault(r => r.Field == "controllerReplay") is { } replayRule)
            checks.Add(Check(replayRule));
        return new(job.Name, job.Inputs, minutes, selections, features, contacts.ToArray(), checks.ToArray()) { BoreCapability = bore };

        ManufacturingCheck Check(ManufacturingRule rule)
        {
            ManufacturingCheck Unknown(string scope, string reason) => new(rule, ManufacturingVerdict.Unknown, scope, reason);
            ManufacturingCheck Test(string scope, bool ok, ManufacturingEvidence witness, string message, double? excess = null)
                => new(rule, ok ? ManufacturingVerdict.Proven(witness) : ManufacturingVerdict.Disproven(witness, excess), scope, message);

            switch (rule.Field)
            {
                case "requireBoreCapability":
                    const string size = "Declared diameter interval for the verified plan only";
                    return bore != null && bore.Characteristic == rule.Expected
                        ? new(rule,bore.Verdict,size,bore.Message)
                        : Unknown(size,$"Verify the current plan to check {rule.Expected} against shop declarations.");
                case "coverage":
                    const string coverage = "All removal obligations and complete motion programs";
                    if (job.Complete) return Test(coverage, true, new("Complete"), "All operations have complete motion.");
                    var gap = job.Coverage.SelectMany(c => c.Operations).FirstOrDefault(o => o.Status != "Planned");
                    return Test(coverage, false, new("Incomplete", Operation: gap?.Id),
                        gap != null ? $"{gap.Id} · {gap.Reason} {gap.Remedy}" :
                        job.Setups.SelectMany(s => s.Program?.Errors ?? []).FirstOrDefault() ?? "Complete the motion program.");
                case "stockVerification":
                    const string stock = "CPU stock intervals against STEP at the stated pitch";
                    if (job.Verification is not { } v) return Unknown(stock, "Complete the job and run stock verification.");
                    var finding = v.Findings.FirstOrDefault();
                    if (v.Status == "Inconclusive") return Unknown(stock, finding?.Message ?? "Resolve inconclusive stock checks.");
                    return Test(stock, v.Verified, new(v.Status, Operation: finding?.Operation, PitchMm: v.Pitch),
                        v.Verified ? Invariant($"Stock verified at {v.Pitch} mm pitch across {v.Columns} columns.") :
                        finding?.Message ?? "Review the stock findings.");
                case "controllerReplay":
                    const string replay = "Decoded LinuxCNC events and CPU stock replay";
                    if (job.ReplayFailure != null)
                        return Test(replay, false, new("Rejected"), job.ReplayFailure);
                    if (job.Controller is not { } controller)
                    {
                        if (checks.Any(c => c.Verdict.Evidence == null) || !job.PlanReady)
                            return Unknown(replay, "Controller replay is pending. Resolve the plan checks before posting.");
                        return Unknown(replay, "Build the locked job with --post linuxcnc or validate using --replay-nc and the matching program.");
                    }
                    return Test(replay, controller.Stock.Verified,
                        new(controller.Stock.Status, PitchMm: controller.Stock.Pitch, Sha256: controller.Sha256),
                        $"Decoded {controller.Events} events. Stock replay {controller.Stock.Status}.");
                case "requireResolvedTolerances":
                    const string limits = "Published non-basic dimensional PMI, excluding geometric controls and notes";
                    var sizes = job.InspectionPlan.Items.Where(i => i.Nominal.HasValue && !i.Basic).ToArray();
                    if (sizes.Length == 0) return Unknown(limits, "Publish at least one non-basic dimension in Pmi.");
                    if (sizes.FirstOrDefault(i => i.Unresolved != null) is { } detached)
                        return Unknown(limits, $"{detached.Name} · {detached.Unresolved}");
                    if (sizes.FirstOrDefault(i => i.Plus == null || i.Minus == null) is { } gapSize)
                        return Test(limits, false, new($"Missing limits for {gapSize.Name}"),
                            $"Assign explicit limits or a matching GeneralTolerance rule for {gapSize.Name} ({gapSize.Kind}).");
                    return Test(limits, true, new("Dimension rows with limits", sizes.Length),
                        $"All {sizes.Length} published non-basic dimensions have limits.");
                case "requireInspectionPlan":
                    const string inspection = "Method and frequency assignments for semantic PMI only. Physical acceptance requires independent review.";
                    var plan = job.InspectionPlan;
                    if (!plan.Items.Any(i => i.Note == null))
                        return Unknown(inspection, "Add measurable semantic PMI to the target part before requiring an inspection plan.");
                    if (plan.Assigned == 0)
                        return Unknown(inspection, $"Assign InspectionStep records in Job.inspection, starting with {plan.Items[0].Record}.");
                    if (plan.Items.FirstOrDefault(i => i.Assignment == null) is { } missing)
                        return Test(inspection, false, new($"Unassigned PMI {missing.Name}", plan.Assigned),
                            $"Add {missing.Record} to an InspectionStep with a method and frequency. {plan.Assigned}/{plan.Items.Length} assigned.");
                    if (plan.Items.FirstOrDefault(i => i.Unresolved != null) is { } unresolved)
                        return Unknown(inspection, $"{unresolved.Name} · {unresolved.Unresolved}");
                    return Test(inspection, plan.Complete, new("Assigned PMI rows", plan.Assigned),
                        $"All {plan.Assigned} rows assigned. Review {plan.LimitReviews} implicit limits and {plan.NoteReviews} notes separately.");
                case "maximumToolSelections":
                    const string tools = "Tool selection events including the first load in each setup";
                    if (selections == null) return Unknown(tools, "Complete the motion program to count tool selections.");
                    var witness = job.Setups.SelectMany(s => s.Program!.Events).Where(e => e.Kind == "ToolChange")
                        .Skip((int)rule.Limit!.Value).FirstOrDefault();
                    return Limit(tools, selections.Value, new("Tool selections", selections, witness?.Operation, witness?.Stage, witness?.Tool),
                        witness == null ? "" : $" First excess load is {witness.Tool} at {witness.Operation}/{witness.Stage}. Review passOrder and compatible tools.");
                case "maximumFeedTime":
                    const string time = "Commanded feed only, excluding rapid time, tool changes, acceleration and spindle transitions";
                    if (minutes == null) return Unknown(time, "Complete the motion program and provide positive cutting and entry feeds.");
                    var first = features.FirstOrDefault();
                    var pass = first?.Passes.MaxBy(p => p.FeedMinutes);
                    string detail = first == null || pass == null ? "" :
                        Invariant($" {first.Feature ?? "Shared work"} uses {first.FeedMinutes:0.##} min ({first.SharePercent:0.#}%). Review {pass.Operation}/{pass.Stage} on {pass.Tool} ({pass.FeedMinutes:0.##} min).");
                    if (pass != null && job.Coverage.Any(c => c.Operations.Any(o => o.Id == pass.Operation && o.Kind == "Island")) && job.Comparison == null)
                        detail += " Compare approved islandRoughingOptions and islandFloorOptions before changing the part.";
                    return Limit(time, minutes.Value, new("Feed minutes", minutes, pass?.Operation, pass?.Stage, pass?.Tool), detail);
                case "maximumSampledEngagement":
                    const string scope = "Island roughing only, first depth, advancing semicircle, 1 degree rays, spacing at most twice the contact pitch";
                    var worst = contacts.MaxBy(p => p.PeakDegrees);
                    if (worst == null || (worst.PeakDegrees <= rule.Limit && (!ready || contacts.Count != islands.Length)))
                        return Unknown(scope, "A first-depth contact sample is required for every island. Check the island paths and probe budget.");
                    return Limit(scope, worst.PeakDegrees, new(worst.Strategy, worst.PeakDegrees, "Island/" + worst.Feature, "Rough", PitchMm: worst.PitchMm),
                        $" Review {worst.Feature} roughing ({worst.Strategy}). Compare adaptive clearing or reduce step-over.");
                default: throw new InvalidOperationException($"Unbound manufacturing check {rule.Field}.");
            }

            ManufacturingCheck Limit(string scope, double actual, ManufacturingEvidence evidence, string advice)
            {
                double limit = rule.Limit!.Value;
                bool ok = actual <= limit;
                var label = rule.Field switch
                {
                    "maximumFeedTime" => "Programmed feed time",
                    "maximumSampledEngagement" => "First-depth island contact",
                    _ => "Tool loads including the first"
                };
                var message = Invariant($"{label} reached {actual:0.######} {rule.Expected}, limit {limit:0.######}.");
                if (!ok) message += Invariant($" Over by {actual-limit:G6} {rule.Expected}.") + advice;
                return Test(scope, ok, evidence, message, actual-limit);
            }
        }
    }

    private static FeatureTime[] Attribute(CncJob job, double total)
    {
        var rows = new List<FeatureTime>();
        foreach (var setup in job.Setups)
        {
            var operations = job.Coverage.Single(c => c.Setup == setup.Name).Operations.ToDictionary(o => o.Id);
            var times = setup.Process!.Timing!.Passes;
            var passes = times.Select((p, i) => new ManufacturingPass(i, p.Operation, p.Stage, p.Tool,
                p.SelectsTool, p.FeedMinutes, p.FeedMm, p.RapidMm));
            // Group by inventory ownership. Null is shared setup work, including facing.
            foreach (var group in passes.GroupBy(p => operations[p.Operation].Feature))
            {
                double minutes = group.Sum(p => p.FeedMinutes);
                double? baseline = job.Comparison?.Baseline.Passes
                    .Where(p => operations[p.Operation].Feature == group.Key).Sum(p => p.FeedMinutes);
                rows.Add(new(setup.Name, group.Key, group.ToArray(), minutes, total > 0 ? 100 * minutes / total : 0, baseline));
            }
        }
        return rows.OrderByDescending(r => r.FeedMinutes).ThenBy(r => r.Setup, StringComparer.Ordinal)
            .ThenBy(r => r.Feature, StringComparer.Ordinal).ToArray();
    }
}
