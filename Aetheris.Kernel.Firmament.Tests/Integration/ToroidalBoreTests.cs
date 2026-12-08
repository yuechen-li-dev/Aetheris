using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

[Trait("Suite", "Profile")]
public sealed class ToroidalBoreTests
{
    [Theory]
    [InlineData("8", "4", 27, true)]
    [InlineData("8", "3", 27, true)]
    [InlineData("1.3542486889354093", "4", 27, true)]
    [InlineData("1.3542473346867203", "4", 28, false)]
    [InlineData("1.5", "1.5", 28, false)]
    [InlineData("8", "2.999997", 29, false)]
    [InlineData("8", "1e-4", 29, false)]
    public void DirectBoreTraceKeepsOnlyTheSurvivingFaces(string depth, string growth, int faceCount, bool hasPole)
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/Offset/BrepBench/blind-bored-block-grown.firmament");
        var source = File.ReadAllText(path) + $"""

            Model Probe = BlindBoredBlockGrown<length: 20mm, width: 20mm, height: 10mm, fillet: 0mm,
                                             diameter: 6mm, depth: {depth}mm, growth: {growth}mm>

            """;
        var compiled = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics));
        var imported = Step242Importer.ImportBody(compiled.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        var body = imported.Value;
        Assert.Single(body.Topology.Shells);
        Assert.Equal(faceCount, body.Topology.Faces.Count());
        Assert.Equal(hasPole, body.Bindings.VertexLoopParameterBindings.Any());

        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default);
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out var mesh, out var topology), topology.ToString());
        var output = Path.GetTempFileName();
        try
        {
            BinaryStlExporter.Export(output, mesh, out var stl);
            Assert.True(stl.IsWatertight && stl.IsOutwardOriented);
            Assert.Equal(0, stl.OrientationConflictEdgeCount);
        }
        finally
        {
            File.Delete(output);
        }
    }
}
