using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;
using Materializer = Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Firmament.FrictionLab.CIRLab;

public sealed record ProfileStackLayer(double ZMin, double ZMax, double? InnerCircleRadius, string RoleName);
public sealed record ProfileStackExtrudeSpec(double Width, double Depth, double ZMin, double ZMax, IReadOnlyList<ProfileStackLayer> Layers, string ScenarioName);
public sealed record ProfileStackScenarioResult(string Scenario, bool Success, string Status, BrepBody? Body, IReadOnlyList<string> Diagnostics, IReadOnlyList<string> SemanticRoles, IReadOnlyList<string> StepMarkers, bool HasBrepWithVoids, int FaceCount);
public sealed record ProfileStackExtrudeLabResult(IReadOnlyList<ProfileStackScenarioResult> Scenarios, string Recommendation, IReadOnlyList<string> BoundaryNotes);

public static class ProfileStackExtrudeLab
{
    public static ProfileStackExtrudeLabResult Run()
    {
        var scenarios = new[] { BuildStepped(), BuildThrough(), BuildBlind(), BuildCounterbore() }.Select(RunScenario).ToArray();
        return new(scenarios, scenarios.Any(s => s.Success) ? "profile-stack-extrude-feasible-for-coaxial-z-hole-family" : "blocked-needs-topology-builder", [
            "applies: axis-aligned coaxial hole families (through/blind/counterbore/stepped).",
            "possible extension: multi-hole and slot/keyway via 2D region stacks.",
            "does-not-solve: oblique/cross-axis interactions, non-sweep topology, generalized 3D intersections.",
            "refuse non-sweepable or interacting solids."
        ]);
    }

    private static ProfileStackScenarioResult RunScenario(ProfileStackExtrudeSpec spec)
    {
        var diagnostics = new List<string> { $"scenario:{spec.ScenarioName}" };
        var layers = spec.Layers.Select(l => new Materializer.ProfileStackLayer(
            l.ZMin, l.ZMax, l.InnerCircleRadius, l.RoleName, [])).ToArray();
        var built = ProfileStackExtrudeExecutor.Execute(new(spec.Width, spec.Depth, spec.ZMin, spec.ZMax, layers, []));
        diagnostics.AddRange(built.Diagnostics);
        if (built.Body is null)
            return new(spec.ScenarioName, false, $"blocker:{built.Status}", null, diagnostics, [], [], false, 0);

        var roles = DescribeLayers(spec);
        var step = Step242Exporter.ExportBody(built.Body);
        var text = step.IsSuccess ? step.Value : string.Empty;
        var markers = new[] { "ISO-10303-21", "MANIFOLD_SOLID_BREP", "ADVANCED_FACE", "CYLINDRICAL_SURFACE" }.Where(m => text.Contains(m, StringComparison.Ordinal)).ToArray();
        return new(spec.ScenarioName, step.IsSuccess, step.IsSuccess ? "success" : "blocker:step-export-failed", built.Body,
            diagnostics, roles, markers, text.Contains("BREP_WITH_VOIDS", StringComparison.Ordinal), built.Body.Topology.Faces.Count());
    }

    private static List<string> DescribeLayers(ProfileStackExtrudeSpec spec)
    {
        var roles = new List<string> { "TopCap", "BottomCap", "OuterWall_PosX", "OuterWall_NegX", "OuterWall_PosY", "OuterWall_NegY" };
        var layers = spec.Layers.OrderBy(l => l.ZMin).ToArray();
        for (var i = 0; i < layers.Length; i++)
        {
            var l = layers[i];
            if (l.InnerCircleRadius is null || l.InnerCircleRadius <= 0) continue;
            roles.Add($"InnerWall_Radius{l.InnerCircleRadius.Value:0.###}");
            var previousRadius = i > 0 ? layers[i - 1].InnerCircleRadius : null;
            if (previousRadius is { } previous && Math.Abs(previous - l.InnerCircleRadius.Value) > 1e-9)
                roles.Add($"Shoulder_R{previous:0.###}_To_R{l.InnerCircleRadius.Value:0.###}");
            if (i > 0 && previousRadius is null) roles.Add("BlindBottomCap");
        }

        return roles;
    }

    private static ProfileStackExtrudeSpec BuildStepped() => new(30,30,-10,10,[new(-10,2,2,"small"),new(2,6,3,"medium"),new(6,10,4,"large")],"stepped-hole");
    private static ProfileStackExtrudeSpec BuildThrough() => new(30,30,-10,10,[new(-10,10,2,"through")],"through-hole");
    private static ProfileStackExtrudeSpec BuildBlind() => new(30,30,-10,10,[new(-10,2,null,"solid"),new(2,10,2,"blind")],"blind-hole");
    private static ProfileStackExtrudeSpec BuildCounterbore() => new(30,30,-10,10,[new(-10,6,2,"through"),new(6,10,4,"counterbore")],"counterbore");
}
