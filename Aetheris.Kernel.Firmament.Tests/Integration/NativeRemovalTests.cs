using Aetheris.Kernel.Core.Brep;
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
        Assert.DoesNotContain(edited.Value.MaterializedFeatures, feature => feature.Name == report.Target);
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
    public void RefusesIncompatibleBoundsOrTargets(string fixture, string correct, string wrong)
    {
        var source = Read(fixture);
        Assert.Contains(correct, source);
        var result = FirmamentBuildAndExport.CompileSource(source.Replace(correct, wrong, StringComparison.Ordinal));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("removal-rejected", StringComparison.Ordinal));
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
