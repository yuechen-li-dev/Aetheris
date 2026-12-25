using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite", "Cnc")]
public sealed class StockVerificationTests
{
    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName,"Aetheris.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static readonly string Root = FindRoot();
    private static string Source(string name) => Path.Combine(Root,"fixtures","Canonical","CNC",name+".firmament");
    private static CncJob Plate() => FirmamentCncCompiler.Compile(Source("plate-cycle")).Job!;
    private static CncJob Edit(CncJob job, Func<MotionEvent,MotionEvent> edit)
    {
        var s = job.Setups.Single();
        var program = s.Program!;
        return job with { Setups = [s with { Program = program with { Events = program.Events.Select(edit).ToArray() } }] };
    }

    [Fact]
    public void ProductionEventsVerifyAgainstFinalStepWithBoundedRemoval()
    {
        var job = FirmamentCncCompiler.Compile(Source("bearing-mount-production")).Job!;
        var v = StockVerification.Verify(job);
        Assert.True(v.Verified,JsonSerializer.Serialize(v.Findings));
        Assert.Equal(job.Setups.Single().Program!.Events.Length,v.Events);
        Assert.Equal(1_400_000,v.Columns);
        Assert.InRange(job.Removal.Blank.Volume-job.Removal.StepVolume,v.RemovalLower,v.RemovalUpper);
        Assert.Equal(v.Removed,v.Passes.Sum(p => p.Removed),6);
        Assert.Equal(22,v.Passes.Length);
        Assert.Contains(v.Passes,p => p.Stage=="Chamfer" && p.Removed>0);
        Assert.Contains(v.Passes,p => p.Stage=="BoreFinish" && p.Removed>0);
    }

    [Fact]
    public void InternallyConsistentWrongPlanCannotVerifyAgainstOriginalProduct()
    {
        var original = Plate();
        var directory = Directory.CreateDirectory(Path.Combine(Root,"artifacts","local","cnc-tests",Guid.NewGuid().ToString("N")));
        foreach (var name in new[] { "plate-cycle","counterbored-plate","shop" })
        {
            var path = Source(name);
            var text = File.ReadAllText(path).Replace("[6mm, -3mm]","[-6mm, -3mm]");
            File.WriteAllText(Path.Combine(directory.FullName,Path.GetFileName(path)),text);
        }
        var mirrored = FirmamentCncCompiler.Compile(Path.Combine(directory.FullName,"plate-cycle.firmament")).Job!;
        Assert.True(mirrored.Complete);
        Assert.Equal(original.Removal.StepVolume,mirrored.Removal.StepVolume,6);
        var result = StockVerification.Verify(mirrored with { Removal=original.Removal });
        Assert.Equal("Failed",result.Status);
        Assert.Equal(StockVerification.Verify(original).Removed,result.Removed,6);
        Assert.Contains(result.Findings,f => f.Code=="cnc-gouge" && f.Witness!.Value.XY.X<0);
        Assert.Contains(result.Findings,f => f.Code=="cnc-residual" && f.Witness!.Value.XY.X>0);
        Assert.DoesNotContain(result.Findings,f => f.Code is "cnc-motion" or "cnc-volume");
    }

    [Fact]
    public void OneCellRegistrationErrorCannotPassOnCenterSamplesAlone()
    {
        var job = Plate();
        var s = job.Setups.Single();
        // Every shifted sample still matches one of its original neighbors.
        // The swept bounds can extend beyond those neighbors near the rim.
        var shifted = s with { Origin = [0.1,0,s.Origin[2]] };
        var result = StockVerification.Verify(job with { Setups = [shifted] });
        Assert.Equal("Inconclusive",result.Status);
        Assert.Equal("cnc-unresolved",Assert.Single(result.Findings).Code);
        Assert.NotNull(result.Findings[0].Witness);
    }

    [Fact]
    public void TranslatingTheSeatRemovesEqualVolumeFromTheWrongMaterial()
    {
        var job=Plate();
        var good=StockVerification.Verify(job);
        Assert.True(good.Verified);
        static WorkPose Shift(WorkPose p) => p with { XY = p.XY with { X=p.XY.X+1 } };
        var altered=Edit(job,m => m.Stage=="Counterbore" && m.Mode!="State" ?
            m with { From=Shift(m.From), To=Shift(m.To) } : m);
        var bad=StockVerification.Verify(altered);
        Assert.False(bad.Verified);
        Assert.Equal(good.Removed,bad.Removed,6);
        Assert.Contains(bad.Findings,f => f.Code=="cnc-gouge" && f.Operation=="Seat/fixing" && f.Witness!=null);
        Assert.Contains(bad.Findings,f => f.Code=="cnc-residual");
    }

    [Theory]
    [InlineData(-6,"cnc-gouge")]
    [InlineData(-1,"cnc-residual")]
    public void ContinuousEditsAreCheckedAgainstTheProductEvenWhenTheyAlsoFailReplay(double z,string expected)
    {
        var v=StockVerification.Verify(Edit(Plate(),m => m.Kind=="Counterbore" ? m with { To=m.To with { Z=z } } :
            m.Stage=="Counterbore" && m.Kind=="Retract" ? m with { From=m.From with { Z=z } } : m));
        Assert.Equal("Failed",v.Status);
        Assert.Contains(v.Findings,f => f.Code==expected);
    }

    [Fact]
    public void VerifyUsesActualFixtureTravelAndToolGeometry()
    {
        var job=Plate();
        var s=job.Setups[0];
        void Reject(MillingSetup altered,string code)
        {
            var v=StockVerification.Verify(job with { Setups=[altered] });
            Assert.False(v.Verified);
            Assert.Contains(v.Findings,f=>f.Code==code);
        }
        Reject(s with { Travel=null },"cnc-inconclusive");
        Reject(s with { Travel=s.Travel! with { Min=new(new(-90,-70),-12) } },"cnc-travel");
        Reject(s with { PlateCycle=s.PlateCycle! with { Reliefs=[] } },"cnc-fixture");
        Reject(s with { Tools=s.Tools.Select(t=>t.Name=="MountDrill"?t with { Stickout=8 }:t).ToArray() },"cnc-holder");
        Reject(s with { Tools=s.Tools.Select(t=>t.Name=="MountDrill"?t with { Cutter=t.Cutter with { FluteLength=8 } }:t).ToArray() },"cnc-shank");
        Reject(Edit(job,m=>m.Kind=="Traverse"?m with { To=m.To with { Z=-2 } }:m).Setups[0],"cnc-rapid");
        Assert.Equal("Inconclusive",StockVerification.Verify(job,0.01).Status);
        Assert.Equal("Inconclusive",StockVerification.Verify(job with { Setups=[s,s] }).Status);
    }

    [Theory]
    [InlineData("plate-cycle",0)]
    [InlineData("bearing-mount",1)]
    public void StrictCommandRequiresStockEvidence(string source,int exit)
    {
        var output=new StringWriter();
        Assert.Equal(exit,CliRunner.Run(["validate",Source(source),"--require-verified","--json"],output,new StringWriter()));
        using var json=JsonDocument.Parse(output.ToString());
        var result=json.RootElement.GetProperty("firmamentV2Validation");
        Assert.Equal(exit==0,result.GetProperty("verification").GetProperty("verified").GetBoolean());
        Assert.False(result.GetProperty("canPost").GetBoolean());
    }
}
