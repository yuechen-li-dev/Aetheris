using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Firmament.Execution;

namespace Aetheris.FrictionLab;

public sealed record CirBoxCylinderRecognizerInput(
    SdfNode Root,
    NativeGeometryReplayLog? ReplayLog = null,
    NativeGeometryState? NativeState = null,
    string? SourceLabel = null)
{
    public static CirBoxCylinderRecognizerInput FromNode(SdfNode root, NativeGeometryReplayLog? replayLog = null, string? sourceLabel = null)
        => new(root, replayLog, null, sourceLabel);

    public static CirBoxCylinderRecognizerInput FromNativeState(NativeGeometryState nativeState, SdfNode? root = null, string? sourceLabel = null)
    {
        ArgumentNullException.ThrowIfNull(nativeState);
        if (root is null)
        {
            throw new InvalidOperationException("NativeGeometryState does not contain a traversable CIR root; explicit SdfNode root is required for geometric recognition.");
        }

        return new(root, nativeState.ReplayLog, nativeState, sourceLabel);
    }
}

public sealed record CirBoxCylinderRecognitionWithDiagnostics(
    CirBoxCylinderRecognitionLabResult Recognition,
    IReadOnlyList<string> Diagnostics,
    bool ReplayGeometryMismatch);

public static class CirBrepX4RecognizerSourceContractLab
{
    public static CirBoxCylinderRecognitionWithDiagnostics Recognize(CirBoxCylinderRecognizerInput input)
    {
        var recognition = CirBoxCylinderRecognitionLab.Recognize(input.Root, allowTranslationWrappers: true);
        var diagnostics = new List<string>();
        var mismatch = false;

        if (input.ReplayLog is null)
        {
            diagnostics.Add("Replay unavailable; provenance fields (op/feature/tool ids) not attached.");
        }
        else
        {
            var subtractOps = input.ReplayLog.Operations.Where(o => string.Equals(o.OperationKind, "boolean:subtract", StringComparison.Ordinal)).ToArray();
            if (subtractOps.Length == 0)
            {
                diagnostics.Add("Replay present but no boolean:subtract operations were found.");
            }

            var boxCylinderSubtract = subtractOps.FirstOrDefault(o => string.Equals(o.ToolKind, "cylinder", StringComparison.Ordinal));
            if (boxCylinderSubtract is not null)
            {
                diagnostics.Add($"Replay matched subtract op '{boxCylinderSubtract.FeatureId}' from '{boxCylinderSubtract.SourceFeatureId}'.");
            }
            else if (recognition.Success)
            {
                diagnostics.Add("Geometry recognized as box-cylinder, but replay did not confirm cylinder subtract tool kind.");
                mismatch = true;
            }

            if (!recognition.Success && boxCylinderSubtract is not null)
            {
                diagnostics.Add("Replay suggests subtract+cylinder provenance, but geometry was not recognized from SdfNode.");
                mismatch = true;
            }
        }

        return new(recognition, diagnostics, mismatch);
    }
}
