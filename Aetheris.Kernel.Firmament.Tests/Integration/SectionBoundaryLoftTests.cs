using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

[Trait("Suite", "Surfacing")]
public sealed class SectionBoundaryLoftTests
{
    [Theory]
    [InlineData("slab-pinched-on-four-guides", 6, 2436.0685714285714, 2124)]
    [InlineData("square-spire-on-four-guides", 5, 9423.771428571428, 2397.6)]
    [InlineData("square-to-round", 10, 35068.58347057703, 6241.372840065616)]
    [InlineData("square-to-round-three-times-larger", 10, 946851.7537055799, 56172.355560590544)]
    [InlineData("twisted-tapering-square", 6, 17333.333333333332, 4643.764402962483)]
    [InlineData("twisted-thin-blade", 6, 960, 7351.884474938799)]
    public void SectionBoundariesRoundTripAndMesh(string fixture, int faceCount, double volume, double area)
    {
        var compiled = FirmamentBuildAndExport.CompileSource(Source(fixture));
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics));
        Assert.DoesNotContain("RATIONAL_B_SPLINE", compiled.Value.StepText);
        var imported = Step242Importer.ImportBody(compiled.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        Assert.Single(imported.Value.Topology.Shells);
        Assert.Equal(faceCount, imported.Value.Topology.Faces.Count());

        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
        {
            ChordTolerance = 0.002,
            AngularToleranceRadians = double.Pi / 90,
            MaximumSegments = 1024,
        });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(imported.Value, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out var mesh, out var topology), topology.ToString());
        Assert.InRange(double.Abs(topology.SignedVolume - volume) / volume, 0, 1e-3);
        var meshArea = 0d;
        for (var i = 0; i < mesh.TriangleIndices.Count; i += 3)
        {
            var a = mesh.Positions[mesh.TriangleIndices[i]];
            var b = mesh.Positions[mesh.TriangleIndices[i + 1]];
            var c = mesh.Positions[mesh.TriangleIndices[i + 2]];
            meshArea += (b - a).Cross(c - a).Length / 2;
        }
        Assert.InRange(double.Abs(meshArea - area) / area, 0, 1e-3);
    }

    [Theory]
    [InlineData("twisted-thin-blade", "360deg", "361deg")]
    [InlineData("square-spire-on-four-guides", "    frontPoint: Point3(0mm, 0mm, 24mm)", "")]
    [InlineData("slab-pinched-on-four-guides", "3.2mm", "3mm")]
    public void InvalidSectionBoundaryIsRefused(string fixture, string field, string replacement)
    {
        var compiled = FirmamentBuildAndExport.CompileSource(Source(fixture).Replace(field, replacement, StringComparison.Ordinal));
        Assert.False(compiled.IsSuccess);
        Assert.Contains(compiled.Diagnostics, diagnostic => diagnostic.Message.Contains("firmament-section-boundary-invalid", StringComparison.Ordinal));
    }

    private static string Source(string fixture) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Loft/BrepBench/{fixture}.firmament"));
}
