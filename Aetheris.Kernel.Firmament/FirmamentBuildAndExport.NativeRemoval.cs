using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

public sealed record FirmamentNativeRemovalReport(string Name, string Kind, string Target,
    IReadOnlyList<int> RetiredFaces, int RetainedFaces)
{
    public string Phase { get; init; } = "BoundaryEdit";
    public IReadOnlyList<string> Targets { get; init; } = [Target];
}

public sealed record FirmamentNativeReplacementReport(string Body, string Feature, string From, string To)
{
    public string Phase => "BeforeMaterialization";
}

public static partial class FirmamentBuildAndExport
{
    private static KernelResult<FirmamentStepExportResult> ReportNativeEdit(
        NativeRemovalAuthoring.Request request, KernelResult<FirmamentStepExportResult> compiled)
    {
        if (!compiled.IsSuccess) return compiled;
        var result = compiled.Value;
        if (result.RuntimeBody is not { } body || result.RuntimeBodySourceName != request.Body)
            return KernelResult<FirmamentStepExportResult>.Failure([SchemaDiagnostic(
                $"firmament-native-{(request.IsReplacement ? "replacement" : "removal")}-rejected: The target must belong to the selected output body.")]);
        if (request.IsReplacement)
            return KernelResult<FirmamentStepExportResult>.Success(result with
            {
                NativeReplacement = new(request.Body, request.Target, "Hole<Countersink>", "Hole<Shaft>"),
            }, compiled.Diagnostics);
        return KernelResult<FirmamentStepExportResult>.Success(result with
        {
            NativeRemoval = new(request.Name, request.Kind, request.Target, [], body.Topology.Faces.Count())
                { Phase = "BeforeMaterialization", Targets = request.Targets },
        }, compiled.Diagnostics);
    }

    private static KernelResult<FirmamentStepExportResult> ExportNativeRoundRemoval(
        NativeRemovalAuthoring.Request request, KernelResult<FirmamentStepExportResult> before)
    {
        if (!before.IsSuccess) return before;
        var starting = before.Value;
        if (starting.RuntimeBody is not { } source || starting.RuntimeBodySourceName != request.Body)
            return Fail("The target must belong to the materialized starting body.");
        var document = starting.RuntimeAdmissionDocument;
        if (document?.Solids.Any(solid => solid.InlineStep is not null) == true)
            return Fail("Use the pinned InlineStep recognition workflow for imported STEP.");
        if (starting.RuntimeStepPmi is { Count: > 0 } || starting.GeneratedSemanticPmi.Count > 0
            || document?.Pmi is { Count: > 0 } || document?.PmiBlock?.Records.Count > 0)
            return Fail("PMI rebinding across a native removal is not qualified.");

        var correspondence = starting.RuntimeCorrespondence;
        var targets = (correspondence?.Descendants ?? [])
            .Where(item => item.Face.HasValue && item.Role == SemanticTopologyRole.ExtrusionSideFace
                && item.SourceStableId == request.Target)
            .Select(item => item.Face!.Value).Distinct().ToArray();
        if (targets is not [var target])
            return Fail("The target did not resolve to the required materialized faces.");

        try { source = BrepLocalEditValidation.PrepareNativeBoundary(source); }
        catch (ArgumentException error) { return Fail(error.Message); }
        var edited = BrepAnalyticFaceRemoval.RemoveBlockRound(source, target);
        if (!edited.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(edited.Diagnostics);
        var body = edited.Value;
        var step = Step242Exporter.ExportBody(body, new Step242ExportOptions
        {
            ProductName = starting.DocumentName ?? request.Body,
            BrepExportPreflightMode = BrepExportPreflightMode.Enforce,
        });
        if (!step.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(step.Diagnostics);
        var remainingFaces = body.Topology.Faces.Select(face => face.Id).ToHashSet();
        var remainingEdges = body.Topology.Edges.Select(edge => edge.Id).ToHashSet();
        var remainingLoops = body.Topology.Loops.Select(loop => loop.Id).ToHashSet();
        var remainingVertices = body.Topology.Vertices.Select(vertex => vertex.Id).ToHashSet();
        var retained = correspondence?.Descendants.Where(item =>
            (item.Face is null || remainingFaces.Contains(item.Face.Value))
            && (item.Edge is null || remainingEdges.Contains(item.Edge.Value))
            && (item.Loop is null || remainingLoops.Contains(item.Loop.Value))
            && (item.Vertex is null || remainingVertices.Contains(item.Vertex.Value))).ToArray();
        var retired = source.Topology.Faces.Where(face => !remainingFaces.Contains(face.Id)).Select(face => face.Id.Value).ToArray();
        return KernelResult<FirmamentStepExportResult>.Success(new(step.Value, request.Name, 1, "native-removal", request.Kind)
        {
            DocumentName = starting.DocumentName,
            RuntimeBody = body,
            RuntimeBodySourceName = request.Body,
            RuntimeCorrespondence = correspondence is null ? null : correspondence with
            {
                Descendants = retained!,
                ProvenanceChain = [.. correspondence.ProvenanceChain, "NativeRemoval"],
            },
            MaterializedFeatures = [new(request.Body, "Remove", request.Name)],
            NativeRemoval = new(request.Name, request.Kind, request.Target, retired, remainingFaces.Count),
        });

        KernelResult<FirmamentStepExportResult> Fail(string reason) =>
            KernelResult<FirmamentStepExportResult>.Failure([SchemaDiagnostic("firmament-native-removal-rejected: " + reason)]);
    }
}
