using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Numerics;

namespace Aetheris.Kernel.Firmament.Materializer;

public enum ProfileStackExtrudeExecutionStatus
{
    Succeeded,
    InvalidProfileStack,
    UnsupportedProfileShape,
    CompositionBuildFailed,
    Failed
}

public sealed record ProfileStackLayer(
    double ZMin,
    double ZMax,
    double? InnerCircleRadius,
    string Role,
    IReadOnlyList<string> Diagnostics,
    double? TopInnerCircleRadius = null);

public sealed record ProfileStackExtrudeSpec(
    double Width,
    double Depth,
    double ZMin,
    double ZMax,
    IReadOnlyList<ProfileStackLayer> Layers,
    IReadOnlyList<string> Diagnostics,
    double CenterX = 0d,
    double CenterY = 0d);

public sealed record ProfileStackExtrudeExecutionResult(
    ProfileStackExtrudeExecutionStatus Status,
    BrepBody? Body,
    IReadOnlyList<string> Diagnostics);

public static class ProfileStackExtrudeExecutor
{
    public static ProfileStackExtrudeExecutionResult Execute(ProfileStackExtrudeSpec spec)
    {
        var diagnostics = new List<string> { "profile-stack executor started." };
        diagnostics.AddRange(spec.Diagnostics);
        if (!TryValidate(spec, diagnostics, out var orderedLayers))
        {
            return new(ProfileStackExtrudeExecutionStatus.InvalidProfileStack, null, diagnostics);
        }

        diagnostics.Add($"profile-stack layer-count={orderedLayers.Count}.");
        for (var i = 0; i < orderedLayers.Count; i++)
        {
            var l = orderedLayers[i];
            diagnostics.Add($"profile-stack layer[{i}] role={l.Role} zMin={l.ZMin:0.###} zMax={l.ZMax:0.###} radius={(l.InnerCircleRadius?.ToString("0.###") ?? "none") } topRadius={(l.TopInnerCircleRadius?.ToString("0.###") ?? "same")}.");
        }

        if (orderedLayers.All(l => !l.InnerCircleRadius.HasValue))
        {
            diagnostics.Add("profile-stack unsupported-shape: no cut intervals were provided.");
            return new(ProfileStackExtrudeExecutionStatus.UnsupportedProfileShape, null, diagnostics);
        }

        var sections = new HoleSectionProfiles("profile-stack", "HoleRecovery");
        var profiles = new Dictionary<string, ResolvedProfile2D>(StringComparer.Ordinal)
        {
            ["stock"] = sections.Profile("stock", "Stock", HoleSectionProfiles.Rectangle(spec.Width / 2, spec.Depth / 2))
        };
        var operations = new List<PrismaticProfileOperation>
        {
            new("Stock", PrismaticProfileIntent.Base, "stock", spec.ZMin, spec.ZMax, "Stock", "profile-stack:stock")
        };
        foreach (var layer in orderedLayers)
        {
            if (layer.InnerCircleRadius is not { } bottom) continue;
            var top = layer.TopInnerCircleRadius ?? bottom;
            var key = $"bore{operations.Count}";
            // Draft about the wide end. The same law works for either entry face.
            var large = Math.Max(bottom, top);
            profiles[key] = PrismaticProfileCompositionParser.CircleProfile(key, spec.CenterX, spec.CenterY, large, key, layer.Role);
            operations.Add(new(key, PrismaticProfileIntent.Remove, key, layer.ZMin, layer.ZMax, "Hole", layer.Role)
            {
                DraftRadians = Math.Atan2(Math.Abs(top - bottom), layer.ZMax - layer.ZMin),
                DraftNarrowsUpward = bottom > top
            });
        }

        diagnostics.Add("profile-stack composition build invoked.");
        diagnostics.Add("profile-stack executor route: no 3D subtract route used.");
        var levels = operations.SelectMany(o => new[] { o.From, o.To }).Distinct().Order().ToArray();
        var composition = new PrismaticProfileCompositionFeature("Body", "XY", "+Z",
            new PrismaticProfilePlacement("LegacyImplicitWorldXY", 0, 0, 0, "XY", "+Z", "+X", false),
            operations, levels, "profile-stack");
        var stack = PrismaticSectionStackCompiler.Normalize(new(composition, profiles, []), out var issues);
        diagnostics.AddRange(issues);
        if (stack is null) return new(ProfileStackExtrudeExecutionStatus.CompositionBuildFailed, null, diagnostics);
        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        diagnostics.AddRange(emitted.Diagnostics);
        if (emitted.Body is null) return new(ProfileStackExtrudeExecutionStatus.CompositionBuildFailed, null, diagnostics);
        diagnostics.Add("profile-stack composition build succeeded.");
        return new(ProfileStackExtrudeExecutionStatus.Succeeded, emitted.Body, diagnostics);
    }

    private static bool TryValidate(ProfileStackExtrudeSpec spec, List<string> diagnostics, out IReadOnlyList<ProfileStackLayer> orderedLayers)
    {
        orderedLayers = spec.Layers.OrderBy(l => l.ZMin).ToArray();
        var tolerance = ToleranceContext.Default.Linear;
        if (orderedLayers.Count == 0 || !double.IsFinite(spec.ZMax - spec.ZMin) || spec.ZMax - spec.ZMin <= tolerance ||
            !double.IsFinite(spec.Width) || !double.IsFinite(spec.Depth) || spec.Width <= tolerance || spec.Depth <= tolerance ||
            !double.IsFinite(spec.CenterX) || !double.IsFinite(spec.CenterY))
        {
            diagnostics.Add("profile-stack validation failed: empty layers, invalid host dimensions or invalid hole center.");
            return false;
        }

        for (var i = 0; i < orderedLayers.Count; i++)
        {
            var l = orderedLayers[i];
            diagnostics.AddRange(l.Diagnostics);
            if (l.InnerCircleRadius is { } bottom)
            {
                var top = l.TopInnerCircleRadius ?? bottom;
                var max = Math.Max(top, bottom);
                if (!double.IsFinite(max) || Math.Min(top, bottom) <= tolerance ||
                    Math.Abs(spec.CenterX) + max >= spec.Width / 2 - tolerance ||
                    Math.Abs(spec.CenterY) + max >= spec.Depth / 2 - tolerance)
                {
                    diagnostics.Add($"profile-stack validation failed: layer[{i}] needs positive radii and clearance from all side faces.");
                    return false;
                }
            }
            else if (l.TopInnerCircleRadius.HasValue)
            {
                diagnostics.Add($"profile-stack validation failed: layer[{i}] lacks a bottom radius.");
                return false;
            }
            if (!double.IsFinite(l.ZMax - l.ZMin) || l.ZMax - l.ZMin <= tolerance)
            {
                diagnostics.Add($"profile-stack validation failed: layer[{i}] has non-positive z-span.");
                return false;
            }

            if (l.ZMin < spec.ZMin - 1e-9 || l.ZMax > spec.ZMax + 1e-9)
            {
                diagnostics.Add($"profile-stack validation failed: layer[{i}] outside global z-span.");
                return false;
            }

            if (i > 0)
            {
                var prev = orderedLayers[i - 1];
                if (Math.Abs(prev.ZMax - l.ZMin) > 1e-9)
                {
                    diagnostics.Add($"profile-stack validation failed: non-contiguous layer ordering between [{i - 1}] and [{i}].");
                    return false;
                }
            }
        }

        if (orderedLayers[0].ZMin > spec.ZMin + 1e-9 || orderedLayers.Max(l => l.ZMax) < spec.ZMax - 1e-9)
        {
            diagnostics.Add("profile-stack validation failed: layers do not fully cover global z-span.");
            return false;
        }

        diagnostics.Add("profile-stack validation passed.");
        return true;
    }
}
