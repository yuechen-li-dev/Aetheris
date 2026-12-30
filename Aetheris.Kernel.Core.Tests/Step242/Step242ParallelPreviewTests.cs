using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Execution;

namespace Aetheris.Kernel.Core.Tests.Step242;

[CollectionDefinition("STEP preview parallelism", DisableParallelization = true)]
public sealed class StepPreviewCollection { }

[Collection("STEP preview parallelism")]
public sealed class Step242ParallelPreviewTests
{
    [Fact]
    [Trait("Category", "SlowCorpus")]
    public void TraceRecoveryAndPreviewPreserveEveryFaceAndSharedEdge()
    {
        const string path = "testdata/step242/nist/CTC/nist_ctc_01_asme1_ap242-e1.stp";
        var original = KernelParallel.MaxDegree;
        try
        {
            DisplayTessellationResult Render(int threads)
            {
                KernelParallel.MaxDegree = threads;
                var body = Step242Importer.ImportBody(Step242Corpus.Text(path)).Value;
                Assert.True(body.Topology.Faces.Count() >= 64);
                return BrepDisplayTessellator.TessellateBoundedPartial(body,
                    executionTimeout: TimeSpan.FromSeconds(45));
            }

            var reference = Render(1);
            var parallel = Render(4);
            Assert.NotEmpty(reference.EdgePolylines);
            Assert.NotEmpty(reference.FacePatches);
            Assert.Equal(reference.FaceDiagnostics, parallel.FaceDiagnostics);
            Assert.Equal(reference.FacePatches.Count, parallel.FacePatches.Count);
            foreach (var (a, b) in reference.FacePatches.Zip(parallel.FacePatches))
            {
                Assert.Equal(a.FaceId, b.FaceId);
                Assert.Equal(a.Positions, b.Positions);
                Assert.Equal(a.Normals, b.Normals);
                Assert.Equal(a.TriangleIndices, b.TriangleIndices);
            }
            Assert.Equal(reference.EdgePolylines.Count, parallel.EdgePolylines.Count);
            foreach (var (a, b) in reference.EdgePolylines.Zip(parallel.EdgePolylines))
            {
                Assert.Equal(a.EdgeId, b.EdgeId);
                Assert.Equal(a.IsClosed, b.IsClosed);
                Assert.Equal(a.Points, b.Points);
            }
            var expired = BrepDisplayTessellator.TessellateBoundedPartial(
                Step242Corpus.Import(path).Value, executionTimeout: TimeSpan.Zero);
            Assert.Empty(expired.FacePatches);
            Assert.All(expired.FaceDiagnostics!, d => Assert.Equal("Viewer.Tessellation.Timeout", d.Code));
            Assert.True(expired.FaceDiagnostics!.Count >= 64);
        }
        finally { KernelParallel.MaxDegree = original; }
    }
}
