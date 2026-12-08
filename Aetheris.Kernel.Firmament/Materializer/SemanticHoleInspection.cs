using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Materializer;

public sealed record SemanticHoleSourceInspectionEvidence(
    string FeatureId, string PlacementKind, string? ConstructionPlaneId, string? SourceConceptPlaneId,
    double[]? FrameOrigin, double[]? AxisX, double[]? AxisY, double[]? AxisZ,
    double[] LocalCenter, double[]? WorldMouthCenter, double Diameter, double Radius,
    string Extent, double[]? HostInterval, string? PlanId, string? SourceSpan,
    double? DeclaredDepth = null, double? ShaftDepth = null, double? TipLength = null, double? TotalDepth = null, double? PointAngle = null,
    HoleHostTraversalEvidence? HostTraversal = null, HoleEndConditionContractEvidence? Contract = null,
    FirmamentStockFrame? StockFrame = null);

/// <summary>
/// One hole in a Box, inspected. <see cref="SourceStableId"/> is the correspondence source of the hole's topology,
/// which selections name.
/// </summary>
public sealed record SemanticHoleInspectionResult(bool Succeeded, string? HoleId, BrepBody? Body, SemanticTopologyCorrespondence? Correspondence, IReadOnlyList<string> Diagnostics, SemanticHoleSourceInspectionEvidence? Evidence = null)
{
    public string? SourceStableId => HoleId is null ? null : "hole:" + HoleId;
}

/// <summary>The Box a semantic hole is inspected against: XY-centred, Z from <see cref="ZMin"/> to <see cref="ZMax"/>.</summary>
internal sealed record AirHoleSimpleShaftHost(
    double Width,
    double Depth,
    double ZMin,
    double ZMax,
    string TopFaceName = "top",
    string BottomFaceName = "bottom",
    FirmamentStockFrame? StockFrame = null)
{
    public double Thickness => ZMax - ZMin;
}

/// <summary>
/// Inspects one hole in one Box: the source placement, the host interval the drill crosses and the end-condition
/// contract, with the body and its correspondence built by the production route the document compiles through.
/// </summary>
public static class SemanticHoleInspection
{
    private const double Tolerance = 1e-9;

    public static SemanticHoleInspectionResult Inspect(FirmamentV2Document document, string source, string? sourceDirectory = null)
    {
        var holes = FirmamentV2SemanticHoleLowering.LowerSemanticHoles(document);
        var binding = document.Solids.FirstOrDefault();
        if (holes.Count != 1 || binding?.Primitive is not FirmamentV2BoxRecord box || box.Size.Count != 3)
            return new(false, null, null, null, ["MissingCorrespondenceEvidence: bounded inspection requires one shaft hole in one Box host."]);
        var host = FirmamentStockFrame.ForBox(box.Size[0], box.Size[1], box.Size[2]).CreateHoleHost();
        var feature = holes[0];
        var placement = feature.ConstructionPlanePlacement;
        var drill = feature.Termination as AirHoleTermination.DrillPoint;
        var tipLength = drill is null ? (double?)null : feature.Shaft.Radius / Math.Tan(drill.PointAngleDegrees * Math.PI / 360d);
        double? declaredDepth = feature.EndCondition switch { AirHoleEndCondition.ShaftDepth d => d.Value, AirHoleEndCondition.TotalDepth d => d.Value, _ => null };
        double? shaftDepth = drill is null ? null : feature.EndCondition switch { AirHoleEndCondition.ShaftDepth d => d.Value, AirHoleEndCondition.TotalDepth d => d.Value - tipLength!.Value, _ => null };
        double? totalDepth = drill is null || shaftDepth is null ? null : shaftDepth.Value + tipLength!.Value;

        var diagnostics = new List<string>();
        HoleHostTraversalEvidence? traversal = null;
        HoleEndConditionContractEvidence? contract = null;
        double? hostDepth = null;
        if (placement is not null && !AdmitConstructionPlaneHole(feature, host, placement, diagnostics, out traversal, out contract, out hostDepth))
            return new(false, feature.FeatureId, null, null, diagnostics.Distinct().ToArray(), Evidence(feature, placement, host, hostDepth, traversal, contract, declaredDepth, shaftDepth, tipLength, totalDepth, drill));

        var built = FirmamentBuildAndExport.CompileForMeasurement(source, sourceDirectory);
        if (!built.IsSuccess || built.Value.RuntimeBody is null || built.Value.RuntimeCorrespondence is null)
        {
            diagnostics.AddRange(built.Diagnostics.Select(d => d.Message));
            if (built.IsSuccess) diagnostics.Add("MissingCorrespondenceEvidence: the compiled body published no runtime correspondence.");
            return new(false, feature.FeatureId, null, null, diagnostics.Distinct().ToArray(), Evidence(feature, placement, host, hostDepth, traversal, contract, declaredDepth, shaftDepth, tipLength, totalDepth, drill));
        }
        var correspondence = built.Value.RuntimeCorrespondence;
        if (!correspondence.Descendants.Any(d => d.SourceStableId == "hole:" + feature.FeatureId))
            diagnostics.Add($"MissingCorrespondenceEvidence: the compiled body has no topology from hole '{feature.FeatureId}'.");
        return new(diagnostics.Count == 0, feature.FeatureId, built.Value.RuntimeBody, correspondence, diagnostics,
            Evidence(feature, placement, host, hostDepth, traversal, contract, declaredDepth, shaftDepth, tipLength, totalDepth, drill));
    }

