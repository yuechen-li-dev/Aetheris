using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite","Cnc")]
public sealed class CncViseTests : CncControllerFixture
{
    private static string Folder()
    {
        var dir = Path.GetDirectoryName(Job())!;
        var plate = Path.Combine(AppContext.BaseDirectory,"../../../../fixtures/Canonical/CNC/step-drill-plate.firmament");
        File.Copy(plate,Path.Combine(dir,"part.firmament"));
        return dir;
    }

    private static string Draft(string dir,string before = "",string after = "")
    {
        var part = File.ReadAllText(Path.Combine(dir,"part.firmament"));
        var job = CncSetupProposal.Generate(part,new Dictionary<string,string>(),useVise:true);
        var shop = Path.Combine(dir,"shop.firmament");
        if (before.Length > 0) File.WriteAllText(shop,File.ReadAllText(shop).Replace(before,after));
        var path = Path.Combine(dir,"review.firmament");
        File.WriteAllText(path,job.Source);
        return path;
    }

    [Fact]
    public void StepPostCarriesBothJawSolidsAndOnlyTheAffectedSeatChanges()
    {
        var dir = Folder();
        var source = File.ReadAllText(Path.Combine(dir,"part.firmament"));
        var plate = Path.Combine(dir,"in.step");
        var revised = source.Replace("-20mm, 5mm","-20mm, 11mm");
        File.WriteAllText(plate,FirmamentBuildAndExport.CompileSource(revised).Value.StepText);
        var result = Run(0,"cnc-setup",plate,"--vise","--shop",Path.Combine(dir,"shop.firmament"),"--output",Path.Combine(dir,"vise"));
        var root = result.GetProperty("job").GetString()!;
        Run(0,"lock",root);
        var output = Path.Combine(dir,"post");
        var post = Run(0,"build",root,"--post","linuxcnc","--output",output);
        Assert.True(post.GetProperty("controller").GetProperty("stock").GetProperty("verified").GetBoolean());
        var job = FirmamentCncCompiler.Compile(root).Job!;
        Assert.Equal(64,job.Removal.Blank.Width);
        Assert.DoesNotContain(job.Coverage.Single().Operations,o => o.Kind == "Profile");
        var vise = job.Setups.Single().PlateCycle!.Vise!;
        Assert.Equal(3,vise.Fixed.Seat,6);
        Assert.Equal(6,vise.Moving.Seat,6);
        Assert.Equal(67,vise.Opening,6);
        Assert.NotNull(vise.Fixed.LimitingHole);
        Assert.Null(vise.Moving.LimitingHole);
        foreach (var jaw in new[] { vise.Fixed,vise.Moving })
        {
            Assert.Equal(jaw.Source,File.ReadAllText(Path.Combine(output,jaw.Name+".firmament")));
            var body = Aetheris.Kernel.Core.Step242.Step242Importer.ImportBody(File.ReadAllText(Path.Combine(output,jaw.Name+".step")));
            Assert.True(body.IsSuccess);
            Assert.True(Aetheris.Kernel.Core.Brep.Verification.BrepMassProperties.TryEvaluateExactVolume(body.Value,out var mass));
            Assert.Equal(80*(20*18-jaw.Seat*4),mass.AbsoluteVolume,5);
        }
    }

    [Theory]
    [InlineData("cutter","grip: 4mm","grip: 9.8mm","MovingJaw wall")]
    [InlineData("shank","carrierHeight: 14mm","carrierHeight: 47mm","Moving carrier")]
    [InlineData("holder","carrierHeight: 14mm","carrierHeight: 61mm","Moving carrier")]
    public void UnsafeAssemblyStopsAtFirstApproachWithoutWritingCode(string component,string before,string after,string obstacle)
    {
        var dir = Folder();
        var file = Draft(dir,before,after);
        if (component == "shank")
            File.WriteAllText(file,File.ReadAllText(file).Replace("stickout: 36mm","stickout: 36mm; shankDiameter: 30mm"));
        Run(0,"lock",file);
        var output = Path.Combine(dir,"rejected");
        var result = Run(1,"build",file,"--post","linuxcnc","--output",output);
        Assert.False(result.GetProperty("canPost").GetBoolean());
        var issue = Assert.Single(result.GetProperty("verification").GetProperty("findings").EnumerateArray());
        Assert.Equal("cnc-vise-"+component,issue.GetProperty("code").GetString());
        var hit = issue.GetProperty("fixtureContact");
        Assert.Equal(obstacle,hit.GetProperty("obstacle").GetString());
        Assert.Equal("Outside",hit.GetProperty("move").GetString());
        Assert.InRange(hit.GetProperty("fraction").GetDouble(),0.01,0.99);
        Assert.Contains("Show first clearance failure",File.ReadAllText(Path.Combine(output,"review.html")));
        Assert.False(File.Exists(Path.Combine(output,"program.ngc")));
    }

