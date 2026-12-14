using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

public sealed class CncJobTests
{
    private static readonly string Root = FindRoot();
    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aetheris.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private const string Source = "bearing-mount.firmament";
    private static string Sample => Path.Combine(Root, "fixtures", "Canonical", "CNC", Source);
    private static string Output() => Path.Combine(Root, "artifacts", "local", "cnc-tests", Guid.NewGuid().ToString("N"));

    private static string Variant(string before, string after, bool shop = false)
    {
        string root = Output(), folder = Path.Combine(root, "CNC");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(root, "PMI"));
        const string mount = "showcase-bearing-mount.firmament";
        File.Copy(Path.Combine(Root, "fixtures", "Canonical", "PMI", mount), Path.Combine(root, "PMI", mount));
        foreach (var name in new[] { Source, "shop.firmament" })
        {
            var text = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Sample)!, name));
            if (shop == (name != Source))
            {
                Assert.Contains(before, text);
                text = text.Replace(before, after);
            }
            File.WriteAllText(Path.Combine(folder, name), text);
        }
        return Path.Combine(folder, Source);
    }

    [Fact]
    public void ValidateAndBuildUseSameJob()
    {
        var folder = Output();
        var stdout = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["validate", Sample, "--json"], stdout, new StringWriter()));
        using var doc = JsonDocument.Parse(stdout.ToString());
        Assert.Equal("CNC", doc.RootElement.GetProperty("firmamentV2Validation").GetProperty("domain").GetString());
        Assert.Equal(0, CliRunner.Run(["build", Sample, "--output", folder], new StringWriter(), new StringWriter()));
        var text = File.ReadAllText(Path.Combine(folder, "job.json"));
        using var plan = JsonDocument.Parse(text);
        var removal = plan.RootElement.GetProperty("removal");
        Assert.Equal(284568.690821, removal.GetProperty("removalVolume").GetDouble(), 6);
        Assert.Equal("perimeterBreak", removal.GetProperty("outsideStack")[0].GetProperty("name").GetString());
        Assert.Contains("Work coordinates", File.ReadAllText(Path.Combine(folder, "review.html")));
        Assert.Equal(1, CliRunner.Run(["build", Sample, "--output", Path.Combine(folder, "part.nc")], new StringWriter(), new StringWriter()));
        Assert.Equal(2, Directory.GetFileSystemEntries(folder).Length);
    }

    [Fact]
    public void LockedShopEditsFailBeforeWritingAReview()
    {
        var path = Variant("BearingMountProduction", "LockedMount");
        var output = Output();
        Assert.Equal(0, CliRunner.Run(["lock", path, "--update"], new StringWriter(), new StringWriter()));
        Assert.Equal(0, CliRunner.Run(["validate", path, "--locked"], new StringWriter(), new StringWriter()));
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(path)!, "shop.firmament"), "\n// inventory revision");
        Assert.Equal(1, CliRunner.Run(["build", path, "--locked", "--output", output], new StringWriter(), new StringWriter()));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void AnotherProductKeepsItsOwnFeatures()
    {
        var path = Variant("../PMI/showcase-bearing-mount\").BearingMount", "block\").BossPocketMountingBlock");
        File.Copy(Path.Combine(Root, "fixtures/Canonical/Features/Boss/boss-pocket-block.firmament"),
            Path.Combine(Path.GetDirectoryName(path)!, "block.firmament"));
        var result = FirmamentCncCompiler.Compile(path);
        Assert.True(result.IsSuccess, string.Join(" ", result.Diagnostics.Select(d => d.Message)));
        Assert.Single(result.Job!.Setups[0].Holes);
        Assert.Contains(result.Job.Removal.Features, f => f.Name == "ElectronicsRecess");
        Assert.Equal(0, result.Job.Removal.ResidualVolume, 6);
    }

    [Fact]
    public void StockAndCutterDriveTheReview()
    {
        var result = FirmamentCncCompiler.Compile(Variant("cutter: EM6", "cutter: EM4", true));
        Assert.True(result.IsSuccess, string.Join(" ", result.Diagnostics.Select(d => d.Message)));
        var setup = Assert.Single(result.Job!.Setups);
        Assert.Equal(2, setup.Roughing.MaxStepDown);
        Assert.Equal(1.2, setup.Roughing.MaxStepOver, 8);
        Assert.Equal(5, setup.ClearanceZ);
        Assert.Equal(-32, setup.Bands.Last().From);
        Assert.Equal(-18, setup.Holes.Single(h => h.Name == "mountA").EntryZ);
        Assert.Equal(4, setup.Holes.Count(h => h.MatchingDrills.SequenceEqual(["MountDrill"])));
        Assert.Empty(setup.Holes.Single(h => h.Name == "bore").MatchingDrills);

        var taller = FirmamentCncCompiler.Compile(Variant("top: 32mm", "top: 35mm")).Job!;
        Assert.Equal(-35, taller.Setups[0].Bands.Last().From);
        Assert.Equal(42000, taller.Removal.RemovalVolume - result.Job.Removal.RemovalVolume, 6);
    }

    [Fact]
    public void SetupOriginsAreIndependent()
    {
        var text = File.ReadAllText(Sample);
        var setup = text[text.IndexOf("Concept Struct Op10", StringComparison.Ordinal)..text.IndexOf("Job Bearing", StringComparison.Ordinal)];
        var path = Variant("setups: [Op10]", "setups: [Op10, Op20]");
        File.AppendAllText(path, "\n" + setup.Replace("Op10", "Op20").Replace("[0mm, 0mm, Billet.top]", "[-65mm, -45mm, 0mm]"));
        var job = FirmamentCncCompiler.Compile(path).Job!;
        Assert.Equal(2, job.Setups.Length);
        var second = job.Setups[1].Holes.Single(h => h.Name == "mountA");
        Assert.Equal((12d, 12d, 14d), (second.X, second.Y, second.EntryZ));
        Assert.Equal(37, job.Setups[1].ClearanceZ);
    }

    [Theory]
    [InlineData("maxStepDown: Length", "maxStepDown: Angle", true, "Angle")]
    [InlineData("slot: 2", "slot: 1", true, "slot")]
    [InlineData("fluteLength: 18mm", "fluteLength: 28mm", true, "stickout")]
    [InlineData("diameter: 6mm", "diameter: 6deg", true, "mm")]
    [InlineData("tool: Rougher", "tool: MountDrill", true, "end mill")]
    [InlineData("tool.cutter.diameter * 0.3", "tool.cutter.diameter * 2", true, "step-over")]
    [InlineData("finishing: Finish", "finishing: Bulk", false, "zero")]
    [InlineData("axis: +Z", "axis: -Z", false, "+Z")]
    [InlineData("tools: [Rougher, Finisher", "tools: [Finisher", false, "Rougher")]
    [InlineData("top: 32mm", "top: 14mm", false, "enclose")]
    [InlineData("clearance: 5mm", "clearance: 5mm extra: 4mm", false, "Unexpected")]
    [InlineData("target: Mount", "target: Missing", false, "Part")]
    [InlineData("diameter: 6mm", "diameter: 6mm diameter: 3mm", true, "exactly once")]
    [InlineData("clearance: 5mm", "clearance: -1mm", false, "greater than zero")]
    [InlineData("tools: [Rougher", "tools: [Rougher, Rougher", false, "duplicate")]
    public void InvalidJobsRejectWithSource(string before, string after, bool shop, string reason)
    {
        var path = Variant(before, after, shop);
        var result = FirmamentCncCompiler.Compile(path);
        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Contains(reason, diagnostic.Message);
        Assert.True(diagnostic.Line > 0);
        Assert.EndsWith(".firmament", diagnostic.SourceFile);
        if (reason == "mm") Assert.EndsWith("shop.firmament", diagnostic.SourceFile);
    }
}
