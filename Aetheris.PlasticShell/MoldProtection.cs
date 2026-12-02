using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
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
        if (export.RuntimeBody is not { } body || export.RuntimeCorrespondence is not { } provenance
            || export.RuntimeStepFaceEntities is not { } stepEntities)
        {
            diagnostics.Add(new(MoldDiagnosticCodes.SelectorUnresolved, PlasticDiagnosticSeverity.Error,
                "Protect requires a Compose body with face provenance carried through its STEP export."));
            return null;
        }

        var importedFaces = imported.Bindings.FaceBindings.Where(f => f.SourceStepEntityId.HasValue)
            .ToDictionary(f => f.SourceStepEntityId!.Value, f => f.FaceId.Value);
        var sides = provenance.Descendants.Where(d => d.Role == SemanticTopologyRole.ExtrusionSideFace && d.Face.HasValue).ToArray();
        FaceId[] Profile(string name) => sides.Where(d => d.SourceStableId.StartsWith($"profile:{name}.", StringComparison.Ordinal))
            .Select(d => d.Face!.Value).Distinct().ToArray();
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
                "standoffTop" => StandoffTop(body, export.Interior?.SingleOrDefault(f => f.Kind == "Standoff" && f.Name == name), Profile),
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
                if (ids.Length == 0 || ids.Any(id => !stepEntities.TryGetValue(id, out var entity) || !importedFaces.ContainsKey(entity)))
                {
                    diagnostics.Add(new(MoldDiagnosticCodes.SelectorUnresolved, PlasticDiagnosticSeverity.Error,
                        $"Protect {region.Name}: {selector} has no resolved face set in the exported Compose body.", region.Name));
                    return null;
                }
                faces.Add(selector, ids.Select(id => importedFaces[stepEntities[id]]).Distinct().Order().ToArray());
            }
            result.Add(new(region.Name, faces));
        }
        return result;
    }

    private static FaceId[] StandoffTop(BrepBody body, FirmamentInteriorFeatureReport? standoff, Func<string, FaceId[]> profile)
    {
        if (standoff is null) return [];
        var sides = profile(standoff.Profile).ToHashSet();
        if (sides.Count == 0) return [];
        var origin = new Point3D(standoff.Origin[0], standoff.Origin[1], standoff.Origin[2]);
        var axis = new Vector3D(standoff.AxisZ[0], standoff.AxisZ[1], standoff.AxisZ[2]);
        var edges = body.Topology.Faces.SelectMany(f => f.LoopIds.Select(body.Topology.GetLoop)
            .SelectMany(l => l.CoedgeIds).Select(body.Topology.GetCoedge).Select(c => (c.EdgeId, f.Id))).ToLookup(e => e.EdgeId, e => e.Id);
        return body.Topology.Faces.Where(f => body.TryGetFaceSurfaceGeometry(f.Id, out var surface) && surface?.Plane is { } plane
            && double.Abs(plane.Normal.ToVector().Dot(axis)) >= 1 - 1e-9
            && double.Abs((plane.Origin - origin).Dot(axis) - standoff.Tip) <= 1e-7
            && f.LoopIds.Select(body.Topology.GetLoop).SelectMany(l => l.CoedgeIds).Select(body.Topology.GetCoedge)
                .Any(c => edges[c.EdgeId].Any(sides.Contains)))
            .Select(f => f.Id).ToArray();
    }
}
