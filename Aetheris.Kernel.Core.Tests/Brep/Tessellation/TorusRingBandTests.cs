using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Tests.Step242;

namespace Aetheris.Kernel.Core.Tests.Brep.Tessellation;

/// <summary>Two full circles bound two bands of a torus, a fillet and the rest of the tube. Which one is the face
/// follows from the direction its loops run in, and a closed circle's endpoints do not show it.</summary>
public sealed class TorusRingBandTests
{
    [Theory]
    [InlineData("testdata/step242/nist/CTC/nist_ctc_05_asme1_ap242-e1.stp")]
    [InlineData("testdata/step242/nist/STC/nist_stc_06_asme1_ap242-e3.stp")]
    public void AFilletBetweenTwoCirclesStaysBetweenThemAndTheShellCloses(string part)
    {
        var body = Step242Corpus.Body(part);
        var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.ForViewport(body)).Value;
        var bands = 0;
        foreach (var patch in mesh.FacePatches)
        {
            if (!body.TryGetFaceSurfaceGeometry(patch.FaceId, out var surface) || surface?.Torus is not { } torus || body.GetLoopIds(patch.FaceId).Count != 2) continue;
            bands++;
            // Every band in these parts is at most a quarter of the tube, so it reaches no more than one minor radius along
            // the axis. The rest of the tube reaches two.
            var heights = patch.Positions.Select(p => (p - torus.Center).Dot(torus.Axis.ToVector())).ToArray();
            Assert.InRange(heights.Max() - heights.Min(), 0, torus.MinorRadius * (1 + 1e-6));
        }
        Assert.True(bands > 0);
        Assert.True(DisplayClosedMesh.TryBuild(body, out _, out var failure), failure);
    }
}
