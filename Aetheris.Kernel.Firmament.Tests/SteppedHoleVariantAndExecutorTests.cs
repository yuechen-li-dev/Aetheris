using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Holes")]
public sealed class SteppedHoleVariantAndExecutorTests
{
    [Fact]
    public void SteppedHolePlan_StillAdmitted()
    {
        var eval = new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(BuildStepped()));
        Assert.True(eval.Admissible);
        Assert.Contains("selected-variant:SteppedHoleVariant", eval.Evidence);
        var plan = Assert.IsType<HoleRecoveryPlan>(eval.Plan);
        Assert.Equal(HoleKind.Stepped, plan.HoleKind);
        Assert.Equal(3, plan.ProfileStack.Count);
        Assert.Equal(HoleEntryFeatureKind.Stepped, plan.EntryFeature);
        Assert.Contains(plan.ExpectedSurfacePatches, p => p.Role == HoleSurfacePatchRole.SteppedTransitionFloorAnnulus);
    }

    [Fact]
    public void SteppedHoleExecutor_CanonicalSteppedHole_ProducesBrepBody()
    {
        var plan = (HoleRecoveryPlan)new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(BuildStepped())).Plan!;
        var exec = HoleRecoveryExecutor.Execute(plan);
        Assert.Equal(HoleRecoveryExecutionStatus.Succeeded, exec.Status); // diag: string.Join(" | ", exec.Diagnostics)
        Assert.NotNull(exec.Body);
        Assert.Contains(exec.Diagnostics, d => d.Contains("profile-stack layer-count", StringComparison.Ordinal));
        Assert.Contains(exec.Diagnostics, d => d.Contains("layers=3"));
        Assert.Contains(exec.Diagnostics, d => d.Contains("profile-stack composition build succeeded", StringComparison.Ordinal));
        Assert.Contains(exec.Diagnostics, d => d.Contains("stepped executor route: profile-stack-extrude", StringComparison.Ordinal));
        Assert.Contains(exec.Diagnostics, d => d.Contains("profile-stack executor route: no 3D subtract route used", StringComparison.Ordinal));
    }


    [Fact]
    public void SteppedHoleStepSmoke_CanonicalSteppedHole_ExportsStep()
    {
        var plan = (HoleRecoveryPlan)new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(BuildStepped())).Plan!;
        var exec = HoleRecoveryExecutor.Execute(plan);
        Assert.Equal(HoleRecoveryExecutionStatus.Succeeded, exec.Status);
        var step = Step242Exporter.ExportBody(exec.Body!);
        Assert.True(step.IsSuccess);
        Assert.Contains("ISO-10303-21", step.Value, StringComparison.Ordinal);
        Assert.Contains("MANIFOLD_SOLID_BREP", step.Value, StringComparison.Ordinal);
        Assert.Contains("ADVANCED_FACE", step.Value, StringComparison.Ordinal);
        Assert.Contains("CYLINDRICAL_SURFACE", step.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("BREP_WITH_VOIDS", step.Value, StringComparison.Ordinal);
        Assert.Contains(exec.Diagnostics, d => d.Contains("stepped executor route: profile-stack-extrude", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void TranslatedOffCenterBoreKeepsItsWorldAxisAndShoulders(int side)
    {
        SdfNode Move(SdfNode shape, double x, double y, double z) =>
            new SdfTransformNode(shape, Transform3D.CreateTranslation(new Vector3D(x, y, z)));
        var stock = Move(new SdfBoxNode(30, 24, 10), 25, -14, 7);
        var shaft = Move(new SdfCylinderNode(2, 20), 28, -12, 7);
        var mid = Move(new SdfCylinderNode(3, 6), 28, -12, 7 + side * 2);
        var mouth = Move(new SdfCylinderNode(4, 4), 28, -12, 7 + side * 3);
        var root = new SdfSubtractNode(new SdfSubtractNode(new SdfSubtractNode(stock, shaft), mid), mouth);
        var result = FrepSemanticRecoveryRematerializer.TryRecover(root);
        Assert.True(result.Succeeded, string.Join(" | ", result.Diagnostics));
        var exported = Step242Exporter.ExportBody(result.Body!);
        Assert.True(exported.IsSuccess);
        var replay = Step242Importer.ImportBody(exported.Value);
        Assert.True(replay.IsSuccess);
        foreach (var body in new[] { result.Body!, replay.Value })
        {
            var rings = body.Geometry.Curves.Select(pair => pair.Value)
                .Where(curve => curve.Kind == Aetheris.Kernel.Core.Geometry.CurveGeometryKind.Circle3)
                .Select(curve => curve.Circle3!.Value).ToArray();
            Assert.All(rings, ring =>
            {
                Assert.Equal(28d, ring.Center.X, 8);
                Assert.Equal(-12d, ring.Center.Y, 8);
            });
            Assert.Equal(new[] { (-5d, 2d), (-1d, 2d), (-1d, 3d), (1d, 3d), (1d, 4d), (5d, 4d) },
                rings.Select(r => (Math.Round(side * (r.Center.Z - 7), 8), Math.Round(r.Radius, 8))).Distinct().Order().ToArray());
        }
    }

    [Fact]
    public void SteppedHole_InvalidPlanShape_RejectsBeforeEmission()
    {
        var eval = new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(BuildStepped()));
        var plan = Assert.IsType<HoleRecoveryPlan>(eval.Plan);
        var invalid = plan with { ProfileStack = [plan.ProfileStack[0], plan.ProfileStack[2]] };
        var exec = HoleRecoveryExecutor.Execute(invalid);
        Assert.Equal(HoleRecoveryExecutionStatus.UnsupportedPlan, exec.Status);
        Assert.Null(exec.Body);
        Assert.Contains(exec.Diagnostics, d => d.Contains("profile-stack rejected"));
        Assert.Null(exec.Body);
    }

    [Fact]
    public void SteppedHole_InvalidPlacement_RejectsBeforeEmission()
    {
        var eval = new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(BuildStepped()));
        var plan = Assert.IsType<HoleRecoveryPlan>(eval.Plan);
        var large = plan.ProfileStack[0] with { AnchorSide = HoleTierAnchorSide.Unknown };
        var medium = plan.ProfileStack[1] with { IsThrough = true };
        var small = plan.ProfileStack[2] with { IsThrough = false, ZMin = double.NaN };
        var invalid = plan with { ProfileStack = [large, medium, small] };
        var exec = HoleRecoveryExecutor.Execute(invalid);
        Assert.Equal(HoleRecoveryExecutionStatus.UnsupportedPlan, exec.Status);
        Assert.Null(exec.Body);
        Assert.Contains(exec.Diagnostics, d => d.Contains("profile-stack rejected"));
        Assert.Null(exec.Body);
    }

    [Fact] public void SteppedHoleVariant_DoesNotStealCounterbore() => Assert.Contains("selected-variant:CounterboreVariant", new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(BuildCounterbore())).Evidence);
    [Fact] public void SteppedHoleVariant_DoesNotStealThroughOrBlind() { Assert.Contains("selected-variant:ThroughHoleVariant", new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(new SdfSubtractNode(new SdfBoxNode(20,20,10), new SdfCylinderNode(2,20)))).Evidence); Assert.Contains("selected-variant:BlindHoleVariant", new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(new SdfSubtractNode(new SdfBoxNode(20,20,10), new SdfTransformNode(new SdfCylinderNode(2,4), Transform3D.CreateTranslation(new Vector3D(0,0,3)))))).Evidence); }
    [Fact] public void SteppedHoleVariant_RejectsNonCoaxialCylinders() => Assert.False(new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(BuildStepped(new Vector3D(1,0,-2)))).Admissible);
    [Fact] public void SteppedHoleVariant_RejectsInvalidRadiusOrdering() => Assert.False(new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(BuildStepped(mediumRadius:5))).Admissible);
    [Fact] public void SteppedHoleVariant_RejectsInvalidDepthOrdering() => Assert.False(new HoleRecoveryPolicy().Evaluate(new FrepMaterializerContext(BuildStepped(mediumHeight:2))).Admissible);

    private static SdfNode BuildCounterbore() => new SdfSubtractNode(new SdfSubtractNode(new SdfBoxNode(20, 20, 10), new SdfCylinderNode(2, 20)), new SdfTransformNode(new SdfCylinderNode(4, 4), Transform3D.CreateTranslation(new Vector3D(0, 0, -3))));
    private static SdfNode BuildStepped(Vector3D? mediumTranslation = null, double mediumRadius = 3, double mediumHeight = 6)
    {
        var host = new SdfBoxNode(20,20,10);
        var small = new SdfCylinderNode(2,20);
        var medium = new SdfTransformNode(new SdfCylinderNode(mediumRadius, mediumHeight), Transform3D.CreateTranslation(mediumTranslation ?? new Vector3D(0,0,2)));
        var large = new SdfTransformNode(new SdfCylinderNode(4,4), Transform3D.CreateTranslation(new Vector3D(0,0,3)));
        return new SdfSubtractNode(new SdfSubtractNode(new SdfSubtractNode(host, small), medium), large);
    }
}
