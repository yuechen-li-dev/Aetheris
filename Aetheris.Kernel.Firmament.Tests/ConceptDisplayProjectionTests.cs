using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Visualization;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class ConceptDisplayProjectionTests
{
    [Fact]
    public void ConstructionLayoutsShowOnTheirPlaneAndProfileOutlinesDoNot()
    {
        // A layout on XZ draws in the XZ plane; a Profile's own Rect2 is material, not construction.
        const string source = """
            Model Bracket {
              units: mm
              Concept Struct layout on XZ {
                Rect2 foot { center: [15mm, 1.5mm]; size: [30mm, 3mm] }
                Point2 heel { position: [3mm, 3mm] }
              }
              Profile section using layout {
                Loop Outer { foot.Bottom |> foot.Right |> foot.Top |> foot.Left |> Close }
              }
              Profile pad = Rect2 { center: [0mm, 0mm]; size: [10mm, 10mm] }
              Extrude bracket { profile: section; from: 0mm; to: 20mm }
            }
            """;
        var compiled = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Message)));
        var wires = ConceptDisplayProjection.Project(compiled.Value);
        var guides = wires.Where(w => w.Kind == "Guide").ToArray();
        Assert.Equal(["layout.foot.Bottom", "layout.foot.Left", "layout.foot.Right", "layout.foot.Top"], guides.Select(w => w.Id).Order(StringComparer.Ordinal));
        Assert.All(guides.SelectMany(w => w.Points.Chunk(3)), p => Assert.Equal(0d, p[1], 9));
        var corners = guides.SelectMany(w => w.Points.Chunk(3)).ToArray();
        Assert.Equal(30d, corners.Max(p => p[0]) - corners.Min(p => p[0]), 9);
        Assert.Equal(3d, corners.Max(p => p[2]) - corners.Min(p => p[2]), 9);
        Assert.Equal(2, wires.Count(w => w.Kind == "Point" && w.Owner == "layout.heel"));
        Assert.DoesNotContain(wires, w => w.Id.Contains("pad", StringComparison.Ordinal));
    }

    [Fact]
    public void RealPartRetainsExactConceptGuidesWithoutAddingMaterial()
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/Visualization/concept-structs.firmament");
        var source = File.ReadAllText(path);
        var compiled = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Message)));
        var before = compiled.Value.StepText;
        var wires = ConceptDisplayProjection.Project(compiled.Value);
        var bounds = wires.Where(w => w.Kind == "Box3").ToArray();
        Assert.Equal(12, bounds.Length);
        var corners = bounds.SelectMany(w => w.Points.Chunk(3)).DistinctBy(p => (p[0], p[1], p[2])).ToArray();
        Assert.Equal(8, corners.Length);
        Assert.Equal(80, corners.Max(p => p[0]) - corners.Min(p => p[0]));
        Assert.Equal(50, corners.Max(p => p[1]) - corners.Min(p => p[1]));
        Assert.Equal(25, corners.Max(p => p[2]) - corners.Min(p => p[2]));
        Assert.Contains(wires, w => w.Kind == "Plane");
        Assert.Contains(wires, w => w.Kind == "Axis");
        Assert.Contains(wires, w => w.Kind == "Point");
        Assert.All(wires, w => { Assert.NotEmpty(w.Provenance); Assert.All(w.Points, n => Assert.True(double.IsFinite(n))); });
        Assert.Equal(before, compiled.Value.StepText);
        Assert.Equal(before, FirmamentBuildAndExport.CompileSource(source).Value.StepText);
    }

    [Fact]
    public void AssemblyPacketsRetainPrivateConceptsAndOccurrenceFrames()
    {
        var fixture = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Assembly/annular-pair.firmament");
        var source = File.ReadAllText(fixture).Replace("Template < R: Length > Struct Sleeve {", """
            Template < R: Length > Struct Sleeve {
                Concept Struct Design { Bounds: Box3 { size: [40mm, 40mm, 20mm] } }
            """, StringComparison.Ordinal);
        var compilation = new AssemblyM1Pipeline().Compile(source, fixture);
        Assert.True(compilation.IsSuccess, string.Join("\n", compilation.Diagnostics.Select(d => d.Message)));
        var mesh = AssemblyDisplayMeshExporter.Export(compilation);
        var retained = Assert.Single(compilation.Geometry!.DefinitionConcepts).Value;
        Assert.NotEmpty(retained);
        Assert.Equal(12, Assert.Single(mesh.Definitions).Concepts.Count(w => w.Kind == "Box3"));
        Assert.Equal(60, mesh.Occurrences.Single(o => o.Path == "AnnularPair.Second").Transform[12]);
        Assert.Equal(2, mesh.Occurrences.Count(o => o.DefinitionId == mesh.Definitions[0].Id));
        Assert.Equal(2, compilation.Geometry!.Artifact.Instances.Count);
    }
}
