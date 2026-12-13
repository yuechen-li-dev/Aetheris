using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Execution;

namespace Aetheris.Kernel.Firmament.Materializer;

public enum HoleRecoveryExecutionStatus
{
    Succeeded,
    UnsupportedPlan,
    PrimitiveConstructionFailed,
    BooleanFailed,
    InvalidResult,
    Failed
}

public sealed record HoleRecoveryExecutionResult(
    HoleRecoveryExecutionStatus Status,
    BrepBody? Body,
    IReadOnlyList<string> Diagnostics);

public static class HoleRecoveryExecutor
{
    public static HoleRecoveryExecutionResult Execute(HoleRecoveryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var diagnostics = new List<string>
        {
            "HoleRecoveryExecutor started.",
            "No STEP export attempted by hole executor."
        };

        diagnostics.Add($"Plan kind inspection: holeKind={plan.HoleKind}, depthKind={plan.DepthKind}.");

        if (!AirProfileStackExtrudeAdapter.TryFromHoleRecoveryPlan(plan, out var air, out var validation) || air is null)
            return new(HoleRecoveryExecutionStatus.UnsupportedPlan, null, [.. diagnostics, .. validation]);
        diagnostics.AddRange(validation);

        if (plan.HoleKind == HoleKind.Through)
        {
            if (plan.EntryFeature != HoleEntryFeatureKind.Plain || plan.ExitFeature != HoleExitFeatureKind.Plain ||
                !ThroughHoleRecoveryPlanAdapter.TryConvert(plan, out var through) || through is null)
                return new(HoleRecoveryExecutionStatus.UnsupportedPlan, null, [.. diagnostics, "Expected a plain through hole."]);

            var emitted = ThroughHoleRecoveryExecutor.Execute(through);
            return new(emitted.Status == ThroughHoleRecoveryExecutionStatus.Succeeded
                ? HoleRecoveryExecutionStatus.Succeeded : HoleRecoveryExecutionStatus.UnsupportedPlan,
                emitted.Body, [.. diagnostics, .. emitted.Diagnostics]);
        }

        if (!AirProfileStackExtrudeAdapter.TryToProfileStackSpec(air, out var spec, out var conversion) || spec is null)
            return new(HoleRecoveryExecutionStatus.UnsupportedPlan, null, [.. diagnostics, .. conversion]);
        diagnostics.AddRange(conversion);
        diagnostics.Add($"{plan.HoleKind.ToString().ToLowerInvariant()} executor route: profile-stack-extrude");
        var result = ProfileStackExtrudeExecutor.Execute(spec);
        diagnostics.AddRange(result.Diagnostics);
        if (result.Status != ProfileStackExtrudeExecutionStatus.Succeeded || result.Body is null)
            return new(HoleRecoveryExecutionStatus.UnsupportedPlan, null, diagnostics);

        // Axial levels are already in world coordinates. The cross section is host-local.
        var xy = new Vector3D(plan.HostTranslation.X, plan.HostTranslation.Y, 0);
        return new(HoleRecoveryExecutionStatus.Succeeded, FirmamentPrimitiveExecutionTranslation.TranslateBody(result.Body, xy), diagnostics);
    }
}
