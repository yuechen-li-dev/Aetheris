using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Tests.Step242;

namespace Aetheris.Kernel.Core.Tests.Brep.Tessellation;

/// <summary>The mesh behind STL and OBJ export closes on real parts. The FTC-08 tessellated file is left out: it has no B-rep.</summary>
public sealed class NistMeshExportTests
{
    /// <summary>FTC-06: two faces of one sphere meet along a great circle. STC-07: a spline edge whose samples bunch up, and
    /// a fillet whose samples are straight in its chart.</summary>
    [Theory]
    [Trait("Category", "Slow")]
    [InlineData("FTC/nist_ftc_06_asme1_ap242-e2.stp")]
    [InlineData("STC/nist_stc_07_asme1_ap242-e3.stp")]
    public void AHardPartCloses(string part) => Closes(part);

    [Fact]
    [Trait("Category", "Release")]
    public void EveryPartCloses()
    {
        foreach (var set in new[] { "CTC", "FTC", "STC" })
            foreach (var file in Directory.GetFiles(Step242Corpus.Path("testdata/step242/nist/" + set), "*.stp"))
                if (!file.EndsWith("-tg.stp", StringComparison.Ordinal)) Closes(set + "/" + System.IO.Path.GetFileName(file));
    }

    private static void Closes(string part)
    {
        var body = Step242Corpus.Body("testdata/step242/nist/" + part);
        if (SurfaceMeshIrTessellator.TryBuild(body, SurfaceMeshPolicy.ForMeshExport(body), out var charted)
            && SurfaceMeshIrTessellator.TryLowerToTriangleMesh(SurfaceMeshIrTessellator.WithFlatCells(body, charted), out _, out var report)
            && report.IsWatertight) return;
        Assert.True(DisplayClosedMesh.TryBuild(body, out _, out var failure), part + ": " + failure);
    }
}
