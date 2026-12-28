using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite","Cnc")]
public sealed class CncFlipTests : CncControllerFixture
{
    private static string Draft(string before="",string after="")
    {
        var dir=Path.GetDirectoryName(Job())!;
        var part=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"../../../../fixtures/Canonical/CNC/step-drill-plate.firmament"));
        if (before.Length>0) part=part.Replace(before,after);
        var plate=Path.Combine(dir,"input.step");
        File.WriteAllText(plate,FirmamentBuildAndExport.CompileSource(part).Value.StepText);
        var result=Run(0,"cnc-setup",plate,"--flip","--shop",Path.Combine(dir,"shop.firmament"),"--output",Path.Combine(dir,"flip"));
        return result.GetProperty("job").GetString()!;
    }

    [Fact]
    public void BackSkimExcludesActualEmptyColumnsAndPostingRequiresBothFilesInOrder()
    {
        var root=Draft();
        var job=FirmamentCncCompiler.Compile(root).Job!;
        var front=job.Setups[0];
        var back=job.Setups[1];
        Assert.Equal(2,front.Holes.Length);
        Assert.Equal(-5,Assert.Single(back.Holes).Y);
        Assert.Equal(5,back.Transfer!.DatumXY.Y);
        Assert.Equal(job.Removal.RemovalVolume,job.Coverage.Sum(c=>c.PathVolume),6);
        Assert.Equal(7,job.Coverage.SelectMany(c=>c.Operations).Select(o=>o.Id).Distinct().Count());

        var verified=ToolPlanning.VerifyAndSelect(job);
        var v=verified.Verification!;
        Assert.True(verified.PlanReady,string.Join(" ",v.Findings.Select(f=>f.Message)));
        var handoff=v.Transfer!;
        Assert.Equal(front.Program!.Events.Length,handoff.FirstEvents);
        Assert.Equal(handoff.ThroughColumns,handoff.ThroughRuns.Sum(r=>r.Count));
        Assert.Equal(job.Removal.Blank.Volume,handoff.RemainingVolume+handoff.FirstRemoved,5);
        var skim=v.Passes.Single(p=>p.Operation=="face/bottom");
        Assert.Equal((v.Columns-handoff.ThroughColumns)*v.Pitch*v.Pitch,skim.Removed,5);
        Assert.InRange(64*36-skim.Removed,56,57);
        Assert.InRange(job.Removal.Blank.Volume-job.Removal.StepVolume,v.RemovalLower,v.RemovalUpper);
        Assert.False(StockVerification.Verify(job with { Setups=[back],Coverage=[job.Coverage[1]] }).Verified);

        Run(0,"lock",root);
        var output=Path.Combine(Path.GetDirectoryName(root)!,"posted");
        var post=Run(0,"build",root,"--post","linuxcnc","--output",output);
        Assert.True(post.GetProperty("canPost").GetBoolean());
        var a=File.ReadAllBytes(Path.Combine(output,"op10.ngc"));
        var b=File.ReadAllBytes(Path.Combine(output,"op20.ngc"));
        Assert.False(File.Exists(Path.Combine(output,"program.ngc")));
        Assert.Equal(4,Directory.GetFiles(output,"*.step").Length);
        Assert.True(ControllerReplay.ReviewPair(verified,a,b,out _).CanPost);
        Assert.False(ControllerReplay.ReviewPair(verified,b,a,out _).CanPost);
        Assert.False(ControllerReplay.ReviewPair(verified,a,b[..^5],out _).CanPost);
        Run(0,"validate",root,"--replay-nc",output);
    }

    [Fact]
    public void EqualVolumeCannotHideAReversedBackHole()
    {
        var original=FirmamentCncCompiler.Compile(Draft()).Job!;
        var revised=FirmamentCncCompiler.Compile(Draft("[-20mm, 5mm]","[-20mm, -5mm]")).Job!;
        Assert.Equal(original.Removal.StepVolume,revised.Removal.StepVolume,6);
        Assert.True(StockVerification.Verify(revised).Verified);
        // Keep the internally consistent motion and coverage, but compare them
        // to a revision with the back drill mirrored across the centerline.
        var stale=StockVerification.Verify(original with { Removal=revised.Removal });
        Assert.False(stale.Verified);
        Assert.Contains(stale.Findings,f=>f.Code=="cnc-gouge");
        Assert.Contains(stale.Findings,f=>f.Code=="cnc-residual");
    }

    [Theory]
    [InlineData("datumXY: [0mm, 5mm]","datumXY: [0mm, -5mm]","registration")]
    [InlineData("flipAxis: +X","flipAxis: +Y","180 degrees")]
    [InlineData("Billet.bottom","Billet.top","Re-zero")]
    [InlineData("[Op10, Op20]","[Op20, Op10]","original setup first")]
    public void RejectsWrongRegistration(string before,string after,string error)
    {
        var root=Draft();
        File.WriteAllText(root,File.ReadAllText(root).Replace(before,after));
        var result=FirmamentCncCompiler.Compile(root);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics,d=>d.Message.Contains(error));
    }

    [Fact]
    public void RecessesBecomeSupportConstraintsOnTheOppositeJaw()
    {
        var job=FirmamentCncCompiler.Compile(Draft("[20mm, 5mm]","[20mm, 8mm]")).Job!;
        Assert.Equal(6,job.Setups[0].PlateCycle!.Vise!.Fixed.Seat);
        Assert.Equal(3,job.Setups[1].PlateCycle!.Vise!.Moving.Seat,5);
        Assert.True(StockVerification.Verify(job).Verified);
        var back=job.Setups[1];
        var cycle=back.PlateCycle!;
        var vise=cycle.Vise!;
        // A stale long ledge runs into the cut recess even though the smaller shaft clears it.
        var stale=vise.Moving with { Support=vise.Moving.Support with { Y1=-12 } };
        var wrong=back with { PlateCycle=cycle with { Vise=vise with { Moving=stale } } };
        var result=StockVerification.Verify(job with { Setups=[job.Setups[0],wrong] });
        Assert.Equal("cnc-reseat",Assert.Single(result.Findings).Code);
        var impossible=FirmamentCncCompiler.Compile(Draft("[20mm, 5mm]","[20mm, 10mm]"));
        Assert.Contains(impossible.Diagnostics,d=>d.Message.Contains("MovingJaw support"));
    }

    [Theory]
    [InlineData("grip: 4mm","grip: 9.8mm","cutter")]
    [InlineData("carrierHeight: 14mm","carrierHeight: 46mm","shank")]
    [InlineData("carrierHeight: 14mm","carrierHeight: 60mm","holder")]
    public void BackSideFailureBlocksBothPrograms(string before,string after,string component)
    {
        var root=Draft();
        var dir=Path.GetDirectoryName(root)!;
        var shop=Path.Combine(dir,"shop.firmament");
        var catalog=File.ReadAllText(shop);
        var vise=catalog[catalog.IndexOf("Instance ReviewVise",StringComparison.Ordinal)..].Split('}')[0]+"}";
        File.AppendAllText(shop,"\n"+vise.Replace("ReviewVise","BackVise").Replace(before,after)+"\n");
        var source=File.ReadAllText(root);
        var cycle=source[source.IndexOf("Instance Cycle:",StringComparison.Ordinal)..].Split('}')[0]+"}";
        var split=source.IndexOf("Instance Op20:",StringComparison.Ordinal);
        source=source[..split]+cycle.Replace("Instance Cycle:","Instance BackCycle:").Replace("ReviewVise","BackVise")+"\n"+
            source[split..].Replace("plateCycle: Cycle","plateCycle: BackCycle");
        if (component=="shank") source=source.Replace("stickout: 36mm","stickout: 36mm; shankDiameter: 30mm");
        File.WriteAllText(root,source);
        Run(0,"lock",root);
        var output=Path.Combine(dir,"rejected");
        var refusal=Run(1,"build",root,"--post","linuxcnc","--output",output);
        var v=refusal.GetProperty("verification");
        Assert.Equal("Op20",v.GetProperty("failedSetup").GetString());
        Assert.Equal("cnc-vise-"+component,v.GetProperty("findings")[0].GetProperty("code").GetString());
        Assert.Empty(Directory.GetFiles(output,"*.ngc"));
    }
}
