using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament;

public sealed record FirmamentImportedHoleRevisionReport(string Feature, string SourceHash,
    string SourceHashKind, string? SourceByteHash,
    string Strategy, bool SourceSemanticsExcluded, double ImportToleranceMillimetres,
    IReadOnlyList<int> RetiredWallFaces, IReadOnlyList<int> WallFaces, int EntryFace, int ExitFace,
    double Diameter, double Depth, ThroughHoleEditBounds Within, int PreservedFaces, int PreservedEdges,
    IReadOnlyDictionary<int, int> FaceCorrespondence)
{
    public ThroughHoleEditBounds? DestinationWithin { get; init; }
    public FirmamentSourcePmiReport? SourcePmi { get; init; }
}

public static partial class FirmamentBuildAndExport
{
    private static KernelResult<FirmamentStepExportResult> ExportPinnedImportedRevision(FirmamentV2Document document)
    {
        var solid = document.Solids.First(s => s.InlineStep?.SourceHashPin is not null);
        var blocks = document.ModifyBlocks ?? [];
        if (document.Solids.Count != 1 || blocks.Any(m => m.TargetSolid != solid.Name || m.ImportedDrills.Count + m.ImportedOffsets.Count + m.ImportedPatterns.Count + m.ImportedPrisms.Count + m.ImportedFinishEdits.Count == 0
                || m.SemanticHoles.Count != 0 || m.Regions.Count != 0 || m.Perforations is { Count: > 0 } || m.EdgeFinishes is { Count: > 0 })
            || document.Panels is { Count: > 0 } || document.LatticeFills is { Count: > 0 }
            || document.StandaloneLatticeFills is { Count: > 0 } || document.Threads is { Count: > 0 }
            || document.Replacements?.Any(r => r.Within is null) == true)
            return KernelResult<FirmamentStepExportResult>.Failure([new(KernelDiagnosticCode.ValidationFailed,
                KernelDiagnosticSeverity.Error,
                "firmament-inline-step-revision-required: Use bounded hole edits or planar face offsets on one pinned STEP solid. No imported geometry was emitted.", "FirmamentV2.InlineStep")
                { SourceSpan = solid.SourceSpan is { } span ? new(span.Start, span.Length) : null }]);
        if (blocks.Count > 0 || (document.Replacements?.Count ?? 0) + document.Removals.Count > 1 ||
            document.Removals.Any(r => document.RecognizedRegions!.Any(x => x.RegionName == r.RecognizedRegionName && x.Kind == "Bore")))
            return ExportImportedHoleBatch(document, solid);
        return document.Removals.Count == 1 ? ExportImportedHoleRemoval(document, solid, document.Removals[0])
            : ExportImportedHoleRevision(document, solid, document.Replacements![0]);
    }

