using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class FirmamentPathFeatureTests
{
    private static string Root
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent;
            return root!.FullName;
        }
    }
    private static string Fixture(string file) => File.ReadAllText(Path.Combine(Root, "fixtures/Canonical/Features/PathFeatures", file));
    private static FirmamentV2ValidationReport Validate(string source) => FirmamentBuildAdmissionValidation.Admit(
        FirmamentV2ValidationReportBuilder.Build(FirmamentV2Parser.Parse(source), "path-feature.firmament", sourceText: source), source);
    private static string Messages<T>(Aetheris.Kernel.Core.Results.KernelResult<T> result) => string.Join("; ", result.Diagnostics.Select(d => d.Message));

    [Theory]
    [InlineData("manual-rib.firmament", "Stiffener", 16)]
    [InlineData("plate-seal-groove.firmament", "SealSeat", 8)]
    [InlineData("shaft-seal-groove.firmament", "SealSeat", 40)]
    [InlineData("bore-seal-groove.firmament", "SealSeat", 40)]
    [InlineData("arc-rib.firmament", "Stiffener", 14)]
    public void AuthoredFeatureBuildsThroughUnifiedAdmission(string fixture, string name, double maximumZ)
    {
        var source = Fixture(fixture); var validated = Validate(source);
        Assert.Equal("valid", validated.Status); Assert.Equal("Built", validated.ValidationLevel);
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.Equal("UnifiedMechanical", parsed.ParserRoute);
        var declared = Assert.Single(parsed.Document!.PathFeatures);
        Assert.EndsWith(fixture is "manual-rib.firmament" or "arc-rib.firmament" ? "Spine" : "Seal", declared.GuideReference);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, Messages(built));
        Assert.Equal(parsed.Document.ModelName, built.Value.ExportedFeatureId);
        Assert.Equal(name, Assert.Single(built.Value.MaterializedFeatures).Name);
        Assert.NotEmpty(built.Value.RuntimeCorrespondence!.Descendants);
        Assert.Equal(declared.GuideReference, Assert.Single(built.Value.EngineeringFeatures!).Profile);
        var featureFaces = built.Value.RuntimeCorrespondence.Descendants.Where(d => d.Role == SemanticTopologyRole.PathFeatureFace).ToArray();
        Assert.NotEmpty(featureFaces);
        Assert.All(featureFaces, d => Assert.Contains(name, d.StableId));
        var body = built.Value.RuntimeBody!;
        var points = body.Topology.Vertices.Select(v => { Assert.True(body.TryGetVertexPoint(v.Id, out var p)); return p; }).ToArray();
        Assert.Equal(0, points.Min(p => p.Z), 8); Assert.Equal(maximumZ, points.Max(p => p.Z), 8);
        Assert.True(BrepExportPreflight.Validate(body).IsValid);
        Assert.DoesNotContain("B_SPLINE_SURFACE", built.Value.StepText, StringComparison.Ordinal);
        Assert.All(body.Geometry.Curves, c => Assert.Null(c.Value.BSpline3));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, Messages(imported));
        var mass = BrepMassProperties.Evaluate(imported.Value);
        Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);
    }

    [Fact]
    public void TwoDifferentChannelSectionsBuildWithoutDroppingEither()
    {
        var source = Fixture("plate-channels.firmament"); Assert.Equal("valid", Validate(source).Status);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, Messages(built)); Assert.Equal(2, built.Value.MaterializedFeatures.Count);
        Assert.Contains(built.Value.RuntimeBody!.Geometry.Surfaces, s => s.Value.Cylinder is not null);
        Assert.Contains(built.Value.RuntimeBody!.Geometry.Surfaces, s => s.Value.Sphere is not null);
        Assert.True(BrepMassProperties.Evaluate(built.Value.RuntimeBody!).IsEnclosed);
    }

    [Fact]
    public void TracedCrossGrooveExportsTheClosedLineArcBand()
    {
        var source = Fixture("flat-end-cross-groove.firmament");
        var parsed = FirmamentV2Parser.Parse(source);
        var feature = Assert.Single(parsed.Document!.PathFeatures);
        Assert.Equal("Centerline.Outer", feature.GuideReference);
        var band = Assert.IsType<PlanarClosedBand>(feature.Feature.Guide.ClosedBand);
        Assert.Equal(156d + 36d * Math.PI, band.CenterlineLength, 8);

        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, Messages(built));
        Assert.Equal("Cross", Assert.Single(built.Value.MaterializedFeatures).Name);
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, Messages(imported));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Equal(24, body.Geometry.Surfaces.Count(surface => surface.Value.Cylinder is not null));
        Assert.All(body.Geometry.Surfaces, surface => Assert.True(surface.Value.Plane is not null || surface.Value.Cylinder is not null));
        var mass = BrepMassProperties.Evaluate(body);
        Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);
    }

    [Fact]
    public void BallEndRasterSharesTheScallopAndExportsAnalyticCorners()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Fixture("ball-end-raster.firmament"));
        Assert.True(built.IsSuccess, Messages(built));
        Assert.Equal("Raster", Assert.Single(built.Value.MaterializedFeatures).Kind);
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, Messages(imported));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Equal(6, body.Geometry.Surfaces.Count(surface => surface.Value.Cylinder is not null));
        Assert.Equal(2, body.Geometry.Surfaces.Count(surface => surface.Value.Sphere is not null));
        Assert.Contains(body.Geometry.Curves, curve => curve.Value.Ellipse3 is not null);
        var mass = BrepMassProperties.Evaluate(body);
        Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);

        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var topology));
        Assert.True(topology.IsWatertight && topology.IsConsistentlyOriented && topology.IsOutwardOriented);
        Assert.Equal(0, topology.OrientationConflictEdgeCount);
    }

    [Theory]
    [InlineData("radius: 3mm", "radius: 1mm", "raster-coverage")]
    [InlineData("[18mm, -4mm]", "[13mm, -4mm]", "raster-corner-clearance")]
    public void BallEndRasterRejectsUnresolvedTrims(string before, string after, string code)
    {
        var source = Fixture("ball-end-raster.firmament").Replace(before, after, StringComparison.Ordinal);
        var validation = Validate(source);
        Assert.Contains(validation.Diagnostics, diagnostic => diagnostic.Code == "firmament-compose-boundary-" + code);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void BallEndHeightLawExportsTheSurfacedRaster()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Fixture("ball-end-surface-raster.firmament"));
        Assert.True(built.IsSuccess, Messages(built));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, Messages(imported));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Contains(body.Geometry.Surfaces, surface => surface.Value.Cylinder is not null);
        Assert.Contains(body.Geometry.Surfaces, surface => surface.Value.Sphere is not null);
        Assert.DoesNotContain(body.Geometry.Surfaces, surface => surface.Value.BSplineSurfaceWithKnots is not null);
        double volume = 0d, area = 0d;
        foreach (var face in body.Topology.Faces)
        {
            Assert.True(BrepBoundaryVolume.TryFaceTerm(body, face.Id, body.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface,
                1e-7d, out var term, out var reason), reason);
            volume += term.Share; area += term.Area;
        }
        Assert.InRange(volume, 119999.9438165d - 0.01d, 119999.9438165d + 0.01d);
        Assert.InRange(area, 21722.69118005d - 0.01d, 21722.69118005d + 0.01d);

        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
        {
            ChordTolerance = 0.002d, AngularToleranceRadians = Math.PI / 90d, MaximumSegments = 1024,
        });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var topology));
        Assert.True(topology.IsWatertight && topology.IsOutwardOriented);
        Assert.Equal(0, topology.OrientationConflictEdgeCount);
        // BREPBench keeps binary STL artifacts up to 25 MB.
        Assert.True(84L + 50L * topology.TriangleCount <= 25_000_000L);
    }

    [Fact]
    public void BallEndHeightLawRejectsUnprovedRowDominance()
    {
        var source = Fixture("ball-end-surface-raster.firmament").Replace("4mm * Sin", "6mm * Sin", StringComparison.Ordinal);
        Assert.Contains(Validate(source).Diagnostics,
            diagnostic => diagnostic.Code == "firmament-compose-boundary-raster-row-dominance");
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void BallEndDomeRoundTripsAnalyticSurfacesAndWritesWatertightStl()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Fixture("five-axis-dome.firmament"));
        Assert.True(built.IsSuccess, Messages(built));
        Assert.Equal(new[] { "Dome", "SpotDrill" }, built.Value.MaterializedFeatures.Select(feature => feature.Kind));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, Messages(imported));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Equal(12, body.Geometry.Surfaces.Count(surface => surface.Value.Cone is not null));
        Assert.Contains(body.Geometry.Surfaces, surface => surface.Value.Torus is not null);
        Assert.DoesNotContain(body.Geometry.Surfaces, surface => surface.Value.BSplineSurfaceWithKnots is not null);

        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out var mesh, out _));
        var path = Path.GetTempFileName();
        try
        {
            BinaryStlExporter.Export(path, mesh, out var topology);
            Assert.True(topology.IsWatertight && topology.IsOutwardOriented);
            Assert.Equal(0, topology.OrientationConflictEdgeCount);
            Assert.InRange(topology.SignedVolume, 131419.4079915d * 0.999d, 131419.4079915d * 1.001d);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RadialPathBuildsTheBullNoseFlowerWithAnalyticRounds()
    {
        var source = Fixture("bull-nose-flower-groove.firmament");
        var parsed = FirmamentV2Parser.Parse(source);
        var pattern = Assert.Single(parsed.Document!.StaticAuthoring!.RadialPatterns!);
        Assert.Equal("Petal", pattern.Source);
        Assert.Equal(6, pattern.Instances.Count);
        Assert.Equal(42d, pattern.Instances[0].CenterX, 9);
        Assert.Equal(0d, pattern.Instances[0].CenterY, 9);
        Assert.Equal(Math.PI / 3, pattern.Instances[1].RotationAngleRadians, 9);
        var feature = Assert.Single(parsed.Document.PathFeatures).Feature;
        Assert.Equal(5d, feature.FloorBand!.Width, 9);

        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, Messages(built));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, Messages(imported));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        var rounds = body.Geometry.Surfaces.Where(surface => surface.Value.Torus is not null).ToArray();
        Assert.Equal(36, rounds.Length);
        Assert.All(rounds, surface => Assert.Equal(1.5d, surface.Value.Torus!.Value.MinorRadius, 9));
        var mass = BrepMassProperties.Evaluate(body);
        Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);
    }

    [Theory]
    [InlineData("count: 6", "count: 5", "radial-path-endpoints-do-not-join")]
    [InlineData("angle: full", "angle: 300deg", "radial-path-requires-full-turn")]
    [InlineData("Reverse Valley", "Valley", "radial-path-requires-tangent-joins")]
    [InlineData("cornerRadius: 1.5mm", "cornerRadius: 4mm", "positive floor width")]
    public void BullNosePatternRejectsInvalidSectorOrSection(string before, string after, string expected)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(
            Fixture("bull-nose-flower-groove.firmament").Replace(before, after, StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(expected, Messages(built), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClockwisePathCanDriveAClosedRectangularGroove()
    {
        const string source = """
            Model OvalGroove {
                units: mm
                Path Centerline {
                    start: Point2(-10mm, 5mm)
                    heading: 0deg
                    Line North { length: 20mm }
                    Arc East { turn: -180deg; radius: 5mm }
                    Line South { length: 20mm }
                    Arc West { turn: -180deg; radius: 5mm }
                    Close Seam
                }
                Box Plate { size: [50mm, 30mm, 10mm] }
                Modify Plate {
                    Groove<Rectangular> Track { on: Top; path: Centerline; width: 4mm; depth: 3mm }
                }
            }
            """;
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, Messages(built));
        var open = source.Replace("Arc West { turn: -180deg; radius: 5mm }", "", StringComparison.Ordinal)
            .Replace("Close Seam", "", StringComparison.Ordinal);
        var rejected = FirmamentBuildAndExport.CompileForMeasurement(open);
        Assert.False(rejected.IsSuccess);
        Assert.Contains("endpoint authority mismatch", Messages(rejected), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClosedGrooveRejectsAPathThatTraversesItsCircleTwice()
    {
        const string source = """
            Model RepeatedCircle {
                units: mm
                Path Centerline {
                    start: Point2(0mm, 5mm)
                    heading: 0deg
                    Arc First { turn: -240deg; radius: 5mm }
                    Arc Second { turn: -240deg; radius: 5mm }
                    Arc Third { turn: -240deg; radius: 5mm }
                    Close Seam
                }
                Box Plate { size: [30mm, 30mm, 10mm] }
                Modify Plate {
                    Groove<Rectangular> Track { on: Top; path: Centerline; width: 4mm; depth: 3mm }
                }
            }
            """;
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.False(built.IsSuccess);
        Assert.Contains("Adjacent centerline segments overlap", Messages(built), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("width: 6mm", "width: 12mm", "offset-collapse")]
    [InlineData("depth: 9mm", "depth: 15mm", "positive floor")]
    [InlineData("width: 6mm", "width: 6mm; ends: Flat", "without ends")]
    [InlineData("Modify Plate {", "Modify Plate { Hole<Shaft> Bore { on: Top; center: [0mm, 0mm]; diameter: 4mm; end: ThroughAll }", "retained groove island")]
    public void ClosedGrooveRejectsInvalidBandOrSupport(string before, string after, string expected)
    {
        var source = Fixture("flat-end-cross-groove.firmament").Replace(before, after, StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(expected, Messages(built), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("shaft-seal-groove.firmament", "station: 20mm", "station: 1mm")]
    [InlineData("shaft-seal-groove.firmament", "radius: 15mm }", "radius: 14mm }")]
    [InlineData("bore-seal-groove.firmament", "radius: 2mm", "radius: 5mm")]
    [InlineData("plate-seal-groove.firmament", "radius: 1.5mm", "radius: 1.5mm; depth: 2mm")]
    public void GrooveContractsRejectWithoutWritingPartialGeometry(string fixture, string before, string after)
    {
        var source = Fixture(fixture).Replace(before, after, StringComparison.Ordinal);
        Assert.Equal("invalid", Validate(source).Status);
        Assert.False(FirmamentBuildAndExport.CompileSource(source).IsSuccess);
    }

    [Theory]
    [InlineData("thickness: 3mm", "thikness: 3mm", "canonical-field-unknown")]
    [InlineData("draft: 2deg", "draft: 30deg", "draft-collapse")]
    [InlineData("height: 10mm", "height: 0mm", "dimensions")]
    [InlineData("height: 10mm", "height: 10deg", "unit-mismatch")]
    [InlineData("on: face(Plate.Top)", "on: +X", "contract")]
    [InlineData("on XY", "on XZ", "frame")]
    [InlineData("path: Layout.Spine", "path: Missing", "guide")]
    [InlineData("Rib<Rectangular>", "Rib<Semicircular>", "contract")]
    [InlineData("ends: Round", "ends: Guess", "contract")]
    public void UnsupportedIntentNeverValidatesOrBuilds(string before, string after, string code)
    {
        var source = Fixture("manual-rib.firmament").Replace(before, after, StringComparison.Ordinal);
        var validated = Validate(source); var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.Equal("invalid", validated.Status); Assert.False(built.IsSuccess);
        Assert.Contains(validated.Diagnostics, d => d.Code.Contains(code, StringComparison.Ordinal));
        Assert.Contains(validated.Diagnostics, d => d.SourceSpan is not null && d.Line > 0);
    }

    [Fact]
    public void ScalarBindingsAndOpenPathRetainTheirEngineeringMeaning()
    {
        const string source = """
            Model ParameterizedRib {
                units: mm
                Static H: Length = 8mm
                Path Spine { start: Point2(-15mm,0mm); heading: 0deg; Line Run { length: 30mm } }
                Box Plate { size: [50mm,40mm,5mm] }
                Modify Plate { Rib<Rectangular> Web { on: +Z; path: Spine; thickness: 3mm; height: H; draft: 1deg } }
            }
            """;
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, Messages(result));
        var body = result.Value.RuntimeBody!;
        var top = body.Topology.Vertices.Select(v => { body.TryGetVertexPoint(v.Id, out var p); return p.Z; }).Max();
        Assert.Equal(13, top, 8);
    }

    [Fact]
    public void MultipleManualRibsRemainNamedAfterReordering()
    {
        const string prefix = """
            Model Ribs {
            units: mm
            Path Left { start: Point2(-15mm,-8mm); heading: 0deg; Line RunL { length: 30mm } }
            Path Right { start: Point2(-15mm,8mm); heading: 0deg; Line RunR { length: 30mm } }
            Box Plate { size: [50mm,40mm,5mm] }
            Modify Plate {
            """;
        const string a = "Rib<Rectangular> Alpha { on: +Z; path: Left; thickness: 3mm; height: 8mm }";
        const string b = "Rib<Rectangular> Beta { on: +Z; path: Right; thickness: 3mm; height: 8mm }";
        var first = FirmamentBuildAndExport.CompileSource(prefix + a + b + "}}");
        var second = FirmamentBuildAndExport.CompileSource(prefix + b + a + "}}");
        Assert.True(first.IsSuccess, Messages(first)); Assert.True(second.IsSuccess, Messages(second));
        Assert.Equal(first.Value.RuntimeCorrespondence!.Descendants.Select(d => d.StableId).Order(),
            second.Value.RuntimeCorrespondence!.Descendants.Select(d => d.StableId).Order());
        Assert.Equal(2, second.Value.MaterializedFeatures.Count);
        Assert.Equal(BrepMassProperties.Evaluate(first.Value.RuntimeBody!).SignedVolume,
            BrepMassProperties.Evaluate(second.Value.RuntimeBody!).SignedVolume, 6);
        var crossing = prefix.Replace("Point2(-15mm,8mm)", "Point2(-15mm,-8mm)", StringComparison.Ordinal) + a + b + "}}";
        var rejected = FirmamentBuildAndExport.CompileSource(crossing);
        Assert.False(rejected.IsSuccess); Assert.Contains("redundant or completely buried", Messages(rejected));
    }

    [Fact]
    public void QualifiedGuideCannotCaptureAnotherLayoutsPointDependencies()
    {
        var source = Fixture("manual-rib.firmament").Replace("Box Plate", """
            Concept Struct Other on XY {
                Point2 Start { position: [1mm,1mm] }
                Point2 End { position: [2mm,1mm] }
            }
            Box Plate
            """, StringComparison.Ordinal);
        Assert.Equal("invalid", Validate(source).Status);
        var rejected = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(rejected.IsSuccess); Assert.Contains("guide-ambiguous", Messages(rejected));
    }
}