    private static SemanticHoleSourceInspectionEvidence Evidence(AirHoleFeature feature, AirConstructionPlaneHolePlacement? placement, AirHoleSimpleShaftHost host,
        double? hostDepth, HoleHostTraversalEvidence? traversal, HoleEndConditionContractEvidence? contract,
        double? declaredDepth, double? shaftDepth, double? tipLength, double? totalDepth, AirHoleTermination.DrillPoint? drill)
    {
        double[] Vector(Vector3D v) => [v.X, v.Y, v.Z];
        return placement is null
            ? new(feature.FeatureId, "FaceLocal", null, null, null, null, null, null,
                [feature.Placement.U, feature.Placement.V], null, feature.Shaft.Diameter, feature.Shaft.Radius, feature.EndCondition.Kind.ToString(), null, null, null,
                declaredDepth, shaftDepth, tipLength, totalDepth, drill?.PointAngleDegrees, StockFrame: host.StockFrame)
            : new(feature.FeatureId, "ConstructionPlane", placement.ConstructionPlaneId, placement.SourceConceptPlaneId,
                [placement.FrameOrigin.X, placement.FrameOrigin.Y, placement.FrameOrigin.Z], Vector(placement.AxisX.ToVector()), Vector(placement.AxisY.ToVector()), Vector(placement.AxisZ.ToVector()),
                [placement.LocalCenterX, placement.LocalCenterY], [placement.WorldMouthCenter.X, placement.WorldMouthCenter.Y, placement.WorldMouthCenter.Z],
                feature.Shaft.Diameter, feature.Shaft.Radius, feature.EndCondition.Kind.ToString(), hostDepth is { } depth ? [0d, depth] : null,
                null, placement.SourceSpan, declaredDepth, shaftDepth, tipLength, totalDepth, drill?.PointAngleDegrees, traversal, contract, host.StockFrame);
    }

