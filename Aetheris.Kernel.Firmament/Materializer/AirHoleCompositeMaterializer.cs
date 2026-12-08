using Aetheris.Kernel.Core.Brep.Boolean;
using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Materializer;

internal sealed record AirHoleCompositeMaterializationResult(
    bool Succeeded,
    BrepBody? Body,
    IReadOnlyList<AirHoleSimpleShaftMaterializationPlan> Plans,
    IReadOnlyList<string> Diagnostics,
    SemanticTopologyCorrespondence? Correspondence = null);

internal static class AirHoleCompositeMaterializer
{
    private const double Tolerance = 1e-9;

    public static AirHoleCompositeMaterializationResult Execute(IReadOnlyList<AirHoleFeature> features, AirHoleSimpleShaftHost host)
    {
        var diagnostics = new List<string> { "air-hole-x4 composite semantic hole planner started." };
        if (features.Count == 0)
        {
            diagnostics.Add("air-hole-x4 rejected: composite materialization requires at least one semantic AirHoleFeature.");
            return new(false, null, [], diagnostics);
        }
        if (features.Count > 1 && features.FirstOrDefault(feature => feature.Termination is AirHoleTermination.DrillPoint) is { } drilled)
        {
            diagnostics.Add($"firmament-v2-hole-drill-point-composition: Hole '{drilled.FeatureId}' has a drill point. Keep it as the only hole on this block, set its End to Through all, or use Termination: Flat for a flat-bottom hole.");
            return new(false, null, [], diagnostics);
        }
        if (features.Any(feature => double.Abs(feature.Axis.Direction.Z) < 0.5d)
            && features.Select(feature => PrincipalDirection(feature.Axis.Direction)).Distinct().Count() is 2 or 3
            && features.All(feature => feature is { Stack.Kind: AirHoleStackKind.SimpleShaft,
                EndCondition: AirHoleEndCondition.ThroughAll, Placement: AirFaceLocalHolePlacement }))
            return ExecuteCrossDrilledBox(features, host);

        // Classify every hole before planning any: one tangent hole rejects the set with its own reason, and one hole
        // that breaks out moves the whole set onto the section-stack route, which resolves all of them together.
        var footprints = features.Select(f => (Feature: f, Footprint: AirHoleFootprint.Classify(f, host, AirHoleSimpleShaftMaterializer.FootprintTolerance))).ToArray();
        if (footprints.FirstOrDefault(x => x.Footprint.Contact is AirHoleFootprintContact.Tangent or AirHoleFootprintContact.Misses) is { Feature: not null } blocked)
        {
            diagnostics.Add("rejected: " + blocked.Footprint.Explain(blocked.Feature));
            return new(false, null, [], diagnostics);
        }
        if (footprints.Any(x => x.Footprint.Contact == AirHoleFootprintContact.Breakout))
        {
            var breakout = AirHoleBreakoutMaterializer.Execute(features, host);
            diagnostics.AddRange(breakout.Diagnostics);
            return new(breakout.Succeeded, breakout.Body, [], diagnostics, breakout.Correspondence);
        }

        var plans = new List<AirHoleSimpleShaftMaterializationPlan>(features.Count);
        foreach (var feature in features)
        {
            var planResult = AirHoleSimpleShaftMaterializer.TryCreatePlan(feature, host);
            diagnostics.AddRange(planResult.Diagnostics.Select(d => $"{feature.FeatureId}: {d}"));
            if (!planResult.Succeeded || planResult.Plan is null)
            {
                diagnostics.Add($"air-hole-x4 rejected: semantic feature {feature.FeatureId} cannot enter bounded composite materialization.");
                return new(false, null, plans, diagnostics);
            }

            if (planResult.Plan.StackKind != AirHoleStackKind.SimpleShaft)
            {
                diagnostics.Add($"air-hole-x4 rejected: composite materialization is limited to circular shaft holes for STEP-V2-X4; feature {feature.FeatureId} is {planResult.Plan.StackKind}.");
                return new(false, null, plans, diagnostics);
            }

            plans.Add(planResult.Plan);
        }

        var zAxis = Direction3D.Create(new Vector3D(0, 0, 1));
        var xAxis = Direction3D.Create(new Vector3D(1, 0, 0));
        var extents = new AxisAlignedBoxExtents(-host.Width / 2d, host.Width / 2d, -host.Depth / 2d, host.Depth / 2d, host.ZMin, host.ZMax);
        var composition = new SafeBooleanComposition(extents, [], SafeBooleanRootDescriptor.FromBox(extents));

        foreach (var plan in plans)
        {
            var span = plan.CutZMin <= host.ZMin + Tolerance && plan.CutZMax >= host.ZMax - Tolerance
                ? SupportedBooleanHoleSpanKind.Through
                : (Math.Abs(plan.CutZMax - host.ZMax) < Tolerance ? SupportedBooleanHoleSpanKind.BlindFromTop : SupportedBooleanHoleSpanKind.BlindFromBottom);
            var cylinder = new RecognizedCylinder(new Point3D(plan.CenterU, plan.CenterV, 0), zAxis, plan.Radius, plan.CutZMin, plan.CutZMax);
            var surface = new AnalyticSurface(AnalyticSurfaceKind.Cylinder, Cylinder: cylinder);
            if (!BrepBooleanSafeCompositionGraphValidator.TryValidateNextSubtract(composition, surface, ToleranceContext.Default, out var updated, out var diagnostic, plan.SemanticFeatureId))
            {
                diagnostics.Add("firmament-v2-semantic-hole-overlap: " + (diagnostic?.Message ?? $"feature {plan.SemanticFeatureId} overlaps or conflicts with a previously accepted semantic hole."));
                return new(false, null, plans, diagnostics);
            }

            // Preserve the end-condition span chosen by AirHoleFeature planning while using the graph validator's narrow same-axis interference policy.
            var last = updated.Holes[^1] with { SpanKind = span, StartZ = plan.CutZMin, EndZ = plan.CutZMax };
            composition = updated with { Holes = [.. updated.Holes.Take(updated.Holes.Count - 1), last] };
            diagnostics.Add($"air-hole-x4 accepted semantic feature {plan.SemanticFeatureId} center=({plan.CenterU:0.###},{plan.CenterV:0.###}) radius={plan.Radius:0.###}.");
        }

        var wallFaces = new Dictionary<string, FaceId>(StringComparer.Ordinal);
        var hostFaces = new Dictionary<string, FaceId>(StringComparer.Ordinal);
        var duplicateWallOrigin = false;
        var built = BrepBooleanBoxCylinderHoleBuilder.BuildComposition(composition, ToleranceContext.Default,
            (featureId, faceId) => { if (!wallFaces.TryAdd(featureId, faceId)) duplicateWallOrigin = true; },
            (role, faceId) => hostFaces.Add(role, faceId));
        if (!built.IsSuccess || built.Value is null)
        {
            diagnostics.Add("air-hole-x4 composite BRep build failed.");
            diagnostics.AddRange(built.Diagnostics.Select(d => d.Message));
            return new(false, null, plans, diagnostics);
        }

        if (duplicateWallOrigin || wallFaces.Count != plans.Count || plans.Any(plan => !wallFaces.ContainsKey(plan.SemanticFeatureId)))
        {
            diagnostics.Add("firmament-v2-hole-wall-role-unavailable: composite construction did not emit one wall role per semantic Hole.");
            return new(false, null, plans, diagnostics);
        }
        var descendants = plans.Select(plan => new SemanticTopologyDescendant(
            $"material:hole:{plan.SemanticFeatureId}:wall", "Face", SemanticTopologyRole.HoleWallFace,
            $"hole:{plan.SemanticFeatureId}", Face: wallFaces[plan.SemanticFeatureId], ParentStableId: plan.SemanticFeatureId,
            Addressability: SemanticTopologyAddressability.DerivedStable)).ToArray();
        var hostId = plans[0].SemanticFeature.TargetBodyId ?? "semantic-hole-host";
        var retained = hostFaces.TryGetValue("-Z", out var bottom) && hostFaces.TryGetValue("+Z", out var top)
            ? BoxConstructionCorrespondence.RetainedCaps(hostId, bottom, top, built.Value) : [];
        var correspondence = new SemanticTopologyCorrespondence(hostId,
            [.. descendants, .. retained], ["HoleAIR", "AirHoleCompositeMaterializer", "BrepBooleanBoxCylinderHoleBuilder", "RetainedBoxCaps"]);
        diagnostics.Add("air-hole-x4 composite materialization succeeded through semantic AirHoleFeature plans and safe boolean AP242 BRep composition.");
        return new(true, built.Value, plans, diagnostics, correspondence);
    }