    [Theory]
    [InlineData("maxOpening: 145mm","maxOpening: 60mm","opening")]
    [InlineData("minimumWall: 5mm","minimumWall: 16mm","minimumWall")]
    [InlineData("minimumGrip: 2mm","minimumGrip: 5mm","minimumGrip")]
    public void PhysicalLimitsAreShopDecisions(string from,string to,string diagnostic)
    {
        var result = FirmamentCncCompiler.Compile(Draft(Folder(),from,to));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics,d => d.Message.Contains(diagnostic,StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DrillThroughTheGapStillHasToClearTheBed()
    {
        var file = Draft(Folder());
        File.WriteAllText(file,File.ReadAllText(file).Replace("breakthrough: 0.3mm","breakthrough: 14mm"));
        var job = FirmamentCncCompiler.Compile(file).Job!;
        var check = StockVerification.Verify(job);
        Assert.False(check.Verified);
        var hit = Assert.Single(check.Findings).FixtureContact!;
        Assert.Equal("cutter",hit.Component);
        Assert.Equal("Vise bed",hit.Obstacle);
        Assert.Equal(-25.5,hit.Position.Z,4); // -12 underside, 14 below the seat, 0.5 clearance
    }

    [Fact]
    public void RefusesDrillingAwayMinimumSupportAndProfilingThroughGrip()
    {
        var dir = Folder();
        var path = Path.Combine(dir,"part.firmament");
        File.WriteAllText(path,File.ReadAllText(path).Replace("-20mm, 5mm","-20mm, 12.5mm"));
        var result = FirmamentCncCompiler.Compile(Draft(dir));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics,d => d.Message.Contains("mounting exits into the FixedJaw support"));

        var job = Draft(Folder());
        File.WriteAllText(job,File.ReadAllText(job).Replace("width: 64mm","width: 72mm").Replace("depth: 36mm","depth: 44mm"));
        result = FirmamentCncCompiler.Compile(job);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics,d => d.Message.Contains("Profiling would remove the jaw contact"));
    }

    [Fact]
    public void ClearanceIncludesInteriorOfRapidsArcsAndRetractsAndRespectsWorkOffset()
    {
        var file = Draft(Folder());
        File.WriteAllText(file,File.ReadAllText(file).Replace("0mm, 0mm, Billet.top","3mm, -4mm, Billet.top"));
        var job = FirmamentCncCompiler.Compile(file).Job!;
        Assert.True(StockVerification.Verify(job).Verified);
        var s = job.Setups.Single();
        var vise = s.PlateCycle!.Vise!;
        Assert.Equal(22,vise.Fixed.Wall.Y0);
        var tool = s.Tools.Single(t => t.Name == "ProfileTool");
        var z = vise.Fixed.Wall.Z1;
        var traverse = new MotionEvent("Traverse","Rapid",null,null,tool.Name,null,new(new(-60,24),z),new(new(60,24),z));
        Assert.Equal("FixedJaw wall",ViseClearance.First(vise,traverse,tool)!.Obstacle);
        MotionEvent Parallel(double y) => traverse with { From = new(new(-60,y),z), To = new(new(60,y),z) };
        // 6 mm tool radius and 0.5 mm required gap. Equality is a refusal.
        Assert.NotNull(ViseClearance.First(vise,Parallel(15.5),tool));
        Assert.Null(ViseClearance.First(vise,Parallel(15.4999),tool));
        var arc = traverse with { From = new(new(-22,0),z),To = new(new(22,0),z),Center = new(0,0),Sweep = -Math.PI,Mode = "Feed" };
        Assert.Equal("FixedJaw wall",ViseClearance.First(vise,arc,tool)!.Obstacle);
        Assert.Null(ViseClearance.First(vise,arc with { From = new(new(-22,0),z+1), To = new(new(22,0),z+1) },tool));
        var retract = traverse with { Kind="Retract",From = new(new(0,-4),z-5),To = new(new(0,-4),z+10) };
        Assert.Equal("MovingJaw support",ViseClearance.First(vise,retract,tool)!.Obstacle);
    }
}
