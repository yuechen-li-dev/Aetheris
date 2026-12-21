using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>
/// Binds a definition's published Regions to faces once its body exists. A side of the body is the planar face it rests on,
/// as Pmi means it. A feature's or profile's faces come from the build's own correspondence, carried to the re-imported body
/// by STEP entity, so nothing is matched by geometry. A placed occurrence shares its definition's topology, so the same
/// FaceIds read on the occurrence body.
/// </summary>
internal static class AssemblyRegionPorts
{
    internal static IReadOnlyList<SemanticValue> Bind(IReadOnlyList<SemanticValue> ports, string owner, string source,
        FirmamentStepExportResult build, BrepBody imported, string identity, List<AssemblyDiagnostic> diagnostics,
        string? directory = null, IReadOnlyDictionary<string, string>? resources = null)
    {
        if (!ports.Any(IsDeclared)) return ports;
        var regions = (FirmamentV2Parser.Parse(source, directory, null, null, resources).Document?.NamedRegions ?? [])
            .Where(r => r.Owner == owner).ToDictionary(r => r.Name, StringComparer.Ordinal);
        return ports.Select(port =>
        {
            if (!port.TryBinding<DeclaredRegionBinding>(out var declared)) return port;
            if (!regions.TryGetValue(declared!.RegionName, out var region))
            {
                diagnostics.Add(new("assembly-port-region-unbound", $"Region '{declared.RegionName}' of '{identity}' is not resolved by this part's construction."));
                return port;
            }
            var faces = new List<FaceId>();
            foreach (var selector in region.Selectors)
            {
                var found = Faces(region, selector, build, imported);
                if (found.Count == 0)
                {
                    diagnostics.Add(new("assembly-port-region-empty", $"Region '{region.Name}' of '{identity}' names '{selector}', which is not a face this body reports." + Available(region, build)));
                    return port;
                }
                faces.AddRange(found);
            }
            return new SemanticValue(port.StableIdentity, port.Type,
                [new BoundaryRegionCapability(), new ExactGeometryCapability(), new AnalysisRegionCapability()],
                [new ExactBrepRegionBinding(imported, faces.Distinct().OrderBy(f => f.Value).ToArray(), declared.RegionStableId)],
                port.ExposedMembers.Values, port.Provenance, port.AuthoredSourceSpan, port.GeneratedSourceSpan, port.ExposedName);
        }).ToArray();
    }

    /// <summary>A copied definition owns a new body with the same FaceIds; its Regions must point at that body.</summary>
    internal static MaterializedAssemblyDefinition Rebind(MaterializedAssemblyDefinition definition) =>
        !definition.Semantics.Any(s => s.Bindings.Any(b => b is ExactBrepRegionBinding)) ? definition : definition with
        {
            Semantics = definition.Semantics.Select(value => value.Bindings.Any(b => b is ExactBrepRegionBinding)
                ? new SemanticValue(value.StableIdentity, value.Type, value.Capabilities.Values,
                    value.Bindings.Select(b => b is ExactBrepRegionBinding region ? region with { Body = definition.Body } : b),
                    value.ExposedMembers.Values, value.Provenance, value.AuthoredSourceSpan, value.GeneratedSourceSpan, value.ExposedName)
                : value).ToArray()
        };

    private static string Available(FirmamentNamedRegion region, FirmamentStepExportResult build)
    {
        if (build.RuntimeStepFaceEntities is null) return " This construction reports only its axis faces, such as face(+Z).";
        var sides = (build.RuntimeCorrespondence?.Descendants ?? []).Where(d => IsSide(d) || d.FirmamentSelector?.StartsWith($"face({region.Body}.Side(", StringComparison.Ordinal) == true)
            .Select(d => $"{region.Body}.Side(\"{d.SourceStableId}\")").Distinct()
            .OrderBy(name => name.Contains("__", StringComparison.Ordinal)).ThenBy(name => name, StringComparer.Ordinal).ToArray();
        return sides.Length == 0 ? "" : $" It reports {string.Join(", ", sides.Take(8))}{(sides.Length > 8 ? $" and {sides.Length - 8} more" : "")}.";
    }

    /// <summary>A wall swept from one profile segment, flat or curved; the wall of an inner loop counts too.</summary>
    private static bool IsSide(SemanticTopologyDescendant d) => d.Face is not null && !d.IsTopologyAlias
        && d.Role is SemanticTopologyRole.ExtrusionSideFace or SemanticTopologyRole.HoleWallFace
        && d.SourceStableId.StartsWith("profile:", StringComparison.Ordinal);

    private static bool IsDeclared(SemanticValue value) => value.TryBinding<DeclaredRegionBinding>(out _);

    private static IReadOnlyList<FaceId> Faces(FirmamentNamedRegion region, string selector, FirmamentStepExportResult build, BrepBody imported)
    {
        var local = selector[(region.Body.Length + 1)..];
        if (local is ['f', 'a', 'c', 'e', '(', .. var side, ')'] && side is not ['#', ..])
            return FirmamentSelectorResolver.ResolveSupportPlaneFaces(imported, side switch
            {
                "+Z" => "top_face", "-Z" => "bottom_face", "+X" => "plus_x_face", "-X" => "minus_x_face", "+Y" => "plus_y_face", _ => "minus_y_face",
            });
        if (build.RuntimeStepFaceEntities is not { } entities || build.RuntimeCorrespondence is not { } correspondence) return [];
        // Only flat, unsplit walls carry an authored selector, because Pmi and holes need one plane. A Region may be curved or
        // hold several faces, so it also takes every wall its profile segment made.
        var segment = local is ['S', 'i', 'd', 'e', '(', '"', .. var name, '"', ')'] ? name : null;
        var built = correspondence.Descendants.Where(d => d.Face is not null && (segment is not null
            ? d.FirmamentSelector == $"face({selector})" || IsSide(d) && d.SourceStableId == segment : d.SourceStableId.EndsWith($":{region.Body}.{local}", StringComparison.Ordinal)))
            .Select(d => d.Face!.Value).Distinct().ToArray();
        var byEntity = imported.Bindings.FaceBindings.Where(b => b.SourceStepEntityId is not null).ToDictionary(b => b.SourceStepEntityId!.Value, b => b.FaceId);
        var mapped = built.Select(face => entities.TryGetValue(face, out var entity) && byEntity.TryGetValue(entity, out var id) ? id : (FaceId?)null).ToArray();
        return mapped.Any(id => id is null) ? [] : mapped.Select(id => id!.Value).ToArray();
    }
}
