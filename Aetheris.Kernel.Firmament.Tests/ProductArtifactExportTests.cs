using System.Numerics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Export;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Import")]
public sealed class ProductArtifactExportTests
{
    [Fact]
    public void ASplineSurfaceTheChartedMeshDoesNotCover_StillExportsAClosedStlAndObj()
    {
        // Face 20's spline trim is outside SurfaceMeshIR's charts; the welded display mesh is a closed outward shell.
        var fixture = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Surfacing/g2-planar-plateau.firmament");
        var compiled = FirmamentBuildAndExport.CompileSource(File.ReadAllText(fixture), Path.GetDirectoryName(fixture));
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));
        var display = new AssemblyDisplayMeshDocument("aetheris/display-mesh/1", "Plateau", "mm",
            [new("definition", "plateau", [0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 0, 1, 0, 0, 1, 0, 0, 1], [0, 1, 2])],
            [new("occurrence", "Plateau", null, "definition", [1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1])]);
        var scratch = Path.Combine(Path.GetDirectoryName(fixture)!, "../../../artifacts/local/tests/product-export-spline");
        var files = ProductArtifactExporter.Export(new("Plateau", compiled.Value.StepText, display), ["stl", "obj"], scratch);
        var stl = files.Single(f => f.FileName.EndsWith(".stl", StringComparison.Ordinal)).Bytes;
        var triangles = BitConverter.ToUInt32(stl, 80);
        Assert.True(triangles > 100);
        Assert.Equal(84L + triangles * 50L, stl.Length);
        // Every edge of the float32 triangles is used once each way: a closed oriented shell.
        var edges = new Dictionary<(Vector3, Vector3), int>();
        for (var t = 0; t < triangles; t++)
        {
            Vector3 P(int corner) { var o = 84 + t * 50 + 12 + corner * 12; return new(BitConverter.ToSingle(stl, o), BitConverter.ToSingle(stl, o + 4), BitConverter.ToSingle(stl, o + 8)); }
            var (a, b, c) = (P(0), P(1), P(2));
            foreach (var edge in new[] { (a, b), (b, c), (c, a) }) edges[edge] = edges.GetValueOrDefault(edge) + 1;
        }
        Assert.All(edges, e => { Assert.Equal(1, e.Value); Assert.True(edges.ContainsKey((e.Key.Item2, e.Key.Item1))); });
        var obj = Encoding.UTF8.GetString(files.Single(f => f.FileName.EndsWith(".obj", StringComparison.Ordinal)).Bytes);
        Assert.Contains("\nf ", obj);
    }

    [Theory]
    [Trait("Category", "Slow")]
    // A thin twisted seam strip of a ruled spline loft.
    [InlineData("fixtures/Canonical/SectionChain/hollow-loft-twist.firmament")]
    // Lettering holes on one baseline, a torus band across its tube's seam, and a torus seam beside a planar edge.
    [InlineData("fixtures/Canonical/PMI/nist-ftc11-passthrough.firmament")]
    // A maker mark whose glyph outlines run clockwise.
    [InlineData("fixtures/Thread/hexbolt-showcase.firmament")]
    public void TheDisplayMeshOfAPartWeldsIntoAClosedOutwardShell(string path)
    {
        var fixture = FirmamentCorpusHarness.ResolveFixtureFullPath(path);
        var compiled = FirmamentBuildAndExport.CompileSource(File.ReadAllText(fixture), Path.GetDirectoryName(fixture));
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));
        var body = Step242Importer.ImportBody(compiled.Value.StepText);
        Assert.True(body.IsSuccess);
        Assert.True(DisplayClosedMesh.TryBuild(body.Value, out var mesh, out var failure), failure);
        Assert.True(mesh.TriangleIndices.Count > 300);
    }

    [Fact]
    public void AMaterialNoteFillsTheDrawingTitleBlock()
    {
        // `Note Material { text: … }` names no face: it is the sheet's material, not a leader to the model's centre.
        var fixture = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/PMI/extruded-bracket-faces.firmament");
        var compiled = FirmamentBuildAndExport.CompileSource(File.ReadAllText(fixture));
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));
        var display = new AssemblyDisplayMeshDocument("aetheris/display-mesh/1", "Bracket", "mm",
            [new("definition", "bracket", [0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 0, 1, 0, 0, 1, 0, 0, 1], [0, 1, 2])],
            [new("occurrence", "Bracket", null, "definition", [1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1])]);
        var scratch = Path.Combine(Path.GetDirectoryName(fixture)!, "../../../artifacts/local/tests/product-export-material");
        var files = ProductArtifactExporter.Export(new("Bracket", compiled.Value.StepText, display,
            ExpectedPmi: Drawing.FirmamentDrawingCompiler.AuthoredPmiNames(compiled.Value)), ["svg"], scratch);
        Assert.Contains("6061-T6 ALUMINUM", Encoding.UTF8.GetString(Assert.Single(files).Bytes));
    }

    [Fact]
    public void APartTheCompletePlannerDoesNotCover_DownloadsSheetsDimensionedFromItsModel()
    {
        // Lesson 3's pocket and boss are outside the complete plate family: its drawings are dimensioned
        // from the model and say what is still open, instead of failing the export.
        var fixture = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Learn/03-machined-block.firmament");
        var compiled = FirmamentBuildAndExport.CompileSource(File.ReadAllText(fixture));
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));
        var display = new AssemblyDisplayMeshDocument("aetheris/display-mesh/1", "Block", "mm",
            [new("definition", "block", [0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 0, 1, 0, 0, 1, 0, 0, 1], [0, 1, 2])],
            [new("occurrence", "Block", null, "definition", [1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1])]);
        var scratch = Path.Combine(Path.GetDirectoryName(fixture)!, "../../../artifacts/local/tests/product-export-reference");
        var files = ProductArtifactExporter.Export(new("Block", compiled.Value.StepText, display), ["pdf", "svg", "pptx", "dxf"], scratch);
        var coverage = ProductArtifactExporter.Package(files).DrawingCoverage!;
        Assert.Equal("ModelDimensions", coverage.Family);
        Assert.False(coverage.NominalGeometryComplete);
        Assert.NotEmpty(coverage.MissingRequirements);
        Assert.All(files, file => Assert.Equal(coverage, file.DrawingCoverage));
        Assert.Equal(4, files.Count);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(files.Single(f => f.FileName.EndsWith(".pdf", StringComparison.Ordinal)).Bytes, 0, 5));
        var svg = Encoding.UTF8.GetString(files.Single(f => f.FileName.EndsWith(".svg", StringComparison.Ordinal)).Bytes);
        Assert.Contains("TOLERANCE OR MATERIAL OPEN", svg);
        Assert.Contains("NO GENERAL TOLERANCE IS STATED", svg);
    }

    [Fact]
    public void ExistingExportersProduceReadablePartArtifactsAndPreserveExactStep()
    {
        var fixture = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/DrawingGeneration/inspection-plate.firmament");
        var compiled = FirmamentBuildAndExport.CompileSource(File.ReadAllText(fixture));
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));
        var step = compiled.Value.StepText;
        var body = Step242Importer.ImportBody(step).Value;
        var tessellation = BrepDisplayTessellator.Tessellate(body).Value;
        var positions = new List<double>(); var normals = new List<double>(); var indices = new List<int>();
        foreach (var face in tessellation.FacePatches)
        {
            var offset = positions.Count / 3;
            positions.AddRange(face.Positions.SelectMany(p => new[] { p.X, p.Y, p.Z }));
            normals.AddRange(face.Normals.SelectMany(p => new[] { p.X, p.Y, p.Z }));
            indices.AddRange(face.TriangleIndices.Select(i => i + offset));
        }
        var display = new AssemblyDisplayMeshDocument("aetheris/display-mesh/1", "Plate", "mm",
            [new("definition", "plate", positions.ToArray(), normals.ToArray(), indices.ToArray())],
            [new("occurrence", "Plate", null, "definition", [1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1])]);
        var scratch = Path.Combine(Path.GetDirectoryName(fixture)!, "../../../artifacts/local/tests/product-export");
        var expectedPmi = Drawing.FirmamentDrawingCompiler.AuthoredPmiNames(compiled.Value);
        Assert.Equal(11, expectedPmi.Count);
        var files = ProductArtifactExporter.Export(new("Plate", step, display, ExpectedPmi: expectedPmi),
            ["step", "glb", "usda", "stl", "obj", "pdf", "svg", "pptx"], scratch);
        Assert.Equal(8, files.Count);
        byte[] Bytes(string extension) => files.Single(f => f.FileName.EndsWith("." + extension, StringComparison.Ordinal)).Bytes;
        Assert.Equal(step, Encoding.UTF8.GetString(Bytes("step")));
        Assert.True(Step242Importer.ImportBody(Encoding.UTF8.GetString(Bytes("step"))).IsSuccess);
        var glb = Bytes("glb"); Assert.Equal("glTF", Encoding.ASCII.GetString(glb, 0, 4));
        using var json = JsonDocument.Parse(glb.AsMemory(20, BitConverter.ToInt32(glb, 12)));
        Assert.Single(json.RootElement.GetProperty("meshes").EnumerateArray().Where(mesh => mesh.GetProperty("extras").TryGetProperty("definitionIdentity", out _)));
        Assert.Equal(expectedPmi.Count, json.RootElement.GetProperty("asset").GetProperty("extras").GetProperty("pmi").GetArrayLength());
        Assert.All(json.RootElement.GetProperty("meshes").EnumerateArray(), mesh => Assert.True(mesh.GetProperty("primitives")[0].GetProperty("attributes").TryGetProperty("POSITION", out _)));
        Assert.Contains("metersPerUnit = 0.001", Encoding.UTF8.GetString(Bytes("usda")));
        Assert.Contains("f ", Encoding.UTF8.GetString(Bytes("obj")));
        var stl = Bytes("stl"); Assert.Equal(84L + BitConverter.ToUInt32(stl, 80) * 50L, stl.Length);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(Bytes("pdf"), 0, 5));
        Assert.Contains("<svg", Encoding.UTF8.GetString(Bytes("svg")));
        using var pptx = new ZipArchive(new MemoryStream(Bytes("pptx")));
        Assert.Contains(pptx.Entries, e => e.FullName == "ppt/slides/slide1.xml");
        var package = ProductArtifactExporter.Package(files);
        Assert.Equal("Plate-exports.zip", package.FileName);
        using var zip = new ZipArchive(new MemoryStream(package.Bytes));
        Assert.Equal(8, zip.Entries.Count);
        foreach (var file in files)
        {
            using var stream = zip.GetEntry(file.FileName)!.Open(); using var copy = new MemoryStream(); stream.CopyTo(copy);
            Assert.Equal(file.Bytes, copy.ToArray());
        }
        Assert.Equal(step, compiled.Value.StepText);
        Assert.Empty(Directory.GetDirectories(scratch));
        var rejected = Assert.Throws<InvalidOperationException>(() => ProductArtifactExporter.Export(
            new("Plate", step, display, ExpectedPmi: ["MissingAuthoredRequirement"]), ["pdf"], scratch));
        Assert.StartsWith("drawing-pmi-not-exported:", rejected.Message);
        Assert.Empty(Directory.GetDirectories(scratch));
    }

    [Fact]
    public void AssemblyAvailabilityIsExplicitAndUnknownOrUnavailableFormatsNeverSucceed()
    {
        var fixture = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Assembly/annular-pair.firmament");
        var compilation = new AssemblyM1Pipeline().Compile(File.ReadAllText(fixture), fixture);
        Assert.True(compilation.IsSuccess);
        var display = AssemblyDisplayMeshExporter.Export(compilation);
        var source = new ProductExportSource("Pair", null, display, compilation.Ir);
        var scratch = Path.Combine(Path.GetDirectoryName(fixture)!, "../../../artifacts/local/tests/product-export");
        Assert.Contains(ProductArtifactExporter.Options(true, false), o => o.Format == "pdf" && !o.Available && o.Reason is not null);
        Assert.Throws<InvalidOperationException>(() => ProductArtifactExporter.Export(source, ["banana"], scratch));
        Assert.Throws<InvalidOperationException>(() => ProductArtifactExporter.Export(source, ["stl"], scratch));
        var files = ProductArtifactExporter.Export(source, ["glb", "usda"], scratch);
        using var glb = JsonDocument.Parse(files[0].Bytes.AsMemory(20, BitConverter.ToInt32(files[0].Bytes, 12)));
        Assert.Equal(display.Occurrences.Count + 1, glb.RootElement.GetProperty("nodes").GetArrayLength()); // unit/up-axis conversion root
        Assert.Equal(60, display.Occurrences.Single(o => o.Path == "AnnularPair.Second").Transform[12]);
        Assert.Equal("#usda 1.0", Encoding.UTF8.GetString(files[1].Bytes).Split('\n')[0]);
    }
}
