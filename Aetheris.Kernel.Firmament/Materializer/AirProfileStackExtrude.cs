namespace Aetheris.Kernel.Firmament.Materializer;

public sealed record AirRectangleProfile(double Width, double Height);

public sealed record AirCenteredCircleLoop(double Radius, double? TopRadius = null);
public enum AirProfileStackLayerKind
{
    Unsupported = 0,
    SolidInterval = 1,
    CircularCutInterval = 2
}

public sealed record AirProfileRegion2D(
    AirRectangleProfile Outer,
    AirCenteredCircleLoop? InnerCircle,
    AirProfileStackLayerKind LayerKind,
    string Role,
    IReadOnlyList<string> Diagnostics);

public sealed record AirProfileStackLayer(
    double ZMin,
    double ZMax,
    AirProfileRegion2D Region,
    string Role,
    IReadOnlyList<string> Diagnostics);

public sealed record AirProfileStackExtrude(
    IReadOnlyList<AirProfileStackLayer> Layers,
    double GlobalZMin,
    double GlobalZMax,
    IReadOnlyList<string> Provenance,
    IReadOnlyList<string> Diagnostics,
    double CenterX = 0,
    double CenterY = 0);

public static class AirProfileStackExtrudeAdapter
{
    public static bool TryFromProfileStackSpec(ProfileStackExtrudeSpec spec, out AirProfileStackExtrude? air, out IReadOnlyList<string> diagnostics)
    {
        var d = new List<string> { "air-profile-stack adapter started.", "air-profile-stack-extrude", "air-converted-from-profile-stack-spec" };
        air = null;

        if (spec.Layers.Any(l => l.TopInnerCircleRadius.HasValue && !l.InnerCircleRadius.HasValue))
        {
            diagnostics = ["air-validation-failed-missing-bottom-radius"];
            return false;
        }

        var layers = spec.Layers.Select((l, i) => new AirProfileStackLayer(
            l.ZMin,
            l.ZMax,
            new AirProfileRegion2D(new AirRectangleProfile(spec.Width, spec.Depth),
                l.InnerCircleRadius is { } radius ? new AirCenteredCircleLoop(radius, l.TopInnerCircleRadius) : null,
                l.InnerCircleRadius.HasValue ? AirProfileStackLayerKind.CircularCutInterval : AirProfileStackLayerKind.SolidInterval,
                l.Role, l.Diagnostics),
            l.Role,
            [.. l.Diagnostics, $"air-layer-index={i}"])).ToArray();

        var model = new AirProfileStackExtrude(layers, spec.ZMin, spec.ZMax, ["source:ProfileStackExtrudeSpec"], [.. spec.Diagnostics, .. d], spec.CenterX, spec.CenterY);
        if (!TryValidate(model, out var issues))
        {
            diagnostics = [.. d, .. issues];
            return false;
        }

        air = model;
        diagnostics = d;
        return true;
    }

    public static bool TryFromHoleRecoveryPlan(HoleRecoveryPlan plan, out AirProfileStackExtrude? air, out IReadOnlyList<string> diagnostics)
    {
        var d = new List<string> { "air-profile-stack adapter started.", "air-profile-stack-extrude", "air-converted-from-hole-plan" };
        air = null;

        if (!ProfileStackExtrudePlanAdapter.TryFromHoleRecoveryPlan(plan, out var spec, out var profileDiagnostics) || spec is null)
        {
            diagnostics = [.. d, .. profileDiagnostics];
            return false;
        }

        if (!TryFromProfileStackSpec(spec, out var converted, out var specDiagnostics) || converted is null)
        {
            diagnostics = [.. d, .. profileDiagnostics, .. specDiagnostics];
            return false;
        }

        air = converted with { Provenance = ["source:HoleRecoveryPlan", "normalized:ProfileStackExtrudeSpec"], Diagnostics = [.. converted.Diagnostics, .. profileDiagnostics] };
        diagnostics = [.. d, .. profileDiagnostics, .. specDiagnostics];
        return true;
    }

