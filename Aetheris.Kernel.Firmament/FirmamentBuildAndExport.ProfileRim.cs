using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    private static IEnumerable<ResolvedProfile2D> RimSupportProfiles(string source,
        IReadOnlyDictionary<string, ResolvedProfile2D> profiles, PrismaticSectionStackConstruction stack)
    {
        var stock = stack.Feature.Operations.Where(o => o.Intent == PrismaticProfileIntent.Base).ToArray();
        if (ProfileBoundaryChamferSourceBinder.HasHostBoundaryFinish(source) && stock.Length == 1)
            return profiles.Where(p => p.Key == stock[0].ProfileReference).Select(p => p.Value);
        return profiles.Values.OrderBy(p => p.Name, StringComparer.Ordinal);
    }

    /// <summary>The span of the named EdgeFinish in the text the author wrote: the Compose builds from an adapter of the
    /// model's body, whose offsets are not the author's.</summary>
    private static KernelDiagnosticSourceSpan? AuthoredFinishSpan(string? authored, string? name) =>
        authored is null || name is null ? null
            : ProfileBoundaryChamferSourceBinder.FinishDeclarations(authored).Where(d => d.Name?.Text == name).ToArray() is [var only]
                ? new(only.Span.Start, only.Span.Length) : null;

    /// <summary>A rim finish that collides with a named cavity is located at that cavity's name: the more precise place.</summary>
    private static KernelDiagnosticSourceSpan? AuthoredCollisionSpan(string? authored, string message)
    {
        if (authored is null || System.Text.RegularExpressions.Regex.Match(message, @"^ProfileRimFinishCavityInterference:(?<name>[A-Za-z_]\w*):") is not { Success: true } match) return null;
        return FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(authored).Document)
            .Where(d => d.Name?.Text == match.Groups["name"].Value).ToArray() is [var only] ? new(only.Name!.Span.Start, only.Name.Span.Length) : null;
    }

    private static KernelResult<FirmamentStepExportResult> ExportComposedProfileRim(string source,
        PrismaticSectionStackConstruction stack, ResolvedProfile2D profile, ProfileBoundaryChamferTarget target,
        double amount, bool fillet, double clearance, PrismaticSectionStackEmissionResult emitted, FirmamentV2Document? document, string? authored = null)
    {
        var declaration = ProfileBoundaryChamferSourceBinder.FinishDeclarations(source)
            .Single(d => $"edgefinish:{d.Name?.Text}" == target.StableId);
        KernelResult<FirmamentStepExportResult> Fail(IEnumerable<string> messages) => KernelResult<FirmamentStepExportResult>.Failure(
            messages.Select(message => new KernelDiagnostic(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
                message, "Firmament.ProfileRimFinish") { SourceSpan = new(declaration.Span.Start, declaration.Span.Length),
                    OriginalSourceSpan = AuthoredCollisionSpan(authored, message) ?? AuthoredFinishSpan(authored, declaration.Name?.Text) }).ToArray());
        var planned = ProfileRimCavityRetention.TryPlan(stack, profile, target, amount, fillet, clearance, emitted);
        if (!planned.Succeeded || planned.Body is null || planned.Correspondence is null) return Fail(planned.Diagnostics);
        if (!FirmamentManifoldChecker.IsManifold(planned.Body)) return Fail(["ProfileRimFinishNonManifold"]);
        var named = NameComposeFaces(planned.Correspondence, planned.Body, stack.Feature, target.StableId["edgefinish:".Length..]);
        var pmi = Array.Empty<Step242SemanticPmi>();
        if (document is not null)
        {
            var support = ValidateV2PmiExportSupport(document);
            if (!support.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(support.Diagnostics);
            var features = (stack.Feature.ShaftHoles ?? []).ToDictionary(h => h.Name, h => h.StableId, StringComparer.Ordinal);
            foreach (var hole in stack.Feature.CounterboreHoles ?? []) features[hole.Name] = hole.StableId;
            foreach (var hole in stack.Feature.CountersinkHoles ?? []) features[hole.Name] = hole.StableId;
            foreach (var drill in stack.Feature.ConstructionPlaneBlindDrills ?? []) features.TryAdd(drill.Name, $"hole:{stack.Feature.Name}.{drill.Name}");
            pmi = BuildV2SemanticPmi(document, [], stack.Feature.Name, features, named, planned.Body,
                ComposeOperationCapFaces(stack.Feature, planned.Body, named), stack.Feature).ToArray();
        }
        var step = Step242Exporter.ExportBody(planned.Body, pmi, new Step242ExportOptions {
            ProductName = stack.Feature.Name, ApplicationName = "Aetheris.ProfileRimFinish", BrepExportPreflightMode = BrepExportPreflightMode.Enforce,
            BrepExportPreflightPolicy = BrepExportPreflightPolicy.TrustedProductionRoute });
        if (!step.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(step.Diagnostics);
        var imported = Step242Importer.ImportBody(step.Value);
        if (!imported.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(imported.Diagnostics);
        if (!FirmamentManifoldChecker.IsManifold(imported.Value)) return Fail(["ProfileRimFinishRoundtripNonManifold"]);
        return KernelResult<FirmamentStepExportResult>.Success(new(step.Value, stack.Feature.Name, 0,
            "profile-rim-cavities", "ProfileRimCavityRetention",
            DatumInspection: document?.Pmi?.Where(p => p.Kind == FirmamentV2PmiKind.DatumPlane).Select(p => new FirmamentPmiInspectionDatum(p.Name, "planar", p.Target)).ToArray() ?? [],
            DimensionInspection: document?.Pmi?.Where(p => p.Kind == FirmamentV2PmiKind.HoleDiameter).Select(p => new FirmamentPmiInspectionDimension("Diameter", p.Target, null, p.Value ?? 0d, "explicit-v2-record-pmi", p.Name)).ToArray() ?? [],
            Features: CompositionHoleReports(stack.Feature, planned.Body, named),
            EngineeringFeatures: EngineeringFeatureReports(stack.Feature).Append(new FirmamentEngineeringFeatureReport(
                target.StableId["edgefinish:".Length..], "EdgeFinish", target.StableId, target.HostBodyId, target.Side.ToString(),
                $"{target.ProfileId}.{target.LoopId}", amount, fillet ? "Radius" : "Distance", "Remove", PolicySource: fillet ? "Fillet" : "Chamfer",
                MaterializationRoute: "ProfileRimCavityRetention")).ToArray())
        {
            RuntimeStepPmi = pmi,
            RuntimeBody = planned.Body, RuntimeCorrespondence = named, RuntimeBodySourceName = stack.Feature.Name,
            EdgeFinishPlanning = planned.PlanningEvidence,
            MaterializedFeatures = FirmamentFeatureAccounting.Composition(stack, planned.Correspondence)
                .Concat(FirmamentFeatureAccounting.ProfileFinish(source, target.StableId["edgefinish:".Length..], target.HostBodyId)).ToArray()
        });
    }
}
