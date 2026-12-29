using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

/// <summary>IDs are local to one compiled definition. Only the construction address crosses revisions.</summary>
public sealed record ReferenceEvidence(string Target, int[] Faces, double? ValueMm = null, string? Problem = null);
public sealed record ReferenceChange(string Kind, string Scope, string Name, string Status,
    ReferenceEvidence? Before, ReferenceEvidence? After)
{
    public string? Advice => Status switch
    {
        "Missing" => $"Restore {Name} or explicitly remove its dependent selections before changing the preset.",
        "Retargeted" => $"Review {Name} and explicitly select the intended target.",
        "Unresolved" when After?.Problem == "fit-out-of-range" => "Match the pin and bore sizes and check their tolerance limits.",
        "Unresolved" => After?.Problem ?? Before?.Problem,
        _ => null
    };
}
public sealed record ReplayDiagnostic(string Revision, string Code, string Message);
public sealed record PresetReplayResult(ReferenceChange[] References, ReplayDiagnostic[] Diagnostics)
{
    public bool Success => Diagnostics.Length == 0 && References.Length != 0 &&
        References.All(r => r.Status is "Preserved" or "Added");
    /// <summary>Map a definition-local selection within one occurrence. Never return a replacement for a rejected edit.</summary>
    public int? RebindFace(string scope, int oldFace)
    {
        if (!Success) return null;
        var matches = References.Where(r => r.Scope == scope && r.Kind == "Face" && r.Status == "Preserved"
            && r.Before?.Faces is [var id] && id == oldFace).Take(2).ToArray();
        return matches is [var match] && match.After?.Faces is [var face] ? face : null;
    }

    // Applying the splice is a separate, revision-checked action of the editor.
    public FirmamentTextEdit? Edit { get; internal init; }
}

/// <summary>Recompile both versions. No STEP entity numbers, proximity search or recycled toolpaths.</summary>
public static class FirmamentPresetReplay
{
    public static PresetReplayResult Preview(string source, string document, string revision,
        FirmamentLanguageEditOperation selection, string? camScope = null, string? shop = null)
    {
        if (selection.Kind != "setTablePreset") throw new ArgumentException("Expected a table preset selection.", nameof(selection));
        var change = FirmamentLanguageEditService.Apply(source, document, revision, [selection]);
        var result = Compare(source, change.Text, document, camScope, shop);
        return result.Success ? result with { Edit = change.Edit } : result;
    }

    public static PresetReplayResult Compare(string before, string after, string document,
        string? camScope = null, string? shop = null)
    {
        if ((camScope is null) != (shop is null)) throw new ArgumentException("Supply both a CAM scope and a shop library.");
        var diagnostics = new List<ReplayDiagnostic>();
        var previous = Capture(before, "before");
        var current = Capture(after, "after");
        var changes = new List<ReferenceChange>();
        foreach (var key in previous.Keys.Union(current.Keys).OrderBy(k => k.Scope, StringComparer.Ordinal)
                     .ThenBy(k => k.Kind, StringComparer.Ordinal).ThenBy(k => k.Name, StringComparer.Ordinal))
        {
            var a = previous.GetValueOrDefault(key);
            var b = current.GetValueOrDefault(key);
            var status = a?.Problem != null || b?.Problem != null ? "Unresolved"
                : a is null ? "Added" : b is null ? "Missing"
                : a.Target != b.Target ? "Retargeted" : "Preserved";
            changes.Add(new(key.Kind, key.Scope, key.Name, status, a, b));
        }
        return new(changes.ToArray(), diagnostics.ToArray());

        Dictionary<Address, ReferenceEvidence> Capture(string text, string revision)
        {
            var snapshot = new Snapshot(revision, diagnostics, camScope, shop);
            var outline = FirmamentLanguageOutlineService.Outline(text, document, revision);
            if (outline.Nodes.Any(n => n.ParentId is null && n.Kind == "Assembly"))
                snapshot.Assembly(text, document);
            else
            {
                var build = FirmamentBuildAndExport.CompileSource(text, Path.GetDirectoryName(Path.GetFullPath(document)));
                if (build.IsSuccess) snapshot.Part("part", text, build.Value);
                else foreach (var d in build.Diagnostics) diagnostics.Add(new(revision, d.Code.ToString(), d.Message));
            }
            if (camScope != null && !snapshot.CamFound)
                diagnostics.Add(new(revision, "cam-scope-missing", $"Cannot find '{camScope}'. Use 'part' or the full occurrence path of a materialized part."));
            if (snapshot.Items.Count == 0)
                diagnostics.Add(new(revision, "no-references", "No supported construction references were recovered."));
            return snapshot.Items;
        }
    }

    private readonly record struct Address(string Kind, string Scope, string Name);

