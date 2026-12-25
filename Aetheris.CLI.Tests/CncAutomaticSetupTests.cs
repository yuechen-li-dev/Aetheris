using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite", "Cnc")]
public sealed class CncAutomaticSetupTests : CncControllerFixture
{
    private static string Design(string path)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName,"Aetheris.slnx"))) root = root.Parent!;
        return File.ReadAllText(Path.Combine(root.FullName,"fixtures","Canonical",path+".firmament"));
    }

    private static string ReviewFolder()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName,"Aetheris.slnx"))) root = root.Parent!;
        var dir = Directory.CreateDirectory(Path.Combine(root.FullName,"artifacts","local","cnc-tests",Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(dir,"shop.firmament"),Design("CNC/shop"));
        return dir;
    }

    [Theory]
    [InlineData("Learn/01-plate",88,58,0,10,1)]
    [InlineData("Learn/05-checked-plate",48,38,0,10,1)]
    [InlineData("CNC/offset-tray",72,44,-4,6,2)]
    [InlineData("CNC/counterbored-plate",56,40,0,12,1)]
    [InlineData("Learn/03-machined-block",78,52,0,20,3)]
    [InlineData("PMI/showcase-bearing-mount",138,98,0,30,5)]
    public void AutomaticSetupSurvivesStockAndControllerReplay(string fixture,int width,int depth,int bottom,int top,int exits)
    {
        var part = Design(fixture);
        var setup = CncSetupProposal.Generate(part);
        Assert.Equal(new Blank(width,depth,bottom,top),setup.Blank);
        Assert.Equal(exits,setup.Exits);
        var dir = ReviewFolder();
        var root = Path.Combine(dir,"review.firmament");
        File.WriteAllText(Path.Combine(dir,"part.firmament"),part);
        File.WriteAllText(root,setup.Source);
        Run(0,"lock",root);
        var output = Path.Combine(dir,"review");
        var posted = Run(0,"build",root,"--post","linuxcnc","--output",output);
        Assert.True(posted.GetProperty("canPost").GetBoolean());
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"job.json")));
        var job = doc.RootElement;
        Assert.True(job.GetProperty("controller").GetProperty("stock").GetProperty("verified").GetBoolean());
        Assert.True(job.GetProperty("coverage")[0].GetProperty("complete").GetBoolean());
        Assert.Equal(exits,job.GetProperty("setups")[0].GetProperty("plateCycle").GetProperty("reliefs").GetArrayLength());
    }

    [Fact]
    public void AutomaticSetupFollowsParametersAndRejectsTightExits()
    {
        var source = Design("CNC/offset-tray");
        var wide = source.Replace("64mm","80mm").Replace("OffsetTray","Renamed");
        var setup = CncSetupProposal.Generate(wide);
        Assert.Equal(88,setup.Blank.Width);
        Assert.Contains("Firmament(\"part\").Renamed",setup.Source);
        Assert.Contains("[30mm, 10mm, 5mm,",setup.Source);
        Assert.Contains("roughing: Compact",setup.Source);
        Assert.Equal(setup.Source,CncSetupProposal.Generate(wide).Source);
        Assert.Contains("exit",Assert.Throws<InvalidDataException>(() =>
            CncSetupProposal.Generate(wide.Replace("span/2 - 10mm","span/2 - 3mm"))).Message);
        Assert.Contains("smaller end mill",Assert.Throws<InvalidDataException>(() =>
            CncSetupProposal.Generate(wide.Replace("radius: 3mm","radius: 2mm"))).Message);
    }

    [Fact]
    public void AutomaticSetupRejectsAmbiguousOrAbsentMatches()
    {
        var part = Design("CNC/counterbored-plate");
        var setup = CncSetupProposal.Generate(part);
        var dir = ReviewFolder();
        File.WriteAllText(Path.Combine(dir,"part.firmament"),part);
        var file = Path.Combine(dir,"review.firmament");
        // The shop already defines a second 6.6 mm drill. Give it a free slot.
        var shop = Path.Combine(dir,"shop.firmament");
        File.WriteAllText(shop,File.ReadAllText(shop).Replace("slot: 3","slot: 11"));
        foreach (var change in new[] { "", ", Shaft4, MountDrill" })
        {
            File.WriteAllText(file,setup.Source.Replace(", Shaft4",change));
            var result = FirmamentCncCompiler.Compile(file);
            Assert.True(result.IsSuccess,string.Join(" | ",result.Diagnostics.Select(d => d.Message)));
            Assert.False(result.Job!.Complete);
            Assert.Contains(result.Job.Setups.Single().Paths,p => p.Refusal?.Contains("exactly one") == true);
        }
    }

    [Fact]
    public void AutomaticSetupCanProfileStockWithNoHoles()
    {
        var part = Design("CNC/counterbored-plate").Split("Hole<")[0]+"} }";
        var setup = CncSetupProposal.Generate(part);
        Assert.Equal(0,setup.Exits);
        Assert.Single(setup.Tools);
        Assert.DoesNotContain("reliefs:", setup.Source);
        var dir = ReviewFolder();
        File.WriteAllText(Path.Combine(dir,"part.firmament"),part);
        var file = Path.Combine(dir,"review.firmament");
        File.WriteAllText(file,setup.Source);
        Run(0,"lock",file);
        Run(0,"build",file,"--post","linuxcnc","--output",Path.Combine(dir,"plain"));
    }
}
