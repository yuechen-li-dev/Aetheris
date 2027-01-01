using Xunit;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament;
using Aetheris.Modules.BuiltIn.Manufacturing;

namespace Aetheris.Modules.Tests;

/// <summary>One check over the processes: what it measures, whose limits it uses, and what it refuses to call a pass.</summary>
public sealed class ManufacturingCheckTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory!.FullName;
    }

    private static ManufacturingCheckReport Nist(string file, ManufacturingCheckOptions? options = null)
    {
        var text = File.ReadAllText(Path.Combine(Root(), "testdata/step242/nist", file));
        return ManufacturingCheck.Run(Step242Importer.ImportBody(text).Value, "part", Step242SemanticPmiInspector.Inspect(text).Items, options)!;
    }

    // A block with a 20 mm deep pocket of R2 corners, a sharp-cornered slot inside it and a 3 mm hole 40 mm deep.
    private static BrepBody Block(string pocketRadius = "2mm")
    {
        var built = FirmamentBuildAndExport.CompileSource($$"""
            Model Block {
              units: mm
              Profile outline = Rect2 { center: [0mm, 0mm]; size: [80mm, 60mm] }
              Profile pocket = RoundedRect2 { center: [-10mm, 0mm]; size: [40mm, 40mm]; radius: {{pocketRadius}} }
              Profile bore = Circle2 { center: [30mm, 0mm]; radius: 1.5mm }
              Compose body {
                Base stock { profile: outline; from: 0mm; to: 40mm; role: Stock }
                Remove pocketCut { profile: pocket; from: 20mm; to: 40mm; role: Pocket }
                Remove boreCut { profile: bore; from: 0mm; to: 40mm; role: Hole }
              }
            }
            """);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        return Step242Importer.ImportBody(built.Value.StepText).Value;
    }

    private static CheckResult Rule(ManufacturingCheckReport report, CheckProcess process, string rule) => report.Results.Single(r => r.Process == process && r.Rule == rule);

    [Fact]
    public void AShopsOwnPolicyReplacesTheDefaultsItStates()
    {
        var body = Block(); var machining = new ManufacturingCheckOptions { Processes = [CheckProcess.Machining] };
        var plain = ManufacturingCheck.Run(body, "Block", options: machining)!;
        var deep = Rule(plain, CheckProcess.Machining, "MaximumHoleDepthRatio");
        Assert.Equal((CheckStatus.Warning, "default"), (deep.Status, deep.LimitSource));
        Assert.Equal(13.3333, deep.Worst!.Value, 3);
        Assert.Equal("H1", deep.Places.Single().Feature);
        // The pocket's four corners: 20 deep, Ø4 cutter.
        var corner = Rule(plain, CheckProcess.Machining, "MaximumCornerDepthRatio");
        Assert.Equal(4, corner.Checked); Assert.Equal(5, corner.Worst!.Value, 6); Assert.Equal(CheckStatus.Pass, corner.Status);
        // No tolerances in the model: that is not a pass.
        Assert.Equal(CheckStatus.NotMeasured, Rule(plain, CheckProcess.Machining, "MinimumToleranceBand").Status);

        var shop = ManufacturingCheck.Run(body, "Block", options: machining with { ShopSource = """
            Concept CncManufacturingPolicy { MaximumHoleDepthRatio: Float; MinimumToolRadius: Length; Coolant: Length }
            Concept Struct Night: CncManufacturingPolicy { MaximumHoleDepthRatio: 15.0; MinimumToolRadius: 2.5mm; Coolant: 1mm }
            """ })!;
        Assert.Equal((CheckStatus.Pass, "Night"), (Rule(shop, CheckProcess.Machining, "MaximumHoleDepthRatio").Status, Rule(shop, CheckProcess.Machining, "MaximumHoleDepthRatio").LimitSource));
        var radius = Rule(shop, CheckProcess.Machining, "MinimumToolRadius");
        Assert.Equal((CheckStatus.Warning, 4), (radius.Status, radius.Outside));
        Assert.Contains(shop.Notes, n => n.Contains("Night.Coolant"));
    }

    [Fact]
    public void ASharpPocketCornerIsFoundAndAFloorEdgeIsNot()
    {
        var built = FirmamentBuildAndExport.CompileSource("""
            Model Sharp {
              units: mm
              Profile outline = Rect2 { center: [0mm, 0mm]; size: [80mm, 60mm] }
              Profile pocket = Rect2 { center: [0mm, 0mm]; size: [40mm, 30mm] }
              Compose body {
                Base stock { profile: outline; from: 0mm; to: 40mm; role: Stock }
                Remove pocketCut { profile: pocket; from: 20mm; to: 40mm; role: Pocket }
              }
            }
            """);
        var report = ManufacturingCheck.Run(Step242Importer.ImportBody(built.Value.StepText).Value, "Sharp", options: new() { Processes = [CheckProcess.Machining] })!;
        var sharp = Rule(report, CheckProcess.Machining, "SharpInsideCorner");
        Assert.Equal((CheckStatus.Warning, 4), (sharp.Status, sharp.Outside)); // the four uprights, not the four floor edges
        Assert.All(sharp.Places, p => Assert.DoesNotContain("FLAT Z", p.Feature));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ASupplierSheetIsReadAsSheetAndItsToleranceIsHeldToTheProcess()
    {
        var report = Nist("CTC/nist_ctc_03_asme1_ap242-e2.stp");
        var sheet = report.Processes.Single(p => p.Process == CheckProcess.SheetMetal);
        Assert.True(sheet.Applies); Assert.Contains("1.908 mm thick, 7 bends", sheet.Basis);
        // The floor rounds of a bracket are not deep corners.
        Assert.Equal(0, Rule(report, CheckProcess.Machining, "MaximumCornerDepthRatio").Outside);
        var band = Rule(report, CheckProcess.SheetMetal, "MinimumToleranceBand");
        Assert.Equal(2, band.Outside); Assert.Contains(band.Places, p => p.Feature == "size of H7" && p.Measured == 0.1524);
        // Four holes on the tilted tab cannot leave a mold that opens along Z.
        Assert.Equal((CheckStatus.Fail, 4), (Rule(report, CheckProcess.Molding, "Undercut").Status, Rule(report, CheckProcess.Molding, "Undercut").Outside));
        Assert.DoesNotContain(report.Results.SelectMany(r => r.Places), p => p.Feature.Contains("import-", StringComparison.Ordinal));

        var block = Nist("CTC/nist_ctc_01_asme1_ap242-e1.stp", new() { Processes = [CheckProcess.SheetMetal] });
        Assert.False(block.Processes.Single().Applies); Assert.Empty(block.Results);
    }
}
