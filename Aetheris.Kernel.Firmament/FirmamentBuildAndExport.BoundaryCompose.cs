using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    private static KernelResult<FirmamentStepExportResult> ExportBoundaryComposition(BoundaryComposePlan plan, string modelName)
    {
        var built = BoundaryComposeMaterializer.Build(plan);
        if (!built.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(built.Diagnostics);
        var (body, correspondence) = built.Value;
        var step = Step242Exporter.ExportBody(body, new Step242ExportOptions
        {
            ProductName = plan.Name,
            HeaderMetadata = plan.Pinched ? Step242HeaderMetadata.Deterministic with
            {
                Description = "Aetheris benchmark only: explicitly pinched boundary, non-manifold at a vertex"
            } : Step242HeaderMetadata.Deterministic,
            BrepExportPreflightMode = BrepExportPreflightMode.Enforce,
        });
        if (!step.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(step.Diagnostics);
        IReadOnlyList<FirmamentFeatureReceipt> receipts = plan.PocketName is { } pocket
            ? FirmamentFeatureAccounting.Receipts(plan.Name, "Pocket", pocket)
            : plan.PathFinishes is { } pathFinishes
            ? pathFinishes.SelectMany(finish => FirmamentFeatureAccounting.Receipts(plan.Name, finish.Kind, finish.Name)).ToArray()
            : FirmamentFeatureAccounting.Receipts(plan.Name, "Face",
                plan.Meridian is { } meridian
                    ? meridian.Spans.Select(span => span.Name).OfType<string>().Where(name => name != plan.RimFinish).ToArray()
                    : plan.Faces.Where(face => face.Name != plan.RimFinish)
                        .Select(face => face.AuthoredName ?? face.Name).ToArray());
        if (plan.RimFinish is { } finish)
            receipts = [.. receipts, new(plan.Name, "EdgeFinish", finish)];
        return KernelResult<FirmamentStepExportResult>.Success(new(step.Value, modelName, 0, "boundary-compose", "compose")
        {
            RuntimeBody = body,
            RuntimeBodySourceName = plan.Name,
            RuntimeCorrespondence = correspondence,
            MaterializedFeatures = receipts,
        });
    }
}