    private static AirHoleCompositeMaterializationResult ExecuteCrossDrilledBox(IReadOnlyList<AirHoleFeature> features,
        AirHoleSimpleShaftHost host)
    {
        var stock = new BoundaryBox(new(-host.Width / 2d, -host.Depth / 2d, host.ZMin), new(host.Width / 2d, host.Depth / 2d, host.ZMax));
        var holes = new List<(string Name, BoundaryCylinder Bore)>(features.Count);
        foreach (var feature in features)
        {
            var axis = PrincipalDirection(feature.Axis.Direction);
            var u = feature.Placement.U;
            var v = feature.Placement.V;
            var radius = feature.Shaft.Radius;
            var (center, from, to, clear) = axis.X > 0.5d
                ? (new Point3D(0d, u, v), stock.Min.X, stock.Max.X, Inside(u, stock.Min.Y, stock.Max.Y) && Inside(v, stock.Min.Z, stock.Max.Z))
                : axis.Y > 0.5d
                    ? (new Point3D(u, 0d, v), stock.Min.Y, stock.Max.Y, Inside(u, stock.Min.X, stock.Max.X) && Inside(v, stock.Min.Z, stock.Max.Z))
                    : (new Point3D(u, v, 0d), stock.Min.Z, stock.Max.Z, Inside(u, stock.Min.X, stock.Max.X) && Inside(v, stock.Min.Y, stock.Max.Y));
            if (!clear)
                return new(false, null, [], [$"firmament-cross-drill-stock-clearance: The wall of '{feature.FeatureId}' must clear all faces other than its entry and exit."]);
            holes.Add((feature.FeatureId, new(center, axis, radius, from, to)));

            bool Inside(double value, double min, double max) => value - radius > min + Tolerance && value + radius < max - Tolerance;
        }
        var name = features[0].TargetBodyId ?? "semantic-hole-host";
        var plan = BoundaryComposePlanner.PlanCrossDrilledBox(name, stock, holes);
        if (!plan.IsSuccess) return new(false, null, [], plan.Diagnostics.Select(item => item.Source + ": " + item.Message).ToArray());
        var built = BoundaryComposeMaterializer.Build(plan.Value);
        if (!built.IsSuccess) return new(false, null, [], built.Diagnostics.Select(item => item.Message).ToArray());
        var (body, topology) = built.Value;
        var walls = topology.Descendants.Where(item => item.Face is not null && item.SourceStableId?.StartsWith("hole:", StringComparison.Ordinal) == true)
            .Select(item => item with { Role = SemanticTopologyRole.HoleWallFace, ParentStableId = item.SourceStableId![5..] }).ToArray();
        var bottom = topology.Descendants.Single(item => item.StableId == "Bottom").Face!.Value;
        var top = topology.Descendants.Single(item => item.StableId == "Top").Face!.Value;
        var correspondence = new SemanticTopologyCorrespondence(name,
            [.. walls, .. BoxConstructionCorrespondence.RetainedCaps(name, bottom, top, body)],
            ["HoleAIR", "BoundaryCompose", "CrossDrilledBox"]);
        return new(true, body, [], ["Cross-drilled box materialized with shared polynomial trims on analytic cylinder walls."], correspondence);
    }

    private static Direction3D PrincipalDirection(Direction3D direction) => Direction3D.Create(new(
        double.Abs(direction.X), double.Abs(direction.Y), double.Abs(direction.Z)));
}
