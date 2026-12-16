using Aetheris.Kernel.Core.Brep.Interchange;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament;

namespace Aetheris.Kernel.Firmament.Tests.Export;

/// <summary>
/// A compiled body saved as the USDA B-rep layer and reloaded must equal the
/// original bit for bit and export the same STEP text. One fixture per geometry
/// family that format 1.0 stores.
/// </summary>
[Trait("Suite", "Import")]
public sealed class UsdBrepRoundTripTests
{
    public static TheoryData<string> Families =>
    [
        "Integration/inspection-block.firmament",                     // planes, cylinders, circles
        "Primitives/torus.firmament",
        "DisplayProjection/sphere.firmament",
        "BoundaryCompose/cone-hollowed-to-a-thousandth-wall.firmament",
        "BoundaryCompose/paraboloid-tip-a-ten-thousandth-high.firmament", // spline surface, circle pcurves
        "Boundary2/closed-ellipse-extrusion.firmament",               // ellipse, linear extrusion
        "BoundaryCompose/half-balls-overlapping.firmament",           // polynomial pcurves
    ];

    [Theory, Trait("Category", "Slow")]
    [MemberData(nameof(Families))]
    public void CompiledBodyReloadsExactlyAndExportsIdenticalStep(string fixture)
    {
        var path = Path.Combine(FirmamentCorpusHarness.RepoRoot(), "fixtures", "Canonical", fixture);
        var built = FirmamentBuildAndExport.CompileForMeasurement(File.ReadAllText(path), Path.GetDirectoryName(path));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<Aetheris.Kernel.Core.Brep.BrepBody>(built.Value.RuntimeBody);

        var columns = BrepColumnCodec.Encode(body);
        var text = BrepUsda.Write(columns, new BrepUsdaHeader("test", Path.GetFileNameWithoutExtension(fixture)));
        var reloaded = BrepColumnCodec.Decode(BrepUsda.Read(text).Columns);

        Assert.Equal(BrepUsda.ContentSha256(columns), BrepUsda.ContentSha256(BrepColumnCodec.Encode(reloaded)));
        Assert.Equal(Step242Exporter.ExportBody(body).Value, Step242Exporter.ExportBody(reloaded).Value);
    }
}
