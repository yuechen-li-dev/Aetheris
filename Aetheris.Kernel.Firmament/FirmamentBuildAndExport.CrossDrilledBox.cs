using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    private static KernelResult<FirmamentStepExportResult>? TryExportV2CrossDrilledBox(FirmamentV2Document document)
    {
        if (BoxHoleStock(document) is not { } host || document.ModifyBlocks!.Any(m => m.Regions.Count != 0))
            return null;
        var features = FirmamentV2SemanticHoleLowering.LowerSemanticHoles(document);
        if (!IsCrossDrilledBox(features)) return null;
        // Holes that go wholly into each other, or that meet as a tee, are bored one after the other.
        var crossed = ExportCrossDrilledBox(document, host.Stock, host.Box, features);
        return crossed.IsSuccess || TryExportV2BoredBox(document) is not { } bored ? crossed : bored;
    }

    private static bool IsCrossDrilledBox(IReadOnlyList<AirHoleFeature> features) =>
        features.Any(feature => double.Abs(feature.Axis.Direction.Z) < 0.5d)
            && features.Select(feature => PrincipalDirection(feature.Axis.Direction)).Distinct().Count() is 2 or 3
            && features.All(feature => feature is { Stack.Kind: AirHoleStackKind.SimpleShaft,
                EndCondition: AirHoleEndCondition.ThroughAll, Placement: AirFaceLocalHolePlacement });

    private static KernelResult<FirmamentStepExportResult> ExportCrossDrilledBox(FirmamentV2Document document,
        FirmamentV2SolidBinding targetSolid, FirmamentV2BoxRecord box, IReadOnlyList<AirHoleFeature> features)
    {
        const double Tolerance = 1e-9;
        var halfWidth = box.Size[0] / 2d;
        var halfDepth = box.Size[1] / 2d;
        var stock = new BoundaryBox(new(-halfWidth, -halfDepth, 0d), new(halfWidth, halfDepth, box.Size[2]));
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
                return SemanticHoleFailure([$"firmament-cross-drill-stock-clearance: The wall of '{feature.FeatureId}' must clear all faces other than its entry and exit."]);
            holes.Add((feature.FeatureId, new(center, axis, radius, from, to)));

            bool Inside(double value, double min, double max) => value - radius > min + Tolerance && value + radius < max - Tolerance;
        }
        var name = features[0].TargetBodyId ?? "semantic-hole-host";
        var plan = BoundaryComposePlanner.PlanCrossDrilledBox(name, stock, holes);
        if (!plan.IsSuccess) return SemanticHoleFailure(plan.Diagnostics.Select(item => item.Source + ": " + item.Message).ToArray());
        var built = BoundaryComposeMaterializer.Build(plan.Value);
        if (!built.IsSuccess) return SemanticHoleFailure(built.Diagnostics.Select(item => item.Message).ToArray());
        var (body, topology) = built.Value;
        var walls = topology.Descendants.Where(item => item.Face is not null && item.SourceStableId?.StartsWith("hole:", StringComparison.Ordinal) == true)
            .Select(item => item with { Role = SemanticTopologyRole.HoleWallFace, ParentStableId = item.SourceStableId![5..] }).ToArray();
        var bottom = topology.Descendants.Single(item => item.StableId == "Bottom").Face!.Value;
        var top = topology.Descendants.Single(item => item.StableId == "Top").Face!.Value;
        var correspondence = new SemanticTopologyCorrespondence(name,
            [.. walls, .. BoxConstructionCorrespondence.RetainedCaps(name, bottom, top, body)],
            ["HoleAIR", "BoundaryCompose", "CrossDrilledBox"]);
        return ExportBoxHoleBody(document, targetSolid, box, features, body, correspondence,
            "boundary-compose-cross-drill", "BoundaryCompose", "CrossDrilledBox");
    }

    private static Direction3D PrincipalDirection(Direction3D direction) => Direction3D.Create(new(
        double.Abs(direction.X), double.Abs(direction.Y), double.Abs(direction.Z)));
}
