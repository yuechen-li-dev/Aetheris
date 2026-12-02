using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.PlasticShell;

internal static class MoldFaceProvenance
{
    public static IReadOnlyDictionary<FaceId, FaceId>? NativeToImported(FirmamentStepExportResult part, BrepBody imported)
    {
        if (part.RuntimeStepFaceEntities is not { } entities) return null;
        var importedByEntity = imported.Bindings.FaceBindings.Where(f => f.SourceStepEntityId.HasValue)
            .ToDictionary(f => f.SourceStepEntityId!.Value, f => f.FaceId);
        return entities.Where(pair => importedByEntity.ContainsKey(pair.Value))
            .ToDictionary(pair => pair.Key, pair => importedByEntity[pair.Value]);
    }

    public static IReadOnlyDictionary<int, ComposeFaceOrigin>? Reimport(FirmamentStepExportResult part, BrepBody imported)
    {
        if (part.RuntimeComposeFaceOrigins is not { } origins || NativeToImported(part, imported) is not { } faces)
            return null;
        return origins.Where(pair => faces.ContainsKey(pair.Key)).ToDictionary(pair => faces[pair.Key].Value, pair => pair.Value);
    }

    public static IReadOnlyDictionary<int, ComposeFaceOrigin>? AfterPartingSplit(IReadOnlyDictionary<int, ComposeFaceOrigin>? origins, MoldSplit.Result cut)
    {
        if (origins is null || cut.OriginalFaceByPiece is not { } parents) return origins;
        var survivors = origins.Where(pair => !cut.SplitFaces.Contains(pair.Key));
        var pieces = parents.Where(pair => origins.ContainsKey(pair.Value))
            .Select(pair => new KeyValuePair<int, ComposeFaceOrigin>(pair.Key, origins[pair.Value]));
        return survivors.Concat(pieces).ToDictionary();
    }

    public static Dictionary<int, FirmamentInteriorFeatureReport> Interior(IReadOnlyDictionary<int, ComposeFaceOrigin> origins,
        IReadOnlyList<FirmamentInteriorFeatureReport> features)
    {
        var byName = features.ToDictionary(f => f.Name, StringComparer.Ordinal);
        return origins.Where(p => (p.Value.Role is ComposeFaceRole.Side or ComposeFaceRole.Bore or ComposeFaceRole.Tip)
                && byName.ContainsKey(p.Value.Operation))
            .ToDictionary(p => p.Key, p => byName[p.Value.Operation]);
    }

    public static MoldProvenanceEvidence? Report(IReadOnlyDictionary<int, ComposeFaceOrigin>? origins,
        IReadOnlyDictionary<int, FirmamentInteriorFeatureReport> used, IReadOnlyDictionary<int, FirmamentInteriorFeatureReport> sampled, bool hasInterior)
    {
        if (origins is null)
            return hasInterior ? new("SampledFootprint", [], []) : null;
        var groups = origins.GroupBy(p => (p.Value.Operation, p.Value.Role))
            .Select(g => new MoldFaceGroup(g.Key.Operation, g.Key.Role, g.Select(p => p.Key).Order().ToArray(),
                g.SelectMany(p => p.Value.TrimmedBy ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()))
            .OrderBy(g => g.Operation, StringComparer.Ordinal).ThenBy(g => g.Role).ToArray();
        var differences = used.Keys.Union(sampled.Keys).Order()
            .Select(id => new MoldOwnershipDisagreement(id, used.GetValueOrDefault(id)?.Name, sampled.GetValueOrDefault(id)?.Name))
            .Where(d => d.ComposeOwner != d.SampledOwner).ToArray();
        return new("ComposePlan", groups, differences);
    }
}
