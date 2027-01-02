using Aetheris.Collaboration;

namespace Aetheris.Kernel.Firmament.Drawing;

public enum DrawingPageOrientation { Portrait, Landscape }
public enum DrawingProjectionKind { Orthographic, Isometric }
public enum DrawingHiddenLinePolicy { VisibleOnly, VisibleAndHidden, Wireframe }
public enum DrawingPrimitiveKind { Visible, Silhouette, Hidden, SurfaceGrid, CenterMark,
    /// <summary>The outline of material cut by a section plane.</summary>
    CutEdge,
    /// <summary>Section lining on cut material.</summary>
    Hatch,
    /// <summary>Where a section plane passes through the view it is taken from.</summary>
    CuttingPlane }
public enum DrawingAnnotationKind { LinearDimension, DiameterDimension, RadiusDimension, Datum, FeatureControlFrame, Note }
/// <summary>How an annotation's body is drawn: a text box, a numbered balloon (a circle around the number) or a datum
/// feature symbol (a boxed letter whose leader ends in a filled triangle on the feature).</summary>
public enum DrawingAnnotationShape { Box, Balloon, DatumFeature }
public enum DrawingTableKind { Design, BillOfMaterials, HoleCoordinates, BasicLocations }

public readonly record struct DrawingPoint2(double X, double Y);

/// <summary>A view scale as drawings write it: 1:20, 1:1, 2:1.</summary>
public static class DrawingScaleText
{
    public static string Ratio(double scale)
    {
        if (scale <= 0) return "-";
        static string N(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        return scale >= 1 ? $"{N(scale)}:1" : $"1:{N(1 / scale)}";
    }
}
public readonly record struct DrawingRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public DrawingPoint2 Center => new(X + Width / 2d, Y + Height / 2d);
    public bool Intersects(DrawingRect other) => X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;
}

public sealed record DrawingSemanticVersionIr(int Major, int Minor, int Patch)
{
    /// <summary>A revision in the customer's own style, such as a letter.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }
    public override string ToString() => Text ?? $"{Major}.{Minor}.{Patch}";
}

public sealed record DrawingMetadataIr(
    string Title,
    string ProductName,
    string? PartNumber,
    DrawingSemanticVersionIr? Revision,
    string? Material,
    string DrawingIdentity,
    string TemplateIdentity,
    string? Company = null,
    string? Author = null,
    string? Date = null,
    string? Description = null,
    string? StaticIdentity = null,
    string? StaticProvenance = null)
{
    public DrawingSignoffIr? Signoff { get; init; }
}

public sealed record DrawingSignoffEntryIr(string? Name = null, string? Date = null);
public sealed record DrawingSignoffIr(DrawingSignoffEntryIr Drawn, DrawingSignoffEntryIr Checked, DrawingSignoffEntryIr Approved);

public sealed record DrawingLocationIr(int Page, string Zone);
public sealed record DrawingPageZoneIr(string Address, DrawingRect Bounds);
public sealed record DrawingPageZoneSchemeIr(
    int Rows,
    int Columns,
    IReadOnlyList<string> RowLabels,
    IReadOnlyList<string> ColumnLabels,
    IReadOnlyList<DrawingPageZoneIr> Zones);

public sealed record DrawingInformationBlockIr(
    DrawingRect Bounds,
    DrawingLocationIr Location,
    IReadOnlyDictionary<string, string> Fields)
{
    public DrawingTitleBlockTableIr? Table { get; init; }
}

public sealed record DrawingTitleBlockTableIr(IReadOnlyList<double> ColumnWidths, IReadOnlyList<DrawingTitleBlockRowIr> Rows);
public sealed record DrawingTitleBlockRowIr(double Height, IReadOnlyList<DrawingTitleBlockCellIr> Cells);
public sealed record DrawingTitleBlockCellIr(string Key, string Label, string Value, int ColumnSpan,
    DrawingRect Bounds, IReadOnlyList<string> ValueLines, double ValueSizeMillimetres, bool Emphasized = false);

public sealed record DrawingNoteIr(string Identity, string Text, DrawingRect Bounds, DrawingLocationIr Location);

public sealed record DrawingProvenanceIr(
    string SourceProductIdentity,
    string? ConceptIdentity,
    string TemplateIdentity,
    IReadOnlyDictionary<string, string> TemplateArguments,
    string SpecializationIdentity,
    IReadOnlyList<string> StaticSources,
    string SourceKind = "Part");

public sealed record DrawingProjectedPrimitiveIr(
    string StableId,
    DrawingPrimitiveKind Kind,
    IReadOnlyList<DrawingPoint2> Points,
    string? OccurrenceIdentity,
    double Depth,
    string? DefinitionIdentity = null,
    string? SourceEdgeIdentity = null);

