using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite", "Cnc")]
public sealed class ProfiledPlateTests
{
    private const string JobFile = "bearing-mount-production.firmament";
    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aetheris.slnx"))) dir = dir.Parent;
            return dir!.FullName;
        }
    }
    private static string Folder() => Path.Combine(Root, "artifacts", "local", "cnc-tests", Guid.NewGuid().ToString("N"));
    private static string Fixture => Path.Combine(Root,"fixtures","Canonical","CNC",JobFile);

    private static CncCompilation Variant(string before, string after)
    {
        var dir = Folder();
        Directory.CreateDirectory(Path.Combine(dir,"PMI"));
        Directory.CreateDirectory(Path.Combine(dir,"CNC"));
        const string model = "showcase-bearing-mount.firmament";
        File.Copy(Path.Combine(Root,"fixtures","Canonical","PMI",model),Path.Combine(dir,"PMI",model));
        File.Copy(Path.Combine(Path.GetDirectoryName(Fixture)!,"shop.firmament"), Path.Combine(dir,"CNC","shop.firmament"));
        var source = File.ReadAllText(Fixture);
        Assert.Contains(before,source);
        var path = Path.Combine(dir,"CNC",JobFile);
        File.WriteAllText(path,source.Replace(before,after));
        return FirmamentCncCompiler.Compile(path);
    }

    [Fact]
    public void ProductionMountReachesEveryOperationInOneSetup()
    {
        string dir = Folder();
        Assert.Equal(0,CliRunner.Run(["build",Fixture,"--output",dir,"--require-complete"],new StringWriter(),new StringWriter()));
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir,"job.json")));
        var root = json.RootElement;
        Assert.True(root.GetProperty("complete").GetBoolean());
        Assert.False(root.GetProperty("canPost").GetBoolean());
        var coverage = root.GetProperty("coverage")[0].Deserialize<SetupCoverage>(JsonSerializerOptions.Web)!;
        Assert.Equal((15,0,0),(coverage.Planned,coverage.Blocked,coverage.Missing));
        Assert.Equal(284787.35749,coverage.RequiredVolume,5);
        Assert.Equal(coverage.RequiredVolume,coverage.PathVolume,7);
        Assert.Equal(218.66666667,coverage.Operations.Single(o => o.Kind == "Chamfer").FinishVolume!.Value,7);
        var setup = Assert.Single(root.GetProperty("setups").EnumerateArray()).Deserialize<MillingSetup>(JsonSerializerOptions.Web)!;
        var run = setup.Program!;
        Assert.True(run.Ready);
        Assert.Empty(MotionProgram.Replay(setup,coverage,new(140,100,0,32),run.Events));
        var passes = run.Events.Where(e => e.Kind == "Begin").ToArray();
        Assert.Equal(22,passes.Length);
        Assert.Equal("Profile",passes[^2].Stage);
        Assert.Equal("Chamfer",passes[^1].Stage);
        Assert.All(coverage.Operations,op =>
        {
            int index = Array.FindIndex(passes,m => m.Operation == op.Id);
            Assert.True(index >= 0);
            Assert.All(op.Requires,p => Assert.True(Array.FindLastIndex(passes,m => m.Operation == p.Id) < index));
        });
        Assert.Equal(4,run.Events.Count(m => m.Kind == "Drill"));
        Assert.Equal(4,run.Events.Count(m => m.Kind == "Counterbore"));
        var pilot = Assert.Single(run.Events,m => m.Kind == "BoreRough");
        var finish = Assert.Single(run.Events,m => m.Kind == "BoreFinish");
        Assert.Equal("bore",pilot.Feature);
        Assert.Equal(-32.3-10.75/Math.Tan(59*Math.PI/180),pilot.To.Z,7);
        Assert.Equal(new WorkPose(new(0,0),-32.3),finish.To);
        Assert.Equal(5,setup.PlateCycle!.Reliefs.Length);
        var pmi = root.GetProperty("removal").GetProperty("inspection");
        Assert.Contains(pmi.GetProperty("holes").EnumerateArray(),h => h.GetProperty("tolerancePlus").GetDouble()==0.021);
        Assert.Contains(pmi.GetProperty("notes").EnumerateArray(),n => n.GetProperty("text").GetString()!.Contains("BORE Ra 0.8"));
    }

    [Fact]
    public void ToolEnvelopesFollowThePartAfterOriginChange()
    {
        var job = Variant("[0mm, 0mm, Billet.top]","[-70mm, -50mm, 0mm]").Job!;
        Assert.True(job.Complete);
        var setup = job.Setups.Single();
        Assert.Equal(new MillPoint(70,50),setup.PlateCycle!.Profile!.Support.Center);
        var outline = setup.Paths.Single(p => p.Kind == "Profile").Stages.Single();
        Assert.Equal(-0.3,outline.Depths[^1],7);
        Assert.Equal(6,outline.Offset);
        var contour = outline.Chains.Single();
        Assert.Equal(contour[0].Start,contour[^1].End);
        Assert.Equal(440+Math.Tau*6,contour.Sum(m => m.Length),7);
        Assert.Equal(4,contour.Count(m => m.Sweep == Math.PI/2));
        Assert.Equal(-1,contour.Min(m => m.Start.X),7);
        Assert.Equal(101,contour.Max(m => m.Start.Y),7);
        var bevel = setup.Paths.Single(p => p.Kind == "Chamfer").Stages.Single();
        // At Z14 the cone reaches 1 mm into the plate. At Z13 it just touches the wall.
        double Reach(double z) => 1 + z - bevel.Depths.Single() - bevel.Offset;
        Assert.Equal(1,Reach(14),7);
        Assert.Equal(0,Reach(13),7);
        var changed = setup.Program!.Events.ToArray();
        var cycle = setup.PlateCycle;
        var process = cycle.Profile;
        var displaced = setup with { PlateCycle = cycle with { Profile = process with {
            Support = process.Support with { Center = new(0,0) } } } };
        Assert.Contains("pad",Assert.Single(MotionProgram.Replay(displaced,job.Coverage[0],job.Removal.Blank,changed)));
        int i = Array.FindIndex(changed,m => m.Stage == "Profile" && m.Kind == "Arc");
        changed[i] = changed[i] with { Sweep = changed[i].Sweep - Math.Tau };
        Assert.Contains("perimeter",Assert.Single(MotionProgram.Replay(setup,job.Coverage[0],job.Removal.Blank,changed)));
    }

    [Theory]
    [InlineData("width: 120mm","width: 132mm","Profile/stock","bonded pad")]
    [InlineData("26mm, 10mm","26mm, 6mm","Shaft/bore","relief floor")]
    [InlineData("26mm, 10mm","21.8mm, 10mm","Shaft/bore","backing plate")]
    [InlineData("[53mm, 33mm, 10mm","[51mm, 33mm, 10mm","Shaft/mountC","backing plate")]
    [InlineData("stickout: 36mm","stickout: 26mm","Profile/stock","holder")]
    [InlineData("fluteLength: 22mm","fluteLength: 14mm","Profile/stock","flutes")]
    [InlineData("stickout: 30mm","stickout: 19mm","Seat/mountA","holder")]
    [InlineData("diameter: 21.5mm","diameter: 21mm","Shaft/bore","diameter")]
    [InlineData("diameter: 12mm","diameter: 7mm","Profile/stock","corners")]
    [InlineData("diameter: 10mm","diameter: 4mm","finish/perimeterBreak","taper")]
    [InlineData("PilotTool, BoreTool, SeatTool","PilotTool, SeatTool","Shaft/bore","Mount BoreTool")]
    public void InfeasibleProcessDoesNotGetPathCredit(string before,string after,string id,string reason)
    {
        var result = Variant(before,after);
        Assert.True(result.IsSuccess,string.Join(" | ",result.Diagnostics.Select(d => d.Message)));
        var job = result.Job!;
        Assert.False(job.Complete);
        var blocked = job.Coverage.Single().Operations.Single(op => op.Id == id);
        Assert.Equal("Blocked",blocked.Status);
        Assert.Null(blocked.PathIndex);
        Assert.Contains(reason,blocked.Reason);
        Assert.False(job.Setups[0].Program!.Ready);
    }

    [Theory]
    [InlineData("support: Nest","","support")]
    [InlineData("support: Nest","support: Billet","BondedPad")]
    [InlineData("26mm, 10mm","26mm, 16mm","relief")]
    [InlineData("pointAngle: 90deg","pointAngle: 120deg","90 degree")]
    public void MissingOrAmbiguousFixtureAndToolGeometryRejectAtBinding(string before,string after,string reason)
    {
        var result = Variant(before,after);
        Assert.Null(result.Job);
        Assert.Contains(result.Diagnostics,d => d.Message.Contains(reason,StringComparison.OrdinalIgnoreCase));
    }
}
