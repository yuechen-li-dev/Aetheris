using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Kernel.Firmament.Diagnostics;
using Aetheris.Kernel.Firmament.Lowering;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Surfacing")]
public sealed class CirBrepMaterializerTests
{
    [Fact]
    public void MaterializerRegistry_Selects_BoxMinusCylinder()
    {
        var root = new SdfSubtractNode(
            new SdfTransformNode(new SdfBoxNode(20, 20, 10), Transform3D.CreateTranslation(new Vector3D(0, 0, 5))),
            new SdfTransformNode(new SdfCylinderNode(3, 20), Transform3D.CreateTranslation(new Vector3D(0, 0, 5))));
        var replay = BuildReplay("cylinder");

        var result = CirBrepMaterializer.TryMaterialize(new CirBrepMaterializer.CirBrepMaterializerContext(root, replay));

        Assert.True(result.IsSuccess);
        Assert.Equal("subtract_box_cylinder", result.SelectedStrategy);
        Assert.Equal(CirBrepMaterializer.BoxMinusCylinderPattern, result.PatternName);
        Assert.Contains(result.Correspondence!.Descendants, d => d.SourceStableId == "profile:tool:cut.Outer.Wall" && d.Face is not null);
        CheckRoundTrip(result, 4000 - Math.PI * 90);
    }

    [Fact]
    public void MaterializerRegistry_Selects_BoxMinusBox()
    {
        var root = new SdfSubtractNode(
            new SdfTransformNode(new SdfBoxNode(20, 20, 10), Transform3D.CreateTranslation(new Vector3D(0, 0, 5))),
            new SdfTransformNode(new SdfBoxNode(6, 20, 10), Transform3D.CreateTranslation(new Vector3D(7, 0, 5))));

        var result = CirBrepMaterializer.TryMaterialize(new CirBrepMaterializer.CirBrepMaterializerContext(root, BuildReplay("box")));

        Assert.True(result.IsSuccess);
        Assert.Equal("subtract_box_box", result.SelectedStrategy);
        Assert.Equal(CirBrepMaterializer.BoxMinusBoxPattern, result.PatternName);
        CheckRoundTrip(result, 2800);
    }

    [Fact]
    public void TranslatedBlindCutClipsAtTheTopOfTheStock()
    {
        var root = new SdfSubtractNode(
            new SdfTransformNode(new SdfBoxNode(20, 20, 10), Transform3D.CreateTranslation(new Vector3D(80, -20, 12))),
            new SdfTransformNode(new SdfCylinderNode(2, 10), Transform3D.CreateTranslation(new Vector3D(85, -18, 19))));
        CheckRoundTrip(CirBrepMaterializer.TryMaterialize(root), 4000 - Math.PI * 12);
    }

