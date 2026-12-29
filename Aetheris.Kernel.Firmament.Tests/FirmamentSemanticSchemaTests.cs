using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class FirmamentSemanticSchemaTests
{
    [Fact]
    public void SpellingLookupUsesTheOwningSchemasAndTheirPreferredCase()
    {
        foreach (var schema in FirmamentSemanticSchemas.All)
        {
            var owner = schema.Name.Split('<')[0];
            Assert.True(FirmamentSchemaSpellings.HasOwner(owner));
            foreach (var field in schema.Fields)
            {
                Assert.Equal(field.Name, FirmamentSchemaSpellings.CanonicalField(owner, field.Name));
                Assert.Equal(field.Name, FirmamentSchemaSpellings.CanonicalField(owner, FirmamentSourceSpelling.PreferredField(field.Name)));
            }
        }
        Assert.False(FirmamentSchemaSpellings.HasOwner("UserBox"));
        Assert.Null(FirmamentSchemaSpellings.CanonicalField("UserBox", "size"));
    }

    [Fact]
    public void NormalizationReusesEqualTextWithinNestedBuildsAndReleasesItOnFailure()
    {
        const string input = "Model M { units: mm }";
        string? first = null;
        Assert.Throws<InvalidOperationException>(() => FirmamentSourceSpelling.WithinCompilation<int>(() =>
        {
            first = FirmamentSourceSpelling.Normalize(input);
            var nested = FirmamentSourceSpelling.WithinCompilation(() =>
                FirmamentSourceSpelling.Normalize(new string(input.ToCharArray())));
            Assert.Same(first, nested);
            throw new InvalidOperationException();
        }));
        var next = FirmamentSourceSpelling.WithinCompilation(() => FirmamentSourceSpelling.Normalize(input));
        Assert.Equal(first, next);
        Assert.NotSame(first, next);
    }

    [Fact]
    public void GeneratedRegistry_IsStableOptInAndCoversFirstConstructs()
    {
        Assert.Equal("firmament-semantic-schema/1", FirmamentSemanticSchemas.Version);
        string[] expectedNames =
        [
            "Appearance", "FrameTransform", "Placement", "Pmi", "Note", "Provenance",
            "Box", "Circle2", "Compose", "Base", "Concept", "Points", "Cone", "ConvexHull", "Cylinder", "Declare", "Door", "Drape", "EdgeFinish", "Ellipsoid", "Extrude", "Fabric", "FigureFit", "Fitting", "Frustum", "Garment",
            "Groove", "Helix", "Hole", "Interface<Contact>", "Interface<Fixed>", "Interface<Prismatic>", "Interface<Revolute>",
            "Interface<Stitch>", "Inventory", "Joint", "Loft", "Model", "Modify", "Region", "Panel", "Path3", "Corner", "Follow", "Station", "Perforation", "Material", "Linear", "Series", "Polyhedron", "Pose", "PoseTransition",
            "Profile", "Rect2", "Rib", "Room", "RoundedBox", "RoundedRect2", "Scene", "Camera", "Section", "Slot2", "Sphere", "Stay", "Thread", "Torus", "Window",
        ];
        Assert.Equal(expectedNames, FirmamentSemanticSchemas.All.Select(schema => schema.Name));
        var hull = Assert.IsType<FirmamentConstructSchema>(FirmamentSemanticSchemas.Get("ConvexHull"));
        Assert.Equal(FirmamentSchemaValueKind.PointList, Assert.Single(hull.Fields, f => f.Name == "Points").Kind);
        var hole = Assert.IsType<FirmamentConstructSchema>(FirmamentSemanticSchemas.Get("Hole"));
        var diameter = Assert.Single(hole.Fields, f => f.Name == "Diameter");
        Assert.Equal("Hole.Diameter", diameter.Id.Value);
        Assert.Equal(FirmamentSchemaValueKind.Length, diameter.Kind);
        Assert.Equal(FirmamentUnitKind.Length, diameter.Unit);
        Assert.True(diameter.Required);
        var wall = Assert.Single(hole.Outputs);
        Assert.Equal("Hole.Wall", wall.Id.Value);
        Assert.Equal("HoleWallFace", wall.SourceRole);
        Assert.True(wall.SourceAddressable);
    }

    [Fact]
    public void ExistingLanguageHelp_ConsumesGeneratedHelixAndLoftFields()
    {
        var helix = FirmamentSemanticSchemas.Get("Helix")!;
        Assert.Equal("WireForm", helix.Context);
        Assert.Equal("AxisCoil", helix.CompatibilityAlias);
        Assert.Equal(helix.Fields.Select(f => f.Name), FirmamentSchemaAuthoringFields.For("Helix").Select(f => f.Name));
        Assert.Equal(helix.Fields.Select(f => f.Name), LoftOrHelixCompletion("Model M { WireForm Spring { Helix Winding {\n ", "Helix").Fields.Select(f => f.Name));

        var loft = FirmamentSemanticSchemas.Get("Loft")!;
        Assert.Contains("Loft Body", loft.Entry);
        Assert.Equal(loft.Fields.Select(f => f.Name), LoftAuthoringParser.SolidFields.Select(f => f.Name));
        Assert.Equal(loft.Fields.Select(f => f.Name), LoftOrHelixCompletion("Model M { Loft Body {\n ", "Loft").Fields.Select(f => f.Name));
    }

    [Fact]
    public void GraphAuthoringPresetsComeFromSchemaAndBuildOnTheirDocumentedHost()
    {
        var hole = FirmamentSemanticSchemas.Get("Hole")!;
        foreach (var on in hole.Fields.Single(f => f.Name == "On").Choices)
        foreach (var end in hole.Fields.Single(f => f.Name == "End").Choices)
        {
            var source = $"Model Preset {{ units: mm Box Body {{ size: [40mm, 30mm, 20mm] }} Modify Body {{ Hole<Shaft> H {{ on: {on} center: Point2(0mm, 0mm) diameter: 6mm end: {end} }} }} }}";
            var build = FirmamentBuildAndExport.CompileSource(source);
            Assert.True(build.IsSuccess, $"{on}/{end}: {string.Join(';', build.Diagnostics.Select(d => d.Message))}");
            Assert.Contains(FirmamentBuildAndExport.BoxAsComposeProvenance, build.Value.RuntimeCorrespondence!.ProvenanceChain);
        }
        var finish = FirmamentSemanticSchemas.Get("EdgeFinish")!;
        var completionSource = "Model M { Box B { size: [40mm,30mm,10mm] } Modify B { EdgeFinish F { ";
        var completion = FirmamentLanguageService.Complete(completionSource, "graph.firmament", "1", completionSource.Length);
        Assert.Equal("EdgeFinish", completion.Context);
        Assert.Equal(finish.Fields.Where(f => f.AppliesTo(null)).Select(f => f.Name), completion.Fields.Select(f => f.Name));
        var chamferSource = completionSource.Replace("EdgeFinish F", "EdgeFinish<Chamfer> F", StringComparison.Ordinal);
        var chamfer = FirmamentLanguageService.Complete(chamferSource, "graph.firmament", "1", chamferSource.Length);
        Assert.Equal(finish.Fields.Where(f => f.AppliesTo("Chamfer")).Select(f => f.Name), chamfer.Fields.Select(f => f.Name));
        foreach (var kind in new[] { "Chamfer", "Fillet" })
        {
            var source = $"Model Preset {{ units: mm Box Body {{ size: [40mm, 30mm, 10mm] }} Modify Body {{ EdgeFinish F {{ face: +Z target: Boundary kind: {kind} {(kind == "Chamfer" ? "distance" : "radius")}: 1mm }} }} }}";
            Assert.True(FirmamentBuildAndExport.CompileSource(source).IsSuccess);
        }
    }

    [Fact]
    public void ProfileWorkflowEntries_BuildAsWritten()
    {
        // Agents and completion copy these entries verbatim; each must compile in its documented host.
        string Entry(string name) => FirmamentSemanticSchemas.Get(name)!.Entry!;
        foreach (var shape in new[] { "Rect2", "RoundedRect2", "Circle2", "Slot2" })
        {
            var guide = Entry(shape);
            var profile = guide[(guide.IndexOf(' ') + 1)..guide.IndexOf('{')].Trim();
            var source = $"Model M {{ units: mm {guide} Profile P {{ Loop Outer {{ {profile} |> TraceLoop }} }} Extrude Body {{ profile: P; from: 0mm; to: 5mm }} }}";
            Assert.True(FirmamentBuildAndExport.CompileSource(source).IsSuccess, shape);
        }
        var plate = $"Model M {{ units: mm {Entry("Profile")} {Entry("Extrude")} }}";
        Assert.True(FirmamentBuildAndExport.CompileSource(plate).IsSuccess, plate);
        var composed = $"Model M {{ units: mm {Entry("Profile")} {Entry("Compose")} Modify Plate {{ Hole<Shaft> H {{ on: +Z center: Point2(19mm, 14mm) diameter: 5.5mm end: ThroughAll }} }} }}";
        Assert.True(FirmamentBuildAndExport.CompileSource(composed).IsSuccess, composed);
    }

    [Fact]
    public void ModifyFeaturesOnAPlainExtrude_AreCutLikeCompose()
    {
        var source = "Model M { units: mm Profile P = RoundedRect2 { center: [0mm, 0mm]; size: [50mm, 40mm]; radius: 3mm } Extrude Plate { profile: P; from: 0mm; to: 8mm } "
            + "Modify Plate { Hole<Shaft> A { on: +Z center: Point2(19mm, 14mm) diameter: 5.5mm end: ThroughAll } Hole<Shaft> B { on: +Z center: Point2(-19mm, -14mm) diameter: 5.5mm end: ThroughAll } } }";
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess, string.Join(';', build.Diagnostics.Select(d => d.Message)));
        var compose = FirmamentBuildAndExport.CompileSource(source.Replace("Extrude Plate { profile: P; from: 0mm; to: 8mm }", "Compose Plate { Base Plate { profile: P; from: 0mm; to: 8mm } }"));
        Assert.True(compose.IsSuccess);
        // Same prism, same cuts: both spellings report the same drilled features.
        static string Holes(FirmamentStepExportResult r) => string.Join(';', r.Features!.Select(f => $"{f.Name}:{f.Diameter}:{f.LocalU}:{f.LocalV}"));
        Assert.Equal("A:5.5:19:14;B:5.5:-19:-14", Holes(build.Value));
        Assert.Equal(Holes(compose.Value), Holes(build.Value));
    }

    [Fact]
    public void UnsupportedModifyFeaturesOnProfileBodies_RejectAtTheirDeclaration()
    {
        var source = "Model M {\n units: mm\n Profile P = Rect2 { center: [0mm, 0mm]; size: [60mm, 40mm] }\n Extrude Plate { profile: P; from: 0mm; to: 4mm }\n"
            + " Modify Plate {\n  Perforation Vent { on: +Z; diameter: 4mm; layout: Grid; pitch: 8mm; margin: 6mm }\n }\n}";
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(build.IsSuccess);
        var diagnostic = Assert.Single(build.Diagnostics.Select(d => FirmamentBuildAdmissionValidation.Present(d, "plate.firmament", source)), d => d.Code == Aetheris.Kernel.Firmament.Materializer.PrismaticProfileCompositionParser.ComposeModifyFeatureUnsupported);
        Assert.Equal(6, diagnostic.Line);
        Assert.StartsWith("Perforation is not supported on a Profile-based body", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConceptAndBox_KeepTheirSemanticBoundaries()
    {
        Assert.Empty(FirmamentSemanticSchemas.Get("Concept")!.Fields);
        var box = FirmamentSemanticSchemas.Get("Box")!;
        Assert.Contains(box.Fields, f => f.Name == "Size" && f.Kind == FirmamentSchemaValueKind.Vector && f.Unit == FirmamentUnitKind.Length);
        Assert.Contains(box.Fields, f => f.Name == "Bounds" && f.Kind == FirmamentSchemaValueKind.Box3);
        Assert.All(box.Fields, f => Assert.False(f.Required)); // Size or Bounds is required, not either field alone.
    }

    [Theory]
    [InlineData("Helix", "WireForm Spring")]
    [InlineData("Loft", "Construction Plane LowerFrame")]
    public void BareConstructSearchReturnsGeneratedLegalEntry(string name, string requiredContext)
    {
        var source = $"Model Draft {{ Units: mm\n {name}";
        var completion = FirmamentLanguageService.Complete(source, "draft.firmament", "1", source.Length);
        Assert.Equal("ConstructEntry", completion.Context);
        var entry = Assert.Single(completion.Entries!);
        Assert.Equal(name, entry.Name);
        Assert.Contains(requiredContext, entry.Source);
        Assert.Equal(FirmamentSourceSpelling.Prefer(FirmamentSemanticSchemas.Get(name)!.Entry!), entry.Source);
    }

    [Theory]
    [InlineData("Helix")]
    [InlineData("Loft")]
    [InlineData("Path3")]
    public void GeneratedEntryIsBuildable(string name)
    {
        var source = FirmamentSemanticSchemas.Get(name)!.Entry!;
        foreach (var spelling in new[] { source, FirmamentSourceSpelling.Prefer(source) })
        {
            var result = FirmamentBuildAndExport.CompileSource(spelling);
            Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(item => item.Message)));
        }
    }

    private static FirmamentLanguageCompletion LoftOrHelixCompletion(string source, string expected)
    {
        var result = FirmamentLanguageService.Complete(source, "draft.firmament", "1", source.Length);
        Assert.Equal(expected, result.Context);
        return result;
    }
}
