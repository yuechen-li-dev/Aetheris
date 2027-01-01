using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Step242;

public abstract record Step242SemanticPmi(string FeatureId)
{
    /// <summary>Optional one-based BRep face ids resolved from the semantic target before STEP emission.</summary>
    public IReadOnlyList<int> GeometricFaceIds { get; init; } = [];
    /// <summary>BRep edges the record measures, when it is about edges rather than the faces beside them.</summary>
    public IReadOnlyList<int> GeometricEdgeIds { get; init; } = [];
}

public sealed record Step242SemanticPmiHole(
    string FeatureId,
    double Diameter,
    double? Depth,
    string? HoleFamily,
    double? TolerancePlus,
    double? ToleranceMinus,
    int? Quantity = null) : Step242SemanticPmi(FeatureId)
{
    public string? Name { get; init; }
}

public sealed record Step242SemanticPmiDimension(
    string FeatureId,
    string Name,
    string DimensionKind,
    double Value,
    double? TolerancePlus,
    double? ToleranceMinus,
    int? Quantity = null) : Step242SemanticPmi(FeatureId)
{
    /// <summary>AP242 size or location name ("diameter", "length", "radius", "depth", "linear distance");
    /// when set, the standard DIMENSIONAL_SIZE/LOCATION form is written alongside the native record.</summary>
    public string? StandardKind { get; init; }
    /// <summary>A reference (auxiliary) dimension: information about the model, not a requirement on the part.</summary>
    public bool Reference { get; init; }
    /// <summary>Why the target could not be measured; export refuses the record with it.</summary>
    public string? Unresolved { get; init; }
    /// <summary>For a location, the two shape-aspect references it runs between (exporter-owned).</summary>
    public (string From, string To)? Location { get; init; }
    /// <summary>For a location, the faces at each end; <see cref="Step242SemanticPmi.GeometricFaceIds"/> holds both.</summary>
    public (IReadOnlyList<int> From, IReadOnlyList<int> To)? LocationFaces { get; init; }
    /// <summary>For a location measured along one direction and not straight between its ends.</summary>
    public Vector3D? Along { get; init; }
    /// <summary>For a radius: the round is on the outside of the material.</summary>
    public bool External { get; init; }
    /// <summary>Theoretically exact: a tolerance frame controls the feature, not this size.</summary>
    public bool Basic => DimensionKind.EndsWith(" basic", StringComparison.Ordinal);
}

public sealed record Step242SemanticPmiDatum(
    string FeatureId,
    string DatumKind,
    string Label,
    string Target) : Step242SemanticPmi(FeatureId)
{
    /// <summary>An authored datum feature must resolve to its face; export rejects it unattached.</summary>
    public bool RequiresFaceAssociation { get; init; }
}

public sealed record Step242SemanticPmiNote(
    string FeatureId,
    string Target,
    string Text) : Step242SemanticPmi(FeatureId)
{
    /// <summary>What the note requires of its faces, when it is more than words: see <see cref="Step242NoteRoles"/>.</summary>
    public string? Role { get; init; }
}

/// <summary>Requirements carried as text on faces. Each has its own property name in the file, so it is read back as what it is.</summary>
public static class Step242NoteRoles
{
    public const string Finish = "finish", Weld = "weld";
    public static readonly IReadOnlyList<string> All = [Finish, Weld];
}

public sealed record Step242SemanticPmiGeometricTolerance(
    string FeatureId,
    string Name,
    string ToleranceKind,
    double Value,
    IReadOnlyList<string> DatumReferences,
    int? Quantity = null) : Step242SemanticPmi(FeatureId)
{
    public IReadOnlyList<string> Modifiers { get; init; } = [];
    public string? ZoneForm { get; init; }
}
