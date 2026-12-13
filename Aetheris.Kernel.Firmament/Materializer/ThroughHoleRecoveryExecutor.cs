using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Firmament.Execution;

namespace Aetheris.Kernel.Firmament.Materializer;

public enum ThroughHoleRecoveryExecutionStatus
{
    Succeeded,
    UnsupportedPlan,
    PrimitiveConstructionFailed,
    BooleanFailed,
    InvalidResult,
    Failed
}

public sealed record ThroughHoleRecoveryExecutionResult(
    ThroughHoleRecoveryExecutionStatus Status,
    BrepBody? Body,
    IReadOnlyList<string> Diagnostics);

public static class ThroughHoleRecoveryExecutor
{
    public static ThroughHoleRecoveryExecutionResult Execute(ThroughHoleRecoveryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var diagnostics = new List<string>
        {
            "ThroughHoleRecoveryExecutor started.",
            "No STEP export attempted in CIR-RECOVERY-V2.",
            "No rematerializer/fall-forward wiring attempted in CIR-RECOVERY-V2."
        };

        if (plan.HostKind != ThroughHoleHostKind.RectangularBox
            || plan.ToolKind != ThroughHoleToolKind.Cylindrical
            || plan.ProfileKind != ThroughHoleProfileKind.Circular
            || plan.Axis != ThroughHoleAxisKind.Z)
        {
            diagnostics.Add($"Plan rejected: unsupported specialization host={plan.HostKind}, tool={plan.ToolKind}, profile={plan.ProfileKind}, axis={plan.Axis}.");
            return new(ThroughHoleRecoveryExecutionStatus.UnsupportedPlan, null, diagnostics);
        }

        diagnostics.Add("Plan specialization accepted: rectangular-box + cylindrical + circular + Z-axis.");

        var halfLength = plan.ThroughLength / 2;
        var dz = Math.Abs(plan.ToolTranslation.Z - plan.HostTranslation.Z);
        if (!double.IsFinite(halfLength) || !double.IsFinite(dz) ||
            halfLength + Math.Max(1e-12, plan.HostSizeZ * ToleranceContext.Default.Relative) < plan.HostSizeZ / 2 + dz)
            return new(ThroughHoleRecoveryExecutionStatus.UnsupportedPlan, null,
                [.. diagnostics, "The cylindrical tool must cover both end faces of the stock."]);

        var local = plan.ToolTranslation - plan.HostTranslation;
        var emitted = ProfileHoleExtrudeEmitter.TryEmit(new ProfileHoleExtrudeRequest(
            plan.HostSizeX, plan.HostSizeY, plan.HostSizeZ, [new ProfileHoleLoop2D(local.X, local.Y, plan.ToolRadius)]));
        diagnostics.AddRange(emitted.Diagnostics.Select(MapProfileHoleDiagnostic));
        if (emitted.Body is null || emitted.Status != ProfileHoleExtrudeStatus.Succeeded)
            return new(ThroughHoleRecoveryExecutionStatus.UnsupportedPlan, null, diagnostics);

        var body = FirmamentPrimitiveExecutionTranslation.TranslateBody(emitted.Body, plan.HostTranslation);
        return new(ThroughHoleRecoveryExecutionStatus.Succeeded, body, diagnostics);
    }

    private static string MapProfileHoleDiagnostic(string d)
    {
        return d switch
        {
            "v2-v1-profile-hole-extrude-attempted" => "v2-v2-profile-hole-extrude-attempted",
            "v2-v1-profile-hole-extrude-accepted" => "v2-v2-profile-hole-extrude-accepted",
            "v2-v1-profile-hole-extrude-no-3d-boolean-subtract" => "v2-v2-profile-hole-extrude-no-3d-boolean-subtract",
            "v2-v1-profile-hole-extrude-succeeded" => "v2-v2-profile-hole-extrude-succeeded",
            var x when x.StartsWith("v2-v1-profile-hole-extrude-rejected:hole-outside-or-touches-boundary", StringComparison.Ordinal)
                => "v2-v2-profile-hole-extrude-rejected:hole-outside-rectangle",
            var x when x.StartsWith("v2-v1-profile-hole-extrude-rejected:holes-overlap", StringComparison.Ordinal)
                => "v2-v2-profile-hole-extrude-rejected:hole-overlaps-or-touches-boundary",
            var x when x.StartsWith("v2-v1-profile-hole-extrude-rejected:", StringComparison.Ordinal)
                => "v2-v2-profile-hole-extrude-rejected:emitter-validation-failed",
            _ => d
        };
    }
}
