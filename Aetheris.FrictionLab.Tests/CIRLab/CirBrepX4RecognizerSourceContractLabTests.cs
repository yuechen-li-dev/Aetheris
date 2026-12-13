using Aetheris.FrictionLab;
using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.Diagnostics;

namespace Aetheris.FrictionLab.Tests.CIRLab;

public sealed class CirBrepX4RecognizerSourceContractLabTests
{
    private static SdfNode Hole() => new SdfSubtractNode(new SdfBoxNode(40, 30, 12), new SdfCylinderNode(4, 20));

    private static NativeGeometryReplayLog Replay() => new([
        new NativeGeometryReplayOperation(2, "hole", "boolean:subtract", "base", "cylinder", "tool", null, default, "ref")
    ]);

    [Fact]
    public void Experiment2_NodeOnlyEnvelope_RecognizesDirectAndTransformWrappedSubtract_ButLacksProvenance()
    {
        var direct = new SdfSubtractNode(new SdfBoxNode(10, 10, 10), new SdfCylinderNode(2, 12));
        var wrapped = new SdfTransformNode(direct, Transform3D.CreateTranslation(new Vector3D(3, 0, 0)));

        var directResult = CirBrepX4RecognizerSourceContractLab.Recognize(CirBoxCylinderRecognizerInput.FromNode(direct));
        var wrappedResult = CirBrepX4RecognizerSourceContractLab.Recognize(CirBoxCylinderRecognizerInput.FromNode(wrapped));

        Assert.True(directResult.Recognition.Success, $"Node-only direct subtract should recognize; got {directResult.Recognition.Reason}: {directResult.Recognition.Diagnostic}");
        Assert.True(wrappedResult.Recognition.Success, $"Node-only wrapped subtract should recognize; got {wrappedResult.Recognition.Reason}: {wrappedResult.Recognition.Diagnostic}");
        Assert.Contains(directResult.Diagnostics, d => d.Contains("Replay unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public void Experiment3_NodePlusReplay_PreservesRecognition_AndAddsProvenanceDiagnostics()
    {
        var result = CirBrepX4RecognizerSourceContractLab.Recognize(CirBoxCylinderRecognizerInput.FromNode(Hole(), Replay()));

        Assert.True(result.Recognition.Success, $"Node+replay should preserve geometric recognition; got {result.Recognition.Reason}: {result.Recognition.Diagnostic}");
        Assert.Contains(result.Diagnostics, d => d.Contains("Replay matched subtract op", StringComparison.Ordinal));
        Assert.False(result.ReplayGeometryMismatch, "Replay should match node geometry for canonical fixture.");
    }

    [Fact]
    public void Experiment4_NativeStateAlone_IsInsufficientWithoutExplicitRoot()
    {
        var nativeState = new NativeGeometryState(NativeGeometryExecutionMode.CirOnly,
            NativeGeometryMaterializationAuthority.PendingRematerialization, null, "hole", Replay(), [],
            new NativeGeometryCirMirrorState(CirMirrorStatus.NotAttempted, null, []));

        var ex = Assert.Throws<InvalidOperationException>(() => CirBoxCylinderRecognizerInput.FromNativeState(nativeState));
        Assert.Contains("explicit SdfNode root is required", ex.Message, StringComparison.Ordinal);

        var input = CirBoxCylinderRecognizerInput.FromNativeState(nativeState, Hole());
        Assert.Same(nativeState.ReplayLog, input.ReplayLog);
        var recognized = CirBrepX4RecognizerSourceContractLab.Recognize(input);
        Assert.True(recognized.Recognition.Success, "NativeState wrapper with explicit root should recognize because geometry still comes from node.");
    }

    [Fact]
    public void Experiment6_MismatchPolicy_NodeGeometryIsAuthoritative_ReplayIsDiagnosticOnly()
    {
        var geometry = new SdfSubtractNode(new SdfBoxNode(10, 10, 10), new SdfSphereNode(2));
        var replay = Replay();

        var result = CirBrepX4RecognizerSourceContractLab.Recognize(CirBoxCylinderRecognizerInput.FromNode(geometry, replay));

        Assert.False(result.Recognition.Success, "Node geometry should reject non-cylinder subtract even if replay claims cylinder tool kind.");
        Assert.True(result.ReplayGeometryMismatch, "Node/replay disagreement should be surfaced as mismatch diagnostic.");
    }

    [Fact]
    public void Experiment7_RecommendedInputShape_SupportsNodeOnlyAndNodePlusReplayConstruction()
    {
        var nodeInput = CirBoxCylinderRecognizerInput.FromNode(new SdfSubtractNode(new SdfBoxNode(8, 8, 8), new SdfCylinderNode(1, 10)));
        Assert.NotNull(nodeInput.Root);
        Assert.Null(nodeInput.ReplayLog);

        var replay = new NativeGeometryReplayLog([]);
        var nodeReplayInput = CirBoxCylinderRecognizerInput.FromNode(nodeInput.Root, replay, "fixture");
        Assert.Same(replay, nodeReplayInput.ReplayLog);
        Assert.Equal("fixture", nodeReplayInput.SourceLabel);
    }
}
