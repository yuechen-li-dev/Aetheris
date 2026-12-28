using Aetheris.Kernel.Core.Brep;

namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>The drawing's part, built. Holds its source, its STEP AP242 text and everything the drawing left open.</summary>
public sealed record DraftedPart(Draft Draft, string? Step, BrepBody? Body, IReadOnlyList<string> Errors)
{
    public bool Built => Step is not null;

    public static DraftedPart Build(Sheet drawing, PartRequest request)
    {
        var draft = Drafter.Read(drawing, request);
        if (draft.Source is null) return new(draft, null, null, [.. draft.Findings.Where(f => f.Kind == FindingKind.Refused).Select(f => f.Message)]);
        var built = FirmamentBuildAndExport.CompileSource(draft.Source);
        return built.IsSuccess ? new(draft, built.Value.StepText, built.Value.RuntimeBody, [])
            : new(draft, null, null, [.. built.Diagnostics.Select(d => d.Message).Distinct()]);
    }

    public IReadOnlyList<IReadOnlyList<P2>> Picture() => Body is null ? [] : IsometricLines.Of(Body);
}
