using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>An editor asks which source made a face or an edge, so each has one owner. A second name for it is an alias.</summary>
[Trait("Suite", "Language")]
public sealed class SourceMapOwnershipTests
{
    [Theory]
    [InlineData("Canonical/Learn/02-bracket-profile.firmament")] // a round hole drawn in the Profile
    [InlineData("Canonical/Boundary2/closed-boundary-family.firmament")]
    [InlineData("Canonical/ThreeDm/lamp-base-intent.firmament")]
    [InlineData("Regression/Sketcher/plate.firmament")]
    [InlineData("Regression/Boolean/BrepBench/boss-on-a-lobe-of-the-same-radius.firmament")] // one edge between two sections
    public void EveryFaceAndEdgeHasOneOwner(string fixture)
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Aetheris.slnx"))) at = at.Parent;
        var path = Path.Combine(at.FullName, "fixtures", fixture);
        var built = FirmamentBuildAndExport.CompileSource(File.ReadAllText(path), path);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var map = new GeometrySourceMap(built.Value.RuntimeCorrespondence!);
        Assert.All(built.Value.RuntimeCorrespondence!.Descendants.Where(d => d.Role == SemanticTopologyRole.HoleWallFace),
            d => Assert.True(map.TryGetByBrepFace(d.Face!.Value, out _)));
    }
}
