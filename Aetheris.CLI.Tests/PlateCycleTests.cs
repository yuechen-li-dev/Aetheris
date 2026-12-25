using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite", "Cnc")]
public sealed class PlateCycleTests
{
    private static readonly string Root = FindRoot();
    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aetheris.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }
    private static string Fixture => Path.Combine(Root, "fixtures", "Canonical", "CNC");
    private const string FileName = "plate-cycle.firmament";
    private static string Folder() => Path.Combine(Root, "artifacts", "local", "cnc-tests", Guid.NewGuid().ToString("N"));

    private static CncJob Compile(string? before = null, string? after = null)
    {
        var file = Path.Combine(Fixture,FileName);
        if (before != null)
        {
            var dir = Folder();
            Directory.CreateDirectory(dir);
            foreach (var name in new[] { "counterbored-plate.firmament", "shop.firmament" })
                File.Copy(Path.Combine(Fixture,name), Path.Combine(dir,name));
            var source = File.ReadAllText(file);
            Assert.Contains(before,source);
            file = Path.Combine(dir,FileName);
            File.WriteAllText(file,source.Replace(before,after));
        }
        var result = FirmamentCncCompiler.Compile(file);
        Assert.True(result.IsSuccess, string.Join(" | ",result.Diagnostics.Select(d => d.Message)));
        return result.Job!;
    }

    [Fact]
    public void StrictBuildWritesOneOrderedPlateReplay()
    {
        var dir = Folder();
        Assert.Equal(0,CliRunner.Run(["build",Path.Combine(Fixture,FileName),"--require-complete","--output",dir],
            new StringWriter(),new StringWriter()));
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir,"job.json")));
        Assert.True(file.RootElement.GetProperty("complete").GetBoolean());
        Assert.False(file.RootElement.GetProperty("canPost").GetBoolean());
        var program = file.RootElement.GetProperty("setups")[0].GetProperty("program");
        Assert.True(program.GetProperty("ready").GetBoolean());
        var events = program.GetProperty("events").Deserialize<MotionEvent[]>(JsonSerializerOptions.Web)!;
        var job = Compile();
        var setup = Assert.Single(job.Setups);
        Assert.Equal(setup.Program!.Events,events);
        Assert.Empty(MotionProgram.Replay(setup,job.Coverage.Single(),job.Removal.Blank,events));
        Assert.Equal(new[] { "face/top", "Shaft/fixing", "Seat/fixing" }, events.Where(e => e.Kind == "Begin").Select(e => e.Operation));
        Assert.Equal(new[] { "Finisher", "MountDrill", "SeatTool" }, events.Where(e => e.Kind == "ToolChange").Select(e => e.Tool));
        Assert.All(events.Where(e => e.Kind == "ToolChange"), e => Assert.Equal(5,e.From.Z));
        var drill = Assert.Single(events, e => e.Kind == "Drill");
        Assert.Equal(new WorkPose(new(6,-3),-1),drill.From);
        Assert.Equal(-11.3-3.3/Math.Tan(59*Math.PI/180),drill.To.Z,8);
        Assert.Equal(new WorkPose(new(6,-3),-5),Assert.Single(events,e => e.Kind == "Counterbore").To);
        Assert.Equal(48*32+Math.PI*(3.3*3.3*6+5.5*5.5*4),job.Coverage.Single().PathVolume,7);
        Assert.Equal(5,events[^1].To.Z);
    }

    [Theory]
    [InlineData("MountDrill, SeatTool]", "MountDrill]", "Seat/fixing", "Mount SeatTool")]
    [InlineData("MountDrill, SeatTool]", "SeatTool]", "Shaft/fixing", "Mount MountDrill")]
    [InlineData("exitDepth: 5mm", "exitDepth: 2mm", "Shaft/fixing", "tip")]
    [InlineData("exitCenter: [6mm", "exitCenter: [-6mm", "Shaft/fixing", "backing plate")]
    [InlineData("exitDiameter: 12mm", "exitDiameter: 6.6mm", "Shaft/fixing", "backing plate")]
    [InlineData("diameter: 11mm", "diameter: 10mm", "Seat/fixing", "diameter")]
    public void RefusesIncompatibleCycle(string before, string after, string id, string reason)
    {
        var job = Compile(before,after);
        Assert.False(job.Complete);
        Assert.False(job.Setups[0].Program!.Ready);
        var op = Assert.Single(job.Coverage[0].Operations,o => o.Id == id);
        Assert.Equal("Blocked",op.Status);
        Assert.Contains(reason,op.Reason);
        Assert.Null(op.PathIndex);
        if (id == "Shaft/fixing")
            Assert.Contains(id,job.Coverage[0].Operations.Single(o => o.Kind == "Seat").BlockedBy);
    }

    [Fact]
    public void ReplayDetectsRemovedFacingAndWrongSeatEvenWhenTheMotionIsContinuous()
    {
        var job = Compile();
        var setup = job.Setups.Single();
        var events = setup.Program!.Events;
        string[] Check(MotionEvent[] input) => MotionProgram.Replay(setup,job.Coverage.Single(),job.Removal.Blank,input);
        Assert.NotEmpty(Check(events.Where(e => e.Operation != "face/top").ToArray()));
        var bad = events.ToArray();
        int seat = Array.FindIndex(bad,e => e.Kind == "Counterbore");
        var wrong = bad[seat].To with { Z = -4.5 };
        bad[seat] = bad[seat] with { To = wrong };
        bad[seat+1] = bad[seat+1] with { From = wrong };
        Assert.Contains("seat depth",Assert.Single(Check(bad)));
        var rapid = events.ToArray();
        int transfer = Array.FindIndex(rapid,e => e.Kind == "Traverse");
        rapid[transfer] = rapid[transfer] with { To = rapid[transfer].To with { Z = 0 } };
        Assert.Contains("rapid",Assert.Single(Check(rapid)));
        Assert.NotEmpty(Check(events[..^1]));
    }

    [Fact]
    public void MultipleFacingLevelsAndAnOffsetFramePreserveTheTargets()
    {
        var deep = Compile("top: 11mm","top: 15mm");
        Assert.True(deep.Complete);
        Assert.Equal(new double[] {-2,-4,-5},deep.Setups[0].Paths[0].Stages.Single().Depths);
        var moved = Compile("[0mm, 0mm, Blank.top]", "[-24mm, -16mm, 0mm]");
        Assert.True(moved.Complete);
        Assert.Equal(new WorkPose(new(30,13),6), moved.Setups[0].Program!.Events.Single(e => e.Kind == "Counterbore").To);
        var faced = Compile("top: 11mm","top: 10mm");
        Assert.True(faced.Complete);
        Assert.Equal(2,faced.Coverage[0].Planned);
    }

    [Fact]
    public void ExistingMountPreservesItsArcsRampsAndCoverageRefusal()
    {
        var job = FirmamentCncCompiler.Compile(Path.Combine(Fixture,"bearing-mount.firmament")).Job!;
        var s = job.Setups.Single();
        Assert.False(s.Program!.Ready);
        Assert.Empty(s.Program.Errors);
        Assert.Contains(s.Program.Events,e => e.Kind == "Ramp");
        Assert.Contains(s.Program.Events,e => e.Kind == "Arc" && e.Center != null && e.Sweep != 0);
        Assert.Equal(s.Paths.Sum(p => p.Stages.Sum(t => t.TravelLength)),s.Program.Events.Sum(e => e.Length),6);
    }
}
