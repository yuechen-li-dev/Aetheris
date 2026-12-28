using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class OpenCascadeSweepTests
{
    private static readonly string Source = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Regression/Assertions/supplier-sweep.firmasm"));

    private static FirmamentProjectSnapshot Project(string source, double radius) => new("indexer.firmasm",
        [new("indexer.firmasm", source), new("pin.step", Step242Exporter.ExportBody(BrepPrimitives.CreateCylinder(radius, 12).Value).Value)]);

    // Independent distance between two parallel Z cylinders. The integration replay verifies the actual OCCT volume.
    private sealed class Cylinders : ISolidPairQuery
    {
        public int Calls { get; private set; }
        public SolidPairMeasurement Measure(BrepBody first, BrepBody second)
        {
            ++Calls;
            var a = FirmamentMeasurements.BoundaryExtrema(first, false)!;
            var b = FirmamentMeasurements.BoundaryExtrema(second, false)!;
            double Offset(int i) => (a.MinimumMm[i] + a.MaximumMm[i] - b.MinimumMm[i] - b.MaximumMm[i]) / 2;
            var radii = (a.MaximumMm[0] - a.MinimumMm[0] + b.MaximumMm[0] - b.MinimumMm[0]) / 2;
            var radial = Math.Sqrt(Offset(0) * Offset(0) + Offset(1) * Offset(1)) - radii;
            var axial = Math.Max(a.MinimumMm[2] - b.MaximumMm[2], b.MinimumMm[2] - a.MaximumMm[2]);
            var gap = Math.Sqrt(Math.Pow(Math.Max(0, radial), 2) + Math.Pow(Math.Max(0, axial), 2));
            return new(gap, radial < 0 && axial < 0 ? 1 : 0, new(0, 0, 0), new(0, 0, 0), "test", "test", "a", "b");
        }
        public void Dispose() { }
    }

    [Fact]
    public void RevisedPinFailsOnlyInsideTurnAndClearanceAndInterferenceStayDistinct()
    {
        using var session = new FirmamentCompilationSession();
        var host = new Cylinders();
        using var provider = AssemblyOpenCascade.Use(() => host);
        var original = session.CompileProject(Project(Source, 2.9));
        Assert.True(original.IsSuccess, string.Join(" | ", original.Diagnostics.Select(d => d.Message)));
        var gap = original.Ir!.OpenCascadeAssertions[0];
        Assert.InRange(gap.Sweep!.ClearanceLowerBoundMm!.Value, .05, .10000001);
        Assert.InRange(gap.Measurement!.DistanceMm, .09999999, .101);
        Assert.Equal(gap.Sweep.Samples, host.Calls);
        var tight = session.CompileProject(Project(Source, 2.98));
        Assert.False(tight.IsSuccess);
        Assert.Equal(["Failed", "Passed"], tight.Ir!.OpenCascadeAssertions.Select(c => c.Status));
        var hit = session.CompileProject(Project(Source, 3.01));
        Assert.False(hit.IsSuccess);
        Assert.All(hit.Ir!.OpenCascadeAssertions, c =>
        {
            Assert.Equal("Failed", c.Status);
            Assert.InRange(c.Sweep!.WitnessSeconds!.Value, .144, .151);
            Assert.True(c.Measurement!.CommonVolumeMm3 > 0);
            Assert.Null(c.Sweep.ClearanceLowerBoundMm);
        });
        var rest = session.CompileProject(Project(Source.Replace("during: Turn", ""), 3.01));
        Assert.True(rest.IsSuccess);
        foreach (double t in new[] { 0, .5, 1 })
            Assert.True(AssemblyM1Pipeline.At(rest, "Turn", t, out _).IsSuccess);
    }

    [Fact]
    public void FastCosineSliderHitsBetweenKeyframes()
    {
        var slider = Source.Replace("Revolute", "Prismatic").Replace("Spin.angle", "Spin.translation")
            .Replace("14.4mm,19.2mm,-6mm", "20mm,0mm,20mm").Replace("Linear", "Cosine")
            .Replace("360deg", "100mm").Replace("0deg", "0mm");
        using var provider = AssemblyOpenCascade.Use(() => new Cylinders());
        var result = new AssemblyM1Pipeline().CompileProject(Project(slider, 2.9));
        Assert.Contains(result.Diagnostics, d => d.Code == "assembly-occt-interference");
        // CreateCylinder is centered. At t=.25 the slider center is at Z=14.645, inside the stop's [14,26].
        Assert.All(result.Ir!.OpenCascadeAssertions, r => Assert.Equal(.25, r.Sweep!.WitnessSeconds));
    }

    [Theory]
    [InlineData("Once", "Loop")]
    [InlineData("360deg", "720deg")]
    public void FullTurnsCannotBePrunedFromEqualEndpointTransforms(string from, string to)
    {
        using var provider = AssemblyOpenCascade.Use(() => new Cylinders());
        var result = new AssemblyM1Pipeline().CompileProject(Project(Source.Replace(from, to), 3.01));
        Assert.Contains(result.Diagnostics, d => d.Code == "assembly-occt-interference");
        Assert.All(result.Ir!.OpenCascadeAssertions, r => Assert.Equal("Failed", r.Status));
    }

    [Theory]
    [InlineData("during: Turn", "during: Absent")]
    [InlineData("Linear", "Hold")]
    [InlineData("360deg", "360000deg")]
    public void UnknownDiscontinuousOrUnderresolvedSweepCannotPass(string before, string after)
    {
        using var provider = AssemblyOpenCascade.Use(() => new Cylinders());
        var result = new AssemblyM1Pipeline().CompileProject(Project(Source.Replace(before, after), 2.9));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == "assembly-occt-sweep-unresolved");
        Assert.All(result.Ir!.OpenCascadeAssertions, r => Assert.Equal("Unresolved", r.Status));
    }
}