public sealed record DrawingVisibilityEvidenceIr(
    int CandidateSegments,
    int VisibleSegments,
    int HiddenSegments,
    int SplitPointCount,
    int OcclusionTriangleCount,
    IReadOnlyList<string> UnsupportedFaceSupports,
    string Policy,
    string EvidenceHash);

public sealed record DrawingViewIr(
    string Identity,
    DrawingProjectionKind Projection,
    DrawingHiddenLinePolicy HiddenLinePolicy,
    DrawingPoint2 Direction,
    IReadOnlyList<double> Direction3,
    DrawingRect Viewport,
    DrawingRect GeometryBounds,
    double Scale,
    IReadOnlyList<DrawingProjectedPrimitiveIr> Primitives,
    IReadOnlyDictionary<string, DrawingPoint2> SemanticAnchors,
    IReadOnlyList<string> AssignedPmi,
    DrawingLocationIr? Location = null,
    DrawingVisibilityEvidenceIr? VisibilityEvidence = null)
{
    public string? PmiBundle { get; init; }
    // Several independent registers can share one projected view on a compact sheet.
    public IReadOnlyList<string> PmiBundles { get; init; } = [];
    public DrawingCameraIr? Camera { get; init; }
}

public sealed record DrawingCameraIr(IReadOnlyList<double> Right, IReadOnlyList<double> Up, double OriginX, double OriginY);

public sealed record DrawingAnnotationCandidateIr(
    string Identity,
    DrawingRect Body,
    IReadOnlyList<DrawingPoint2> Leader,
    string Lane,
    int LaneIndex,
    double Cost,
    IReadOnlyList<string> Rejections);

public sealed record DrawingAnnotationIr(
    string Identity,
    string SemanticReference,
    string AssignedView,
    DrawingAnnotationKind Kind,
    string EngineeringDisplay,
    DrawingPoint2 ProjectedAnchor,
    DrawingAnnotationCandidateIr SelectedCandidate,
    IReadOnlyList<DrawingAnnotationCandidateIr> Candidates,
    string Provenance,
    DrawingLocationIr? Location = null)
{
    public IReadOnlyList<DrawingDimensionLineIr> DimensionLines { get; init; } = [];
    public DrawingAnnotationShape Shape { get; init; } = DrawingAnnotationShape.Box;
    /// <summary>A balloon's circle radius in millimetres, centred on the body.</summary>
    public double BalloonRadius { get; init; }
    /// <summary>The leader ends in a dot on a surface (seen face-on) instead of an arrowhead or triangle on an edge.</summary>
    public bool DotAnchor { get; init; }
    /// <summary>Letters alone: no box, and nothing painted over the linework behind them.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Plain { get; init; }
    /// <summary>Reads from the sheet's right-hand side.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Rotated { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? TextSizeMillimetres { get; init; }
    public IReadOnlyList<DrawingDimensionLineIr> Strokes => DrawingAnnotationGeometry.Strokes(this).ToArray();
}

public sealed record DrawingDimensionLineIr(DrawingPoint2 Start, DrawingPoint2 End, bool ArrowStart = false, bool ArrowEnd = false);

