using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Holes")]
public sealed class LocalFrameHoleBRepPlanTests
{
    [Fact]
    public void PositiveXConstructionPlane_BlindDrillPoint_IsExactPlanOwnedAndSelectable()
    {
        var result = Inspect(Blind);
        Assert.True(result.Succeeded, string.Join(" | ", result.Diagnostics));
        var evidence = result.Evidence!;
        Assert.Equal(HoleHostTraversalClassification.OneContiguousInterval, evidence.HostTraversal!.Classification);
        Assert.True(evidence.Contract!.ContractSatisfied);
        Assert.True(evidence.Contract.IsBlind);
        Assert.False(evidence.Contract.HasExit);
        Assert.True(evidence.Contract.RemainingWall > 0d);
        var plan = result.Correspondence!;
        Assert.DoesNotContain(plan.Descendants, d => d.Role == SemanticTopologyRole.HoleExitLoop);
        Assert.Contains(plan.Descendants, d => d.Role == SemanticTopologyRole.HoleShaftToDrillPointLoop);
        Assert.Contains(plan.Descendants, d => d.Role == SemanticTopologyRole.HoleDrillPointFace);
        Assert.Contains(plan.Descendants, d => d.Role == SemanticTopologyRole.HoleTipVertex);
        Assert.Contains(result.Body!.Geometry.Surfaces, s => s.Value.Cylinder is { } c && Math.Abs(c.Axis.ToVector().X - 1d) < 1e-12 && Math.Abs(c.Radius - 4d) < 1e-12);
        Assert.Contains(result.Body!.Geometry.Surfaces, s => s.Value.Cone is { } c && Math.Abs(c.Axis.ToVector().X + 1d) < 1e-12 && Math.Abs(c.SemiAngleRadians - 59d * Math.PI / 180d) < 1e-12);

        var transition = new SemanticSelectionRequest("selection:transition", "transition", "Base", [result.SourceStableId!],
            SemanticTopologyRole.HoleShaftToDrillPointLoop, SemanticSelectionRequirement.ClosedLoop, "fixture");
        Assert.True(SemanticTopologySelectionResolver.Resolve(result.Body!, plan, transition).Succeeded);
        var mass = BrepMassProperties.Evaluate(result.Body!);
        Assert.True(mass.IsEnclosed);
        Assert.True(mass.IsOrientationConsistent);
        var step = Step242Exporter.ExportBody(result.Body!);
        Assert.True(step.IsSuccess);
        var reimport = Step242Importer.ImportBody(step.Value!);
        Assert.True(reimport.IsSuccess);
        Assert.Contains(reimport.Value!.Geometry.Surfaces, s => s.Value.Cone is not null);
    }

    [Fact]
    public void PositiveXConstructionPlane_ThroughAll_IsExactAndPlanOwned()
    {
        var result = Inspect(Through);
        Assert.True(result.Succeeded, string.Join(" | ", result.Diagnostics));
        Assert.Equal([0d, 100d], result.Evidence!.HostInterval);
        Assert.Equal("construction:PositiveXWorkplane", result.Evidence.ConstructionPlaneId);
        Assert.Equal([1d, 0, 0], result.Evidence.AxisZ);
        Assert.Equal([-50d, 10, 6], result.Evidence.WorldMouthCenter);
        var plan = result.Correspondence!;
        Assert.Contains(result.Body!.Geometry.Surfaces, s => s.Value.Cylinder is { } c && Math.Abs(Math.Abs(c.Axis.ToVector().X) - 1d) < 1e-12 && Math.Abs(c.Radius - 4d) < 1e-12);
        Assert.Contains(plan.Descendants, d => d.Role == SemanticTopologyRole.HoleEntryLoop);
        Assert.Contains(plan.Descendants, d => d.Role == SemanticTopologyRole.HoleExitLoop);
        Assert.Contains(plan.Descendants, d => d.Role == SemanticTopologyRole.HoleWallFace);

        var mass = BrepMassProperties.Evaluate(result.Body!);
        Assert.True(mass.IsEnclosed);
        Assert.True(mass.IsOrientationConsistent);
        var analyticVolume = 100d * 60d * 12d - Math.PI * 4d * 4d * 100d;
        Assert.True(mass.ErrorBound.HasValue);
        Assert.InRange(Math.Abs(mass.AbsoluteVolume - analyticVolume), 0d, mass.ErrorBound!.Value);

        var step = Step242Exporter.ExportBody(result.Body!);
        Assert.True(step.IsSuccess);
        var reimport = Step242Importer.ImportBody(step.Value!);
        Assert.True(reimport.IsSuccess);
        // The cylinder parameter axis may point out of the stock. Entry and exit
        // are fixed by the authored workplane and the actual trims.
        var rims = reimport.Value.Geometry.Curves.Select(c => c.Value.Circle3).Where(c => c.HasValue).Select(c => c!.Value.Center);
        Assert.Equal([-50d, 50d], rims.Select(p => p.X).Distinct().Order().ToArray());
        Assert.All(rims, p => { Assert.Equal(10d, p.Y); Assert.Equal(6d, p.Z); });
        Assert.Contains(reimport.Value!.Geometry.Surfaces, s => s.Value.Cylinder is { } c && Math.Abs(Math.Abs(c.Axis.ToVector().X) - 1d) < 1e-12);
    }

    [Fact]
    public void PositiveXConstructionPlane_BlindDrillPoint_BreakthroughIsRejectedWithoutReinterpretation()
    {
        var result = Inspect(Blind.Replace("ShaftDepth(30mm)", "TotalDepth(100mm)"));
        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.StartsWith("BlindHoleBreakthrough:", StringComparison.Ordinal));
        Assert.Null(result.Body);
        Assert.Null(result.Correspondence);
    }

    [Fact]
    public void ConstructionPlane_MouthAwayFromBoxBoundary_IsRejectedExplicitly()
    {
        var result = Inspect(Through.Replace("-50mm", "0mm"));
        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.StartsWith("HoleDirectionDoesNotEnterHost", StringComparison.Ordinal));
    }

    private static string Blind => FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Hole/valid/construction-plane-blind-drillpoint-shaft-depth.firmament");
    private static string Through => FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Hole/valid/construction-plane-through-hole.firmament");

    private static SemanticHoleInspectionResult Inspect(string source)
    {
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.True(parsed.IsSuccess, string.Join(" | ", parsed.Diagnostics));
        return SemanticHoleInspection.Inspect(parsed.Document!, source);
    }
}
