using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Brep.Tessellation;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

[Trait("Suite", "EdgeFinish")]
public sealed class StockRimEdgeFinishTests
{
    [Theory]
    [InlineData("1", "Fillet", SurfaceGeometryKind.Torus, 2)]
    [InlineData("2.5", "Fillet", SurfaceGeometryKind.Torus, 2)]
    [InlineData("4.9", "Fillet", SurfaceGeometryKind.Torus, 2)]
    [InlineData("5", "Fillet", SurfaceGeometryKind.Sphere, 1)]
    [InlineData("5", "Chamfer", SurfaceGeometryKind.Cone, 1)]
    public void CylinderTopRimPreservesTheAnalyticSurfaceAndDropsOnlyAnExactlyConsumedCap(
        string setback, string kind, SurfaceGeometryKind expected, int planes)
    {
        var field = kind == "Fillet" ? "radius" : "distance";
        var built = FirmamentBuildAndExport.CompileSource($$"""
            Model CylinderRim {
              units: mm
              Cylinder Body { radius: 5mm; height: 10mm }
              Modify Body {
                EdgeFinish<{{kind}}> Rim { face: +Z; target: Boundary; {{field}}: {{setback}}mm }
              }
            }
            """);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var reimport = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(reimport.IsSuccess, string.Join("\n", reimport.Diagnostics));
        var surfaces = reimport.Value.Geometry.Surfaces.Select(s => s.Value.Kind).ToArray();
        Assert.Single(surfaces, s => s == expected);
        Assert.Single(surfaces, s => s == SurfaceGeometryKind.Cylinder);
        Assert.Equal(planes, surfaces.Count(s => s == SurfaceGeometryKind.Plane));
        Assert.True(SurfaceMeshIrTessellator.TryBuild(reimport.Value,
            SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default), out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight && topology.IsOutwardOriented, topology.ToString());
    }

    [Theory]
    [InlineData("cube-all-edges", 26)]
    [InlineData("cube-all-edges-mitered", 18)]
    [InlineData("octahedron-all-edges", 26)]
    [InlineData("octahedron-all-edges-mitered", 20)]
    public void AllEdgeChamferMaterializesTheRequestedCornerPolicy(string name, int faces)
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Chamfer/BrepBench/{name}.firmament");
        var built = FirmamentBuildAndExport.CompileSource(File.ReadAllText(path));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var reimport = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(reimport.IsSuccess, string.Join("\n", reimport.Diagnostics));
        Assert.Equal(faces, reimport.Value.Topology.Faces.Count());
        Assert.All(reimport.Value.Geometry.Surfaces, s => Assert.Equal(SurfaceGeometryKind.Plane, s.Value.Kind));
    }
}
