using System.Globalization;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament;

/// <summary>
/// Manufacturing policy rules that need the built body: a part's faces and edges against the process's
/// smallest feature, and its concave faces against the smallest cutter. A document with no manufacturing
/// policy, or whose policies declare neither member, is not checked: geometry studies and benchmark cases
/// may build faces far below any process resolution, which is exactly what a part must not do.
/// </summary>
public static partial class FirmamentBuildAndExport
{
    private static readonly string[] FeatureSizeProcesses = ["CNC", "Additive", "FDM", "SheetMetal"];

    private static KernelResult<FirmamentStepExportResult> EnforceBuiltBodyDfm(string source, string? sourceDirectory,
        KernelResult<FirmamentStepExportResult> export)
    {
        if (!export.IsSuccess) return export;
        var document = export.Value.RuntimeAdmissionDocument ?? ParseSemanticSource(source, sourceDirectory).Document;
        if (document is null) return export;

        var rules = new List<(FirmamentManufacturingPolicyResolver.Policy Policy, string Member, double Limit)>();
        var diagnostics = new List<KernelDiagnostic>();
        foreach (var process in FeatureSizeProcesses)
            foreach (var policy in FirmamentManufacturingPolicyResolver.Resolve(document, process, source))
            {
                Rule(policy, "MinimumFeatureSize");
                if (process == "CNC") Rule(policy, "MinimumToolRadius");
            }
        if (diagnostics.Count > 0) return KernelResult<FirmamentStepExportResult>.Failure(diagnostics);
        if (rules.Count == 0) return export;

        // Routes that write STEP and keep no body are checked on the body their STEP carries.
        var body = export.Value.RuntimeBody;
        if (body is null)
        {
            var imported = Step242Importer.ImportBody(export.Value.StepText);
            if (!imported.IsSuccess) return export;
            body = imported.Value;
        }
        // Exact face areas integrate over pcurves; a runtime body may carry none. Trace them on a copy.
        if (body.Topology.Faces.Any(face => !BrepBoundaryVolume.TryFaceTerm(body, face.Id, out _, out _)))
        {
            body = body.Clone();
            BrepPcurveRecovery.Populate(body.Topology, body.Geometry, body.Bindings);
        }
        var names = (export.Value.RuntimeCorrespondence?.Descendants ?? [])
            .Where(d => d.Face is not null && !d.IsTopologyAlias)
            .GroupBy(d => d.Face!.Value)
            .ToDictionary(g => g.Key, g => g.First().FirmamentSelector ?? g.First().StableId);
        string Name(FaceId face) => names.TryGetValue(face, out var name) ? $"'{name}'" : $"face {face.Value}";

        foreach (var (policy, member, limit) in rules)
        {
            if (member == "MinimumFeatureSize")
            {
                foreach (var face in body.Topology.Faces)
                    if (Width(body, face) is { } width && width < limit)
                        diagnostics.Add(Error($"{FirmamentV2Parser.DfmFeatureBelowProcessResolution}: {Name(face.Id)} is {Mm(width)} wide "
                            + $"(twice its area over its perimeter); policy '{policy.Name}' requires {member} {Mm(limit)}."));
                foreach (var edge in body.Topology.Edges)
                    if (Length(body, edge.Id) is { } length && length > 1e-9 && length < limit)
                        diagnostics.Add(Error($"{FirmamentV2Parser.DfmFeatureBelowProcessResolution}: an edge of {Faces(edge.Id)} is {Mm(length)} long; "
                            + $"policy '{policy.Name}' requires {member} {Mm(limit)}."));
            }
            else
            {
                foreach (var face in body.Topology.Faces)
                    if (ConcaveRadius(body, face.Id) is { } radius && radius < limit)
                        diagnostics.Add(Error($"{FirmamentV2Parser.DfmConcaveRadiusBelowToolRadius}: {Name(face.Id)} is concave with radius {Mm(radius)}, "
                            + $"tighter than a cutter of radius {Mm(limit)} can reach; policy '{policy.Name}' requires {member} {Mm(limit)}."));
            }
        }
        return diagnostics.Count == 0 ? export : KernelResult<FirmamentStepExportResult>.Failure(diagnostics);

        void Rule(FirmamentManufacturingPolicyResolver.Policy policy, string member)
        {
            if (!policy.Members.Keys.Any(key => string.Equals(key, member, StringComparison.OrdinalIgnoreCase))) return;
            if (FirmamentManufacturingPolicyResolver.TryLength(policy, member, document.Units, out var value)) rules.Add((policy, member, value));
            else diagnostics.Add(Error($"{FirmamentV2Parser.DfmConceptUnitMismatch}: policy '{policy.Name}' member '{member}' expects Length in '{document.Units}'."));
        }

        string Faces(EdgeId edge)
        {
            var adjacent = body.Topology.Faces.Where(face => face.LoopIds.Any(loop => body.Topology.GetLoop(loop).CoedgeIds
                .Any(coedge => body.Topology.GetCoedge(coedge).EdgeId == edge))).Select(face => Name(face.Id)).Distinct().ToArray();
            return adjacent.Length == 0 ? "the body" : string.Join(" and ", adjacent);
        }
    }

    /// <summary>Twice a face's area over its perimeter: a strip's width, a disk's radius. Null when the
    /// face's area has no exact boundary integral.</summary>
    private static double? Width(BrepBody body, Face face)
    {
        if (!BrepBoundaryVolume.TryFaceTerm(body, face.Id, out var term, out _)) return null;
        var perimeter = 0d;
        foreach (var loop in face.LoopIds)
            foreach (var coedge in body.Topology.GetLoop(loop).CoedgeIds)
                perimeter += Length(body, body.Topology.GetCoedge(coedge).EdgeId) ?? 0d;
        return perimeter > 0 ? 2 * double.Abs(term.Area) / perimeter : null;
    }

    private static double? Length(BrepBody body, EdgeId edge)
    {
        if (StepLoopOrientation.Sample(body, edge) is not { Count: > 1 } points) return null;
        var length = 0d;
        for (var i = 1; i < points.Count; i++) length += (points[i] - points[i - 1]).Length;
        return length;
    }

    /// <summary>
    /// The radius of a face that curves towards the material's outside, where a cutter must fit: a
    /// cylinder, sphere or torus face whose outward normal points at its centre of curvature, the face
    /// opposed to its surface (cylinder, sphere: the surface's normal points away from its axis or centre;
    /// torus: away from its tube's centre, the minor radius). Null for other faces.
    /// </summary>
    private static double? ConcaveRadius(BrepBody body, FaceId face)
    {
        if (!body.Bindings.TryGetFaceBinding(face, out var binding) || binding.Orientation.IsAlignedWithSurface) return null;
        if (!body.TryGetFaceSurfaceGeometry(face, out var surface) || surface is null) return null;
        return surface.Cylinder?.Radius ?? surface.Sphere?.Radius ?? surface.Torus?.MinorRadius;
    }

    private static string Mm(double value) => value.ToString("0.######", CultureInfo.InvariantCulture) + " mm";

    private static KernelDiagnostic Error(string message) =>
        new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, message, "FirmamentV2.DfmEnforcement");
}
