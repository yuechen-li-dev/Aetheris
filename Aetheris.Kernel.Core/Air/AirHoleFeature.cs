using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Air;

internal enum AirHoleEndConditionKind { ThroughAll, Depth, ShaftDepth, TotalDepth, ThroughNext }
internal enum AirHoleTerminationKind { FlatBottom, DrillPoint }
internal enum AirHoleLoweringRouteKind { NotLowered, SimpleShaftProfileStackCandidate, StackedProfileStackCandidate }
internal enum AirHoleStackKind { SimpleShaft, Counterbore, Countersink }
internal enum AirHoleStackComponentKind { Shaft, Counterbore, Countersink }

internal sealed record AirHoleFeature(
    string Name,
    string FeatureId,
    string? TargetBodyId,
    AirHolePlacement Placement,
    AirHoleAxis Axis,
    AirHoleShaft Shaft,
    AirHoleEndCondition EndCondition,
    AirHoleTermination Termination,
    AirHoleStack Stack,
    AirProvenance Provenance,
    IReadOnlyList<AirDiagnostic> Diagnostics)
{
    public const string Milestone = "HOLE-X1";
    public const string UnsupportedCounterboreDiagnostic = "hole-x1-counterbore-deferred";
    public const string UnsupportedCountersinkDiagnostic = "hole-x1-countersink-deferred";
    public const string UnsupportedThreadDiagnostic = "hole-x1-thread-deferred";

    public bool IsValid => Diagnostics.All(d => d.Severity != AirDiagnosticSeverity.Error);
    public AirConstructionPlaneHolePlacement? ConstructionPlanePlacement => Placement as AirConstructionPlaneHolePlacement;

    public static AirHoleFeature CreateSimpleShaft(
        string name,
        string featureId,
        string? targetBodyId,
        AirFaceLocalHolePlacement placement,
        AirHoleAxis axis,
        AirHoleShaft shaft,
        AirHoleEndCondition endCondition,
        AirProvenance? provenance = null)
    {
        var diagnostics = Validate(name, featureId, placement, axis, shaft, endCondition).ToArray();
        return new AirHoleFeature(
            name,
            featureId,
            targetBodyId,
            placement,
            axis,
            shaft,
            endCondition,
            new AirHoleTermination.FlatBottom(),
            AirHoleStack.SimpleShaft(shaft, endCondition),
            provenance ?? DefaultProvenance(name, featureId),
            diagnostics);
    }

    public static AirHoleFeature CreateConstructionPlaneSimpleShaft(
        string name,
        string featureId,
        string? targetBodyId,
        AirConstructionPlaneHolePlacement placement,
        AirHoleShaft shaft,
        AirHoleEndCondition endCondition,
        AirProvenance? provenance = null,
        AirHoleTermination? termination = null)
    {
        var resolvedTermination = termination ?? new AirHoleTermination.FlatBottom();
        var diagnostics = ValidateConstructionPlane(name, featureId, placement, shaft, endCondition, resolvedTermination).ToArray();
        return new AirHoleFeature(name, featureId, targetBodyId, placement,
            new AirHoleAxis(placement.AxisZ, false), shaft, endCondition, resolvedTermination, AirHoleStack.SimpleShaft(shaft, endCondition),
            provenance ?? DefaultProvenance(name, featureId), diagnostics);
    }


    public static AirHoleFeature CreateCounterbore(
        string name,
        string featureId,
        string? targetBodyId,
        AirFaceLocalHolePlacement placement,
        AirHoleAxis axis,
        AirHoleShaft shaft,
        AirHoleEndCondition endCondition,
        AirHoleCounterboreComponent counterbore,
        AirProvenance? provenance = null)
    {
        var stack = AirHoleStack.Counterbore(counterbore, new AirHoleShaftComponent(shaft.Diameter, endCondition));
        var diagnostics = Validate(name, featureId, placement, axis, shaft, endCondition).Concat(ValidateStack(stack, shaft, endCondition)).ToArray();
        return new AirHoleFeature(name, featureId, targetBodyId, placement, axis, shaft, endCondition, new AirHoleTermination.FlatBottom(), stack, provenance ?? DefaultProvenance(name, featureId), diagnostics);
    }

    public static AirHoleFeature CreateCountersink(
        string name,
        string featureId,
        string? targetBodyId,
        AirFaceLocalHolePlacement placement,
        AirHoleAxis axis,
        AirHoleShaft shaft,
        AirHoleEndCondition endCondition,
        AirHoleCountersinkComponent countersink,
        AirProvenance? provenance = null)
    {
        var stack = AirHoleStack.Countersink(countersink, new AirHoleShaftComponent(shaft.Diameter, endCondition));
        var diagnostics = Validate(name, featureId, placement, axis, shaft, endCondition).Concat(ValidateStack(stack, shaft, endCondition)).ToArray();
        return new AirHoleFeature(name, featureId, targetBodyId, placement, axis, shaft, endCondition, new AirHoleTermination.FlatBottom(), stack, provenance ?? DefaultProvenance(name, featureId), diagnostics);
    }

    public AirHoleLoweringPlan CreateSimpleShaftLoweringPlan()
    {
        if (!IsValid)
        {
            return new AirHoleLoweringPlan(this, AirHoleLoweringRouteKind.NotLowered, false, "semantic-hole-invalid-before-lowering", Diagnostics);
        }

        return new AirHoleLoweringPlan(
            this,
            AirHoleLoweringRouteKind.SimpleShaftProfileStackCandidate,
            false,
            "hole-x1-preserves-semantic-intent; executable-profile-stack-lowering-deferred",
            [new AirDiagnostic("hole-x1-simple-shaft-lowering-deferred", AirDiagnosticSeverity.Info, "HOLE-X1 records a deterministic simple shaft lowering candidate but does not execute BRep/profile-stack materialization.")]);
    }

    private static AirProvenance DefaultProvenance(string name, string featureId) => new(
        Milestone,
        "Semantic hole AIR scaffold",
        name,
        featureId,
        nameof(AirHoleFeature),
        AirSelectionClass.None,
        AirRuleKind.None,
        "authored/semantic-hole-intent",
        true,
        ["Semantic shaft/counterbore/countersink hole intent; throughAll and fixed depth end conditions are represented before lower geometry."]);

    private static IEnumerable<AirDiagnostic> Validate(string name, string featureId, AirFaceLocalHolePlacement placement, AirHoleAxis axis, AirHoleShaft shaft, AirHoleEndCondition endCondition)
    {
        if (string.IsNullOrWhiteSpace(name)) yield return Error("hole-x1-name-required", "Hole feature name is required.");
        if (string.IsNullOrWhiteSpace(featureId)) yield return Error("hole-x1-feature-id-required", "Hole feature id is required.");
        if (string.IsNullOrWhiteSpace(placement.EntryFaceName)) yield return Error("hole-x1-entry-face-required", "Face-local hole placement requires an entry face.");
        if (string.IsNullOrWhiteSpace(placement.FrameConvention)) yield return Error("hole-x1-placement-frame-required", "Face-local hole placement requires a frame convention.");
        if (!IsFinite(placement.U) || !IsFinite(placement.V)) yield return Error("hole-x1-placement-center-invalid", "Face-local hole center coordinates must be finite.");
        if (!IsFinite(axis.Direction.X) || !IsFinite(axis.Direction.Y) || !IsFinite(axis.Direction.Z)) yield return Error("hole-x1-axis-invalid", "Hole axis direction must be finite.");
        if (!IsFinite(shaft.Diameter) || shaft.Diameter <= 0d) yield return Error("hole-x1-diameter-invalid", "Simple shaft hole diameter must be greater than zero.");
        if (endCondition is AirHoleEndCondition.Depth depth && (!IsFinite(depth.Value) || depth.Value <= 0d)) yield return Error("hole-x1-depth-invalid", "Depth end condition must be greater than zero.");
    }

    private static IEnumerable<AirDiagnostic> ValidateStack(AirHoleStack stack, AirHoleShaft shaft, AirHoleEndCondition endCondition)
    {
        if (stack.Kind == AirHoleStackKind.Counterbore)
        {
            var cb = stack.Components.OfType<AirHoleCounterboreComponent>().Single();
            if (!IsFinite(cb.Diameter) || cb.Diameter <= shaft.Diameter) yield return Error("hole-x3-counterbore-diameter-invalid", "Counterbore diameter must be finite and greater than shaft diameter.");
            if (!IsFinite(cb.Depth) || cb.Depth <= 0d) yield return Error("hole-x3-counterbore-depth-invalid", "Counterbore depth must be finite and greater than zero.");
            if (endCondition is AirHoleEndCondition.Depth d && IsFinite(cb.Depth) && cb.Depth > d.Value) yield return Error("hole-x3-counterbore-depth-exceeds-shaft-span", "Counterbore depth must not exceed bounded shaft depth.");
        }
        if (stack.Kind == AirHoleStackKind.Countersink)
        {
            var cs = stack.Components.OfType<AirHoleCountersinkComponent>().Single();
            if (!IsFinite(cs.EntryDiameter) || cs.EntryDiameter <= shaft.Diameter) yield return Error("hole-x3-countersink-diameter-invalid", "Countersink entry diameter must be finite and greater than shaft diameter.");
            if (!IsFinite(cs.AngleDegrees) || cs.AngleDegrees <= 0d || cs.AngleDegrees >= 180d) yield return Error("hole-x3-countersink-angle-invalid", "Countersink angle must be finite and between 0 and 180 degrees.");
            var sinkDepth = cs.DerivedDepthForShaft(shaft);
            if (!IsFinite(sinkDepth) || sinkDepth <= 0d) yield return Error("hole-x3-countersink-depth-invalid", "Countersink derived depth must be finite and greater than zero.");
            if (IsFinite(sinkDepth) && endCondition is AirHoleEndCondition.Depth d && sinkDepth > d.Value) yield return Error("hole-x3-countersink-depth-exceeds-shaft-span", "Countersink derived depth must not exceed bounded shaft depth.");
        }
    }

    private static IEnumerable<AirDiagnostic> ValidateConstructionPlane(string name, string featureId, AirConstructionPlaneHolePlacement placement, AirHoleShaft shaft, AirHoleEndCondition endCondition, AirHoleTermination termination)
    {
        if (string.IsNullOrWhiteSpace(name)) yield return Error("hole-x2-name-required", "Hole feature name is required.");
        if (string.IsNullOrWhiteSpace(featureId)) yield return Error("hole-x2-feature-id-required", "Hole feature id is required.");
        if (string.IsNullOrWhiteSpace(placement.ConstructionPlaneId) || string.IsNullOrWhiteSpace(placement.SourceConceptPlaneId)) yield return Error("HoleConstructionPlaneInvalid", "Construction Plane placement requires stable construction and Concept Plane identities.");
        if (!IsFinite(placement.LocalCenterX) || !IsFinite(placement.LocalCenterY)) yield return Error("HoleLocalCenterInvalid", "Construction Plane local center coordinates must be finite.");
        if (!IsFinite(shaft.Diameter) || shaft.Diameter <= 0d) yield return Error("hole-x2-diameter-invalid", "Hole diameter must be greater than zero.");
        if (endCondition is AirHoleEndCondition.Depth depth && (!IsFinite(depth.Value) || depth.Value <= 0d)) yield return Error("HoleExtentInvalid", "Bounded shaft depth must be greater than zero.");
        if (termination is AirHoleTermination.DrillPoint point)
        {
            if (endCondition is AirHoleEndCondition.ThroughAll) yield return Error("HoleTerminationConflictsWithExtent", "DrillPoint requires ShaftDepth or TotalDepth, never ThroughAll.");
            if (!IsFinite(point.PointAngleDegrees) || point.PointAngleDegrees <= 0d || point.PointAngleDegrees >= 180d) yield return Error("HoleDrillPointAngleInvalid", "DrillPoint PointAngle must be finite and between 0deg and 180deg.");
            if (endCondition is not (AirHoleEndCondition.ShaftDepth or AirHoleEndCondition.TotalDepth)) yield return Error("HoleBlindDepthMissing", "DrillPoint requires an explicit ShaftDepth or TotalDepth.");
        }
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    private static AirDiagnostic Error(string code, string message) => new(code, AirDiagnosticSeverity.Error, message);
}

internal sealed record AirResolvedPoint3PlacementSource(
    double X,
    double Y,
    double Z,
    string StableId,
    string SourceMember,
    int? Ordinal,
    string PlacementFace,
    double PlaneDistance,
    string SourceSpan);

internal abstract record AirHolePlacement(double U, double V)
{
    public virtual string? EntryFaceName => null;
    public virtual AirResolvedPoint3PlacementSource? ResolvedPoint3 => null;
}

internal sealed record AirFaceLocalHolePlacement(
    string FaceName,
    double U,
    double V,
    string FrameConvention,
    string? StableFaceSelector = null,
    AirResolvedPoint3PlacementSource? Point3Source = null) : AirHolePlacement(U, V)
{
    public override string EntryFaceName => FaceName;
    public override AirResolvedPoint3PlacementSource? ResolvedPoint3 => Point3Source;
}

/// <summary>
/// Immutable local-frame placement for new semantic holes.  Unlike the legacy
/// <see cref="AirFaceLocalHolePlacement"/>, this is authored from construction
/// evidence, never from a materialized face name or topology id.
/// </summary>
internal sealed record AirConstructionPlaneHolePlacement(
    string ConstructionPlaneId,
    string SourceConceptPlaneId,
    Point3D FrameOrigin,
    Direction3D AxisX,
    Direction3D AxisY,
    Direction3D AxisZ,
    double LocalCenterX,
    double LocalCenterY,
    string SourceSpan,
    string Provenance) : AirHolePlacement(LocalCenterX, LocalCenterY)
{
    public Point3D WorldMouthCenter => FrameOrigin + AxisX.ToVector() * LocalCenterX + AxisY.ToVector() * LocalCenterY;
}
internal sealed record AirHoleAxis(Direction3D Direction, bool DefaultedFromEntryFaceNormal);
internal sealed record AirHoleShaft(double Diameter)
{
    public double Radius => Diameter / 2d;
}

internal abstract record AirHoleStackComponent(AirHoleStackComponentKind Kind);
internal sealed record AirHoleShaftComponent(double Diameter, AirHoleEndCondition EndCondition) : AirHoleStackComponent(AirHoleStackComponentKind.Shaft)
{
    public double Radius => Diameter / 2d;
}
internal sealed record AirHoleCounterboreComponent(double Diameter, double Depth) : AirHoleStackComponent(AirHoleStackComponentKind.Counterbore)
{
    public double Radius => Diameter / 2d;
}
internal sealed record AirHoleCountersinkComponent(double EntryDiameter, double AngleDegrees) : AirHoleStackComponent(AirHoleStackComponentKind.Countersink)
{
    public double EntryRadius => EntryDiameter / 2d;
    public double DerivedDepthForShaft(AirHoleShaft shaft) => (EntryRadius - shaft.Radius) / System.Math.Tan((AngleDegrees / 2d) * System.Math.PI / 180d);
}
internal sealed record AirHoleStack(AirHoleStackKind Kind, IReadOnlyList<AirHoleStackComponent> Components)
{
    public static AirHoleStack SimpleShaft(AirHoleShaft shaft, AirHoleEndCondition endCondition) => new(AirHoleStackKind.SimpleShaft, [new AirHoleShaftComponent(shaft.Diameter, endCondition)]);
    public static AirHoleStack Counterbore(AirHoleCounterboreComponent counterbore, AirHoleShaftComponent shaft) => new(AirHoleStackKind.Counterbore, [counterbore, shaft]);
    public static AirHoleStack Countersink(AirHoleCountersinkComponent countersink, AirHoleShaftComponent shaft) => new(AirHoleStackKind.Countersink, [countersink, shaft]);
}

internal abstract record AirHoleEndCondition(AirHoleEndConditionKind Kind)
{
    /// <summary>To the first opening, such as another hole.</summary>
    public sealed record ThroughNext() : AirHoleEndCondition(AirHoleEndConditionKind.ThroughNext);
    public sealed record ThroughAll() : AirHoleEndCondition(AirHoleEndConditionKind.ThroughAll);
    public sealed record Depth(double Value) : AirHoleEndCondition(AirHoleEndConditionKind.Depth);
    public sealed record ShaftDepth(double Value) : AirHoleEndCondition(AirHoleEndConditionKind.ShaftDepth);
    public sealed record TotalDepth(double Value) : AirHoleEndCondition(AirHoleEndConditionKind.TotalDepth);
}

/// <summary>Mechanical termination owned by Hole AIR.  118deg is the compiler default included drill angle.</summary>
internal abstract record AirHoleTermination(AirHoleTerminationKind Kind)
{
    public sealed record FlatBottom() : AirHoleTermination(AirHoleTerminationKind.FlatBottom);
    public sealed record DrillPoint(double PointAngleDegrees = AirHoleTermination.DrillPoint.DefaultPointAngleDegrees) : AirHoleTermination(AirHoleTerminationKind.DrillPoint)
    {
        public const double DefaultPointAngleDegrees = 118d;
    }
}

internal sealed record AirHoleLoweringPlan(
    AirHoleFeature Feature,
    AirHoleLoweringRouteKind RouteKind,
    bool Executed,
    string Recommendation,
    IReadOnlyList<AirDiagnostic> Diagnostics);