public sealed record DrawingTableIr(
    string Identity,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    string SourceIdentity,
    string Provenance,
    DrawingTableKind Kind = DrawingTableKind.Design,
    DrawingRect Bounds = default,
    DrawingLocationIr? Location = null)
{
    public IReadOnlyList<double>? ColumnWidths { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? RowHeightMillimetres { get; init; }
    internal double RowHeight => RowHeightMillimetres ?? 7;
    internal double CellWidth(int column, double width) => ColumnWidths?[column] ?? width / Math.Max(1, Columns.Count);
    internal double CellOffset(int column, double width) => ColumnWidths?.Take(column).Sum() ?? column * CellWidth(column, width);
}

public sealed record DrawingBomItemIr(
    int Item,
    string DefinitionIdentity,
    string Description,
    int Quantity,
    string? PartNumber,
    string? Revision,
    IReadOnlyList<string> OccurrencePaths);

public sealed record DrawingBomIr(
    string Identity,
    string FlatteningPolicy,
    IReadOnlyList<DrawingBomItemIr> Items,
    DrawingTableIr Table);

public sealed record DrawingPageIr(
    int PageNumber,
    DrawingPageOrientation Orientation,
    double WidthMillimetres,
    double HeightMillimetres,
    DrawingRect ContentRect,
    IReadOnlyList<DrawingViewIr> Views,
    IReadOnlyList<DrawingAnnotationIr> Annotations,
    IReadOnlyList<DrawingTableIr> Tables,
    IReadOnlyList<string> Notes,
    DrawingPageZoneSchemeIr? ZoneScheme = null,
    DrawingInformationBlockIr? InformationBlock = null,
    IReadOnlyList<DrawingNoteIr>? LocatedNotes = null,
    DrawingBomIr? Bom = null);

public sealed record DrawingLayoutEvidenceIr(
    int AnnotationCount,
    int TextModelCollisionsBefore,
    int TextModelCollisionsAfter,
    int TextTextCollisionsAfter,
    IReadOnlyDictionary<string, int> LaneOccupancy,
    int RejectedCandidateCount,
    int FailedAnnotationCount)
{
    public int TextLeaderCollisionsAfter { get; init; }
}

public sealed record DrawingTypographyIr(
    string Family,
    string PdfEmbedding,
    string MetricsSource,
    IReadOnlyDictionary<string, double> TextSizesMillimetres);

public sealed record DrawingPerformanceIr(
    double SourceCompileMilliseconds,
    double ProjectionMilliseconds,
    double LayoutMilliseconds,
    double RenderMilliseconds,
    double PdfMilliseconds,
    double BomMilliseconds = 0);

/// <summary>Explicit authoring inputs, not inferred process capability or approval.
/// Linear tolerance applies to stock sizes and ordinate coordinates, never overrides PMI.</summary>
public sealed record DrawingGenerationOptions(bool ReferenceOnly = false, double? LinearToleranceMillimetres = null, string? Material = null,
    double? AngularToleranceDegrees = null)
{
    public IReadOnlyList<DrawingPmiBundle> Bundles { get; init; } = [];
    internal string? ReferenceReason { get; init; }
    /// <summary>Dimension the sheets from the model's own faces and holes. Limits come from the file or these options;
    /// whatever neither states is listed as missing.</summary>
    public bool ModelDimensions { get; init; }
}

public sealed record DrawingDefinedHoleIr(string Identity, double X, double Y, double Diameter, string Extent,
    string Group, IReadOnlyList<string> SourceReferences)
{
    public string View { get; init; } = "TOP";
    public string? EntryFace { get; init; }
    public double? MouthDiameter { get; init; }
    public double? RecessDepth { get; init; }
    public double? IncludedAngleDegrees { get; init; }
    public double? FullDiameterDepth { get; init; }
    public double? PointDepth { get; init; }
    /// <summary>Third coordinate of the mouth from the sheet's zero, where the sheet states one.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? Z { get; init; }
}
public sealed record DrawingDefinitionEvidenceIr(bool NominalGeometryComplete, bool DimensionalTolerancesComplete,
    bool MaterialSpecified, bool ProcessCapabilityVerified, string Family, IReadOnlyList<int> CoveredFaces,
    IReadOnlyList<string> MissingRequirements, IReadOnlyDictionary<string, double> StockDimensions,
    IReadOnlyList<DrawingDefinedHoleIr> Holes, double? LinearToleranceMillimetres = null)
{
    public double? AngularToleranceDegrees { get; init; }
    public double? MinimumHoleWebAtDeclaredLimitsMillimetres { get; init; }
    public string ToleranceScreenScope { get; init; } = "Stock size and Cartesian entry-center intervals with cylinder-axis lean on ideal orthogonal planar stock; stock form, general angular stacks and process capability are unqualified.";
}

public sealed record DrawingIr(
    string Identity,
    DrawingMetadataIr Metadata,
    DrawingProvenanceIr Provenance,
    IReadOnlyList<DrawingPageIr> Pages,
    DrawingLayoutEvidenceIr LayoutEvidence,
    DrawingPerformanceIr Performance,
    IReadOnlyList<string> Diagnostics,
    string ProjectionPolicy,
    DrawingTypographyIr? Typography = null,
    ReviewIr? Reviews = null,
    string SchemaVersion = "aetheris-drawing-m0b")
{
    public DrawingDefinitionEvidenceIr? DefinitionEvidence { get; init; }
}

public sealed record DrawingCompileArtifacts(
    DrawingIr Drawing,
    string DrawingIrPath,
    string SvgPath,
    string PdfPath,
    string ValidationPath,
    string PptxPath,
    string? ReviewPptxPath,
    string? DfmReviewPptxPath,
    string? ReviewIrPath,
    string PdfSha256,
    string DrawingIrSha256,
    string PptxSha256)
{
    /// <summary>The same notes and tables as Markdown, for a reader that has no use for the picture.</summary>
    public string? TextPath { get; init; }
    /// <summary>The sheets as DXF R12 in paper millimetres.</summary>
    public string? DxfPath { get; init; }
    /// <summary>The requirements of a part drawing as a table to fill in, one row each.</summary>
    public string? InspectionPath { get; init; }
}

public sealed record DrawingCompileResult(
    bool IsSuccess,
    DrawingCompileArtifacts? Artifacts,
    IReadOnlyList<string> Diagnostics)
{
    public IReadOnlyList<FirmamentV2.FirmamentV2ValidationDiagnostic> FrontendDiagnostics { get; init; } = [];
    public IReadOnlyList<Aetheris.Kernel.Core.Diagnostics.KernelDiagnostic> KernelDiagnostics()=>FirmamentV2.FirmamentDomainDiagnostics.Present(Diagnostics,FrontendDiagnostics,"Firmament.Drawing");
}
