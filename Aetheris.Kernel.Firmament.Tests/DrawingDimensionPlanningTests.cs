using Aetheris.Kernel.Firmament.Drawing;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Drawing")]
public sealed class DrawingDimensionPlanningTests
{
    [Fact]
    public void PlateDefinitionCoversEveryFaceAndPrintsItsIndependentDimensions()
    {
        using var scratch = new Scratch();
        var result = FirmamentDrawingCompiler.Generate(Fixture(), scratch.Path, null, new(false, .1, "6061-T6 aluminium", .5));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var drawing = result.Artifacts!.Drawing; var definition = drawing.DefinitionEvidence!;
        Assert.True(definition.NominalGeometryComplete); Assert.True(definition.DimensionalTolerancesComplete);
        Assert.True(definition.MaterialSpecified); Assert.False(definition.ProcessCapabilityVerified);
        Assert.Equal(16, definition.CoveredFaces.Distinct().Count()); Assert.Empty(definition.MissingRequirements);
        Assert.True(definition.MinimumHoleWebAtDeclaredLimitsMillimetres > 10);
        var page = Assert.Single(drawing.Pages);
        Assert.Contains(page.Annotations, a => a.Identity == "dimension:Width" && a.EngineeringDisplay == "100 ±0.1");
        Assert.Contains(page.Annotations, a => a.Identity == "dimension:Height" && a.EngineeringDisplay == "70 ±0.1");
        Assert.Contains(page.Annotations, a => a.Identity == "dimension:Thickness" && a.EngineeringDisplay == "8 ±0.1");
        var table = Assert.Single(page.Tables); Assert.Equal(DrawingTableKind.HoleCoordinates, table.Kind);
        Assert.Equal(new[] { "HOLE", "X ±0.1", "Y ±0.1", "TYPE" }, table.Columns);
        Assert.Equal(10, table.Rows.Count);
        Assert.Contains(table.Rows, r => r.SequenceEqual(new[] { "H1", "14", "17", "D1" }));
        Assert.Contains(table.Rows, r => r.SequenceEqual(new[] { "H10", "86", "53", "D1" }));
        var group = Assert.Single(page.Annotations, a => a.Identity.StartsWith("group:", StringComparison.Ordinal));
        Assert.Equal("D1: 10X Ø4 +0.05/-0.02 THRU", group.EngineeringDisplay);
        var front = page.Views.Single(v => v.Identity == "FRONT");
        Assert.Equal(10, front.Primitives.Count(p => p.Kind == DrawingPrimitiveKind.Hidden));
        var datum = page.Annotations.Single(a => a.Kind == DrawingAnnotationKind.Datum);
        Assert.Equal("FRONT", datum.AssignedView); Assert.Equal(front.GeometryBounds.Y, datum.ProjectedAnchor.Y, 8);
        var top = page.Views.Single(v => v.Identity == "TOP");
        var xZero = Assert.Single(page.Annotations, a => a.Identity == "coordinate:X0");
        var yZero = Assert.Single(page.Annotations, a => a.Identity == "coordinate:Y0");
        var origin = Assert.Single(page.Annotations, a => a.Identity == "coordinate:origin");
        Assert.Equal("X0", xZero.EngineeringDisplay); Assert.Equal("Y0", yZero.EngineeringDisplay);
        Assert.Equal(top.GeometryBounds.X, xZero.ProjectedAnchor.X, 8);
        Assert.Equal(top.GeometryBounds.Bottom, yZero.ProjectedAnchor.Y, 8);
        Assert.Equal(top.GeometryBounds.X, origin.ProjectedAnchor.X, 8);
        Assert.Equal(top.GeometryBounds.Bottom, origin.ProjectedAnchor.Y, 8);
        Assert.Equal("(0,0)", origin.EngineeringDisplay);
        foreach (var reference in new[] { xZero, yZero, origin })
        {
            Assert.Equal("TOP", reference.AssignedView);
            Assert.Equal(reference.ProjectedAnchor, reference.SelectedCandidate.Leader[0]);
            Assert.NotEmpty(reference.Strokes);
        }
        Assert.Equal(0, drawing.LayoutEvidence.TextTextCollisionsAfter + drawing.LayoutEvidence.TextModelCollisionsAfter + drawing.LayoutEvidence.TextLeaderCollisionsAfter);
        using var presentation = DocumentFormat.OpenXml.Packaging.PresentationDocument.Open(result.Artifacts.PptxPath, false);
        Assert.Empty(new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(presentation));
    }

