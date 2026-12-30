using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Import")]
public sealed class ImportedPrismTests
{
    static (string Text, string Pin, IReadOnlyList<StepPrism> Sections) Fixture(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName,"Aetheris.slnx"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName,"fixtures","Canonical",file);
        var result = FirmamentBuildAndExport.CompileSource(File.ReadAllText(path),Path.GetDirectoryName(path));
        Assert.True(result.IsSuccess,string.Join(" | ", result.Diagnostics.Select(d=>d.Message)));
        var text = result.Value.StepText.Replace("\r\n","\n");
        var pin = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return (text,pin,Inspect(text));
    }

    static IReadOnlyList<StepPrism> Inspect(string text) =>
        FirmamentImportedFeatures.EditableSections(Step242Importer.ImportBody(text).Value);

    static Core.Results.KernelResult<FirmamentStepExportResult> Revise(string text, string pin, string edits, bool exclude = true) =>
        FirmamentBuildAndExport.CompileSource($$"""
            Model Revised {
              units: mm
              InlineStep part { path: "original.step" textSha256: "{{pin}}" geometryOnly: {{(exclude ? "true" : "false")}} }
              Modify part {
                {{edits}}
              }
            }
            ""","",new Dictionary<string,string> { ["original.step"] = text });

    [Theory]
    [InlineData("Learn/03-machined-block.firmament",1,false)]
    [InlineData("PMI/showcase-bearing-mount.firmament",2,true)]
    public void NeutralFileSupportsSuccessiveFeatureEdits(string file, int pockets, bool circular)
    {
        var (text,pin,sections) = Fixture(file);
        var boss = Assert.Single(sections, p=>p.Boss);
        Assert.Equal(1,boss.Bores);
        Assert.Equal(pockets+1,sections.Count);
        var pocket = sections.Where(p=>!p.Boss).MinBy(p=>p.Profile.X)!;
        Assert.Equal("RoundedRect",pocket.Profile.Kind);
        var dimensions = circular ? "diameter: 46mm" : "width: 16mm length: 18mm";
        var edits = $$"""
            ResizePocket Lower { on: part.Face("#{{pocket.Entity}}") depth: 7mm cornerRadius: 3mm }
            ResizeBoss Raise { on: part.Face("#{{boss.Entity}}") height: 16mm centerY: 2mm {{dimensions}} }
            ResizePocket Tighten { on: part.Face("#{{pocket.Entity}}") width: 15mm }
            """;
        var result = Revise(text,pin,edits);
        Assert.True(result.IsSuccess,string.Join(" | ",result.Diagnostics.Select(d=>d.Message)));
        var revised = Inspect(result.Value.StepText);
        Assert.Equal(sections.Count,revised.Count);
        var raised = revised.Single(p=>p.Boss);
        Assert.Equal(16, raised.Size, 7);
        Assert.Equal(2, raised.Profile.Y, 7);
        Assert.Equal(circular ? 46 : 16,raised.Profile.Width,7);
        Assert.Equal(1,raised.Bores);
        var lower = revised.Single(p=>!p.Boss && Math.Abs(p.Profile.X-pocket.Profile.X)<1e-6);
        Assert.Equal(7,lower.Size,7);
        Assert.Equal(3,lower.Profile.Radius,7);
        Assert.Equal(15,lower.Profile.Width,7);
        if (circular) Assert.False(Revise(text,pin,edits,false).IsSuccess);
    }

    [Fact]
    public void GuardFeatureAndStockClearance()
    {
        var (text,pin,sections) = Fixture("PMI/showcase-bearing-mount.firmament");
        foreach (var (boss,fields,reason) in new[] {
            (true,"diameter: 23mm clearance: 1mm","through bore"),
            (true,"diameter: 55mm","nearby"),
            (false,"depth: 13.5mm clearance: 1mm","Reduce depth"),
            (false,"centerX: -20mm","nearby"),
            (false,"centerY: 35mm","outside rim"),
            (false,"cornerRadius: 8mm","corner radius"),
            (false,"diameter: 10mm","diameter") })
        {
            var target = sections.Where(s=>s.Boss==boss).MinBy(s=>s.Profile.X)!;
            var edit = $$"""{{(boss ? "ResizeBoss" : "ResizePocket")}} TestEdit { on: part.Face("#{{target.Entity}}") {{fields}} }""";
            var result = Revise(text,pin,edit);
            Assert.False(result.IsSuccess,fields);
            Assert.Contains(reason,string.Join(" ",result.Diagnostics.Select(d=>d.Message)));
        }
    }
}
