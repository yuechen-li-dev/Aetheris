using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite", "Cnc")]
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
    public void EveryMountRegionHasAnOwnerEvenWhenPathsAreAbsent()
    {
        var job = FirmamentCncCompiler.Compile(Sample).Job!;
        var coverage = Assert.Single(job.Coverage);
        Assert.False(job.Complete);
        Assert.False(job.CanPost);
        Assert.Equal((15, 0, 12, 3), (coverage.Operations.Length, coverage.Planned, coverage.Missing, coverage.Blocked));
        var ops = coverage.Operations.ToDictionary(o => o.Id);
        void Requires(string id, params string[] parents)
        {
            Assert.Equal(parents, ops[id].Requires.Select(p => p.Id));
            Assert.Equal(parents, ops[id].BlockedBy);
            Assert.All(parents, parent => Assert.True(ops[parent].OrderGroup < ops[id].OrderGroup));
        }
        Requires("face/top");
        Requires("Island/hub", "face/top");
        Requires("Shaft/bore", "face/top");
        Requires("Pocket/left", "Island/hub");
        Requires("Pocket/right", "Island/hub");
        Requires("Profile/stock", "Island/hub");
        Requires("finish/perimeterBreak", "Profile/stock");
        Assert.Null(ops["finish/perimeterBreak"].Volume);
        foreach (var name in new[] { "mountA", "mountB", "mountC", "mountD" })
        {
            Requires($"Shaft/{name}", "Island/hub");
            Requires($"Seat/{name}", $"Shaft/{name}");
            Assert.Equal(Math.PI * 3.3 * 3.3 * 14, ops[$"Shaft/{name}"].Volume!.Value, 6);
            Assert.Equal(Math.PI * (5.5 * 5.5 - 3.3 * 3.3) * 6.5, ops[$"Seat/{name}"].Volume!.Value, 6);
        }
        var paths = job.Setups.Single().Paths;
        Assert.Equal(Enumerable.Range(0, paths.Length), ops.Values.Where(o => o.PathIndex.HasValue).Select(o => o.PathIndex!.Value).Order());
        foreach (var op in ops.Values)
        {
            Assert.NotEmpty(op.Reason);
            Assert.NotEmpty(op.Remedy);
            Assert.Equal(op.PathIndex.HasValue ? "Blocked" : "Missing", op.Status);
            if (op.PathIndex is int i) Assert.Equal(op.Feature, paths[i].Feature);
        }
        var shares = ops.Values.SelectMany(o => o.Shares).ToLookup(s => (s.Band, s.Region));
        Assert.Equal(23, shares.Count);
        foreach (var (b, band) in job.Removal.Bands.Index())
        foreach (var (r, region) in band.Regions.Index())
            Assert.Equal(region.Area * (band.To - band.From), shares[(b,r)].Sum(s => s.Volume), 6);
        Assert.Equal(218.666667, coverage.PostStackDifference, 6);
        Assert.Equal(coverage.RequiredVolume, shares.SelectMany(g => g).Sum(s => s.Volume) + coverage.PostStackDifference, 6);
        Assert.Equal(182227.75, coverage.PathVolume, 2);
        var inspection = Assert.IsType<InspectionRequirements>(job.Removal.Inspection);
        var bore = Assert.Single(inspection.Holes, h => h.Name == "BoreSize");
        Assert.Equal(0.021, bore.TolerancePlus);
        Assert.Equal(0d, bore.ToleranceMinus);
        Assert.Equal(3, inspection.Datums.Length);
        Assert.Equal(5, inspection.Controls.Length);
        Assert.Contains(inspection.Notes, n => n.Text.Contains("BORE Ra 0.8", StringComparison.Ordinal));
    }

    [Fact]
    public void FacedStockUnblocksOnlyThePathsWeCanActuallyPlan()
    {
        var job = FirmamentCncCompiler.Compile(Variant("top: 32mm", "top: 28mm")).Job!;
        var review = Assert.Single(job.Coverage);
        Assert.Equal((3, 11, 0), (review.Planned, review.Missing, review.Blocked));
        Assert.False(review.Complete);
        Assert.DoesNotContain(review.Operations, o => o.Id == "face/top");
        Assert.Equal(new[] { "Island/hub", "Pocket/left", "Pocket/right" },
            review.Operations.Where(o => o.Status == "Planned").Select(o => o.Id));
    }

    [Theory]
    [InlineData("validate")]
    [InlineData("build")]
    public void StrictCoverageRefusesAnIncompleteJobEvenWithNoPathRefusals(string command)
    {
        var folder = Output();
        var stdout = new StringWriter();
        string[] args = command == "build" ? [command, Sample, "--output", folder] : [command, Sample];
        Assert.Equal(1, CliRunner.Run([..args, "--require-complete", "--json"], stdout, new StringWriter()));
        using var doc = JsonDocument.Parse(stdout.ToString());
        var result = command == "build" ? doc.RootElement : doc.RootElement.GetProperty("firmamentV2Validation");
        Assert.False(result.GetProperty("complete").GetBoolean());
        Assert.False(result.GetProperty("canPost").GetBoolean());
        Assert.Empty(result.GetProperty("pathRefusals").EnumerateArray());
        Assert.Equal("cnc-incomplete", result.GetProperty("diagnostics")[0].GetProperty("code").GetString());
        Assert.Equal(12, result.GetProperty("coverage")[0].GetProperty("missing").GetInt32());
        if (command == "build")
        {
            Assert.False(result.GetProperty("success").GetBoolean());
            Assert.True(File.Exists(Path.Combine(folder, "job.json")));
            Assert.Contains("Operation dependencies", File.ReadAllText(Path.Combine(folder, "review.html")));
        }
        else Assert.Equal("incomplete", result.GetProperty("status").GetString());
    }

    [Fact]
    public void TopSideCutsCannotExposeTheEntireBottomAllowance()
    {
        var job = FirmamentCncCompiler.Compile(Variant("bottom: 0mm", "bottom: -2mm")).Job!;
        var bottom = Assert.Single(job.Coverage.Single().Operations, op => op.Id == "face/bottom");
        Assert.Equal("Blocked", bottom.Status);
        Assert.Equal(28000d, bottom.Volume);
        Assert.Empty(bottom.Requires);
        Assert.Contains("second setup", bottom.Remedy);
    }

    [Fact]
    public void StrictCoverageAcceptsOneExposedPocketButStillCannotPost()
    {
        var path = Variant("top: 32mm", "top: 14mm");
        const string model = "pocket-plate.firmament";
        File.Copy(Path.Combine(Path.GetDirectoryName(Sample)!, model), Path.Combine(Path.GetDirectoryName(path)!, model));
        File.WriteAllText(path, File.ReadAllText(path).Replace("../PMI/showcase-bearing-mount\").BearingMount", "pocket-plate\").PocketPlate"));
        var stdout = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["validate", path, "--require-complete", "--json"], stdout, new StringWriter()));
        using var doc = JsonDocument.Parse(stdout.ToString());
        var result = doc.RootElement.GetProperty("firmamentV2Validation");
        Assert.True(result.GetProperty("complete").GetBoolean());
        Assert.False(result.GetProperty("canPost").GetBoolean());
        var op = Assert.Single(result.GetProperty("coverage")[0].GetProperty("operations").EnumerateArray());
        Assert.Equal("Pocket/tray", op.GetProperty("id").GetString());
        Assert.Equal("Planned", op.GetProperty("status").GetString());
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
        Assert.All(paths.EnumerateArray(), path =>
            Assert.True(path.GetProperty("stages")[0].GetProperty("engagement").GetProperty("levels").GetArrayLength() > 0));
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
            var trace = Assert.IsType<RoughEngagement>(rough.Engagement);
            Assert.True(trace.Selected.AirLength < 0.1 * trace.Baseline.AirLength);
            Assert.True(trace.Selected.FeedLength < trace.Baseline.FeedLength);
            Assert.True(trace.Selected.TravelLength < trace.Baseline.TravelLength);
            Assert.Equal(trace.Baseline.RemovedVolume, trace.Selected.RemovedVolume, 5);
            Assert.Equal(rough.Depths, trace.Levels.Select(l => l.Z));
            double prior = path.Top;
            foreach (var level in trace.Levels)
            {
                double expectedArea = island ? 140 * 100 - Math.PI * 22.2 * 22.2 :
                    15.6 * 39.6 - (4 - Math.PI) * 3.8 * 3.8;
                Assert.InRange(Math.Abs(level.RemovedVolume / (prior - level.Z) / expectedArea - 1), 0, 0.002);
                Assert.Equal(level.RemovedVolume, level.VolumeByFeedDistance.Sum(), 5);
                Assert.InRange(level.AirLength, 0, level.FeedLength);
                Assert.All(level.Air, span => Assert.True(span.From >= 0 && span.To > span.From && span.To <= level.FeedLength + 1e-7));
                prior = level.Z;
            }
            if (island)
            {
                var horizontal = rough.Chains.SelectMany(c => c)
                    .Where(m => m.Center == null && Math.Abs(m.Start.Y - m.End.Y) < 1e-7);
                Assert.Equal(2, horizontal.Count(m => Math.Abs(Math.Abs(m.Start.Y) - rough.RasterRadius) < 1e-7));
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
        var job = FirmamentCncCompiler.Compile(file).Job!;
        var paths = job.Setups.Single().Paths;
        var refused = paths.Single(p => p.Feature == feature);
        var blocked = job.Coverage.Single().Operations.Single(o => o.Feature == feature);
        Assert.Equal("Blocked", blocked.Status);
        Assert.Null(blocked.PathIndex);
        Assert.Equal(refused.Refusal, blocked.Reason);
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
        Assert.Equal(2, job.Coverage.Length);
        foreach (var (first, shifted) in job.Coverage[0].Operations.Zip(job.Coverage[1].Operations))
        {
            Assert.Equal(first.Id, shifted.Id);
            Assert.Equal(first.Requires, shifted.Requires);
            Assert.Equal(first.EntryZ + 32, shifted.EntryZ);
        }
        var second = job.Setups[1].Holes.Single(h => h.Name == "mountA");
        Assert.Equal((12d, 12d, 14d), (second.X, second.Y, second.EntryZ));
        Assert.Equal(37, job.Setups[1].ClearanceZ);
        foreach (var (first, shifted) in job.Setups[0].Paths.Zip(job.Setups[1].Paths))
        {
            Assert.Null(shifted.Refusal);
            Assert.Equal(first.Stages[0].Engagement!.Strategy, shifted.Stages[0].Engagement!.Strategy);
            Assert.Equal(first.Stages[0].Engagement!.Selected.RemovedVolume, shifted.Stages[0].Engagement!.Selected.RemovedVolume, 5);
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
    [InlineData("diameter: 6mm", "diameter: 6deg", true, "requires Length")]
    [InlineData("tool: Rougher", "tool: MountDrill", true, "end mill")]
    [InlineData("radial: 0.3", "radial: 2.0", true, "step-over")]
    [InlineData("finishing: Finish", "finishing: Bulk", false, "zero")]
    [InlineData("axis: +Z", "axis: -Z", false, "+Z")]
    [InlineData("tools: [Rougher, Finisher", "tools: [Finisher", false, "Rougher")]
    [InlineData("top: 32mm", "top: 14mm", false, "enclose")]
    [InlineData("clearance: 5mm", "clearance: 5mm extra: 4mm", false, "Unexpected")]
    [InlineData("target: Mount", "target: Missing", false, "Part")]
    [InlineData("diameter: 6mm", "diameter: 6mm diameter: 3mm", true, "more than once")]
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
        // A slot collision belongs to the setup mounting both tools.
        if (shop) Assert.EndsWith(reason == "slot" ? Source : "shop.firmament", diagnostic.SourceFile);
    }
}
