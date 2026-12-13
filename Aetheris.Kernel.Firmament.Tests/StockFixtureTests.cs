using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Surfacing")]
public sealed class StockFixtureTests
{
    // The nominal volumes come from the stock and cutter dimensions in mm.
    [Theory]
    [InlineData("OverhangingTab", 24 + 0.5 + 6)]
    [InlineData("UndersidePocket", 24 - 0.5)]
    [InlineData("ContainedAdd", 64)]
    [InlineData("CenteredPlate", 14400 - 192 * System.Math.PI)]
    [InlineData("MixedDrills", 14400 - 300 * System.Math.PI)]
    [InlineData("OffsetPocket", 48000 - 800)]
    [InlineData("AnnularSleeve", 11520 * System.Math.PI)]
    [InlineData("BlindFlange", (19200 - 1152) * System.Math.PI)]
    [InlineData("RectangularMortise", 12500 * System.Math.PI - 1600)]
    [InlineData("BossAfterBore", 14400 - (192 - 126) * System.Math.PI)]
    [InlineData("BroachedBore", 13793.92828647)] // 6 mm square plus four circular segments of R4.
    [InlineData("EnlargedOpening", 48000 - 18 * 12 * 20)]
    [InlineData("InspectionPlate", 120000 - 500 * System.Math.PI)]
    public void StockSurvivesStepReplay(string name, double volume)
    {
        var step = Verify($"fixtures/Regression/Compose/Stock/{name}.firmament", volume);
        if (name == "InspectionPlate")
        {
            Assert.Contains("DATUM('firmament-datum-reference:A'", step);
            Assert.Contains("DIMENSIONAL_SIZE(", step);
            Assert.Contains("DEBURR AND BREAK SHARP EDGES", step);
        }
    }

    [Theory]
    [InlineData("blind-hole-block-deep", 100000 - 1080 * System.Math.PI)]
    [InlineData("blind-hole-mount-block", 40000 - 250 * System.Math.PI)]
    [InlineData("counterbore-hole", 44800 - (6 * 49 + 10 * 12.25) * System.Math.PI)]
    [InlineData("countersink-hole", 44800 - (2 * (16 + 8 + 4) + 10 * 4) * System.Math.PI)]
    [InlineData("enclosure-hollow-box", 400000 - 88 * 68 * 46)]
    [InlineData("flange-bolt-circle", 12 * (1600 - 144 - 4 * 16) * System.Math.PI)]
    [InlineData("flange-plate-hole-pattern", 25600 - 256 * System.Math.PI)]
    [InlineData("mounting-bracket-basic", 24000 - 196 * System.Math.PI)]
    [InlineData("pocketed-plate", 64800 - 10800)]
    [InlineData("ribbed-support", 25600 + 10240 + 2 * 1536)]
    [InlineData("shaft-keyway", 51796.95996078)] // R15 shaft less a 6 mm slot ending at x = 5.
    [InlineData("simple-bracket", (60 + 50) * 10 * 20)]
    public void LabPartSurvivesStepReplay(string name, double volume) =>
        Verify($"Aetheris.Firmament.FrictionLab/Cases/{name}/part.firmament", volume);

    [Theory]
    [InlineData("loft-transition-test")]
    [InlineData("thread-helix-test")]
    public void LabTransitionExportsTrimmedSurfaces(string name)
    {
        var source = FirmamentCorpusHarness.ReadFixtureText($"Aetheris.Firmament.FrictionLab/Cases/{name}/part.firmament");
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess, string.Join(" | ", build.Diagnostics));
        Assert.Contains("B_SPLINE_SURFACE_WITH_KNOTS", build.Value.StepText);
        var replay = Step242Importer.ImportBody(build.Value.StepText);
        Assert.True(replay.IsSuccess, string.Join(" | ", replay.Diagnostics));
        Assert.Equal(build.Value.RuntimeBody!.Topology.Faces.Count(), replay.Value.Topology.Faces.Count());
    }

    private static string Verify(string path, double volume)
    {
        var source = FirmamentCorpusHarness.ReadFixtureText(path);
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess, string.Join(" | ", build.Diagnostics));
        var step = build.Value.StepText;
        var replay = Step242Importer.ImportBody(step);
        Assert.True(replay.IsSuccess, string.Join(" | ", replay.Diagnostics));
        foreach (var body in new[] { build.Value.RuntimeBody!, replay.Value })
        {
            // Imported periodic faces can require a mesh estimate. Refine it past the
            // interactive display budget so the same volume tolerance applies on replay.
            var mass = BrepMassProperties.TryEvaluateExactVolume(body, out var exact)
                ? exact
                : BrepMassProperties.Evaluate(body, BrepMassPropertiesOptions.Default with
                    { MinimumSegments = 48, MaximumSegments = 128 });
            Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);
            Assert.InRange(System.Math.Abs(mass.SignedVolume - volume), 0, volume * 0.0001);
        }

        return step;
    }
}
