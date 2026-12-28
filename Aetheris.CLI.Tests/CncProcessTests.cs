using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite", "Cnc")]
public sealed class CncProcessTests
{
    private static readonly string Root = FindRoot();
    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName,"Aetheris.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static string Source(string name) => Path.Combine(Root,"fixtures","Canonical","CNC",name+".firmament");

    private static string Plate(string before, string after)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Root,"artifacts","local","cnc-tests",Guid.NewGuid().ToString("N")));
        var changed = false;
        foreach (var name in new[] { "plate-cycle", "shop", "counterbored-plate" })
        {
            var source = File.ReadAllText(Source(name)).ReplaceLineEndings("\n");
            var edited = source.Replace(before,after);
            changed |= source != edited;
            File.WriteAllText(Path.Combine(dir.FullName,name+".firmament"),edited);
        }
        Assert.True(changed);
        return Path.Combine(dir.FullName,"plate-cycle.firmament");
    }

    [Fact]
    public void WholeMountRetainsJudgmentChoicesAndAllProcessEvents()
    {
        var job = FirmamentCncCompiler.Compile(Source("bearing-mount-production")).Job!;
        var setup = Assert.Single(job.Setups);
        var process = setup.Process!;
        Assert.True(process.Ready);
        Assert.Equal(13,process.ToolChanges);
        Assert.Equal(22,process.Passes.Length);
        Assert.Contains(process.Passes,p => p.Operation=="Island/hub" && p.Strategy=="ShortReturns");
        Assert.All(process.Passes,p => Assert.True(p.Eligible));
        var stream = setup.Program!.Events;
        Assert.Equal(2235,stream.Length);
        var timing = Assert.IsType<FeedEstimate>(process.Timing);
        Assert.Equal(141.49793,timing.FeedMinutes,5);
        Assert.Equal(3714.321,timing.RapidMm,3);
        Assert.Equal(62.31,timing.Passes.Single(p => p is { Operation:"Island/hub",Stage:"Floor" }).FeedMinutes,2);
        Assert.Equal(process.Passes.Select(p => (p.Operation,p.Stage,p.Tool)),
            timing.Passes.Select(p => (p.Operation,p.Stage,p.Tool)));
        Assert.Equal(process.Passes.Select(p => p.Recipe),stream.Where(m => m.Kind=="Begin").Select(m => m.Cutting?.Name));
        Assert.All(stream.Where(m => m.Kind=="ToolChange"),m => Assert.Equal(setup.Tools.Single(t=>t.Name==m.Tool).Slot,m.Slot));
        Assert.All(stream.Where(m => m.Mode!="Feed"),m => Assert.Null(m.FeedMmPerMin));
        Assert.All(stream.Where(m => m.Mode=="Feed"),m => Assert.True(m.FeedMmPerMin > 0));
        Assert.Contains(stream,m => m.Kind=="Ramp" && m.FeedMmPerMin==180);
        Assert.Contains(stream,m => m.Kind=="Drill" && m.FeedMmPerMin==240);
        Assert.Contains(stream,m => m.Kind=="Approach" && m.Tool=="MountDrill" && m.FeedMmPerMin==90);
        Assert.Contains(stream,m => m.Kind=="BoreFinish" && m.FeedMmPerMin==100);
        Assert.False(job.CanPost);
    }

    [Theory]
    [InlineData("axis: +Z\n    machine: ReviewMill","axis: +Z","cnc-machine")]
    [InlineData("cuttingData: DrillData","","cnc-cutting-data")]
    [InlineData("maxRpm: 10000","maxRpm: 5000","cnc-spindle")]
    [InlineData("maxSlot: 12","maxSlot: 3","cnc-slot")]
    [InlineData("maxFeedMmPerMin: 2000.0","maxFeedMmPerMin: 300.0","cnc-feed")]
    [InlineData("entryMmPerMin: 120.0","entryMmPerMin: 600.0","cnc-entry")]
    [InlineData("cutterDiameter: 6.6mm","cutterDiameter: 7mm","cnc-diameter")]
    [InlineData("maxSlot: 12\n    coolant: \"Flood\"","maxSlot: 12\n    coolant: \"Off\"","cnc-coolant")]
    [InlineData("material: \"6061-T6 aluminum\"\n    cutterDiameter","material: \"Other\"\n    cutterDiameter","cnc-material")]
    public void ProcessRefusalsKeepTheVerifiedGeometryReview(string before,string after,string code)
    {
        var source = Plate(before,after);
        string folder = Path.Combine(Path.GetDirectoryName(source)!,"review");
        var output = new StringWriter();
        Assert.Equal(1,CliRunner.Run(["build",source,"--require-planned","--output",folder,"--json"],output,new StringWriter()));
        using var result = JsonDocument.Parse(output.ToString());
        var root = result.RootElement;
        Assert.True(root.GetProperty("complete").GetBoolean());
        Assert.True(root.GetProperty("verification").GetProperty("verified").GetBoolean());
        Assert.False(root.GetProperty("planReady").GetBoolean());
        Assert.False(root.GetProperty("canPost").GetBoolean());
        Assert.Contains(root.GetProperty("diagnostics").EnumerateArray(),d => d.GetProperty("code").GetString()==code);
        Assert.True(File.Exists(Path.Combine(folder,"review.html")));
    }

    [Theory]
    [InlineData("feedMmPerMin: 480.0","feedMmPerMin: 0.0")]
    [InlineData("rpm: 3000","rpm: -100")]
    [InlineData("minRpm: 500","minRpm: 12000")]
    [InlineData("coolant: \"Flood\"","coolant: \"Unknown\"")]
    [InlineData("cuttingData: DrillData","cuttingData: ReviewMill")]
    public void MalformedInputsFailAtTheShopDeclaration(string before,string after)
    {
        var result = FirmamentCncCompiler.Compile(Plate(before,after));
        Assert.Null(result.Job);
        var error = Assert.Single(result.Diagnostics);
        Assert.EndsWith("shop.firmament",error.SourceFile);
        Assert.True(error.Line > 0);
    }

    [Fact]
    public void ReplayRejectsCorruptSettingsAndReorderedDependencies()
    {
        var job = FirmamentCncCompiler.Compile(Source("plate-cycle")).Job!;
        var s = job.Setups.Single();
        var coverage = job.Coverage.Single();
        var events = s.Program!.Events;
        string[] Replay(MotionEvent[] input) => MotionProgram.Replay(s,coverage,job.Removal.Blank,input);
        Assert.Empty(Replay(events));
        foreach (var kind in new[]{"ToolChange","Begin","Drill","Retract"})
        {
            var edited = events.ToArray();
            var index = Array.FindIndex(edited,m => m.Kind==kind);
            var m = edited[index];
            edited[index] = kind switch {
                "ToolChange" => m with { Slot = 99 },
                "Begin" => m with { Cutting = m.Cutting! with { Rpm = 100 } },
                _ => m with { FeedMmPerMin = 1 }
            };
            Assert.NotEmpty(Replay(edited));
        }
        var reversed = coverage with { Operations=coverage.Operations.Reverse().ToArray() };
        Assert.NotEmpty(MotionProgram.Replay(s,reversed,job.Removal.Blank,events));
        var wrong = s with { Tools=s.Tools.Select(t=>t.Name=="MountDrill" ? t with { Cutter=t.Cutter with { Kind="BoringTool" } } : t).ToArray() };
        Assert.Contains("Drill",Assert.Single(MotionProgram.Replay(wrong,coverage,job.Removal.Blank,events)));
    }

    [Fact]
    public void MissingShaftSettingsBlockTheSeatButKeepFacingReady()
    {
        var job = FirmamentCncCompiler.Compile(Plate("cuttingData: DrillData","")).Job!;
        var process = job.Setups.Single().Process!;
        Assert.Null(process.Timing);
        Assert.False(process.Ready);
        Assert.True(process.Passes[0].Ready);
        Assert.False(process.Passes[1].Eligible);
        Assert.True(process.Passes[2].Eligible);
        Assert.False(process.Passes[2].Ready);
        Assert.Equal("Shaft/fixing",Assert.Single(process.Passes[2].BlockedBy));
    }

    [Fact]
    public void IslandStudyRequiresAnIslandAndAKnownStrategy()
    {
        foreach (var mode in new[]{"Adaptive","Unknown"})
        {
            var file = Plate("axis: +Z","axis: +Z\n    islandClearing: \""+mode+"\"");
            var result = FirmamentCncCompiler.Compile(file);
            Assert.False(result.IsSuccess);
            Assert.Contains(result.Diagnostics,d => d.Message.Contains(mode=="Adaptive" ? "one circular island" : "Raster"));
        }
    }

    [Fact]
    public void SchedulingKeepsAnOptimalPlateAndRejectsUnknownPolicies()
    {
        var input = Plate("axis: +Z","axis: +Z\n    passOrder: \"MinimizeToolChanges\"");
        var job = FirmamentCncCompiler.Compile(input).Job!;
        var result = ToolPlanning.VerifyAndSelect(job);
        Assert.True(result.PlanReady);
        Assert.Contains("already optimal",result.Schedule!.Reason);
        Assert.Same(job.Setups[0].Program,result.Setups[0].Program);
        Assert.Null(result.Setups[0].ScheduledPasses);
        var invalid = FirmamentCncCompiler.Compile(Plate("axis: +Z","axis: +Z\n    passOrder: \"Reverse\""));
        Assert.False(invalid.IsSuccess);
        Assert.Contains(invalid.Diagnostics,d => d.Message.Contains("MinimizeToolChanges"));
    }

    [Fact, Trait("Category","Slow")]
    public void GroupingReordersOnlyWholePassesAndRechecksDependencies()
    {
        var source = FirmamentCncCompiler.Compile(Source("bearing-mount-production")).Job!;
        var before = source.Setups.Single() with { MinimizeToolChanges = true };
        var job = ToolPlanning.VerifyAndSelect(source with { Setups = [before] });
        var setup = job.Setups.Single();
        Assert.True(job.PlanReady);
        Assert.Null(job.Comparison);
        Assert.Null(job.Schedule!.Reason);
        Assert.Equal(13,job.Schedule.OriginalSelections);
        Assert.Equal(11,setup.Process!.ToolChanges);
        Assert.Equal(before.Process!.Timing!.FeedMinutes,setup.Process.Timing!.FeedMinutes,8);
        Assert.True(setup.Process.Timing.RapidMm < before.Process.Timing.RapidMm);
        var order = Assert.IsType<int[]>(setup.ScheduledPasses);
        var events = setup.Program!.Events;
        Assert.Equal(order.Select(i => before.Process.Passes[i]),setup.Process.Passes);
        Assert.Equal(setup.Process.Passes.Select(p => (p.Operation,p.Stage,p.Tool)),
            events.Where(e => e.Kind=="Begin").Select(e => (e.Operation!,e.Stage!,e.Tool!)));
        foreach (var pass in setup.Process.Passes)
        {
            bool Match(MotionEvent m) => m.Operation == pass.Operation && m.Stage == pass.Stage && m.Mode == "Feed";
            Assert.Equal(before.Program!.Events.Where(Match),events.Where(Match));
        }
        var coverage = source.Coverage.Single();
        Assert.Empty(MotionProgram.Replay(before,coverage,source.Removal.Blank,before.Program!.Events));
        string Reject(int[] edited) => Assert.Single(MotionProgram.Replay(setup with { ScheduledPasses = edited },
            coverage,job.Removal.Blank,events));
        int Position(string id,string kind) => Array.FindIndex(setup.Process.Passes,p => p.Operation==id && p.Stage==kind);
        int[] Swap(int a,int b)
        {
            var copy = order.ToArray();
            (copy[a],copy[b]) = (copy[b],copy[a]);
            return copy;
        }
        Assert.Contains("Complete Shaft/mountA",Reject(Swap(Position("Seat/mountA","Counterbore"),Position("Shaft/mountA","Drill"))));
        Assert.Contains("stage order",Reject(Swap(Position("Pocket/left","Wall"),Position("Pocket/left","Rough"))));
        Assert.Contains("starting pass",Reject(Swap(0,1)));
        Assert.Contains("once",Reject([..order[..^1],order[0]]));
        Assert.Contains("once",Reject([..order[..^1],-1]));
        Assert.Contains("once",Reject(order[..^1]));
    }

    [Fact]
    public void ReorderingTheMagazineDoesNotReorderThePlan()
    {
        var a = FirmamentCncCompiler.Compile(Source("plate-cycle")).Job!.Setups.Single();
        var b = FirmamentCncCompiler.Compile(Plate("[Rougher, Finisher, MountDrill, SeatTool]","[SeatTool, MountDrill, Finisher, Rougher]")).Job!.Setups.Single();
        Assert.Equal(a.Program!.Events,b.Program!.Events);
        Assert.Equal(JsonSerializer.Serialize(a.Process),JsonSerializer.Serialize(b.Process));
    }
}
