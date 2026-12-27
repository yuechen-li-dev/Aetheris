using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    private static KernelResult<FirmamentStepExportResult>? TryExportV2BoredBoxToNext(FirmamentV2Document document) =>
        (document.ModifyBlocks ?? []).Any(m => m.SemanticHoles.Any(h => h.EndCondition.Kind == FirmamentV2SemanticHoleEndKind.ThroughNext)) ? TryExportV2BoredBox(document) : null;

    /// <summary>A Box with holes in any of its faces, which may be blind and may open into each other.</summary>
    private static KernelResult<FirmamentStepExportResult>? TryExportV2BoredBox(FirmamentV2Document document)
    {
        if (BoxHoleStock(document) is not { } host || document.ModifyBlocks!.Any(m => m.Regions.Count != 0 || m.Perforations is { Count: > 0 })) return null;
        var declared = document.ModifyBlocks!.SelectMany(m => m.SemanticHoles).ToArray(); if (declared.Length == 0) return null;
        var features = FirmamentV2SemanticHoleLowering.LowerSemanticHoles(document); var (solid, box) = host; double w = box.Size[0] / 2, d = box.Size[1] / 2, h = box.Size[2];
        var stock = BoundaryComposeMaterializer.Build(BoundaryComposePlanner.PlanStock(solid.Name, new(new(-w, -d, 0), new(w, d, h))));
        if (!stock.IsSuccess) return SemanticHoleFailure(stock.Diagnostics.Select(i => i.Message).ToArray());
        var body = stock.Value.Body; var made = new List<SemanticTopologyDescendant>(); var owners = new Dictionary<FaceId, string>();

        foreach (var (feature, source) in features.Zip(declared).OrderBy(f => f.First.EndCondition is AirHoleEndCondition.ThroughNext).ThenByDescending(f => f.First.Shaft.Radius))
        {
            Point3D mouth; Vector3D axis, side; double u = feature.Placement.U, v = feature.Placement.V;
            if (feature.ConstructionPlanePlacement is { } plane) (mouth, axis, side) = (plane.WorldMouthCenter, plane.AxisZ.ToVector(), plane.AxisX.ToVector());
            else
            {
                // The entry face looks along the axis of the feature.
                var face = feature.Axis.Direction.ToVector(); axis = -face; side = double.Abs(face.Z) > 0.5 || double.Abs(face.Y) > 0.5 ? new(1, 0, 0) : new(0, 1, 0);
                mouth = double.Abs(face.X) > 0.5 ? new(face.X * w, u, v) : double.Abs(face.Y) > 0.5 ? new(u, face.Y * d, v) : new(u, v, face.Z > 0 ? h : 0);
            }
            double? point = feature.Termination is AirHoleTermination.DrillPoint tip ? tip.PointAngleDegrees * double.Pi / 180 : null;
            var (end, depth) = feature.EndCondition switch
            {
                AirHoleEndCondition.ThroughAll => (BoreEnd.ThroughAll, 0d), AirHoleEndCondition.ThroughNext => (BoreEnd.ThroughNext, 0),
                AirHoleEndCondition.TotalDepth t => (BoreEnd.Blind, t.Value - (point is { } a ? feature.Shaft.Radius / double.Tan(a / 2) : 0)),
                AirHoleEndCondition.ShaftDepth s => (BoreEnd.Blind, s.Value), AirHoleEndCondition.Depth s => (BoreEnd.Blind, s.Value), _ => throw new InvalidOperationException(),
            };
            var recess = feature.Stack.Components.Select(c => c switch
            {
                AirHoleCounterboreComponent b => new BoreRecess(b.Radius, b.Depth), AirHoleCountersinkComponent s => new BoreRecess(s.EntryRadius, 0, s.AngleDegrees * double.Pi / 180), _ => null,
            }).FirstOrDefault(r => r is not null);
            var cut = BrepBoreCut.Cut(body, new(mouth, Direction3D.Create(axis), Direction3D.Create(side), feature.Shaft.Radius, end, depth, end == BoreEnd.Blind ? point : null) { Recess = recess }, out var obstacle);
            if (!cut.IsSuccess)
                return SemanticHoleFailure([$"firmament-hole-bore: {feature.Name}: {string.Join(" ", cut.Diagnostics.Select(i => i.Message))}{(obstacle is { } at ? owners.TryGetValue(at, out var other) ? $" It meets the hole {other}." : " It meets an outer face of the Box." : "")}"], source.SourceSpan);
            body = cut.Value.Body; foreach (var wall in cut.Value.Walls) owners[wall] = feature.Name;
            made.AddRange(BoredFaceHoles.Descendants("hole:" + feature.FeatureId, cut.Value).Select(item => item with { ParentStableId = feature.FeatureId }));
        }
        FaceId Cap(string name) => stock.Value.Correspondence.Descendants.Single(item => item.StableId == name).Face!.Value;
        var correspondence = new SemanticTopologyCorrespondence(solid.Name, [.. made, .. BoxConstructionCorrespondence.RetainedCaps(solid.Name, Cap("Bottom"), Cap("Top"), body)], ["HoleAIR", "BrepBoreCut"]);
        return ExportBoxHoleBody(document, solid, box, features, body, correspondence, "bored-box", "BrepBoreCut", "BoredBox");
    }
}