    public static bool TryToProfileStackSpec(AirProfileStackExtrude air, out ProfileStackExtrudeSpec? spec, out IReadOnlyList<string> diagnostics)
    {
        var d = new List<string> { "air-to-profile-stack-executor" };
        spec = null;
        if (!TryValidate(air, out var issues))
        {
            diagnostics = [.. d, .. issues];
            return false;
        }

        var ordered = air.Layers.OrderBy(l => l.ZMin).ToArray();
        spec = new ProfileStackExtrudeSpec(
            ordered[0].Region.Outer.Width,
            ordered[0].Region.Outer.Height,
            air.GlobalZMin,
            air.GlobalZMax,
            ordered.Select(l => new ProfileStackLayer(l.ZMin, l.ZMax, l.Region.InnerCircle?.Radius,
                l.Role, l.Diagnostics, l.Region.InnerCircle?.TopRadius)).ToArray(),
            [.. air.Diagnostics, .. d], air.CenterX, air.CenterY);
        diagnostics = d;
        return true;
    }

    public static bool TryValidate(AirProfileStackExtrude air, out IReadOnlyList<string> diagnostics)
    {
        var d = new List<string>();
        var tol = 1e-9;
        var ordered = air.Layers.OrderBy(l => l.ZMin).ToArray();
        if (!double.IsFinite(air.CenterX) || !double.IsFinite(air.CenterY))
            d.Add("air-validation-failed-invalid-center");
        if (ordered.Length == 0 || !double.IsFinite(air.GlobalZMax - air.GlobalZMin) || air.GlobalZMax - air.GlobalZMin <= tol)
        {
            diagnostics = ["air-validation-failed-empty-or-global-z"];
            return false;
        }

        for (var i = 0; i < ordered.Length; i++)
        {
            var l = ordered[i];
            if (!double.IsFinite(l.ZMax - l.ZMin) || l.ZMax - l.ZMin <= tol) d.Add($"air-validation-failed-non-positive-span[{i}]");
            if (l.ZMin < air.GlobalZMin - tol || l.ZMax > air.GlobalZMax + tol) d.Add($"air-validation-failed-outside-global[{i}]");
            if (l.Region.Outer != ordered[0].Region.Outer) d.Add($"air-validation-failed-varying-host[{i}]");
            if (!double.IsFinite(l.Region.Outer.Width) || !double.IsFinite(l.Region.Outer.Height) ||
                l.Region.Outer.Width <= tol || l.Region.Outer.Height <= tol) d.Add($"air-validation-failed-invalid-outer-rect[{i}]");
            if (l.Region.LayerKind == AirProfileStackLayerKind.CircularCutInterval)
            {
                if (l.Region.InnerCircle is null) d.Add($"air-validation-failed-missing-inner-loop[{i}]");
                else if (!double.IsFinite(l.Region.InnerCircle.Radius) || l.Region.InnerCircle.Radius <= tol ||
                    l.Region.InnerCircle.TopRadius is { } top && (!double.IsFinite(top) || top <= tol)) d.Add($"air-validation-failed-invalid-inner-radius[{i}]");
            }
            else if (l.Region.LayerKind == AirProfileStackLayerKind.SolidInterval && l.Region.InnerCircle is not null)
            {
                d.Add($"air-validation-failed-solid-interval-has-inner-loop[{i}]");
            }
            else if (l.Region.LayerKind != AirProfileStackLayerKind.SolidInterval)
            {
                d.Add($"air-validation-failed-unsupported-layer-kind[{i}]");
            }
            if (i > 0 && Math.Abs(ordered[i - 1].ZMax - l.ZMin) > tol) d.Add($"air-validation-failed-non-contiguous[{i - 1}->{i}]");
        }

        if (Math.Abs(ordered[0].ZMin - air.GlobalZMin) > tol || Math.Abs(ordered[^1].ZMax - air.GlobalZMax) > tol) d.Add("air-validation-failed-global-bounds-mismatch");
        diagnostics = d;
        return d.Count == 0;
    }
}
