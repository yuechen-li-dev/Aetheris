using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament;

/// <summary>What happened to the source annotations of an edited import. <c>Records</c> is how many were carried
/// across; <c>OnEditedFeature</c> lists those that apply to the feature the edit replaced.</summary>
public sealed record FirmamentSourcePmiReport(int Records, IReadOnlyList<Step242PmiConsequence> OnEditedFeature);

public static partial class FirmamentBuildAndExport
{
    private sealed record SourcePmi(Step242PmiTransfer? Transfer, IReadOnlyList<Step242SemanticPmiInspectionItem> Items);

    private static KernelResult<SourcePmi> ReadSourcePmi(FirmamentV2Document document, FirmamentV2InlineStepRecord imported, string stepText, BrepBody body)
    {
        if (imported.GeometryOnly || !ImportedStepSemantics.HasAnnotations(stepText)) return KernelResult<SourcePmi>.Success(new(null, []));
        var original = Step242SemanticPmiInspector.Inspect(stepText);
        var declared = (document.Pmi ?? []).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        if (original.Items.Any(item => declared.Contains(item.AuthoredName ?? item.Name)))
            return KernelResult<SourcePmi>.Failure([new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
                "firmament-v2-pmi-source-name-conflict: Authored PMI names must be distinct from retained source annotation names.", "FirmamentV2.Pmi")]);
        var transfer = Step242PmiTransfer.Read(stepText, body);
        if (transfer.IsSuccess && imported.ReleasePmi.Count > 0)
        {
            transfer = transfer.Value.Without(imported.ReleasePmi);
            if (transfer.IsSuccess)
                return KernelResult<SourcePmi>.Success(new(transfer.Value, original.Items.Where(i => !imported.ReleasePmi.Contains(i.EntityId)).ToArray()));
            return KernelResult<SourcePmi>.Failure(transfer.Diagnostics.Select(d => d with { Message = "firmament-source-pmi-release: " + d.Message }).ToArray());
        }
        return transfer.IsSuccess ? KernelResult<SourcePmi>.Success(new(transfer.Value, original.Items)) : KernelResult<SourcePmi>.Failure(transfer.Diagnostics);
    }

    /// <summary>The source annotations of an import, carried across an edit of one feature.</summary>
    private static KernelResult<SourcePmi> CarrySourcePmi(FirmamentV2Document document, FirmamentV2InlineStepRecord imported, BrepBody source,
        BrepBody successor, IReadOnlyDictionary<FaceId, FaceId> faces, IReadOnlyCollection<FaceId> edited, FirmamentV2SourceSpan? span)
    {
        KernelResult<SourcePmi> Refuse(IReadOnlyList<KernelDiagnostic> diagnostics) => KernelResult<SourcePmi>.Failure(diagnostics.Select(d => d with
        {
            Message = d.Message + " To drop one requirement and keep the rest, list it in releasePmi on the InlineStep, for example releasePmi: [\"#12\"]. To drop every source annotation, import with geometryOnly: true. Then restate the requirements that still apply.",
            SourceSpan = span is null ? null : new(span.Start, span.Length)
        }).ToArray());
        var read = ReadSourcePmi(document, imported, imported.SourceText ?? File.ReadAllText(imported.NormalizedPath, System.Text.Encoding.UTF8), source);
        if (!read.IsSuccess) return Refuse(read.Diagnostics);
        if (read.Value.Transfer is not { } transfer) return read;
        var carried = transfer.Rebind(successor, faces, edited);
        return carried.IsSuccess ? KernelResult<SourcePmi>.Success(read.Value with { Transfer = carried.Value }) : Refuse(carried.Diagnostics);
    }

    // Every face an edit changed, whichever edit it was: the surface is what the requirements govern.
    private static void IncludeChangedFaces(BrepBody source, BrepBody successor, IReadOnlyDictionary<FaceId, FaceId> faces, ISet<FaceId> edited)
    {
        foreach (var (before, after) in faces)
            if (source.GetFaceSurface(before) != successor.GetFaceSurface(after)) edited.Add(before);
    }

    private static FirmamentSourcePmiReport? SourcePmiReport(SourcePmi source) =>
        source.Transfer is { } transfer ? new(transfer.SemanticRecordCount, transfer.Consequences) : null;

    private static IEnumerable<KernelDiagnostic> SourcePmiWarnings(SourcePmi source, string feature, FirmamentV2SourceSpan? span)
    {
        if (source.Transfer is not { } transfer) yield break;
        KernelDiagnostic Warning(string message) => new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Warning, message, "FirmamentV2.InlineStep")
            { SourceSpan = span is null ? null : new(span.Start, span.Length) };
        static string Kind(Step242PmiConsequence c) => c.Kind.ToLowerInvariant().Replace('_', ' ') is "dimensional size" ? "size" : c.Kind.ToLowerInvariant().Replace('_', ' ');
        var governing = transfer.Consequences.Where(c => c.Consequence == "governs-successor").Select(c => $"{Kind(c)} #{c.EntityId}").Distinct().ToArray();
        if (governing.Length > 0)
            yield return Warning($"firmament-source-pmi-governs-edit: {governing.Length} source requirement(s) on {feature} now apply to it in its new place: {string.Join(", ", governing)}. Check that they still express the intent.");
        var datums = transfer.Consequences.Where(c => c.Consequence == "datum-moved").Select(c => c.Name.Length > 0 ? $"'{c.Name}' (#{c.EntityId})" : $"#{c.EntityId}").Distinct().ToArray();
        if (datums.Length > 0)
            yield return Warning($"firmament-source-pmi-datum-moved: {feature} is a datum feature: {string.Join(", ", datums)}. Every requirement that refers to it is now measured from the new place.");
    }
}
