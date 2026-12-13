using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Firmament.Lowering;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Compatibility.V1;
using Aetheris.Kernel.Firmament.Execution;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Surfacing")]
public sealed class BooleanRetirementTests
{
    private const string Source = """
        {"firmament":{"version":1},"model":{"name":"Plate","units":"mm"},"ops":[
          {"op":"box","id":"stock","size":[40,30,12]},
          {"op":"subtract","id":"mount","from":"stock","with":{"op":"cylinder","radius":4,"height":20}}]}
        """;

    [Theory]
    [InlineData("add")]
    [InlineData("subtract")]
    [InlineData("intersect")]
    public void CompatibilityCompilerRefusesBeforeExecution(string name)
    {
        var source = Source.Replace("subtract", name).Replace("\"from\"", name switch
        {
            "add" => "\"to\"", "intersect" => "\"left\"", _ => "\"from\""
        });
        var result = FirmamentCorpusHarness.Compile(source).Compilation;
        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Contains($"'{name}'", diagnostic.Message);
        Assert.Contains("aetheris migrate", diagnostic.Message);
    }

    [Fact]
    public void DirectExecutionOfALoweredBooleanCannotBypassTheGuard()
    {
        var parsed = new LegacyFirmamentV1SourceReader().ReadAuto(Source);
        Assert.True(parsed.IsSuccess);
        var lowered = FirmamentPrimitiveLowerer.Lower(parsed.Value);
        Assert.True(lowered.IsSuccess);
        var plan = lowered.Value;

        // A typed plan still supports geometric analysis without executing a V1 operation.
        var cir = FirmamentCirLowerer.Lower(plan);
        Assert.True(cir.IsSuccess);
        var subtract = Assert.IsType<SdfSubtractNode>(cir.Value.Root);
        Assert.IsType<SdfBoxNode>(Assert.IsType<SdfTransformNode>(subtract.Left).Child);
        Assert.IsType<SdfCylinderNode>(Assert.IsType<SdfTransformNode>(subtract.Right).Child);
        Assert.True(CirBoxCylinderRecognizer.Recognize(new CirBoxCylinderRecognizerInput(subtract)).Success);


        var execution = FirmamentPrimitiveExecutor.Execute(plan);
        Assert.False(execution.IsSuccess);
        Assert.Contains("aetheris migrate", Assert.Single(execution.Diagnostics).Message);
    }

    [Theory]
    [InlineData("subtract", "intersect")]
    [InlineData("cylinder", "sphere")]
    [InlineData("stock\"", "not-valid\"")]
    public void RefusalNamesTheUnsupportedInput(string token, string replacement)
    {
        var result = FirmamentBooleanMigration.Rewrite(Source.Replace(token, replacement));
        Assert.False(result.IsSuccess);
        Assert.Contains(replacement.TrimEnd('"'), Assert.Single(result.Diagnostics).Message);
    }

    [Fact]
    public void OverlappingBoreAndSlotMustHaveAValidBodyBeforeStepRepair()
    {
        var source = Source.Replace("}]}",
            """},{"op":"subtract","id":"slot","from":"mount","with":{"op":"box","size":[9,8,12]},"place":{"on":"origin","offset":[5,0,0]}}]}""");
        var result = FirmamentBooleanMigration.Rewrite(source);
        if (result.IsSuccess)
        {
            // A future arrangement fix may make this valid. Check the source body unconditionally.
            var built = FirmamentBuildAndExport.CompileSource(result.Value);
            var mass = BrepMassProperties.Evaluate(built.Value.RuntimeBody!);
            Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);
        }
        else
        {
            Assert.Contains("solid validation", Assert.Single(result.Diagnostics).Message);
        }
    }

    [Fact]
    public void CylinderCutKeepsStockFrameAndPassesStepReplay()
    {
        var result = FirmamentBooleanMigration.Rewrite(Source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        Assert.Contains("Base stock { profile: Section0; from: -6mm; to: 6mm }", result.Value);
        Assert.Contains("Remove mount", result.Value);
        Check(result.Value, 40 * 30 * 12 - Math.PI * 16 * 12);
    }

    [Fact]
    public void PlacedUnionUsesBottomAnchoredStockAndTool()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Compatibility/LegacyV1/Examples/boolean_add_basic.firmament");
        var result = FirmamentBooleanMigration.Rewrite(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        Assert.Contains("Base carrier { profile: Section0; from: 0mm; to: 2mm }", result.Value);
        Assert.Contains("center: [3mm, 0mm]", result.Value);
        Check(result.Value, 6 * 2 * 2 + 0.5 + 3 * 2 * 1);
    }

    private static void Check(string source, double volume)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics));
        var replay = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(replay.IsSuccess);
        foreach (var body in new[] { built.Value.RuntimeBody!, replay.Value })
        {
            var mass = BrepMassProperties.Evaluate(body);
            Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);
            Assert.InRange(double.Abs(mass.SignedVolume - volume), 0, volume * 0.0001);
        }
    }
}
