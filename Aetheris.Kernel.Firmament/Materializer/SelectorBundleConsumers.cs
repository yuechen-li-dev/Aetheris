using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Blends;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static class SelectorBundleConsumers
{
    internal sealed record Finished(BrepBody Body, SemanticTopologyCorrespondence Correspondence);

    private static SemanticSelectionResolution Resolve(BrepBody body, SemanticTopologyCorrespondence correspondence,
        string name, SelectorBundleAuthoring.Hole hole, SemanticTopologyRole role, SemanticSelectionRequirement requirement,
        FirmamentV2SourceSpan? span) => SemanticTopologySelectionResolver.Resolve(body, correspondence,
        new("selection:" + name, name, correspondence.BodyStableId, [$"hole:{correspondence.BodyStableId}.{hole.Name}"],
            role, requirement, span is null ? "selection" : $"offset:{span.Start}"));

    internal static KernelResult<Finished> Fillet(BrepBody body, SemanticTopologyCorrespondence correspondence,
        SelectorBundleAuthoring.Fillet finish)
    {
        var selection = Resolve(body, correspondence, finish.Name, finish.Hole, SemanticTopologyRole.HoleEntryLoop,
            SemanticSelectionRequirement.ClosedLoop, finish.Span);
        if (!selection.Succeeded || selection.Descendants is not [{ Loop: { } loop }])
            return KernelResult<Finished>.Failure([Error("entry", finish.Hole.Identity,
                selection.Diagnostics.FirstOrDefault()?.Message ?? "The entry must resolve to one closed loop.", finish.Span)]);
        var edges = body.Topology.GetLoop(loop).CoedgeIds.Select(id => body.Topology.GetCoedge(id).EdgeId).ToHashSet();
        var selected = new HashSet<Aetheris.Kernel.Core.Topology.EdgeId>();
        var rounded = UniformRounding.RoundSelectedEdges(body, candidate =>
        {
            if (!edges.Contains(candidate.Edge)) return null;
            selected.Add(candidate.Edge);
            return finish.Radius;
        });
        if (!rounded.IsSuccess)
            return KernelResult<Finished>.Failure(rounded.Diagnostics.Select(d => Error("fillet", finish.Hole.Identity, d.Message, finish.Span)).ToArray());
        if (!edges.SetEquals(selected))
            return KernelResult<Finished>.Failure([Error("entry", finish.Hole.Identity, "The fillet did not consume the entire entry loop.", finish.Span)]);
        var finishedBody = BrepSplitFaceMerge.Merge(rounded.Value);
        var transferred = FaceCorrespondenceTransfer.Transfer(body, correspondence, finishedBody, finish.Radius, surface =>
            surface.Torus is { } torus && Math.Abs(torus.MinorRadius - finish.Radius) < 1e-7
                ? ($"face({finish.Name}.Fillet)", $"edgefinish:{finish.Name}") : null);
        return KernelResult<Finished>.Success(new(finishedBody, transferred));
    }

    internal static KernelResult<Step242SemanticPmi[]> AttachWalls(Step242SemanticPmi[] pmi, BrepBody body,
        SemanticTopologyCorrespondence correspondence, IReadOnlyList<SelectorBundleAuthoring.Wall> walls)
    {
        foreach (var wall in walls)
        {
            var resolved = Resolve(body, correspondence, wall.Name, wall.Hole, SemanticTopologyRole.HoleWallFace,
                SemanticSelectionRequirement.NonEmptyFaceSet, wall.Span);
            if (!resolved.Succeeded)
                return KernelResult<Step242SemanticPmi[]>.Failure([Error("wall", wall.Hole.Identity,
                    resolved.Diagnostics[0].Message, wall.Span)]);
            var index = Array.FindIndex(pmi, item => item is Step242SemanticPmiHole hole && hole.Name == wall.Name);
            if (index < 0 || pmi[index] is not Step242SemanticPmiHole dimension)
                return KernelResult<Step242SemanticPmi[]>.Failure([Error("pmi", wall.Hole.Identity,
                    $"HoleDiameter '{wall.Name}' has no STEP dimension.", wall.Span)]);
            pmi[index] = dimension with
            {
                GeometricFaceIds = resolved.Descendants.Select(face => face.Face!.Value.Value).Distinct().Order().ToArray()
            };
        }
        return KernelResult<Step242SemanticPmi[]>.Success(pmi);
    }

    internal static KernelDiagnostic Error(string code, string target, string message, FirmamentV2SourceSpan? span) =>
        new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
            $"{SelectorBundleAuthoring.Prefix}{code}:{target}: {message}", "Firmament.Selection")
        { OriginalSourceSpan = span is null ? null : new(span.Start, span.Length) };
}