    [Fact]
    public void PerturbedNonGridCentersAreMeasuredAndKeepAuthoredIdentities()
    {
        using var scratch = new Scratch();
        var path = System.IO.Path.Combine(scratch.Path, "asymmetric.firmament");
        File.WriteAllText(path, File.ReadAllText(Fixture()).Replace("Point2(-36mm, -18mm)", "Point2(-34.125mm, -17.25mm)", StringComparison.Ordinal));
        var result = FirmamentDrawingCompiler.Generate(path, System.IO.Path.Combine(scratch.Path, "out"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var hole = result.Artifacts!.Drawing.DefinitionEvidence!.Holes.Single(h => h.Identity == "H1");
        Assert.Equal(15.875, hole.X, 8); Assert.Equal(17.75, hole.Y, 8);
        Assert.Contains(result.Artifacts.Drawing.Pages.Single().Tables.Single().Rows, r => r.SequenceEqual(new[] { "H1", "15.875", "17.75", "D1" }));
    }

    [Fact]
    public void TableLimitsFollowTheExplicitToleranceWithoutChangingNominalCoordinates()
    {
        using var scratch = new Scratch();
        var result = FirmamentDrawingCompiler.Generate(Fixture(), scratch.Path, null, new(false, .025, "6061-T6 aluminium", .5));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var table = Assert.Single(result.Artifacts!.Drawing.Pages.Single().Tables);
        Assert.Equal(new[] { "HOLE", "X ±0.025", "Y ±0.025", "TYPE" }, table.Columns);
        Assert.Contains(table.Rows, row => row.SequenceEqual(new[] { "H1", "14", "17", "D1" }));
        Assert.Contains(result.Artifacts.Drawing.Pages.Single().Notes, note => note == "TABLE X/Y LIMITS APPLY INDEPENDENTLY TO EACH AXIS.");
    }

    [Theory]
    [InlineData("Model Egg { units: mm Sphere Stock { radius: 10mm } }", false)]
    [InlineData("Model Bevel { units: mm Box Stock { size: [40mm, 30mm, 8mm] } Modify Stock { EdgeFinish<Chamfer> rim { face: +Z; target: Boundary; distance: 1mm } } }", true)]
    public void UncoveredGeometryCannotBecomeACompleteDefinition(string source, bool referenceSupported)
    {
        using var scratch = new Scratch(); var path = System.IO.Path.Combine(scratch.Path, "input.firmament"); File.WriteAllText(path, source);
        var compiled = FirmamentBuildAndExport.CompileSource(source); Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics));
        var result = FirmamentDrawingCompiler.Generate(path, System.IO.Path.Combine(scratch.Path, "out"));
        Assert.False(result.IsSuccess); Assert.Contains(result.Diagnostics, d => d.StartsWith("drawing-definition-incomplete:", StringComparison.Ordinal));
        var reference = FirmamentDrawingCompiler.Generate(path, System.IO.Path.Combine(scratch.Path, "reference"), null, new(ReferenceOnly: true));
        Assert.Equal(referenceSupported, reference.IsSuccess);
        if (!referenceSupported) { Assert.Contains(reference.Diagnostics, d => d.StartsWith("drawing-projection-unsupported:", StringComparison.Ordinal)); return; }
        Assert.False(reference.Artifacts!.Drawing.DefinitionEvidence!.NominalGeometryComplete);
        Assert.Contains(reference.Artifacts.Drawing.Pages[0].Notes, n => n.Contains("NOT FOR MANUFACTURE", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingRequirementsRemainMissing()
    {
        using var scratch = new Scratch(); var result = FirmamentDrawingCompiler.Generate(Fixture(), scratch.Path);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var evidence = result.Artifacts!.Drawing.DefinitionEvidence!;
        Assert.True(evidence.NominalGeometryComplete); Assert.False(evidence.DimensionalTolerancesComplete);
        Assert.False(evidence.MaterialSpecified); Assert.Null(evidence.LinearToleranceMillimetres); Assert.Null(evidence.AngularToleranceDegrees);
        Assert.Equal(3, evidence.MissingRequirements.Count);
        Assert.Equal(new[] { "HOLE", "X (NOM)", "Y (NOM)", "TYPE" }, result.Artifacts.Drawing.Pages[0].Tables.Single().Columns);
        Assert.Contains(result.Artifacts.Drawing.Pages[0].Notes, n => n.Contains("NOT FOR MANUFACTURE", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(.0)]
    [InlineData(-.1)]
    [InlineData(double.NaN)]
    public void InvalidLinearToleranceRejects(double tolerance)
    {
        using var scratch = new Scratch();
        var result = FirmamentDrawingCompiler.Generate(Fixture(), scratch.Path, null, new(LinearToleranceMillimetres: tolerance));
        Assert.False(result.IsSuccess); Assert.Contains(result.Diagnostics, d => d.StartsWith("drawing-linear-tolerance-invalid:", StringComparison.Ordinal));
    }

    [Fact]
    public void ToleranceLimitsCannotPermitEdgeBreakout()
    {
        using var scratch = new Scratch(); var path = System.IO.Path.Combine(scratch.Path, "near-edge.firmament");
        File.WriteAllText(path, File.ReadAllText(Fixture()).Replace("Point2(-36mm, -18mm)", "Point2(-47.5mm, -18mm)", StringComparison.Ordinal));
        var result = FirmamentDrawingCompiler.Generate(path, System.IO.Path.Combine(scratch.Path, "out"), null, new(false, 1, "6061-T6", .5));
        Assert.False(result.IsSuccess); Assert.Contains(result.Diagnostics, d => d.StartsWith("drawing-tolerance-envelope-invalid:", StringComparison.Ordinal));
    }

    [Fact]
    public void ContradictoryDiameterCannotBePrintedAsAControllingSize()
    {
        using var scratch = new Scratch(); var path = System.IO.Path.Combine(scratch.Path, "wrong-size.firmament");
        File.WriteAllText(path, File.ReadAllText(Fixture()).Replace("value: 4mm", "value: 3mm", StringComparison.Ordinal));
        var result = FirmamentDrawingCompiler.Generate(path, System.IO.Path.Combine(scratch.Path, "out"));
        Assert.False(result.IsSuccess); Assert.Contains(result.Diagnostics, d => d.StartsWith("drawing-pmi-geometry-mismatch:", StringComparison.Ordinal));
    }

    [Fact]
    public void ReferenceOnlyCannotSilentlyConsumeManufacturingInputs()
    {
        using var scratch = new Scratch();
        var result = FirmamentDrawingCompiler.Generate(Fixture(), scratch.Path, null, new(true, .1));
        Assert.False(result.IsSuccess); Assert.Contains(result.Diagnostics, d => d.StartsWith("drawing-reference-options-unsupported:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(3, null)]
    [InlineData(8, 2)]
    public void ContradictoryDepthOrQuantityCannotDisappear(double depth, int? quantity)
    {
        using var scratch = new Scratch();
        var compiled = FirmamentBuildAndExport.CompileSource(File.ReadAllText(Fixture())); Assert.True(compiled.IsSuccess);
        var body = Step242Importer.ImportBody(compiled.Value.StepText).Value;
        var wall = body.Topology.Faces.First(f => body.TryGetFaceSurfaceGeometry(f.Id, out var s) && s?.Cylinder is not null);
        var exported = Step242Exporter.ExportBody(body,
            [new Step242SemanticPmiHole("Stock.H1", 4, depth, "through", .05, .02, quantity) { GeometricFaceIds = [wall.Id.Value] }]);
        Assert.True(exported.IsSuccess);
        var path = System.IO.Path.Combine(scratch.Path, "contradiction.step"); File.WriteAllText(path, exported.Value);
        var result = FirmamentDrawingCompiler.Generate(path, System.IO.Path.Combine(scratch.Path, "out"));
        Assert.False(result.IsSuccess); Assert.Contains(result.Diagnostics, d => d.StartsWith("drawing-pmi-geometry-mismatch:", StringComparison.Ordinal));
        Assert.False(Directory.Exists(System.IO.Path.Combine(scratch.Path, "out")));
    }

    [Theory]
    [InlineData("counterbored-adapter", "MachinedPlate", 5, "C'BORE Ø11 DEPTH 6.5 FROM TOP")]
    [InlineData("drilled-angle", "AngleStock", 1, "1X Ø6 (TOL UNSPECIFIED) THRU")]
    public void MachinedStockSurvivesExchangeAndAllThreeWriters(string fixture, string family, int count, string callout)
    {
        using var scratch = new Scratch();
        var source = Path.Combine(Path.GetDirectoryName(Fixture())!, fixture + ".firmament");
        var part = FirmamentDrawingCompiler.Generate(source, Path.Combine(scratch.Path, "part"));
        Assert.True(part.IsSuccess, string.Join("\n", part.Diagnostics));
        var compiled = FirmamentBuildAndExport.CompileSource(File.ReadAllText(source));
        Assert.True(compiled.IsSuccess);
        var exchanged = FirmamentDrawingCompiler.GenerateFromStepOrReference(compiled.Value.StepText, "Stock", "test.step", [], scratch.Path);
        Assert.True(exchanged.IsSuccess, string.Join("\n", exchanged.Diagnostics));
        var artifacts = exchanged.Artifacts!;
        var evidence = artifacts.Drawing.DefinitionEvidence!;
        Assert.True(evidence.NominalGeometryComplete);
        Assert.False(evidence.DimensionalTolerancesComplete);
        Assert.Equal(family, evidence.Family);
        Assert.Equal(count, evidence.Holes.Count);
        Assert.Equal(Step242Importer.ImportBody(compiled.Value.StepText).Value.Topology.Faces.Count(), evidence.CoveredFaces.Distinct().Count());
        var sheet = Assert.Single(artifacts.Drawing.Pages);
        Assert.Equal(part.Artifacts!.Drawing.Pages[0].Annotations.Select(a => a.EngineeringDisplay), sheet.Annotations.Select(a => a.EngineeringDisplay));
        Assert.Contains(sheet.Annotations, a => a.EngineeringDisplay.Contains(callout, StringComparison.Ordinal));
        var schedule = Assert.Single(sheet.Tables);
        if (family == "AngleStock")
        {
            Assert.Equal(5, sheet.Annotations.Count(a => a.Kind == DrawingAnnotationKind.LinearDimension));
            Assert.Equal("RIGHT", Assert.Single(evidence.Holes).View);
            Assert.Equal(new[] { "R1", "13", "38", "D1" }, Assert.Single(schedule.Rows));
        }
        else
        {
            Assert.Contains(schedule.Rows, r => r.SequenceEqual(new[] { "H3", "64", "35", "D2" }));
            Assert.Equal(4, evidence.Holes.Count(h => h.MouthDiameter == 11 && h.RecessDepth == 6.5 && h.EntryFace == "TOP"));
        }
        // A well-formed file with a single dropped dimension must fail the readback gate.
        var xml = File.ReadAllText(artifacts.SvgPath);
        var damaged = xml.Replace("THRU", "OMITTED", StringComparison.Ordinal);
        Assert.NotEqual(xml, damaged);
        File.WriteAllText(artifacts.SvgPath, damaged);
        var error = Assert.Throws<InvalidOperationException>(() =>
            DrawingExportAudit.Verify(artifacts.Drawing, artifacts.PdfPath, artifacts.SvgPath, artifacts.PptxPath));
        Assert.StartsWith("drawing-export-incomplete: SVG", error.Message);
    }

    [Theory]
    [InlineData("Hole<Shaft> Bore { on: +Z; center: Point2(0mm, 0mm); diameter: 4mm; end: Blind 3mm }", "DEPTH 3", "FROM TOP", "BLIND")]
    [InlineData("Hole<Shaft> Bore { on: -Z; center: Point2(2mm, 5mm); diameter: 4mm; end: Blind 3mm }", "DEPTH 3", "FROM BOTTOM", "BLIND")]
    [InlineData("Hole<Counterbore> Bore { on: -Z; center: Point2(2mm, 5mm); diameter: 6mm; counterboreDiameter: 12mm; counterboreDepth: 5mm; end: ThroughAll }", "THRU", "C'BORE Ø12 DEPTH 5 FROM BOTTOM", "THRU")]
    [InlineData("Hole<Countersink> Bore { on: -Z; center: Point2(0mm, 0mm); diameter: 6mm; countersinkDiameter: 14mm; countersinkAngle: 90deg; end: ThroughAll }", "THRU", "C'SINK Ø14 × 90° FROM BOTTOM", "THRU")]
    public void HoleEndConditionsControlTheScheduleAndHiddenLines(string feature, string size, string detail, string extent)
    {
        using var scratch = new Scratch();
        var path = Path.Combine(scratch.Path, "plate.firmament");
        File.WriteAllText(path, "Model Plate { units: mm Box Stock { size: [50mm, 40mm, 12mm] } Modify Stock { " + feature + " } }");
        var result = FirmamentDrawingCompiler.Generate(path, scratch.Path);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var drawing = result.Artifacts!.Drawing;
        var page = Assert.Single(drawing.Pages);
        Assert.Equal(extent, Assert.Single(drawing.DefinitionEvidence!.Holes).Extent);
        Assert.Contains(size, page.Annotations.Single(a => a.Identity == "group:D1").EngineeringDisplay);
        Assert.Contains(detail, page.Annotations.Single(a => a.Identity == "section:D1").EngineeringDisplay);
        Assert.True(page.Views.Single(v => v.Identity == "FRONT").Primitives.Count(p => p.Kind == DrawingPrimitiveKind.Hidden) >= 3);
        if (feature.Contains("2mm, 5mm", StringComparison.Ordinal))
            Assert.Equal(new[] { "H1", "27", "25", "D1" }, Assert.Single(Assert.Single(page.Tables).Rows));
        if (extent == "BLIND") Assert.DoesNotContain("THRU", File.ReadAllText(result.Artifacts.SvgPath));
        else Assert.Contains(page.Views.Single(v => v.Identity == "TOP").Primitives, p => p.Kind == DrawingPrimitiveKind.Hidden);
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(System.IO.Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory!.FullName;
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BundlesKeepTheDefinitionAndPutEachRegisterBesideItsOwnProjection(bool reference)
    {
        using var scratch = new Scratch();
        var source = File.ReadAllText(Fixture()).Replace("Pmi {", """
            Pmi {
                Bundle Mount { records: [Size1, Size2]; view: Front }
                Bundle Pilot { records: [Size3]; view: Front }
                Bundle Locate { records: [A, Size4]; view: Top }
            """);
        var product = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(product.IsSuccess, string.Join("\n", product.Diagnostics));
        var bundles = FirmamentDrawingCompiler.AuthoredPmiBundles(product.Value);
        var expected = FirmamentDrawingCompiler.AuthoredPmiNames(product.Value);
        Assert.Equal(11, expected.Count);
        var result = FirmamentDrawingCompiler.GenerateFromStep(product.Value.StepText, "Plate", "part.firmament",
            expected, scratch.Path, new(reference) { Bundles = bundles });
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var drawing = result.Artifacts!.Drawing;
        Assert.Equal(!reference, drawing.DefinitionEvidence!.NominalGeometryComplete);
        if (!reference) Assert.Equal(10, Assert.Single(drawing.Pages[0].Tables).Rows.Count);
        foreach (var bundle in bundles)
        {
            var page = Assert.Single(drawing.Pages, p => p.Views.Any(v => v.PmiBundle == bundle.Name));
            var view = Assert.Single(page.Views);
            Assert.Equal(bundle.View, view.Identity);
            Assert.Equal(DrawingHiddenLinePolicy.VisibleAndHidden, view.HiddenLinePolicy);
            var table = Assert.Single(page.Tables);
            Assert.False(table.Bounds.Intersects(view.Viewport));
            Assert.Equal(table.Bounds.Width, table.ColumnWidths!.Sum(), 6);
            Assert.Equal(bundle.Records.Order(), table.Rows.Select(row => row[1]).Order());
            Assert.Equal(bundle.Records.Order(), view.AssignedPmi.Select(r => r.Split(':').Last()).Order());
        }
        if (reference) Assert.Equal(11, drawing.Pages.SelectMany(page => page.Tables).Sum(t => t.Rows.Count));
    }

    [Theory]
    [InlineData("Bundle X { records: [Lost] }")]
    [InlineData("Bundle X { records: [] }")]
    [InlineData("Bundle X { records: [A]; view: Back }")]
    [InlineData("Bundle X { records: [A]; view: Top; view: Right }")]
    [InlineData("Bundle X { records: [A] } Bundle Y { records: [A] }")]
    [InlineData("Bundle X { records: [A] } Bundle X { records: [Size1] }")]
    [InlineData("Bundle X { records: [A]; view: Front } Label L { record: A; view: Top }")]
    public void BrokenBundleOwnershipIsAnAuthoringError(string directive)
    {
        var result = FirmamentBuildAndExport.CompileSource(File.ReadAllText(Fixture()).Replace("Pmi {", "Pmi {\n" + directive + "\n"));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => (d.Source + d.Message).Contains("pmi-bundle-invalid"));
    }

    [Fact]
    public void ResolvedPolicyFitsTheTwoSheetRegisterWithoutDroppingShopNotes()
    {
        using var scratch = new Scratch();
        var source = File.ReadAllText(Path.Combine(Root(), "fixtures/Canonical/PMI/showcase-bearing-mount.firmament"))
            .Replace("policy: Prototype", "policy: Standard.Tolerances.ISO2768m; edition: 1989");
        var model = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(model.IsSuccess, string.Join("; ", model.Diagnostics.Select(i => i.Message)));
        // Exercise the compact reference register even when the part also qualifies for dimensioned sheets.
        var result = FirmamentDrawingCompiler.GenerateFromStep(model.Value.StepText, "Fixture", "fixture.step",
            FirmamentDrawingCompiler.AuthoredPmiNames(model.Value), scratch.Path,
            new(ReferenceOnly: true) { Bundles = FirmamentDrawingCompiler.AuthoredPmiBundles(model.Value) });
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics));
        var pages = result.Artifacts!.Drawing.Pages;
        Assert.Equal(2, pages.Count);
        var notes = pages.SelectMany(p => p.Notes).ToArray();
        Assert.Contains(notes, n => n.Contains("ISO2768m 1989 (pinned)"));
        Assert.Contains(notes, n => n.Contains("BORE Ra 0.8"));
        var rows = pages.SelectMany(p => p.Tables).SelectMany(t => t.Rows);
        Assert.Contains(rows, r => r[1] == "PocketDepth" && r[3] == "2X 6 ±0.1");
        Assert.Contains(rows, r => r[1] == "MountSize" && r[3] == "4X 6.5 ±0.2");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PositionScheduleUsesBoundPlanesAndPhysicalAxes(bool incompleteFrame)
    {
        using var scratch = new Scratch();
        var source = File.ReadAllText(Path.Combine(Root(), "fixtures/Canonical/PMI/showcase-bearing-mount.firmament"))
            .Replace("[-mountX, -mountY]", "[-51.125mm, -31.25mm]")
            .Replace("Datum B { target: face(-X)", "Datum B { target: face(+X)")
            .Replace("MountLocation", "SeatPattern");
        if (incompleteFrame) source = source.Replace("datumRefs: [A, B, C]", "datumRefs: [A, B]");
        var model = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(model.IsSuccess, string.Join("; ", model.Diagnostics.Select(i => i.Message)));
        var result = FirmamentDrawingCompiler.GenerateFromStepOrReference(model.Value.StepText, "Fixture", "fixture.step",
            FirmamentDrawingCompiler.AuthoredPmiNames(model.Value), scratch.Path, FirmamentDrawingCompiler.AuthoredPmiBundles(model.Value));
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics));
        var pages = result.Artifacts!.Drawing.Pages;
        var locationPages = pages.Where(p => p.Tables.Any(t => t.Kind == DrawingTableKind.BasicLocations)).ToArray();
        if (incompleteFrame)
        {
            Assert.Empty(locationPages);
            Assert.Contains(pages[0].Notes, n => n.Contains("CHECK AXIS LOCATIONS"));
            return;
        }
        Assert.Equal(2, pages.Count);
        Assert.All(pages, page => Assert.Equal((420d, 297d), (page.WidthMillimetres, page.HeightMillimetres)));
        Assert.Equal(new[] { "FRONT", "ISOMETRIC", "RIGHT", "TOP" }, pages[0].Views.Select(v => v.Identity).Order());
        var bundles = FirmamentDrawingCompiler.AuthoredPmiBundles(model.Value);
        Assert.Equal(bundles.Select(b => b.Name).Order(), pages.SelectMany(p => p.Views).SelectMany(v => v.PmiBundles).Order());
        Assert.Equal(28, pages.SelectMany(p => p.Tables).Where(t => t.Kind == DrawingTableKind.Design).Sum(t => t.Rows.Count));
        Assert.Equal(28, pages.SelectMany(p => p.Views).Sum(v => v.AssignedPmi.Count));
        Assert.Contains(pages[0].Notes, n => n.Contains("COUNTERBORE FROM STOCK TOP"));
        var sheet = Assert.Single(locationPages);
        Assert.Contains("Mounting", Assert.Single(sheet.Views).PmiBundles);
        var table = Assert.Single(sheet.Tables, t => t.Kind == DrawingTableKind.BasicLocations);
        Assert.Equal(new[] { "AXIS", "POS ID", "Ø NOM", "X FROM B", "Y FROM C" }, table.Columns);
        var mountSizes = sheet.Tables.SelectMany(t => t.Rows).Where(row => row[1] == "MountSize");
        Assert.Contains(mountSizes, row => row[2] == "C'BORE DIAMETER" && row[3] == "4X Ø11 ±0.1");
        Assert.Contains(mountSizes, row => row[2] == "C'BORE DEPTH" && row[3] == "4X 6.5 ±0.1");
        var controls = pages.SelectMany(p => p.Tables).SelectMany(t => t.Rows)
            .Where(row => row[2] == "POSITION").ToDictionary(row => row[1], row => row[0]);
        Assert.Equal(5, table.Rows.Count);
        Assert.Single(table.Rows, row => row.Skip(1).SequenceEqual(new[] { controls["BoreLocation"], "22", "-65", "45" }));
        Assert.Single(table.Rows, row => row.Skip(1).SequenceEqual(new[] { controls["SeatPattern"], "6.6", "-116.125", "13.75" }));
        Assert.Equal(4, table.Rows.Count(row => row[1] == controls["SeatPattern"]));
        Assert.Equal(table.Rows.Select(row => row[0]).Order(), sheet.Annotations.Where(a => a.Kind == DrawingAnnotationKind.Note).Select(a => a.EngineeringDisplay).Order());
        Assert.Equal(10, Assert.Single(sheet.Views).Primitives.Count(p => p.Kind == DrawingPrimitiveKind.CenterMark));
    }

    private static string BossPlate() =>
        File.ReadAllText(Path.Combine(Root(), "fixtures/Canonical/PMI/showcase-bearing-mount.firmament"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BossPlateDefinesTheSolidFromStepWithOrWithoutBundles(bool asymmetric)
    {
        using var scratch = new Scratch();
        var source = BossPlate();
        if (asymmetric)
            source = source.Replace("[-mountX, -mountY]", "[-51.125mm, -31.25mm]")
                .Replace("[-35mm, 0mm]", "[-36mm, 2mm]").Replace("height: 14mm", "height: 12mm")
                .Replace("6.5mm", "6.25mm").Replace("BearingMount", "Carrier").Replace("MountSize", "Fastener");
        var model = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(model.IsSuccess, string.Join("; ", model.Diagnostics.Select(i => i.Message)));
        var result = asymmetric
            ? FirmamentDrawingCompiler.GenerateFromStep(model.Value.StepText, "Part", "part.step", [], scratch.Path, new(AngularToleranceDegrees: 0.5))
            : FirmamentDrawingCompiler.GenerateFromStepOrReference(model.Value.StepText, "Part", "part.step",
                FirmamentDrawingCompiler.AuthoredPmiNames(model.Value), scratch.Path, FirmamentDrawingCompiler.AuthoredPmiBundles(model.Value));
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics));
        var ir = result.Artifacts!.Drawing;
        var proof = ir.DefinitionEvidence!;
        Assert.True(proof.NominalGeometryComplete && proof.MaterialSpecified);
        Assert.Equal(asymmetric, proof.DimensionalTolerancesComplete);
        if (!asymmetric) Assert.Contains(proof.MissingRequirements, m => m.Contains("angle"));
        Assert.False(proof.ProcessCapabilityVerified);
        Assert.Equal(5, proof.Holes.Count);
        Assert.Equal(2, ir.Pages.Count);
        Assert.All(ir.Pages, p => Assert.Equal(asymmetric ? "DIMENSIONED - REVIEW" : "INCOMPLETE REQUIREMENTS", p.InformationBlock!.Fields["Status"]));
        var views = ir.Pages.SelectMany(p => p.Views).ToArray();
        Assert.Equal(28, views.Sum(v => v.AssignedPmi.Count));
        Assert.Equal(asymmetric ? 0 : 8, views.Sum(v => v.PmiBundles.Count));
        Assert.Equal(2, views.Count(v => v.Identity.Contains("SECTION") && v.Primitives.Any(p => p.Kind == DrawingPrimitiveKind.SurfaceGrid)));
        var text = ir.Pages.SelectMany(p => p.Annotations).ToDictionary(a => a.Identity, a => a.EngineeringDisplay);
        Assert.Equal(asymmetric ? "6.25 ±0.1" : "6.5 ±0.1", text["dimension:MOUNT:depth"]);
        Assert.Equal(asymmetric ? "12 ±0.1" : "14 ±0.1", text["dimension:Rise"]);
        Assert.Equal("Ø11 ±0.1", text["section:MOUNT"]);
        Assert.Equal("Ø6.6 ±0.1", text["group:MOUNT"]);
        Assert.Equal("2X 6 ±0.1", text["dimension:POCKET:depth"]);
        Assert.Contains("Ø22 +0.021/0 THRU", text["group:BORE"]);
        var detail = ir.Pages[1];
        var top = detail.Views.Single(v => v.Identity == "TOP");
        var bore = proof.Holes.Single(h => h.Group == "BORE");
        var seat = proof.Holes.Where(h => h.Group == "MOUNT").OrderBy(h => h.Y).ThenBy(h => h.X).First();
        CheckRim("hub:outside", bore, 44);
        CheckRim("group:BORE", bore, bore.Diameter);
        CheckRim("mount:entry", seat, seat.MouthDiameter!.Value);

        void CheckRim(string id, DrawingDefinedHoleIr axis, double diameter)
        {
            var label = detail.Annotations.Single(a => a.Identity == id);
            var path = label.SelectedCandidate.Leader;
            Assert.Equal(3, path.Count);
            Assert.Equal(label.ProjectedAnchor, path[0]);
            Assert.Equal(path[1].Y, path[2].Y);
            var dx = path[0].X - (top.GeometryBounds.X + axis.X * top.Scale);
            var dy = path[0].Y - (top.GeometryBounds.Bottom - axis.Y * top.Scale);
            Assert.Equal(diameter * top.Scale / 2, Math.Sqrt(dx * dx + dy * dy), 6);
            Assert.Equal(0, dx * (path[1].Y - path[0].Y) - dy * (path[1].X - path[0].X), 6);
        }
        var rows = ir.Pages.SelectMany(p => p.Tables).SelectMany(t => t.Rows);
        Assert.Contains(rows, r => r[0] == "P1" && r[1] == (asymmetric ? "29 ±0.2" : "30 ±0.2") && r[2] == (asymmetric ? "47 ±0.2" : "45 ±0.2"));
        Assert.Contains(rows, r => r.Count == 4 && r[1] == (asymmetric ? "13.875" : "12") &&
            r[2] == (asymmetric ? "13.75" : "12") && r[3] == "MOUNT");
        Assert.Contains(rows, r => r[2] == "Ø0.25 (M) | A | B | C");
        Assert.Contains(rows, r => r[2].EndsWith(asymmetric ? "45° ±0.5°" : "45° (NOM)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("location: 0.2mm", "location: 4mm", "drawing-tolerance-envelope-invalid")]
    [InlineData("datumRefs: [A, B, C]", "datumRefs: [A, B]", "drawing-definition-incomplete")]
    [InlineData("    Dimension HubDiameter { target: hub.Diameter }", "", "drawing-definition-incomplete")]
    public void BossPlateRejectsIncompleteOrUnsafeRequirements(string from, string to, string code)
    {
        using var scratch = new Scratch();
        var source = BossPlate().Replace(from, to).Replace(", HubDiameter]", "]");
        var model = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(model.IsSuccess, string.Join("; ", model.Diagnostics.Select(i => i.Message)));
        var result = FirmamentDrawingCompiler.GenerateFromStep(model.Value.StepText, "Part", "part.step", [], scratch.Path);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.StartsWith(code, StringComparison.Ordinal));
    }

    [Fact]
    public void SeatDepthMustAgreeWithThePhysicalStepEvenWithReferenceFallback()
    {
        using var scratch = new Scratch();
        var product = FirmamentBuildAndExport.CompileSource(BossPlate());
        var original = product.Value.StepText;
        var edited = original.Replace("('counterbore depth',6.5,", "('counterbore depth',5.5,");
        Assert.NotEqual(original, edited);
        var rejected = FirmamentDrawingCompiler.GenerateFromStepOrReference(edited, "Fixture", "fixture.step", [], scratch.Path);
        Assert.False(rejected.IsSuccess);
        Assert.Contains(rejected.Diagnostics, d => d.Contains("CounterboreDepth") && d.Contains("6.5"));
    }

    private static string Fixture() => System.IO.Path.Combine(Root(), "fixtures/Regression/DrawingGeneration/inspection-plate.firmament");
    private sealed class Scratch : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(Root(), "artifacts/local/tests/drawing-definition", Guid.NewGuid().ToString("N"));
        public Scratch() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
}
