using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Holes")]
public sealed class HoleRecoveryExecutorPlacementDrivenTests
{
    [Fact]
    public void PlacementDriven_BlindHole_UsesSegmentZSpan()
    {
        var plan = (HoleRecoveryPlan)new HoleRecoveryPolicy()
            .Evaluate(new FrepMaterializerContext(
                new SdfSubtractNode(
                    new SdfBoxNode(20, 20, 10),
                    new SdfTransformNode(new SdfCylinderNode(2, 4), Transform3D.CreateTranslation(new Vector3D(0, 0, 3))))))
            .Plan!;

        var result = HoleRecoveryExecutor.Execute(plan);

        Assert.Equal(HoleRecoveryExecutionStatus.Succeeded, result.Status);
        CheckRoundTrip(result, 16, 1);
    }

    [Fact]
    public void PlacementDriven_Counterbore_UsesSegmentZSpans()
    {
        var plan = (HoleRecoveryPlan)new HoleRecoveryPolicy()
            .Evaluate(new FrepMaterializerContext(
                new SdfSubtractNode(
                    new SdfSubtractNode(new SdfBoxNode(20, 20, 10), new SdfCylinderNode(2, 20)),
                    new SdfTransformNode(new SdfCylinderNode(4, 4), Transform3D.CreateTranslation(new Vector3D(0, 0, -3))))))
            .Plan!;

        var result = HoleRecoveryExecutor.Execute(plan);

        Assert.Equal(HoleRecoveryExecutionStatus.Succeeded, result.Status);
        CheckRoundTrip(result, 88, -1);
    }

    [Fact]
    public void PlacementDriven_Countersink_UsesConeSegmentZSpan()
    {
        var cone = new SdfTransformNode(new SdfConeNode(2, 4, 4), Transform3D.CreateTranslation(new Vector3D(0, 0, 3)));
        var plan = (HoleRecoveryPlan)new HoleRecoveryPolicy()
            .Evaluate(new FrepMaterializerContext(
                new SdfSubtractNode(
                    new SdfSubtractNode(new SdfBoxNode(20, 20, 10), new SdfCylinderNode(2, 20)),
                    cone)))
            .Plan!;

        var result = HoleRecoveryExecutor.Execute(plan);

        Assert.Equal(HoleRecoveryExecutionStatus.Succeeded, result.Status);
        CheckRoundTrip(result, 24 + 4 * (4 + 8 + 16) / 3d, 1);
    }

    [Fact]
    public void PlacementDriven_ChamferedEntryTopBottom_UsesConeSegmentZSpan()
    {
        var top = new SdfSubtractNode(
            new SdfSubtractNode(new SdfBoxNode(20, 20, 10), new SdfCylinderNode(2, 20)),
            new SdfTransformNode(new SdfConeNode(2, 2.8, 1), Transform3D.CreateTranslation(new Vector3D(0, 0, 4.5))));

        var bottom = new SdfSubtractNode(
            new SdfSubtractNode(new SdfBoxNode(20, 20, 10), new SdfCylinderNode(2, 20)),
            new SdfTransformNode(new SdfConeNode(2.8, 2, 1), Transform3D.CreateTranslation(new Vector3D(0, 0, -4.5))));

        var topResult = HoleRecoveryExecutor.Execute((HoleRecoveryPlan)new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(top)).Plan!);
        var bottomResult = HoleRecoveryExecutor.Execute((HoleRecoveryPlan)new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(bottom)).Plan!);

        Assert.Equal(HoleRecoveryExecutionStatus.Succeeded, topResult.Status);
        Assert.Equal(HoleRecoveryExecutionStatus.Succeeded, bottomResult.Status);
        CheckRoundTrip(topResult, 36 + (4 + 5.6 + 7.84) / 3d, 1);
        CheckRoundTrip(bottomResult, 36 + (4 + 5.6 + 7.84) / 3d, -1);
    }

    [Fact]
    public void PlacementDriven_InvalidSegmentRejectsBeforeEmission()
    {
        var plan = new HoleRecoveryPlan(
            HoleHostKind.RectangularBox,
            HoleAxisKind.Z,
            HoleKind.Blind,
            HoleDepthKind.Blind,
            HoleEntryFeatureKind.Plain,
            HoleExitFeatureKind.ClosedBottom,
            4,
            20,
            20,
            10,
            Vector3D.Zero,
            Vector3D.Zero,
            [new(HoleProfileSegmentKind.Cylindrical, 2, 2, 0, 4, HoleTierAnchorSide.Unknown, 4, 1, 1, false, ["x"])],
            [],
            [],
            FrepMaterializerCapability.ExactBRep,
            []);

        var result = HoleRecoveryExecutor.Execute(plan);

        Assert.Equal(HoleRecoveryExecutionStatus.UnsupportedPlan, result.Status);
        Assert.Contains(result.Diagnostics, d => d.Contains("placement-invalid"));
        Assert.Null(result.Body);
    }

    [Fact]
    public void PlacementDriven_SteppedPlacementValidatedAndExecutionSucceeds()
    {
        var eval = new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(
            new SdfSubtractNode(
                new SdfSubtractNode(
                    new SdfSubtractNode(
                        new SdfBoxNode(20, 20, 10),
                        new SdfCylinderNode(2, 20)),
                    new SdfTransformNode(new SdfCylinderNode(3, 6), Transform3D.CreateTranslation(new Vector3D(0, 0, -2)))),
                new SdfTransformNode(new SdfCylinderNode(4, 4), Transform3D.CreateTranslation(new Vector3D(0, 0, -3))))));

        var result = HoleRecoveryExecutor.Execute((HoleRecoveryPlan)eval.Plan!);

        Assert.Equal(HoleRecoveryExecutionStatus.Succeeded, result.Status);
        CheckRoundTrip(result, 4 * 4 + 2 * 9 + 4 * 16, -1);
    }

    // The removed volumes are sums of cylinders and conical frusta divided by pi.
    // Equal volumes cannot distinguish a recess cut from the wrong end.
    private static void CheckRoundTrip(HoleRecoveryExecutionResult result, double removedOverPi, int entry)
    {
        Assert.NotNull(result.Body);
        var step = Step242Exporter.ExportBody(result.Body);
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics));
        var replay = Step242Importer.ImportBody(step.Value);
        Assert.True(replay.IsSuccess, string.Join(" | ", replay.Diagnostics));
        foreach (var body in new[] { result.Body, replay.Value })
        {
            var mass = BrepMassProperties.Evaluate(body);
            Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent, string.Join(" | ", mass.Diagnostics));
            // The mesh estimator approximates circular sections with chords. Bound
            // the error relative to the void, independently of the stock volume.
            var removed = Math.PI * removedOverPi;
            Assert.InRange(Math.Abs(4000 - mass.SignedVolume - removed), 0, removed * 0.001);
            Assert.True(entry * mass.Centroid!.Value.Z < 0, "The removed material must be on the selected side.");
        }
    }
}
