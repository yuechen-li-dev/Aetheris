using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

[Trait("Suite", "Profile")]
public sealed class NativeRemovalTests
{
    [Theory]
    [InlineData("hole-deleted", 7, 1)]
    [InlineData("boss-deleted", 11, 5)]
    [InlineData("block-edge-round-deleted", 7, 1)]
    [InlineData("l-block-inside-round-deleted", 9, 1)]
    [InlineData("l-block-step-deleted", 8, 2)]
    [InlineData("open-slot-deleted", 10, 4)]
    [InlineData("side-notch-deleted", 9, 3)]
    [InlineData("block-bevel-deleted", 7, 1)]
    [InlineData("block-two-rounds-deleted", 8, 2)]
    [InlineData("cylinder-both-rims-rounds-deleted", 5, 2)]
    [InlineData("cylinder-rim-bevel-deleted", 4, 1)]
    [InlineData("cylinder-rim-round-deleted", 4, 1)]
    [InlineData("frustum-rim-bevel-deleted", 4, 1)]
    [InlineData("frustum-rim-round-deleted", 4, 1)]
    [InlineData("half-torus-both-rims-rounds-deleted", 4, 2)]
    [InlineData("half-torus-outer-rim-round-deleted", 3, 1)]
    [InlineData("hemisphere-rim-round-deleted", 3, 1)]
    [InlineData("hole-both-rim-rounds-deleted", 9, 2)]
    [InlineData("hole-rim-round-deleted", 8, 1)]
    [InlineData("rounded-box-top-rim-chain-deleted", 18, 8)]
    [InlineData("rounded-frustum-rounds-deleted", 5, 2)]
    [InlineData("rounded-frustum-top-round-deleted", 5, 1)]
    [InlineData("shaft-flat-deleted", 7, 1)]
    [InlineData("shaft-two-flats-deleted", 8, 2)]
    [InlineData("shaft-open-keyway-deleted", 12, 6)]
    [InlineData("hub-keyway-deleted", 13, 3)]
    [InlineData("tube-bore-ring-groove-deleted", 20, 10)]
    [InlineData("shaft-ring-groove-deleted", 7, 4)]
    [InlineData("shaft-round-groove-deleted", 5, 2)]
    [InlineData("shaft-v-groove-deleted", 6, 3)]
    [InlineData("frustum-ring-groove-deleted", 7, 4)]
    public void SuppressesAuthoredFeatureBeforeMaterialization(string fixture, int beforeFaces, int removedFaces)
    {
        var source = Read(fixture);
        var before = FirmamentBuildAndExport.CompileForMeasurement(source[..source.IndexOf("  Remove<", StringComparison.Ordinal)] + "}");
        Assert.True(before.IsSuccess, string.Join("\n", before.Diagnostics));
        var starting = Assert.IsType<BrepBody>(before.Value.RuntimeBody);
        Assert.Equal(beforeFaces, starting.Topology.Faces.Count());

        var edited = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(edited.IsSuccess, string.Join("\n", edited.Diagnostics));
        var report = Assert.IsType<FirmamentNativeRemovalReport>(edited.Value.NativeRemoval);
        Assert.Equal("BeforeMaterialization", report.Phase);
        Assert.Empty(report.RetiredFaces);
        Assert.DoesNotContain(edited.Value.MaterializedFeatures, feature => report.Targets.Contains(feature.Name));
        if (fixture == "shaft-two-flats-deleted") Assert.Equal(["LeftFlat", "RightFlat"], report.Targets);
        var body = Assert.IsType<BrepBody>(edited.Value.RuntimeBody);
        Assert.Equal(beforeFaces - removedFaces, body.Topology.Faces.Count());
        if (fixture == "block-edge-round-deleted")
        {
            var vertices = body.Topology.Vertices.Select(vertex =>
            {
                Assert.True(body.TryGetVertexPoint(vertex.Id, out var point));
                return point;
            }).ToArray();
            Assert.Contains(vertices, point => point.X == 20 && point.Y == 0 && point.Z == 10);
            Assert.Contains(vertices, point => point.X == 20 && point.Y == 10 && point.Z == 10);
        }
        var imported = Step242Importer.ImportBody(edited.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        Assert.Single(imported.Value.Topology.Shells);
        Assert.Equal(report.RetainedFaces, imported.Value.Topology.Faces.Count());
    }

    [Theory]
    [InlineData("hole-deleted", "Point3(6mm, 1mm, 0mm)", "Point3(10mm, 1mm, 0mm)")]
    [InlineData("boss-deleted", "target: Body.Post", "target: Body.Blank")]
    [InlineData("block-edge-round-deleted", "target: Body.Round", "target: Body.Top")]
    [InlineData("block-two-rounds-deleted", "Body.BackRound, Body.FrontRound", "Body.BackRound, Body.BackRound")]
    [InlineData("shaft-flat-deleted", "target: Body.Flat", "target: Body.Blank")]
    [InlineData("frustum-ring-groove-deleted", "Body.GrooveLower, Body.GrooveFloor, Body.GrooveUpper", "Body.GrooveLower, Body.GrooveUpper")]
    public void RefusesIncompatibleBoundsOrTargets(string fixture, string correct, string wrong)
    {
        var source = Read(fixture);
        Assert.Contains(correct, source);
        var result = FirmamentBuildAndExport.CompileSource(source.Replace(correct, wrong, StringComparison.Ordinal));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("removal-rejected", StringComparison.Ordinal)
            || diagnostic.Message.Contains("Select distinct features", StringComparison.Ordinal));
    }

