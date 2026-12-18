using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class OffsetConstructionTests
{
    [Theory]
    [InlineData("parallel-box", "ParallelBox<length: 10mm, width: 8mm, height: 6mm, shift: 1mm>", 935.587014)]
    [InlineData("parallel-box", "ParallelBox<length: 10mm, width: 8mm, height: 6mm, shift: -1mm>", 192)]
    [InlineData("parallel-cavity", "ParallelCavity<shift: 1mm>", 10392.236269, 2)]
    [InlineData("parallel-cavity", "ParallelCavity<shift: -1mm>", 4998.798784, 2)]
    [InlineData("oblate-spheroid-grown", "", 833.201216)]
    [InlineData("grown-cut-cylinder", "GrownCutCylinder<growth: 1mm, tilt: 30deg>", 598.540836)]
    [InlineData("parallel-oval", "ParallelOval<shift: 1mm>", 896.459099)]
    [InlineData("parallel-oval", "ParallelOval<shift: -1mm>", 197.907869)]
    // Integrate the retained quadrant of the inward parallel from speed = 2.5 * 5 / 3
    // to the minor axis and multiply the resulting section area by the remaining height.
    [InlineData("parallel-oval", "ParallelOval<shift: -2.5mm>", 15.313384732)]
    [InlineData("parallel-oval", "ParallelOval<shift: -2.5mm, a: 3mm, b: 5mm>", 15.313384732)]
    [InlineData("l-block-grown", "", 2197.274324)]
    [InlineData("l-block-shrunk", "", 505.287611)]
    [InlineData("napkin-ring-grown", "", 737.077697)]
    [InlineData("grown-plate", "GrownPlate<growth: 1mm>", 2781.024740)]
    [InlineData("grown-plate", "GrownPlate<growth: 3mm>", 6300.904006, 1, 2)]
    [InlineData("grown-plate", "GrownPlate<growth: 4mm>", 8548.447247, 1, 2)]
    public void ParallelBoundarySurvivesStepAndTessellation(string name, string instance, double volume,
        int shells = 1, int? poles = null)
    {
        var compiled = FirmamentBuildAndExport.CompileForMeasurement(Source(name, instance));
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics));
        var imported = Step242Importer.ImportBody(compiled.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var body = imported.Value;
        Assert.Equal(shells, body.Topology.Shells.Count());
        if (poles.HasValue) Assert.Equal(poles.Value, body.Bindings.VertexLoopParameterBindings.Count());
        CheckMesh(body, shells, volume);
    }

    [Theory]
    [InlineData("l-block-rounded-inside-grown-past-its-round", 2, 4, 5, 9324.09951094)]
    [InlineData("pocketed-block-grown-past-its-corners", 4, 2, 3, 25008.10865874)]
    [InlineData("windowed-plate-grown-past-its-corners", 8, 2, 3, 14575.52726806)]
    public void SpindleTrimsMeetTheTwoCylindersAtOnePole(string name, int count, double sourceRound, double growth, double volume)
    {
        var compiled = FirmamentBuildAndExport.CompileForMeasurement(Source(name, ""));
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics));
        var imported = Step242Importer.ImportBody(compiled.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        var sectors = body.Topology.Faces.Where(f => body.GetFaceSurface(f.Id).Torus.HasValue).ToArray();
        Assert.Equal(count, sectors.Length);
        foreach (var sector in sectors)
        {
            var torus = body.GetFaceSurface(sector.Id).Torus!.Value;
            Assert.Equal(sourceRound, torus.MajorRadius, 9);
            Assert.Equal(growth, torus.MinorRadius, 9);
            var loop = body.Topology.GetLoop(Assert.Single(sector.LoopIds));
            Assert.Equal(3, loop.CoedgeIds.Count);
            var edges = loop.CoedgeIds.Select(id => body.Topology.GetEdge(body.Topology.GetCoedge(id).EdgeId)).ToArray();
            var pole = torus.Center + torus.Axis.ToVector() * Math.Sqrt(growth * growth - sourceRound * sourceRound);
            var vertex = Assert.Single(edges.SelectMany(e => new[] { e.StartVertexId, e.EndVertexId }).Distinct(),
                id => body.TryGetVertexPoint(id, out var p) && (p - pole).Length < 1e-8);
            var incident = body.Topology.Edges.Where(e => e.StartVertexId == vertex || e.EndVertexId == vertex).ToArray();
            Assert.Equal(3, incident.Length);
            Assert.Single(incident, e => body.TryGetEdgeCurveGeometry(e.Id, out var curve) && curve?.Ellipse3 is not null);
        }
        CheckMesh(body, 1, volume);
    }

    [Theory]
    [InlineData("Spindle(0mm)")]
    [InlineData("Spindle(5mm)")]
    [InlineData("Spindle(6mm)")]
    [InlineData("Pinched")]
    public void SpindleNeedsAnExplicitSourceRoundSmallerThanGrowth(string policy)
    {
        var source = Source("l-block-rounded-inside-grown-past-its-round", "").Replace("Spindle(sourceRound)", policy);
        var compiled = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.False(compiled.IsSuccess);
        Assert.Contains(compiled.Diagnostics, d => d.Message.Contains("spindle-invalid", StringComparison.Ordinal));
    }

    private static void CheckMesh(BrepBody body, int shells, double volume)
    {
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with
            { ChordTolerance = 0.002, AngularToleranceRadians = Math.PI / 90, MaximumSegments = 1024 });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.True(report.IsWatertight && report.IsOutwardOriented, report.ToString());
        Assert.Equal(shells == 1, report.IsConnected);
        Assert.InRange(report.SignedVolume, volume * 0.997, volume * 1.003);
    }

    [Theory]
    [InlineData("parallel-oval", "ParallelOval<shift: 0mm>", "offset-distance")]
    [InlineData("parallel-oval", "ParallelOval<shift: -1.8mm>", "offset-cusp")]
    [InlineData("parallel-cavity", "ParallelCavity<shift: -2mm>", "offset-breakout")]
    [InlineData("parallel-cavity", "ParallelCavity<shift: 1.5mm>", "offset-singular")]
    [InlineData("grown-cut-cylinder", "GrownCutCylinder<growth: 1mm, tilt: 80deg>", "offset-cap")]
    public void RejectsSingularOrEscapingSupports(string name, string instance, string reason)
    {
        var compiled = FirmamentBuildAndExport.CompileForMeasurement(Source(name, instance));
        Assert.False(compiled.IsSuccess);
        Assert.Contains(compiled.Diagnostics, d => d.Message.Contains(reason, StringComparison.Ordinal));
    }

    private static string Source(string name, string instance) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Offset/BrepBench/{name}.firmament"))
        + (instance.Length == 0 ? "" : $"\nModel Probe = {instance}\n");
}
