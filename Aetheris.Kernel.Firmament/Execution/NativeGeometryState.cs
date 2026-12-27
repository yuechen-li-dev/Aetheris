using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Execution;

public enum NativeGeometryExecutionMode
{
    BRepActive,
    CirOnly,
    Failed
}

public enum NativeGeometryMaterializationAuthority
{
    BRepAuthoritative,
    CirIntentOnly,
    PendingRematerialization
}

public enum NativeGeometryTransitionReasonCategory
{
    MaterializationUnsupported,
    InvalidIntent,
    AnalyzerUncertainty,
    ExplicitFailure
}

public sealed record NativeGeometryTransitionEvent(
    NativeGeometryExecutionMode FromMode,
    NativeGeometryExecutionMode ToMode,
    string? FeatureId,
    int? OpIndex,
    NativeGeometryTransitionReasonCategory ReasonCategory,
    string Message);

public sealed record NativeGeometryReplayLog(
    IReadOnlyList<NativeGeometryReplayOperation> Operations);

public enum NativeGeometryPlacementKind
{
    None,
    Offset,
    OnFace,
    AroundAxis,
    Unsupported
}

public readonly record struct NativeGeometryResolvedPlacement(
    NativeGeometryPlacementKind Kind,
    string? AnchorFeatureId,
    string? AnchorPort,
    Vector3D Offset,
    Vector3D Translation,
    bool IsResolved,
    string? Diagnostic);

public sealed record NativeGeometryReplayOperation(
    int OpIndex,
    string FeatureId,
    string OperationKind,
    string? SourceFeatureId,
    string? ToolKind,
    string? ToolId,
    string? PlacementSummary,
    NativeGeometryResolvedPlacement ResolvedPlacement,
    string? MetadataReference);

public enum CirMirrorStatus
{
    NotAttempted,
    Available,
    Unsupported,
    Failed
}

public sealed record NativeGeometryCirMirrorDiagnostics(
    string Message,
    int? OpIndex,
    string? FeatureId);

public sealed record NativeGeometryCirMirrorSummary
{
    private readonly Lazy<double> estimatedVolume;

    public NativeGeometryCirMirrorSummary(Point3D min, Point3D max, double estimatedVolume, bool volumeApproximate, int? denseResolution)
        : this(min, max, () => estimatedVolume, volumeApproximate, denseResolution) { }

    /// <summary>A mirror whose sampled volume is estimated on first read: no build reads it, and sampling the
    /// field on a dense grid is most of a primitive's compile time.</summary>
    public NativeGeometryCirMirrorSummary(Point3D min, Point3D max, Func<double> estimateVolume, bool volumeApproximate, int? denseResolution)
    {
        Min = min;
        Max = max;
        estimatedVolume = new Lazy<double>(estimateVolume);
        VolumeApproximate = volumeApproximate;
        DenseResolution = denseResolution;
    }

    public Point3D Min { get; init; }
    public Point3D Max { get; init; }
    public double EstimatedVolume => estimatedVolume.Value;
    public bool VolumeApproximate { get; init; }
    public int? DenseResolution { get; init; }
}

public sealed record NativeGeometryCirMirrorState(
    CirMirrorStatus Status,
    NativeGeometryCirMirrorSummary? Summary,
    IReadOnlyList<NativeGeometryCirMirrorDiagnostics> Diagnostics)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Aetheris.Continuum.Backends.Sdf.SdfNode? RuntimeRoot { get; init; }
}

public sealed record NativeGeometryState(
    NativeGeometryExecutionMode ExecutionMode,
    NativeGeometryMaterializationAuthority MaterializationAuthority,
    BrepBody? MaterializedBody,
    string? CirIntentRootReference,
    NativeGeometryReplayLog ReplayLog,
    IReadOnlyList<NativeGeometryTransitionEvent> TransitionEvents,
    NativeGeometryCirMirrorState CirMirror);