    [Fact]
    public void RefusesToSuppressARaisedRidgeAsAnAxialGroove()
    {
        var source = Read("shaft-v-groove-deleted").Replace("Radius: 3mm", "Radius: 7mm", StringComparison.Ordinal);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("recess inside", StringComparison.Ordinal));
    }

    [Fact]
    public void ReplacesCountersunkHoleWithSameNamedThroughShaftBeforeMaterialization()
    {
        var source = Read("countersink-deleted");
        var before = FirmamentBuildAndExport.CompileSource(source[..source.IndexOf("  Replace ", StringComparison.Ordinal)] + "}");
        Assert.True(before.IsSuccess, string.Join("\n", before.Diagnostics));
        var starting = Assert.IsType<BrepBody>(before.Value.RuntimeBody);
        Assert.Contains(starting.Topology.Faces, face => starting.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Cone);

        var edited = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(edited.IsSuccess, string.Join("\n", edited.Diagnostics));
        var report = Assert.IsType<FirmamentNativeReplacementReport>(edited.Value.NativeReplacement);
        Assert.Equal("BeforeMaterialization", report.Phase);
        Assert.Equal("Bore", report.Feature);
        Assert.Equal("Hole<Shaft>", report.To);
        Assert.Single(edited.Value.MaterializedFeatures, feature => feature.Kind == "Hole" && feature.Name == "Bore");
        var import = Step242Importer.ImportBody(edited.Value.StepText);
        Assert.True(import.IsSuccess, string.Join("\n", import.Diagnostics));
        var wall = Assert.Single(import.Value.Topology.Faces, face => import.Value.GetFaceSurface(face.Id).Cylinder is not null);
        Assert.Equal(2, import.Value.GetFaceSurface(wall.Id).Cylinder!.Value.Radius, 9);
        Assert.DoesNotContain(import.Value.Topology.Faces, face => import.Value.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Cone);
    }

    [Fact]
    public void RefusesCountersinkReplacementThatChangesTheShaft()
    {
        var source = Read("countersink-deleted");
        var replace = source.IndexOf("  Replace ", StringComparison.Ordinal);
        source = source[..replace] + source[replace..].Replace("diameter: 4mm", "diameter: 5mm", StringComparison.Ordinal);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("preserve the bore", StringComparison.Ordinal));
    }

    [Fact]
    public void RefusesToSilentlyReseatThroughHoleWhenSuppressingItsBoss()
    {
        var source = Read("boss-deleted");
        var closeCompose = source.IndexOf("  }", StringComparison.Ordinal);
        source = source.Insert(closeCompose,
            "    Hole<Shaft> Bore { on: Top; center: Point2(0mm, 0mm); diameter: 2mm; end: ThroughAll }\n");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("support or extent", StringComparison.Ordinal));
    }

    private static string Read(string fixture) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Edit/BrepBench/{fixture}.firmament"));
}
