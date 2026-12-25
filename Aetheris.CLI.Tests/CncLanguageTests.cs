using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.CLI.Tests;

[Trait("Suite", "Cnc")]
public sealed class CncLanguageTests
{
    [Fact]
    public void SnapshotJobUsesOnlyItsOwnDocumentsAndHonorsTheLock()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName,"Aetheris.slnx"))) dir = dir.Parent;
        var folder = Path.Combine(dir!.FullName,"fixtures","Canonical","CNC");
        const string root = "plate-cycle.firmament";
        var docs = new[] { root, "shop.firmament", "counterbored-plate.firmament" }
            .ToDictionary(name => name, name => File.ReadAllText(Path.Combine(folder,name)));
        var inspection = FirmamentDependencies.InspectProject(new(root, docs));
        Assert.True(inspection.IsSuccess);
        docs[FirmamentDependencyLock.FileName] = inspection.Manifest!.ToToml();
        var project = new FirmamentProjectSnapshot(root, docs);
        docs["shop.firmament"] += "\n// modified";
        var job = Built(FirmamentCncCompiler.CompileProject(project));
        Assert.True((job with { Verification = StockVerification.Verify(job) }).PlanReady);
        Assert.Contains(FirmamentCncCompiler.CompileProject(new(root, docs)).Diagnostics,
            d => d.Code == "firmament-lock-dependency-mismatch");
        docs.Remove("shop.firmament");
        Assert.False(FirmamentCncCompiler.CompileProject(new(root, docs)).IsSuccess);
    }

    private static CncCompilation Compile(Func<string,string> library, Func<string,string>? job = null)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aetheris.slnx"))) dir = dir.Parent;
        var root = dir!.FullName;
        var target = Directory.CreateDirectory(Path.Combine(root, "artifacts", "local", "cnc-tests", Guid.NewGuid().ToString("N")));
        foreach (var name in new[] { "counterbored-plate", "shop", "plate-cycle" })
        {
            var file = name + ".firmament";
            var text = File.ReadAllText(Path.Combine(root, "fixtures", "Canonical", "CNC", file));
            var edited = name switch { "shop" => library(text), "plate-cycle" when job != null => job(text), _ => text };
            File.WriteAllText(Path.Combine(target.FullName,file),edited);
        }
        return FirmamentCncCompiler.Compile(Path.Combine(target.FullName,"plate-cycle.firmament"));
    }

    private static CncJob Built(CncCompilation result)
    {
        Assert.True(result.IsSuccess, string.Join(" | ",result.Diagnostics.Select(d => d.Message)));
        return result.Job!;
    }

    [Fact]
    public void OrdinaryDataAndConstructionValuesCoexistWithSpecializedPasses()
    {
        var job = Built(Compile(shop => shop
            .Replace("Concept MillPass {","Concept Mounted { tool: ToolAssembly }\nConcept MillPass: Mounted {")
            .Replace("    tool: ToolAssembly","")
            .Replace("cutter: EM6","cutter: EM4")
            .Replace("Concept Struct Bulk = RoughPass<Spec: Roughing>", """
                Static Light: PassSpec = Roughing with { radial: 0.2 }
                Concept Struct Spare = RoughPass<Spec: Roughing>
                Concept Struct Bulk = RoughPass<Spec: Light>
                Concept Speed { rpm: Int }
                Concept Struct Slow: Speed { rpm: 2000 }
                """)));
        var s = Assert.Single(job.Setups);
        var rougher = Assert.Single(s.Tools,t => t.Name == "Rougher");
        Assert.Equal(3,rougher.Cutter.Flutes);
        Assert.Equal(4,rougher.Cutter.Diameter);
        Assert.Equal(2,s.Roughing.MaxStepDown);
        Assert.Equal(0.8,s.Roughing.MaxStepOver,8);
        Assert.Equal(0.4,s.Finishing.MaxStepOver,8);
        Assert.True(StockVerification.Verify(job).Verified);
    }

    [Fact]
    public void JobCanSelectDerivedStock()
    {
        var result = Compile(s => s, source => source.Replace("Job PlateReview",
            "Static Tall: RectangularStock = Blank with { top: 12mm }\nJob PlateReview").Replace("stock: Blank","stock: Tall"));
        var job = Built(result);
        Assert.Equal("Tall",job.Stock);
        Assert.Equal(12,job.Removal.Blank.Top);
        Assert.Equal(48,job.Removal.Blank.Width);
    }

    [Fact]
    public void LinkedMembersResolveBeyondTheOriginalShortcutsInEitherOrder()
    {
        var job = Built(Compile(shop => shop.Replace("stickout: 26mm","stickout: Finisher.stickout + 4mm")
            .Replace("tool.cutter.diameter * Spec.axial","tool.cutter.length * 0.05")
            .Replace("tool.cutter.diameter * Spec.radial","Rougher.cutter.diameter * Spec.radial")));
        var s = Assert.Single(job.Setups);
        Assert.Equal(26,s.Tools.Single(t => t.Name == "Rougher").Stickout);
        Assert.Equal(2.75,s.Roughing.MaxStepDown,8);
        Assert.Equal(1.8,s.Roughing.MaxStepOver,8);
    }

    [Theory]
    [InlineData("radial: 0.3","radial: -0.3","firmament-template-require-failed","ValidRoughing")]
    [InlineData("radial: 0.1","radial: 0.0","firmament-concept-requirement-failed","ValidFinish")]
    [InlineData("maxStepDown: Length","","firmament-concept-unknown-member","maxStepDown")]
    [InlineData("tool: ToolAssembly","tool: ToolAssembly extra: Length","firmament-concept-missing-member","extra")]
    [InlineData("tool.cutter.diameter * Spec.radial","tool.cutter.missing","cnc-member","EM6.missing")]
    [InlineData("stickout: 26mm","stickout: Rougher.stickout","cnc-member-cycle","Rougher.stickout")]
    [InlineData("radial: 0.3","radial: 3mm","firmament-v2-expression-type-mismatch","Float")]
    [InlineData("flutes: Int","flutes: Float","cnc-binding","flutes as Int")]
    [InlineData("radial: 0.1","radial: 0mm","firmament-v2-expression-type-mismatch","Float")]
    public void InvalidImportedDeclarationsPointBackToTheShop(string before,string after,string code,string reason)
    {
        var result = Compile(shop => shop.Replace(before,after));
        Assert.Null(result.Job);
        var d = Assert.Single(result.Diagnostics);
        Assert.Equal(code,d.Code);
        Assert.Contains(reason,d.Message);
        Assert.EndsWith("shop.firmament",d.SourceFile);
        Assert.True(d.Line > 0);
    }
}