    /// <summary>
    /// The drill from a Construction Plane crosses the Box along the plane's local Z: the mouth must sit on the Box,
    /// the plane frame must be a signed permutation of the Box axes, and a DrillPoint must stop inside the material.
    /// </summary>
    private static bool AdmitConstructionPlaneHole(AirHoleFeature feature, AirHoleSimpleShaftHost host, AirConstructionPlaneHolePlacement placement,
        List<string> diagnostics, out HoleHostTraversalEvidence? traversal, out HoleEndConditionContractEvidence? contract, out double? hostDepth)
    {
        traversal = null; contract = null; hostDepth = null;
        if (!feature.IsValid)
        {
            diagnostics.AddRange(feature.Diagnostics.Select(d => $"semantic diagnostic {d.Code}: {d.Message}"));
            return false;
        }
        if (feature.EndCondition is not AirHoleEndCondition.ThroughAll && feature.Termination is not AirHoleTermination.DrillPoint)
        {
            diagnostics.Add("HoleConstructionPlaneExtentUnsupported: Construction Plane bounded holes require DrillPoint termination and explicit ShaftDepth or TotalDepth.");
            return false;
        }
        if (feature.Stack.Kind != AirHoleStackKind.SimpleShaft)
        {
            diagnostics.Add("HoleConstructionPlaneHostUnsupported: construction-plane holes admit a simple Box host and simple cylindrical shaft only.");
            return false;
        }
        if (!IsSignedAxis(placement.AxisX) || !IsSignedAxis(placement.AxisY) || !IsSignedAxis(placement.AxisZ) ||
            Math.Abs(placement.AxisX.ToVector().Dot(placement.AxisY.ToVector())) > Tolerance ||
            Math.Abs(placement.AxisX.ToVector().Dot(placement.AxisZ.ToVector())) > Tolerance ||
            Math.Abs(placement.AxisY.ToVector().Dot(placement.AxisZ.ToVector())) > Tolerance)
        {
            diagnostics.Add("HoleConstructionPlaneOrientationUnsupported: admitted Box host requires a proper signed-permutation Construction Plane frame.");
            return false;
        }

        var local = new[] { -host.Width / 2d, host.Width / 2d }
            .SelectMany(x => new[] { -host.Depth / 2d, host.Depth / 2d }.SelectMany(y => new[] { host.ZMin, host.ZMax }.Select(z => new Point3D(x, y, z))))
            .Select(point =>
            {
                var delta = point - placement.FrameOrigin;
                return (X: delta.Dot(placement.AxisX.ToVector()), Y: delta.Dot(placement.AxisY.ToVector()), Z: delta.Dot(placement.AxisZ.ToVector()));
            }).ToArray();
        var xmin = local.Min(p => p.X); var xmax = local.Max(p => p.X); var ymin = local.Min(p => p.Y); var ymax = local.Max(p => p.Y);
        var zmin = local.Min(p => p.Z); var zmax = local.Max(p => p.Z);
        if (Math.Abs(zmin) > Tolerance || zmax <= Tolerance)
        {
            diagnostics.Add($"HoleDirectionDoesNotEnterHost: mouth localZ interval is [{zmin:R},{zmax:R}], expected [0,+). constructionPlane={placement.ConstructionPlaneId}");
            return false;
        }
        hostDepth = zmax;
        var radius = feature.Shaft.Radius;
        var footprintSupported = placement.LocalCenterX - radius >= xmin - Tolerance && placement.LocalCenterX + radius <= xmax + Tolerance &&
            placement.LocalCenterY - radius >= ymin - Tolerance && placement.LocalCenterY + radius <= ymax + Tolerance;
        var axis = placement.AxisZ.ToVector();
        traversal = new HoleHostTraversalEvidence(
            feature.FeatureId, feature.TargetBodyId ?? "semantic-hole-host", placement.ConstructionPlaneId,
            [placement.WorldMouthCenter.X, placement.WorldMouthCenter.Y, placement.WorldMouthCenter.Z], [axis.X, axis.Y, axis.Z], radius,
            HoleHostTraversalClassification.OneContiguousInterval,
            [new HoleHostMaterialIntervalEvidence(0d, zmax, "box:single-material-span", "BoxSignedPermutation", footprintSupported, "Mouth", "FarBoundary")],
            ["HostMaterialIntervalQuery:BoxSignedPermutation", "HostMaterialSpan:[0," + zmax.ToString("R") + "]"]);
        contract = HoleEndConditionContract.Evaluate(feature, traversal);
        diagnostics.AddRange(traversal.Diagnostics);
        diagnostics.AddRange(contract.Diagnostics);
        if (!footprintSupported)
        {
            diagnostics.Add("HoleMouthMissesHost: local circular mouth does not lie fully within the admitted Box cross-section.");
            return false;
        }
        if (!contract.MouthInsideMaterial || !contract.ContractSatisfied) return false;
        diagnostics.Clear();
        return true;
    }

    private static bool IsSignedAxis(Direction3D axis)
    {
        var values = new[] { Math.Abs(axis.ToVector().X), Math.Abs(axis.ToVector().Y), Math.Abs(axis.ToVector().Z) };
        return values.Count(v => Math.Abs(v - 1d) <= Tolerance) == 1 && values.Count(v => v <= Tolerance) == 2;
    }
}
