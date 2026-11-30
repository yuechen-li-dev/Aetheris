using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class BoundaryComposeTests
{
    [Theory]
    [InlineData("sphere-lens", 2, 108.90854532444617)]
    [InlineData("spheres-union", 2, 938.2890058721515)]
    [InlineData("sphere-pocket", 7, 3738.2006122008506)]
    public void SharedRimBuildsOneOrientedStepSolid(string fixture, int faceCount, double expectedVolume)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(fixture));
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<BrepBody>(built.Value.RuntimeBody);
        Assert.Equal(faceCount, body.Topology.Faces.Count());
        var edge = Assert.Single(body.Topology.Edges, edge =>
            body.TryGetEdgeCurveGeometry(edge.Id, out var curve) && curve?.Circle3 is not null);
        var rimUses = body.Topology.Coedges.Where(use => use.EdgeId == edge.Id).ToArray();
        Assert.Equal(2, rimUses.Length);
        Assert.Single(rimUses, use => use.IsReversed);
        Assert.All(rimUses, use => Assert.True(body.Bindings.TryGetPcurveBinding(use.Id, out _)));
        Assert.Equal(faceCount, built.Value.RuntimeCorrespondence!.Descendants.Count(item => item.Face is not null));

        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Bodies);
        Assert.Single(imported.Value.Topology.Shells);
        var measured = BrepMassProperties.Evaluate(imported.Value);
        Assert.True(measured.IsEnclosed && measured.IsOrientationConsistent, string.Join(" | ", measured.Diagnostics));
        // The repo verifier uses a coarse mesh on spherical trims. This bound
        // catches a wrong retained region or cavity orientation.
        Assert.InRange(measured.SignedVolume, expectedVolume * 0.985, expectedVolume * 1.015);
    }

    [Theory]
    [InlineData("sphere-lens", "6mm, 0mm, 0mm", "10mm, 0mm, 0mm", "intersection-invalid")]
    [InlineData("sphere-lens", "Inside(Layout.A)", "Outside(Layout.A)", "sphere-faces-invalid")]
    [InlineData("sphere-pocket", "5mm }", "10mm }", "pocket-breakout")]
    [InlineData("sphere-pocket", "orientation: Reverse", "", "pocket-faces-invalid")]
    public void InvalidBoundaryRequestsReturnDiagnostics(string fixture, string from, string to, string diagnostic)
    {
        var source = Source(fixture);
        Assert.Contains(from, source, StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source.Replace(from, to, StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.StartsWith("firmament-compose-boundary-" + diagnostic, StringComparison.Ordinal));
    }

    private static string Source(string name) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Canonical/BoundaryCompose/{name}.firmament"));
}
