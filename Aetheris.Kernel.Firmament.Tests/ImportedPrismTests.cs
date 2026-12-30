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
        return Neutral(result);
    }

    static (string Text, string Pin, IReadOnlyList<StepPrism> Sections) Neutral(
        Core.Results.KernelResult<FirmamentStepExportResult> result)
    {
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

    [Theory]
    [InlineData("Learn/03-machined-block.firmament",6,12)]
    [InlineData("PMI/showcase-bearing-mount.firmament",22,14)]
    public void RemoveUsesCurrentProfileAndRequiresExplicitBoreDisposition(string file, double diameter, double thickness)
    {
        var (text,pin,sections) = Fixture(file);
        var boss = Assert.Single(sections, p=>p.Boss);
        var pocket = sections.Where(p=>!p.Boss).MinBy(p=>p.Profile.X)!;
        var restore = $$"""RemovePocket Restore { on: part.Face("#{{pocket.Entity}}") }""";
        var select = $$"""part.Face("#{{boss.Entity}}")""";
        string Flatten(string options) => $$"""RemoveBoss Flatten { on: {{select}} {{options}} }""";
        var missing = Revise(text,pin,Flatten(""));
        Assert.False(missing.IsSuccess);
        Assert.Contains("bores: Keep",string.Join(" ",missing.Diagnostics.Select(d=>d.Message)));
        Assert.False(Revise(text,pin,Flatten("bores: Maybe")).IsSuccess);
        Assert.False(Revise(text,pin,Flatten("bores: Fill height: 3mm")).IsSuccess);
        Assert.False(Revise(text,pin,restore + "\n" + restore.Replace("Restore","Again")).IsSuccess);
        Assert.False(Revise(text,pin,restore.Replace("RemovePocket","RemoveBoss")).IsSuccess);
        if (diameter == 22) Assert.False(Revise(text,pin,Flatten("bores: Keep"),false).IsSuccess);

        foreach (var choice in new[] { "Keep", "Fill" })
        {
            var edits = $$"""
                {{restore}}
                ResizeBoss Move { on: {{select}} height: 11mm centerY: 2mm }
                {{Flatten("bores: " + choice)}}
                """;
            var result = Revise(text,pin,edits);
            Assert.True(result.IsSuccess,string.Join(" | ",result.Diagnostics.Select(d=>d.Message)));
            var body = Step242Importer.ImportBody(result.Value.StepText).Value;
            var remaining = FirmamentImportedFeatures.EditableSections(body);
            Assert.Equal(sections.Count - 2, remaining.Count);
            Assert.All(remaining,p=>Assert.Equal(sections.Single(s=>!s.Boss && s != pocket).Profile,p.Profile));
            var proof = BrepThroughHoleRevision.Discover(body);
            Assert.True(proof.Qualified);
            // The straight shafts below the unrelated counterbores also qualify.
            var holes = proof.Candidates.Where(h => h.Recognized && h.Depth is { } depth && Math.Abs(depth - thickness) < 1e-7).ToArray();
            Assert.Equal(diameter == 22 ? 4 : 1, proof.Candidates.Count(h => h.Recognized && h.Depth < thickness - 1e-7));
            if (choice == "Fill") Assert.Empty(holes);
            else
            {
                var kept = Assert.Single(holes);
                Assert.Equal(diameter,kept.Diameter,7);
                Assert.Equal(thickness,kept.Depth!.Value,7);
                Assert.Equal(boss.Profile.X,kept.Center!.Value.X,7);
                Assert.Equal(2,kept.Center.Value.Y,7);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SolidBlindAndTwinBoreBosses(int count)
    {
        var cuts = count switch
        {
            0 => "",
            1 => "Hole<Shaft> recess { on: +Z; center: [0mm, 0mm]; diameter: 4mm; end: Blind(2mm) }",
            _ => """
                 Hole<Shaft> left { on: +Z; center: [-5mm, 0mm]; diameter: 4mm; end: ThroughAll }
                 Hole<Shaft> right { on: +Z; center: [5mm, 0mm]; diameter: 4mm; end: ThroughAll }
                 """
        };
        var (text,pin,sections) = Neutral(FirmamentBuildAndExport.CompileSource($$"""
            Model PadTest {
              units: mm
              Profile stockOutline = Rect2 { center: [0mm, 0mm]; size: [60mm, 30mm] }
              Profile bossOutline = Rect2 { center: [0mm, 0mm]; size: [22mm, 14mm] }
              Compose body {
                Base stock { profile: stockOutline; from: 0mm; to: 10mm; role: Stock }
                Boss pad { on: Top; profile: bossOutline; height: 5mm }
                {{cuts}}
              }
            }
            """,""));
        var boss = Assert.Single(sections, s => s.Boss);
        foreach (var option in count == 0 ? new[] { "" } : new[] { "bores: Keep", "bores: Fill" })
        {
            var edit = $$"""RemoveBoss Flatten { on: part.Face("#{{boss.Entity}}") {{option}} }""";
            var result = Revise(text,pin,edit);
            if (count == 1)
            {
                Assert.False(result.IsSuccess);
                Assert.Contains("blind hole", string.Join(" ", result.Diagnostics.Select(d => d.Message)));
                continue;
            }
            Assert.True(result.IsSuccess,string.Join(" | ", result.Diagnostics.Select(d=>d.Message)));
            var reopened = Step242Importer.ImportBody(result.Value.StepText).Value;
            Assert.Empty(FirmamentImportedFeatures.EditableSections(reopened));
            var holes = BrepThroughHoleRevision.Discover(reopened).Candidates.Where(c => c.Recognized);
            Assert.Equal(option == "bores: Keep" ? new[] { -5d, 5d } : Array.Empty<double>(),
                holes.Select(c => c.Center!.Value.X).Order().ToArray());
        }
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