    private sealed class Snapshot(string revision, List<ReplayDiagnostic> diagnostics, string? camScope, string? shop)
    {
        internal Dictionary<Address, ReferenceEvidence> Items { get; } = [];
        internal bool CamFound { get; private set; }

        private void Add(string kind, string scope, string name, ReferenceEvidence value)
        {
            var key = new Address(kind, scope, name);
            if (!Items.TryAdd(key, value))
                Items[key] = value with { Faces = Items[key].Faces.Concat(value.Faces).Distinct().Order().ToArray(),
                    Problem = "Ambiguous construction address. Select a unique feature or face." };
        }

        internal Dictionary<int, string> Part(string scope, string module, FirmamentStepExportResult build)
        {
            var faces = new Dictionary<int, string>();
            if (build.RuntimeCorrespondence is { } map && build.RuntimeBody is { } body)
            {
                foreach (var d in map.Descendants.Where(d => d.Face.HasValue && !d.IsTopologyAlias))
                {
                    var id = d.Face!.Value;
                    // Extruded profile walls can have a runtime-only material ID but
                    // an authored segment address accepted by the Region binder.
                    var stable = d.Addressability is SemanticTopologyAddressability.AuthoredStable or SemanticTopologyAddressability.DerivedStable;
                    if (!stable && !(d.Addressability == SemanticTopologyAddressability.RuntimeOnly && AssemblyRegionPorts.IsSide(d))) continue;
                    if (d.Role == SemanticTopologyRole.Unknown && !AssemblyRegionPorts.IsCap(d)) continue;
                    if (!body.TryGetFaceSurfaceGeometry(id, out var surface) || surface == null) continue;
                    var address = $"{map.BodyStableId}/{d.SourceStableId}/{d.Role}/{d.FirmamentSelector}";
                    Add("Face", scope, address, new(surface.Kind.ToString(), [id.Value]));
                    faces[id.Value] = address;
                }
            }
            var total = build.RuntimeBody?.Topology.Faces.Count() ?? 0;
            if (faces.Count == 0 || faces.Count != total)
                diagnostics.Add(new(revision, "face-provenance-unavailable",
                    $"{scope} has stable addresses for {faces.Count} of {total} faces. Review untracked selections."));
            foreach (var p in build.RuntimeStepPmi ?? [])
            {
                if (p is Step242SemanticPmiNote { GeometricFaceIds.Count: 0 }) continue;
                var targets = p.GeometricFaceIds.Select(id => faces.GetValueOrDefault(id)).ToArray();
                var resolved = targets.Length > 0 && p.GeometricEdgeIds.Count == 0 &&
                    targets.All(t => t != null && Items[new("Face", scope, t)].Problem == null);
                var kind = p switch
                {
                    Step242SemanticPmiDimension dim => dim.DimensionKind,
                    Step242SemanticPmiGeometricTolerance gd => gd.ToleranceKind + "/" + string.Join(",", gd.DatumReferences),
                    Step242SemanticPmiDatum datum => datum.Label,
                    _ => p.GetType().Name
                };
                var target = kind + " on " + string.Join(", ", targets.Order(StringComparer.Ordinal));
                if (p is Step242SemanticPmiDimension { LocationFaces: { } ends })
                {
                    string End(IReadOnlyList<int> ids) =>
                        string.Join(", ", ids.Select(i => faces.GetValueOrDefault(i)).Order(StringComparer.Ordinal));
                    resolved &= ends.From.Concat(ends.To).All(faces.ContainsKey);
                    target += $" from {End(ends.From)} to {End(ends.To)}";
                }
                Add("PMI", scope, p.FeatureId, new(target, p.GeometricFaceIds.ToArray(),
                    p is Step242SemanticPmiDimension size ? size.Value : p is Step242SemanticPmiHole hole ? hole.Diameter : null,
                    resolved ? null : "PMI needs a unique stable construction address for every target face."));
            }
            if (scope == camScope) Cam(scope, module, build, faces);
            return faces;
        }

