using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Core.Tests.Step242;

public sealed class Step242CtcBoundaryTests
{
    [Fact]
    [Trait("Category", "SlowCorpus")]
    public void Ctc02IntegratesAcrossCollapsedSplineSidesAndRoundedAnalyticJoins()
    {
        var body = Step242Corpus.Body("testdata/step242/nist/CTC/nist_ctc_02_asme1_ap242-e2.stp");
        var faces = body.Topology.Faces.Select(face => face.Id).ToArray();
        Assert.Equal(635, faces.Length);
        Assert.True(BrepBoundaryVolume.TryEvaluate(body, faces, out var properties, out var reason), reason);
        Assert.InRange(properties.Volume, 47_106_800, 47_106_850);
        Assert.InRange(properties.Area, 2_480_623, 2_480_625);
    }

    [Theory]
    [Trait("Category", "SlowCorpus")]
    [InlineData("04_asme1_ap242-e1", .052, .050, 0, 17_519_780.190471098, 1_022_497.095912331, 1e-6)]
    [InlineData("05_asme1_ap242-e1", .022, .020, 4, 12_694_903.136909517, 861_242.3204615811, 4e-6)]
    public void ScopedReferenceImportMeasuresTolerantEdgesAndRetainsRationalSurfaces(
        string file, double tolerance, double expectedLift, int rationalCount,
        double volume, double area, double relative)
    {
        var path = $"testdata/step242/nist/CTC/nist_ctc_{file}.stp";
        var normal = Step242Corpus.Body(path);
        Assert.DoesNotContain(normal.Topology.Coedges, c => !normal.Bindings.TryGetPcurveBinding(c.Id, out _));
        // The default import measures the same gaps and says so; it does not need a looser request to see them.
        Assert.InRange(normal.PcurveRecoveryReport!.MaximumResidual, expectedLift, tolerance);
        Assert.Contains(normal.ImportQualification!.Tolerances, t => t.Code == "tolerant-edges");

        using var preserve = Step242Importer.PreserveRationalSurfaces();
        var result = Step242Importer.ImportBody(Step242Corpus.Text(path),
            new ImportPolicy(PcurveQualificationToleranceMillimetres: tolerance));
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var body = result.Value;
        Assert.Equal(rationalCount, body.Geometry.Surfaces.Count(s => s.Value.BSplineSurfaceWithKnots is { IsRational: true }));
        Assert.True(body.PcurveRecoveryReport!.IsSuccess, string.Join(" | ", body.PcurveRecoveryReport.Diagnostics.Select(d => d.Message)));
        Assert.InRange(body.PcurveRecoveryReport.MaximumResidual, expectedLift, tolerance);
        Assert.True(BrepBoundaryVolume.TryEvaluate(body, body.Topology.Faces.Select(face => face.Id), out var properties, out var reason), reason);
        Assert.InRange(properties.Volume, volume * (1 - relative), volume * (1 + relative));
        Assert.InRange(properties.Area, area * (1 - relative), area * (1 + relative));
    }
}
