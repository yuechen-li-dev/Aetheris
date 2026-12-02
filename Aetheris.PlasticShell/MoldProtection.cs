using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.PlasticShell;

/// <summary>Resolves authored regions through Compose and the exact STEP face-entity mapping.</summary>
internal static class MoldProtection
{
    public static IReadOnlyList<MoldProtectedRegionEvidence>? Resolve(FirmamentStepExportResult export, BrepBody imported,
        IReadOnlyList<MoldProtectedRegion> regions, List<MoldDiagnostic> diagnostics)
    {
        if (export.RuntimeBody is null || export.RuntimeCorrespondence is not { } provenance
            || export.RuntimeComposeFaceOrigins is not { } origins
            || MoldFaceProvenance.NativeToImported(export, imported) is not { } importedFaces)
        {
            diagnostics.Add(new(MoldDiagnosticCodes.SelectorUnresolved, PlasticDiagnosticSeverity.Error,
                "Protect requires a Compose body with face provenance carried through its STEP export."));
            return null;
        }

        var sides = provenance.Descendants.Where(d => d.Role == SemanticTopologyRole.ExtrusionSideFace && d.Face.HasValue).ToArray();
        FaceId[] Profile(string name) => sides.Where(d => d.SourceStableId.StartsWith($"profile:{name}.", StringComparison.Ordinal))
            .Select(d => d.Face!.Value).Distinct().ToArray();
        FaceId[] Faces(string operation, ComposeFaceRole role) =>
            origins
                .Where(p => p.Value.Operation == operation && p.Value.Role == role).Select(p => p.Key).ToArray();
        FaceId[] Select(string selector)
        {
            var open = selector.IndexOf('(');
            if (open <= 0 || !selector.EndsWith(')')) return [];
            var name = selector[(open + 1)..^1].Trim();
            if (name.Length == 0) return [];
            return selector[..open] switch
            {
                "face" => provenance.Descendants.Where(d => d.FirmamentSelector == selector && d.Face.HasValue)
                    .Select(d => d.Face!.Value).Distinct().ToArray(),
                "profile" => Profile(name),
                "baseSides" when export.RuntimeComposeBaseSides?.TryGetValue(name, out var stockSides) == true => stockSides.ToArray(),
                "standoffTop" when export.Interior?.Any(f => f.Kind == "Standoff" && f.Name == name) == true => Faces(name, ComposeFaceRole.Tip),
                _ => [],
            };
        }

        var result = new List<MoldProtectedRegionEvidence>();
        foreach (var region in regions)
        {
            var faces = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
            foreach (var selector in region.Faces.Distinct(StringComparer.Ordinal))
            {
                var ids = Select(selector);
                if (ids.Length == 0 || ids.Any(id => !importedFaces.ContainsKey(id)))
                {
                    diagnostics.Add(new(MoldDiagnosticCodes.SelectorUnresolved, PlasticDiagnosticSeverity.Error,
                        $"Protect {region.Name}: {selector} has no resolved face set in the exported Compose body.", region.Name));
                    return null;
                }
                faces.Add(selector, ids.Select(id => importedFaces[id].Value).Distinct().Order().ToArray());
            }
            result.Add(new(region.Name, faces));
        }
        return result;
    }
}
