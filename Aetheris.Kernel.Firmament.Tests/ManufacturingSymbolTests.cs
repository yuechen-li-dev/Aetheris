using System.IO.Compression;
using System.Xml.Linq;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Compare;
using Aetheris.Kernel.Firmament.Drawing;
using Aetheris.Kernel.Firmament.Export;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Surface finish and weld requirements from source to STEP and back, and the exchange formats a shop receives.</summary>
[Trait("Suite", "Pmi")]
public sealed class ManufacturingSymbolTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory!.FullName;
    }
    private static readonly string Fixture = Path.Combine(Root(), "fixtures/Regression/ManufacturingSymbols/welded-bracket.firmament");

    private static string Step(Func<string, string>? change = null)
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("symbols").FullName, "part.firmament");
        try
        {
            File.WriteAllText(file, (change ?? (s => s))(File.ReadAllText(Fixture)));
            var built = FirmamentBuildAndExport.Run(file);
            if (!built.IsSuccess) throw new InvalidOperationException(string.Join("\n", built.Diagnostics.Select(d => d.Message)));
            return built.Value.Export.StepText;
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Fact]
    public void TheyReachTheirFacesInStepAndAreReadBackAsWhatTheyAre()
    {
        var step = Step(); Assert.True(step.All(char.IsAscii), "ISO 10303-21 text is ASCII.");
        var found = Step242SemanticPmiInspector.Inspect(step).Items.Where(i => i.Role is not null).ToDictionary(i => i.Name);
        Assert.Equal(("finish", "Ra 0.4 µm, MATERIAL REMOVAL REQUIRED", 1), (found["BoreFinish"].Role, found["BoreFinish"].Text, found["BoreFinish"].GeometricFaceEntityIds.Count));
        Assert.Equal("Ra 3.175 µm, LAY PARALLEL", found["BaseFinish"].Text);
        Assert.Equal(("weld", "FILLET WELD 5 mm × 40 mm LONG, GMAW", 2), (found["WebSeam"].Role, found["WebSeam"].Text, found["WebSeam"].GeometricFaceEntityIds.Count));
    }

    [Theory]
    [InlineData("roughness: 0.4um", "roughness: 4", "micrometres or microinches")]
    [InlineData("process: MaterialRemoval", "process: Polished", "MaterialRemoval")]
    [InlineData("lay: Parallel", "lay: Wavy", "lay is one of")]
    [InlineData("size: 5mm; ", "", "needs its leg size")]
    [InlineData("length: 40mm", "pitch: 80mm", "Add length")]
    [InlineData("length: 40mm", "length: 40mm; pitch: 30mm", "must exceed length")]
    [InlineData("length: 40mm", "length: 40mm; allAround: true", "takes no length")]
    [InlineData("length: 40mm", "depth: 40mm", "WebSeam.depth")]
    [InlineData("target: bore; roughness", "target: missing; roughness", "BoreFinish")]
    [InlineData("rib.Outer.Top", "rib.Outer.Nowhere", "WebSeam")]
    public void AWrongRecordIsRefusedByName(string was, string becomes, string reason) =>
        Assert.Contains(reason, Assert.Throws<InvalidOperationException>(() => Step(s => { Assert.Contains(was, s); return s.Replace(was, becomes); })).Message);

    private static RevisionSide Side(string name, string step) => new(name, Step242Importer.ImportBody(step).Value, Step242SemanticPmiInspector.Inspect(step).Items);

    [Fact]
    public void AChangedFinishIsAChangeBetweenRevisions()
    {
        var report = PartRevisionCompare.Compare(Side("A", Step()), Side("B", Step(s => s.Replace("0.4um", "0.8um"))));
        var change = Assert.Single(report.Changes); Assert.Contains("0.4", change.Before); Assert.Contains("0.8", change.After);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void TheShopGetsDxfSheetsAndAUnitBearingMesh()
    {
        var step = Step(); var source = new ProductExportSource("bracket", step, StepPmiPresentation.Display(step, "bracket"));
        var files = ProductArtifactExporter.Export(source, ["dxf", "3mf"], Path.Combine(Root(), "artifacts/local/tests"));
        var dxf = System.Text.Encoding.ASCII.GetString(files[0].Bytes).ReplaceLineEndings("\n");
        // Pairs of group code and value, in balanced sections, on declared layers.
        var lines = dxf.TrimEnd('\n').Split('\n'); Assert.Equal(0, lines.Length % 2);
        var pairs = lines.Chunk(2).Select(p => (Code: int.Parse(p[0]), Value: p[1])).ToArray();
        Assert.Equal((0, "EOF"), pairs[^1]); Assert.Equal(pairs.Count(p => p == (0, "SECTION")), pairs.Count(p => p == (0, "ENDSEC")));
        var layers = pairs.Zip(pairs.Skip(1)).Where(p => p.First == (0, "LAYER")).Select(p => p.Second.Value).ToHashSet();
        Assert.All(pairs.Where(p => p.Code == 8), p => Assert.Contains(p.Value, layers));
        foreach (var words in new[] { "Ra 0.4 \\U+00B5m, MATERIAL REMOVAL REQUIRED", "FILLET WELD 5 mm \\U+00D7 40 mm LONG, GMAW" }) Assert.Contains((1, words), pairs);

        using var zip = new ZipArchive(new MemoryStream(files[1].Bytes)); using var stream = zip.GetEntry("3D/3dmodel.model")!.Open();
        var model = XDocument.Load(stream).Root!; XNamespace core = model.Name.Namespace;
        Assert.Equal("millimeter", model.Attribute("unit")!.Value);
        var heights = model.Descendants(core + "vertex").Select(v => double.Parse(v.Attribute("z")!.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal((0d, 40d), (heights.Min(), heights.Max()));
    }
}