    private static KernelResult<FirmamentStepExportResult> ExportImportedHoleRevision(FirmamentV2Document document,
        FirmamentV2SolidBinding solid, FirmamentV2ReplacementDecl replacement)
    {
        KernelResult<FirmamentStepExportResult> Failure(string message) => KernelResult<FirmamentStepExportResult>.Failure([
            new(KernelDiagnosticCode.ValidationFailed,KernelDiagnosticSeverity.Error,message,"FirmamentV2.ImportedHoleRevision")
            { SourceSpan=replacement.SourceSpan is {} span ? new(span.Start,span.Length) : null }]);
        var imported = solid.InlineStep!;
        if (imported.SourceHashPin is null || replacement.WorldCenter is null || replacement.Within is null)
            return Failure("firmament-imported-hole-binding-incomplete: A pinned source, Point3 center and within envelope are required.");
        var tolerance = imported.ImportToleranceMillimetres ?? 1e-3;
        var body = imported.RuntimeBody;
        if (body is null) return Failure("firmament-imported-hole-import-unavailable: The admitted immutable imported body is missing.");
        if (body.ImportQualification?.GeometryStatus != ImportQualificationStatus.Qualified)
            return Failure("firmament-imported-hole-import-unqualified: Required imported trims are not qualified at importTolerance. Inspect the import diagnostics; the tolerance is not widened automatically.");
        var region = document.RecognizedRegions!.Single(r => r.BodyName == solid.Name && r.RegionName == replacement.RecognizedRegionName);
        FaceId? Resolve(string entity) => imported.TopologyMap.TryResolveFaceEntity(entity, out var id) &&
            int.TryParse(id.AsSpan("face-".Length), out var number) ? new(number) : null;
        var selected = region.FaceRefs.Select(Resolve).ToArray();
        var marker = replacement.PlacementTarget.IndexOf("\"", StringComparison.Ordinal);
        var end = replacement.PlacementTarget.LastIndexOf('"');
        var entry = marker >= 0 && end > marker ? Resolve(replacement.PlacementTarget[(marker + 1)..end]) : null;
        if (selected.Any(id => id is null) || entry is null) return Failure("firmament-imported-hole-selection-unresolved: Resolve every wall and the entry support in the pinned source.");
        var edit = BrepThroughHoleRevision.Execute(body, new(replacement.ReplacementFeatureName, selected.Select(id => id!.Value).ToArray(), entry.Value,
            replacement.WorldCenter.Value, replacement.Radius * 2, replacement.Within, tolerance) { DestinationWithin = replacement.DestinationWithin });
        if (!edit.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(edit.Diagnostics.Select(d => d with
        {
            SourceSpan = replacement.SourceSpan is { } span ? new(span.Start, span.Length) : null
        }));
        var revised = edit.Value;
        if (!ImportedHoleEvidenceAgrees(region,body,selected.Select(id=>id!.Value),2 * body.GetFaceSurface(selected[0]!.Value).Cylinder!.Value.Radius))
            return Failure("firmament-imported-hole-evidence-mismatch: Authored evidence disagrees with the proved through-hole geometry.");
        var pmiAdmission = ValidateV2PmiExportSupport(document);
        if (!pmiAdmission.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(pmiAdmission.Diagnostics);
        var mapped = imported.TopologyMap.FaceEntityToFaceId.ToDictionary(p => p.Key, p =>
        {
            var old = Resolve(p.Key)!.Value; return "face-" + revised.FaceCorrespondence[old].Value;
        });
        var updatedSolid = solid with { Primitive = imported with { TopologyMap = new(mapped, mapped.ToDictionary(p => p.Value, p => p.Key)), RuntimeBody = revised.Body } };
        var bound = document with { Solids = document.Solids.Select(s => s.Name == solid.Name ? updatedSolid : s).ToArray() };
        var carried = CarrySourcePmi(document, imported, body, revised.Body, revised.FaceCorrespondence, revised.RetiredWallFaces, replacement.SourceSpan);
        if (!carried.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(carried.Diagnostics);
        // A source size on this hole is the requirement; a second, nominal one would compete with it.
        var sized = carried.Value.Transfer?.Consequences.Any(c => c.Kind == "DIMENSIONAL_SIZE") == true;
        if (sized && System.Math.Abs(body.GetFaceSurface(selected[0]!.Value).Cylinder!.Value.Radius * 2 - revised.Diameter) > 1e-8)
            return Failure("firmament-source-pmi-resize: A source size controls this hole. Keep its diameter or explicitly exclude and restate the source annotations.");
        var pmi = BuildV2SemanticPmi(bound, [], solid.Name, body: revised.Body).ToList();
        var generatedHolePmi = new Step242SemanticPmiHole(solid.Name + "." + replacement.ReplacementFeatureName, revised.Diameter, revised.Depth, "Shaft", null, null)
        {
            Name = replacement.ReplacementFeatureName,
            GeometricFaceIds = revised.WallFaces.Select(id => id.Value).ToArray()
        };
        if (!sized) pmi.Add(generatedHolePmi);
        var targetAdmission = ValidateImportedPmiTargets(pmi, revised.Body);
        if (!targetAdmission.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(targetAdmission.Diagnostics);
        var exported = Step242Exporter.ExportBody(revised.Body, pmi, new Step242ExportOptions
        {
            ProductName = document.ModelName,
            ApplicationName = "Aetheris.Firmament.ImportedHoleRevision",
            ImportedPmi = carried.Value.Transfer,
            BrepExportPreflightMode = BrepExportPreflightMode.Enforce,
            ImportedRecoveryToleranceMillimetres = tolerance
        });
        if (!exported.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(exported.Diagnostics);
        var reimport = Step242Importer.ImportBody(exported.Value, new ImportPolicy(PcurveQualificationToleranceMillimetres: tolerance));
        if (!reimport.IsSuccess || reimport.Value.ImportQualification?.GeometryStatus != ImportQualificationStatus.Qualified)
            return Failure("firmament-imported-hole-roundtrip-unqualified: The successor failed qualified STEP roundtrip.");
        IReadOnlyList<KernelDiagnostic> warnings = imported.GeometryOnly ? [new(KernelDiagnosticCode.ValidationFailed,KernelDiagnosticSeverity.Warning,
            "firmament-inline-step-source-semantics-excluded: geometryOnly explicitly excludes the imported annotation layer. The original source file remains unchanged; replacement-hole PMI is generated from the authored feature.","FirmamentV2.InlineStep")
            {SourceSpan=solid.SourceSpan is {} span?new(span.Start,span.Length):null}]
            : [.. exported.Diagnostics, .. SourcePmiWarnings(carried.Value, replacement.ReplacementFeatureName, replacement.SourceSpan)];
        return KernelResult<FirmamentStepExportResult>.Success(new(exported.Value, solid.Name, 0, "inline-step-revision", "through-hole-suppression-reinsertion",
            DatumInspection: pmi.OfType<Step242SemanticPmiDatum>().Select(d => new FirmamentPmiInspectionDatum(d.Label, "planar", d.Target)).ToArray(),
            DimensionInspection: pmi.OfType<Step242SemanticPmiHole>().Select(h => new FirmamentPmiInspectionDimension(
                "Diameter", h.FeatureId, null, h.Diameter, "imported-hole-revision-pmi", h.Name)).ToArray(),
            InlineStepMigration: InlineStepMigrationReportBuilder.Build(document, solid, true, true, "through-hole-suppression-reinsertion", true))
        {
            GeneratedSemanticPmi = sized ? [] : [generatedHolePmi],
            RetainedPmi = carried.Value.Items,
            DocumentName = document.ModelName,
            RuntimeStepPmi = pmi,
            RevisedStepQualification = reimport.Value.ImportQualification,
            RuntimeBody = revised.Body,
            RuntimeBodySourceName = solid.Name,
            RuntimeAdmissionDocument = bound,
            ImportedHoleRevision = new(replacement.ReplacementFeatureName, imported.SourceHashPin, imported.TextHashPin ? "sha256-utf8-lf" : "sha256-bytes", imported.SourceByteHash, "ThroughHoleSuppressionReinsertion", imported.GeometryOnly, tolerance,
                revised.RetiredWallFaces.Select(id => id.Value).ToArray(), revised.WallFaces.Select(id => id.Value).ToArray(), revised.EntryFace.Value, revised.ExitFace.Value,
                revised.Diameter, revised.Depth, revised.Within, revised.PreservedFaces, revised.PreservedEdges, revised.FaceCorrespondence.ToDictionary(p => p.Key.Value, p => p.Value.Value)) { DestinationWithin = revised.DestinationWithin, SourcePmi = SourcePmiReport(carried.Value) }
        }, warnings);
    }

    static bool ImportedHoleEvidenceAgrees(FirmamentV2RecognizedRegion region, BrepBody body,
        IEnumerable<FaceId> selected, double diameter)
    {
        if (region.Evidence is not {} evidence) return true;
        if (evidence.Radius is {} r && System.Math.Abs(r * 2 - diameter) > 1e-6 || evidence.Through == false
            || evidence.SurfaceFamilies.Any(f => f != "cylindrical")) return false;
        foreach (var id in selected)
        {
            if (body.GetFaceSurface(id).Cylinder is not {} cylinder) return false;
            var axis = System.Math.Abs(cylinder.Axis.X) > .99 ? 0 : System.Math.Abs(cylinder.Axis.Y) > .99 ? 1 : 2;
            if (evidence.Axis is {} word && word.TrimStart('+', '-').ToUpperInvariant() != new[]{"X", "Y", "Z"}[axis]) return false;
            if (evidence.Center is {} point)
            {
                var radial = axis switch
                {
                    0 => new[]{cylinder.Origin.Y, cylinder.Origin.Z},
                    1 => new[]{cylinder.Origin.X, cylinder.Origin.Z},
                    _ => new[]{cylinder.Origin.X, cylinder.Origin.Y}
                };
                if (System.Math.Abs(radial[0] - point.U) > 1e-6 || System.Math.Abs(radial[1] - point.V) > 1e-6) return false;
            }
        }
        return true;
    }
}