    [Theory]
    [InlineData(12, 0)]
    [InlineData(0, 10)]
    [InlineData(30, 30)]
    public void DisjointOrTangentToolsDoNotEmitUnchangedStock(double x, double z)
    {
        var root = new SdfSubtractNode(new SdfBoxNode(20, 20, 10),
            new SdfTransformNode(new SdfCylinderNode(2, 10), Transform3D.CreateTranslation(new Vector3D(x, 0, z))));
        var result = CirBrepMaterializer.TryMaterialize(root);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Body);
        Assert.Contains("does not cut", result.Message);
    }

    private static void CheckRoundTrip(CirBrepMaterializationResult result, double volume)
    {
        Assert.True(result.IsSuccess, result.Message);
        var step = Step242Exporter.ExportBody(result.Body!);
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics));
        var imported = Step242Importer.ImportBody(step.Value);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics));
        foreach (var body in new[] { result.Body!, imported.Value })
        {
            var mass = BrepMassProperties.Evaluate(body);
            Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);
            Assert.InRange(double.Abs(mass.SignedVolume - volume), 0, 0.5);
        }
    }

    [Fact]
    public void MaterializerRegistry_RejectionDiagnostics_ListRejectedStrategies()
    {
        var result = CirBrepMaterializer.TryMaterialize(new CirBrepMaterializer.CirBrepMaterializerContext(new SdfUnionNode(new SdfBoxNode(1, 1, 1), new SdfBoxNode(1, 1, 1)), null));

        Assert.False(result.IsSuccess);
        Assert.Equal("no-strategy-matched", result.UnsupportedReason);
        Assert.Contains(result.StrategyRejections, r => r.CandidateName == "subtract_box_cylinder");
        Assert.Contains(result.StrategyRejections, r => r.CandidateName == "subtract_box_box");
    }

    [Fact]
    public void ReplayGuided_Mismatch_IsDiagnosed()
    {
        var root = new SdfSubtractNode(new SdfBoxNode(20, 20, 10), new SdfBoxNode(6, 20, 10));
        var mismatchReplay = BuildReplay("cylinder");

        var result = CirBrepMaterializer.TryMaterialize(new CirBrepMaterializer.CirBrepMaterializerContext(root, mismatchReplay));

        Assert.False(result.IsSuccess);
        Assert.Contains("Replay/CIR mismatch", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CirMaterializer_BoxMinusTorus_FailsWithPreciseUnsupported()
    {
        var root = new SdfSubtractNode(new SdfBoxNode(20, 20, 10), new SdfTorusNode(8, 2));
        var replay = BuildReplay("torus");
        var result = CirBrepMaterializer.TryMaterialize(new CirBrepMaterializer.CirBrepMaterializerContext(root, replay));
        Assert.False(result.IsSuccess);
        Assert.Equal("subtract_box_torus", result.SelectedStrategy);
        Assert.Equal("materialization-unsupported", result.UnsupportedReason);
        Assert.Contains("recognized", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CirOnly_BoxMinusCylinder_RematerializesToBRepActive()
    {
        var plan = BuildBoxMinusCylinderPlan();
        var state = new NativeGeometryState(NativeGeometryExecutionMode.CirOnly, NativeGeometryMaterializationAuthority.PendingRematerialization, null, "hole", BuildReplay("cylinder"), [], new NativeGeometryCirMirrorState(CirMirrorStatus.NotAttempted, null, []));

        var remat = NativeGeometryRematerializer.TryRematerialize(plan, state);

        Assert.True(remat.IsSuccess, string.Join(" | ", remat.Diagnostics.Select(d => d.Message)));
        Assert.Equal(NativeGeometryExecutionMode.BRepActive, remat.Value.ExecutionMode);
    }

    [Fact]
    public void CirOnly_BoxMinusBox_RematerializesToBRepActive()
    {
        var plan = BuildBoxMinusBoxPlan();
        var state = new NativeGeometryState(NativeGeometryExecutionMode.CirOnly, NativeGeometryMaterializationAuthority.PendingRematerialization, null, "notch", BuildReplay("box"), [], new NativeGeometryCirMirrorState(CirMirrorStatus.NotAttempted, null, []));

        var remat = NativeGeometryRematerializer.TryRematerialize(plan, state);

        Assert.True(remat.IsSuccess, string.Join(" | ", remat.Diagnostics.Select(d => d.Message)));
        Assert.Equal(NativeGeometryExecutionMode.BRepActive, remat.Value.ExecutionMode);
    }

    private static NativeGeometryReplayLog BuildReplay(string toolKind)
        => new([
            new NativeGeometryReplayOperation(0, "base", "primitive:box", null, null, null, null, new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.None, null, null, Vector3D.Zero, Vector3D.Zero, true, null), null),
            new NativeGeometryReplayOperation(1, "cut", "boolean:subtract", "base", toolKind, "tool", null, new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.None, null, null, Vector3D.Zero, Vector3D.Zero, true, null), null)
        ]);

    private static FirmamentPrimitiveLoweringPlan BuildBoxMinusCylinderPlan()
    {
        var primitives = new[] { new FirmamentLoweredPrimitive(0, "base", FirmamentLoweredPrimitiveKind.Box, new FirmamentLoweredBoxParameters(20,20,10), null) };
        var booleans = new[] { new FirmamentLoweredBoolean(1, "hole", FirmamentLoweredBooleanKind.Subtract, "from", "base", new FirmamentLoweredToolOp("cylinder", new Dictionary<string,string>{{"op","cylinder"},{"radius","3"},{"height","20"}}, "op cylinder radius=3 height=20"), null) };
        return new FirmamentPrimitiveLoweringPlan(primitives, booleans, []);
    }

    private static FirmamentPrimitiveLoweringPlan BuildBoxMinusBoxPlan()
    {
        var primitives = new[] { new FirmamentLoweredPrimitive(0, "base", FirmamentLoweredPrimitiveKind.Box, new FirmamentLoweredBoxParameters(20,20,10), null) };
        var booleans = new[] { new FirmamentLoweredBoolean(1, "notch", FirmamentLoweredBooleanKind.Subtract, "from", "base", new FirmamentLoweredToolOp("box", new Dictionary<string,string>{{"op","box"},{"size","[6,20,10]"}}, "op box size=[6,20,10]"), new FirmamentLoweredPlacement(new FirmamentLoweredPlacementOriginAnchor(), true, new double[] { 7, 0, 0 }, null, null, null, [])) };
        return new FirmamentPrimitiveLoweringPlan(primitives, booleans, []);
    }
}
