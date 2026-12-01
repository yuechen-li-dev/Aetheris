using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    private static KernelResult<FirmamentStepExportResult>? TryExportPairedBossRounds(string source,
        PrismaticProfileCompositionParseResult parsed, PrismaticSectionStackConstruction stack, FirmamentV2Document? document)
    {
        var feature = stack.Feature;
        var finishes = ProfileBoundaryChamferSourceBinder.FinishDeclarations(source).ToArray();
        if (finishes.Length != 2 || feature.Operations is not [var stock, var boss]
            || stock.Intent != PrismaticProfileIntent.Base || boss.Intent != PrismaticProfileIntent.Add
            || feature.Bosses is not [{ } authoredBoss] || authoredBoss.Name != boss.Name
            || feature.Hollow is not null || feature.FaceHoles.Count != 0 || feature.ConstructionPlaneBlindDrills is { Count: > 0 }
            || document?.PmiBlock?.Records.Count > 0 || document?.Pmi is { Count: > 0 }
            || stock.DraftRadians != 0d || boss.DraftRadians != 0d || stock.To != boss.From
            || !feature.Placement.TryResolveConstructionPlane(out var frame, out _) || frame is null
            || frame.Origin != Point3D.Origin || frame.AxisX != ConstructionPlane.WorldXY.AxisX || frame.AxisZ != ConstructionPlane.WorldXY.AxisZ
            || !parsed.Profiles.TryGetValue(boss.ProfileReference, out var bossProfile)
            || bossProfile.Loops is not [{ IsOuter: true, Segments: [{ Geometry: LineArcFullCircle2D circle }] }]
            || !parsed.Profiles.TryGetValue(stock.ProfileReference, out var stockProfile)
            || !TryRectangularStock(stockProfile, stock.From, stock.To, out var box))
            return null;

        var rounds = new Dictionary<ProfileBoundaryChamferSide, (string Name, double Radius)>();
        foreach (var finish in finishes)
        {
            if (!ProfileBoundaryChamferSourceBinder.TryBindFilletDeclaration(source, finish, bossProfile, feature.Name,
                    out var target, out var radius, out _, out _)
                || target?.ChainKind != ProfileBoundaryChamferChainKind.ClosedLoop
                || !rounds.TryAdd(target.Side, (finish.Name!.Text, radius)))
                return null;
        }
        var root = rounds[ProfileBoundaryChamferSide.Bottom];
        var rim = rounds[ProfileBoundaryChamferSide.Top];
        if (root.Name == rim.Name) return null;
        var planned = BoundaryComposePlanner.PlanPairedBossRounds(feature.Name, stock.Name, box, boss.Name, circle.Center,
            circle.Radius, boss.To, root, rim);
        if (!planned.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(planned.Diagnostics);
        var exported = ExportBoundaryComposition(planned.Value, document?.ModelName ?? feature.Name);
        if (!exported.IsSuccess) return exported;
        var value = exported.Value;
        return KernelResult<FirmamentStepExportResult>.Success(value with
        {
            MaterializedFeatures = FirmamentFeatureAccounting.Composition(stack, value.RuntimeCorrespondence)
                .Concat(FirmamentFeatureAccounting.Receipts(feature.Name, "EdgeFinish", root.Name, rim.Name)).ToArray(),
        });
    }

    private static bool TryRectangularStock(ResolvedProfile2D profile, double bottom, double top, out BoundaryBox box)
    {
        box = default;
        if (profile.Loops is not [{ IsOuter: true, Segments.Count: 4 } loop]) return false;
        var edges = loop.Segments.Select(segment => segment.Geometry).OfType<LineArcLineSegment2D>().ToArray();
        if (edges.Length != 4 || edges.Any(edge => edge.Start == edge.End
            || edge.Start.X != edge.End.X && edge.Start.Y != edge.End.Y)) return false;
        var corners = edges.Select(edge => edge.Start).Distinct().ToArray();
        var min = new Point3D(corners.Min(point => point.X), corners.Min(point => point.Y), bottom);
        var max = new Point3D(corners.Max(point => point.X), corners.Max(point => point.Y), top);
        if (corners.Length != 4 || !BoundaryBox.IsValid(min, max)
            || corners.Any(point => point.X != min.X && point.X != max.X || point.Y != min.Y && point.Y != max.Y))
            return false;
        box = new(min, max);
        return true;
    }
}
