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
        var paths = plan.RootElement.GetProperty("setups")[0].GetProperty("paths");
        Assert.Equal(3, paths.GetArrayLength());
        Assert.All(paths.EnumerateArray(), path => Assert.Equal(3, path.GetProperty("stages").GetArrayLength()));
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
    public void PocketAndHubCompensationFollowStockAllowancesAndToolChanges()
    {
        var review = FirmamentCncCompiler.Compile(Sample).Job!.Setups.Single();
        Assert.Equal(new[] { "hub", "left", "right" }, review.Paths.Select(p => p.Feature));
        foreach (var path in review.Paths)
        {
            Assert.Null(path.Refusal);
            bool island = path.Feature == "hub";
            var rough = path.Stages[0];
            if (island)
            {
                var horizontal = rough.Chains.SelectMany(c => c)
                    .Where(m => m.Center == null && Math.Abs(m.Start.Y - m.End.Y) < 1e-7);
                Assert.Equal(2, horizontal.Count(m => Math.Abs(Math.Abs(m.Start.Y) - rough.PathRadius) < 1e-7));
            }
            Assert.Equal(island ? 25.2 : 0.8, rough.PathRadius, 7);
            Assert.Equal(island ? -17.9 : -23.9, rough.Depths.Last(), 7);
            Assert.Equal(island ? 1633.973254 : 185.941767, path.RoughStockVolume!.Value, 6);
            Assert.Equal(new[] { "Rough", "Wall", "Floor" }, path.Stages.Select(s => s.Kind));
            Assert.Equal(path.Floor, path.Stages.Last().Depths.Single());
            foreach (var stage in path.Stages)
            {
                var policy = stage.Kind == "Rough" ? review.Roughing : review.Finishing;
                Assert.True(stage.StepOver <= policy.MaxStepOver + 1e-7);
                Assert.Equal(policy.WallAllowance, stage.Check.WallClearance, 7);
                Assert.Equal(0, stage.Check.MissedSamples);
                if (stage.Kind != "Wall") Assert.True(stage.Check.InteriorSamples > 10000);
                if (stage.Kind != "Rough") Assert.Equal(island ? 24d : 2d, stage.PathRadius, 7);
                // Sample every actual cutter-center segment against the independent drawing dimensions.
                foreach (var chain in stage.Chains)
                {
                    Assert.NotEmpty(chain);
                    foreach (var (a,b) in chain.Zip(chain.Skip(1)))
                        Assert.True(double.Hypot(a.End.X - b.Start.X, a.End.Y - b.Start.Y) < 1e-6);
                    foreach (var m in chain)
                    {
                        Assert.True(m.Length > 1e-7);
                        for (int i = 0; i <= 32; i++)
                        {
                            var t = i / 32d;
                            var x = m.Start.X + t * (m.End.X - m.Start.X);
                            var y = m.Start.Y + t * (m.End.Y - m.Start.Y);
                            if (m.Center is { } center)
                            {
                                double u = m.Start.X - center.X, v = m.Start.Y - center.Y;
                                var (sin, cos) = Math.SinCos(t * m.Sweep);
                                x = center.X + u * cos - v * sin;
                                y = center.Y + u * sin + v * cos;
                            }
                            var clearance = island ? double.Hypot(x, y) - 22 :
                                4 - double.Hypot(Math.Max(0, Math.Abs(x - (path.Feature == "left" ? -35 : 35)) - 4),
                                    Math.Max(0, Math.Abs(y) - 16));
                            Assert.True(clearance >= stage.Diameter / 2 + policy.WallAllowance - 1e-6);
                        }
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("diameter: 6mm", "diameter: 8mm", "left", "collapses", "hub")]
    [InlineData("fluteLength: 16mm", "fluteLength: 12mm", "hub", "flute", "right")]
    [InlineData("stickout: 22mm", "stickout: 19mm", "right", "holder", "hub")]
    public void RefusesOnlyAffectedPaths(string before, string after, string feature, string reason, string unaffected)
    {
        var file = Variant(before, after, true);
        var paths = FirmamentCncCompiler.Compile(file).Job!.Setups.Single().Paths;
        var refused = paths.Single(p => p.Feature == feature);
        Assert.Contains(reason, refused.Refusal);
        Assert.Empty(refused.Stages);
        Assert.Null(paths.Single(p => p.Feature == unaffected).Refusal);
    }

    [Fact]
    public void StockAwareFloorRequiresBothAnEmptyCoreAndSweptCoverage()
    {
        var path = Variant("floorAllowance: 0.1mm", "floorAllowance: 0mm", true);
        var flush = FirmamentCncCompiler.Compile(path).Job!.Setups.Single();
        var standard = FirmamentCncCompiler.Compile(Sample).Job!.Setups.Single();
        Assert.All(standard.Paths, p =>
        {
            Assert.Null(p.Refusal);
            Assert.False(p.Stages[^1].RestOnly);
            Assert.True(p.Stages[0].Stock[^1].FloorVolume > 0);
            Assert.Equal(0, p.Stages[^1].Check.PreviouslyCleared);
        });
        Assert.All(flush.Paths, p =>
        {
            Assert.Null(p.Refusal);
            var last = p.Stages[^1];
            Assert.True(last.RestOnly);
            Assert.Single(last.Chains);
            Assert.Equal(0, last.Check.MissedSamples);
            Assert.InRange(last.Check.PreviouslyCleared, 1, last.Check.InteriorSamples - 1);
            Assert.Equal(0, p.Stages[0].Stock[^1].FloorVolume);
            Assert.True(p.Stages[0].Stock[^1].WallVolume > 0);
            Assert.Equal(0, last.Stock[^1].RemainingVolume);
        });
        Assert.True(standard.Paths.Single(p => p.Kind == "Island").Stages.Sum(s => s.CuttingLength) < 65000);
        Assert.True(flush.Paths.Single(p => p.Kind == "Island").Stages.Sum(s => s.TravelLength) < 41000);
    }

    [Fact]
    public void ReplayIsContinuousAndTravelsAtClearance()
    {
        var setup = FirmamentCncCompiler.Compile(Sample).Job!.Setups.Single();
        MillPoint? xy = null;
        double height = setup.ClearanceZ;
        foreach (var path in setup.Paths)
        {
            Assert.Null(path.Refusal);
            double remaining = double.PositiveInfinity;
            Assert.Contains(path.Stages[0].Links, m => m.Kind == (path.Kind == "Island" ? "SideFeed" : "Ramp"));
            Assert.Contains(path.Stages[0].Links, m => m.Kind == "StayDown");
            foreach (var stage in path.Stages)
            for (int level = 0; level < stage.Depths.Length; level++)
            {
                var z = stage.Depths[level];
                var stock = stage.Stock[level];
                Assert.Equal(z, stock.Z);
                Assert.InRange(stock.RemainingVolume, 0, remaining);
                remaining = stock.RemainingVolume;
                var links = stage.Links.Where(m => m.Level == level).ToArray();
                for (int i = 0; i <= stage.Chains.Length; i++)
                {
                    foreach (var m in links.Where(m => m.BeforeChain == i))
                    {
                        xy ??= m.Start;
                        Assert.Equal(xy.Value, m.Start);
                        Assert.Equal(height, m.StartZ);
                        Assert.True(m.Length > 0);
                        Assert.InRange(m.EndZ, z, setup.ClearanceZ);
                        if (m.Kind == "Traverse")
                        {
                            Assert.Equal(setup.ClearanceZ, height);
                            Assert.Equal(height, m.EndZ);
                        }
                        if (m.Kind == "Outside") Assert.True(Math.Abs(m.Start.X) > 70 + stage.Diameter / 2);
                        if (m.Kind == "Ramp") Assert.InRange((m.StartZ - m.EndZ) / m.Length, 0, Math.Sin(Math.PI / 60) + 1e-8);
                        if (m.Kind == "SideFeed")
                            Assert.True(Math.Abs(m.Start.Y) >= stage.PathRadius - 1e-7 || m.Start.X * m.End.X > 0);
                        if (path.Kind == "Island" && m.Kind == "StayDown")
                            for (int k = 0; k <= 50; k++)
                                Assert.True(double.Hypot(m.Start.X + k * (m.End.X - m.Start.X) / 50,
                                    m.Start.Y + k * (m.End.Y - m.Start.Y) / 50) >= stage.PathRadius - 1e-7);
                        xy = m.End;
                        height = m.EndZ;
                    }
                    if (i == stage.Chains.Length) break;
                    Assert.Equal(z, height);
                    Assert.Equal(xy!.Value, stage.Chains[i][0].Start);
                    xy = stage.Chains[i][^1].End;
                }
                Assert.Equal(setup.ClearanceZ, height);
            }
            Assert.Equal(0, remaining);
        }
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
        foreach (var (first, shifted) in job.Setups[0].Paths.Zip(job.Setups[1].Paths))
        {
            Assert.Null(shifted.Refusal);
            var a = first.Stages[0].Chains[0][0].Start;
            var b = shifted.Stages[0].Chains[0][0].Start;
            Assert.Equal(65, b.X - a.X, 6);
            Assert.Equal(45, b.Y - a.Y, 6);
            Assert.Equal(32, shifted.Floor - first.Floor, 6);
        }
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
