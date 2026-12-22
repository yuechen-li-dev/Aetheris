using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Blends;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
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
        IReadOnlyList<SelectorBundleAuthoring.Fillet> finishes)
    {
        var edges = new Dictionary<EdgeId, SelectorBundleAuthoring.Fillet>();
        var rims = new List<(SelectorBundleAuthoring.Fillet Finish, Circle3Curve Circle)>();
        foreach (var finish in finishes)
        {
            var role = finish.Rim == SelectorBundleAuthoring.Shape.Entry ? SemanticTopologyRole.HoleEntryLoop : SemanticTopologyRole.HoleExitLoop;
            var selection = Resolve(body, correspondence, finish.Name, finish.Hole, role, SemanticSelectionRequirement.ClosedLoop, finish.Span);
            if (!selection.Succeeded || selection.Descendants is not [{ Loop: { } loop }])
                return KernelResult<Finished>.Failure([Error("rim", finish.Hole.Identity,
                    selection.Diagnostics.FirstOrDefault()?.Message ?? "The rim must resolve to one closed loop.", finish.Span)]);
            foreach (var edge in body.Topology.GetLoop(loop).CoedgeIds.Select(id => body.Topology.GetCoedge(id).EdgeId).Distinct())
            {
                if (!body.TryGetEdgeCurveGeometry(edge, out var curve) || curve?.Circle3 is not { } circle || !edges.TryAdd(edge, finish))
                    return KernelResult<Finished>.Failure([Error("rim", finish.Hole.Identity, "Select a distinct circular rim.", finish.Span)]);
                rims.Add((finish, circle));
            }
        }
        var selected = new HashSet<EdgeId>();
        var rounded = UniformRounding.RoundSelectedEdges(body, candidate =>
        {
            if (!edges.TryGetValue(candidate.Edge, out var finish)) return null;
            selected.Add(candidate.Edge);
            return finish.Radius;
        }, null, edge => edges.TryGetValue(edge, out var finish) && finish.Chamfer);
        if (!rounded.IsSuccess)
            return KernelResult<Finished>.Failure(rounded.Diagnostics.Select(d => Error("fillet", correspondence.BodyStableId, d.Message, finishes[0].Span)).ToArray());
        if (edges.Count != selected.Count)
            return KernelResult<Finished>.Failure([Error("rim", correspondence.BodyStableId, "The fillet did not consume every selected rim.", finishes[0].Span)]);
        var finishedBody = BrepSplitFaceMerge.Merge(rounded.Value);
        var transferred = FaceCorrespondenceTransfer.Transfer(body, correspondence, finishedBody, finishes.Max(f => f.Radius), surface =>
        {
            if (surface.Cone is { } cone)
            {
                // A chamfer's cone is coaxial with its rim, whose circle lies one setback outside the hole on the entry face.
                var bevels = rims.Where(rim => rim.Finish.Chamfer && cone.Axis.ToVector().Cross(rim.Circle.Normal.ToVector()).Length < 1e-7
                    && (cone.Apex - rim.Circle.Center).Cross(rim.Circle.Normal.ToVector()).Length < 1e-7
                    && Math.Abs((cone.Apex - rim.Circle.Center).Length - rim.Circle.Radius - rim.Finish.Radius) < 1e-7).Select(rim => rim.Finish).Distinct().ToArray();
                return bevels is [var bevel] ? ($"face({bevel.Name}.Chamfer)", $"edgefinish:{bevel.Name}") : null;
            }
            if (surface.Torus is not { } torus) return null;
            var matches = rims.Where(rim =>
            {
                var axis = rim.Circle.Normal.ToVector();
                var offset = torus.Center - rim.Circle.Center;
                var station = offset.Dot(axis);
                return !rim.Finish.Chamfer && Math.Abs(torus.MinorRadius - rim.Finish.Radius) < 1e-7
                    && Math.Abs(Math.Abs(station) - rim.Finish.Radius) < 1e-7
                    && (offset - axis * station).Length < 1e-7;
            }).Select(rim => rim.Finish).Distinct().ToArray();
            return matches is [var finish] ? ($"face({finish.Name}.Fillet)", $"edgefinish:{finish.Name}") : null;
        });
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
