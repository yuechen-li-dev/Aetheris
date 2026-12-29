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
        if (!ports.Any(IsDeclared) && !ports.Any(p => p.ExposedMembers.Values.Any(IsDeclared))) return ports;
        var document = FirmamentV2Parser.Parse(source, directory, null, null, resources).Document; var regions = (document?.NamedRegions ?? [])
            .Where(r => r.Owner == owner).ToDictionary(r => r.Name, StringComparer.Ordinal);
        return ports.Select(port => port.ExposedMembers.Values.Any(IsDeclared)
            ? new SemanticValue(port.StableIdentity, port.Type, port.Capabilities.Values, port.Bindings, port.ExposedMembers.Values.Select(One),
                port.Provenance, port.AuthoredSourceSpan, port.GeneratedSourceSpan, port.ExposedName) : One(port)).ToArray();

        ThreadBinding? Thread(string body, IReadOnlyList<FaceId> faces) => (document?.ThreadCallouts ?? []).FirstOrDefault(t => t.Body == body
            && faces.All(t.Selectors.SelectMany(s => Faces(new("", "", body, [s], null), s, build, imported)).Contains)) is { } t ? new(t.Text, t.DiameterMm, t.PitchMm, $"thread:{identity}:{t.Name}") { LengthMm = t.LengthMm } : null;
        SemanticValue One(SemanticValue port)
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
                [new BoundaryRegionCapability(), new ExactGeometryCapability(), new AnalysisRegionCapability(),
                    .. faces.Any(f => imported.TryGetFaceSurfaceGeometry(f, out var s) && s?.Cylinder is not null) ? new ISemanticCapability[] { new CylinderCapability() } : []],
                [new ExactBrepRegionBinding(imported, faces.Distinct().OrderBy(f => f.Value).ToArray(), declared.RegionStableId), .. Thread(region.Body, faces) is { } thread ? new SemanticBinding[] { thread } : []],
                port.ExposedMembers.Values, port.Provenance, port.AuthoredSourceSpan, port.GeneratedSourceSpan, port.ExposedName);
        }
    }

    /// <summary>The thread that the part says is on these faces.</summary>
    internal sealed record ThreadBinding(string Text, double DiameterMm, double PitchMm, string Id) : SemanticBinding("Thread", Id) { internal double? LengthMm { get; init; } }

    /// <summary>Set while drafting contacts: also record how an author would name each face. Flow-local, like the scope switch.</summary>
    internal static bool CollectNames { get => Collect.Value; set => Collect.Value = value; }
    private static readonly AsyncLocal<bool> Collect = new();

    /// <summary>The selector for every face that has one: a feature first, then a side of the body, then a profile wall.</summary>
    internal static IReadOnlyDictionary<int, PartFaceName>? Names(string owner, string source, FirmamentStepExportResult build, BrepBody imported)
    {
        if (!CollectNames) return null;
        var result = new Dictionary<int, PartFaceName>();
        var bodies = NamedRegionAuthoring.Bodies(FirmamentTemplateSourceCompiler.Expand(source, out _)?.ExpandedSource ?? source, owner);
        if (build.RuntimeStepFaceEntities is { } entities && build.RuntimeCorrespondence is { } correspondence)
        {
            var byEntity = imported.Bindings.FaceBindings.Where(b => b.SourceStepEntityId is not null).ToDictionary(b => b.SourceStepEntityId!.Value, b => b.FaceId.Value);
            foreach (var d in correspondence.Descendants.Where(d => d.Face is not null).OrderBy(d => IsSide(d)))
            {
                if (!entities.TryGetValue(d.Face!.Value, out var entity) || !byEntity.TryGetValue(entity, out var id)) continue;
                var feature = System.Text.RegularExpressions.Regex.Match(d.SourceStableId, @"^(?:hole|slot|pocket|cut):(?<path>(?<body>[A-Za-z_]\w*)\.[A-Za-z_]\w*)$");
                if (feature.Success && bodies.Contains(feature.Groups["body"].Value)) result.TryAdd(id, new(feature.Groups["body"].Value, feature.Groups["path"].Value, true));
                else if (IsSide(d) && bodies is [var only] && !d.SourceStableId.Contains("__", StringComparison.Ordinal))
                    result.TryAdd(id, new(only, $"{only}.Side(\"{d.SourceStableId}\")", false));
                else if (IsCap(d) && bodies is [var single]) result.TryAdd(id, new(single, $"{single}.{d.FirmamentSelector}", false));
            }
        }
        if (bodies is [var body])
            foreach (var (side, port) in new[] { ("+Z", "top_face"), ("-Z", "bottom_face"), ("+X", "plus_x_face"), ("-X", "minus_x_face"), ("+Y", "plus_y_face"), ("-Y", "minus_y_face") })
                foreach (var face in FirmamentSelectorResolver.ResolveSupportPlaneFaces(imported, port))
                    if (!result.TryGetValue(face.Value, out var known) || !known.IsFeature) result[face.Value] = new(body, $"{body}.face({side})", false);
        return result;
    }

    /// <summary>A copied definition owns a new body with the same FaceIds; its Regions must point at that body.</summary>
    internal static MaterializedAssemblyDefinition Rebind(MaterializedAssemblyDefinition definition) =>
        !definition.Semantics.Any(Holds) ? definition : definition with { Semantics = definition.Semantics.Select(v => Rebound(v, definition.Body)).ToArray() };

    private static bool Holds(SemanticValue value) => value.TryBinding<ExactBrepRegionBinding>(out _) || value.ExposedMembers.Values.Any(Holds);

    private static SemanticValue Rebound(SemanticValue value, BrepBody body) => !Holds(value) ? value
        : new(value.StableIdentity, value.Type, value.Capabilities.Values, value.Bindings.Select(b => b is ExactBrepRegionBinding region ? region with { Body = body } : b),
            value.ExposedMembers.Values.Select(m => Rebound(m, body)), value.Provenance, value.AuthoredSourceSpan, value.GeneratedSourceSpan, value.ExposedName);

    internal static string Available(FirmamentNamedRegion region, FirmamentStepExportResult build)
    {
        if (build.RuntimeStepFaceEntities is null) return " This construction reports only its axis faces, such as face(+Z).";
        var sides = (build.RuntimeCorrespondence?.Descendants ?? []).Where(d => IsSide(d) || d.FirmamentSelector?.StartsWith($"face({region.Body}.Side(", StringComparison.Ordinal) == true)
            .Select(d => d.FirmamentSelector is ['f', 'a', 'c', 'e', '(', .. var written, ')'] && written.StartsWith(region.Body + ".Side(", StringComparison.Ordinal) ? written : $"{region.Body}.Side(\"{d.SourceStableId}\")").Distinct()
            .OrderBy(name => name.Contains("__", StringComparison.Ordinal)).ThenBy(name => name, StringComparer.Ordinal).ToArray();
        // The ends of an Extrude are its sides +Z and -Z, and need no second name.
        sides = [.. Caps(build).Where(c => !c.StartsWith($"face({region.Body}.", StringComparison.Ordinal)).Select(c => $"{region.Body}.{c}"), .. sides];
        return sides.Length == 0 ? "" : $" It reports {string.Join(", ", sides.Take(8))}{(sides.Length > 8 ? $" and {sides.Length - 8} more" : "")}.";
    }

    /// <summary><c>face(Stem.Wall)</c>: every wall round an operation, whatever its profile segments are called.</summary>
    private static bool IsWall(SemanticTopologyDescendant d, string body, string local) => local.EndsWith(".Wall)", StringComparison.Ordinal) && IsSwept(d) && d.SourceStableId.EndsWith($":{body}.{local[5..^6]}", StringComparison.Ordinal);
    private static bool IsSwept(SemanticTopologyDescendant d) => d.Face is not null && d.Role is SemanticTopologyRole.ExtrusionSideFace or SemanticTopologyRole.HoleWallFace;

    /// <summary>The flat ends and steps that the operations of a Compose made, such as <c>face(Cap.Top)</c>.</summary>
    private static IEnumerable<string> Caps(FirmamentStepExportResult build) => (build.RuntimeCorrespondence?.Descendants ?? []).Where(d => IsCap(d) || IsBoss(d)).Select(d => IsCap(d) ? d.FirmamentSelector! : $"face({d.SourceStableId[(d.SourceStableId.LastIndexOf('.') + 1)..]}.Wall)").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
    private static bool IsBoss(SemanticTopologyDescendant d) => IsSwept(d) && d.SourceStableId.StartsWith("boss:", StringComparison.Ordinal);
    internal static bool IsCap(SemanticTopologyDescendant d) => d.Face is not null && !d.IsTopologyAlias && d.FirmamentSelector is { } s && System.Text.RegularExpressions.Regex.IsMatch(s, @"^face\([A-Za-z_]\w*\.(?:Top|Bottom|Floor|Shoulder)(?:Inside)?\)$");

    /// <summary>A wall swept from one profile segment, flat or curved; the wall of an inner loop counts too.</summary>
    internal static bool IsSide(SemanticTopologyDescendant d) => d.Face is not null && !d.IsTopologyAlias
        && d.Role is SemanticTopologyRole.ExtrusionSideFace or SemanticTopologyRole.HoleWallFace
        && d.SourceStableId.StartsWith("profile:", StringComparison.Ordinal);

    private static bool IsDeclared(SemanticValue value) => value.TryBinding<DeclaredRegionBinding>(out _);

    internal static IReadOnlyList<FaceId> Faces(FirmamentNamedRegion region, string selector, FirmamentStepExportResult build, BrepBody imported)
    {
        var local = selector[(region.Body.Length + 1)..];
        if (local is ['f', 'a', 'c', 'e', '(', .. var side, ')'] && side is not ['#', ..] && !side.Contains('.'))
            return FirmamentSelectorResolver.ResolveSupportPlaneFaces(imported, side switch
            {
                "+Z" => "top_face", "-Z" => "bottom_face", "+X" => "plus_x_face", "-X" => "minus_x_face", "+Y" => "plus_y_face", _ => "minus_y_face",
            });
        if (build.RuntimeStepFaceEntities is not { } entities || build.RuntimeCorrespondence is not { } correspondence) return [];
        var built = Built(region.Body, selector, correspondence);
        var byEntity = imported.Bindings.FaceBindings.Where(b => b.SourceStepEntityId is not null).ToDictionary(b => b.SourceStepEntityId!.Value, b => b.FaceId);
        var mapped = built.Select(face => entities.TryGetValue(face, out var entity) && byEntity.TryGetValue(entity, out var id) ? id : (FaceId?)null).ToArray();
        return mapped.Any(id => id is null) ? [] : mapped.Select(id => id!.Value).ToArray();
    }

    /// <summary>The faces of the built body that a selector names through the build's correspondence. Not a side such as <c>face(+Z)</c>.</summary>
    internal static FaceId[] Built(string body, string selector, SemanticTopologyCorrespondence correspondence)
    {
        var local = selector[(body.Length + 1)..];
        // Only flat, unsplit walls carry an authored selector, because Pmi and holes need one plane. A Region may be curved or
        // hold several faces, so it also takes every wall its profile segment made.
        var cap = local.StartsWith("face(", StringComparison.Ordinal);
        var segment = local is ['S', 'i', 'd', 'e', '(', '"', .. var name, '"', ')'] ? name : null;
        return correspondence.Descendants.Where(d => d.Face is not null && (cap ? d.FirmamentSelector == local || IsWall(d, body, local) : segment is not null
            ? d.FirmamentSelector == $"face({selector})" || IsSide(d) && d.SourceStableId == segment : (local.EndsWith("_*", StringComparison.Ordinal) ? d.SourceStableId.Contains($":{body}.{local[..^1]}", StringComparison.Ordinal) : d.SourceStableId.EndsWith($":{body}.{local}", StringComparison.Ordinal))))
            .Select(d => d.Face!.Value).Distinct().ToArray();
    }
}
