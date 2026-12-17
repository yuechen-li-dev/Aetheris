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

    /// <summary>The in-memory path the web runtime uses for USDA export: a source compiled
    /// under capture saves a file whose stored body and inputs write the build's STEP again.
    /// The gear's route keeps no runtime body; the body its STEP was written from is saved.</summary>
    [Theory]
    [InlineData("Canonical/Integration/inspection-block.firmament")]
    [InlineData("Regression/FrontendMigration/gear.firmament")]
    public void InMemoryBuildSavesUsdaThatWritesTheBuildsStep(string fixture)
    {
        var path = Path.Combine(FirmamentCorpusHarness.RepoRoot(), "fixtures", fixture);
        var source = File.ReadAllText(path);
        var (build, state) = Aetheris.Kernel.Firmament.Export.FirmamentUsdParts.Capture(
            () => FirmamentBuildAndExport.CompileSource(source, Path.GetDirectoryName(path)), Path.GetFileNameWithoutExtension(path), source, null);
        Assert.True(build.IsSuccess, string.Join("\n", build.Diagnostics.Select(d => d.Message)));
        Assert.NotNull(state);

        var (text, report) = state.Write(includeSource: false, Path.GetFileNameWithoutExtension(path) + ".usda");
        Assert.True(report.StepReproducible, report.StepNotReproducibleReason);
        Assert.Contains("def Mesh \"Display\"", text);
        Assert.DoesNotContain("aetheris:source:root", text);

        var part = Aetheris.Kernel.Firmament.Export.FirmamentUsdParts.Read(text);
        Assert.True(part.IsSuccess, string.Join("\n", part.Diagnostics.Select(d => d.Message)));
        var step = part.Value.ExportStep();
        Assert.True(step.IsSuccess, string.Join("\n", step.Diagnostics.Select(d => d.Message)));
        Assert.Equal(build.Value.StepText, step.Value);
    }
}
