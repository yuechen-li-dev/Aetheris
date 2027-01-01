using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    // Resolve original entities once. Replay the ordered edits on the current BRep, so two
    // holes sharing a cap see one another's openings. No intermediate STEP translation.
    private static KernelResult<FirmamentStepExportResult> ExportImportedHoleBatch(
        FirmamentV2Document document, FirmamentV2SolidBinding solid)
    {
        KernelResult<FirmamentStepExportResult> Fail(string reason) => KernelResult<FirmamentStepExportResult>.Failure([
            new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
                (document.ModifyBlocks?.Any(m => m.ImportedPatterns.Count > 0) == true
                ? "firmament-imported-pattern: " : document.ModifyBlocks?.Any(m => m.ImportedFinishEdits.Count > 0) == true
                ? "firmament-imported-finish: " : "firmament-imported-holes: ") + reason, "FirmamentV2.ImportedHoles")]);
        var imported = solid.InlineStep!;
        if (imported.RuntimeBody is not { ImportQualification.GeometryStatus: ImportQualificationStatus.Qualified } original)
            return Fail("Use a qualified, pinned single STEP solid.");
        var body = original;
        var tolerance = imported.ImportToleranceMillimetres ?? .001;
        var faces = body.Topology.Faces.ToDictionary(f => f.Id, f => f.Id);
        var edited = new HashSet<FaceId>();
        var generated = new List<Step242SemanticPmiHole>();
        var recessSizes = new List<Step242SemanticPmiDimension>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        FaceId? Original(string entity) => imported.TopologyMap.TryResolveFaceEntity(entity, out var id) &&
            int.TryParse(id.AsSpan("face-".Length), out var number) ? new(number) : null;

        void Retire(IReadOnlyCollection<FaceId> removed)
        {
            foreach (var from in faces.Where(f => removed.Contains(f.Value)).Select(f => f.Key).ToArray()) { edited.Add(from); faces.Remove(from); }
        }

        // A hole drilled earlier in this document is as deep as its wall has become.
        void Remeasure(BrepBody before)
        {
            for (int i = 0; i < generated.Count; i++)
                if (generated[i].GeometricFaceIds is [var wall, ..] && BrepThroughHoleRevision.AxialLength(before, new(wall)) is { } was && BrepThroughHoleRevision.AxialLength(body, new(wall)) is { } now)
                    generated[i] = generated[i] with { Depth = generated[i].Depth + now - was };
        }

        var offsets = (document.ModifyBlocks ?? []).SelectMany(m => m.ImportedOffsets).ToArray();
        var patterns = (document.ModifyBlocks ?? []).SelectMany(m => m.ImportedPatterns).ToArray();
        var profiles = (document.ModifyBlocks ?? []).SelectMany(m => m.ImportedPrisms).ToArray();
        var finishEdits = (document.ModifyBlocks ?? []).SelectMany(m => m.ImportedFinishEdits).ToArray();
        bool editsSupportFaces = offsets.Length + patterns.Length + profiles.Length + finishEdits.Length > 0;
        if (editsSupportFaces && (document.Pmi is { Count: > 0 } || document.PmiBlock?.Records.Count > 0))
            return Fail("Edit profiles and faces before adding annotations. Existing dimensions or datum references need review.");
        var operations = (document.ModifyBlocks ?? []).SelectMany(m => m.ImportedDrills).Select(d => (d.Span.Start, Edit: (object)d))
            .Concat(patterns.Select(o => (o.Span.Start, (object)o)))
            .Concat(finishEdits.Select(o => (o.Span.Start, (object)o)))
            .Concat(profiles.Select(o => (o.Span.Start, (object)o)))
            .Concat(offsets.Select(o => (o.Span.Start, (object)o)))
            .Concat((document.Replacements ?? []).Select(r => (r.SourceSpan!.Start, (object)r)))
            .Concat(document.Removals.Select(r => (r.SourceSpan.Start, (object)r))).OrderBy(p => p.Item1);
        foreach (var (_, operation) in operations)
        {
            if (operation is ImportedPatternEdit pattern)
            {
                if (!names.Add(pattern.Name)) return Fail("Choose a unique pattern name.");
                try
                {
                    var revised = BrepThroughHoleRevision.EditHolePattern(original, body, pattern.Entity, pattern.Change, tolerance);
                    foreach (var (from, to) in faces.Where(f => revised.Removed.Contains(f.Value)).ToArray())
                    {
                        edited.Add(from);
                        if (revised.Successors.TryGetValue(to, out var next)) faces[from] = next; else faces.Remove(from);
                    }
                    body = revised.Body;
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException or NotSupportedException)
                { return Fail($"{pattern.Name}: {e.Message}"); }
                continue;
            }
            if (operation is ImportedFinishEdit finish)
            {
                if (!names.Add(finish.Name)) return Fail("Choose a unique finish edit name.");
                try
                {
                    var revised = BrepImportedEdgeFinish.Revise(body, finish.Entity, finish.Kind, finish.Size, finish.Clearance, tolerance, finish.EdgeSelector, finish.Add);
                    Retire(revised.Removed);
                    body = revised.Body;
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException or NotSupportedException)
                { return Fail($"{finish.Name}: {e.Message}"); }
                continue;
            }
            if (operation is ImportedPrismEdit edit)
            {
                var sections = Cnc.StepPlateRecovery.EditableSections(body);
                if (!names.Add(edit.Name) || Original(edit.Entry) is not { } origin || !faces.TryGetValue(origin, out var profileCap) ||
                    sections.SingleOrDefault(p=>p.Cap == profileCap.Value && p.Boss == edit.Boss) is not { } feature)
                    return Fail("Select a distinct pocket floor or boss top with a complete vertical rim and use a unique edit name.");
                try
                {
                    if (edit.Remove)
                    {
                        var removal = BrepThroughHoleRevision.RemovePrism(body, feature, edit.KeepBores, tolerance);
                        if (generated.Any(h => h.GeometricFaceIds.Any(id => removal.Removed.Contains(new(id)))))
                            return Fail("Remove the boss before drilling or revising its bore. An earlier hole edit depends on these faces.");
                        Retire(removal.Removed);
                        body = removal.Body;
                        continue;
                    }
                    var shape = feature.Profile;
                    if (shape.Kind == "Circle" ? edit.Width != null || edit.Length != null || edit.Radius != null
                        : edit.Diameter != null || edit.Radius != null && shape.Kind != "RoundedRect")
                        return Fail("Edit diameter for a circular boss, width and length for a rectangle or slot, and cornerRadius only for a rounded rectangle.");
                    var width = edit.Diameter ?? edit.Width ?? shape.Width;
                    var length = edit.Diameter ?? edit.Length ?? shape.Length;
                    var size = edit.Size ?? feature.Size;
                    var target = shape with { Width = width, Length = length,
                        Radius = shape.Kind is "Circle" or "Slot" ? Math.Min(width,length)/2 : edit.Radius ?? shape.Radius };
                    var changed = false;
                    foreach (var (item,x,y) in SectionTargets(original, sections, feature, edit))
                    {
                        var desired = target with { X = x, Y = y };
                        if (desired == item.Profile && size == item.Size) continue;
                        var revised = BrepThroughHoleRevision.RevisePrism(body, item, desired, size, edit.Clearance, tolerance);
                        changed = true;
                        body = revised.Body;
                        for (int i = 0; i < generated.Count; i++)
                            if (generated[i].GeometricFaceIds.Any(id=>revised.Through.Contains(new(id))))
                                generated[i] = generated[i] with { Depth = generated[i].Depth + size - item.Size };
                    }
                    if (!changed) return Fail("Change a dimension or the feature center first.");
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException or NotSupportedException)
                { return Fail($"{edit.Name}: {e.Message}"); }
                continue;
            }
            if (operation is ImportedFaceOffset offset)
            {
                if (!names.Add(offset.Name) || Original(offset.Entry) is not { } target || !faces.TryGetValue(target, out var selectedFace))
                    return Fail("Choose an existing planar face and a unique offset name.");
                var before = body;
                if (offset.Faces.Count > 0)
                {
                    var moving = offset.Faces.Select(Original).Select(f => f is { } id && faces.TryGetValue(id, out var now) ? now : (FaceId?)null).ToArray();
                    if (moving.Contains(null)) return Fail($"{offset.Name}: An earlier edit removed one of these faces.");
                    var moved = BrepThroughHoleRevision.MoveFaces(body, moving.OfType<FaceId>().ToHashSet(), offset.By, tolerance, offset.Clearance);
                    if (!moved.IsSuccess) return Fail($"{offset.Name}: {moved.Diagnostics[0].Message}");
                    body = moved.Value.Body;
                    Remeasure(before);
                    continue;
                }
                var resized = BrepThroughHoleRevision.OffsetFace(body, selectedFace, offset.Value, offset.FinalSize, tolerance, offset.Clearance);
                if (!resized.IsSuccess) return Fail(resized.Diagnostics[0].Message);
                body = resized.Value.Body;
                Remeasure(before);
                continue;
            }
            if (operation is ImportedDrill drill)
            {
                if (!names.Add(drill.Name) || Original(drill.Entry) is not { } support || !faces.TryGetValue(support, out var entry))
                    return Fail("Choose an existing planar face and a unique hole name.");
                var cut = BrepThroughHoleRevision.DrillThrough(body, entry, drill.Center, drill.Diameter, tolerance, drill.Clearance, drill.Profile);
                if (!cut.IsSuccess) return Fail($"{drill.Name}: {cut.Diagnostics[0].Message} Move the center farther from edges and openings or reduce the diameter.");
                body = cut.Value.Body;
                var key = solid.Name + "." + drill.Name;
                var family = drill.Profile.Family;
                generated.Add(new(key, drill.Diameter, cut.Value.Depth, family, null, null)
                    { Name = drill.Name, GeometricFaceIds = [cut.Value.Wall.Value] });
                if (cut.Value.Recess is { } recess)
                {
                    var prefix = family.ToLowerInvariant();
                    var size = family + "Diameter";
                    recessSizes.Add(new(key + "." + size, drill.Name + "." + size, prefix + " diameter", recess.Diameter, null, null)
                        { StandardKind = "diameter", GeometricFaceIds = [recess.Wall.Value] });
                    recessSizes.Add(new(key + "." + family + "Depth", drill.Name + "." + family + "Depth", prefix + " depth", recess.Depth, null, null)
                        { GeometricFaceIds = [recess.DepthTarget.Value] });
                }
                continue;
            }

            var move = operation as FirmamentV2ReplacementDecl;
            var remove = operation as FirmamentV2RemovalDecl;
            var name = move?.RecognizedRegionName ?? remove!.RecognizedRegionName;
            var region = document.RecognizedRegions!.Single(r => r.BodyName == solid.Name && r.RegionName == name);
            var ids = region.FaceRefs.Select(Original).OfType<FaceId>().ToArray();
            if (ids.Length == 0 || ids.Length != region.FaceRefs.Count || !names.Add(move?.ReplacementFeatureName ?? name)
                || ids.Any(id => !faces.ContainsKey(id) || !edited.Add(id)))
                return Fail("Select each original hole only once.");
            if (region.Kind == "Bore" && remove is not null)
            {
                if (document.Pmi is { Count: > 0 } || document.PmiBlock?.Records.Count > 0)
                    return Fail("Rebind authored annotations before removing a hole.");
                var bore = BrepThroughHoleRevision.DiscoverBores(body, tolerance)
                    .SingleOrDefault(candidate => candidate.Faces.Length == ids.Length && candidate.Faces.All(ids.Contains));
                if (bore is null) return Fail("Select the complete original shaft, recess and floor. Partial edits are unsafe.");
                try { body = BrepThroughHoleRevision.FillBore(body, bore, remove.Within, tolerance); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or KeyNotFoundException)
                { return Fail(e.Message); }
                foreach (var id in ids) faces.Remove(id);
                continue;
            }
            if (original.GetFaceSurface(ids[0]).Cylinder is not { } cylinder
                || !ImportedHoleEvidenceAgrees(region, original, ids, 2 * cylinder.Radius))
                return Fail("Select a distinct, complete original bore for each operation. Edit an earlier change in place.");
            if (move is null)
            {
                if (document.Pmi is { Count: > 0 } || document.PmiBlock?.Records.Count > 0)
                    return Fail("Rebind authored annotations separately before removing a hole.");
                var fill = BrepThroughHoleRevision.Remove(body, new(name, ids, remove!.Within, tolerance));
                if (!fill.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(fill.Diagnostics);
                body = fill.Value.Body;
                foreach (var id in ids) faces.Remove(id);
                continue;
            }

            if (move.WorldCenter is not { } center || move.Within is null ||
                move.PlacementTarget.Split('"') is not [_, var entity, _] || Original(entity) is not { } cap)
                return Fail("Choose the original entry face and a Point3 center.");
            var revision = BrepThroughHoleRevision.Execute(body, new(move.ReplacementFeatureName, ids, cap, center,
                move.Radius * 2, move.Within, tolerance) { DestinationWithin = move.DestinationWithin });
            if (!revision.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(revision.Diagnostics);
            var change = revision.Value;
            body = change.Body;
            foreach (var id in ids) faces[id] = change.FaceCorrespondence[id];
            generated.Add(new(solid.Name + "." + move.ReplacementFeatureName, change.Diameter, change.Depth, "Shaft", null, null)
                { Name = move.ReplacementFeatureName, GeometricFaceIds = change.WallFaces.Select(id => id.Value).ToArray() });
        }

        IncludeChangedFaces(original, body, faces, edited);
        var carried = CarrySourcePmi(document, imported, original, body, faces, edited, solid.SourceSpan);
        if (!carried.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(carried.Diagnostics);
        // A source size on a revised hole is the requirement; a second, nominal one would compete with it.
        if (carried.Value.Transfer?.Consequences.Any(c => c.Kind is "DIMENSIONAL_SIZE" or "PROPERTY_DEFINITION") == true)
        {
            var governed = Step242SemanticPmiInspector.Inspect(imported.SourceText ?? File.ReadAllText(imported.NormalizedPath, System.Text.Encoding.UTF8)).Items
                .Where(i => carried.Value.Transfer.Consequences.Any(c => c.EntityId == i.EntityId && c.Kind is "DIMENSIONAL_SIZE" or "PROPERTY_DEFINITION"))
                .SelectMany(i => i.GeometricFaceEntityIds).Select(id => Original("#" + id)).OfType<FaceId>().Where(faces.ContainsKey).Select(id => faces[id].Value).ToHashSet();
            generated.RemoveAll(h => h.GeometricFaceIds.Any(governed.Contains));
        }
        var map = imported.TopologyMap.FaceEntityToFaceId.Keys.Where(k => Original(k) is { } id && faces.ContainsKey(id))
            .ToDictionary(k => k, k => "face-" + faces[Original(k)!.Value].Value);
        var bound = document with { Solids = [solid with { Primitive = imported with { RuntimeBody = body,
            // A wall the source split in halves may have become one face.
            TopologyMap = new(map, map.GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.First().Key)) } }] };
        var admission = ValidateV2PmiExportSupport(bound);
        if (!admission.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(admission.Diagnostics);
        var pmi = BuildV2SemanticPmi(bound, [], solid.Name, body: body).ToList();
        pmi.AddRange(generated);
        pmi.AddRange(recessSizes);
        var targets = ValidateImportedPmiTargets(pmi, body);
        if (!targets.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(targets.Diagnostics);
        var step = Step242Exporter.ExportBody(body, pmi, new Step242ExportOptions
        {
            ProductName = document.ModelName, ApplicationName = "Aetheris.Firmament.ImportedHoles",
            ImportedPmi = carried.Value.Transfer, BrepExportPreflightMode = BrepExportPreflightMode.Enforce,
            ImportedRecoveryToleranceMillimetres = tolerance
        });
        if (!step.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(step.Diagnostics);
        var reopened = Step242Importer.ImportBody(step.Value, new ImportPolicy(PcurveQualificationToleranceMillimetres: tolerance));
        if (!reopened.IsSuccess || reopened.Value.ImportQualification?.GeometryStatus != ImportQualificationStatus.Qualified)
            return Fail("The revised solid failed qualified STEP reimport.");
        var strategy = patterns.Length > 0 ? "hole-pattern-edit" : finishEdits.Length > 0 ? "finish-revision" : profiles.Length > 0 ? "prismatic-feature-edit" : offsets.Length > 0 ? "planar-face-offset" : "through-hole-batch";
        return KernelResult<FirmamentStepExportResult>.Success(new(step.Value, solid.Name, 0, "inline-step", strategy,
            InlineStepMigration: InlineStepMigrationReportBuilder.Build(bound, solid, emissionStrategy: strategy, residualSurgery: true))
        {
            RevisedStepQualification = reopened.Value.ImportQualification,
            RuntimeBody = body, RuntimeBodySourceName = solid.Name, RuntimeAdmissionDocument = bound, DocumentName = document.ModelName,
            RuntimeStepPmi = pmi, GeneratedSemanticPmi = [.. generated, .. recessSizes], RetainedPmi = carried.Value.Items,
            MaterializedFeatures = [.. FirmamentFeatureAccounting.Receipts(solid.Name, "Hole", generated.Select(g => g.Name!).ToArray()),
                .. patterns.SelectMany(e => FirmamentFeatureAccounting.Receipts(solid.Name, "EditHolePattern", [e.Name])),
                .. finishEdits.SelectMany(e => FirmamentFeatureAccounting.Receipts(solid.Name, e.Add ? "EdgeFinish" : e.Kind is null ? "RemoveFinish" : "ReplaceFinish", [e.Name])),
                .. profiles.SelectMany(p => FirmamentFeatureAccounting.Receipts(solid.Name, p.Operation, [p.Name])),
                .. offsets.SelectMany(o => FirmamentFeatureAccounting.Receipts(solid.Name, o.Faces.Count > 0 ? "MoveFaces" : "OffsetFace", [o.Name]))]
        }, [.. step.Diagnostics, .. SourcePmiWarnings(carried.Value, solid.Name, solid.SourceSpan)]);
    }

    private static IEnumerable<(StepPrism Section, double X, double Y)> SectionTargets(BrepBody original,
        IReadOnlyList<StepPrism> sections, StepPrism feature, ImportedPrismEdit edit)
    {
        if (!edit.Pattern)
        {
            yield return (feature, edit.X ?? feature.Profile.X, edit.Y ?? feature.Profile.Y);
            yield break;
        }
        var group = FirmamentImportedFeatures.SectionPatterns(sections).SingleOrDefault(g => g.Members.Contains(feature.Entity));
        var initial = FirmamentImportedFeatures.SectionPatterns(FirmamentImportedFeatures.EditableSections(original))
            .SingleOrDefault(g => g.Members.Contains(feature.Entity));
        if (group == null || initial == null || !group.Members.SequenceEqual(initial.Members))
            throw new ArgumentException("Select an unchanged complete grid of matching pockets or unbored bosses. Edit a single member separately.");
        if (edit.PitchX is <= 0 || edit.PitchY is <= 0 || group.Columns == 1 && edit.PitchX.HasValue || group.Rows == 1 && edit.PitchY.HasValue)
            throw new ArgumentException("Set a positive pitch only on axes with more than one member.");
        foreach (var item in sections.Where(s => group.Members.Contains(s.Entity)))
        {
            var dx = item.Profile.X - group.CenterX;
            var dy = item.Profile.Y - group.CenterY;
            yield return (item,
                (edit.X ?? group.CenterX) + (edit.PitchX is { } px ? Math.Round(dx / group.PitchX * 2) * px / 2 : dx),
                (edit.Y ?? group.CenterY) + (edit.PitchY is { } py ? Math.Round(dy / group.PitchY * 2) * py / 2 : dy));
        }
    }
}
