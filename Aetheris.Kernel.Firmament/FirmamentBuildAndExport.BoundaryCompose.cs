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
        return KernelResult<FirmamentStepExportResult>.Success(new(step.Value, modelName, 0, "boundary-compose", "compose")
        {
            RuntimeBody = body,
            RuntimeBodySourceName = plan.Name,
            RuntimeCorrespondence = correspondence,
            MaterializedFeatures = plan.PocketName is { } pocket
                ? [new(plan.Name, "Pocket", pocket)]
                : plan.Faces.Select(face => face.AuthoredName ?? face.Name).Distinct(StringComparer.Ordinal)
                    .Select(name => new FirmamentFeatureReceipt(plan.Name, "Face", name)).ToArray(),
        });
    }
}