        private void Cam(string scope, string module, FirmamentStepExportResult build, Dictionary<int, string> faces)
        {
            CamFound = true;
            try
            {
                var proposal = CncSetupProposal.Generate(module, new Dictionary<string, string>(), shopSource: shop);
                var project = new FirmamentProjectSnapshot("review.firmament", new Dictionary<string, string>
                {
                    ["review.firmament"] = proposal.Source, ["part.firmament"] = module, ["shop.firmament"] = shop!
                });
                var compiled = FirmamentCncCompiler.CompileProject(project);
                foreach (var d in compiled.Diagnostics) diagnostics.Add(new(revision, d.Code, d.Message));
                if (compiled.Job is not { } job) return;
                foreach (var setup in job.Coverage)
                foreach (var op in setup.Operations)
                {
                    var feature = job.Removal.Features.FirstOrDefault(f => f.Name == op.Feature);
                    var target = string.Join("/", new[] { op.Kind, op.Feature, feature?.Kind, feature?.Profile }.OfType<string>());
                    var problem = op.Status == "Planned" ? null : $"{op.Reason} {op.Remedy}";
                    int[] ids = [];
                    if (feature != null && op.Kind == "Shaft")
                    {
                        var owners = build.RuntimeComposition?.Feature?.Operations
                            .Where(o => feature.Operations.Contains(o.Name) && o.SemanticFeatureId != null)
                            .Select(o => o.SemanticFeatureId!).Distinct().ToArray() ?? [];
                        ids = build.RuntimeCorrespondence?.FromSources(owners, null)
                            .Where(d => d.Face.HasValue && !d.IsTopologyAlias &&
                                d.Role is SemanticTopologyRole.HoleWallFace or SemanticTopologyRole.HoleCounterboreShaftWallFace)
                            .Select(d => d.Face!.Value.Value).Distinct().Order().ToArray() ?? [];
                        if (ids.Length == 0 || ids.Any(i => !faces.ContainsKey(i)))
                            problem ??= "Cannot prove the shaft wall belongs to the selected hole.";
                        else target += " on " + string.Join(", ", ids.Select(i => faces[i]).Order(StringComparer.Ordinal));
                    }
                    Add("CAM", scope, setup.Setup + "/" + op.Id, new(target, ids, feature?.Diameter, problem));
                }
                if (!job.Coverage.Any(c => c.Operations.Length > 0))
                    diagnostics.Add(new(revision, "no-cam-operations", $"No machining operations were recovered for {scope}."));
            }
            catch (InvalidDataException error) { diagnostics.Add(new(revision, "cam-setup-refused", error.Message)); }
        }

        internal void Assembly(string text, string document)
        {
            var definitions = new Dictionary<string, (string Module, FirmamentStepExportResult Build)>(StringComparer.Ordinal);
            var compiler = new AssemblyM1Pipeline { ObservePart = (id, module, build) => definitions.Add(id, (module, build)) };
            var result = compiler.Compile(text, document);
            foreach (var d in result.Diagnostics.Where(d => d.Severity == AssemblyDiagnosticSeverity.Error))
                diagnostics.Add(new(revision, d.Code, d.Message));
            if (result.Ir is not { } ir) return;
            var contactFaces = new Dictionary<(string Occurrence, int Face), string>();
            foreach (var occurrence in ir.Instances.Where(i => i.Kind == AssemblyInstanceKind.Part))
            {
                var path = occurrence.Path.ToString();
                if (!definitions.TryGetValue(occurrence.DefinitionIdentity, out var part))
                {
                    diagnostics.Add(new(revision, "part-evidence-unavailable", $"Cannot replay the construction of {path}."));
                    continue;
                }
                var addresses = Part(path, part.Module, part.Build);
                // Contacts use the reimported instance body. Cross the AP242 bridge
                // within this build before comparing the ports across revisions.
                if (part.Build.RuntimeStepFaceEntities is not { } entities ||
                    result.Geometry?.InstanceBodies.GetValueOrDefault(occurrence.StableId) is not { } placed) continue;
                var byEntity = entities.Where(e => addresses.ContainsKey(e.Key.Value))
                    .ToDictionary(e => e.Value, e => addresses[e.Key.Value]);
                foreach (var face in placed.Bindings.FaceBindings)
                    if (face.SourceStepEntityId is { } id && byEntity.TryGetValue(id, out var address))
                        contactFaces[(occurrence.StableId, face.FaceId.Value)] = address;
            }
            foreach (var mate in ir.Mates)
            {
                var roles = mate.Roles.Select(r => $"{r.Role}={r.ParticipantPath}").Order(StringComparer.Ordinal);
                Add("Mate", ir.Name, mate.StableId, new(mate.InterfaceStableId + "/" + string.Join(", ", roles), []));
            }
            foreach (var c in ir.Contacts)
            {
                var targets = new List<string>();
                var problem = c.Fit?.Failure;
                foreach (var pair in c.Faces)
                {
                    if (!contactFaces.TryGetValue((c.AOccurrenceId, pair.AFace), out var a) ||
                        !contactFaces.TryGetValue((c.BOccurrenceId, pair.BFace), out var b))
                        problem ??= "Contact faces could not be traced to both part definitions.";
                    else targets.Add($"{a} to {b}");
                }
                var endpoints = $"{c.Kind}/{c.AOccurrenceId}:{c.APort}/{c.BOccurrenceId}:{c.BPort} on " + string.Join(", ", targets.Order(StringComparer.Ordinal));
                Add("Contact", ir.Name, c.StableId, new(endpoints, [], c.GapMm, problem));
            }
        }
    }
}
