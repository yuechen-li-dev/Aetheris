using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite", "Cnc")]
public sealed class CncAutomaticSetupTests : CncControllerFixture
{
    [Fact]
    public void ReuseChecksPhysicalShouldersAndRejectsChangedPackage()
    {
        var dir=ReviewFolder();
        string shop=Path.Combine(dir,"shop.firmament"),prior=Path.Combine(dir,"prior"),old=Path.Combine(dir,"old.step");
        var model=Design("CNC/contour-stock");
        File.WriteAllText(old,ExportPlate(model));
        Run(0,"cnc-jaws",old,"--shop",shop,"--profile","Production","--output",prior,"--mount","ReviewMount");
        JsonElement Review(string name,string source,int expected=0)
        {
            string path=Path.Combine(dir,name+".step"),folder=Path.Combine(dir,name);
            File.WriteAllText(path,ExportPlate(source));
            var result=Run(expected,"cnc-jaws",path,"--shop",shop,"--profile","Production","--output",folder,
                "--mount","ReviewMount","--turn","preform","--reuse-from",prior,old);
            if(expected!=0){Assert.False(Directory.Exists(folder));return result;}
            Assert.False(File.Exists(Path.Combine(folder,"mounted","program.ngc")));
            using var receipt=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"reuse.json")));
            var review=receipt.RootElement.GetProperty("review");
            Assert.Equal(name,review.GetProperty("decision").GetString());
            Assert.All(review.GetProperty("jaws").EnumerateArray(),j=>{
                Assert.True(j.GetProperty("supportedSeatMm2").GetDouble()>0);
                Assert.True(j.GetProperty("contactMm2").GetDouble()>0);
            });
            return review.Clone();
        }
        var keep=Review("Keep",model.Replace("center: [3mm, 2mm]; diameter","center: [4mm, 2mm]; diameter"));
        Assert.Equal(0,keep.GetProperty("reuseFeedMinutes").GetDouble());
        var cut=Review("Recut",model.Replace("radius: 4mm","radius: 3.5mm"));
        Assert.True(cut.GetProperty("newFeedMinutes").GetDouble()>0);
        Assert.Equal(cut.GetProperty("newFeedMinutes").GetDouble(),cut.GetProperty("reuseFeedMinutes").GetDouble());
        Assert.True(cut.GetProperty("jaws")[0].GetProperty("recutVolumeMm3").GetDouble()>0);
        var loss=Review("Replace",model.Replace("radius: 4mm","radius: 4.5mm"));
        Assert.True(loss.GetProperty("jaws")[1].GetProperty("missingMm").GetDouble()>0);
        File.AppendAllText(Path.Combine(prior,"mounted","MovingJaw.step"),"changed");
        Assert.Contains("MovingJaw",Review("damaged",model,1).GetProperty("message").GetString());
    }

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

    [Fact]
    public void RoundShouldersCompileAndPostBothHandedBlanksFromTheEditableModels()
    {
        var dir=ReviewFolder();
        var asset=Path.Combine(dir,"input.step");
        var shop=Path.Combine(dir,"shop.firmament");
        var output=Path.Combine(dir,"pair");
        string Stock(int r)=>ExportPlate(Design("CNC/contour-stock").Replace("radius: 4mm",$"radius: {r}mm"));
        JsonElement Generate(int expected)=>Run(expected,"cnc-jaws",asset,"--shop",shop,"--profile","Production","--output",output);
        File.WriteAllText(asset,Stock(2));
        Assert.Contains("smaller",Generate(1).GetProperty("message").GetString());
        Assert.False(Directory.Exists(output));
        File.WriteAllText(asset,Stock(4));
        File.WriteAllText(shop,Design("CNC/shop").Replace("jawWidth: 80mm","jawWidth: 60mm"));
        Assert.Contains("wider",Generate(1).GetProperty("message").GetString());
        File.WriteAllText(shop,Design("CNC/shop"));
        File.WriteAllText(asset,ExportPlate(Design("CNC/contour-stock").Replace("[3mm, 2mm]; diameter","[3mm, 16mm]; diameter")));
        Assert.Contains("bore",Generate(1).GetProperty("message").GetString());
        File.WriteAllText(asset,Stock(4));
        var pair=Generate(0).GetProperty("report").GetProperty("pair");
        Assert.True(pair.GetProperty("jawsAloneConstrainXYTheta").GetBoolean());
        Assert.Equal(64,pair.GetProperty("opening").GetDouble(),6);
        var drawing=System.Xml.Linq.XDocument.Load(Path.Combine(output,"fit.svg"));
        Assert.Equal(5,drawing.Descendants().Count(e=>e.Name.LocalName=="path"));
        Assert.True(pair.GetProperty("cirChecks").GetInt32()>0);
        Assert.Contains("new output",Generate(1).GetProperty("message").GetString());
        foreach(string side in new[]{"fixed","moving"})
        {
            var jaw=pair.GetProperty(side);
            Assert.Equal(4*(56+2*Math.PI),jaw.GetProperty("contactArea").GetDouble(),6);
            var name=jaw.GetProperty("name").GetString()!;
            var part=Path.Combine(output,name+".firmament");
            Assert.Equal(ExportPlate(File.ReadAllText(part)),File.ReadAllText(Path.Combine(output,name+".step")).ReplaceLineEndings("\n"));
            var job=Path.Combine(output,name+"-cam","review.firmament");
            Run(0,"lock",job);
            var post=Path.Combine(output,name+"-cam","post");
            Run(0,"build",job,"--post","linuxcnc","--output",post);
            using var result=JsonDocument.Parse(File.ReadAllText(Path.Combine(post,"job.json")));
            Assert.True(result.RootElement.GetProperty("verification").GetProperty("verified").GetBoolean());
            Assert.True(result.RootElement.GetProperty("controller").GetProperty("events").GetInt32()>0);
        }
    }

    [Fact]
    public void MountedPairUsesOneFrameAndOneToolWithReplayedStock()
    {
        var dir=ReviewFolder();
        string step=Path.Combine(dir,"input.step"),shop=Path.Combine(dir,"shop.firmament");
        File.WriteAllText(step,ExportPlate(Design("CNC/contour-stock")));
        var source=Design("CNC/shop");
        JsonElement Mount(int code,string folder,params string[] extra)=>Run(code,["cnc-jaws",step,
            "--shop",shop,"--profile","Production","--output",Path.Combine(dir,folder),"--mount","ReviewMount",..extra]);
        File.WriteAllText(shop,source.Replace("preloadNewtons: 1000.0","preloadNewtons: 500.0"));
        Mount(0,"good","--post","linuxcnc");
        var target=Path.Combine(dir,"good","mounted");
        var program=File.ReadAllLines(Path.Combine(target,"program.ngc"));
        Assert.Single(program,line=>line.EndsWith(" M6",StringComparison.Ordinal));
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(target,"job.json")));
        var fixture=doc.RootElement.GetProperty("fixture");
        Assert.Equal(24.0025,fixture.GetProperty("freeGap").GetDouble(),7);
        Assert.Equal(8.5,fixture.GetProperty("screwEngagement").GetDouble());
        using var receipt=JsonDocument.Parse(File.ReadAllText(Path.Combine(target,"replay.json")));
        var stock=receipt.RootElement.GetProperty("controller").GetProperty("stock");
        Assert.Equal(2,stock.GetArrayLength());
        Assert.All(stock.EnumerateArray(),s=>Assert.True(s.GetProperty("verified").GetBoolean()));
        var altered=Path.Combine(dir,"altered.ngc");
        File.WriteAllLines(altered,program.Select(l=>l.Replace(" Z-4 F480"," Z-4.3 F480")));
        Assert.Contains("differs",Mount(1,"deeper","--replay-nc",altered).GetProperty("message").GetString());
        Assert.False(Directory.Exists(Path.Combine(dir,"deeper")));
    }

    [Theory]
    [InlineData("preloadNewtons: 1000.0","preloadNewtons: 1500.0","calibrated")]
    [InlineData("spacerHeight: 25mm","spacerHeight: 29mm","Spacer")]
    [InlineData("boltFromBack: 6mm","boltFromBack: 11mm","counterbores")]
    [InlineData("screwLength: 22mm","screwLength: 30mm","engagement")]
    [InlineData("travelY: 110mm","travelY: 12mm","travel")]
    public void UnverifiedMountPublishesNothing(string before,string after,string message)
    {
        var dir=ReviewFolder();
        var output=Path.Combine(dir,"blocked");
        var step=Path.Combine(dir,"input.step");
        var shop=Path.Combine(dir,"shop.firmament");
        File.WriteAllText(step,ExportPlate(Design("CNC/contour-stock")));
        File.WriteAllText(shop,Design("CNC/shop").Replace(before,after));
        var result=Run(1,"cnc-jaws",step,"--shop",shop,"--profile","Production","--output",output,
            "--mount","ReviewMount","--post","linuxcnc");
        Assert.Contains(message,result.GetProperty("message").GetString(),StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(output));
    }

    [Theory]
    [InlineData("billet")]
    [InlineData("preform")]
    public void ActualStockTurnsIntoContourJaws(string supply)
    {
        var dir=ReviewFolder();
        string step=Path.Combine(dir,"input.step"),shop=Path.Combine(dir,"shop.firmament");
        // Off-center hole in both cases. Also offset the entire supplied preform.
        var model=Design("CNC/contour-stock").Replace("center: [3mm, 2mm]; diameter","center: [4mm, 3mm]; diameter");
        if(supply=="billet")model=model.Replace("center: [3mm, 2mm]; size","center: [0mm, 0mm]; size");
        File.WriteAllText(step,ExportPlate(model));
        File.WriteAllText(shop,Design("CNC/shop"));
        JsonElement Turn(int code,string folder,params string[] extra)=>Run(code,["cnc-jaws",step,
            "--shop",shop,"--profile","Production","--output",Path.Combine(dir,folder),"--mount","ReviewMount","--turn",supply,..extra]);
        Turn(0,"good","--post","linuxcnc");
        string good=Path.Combine(dir,"good"),turn=Path.Combine(good,"turn");
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(turn,"job.json")));
        var root=doc.RootElement;
        Assert.Equal(supply=="preform",File.Exists(Path.Combine(turn,"Incoming.step")));
        Assert.Equal(-3,root.GetProperty("setups")[0].GetProperty("program").GetProperty("events")
            .EnumerateArray().Single(e=>e.GetProperty("kind").GetString()=="Drill").GetProperty("to").GetProperty("xy").GetProperty("y").GetDouble(),6);
        var origin=root.GetProperty("backOriginInJaws");
        Assert.Equal(supply=="preform"?-2:0,origin.GetProperty("xy").GetProperty("y").GetDouble(),6);
        Assert.Equal(7,origin.GetProperty("z").GetDouble(),6);
        using var receipt=JsonDocument.Parse(File.ReadAllText(Path.Combine(turn,"replay.json")));
        var stock=receipt.RootElement.GetProperty("controller").GetProperty("stock");
        var transfer=stock.GetProperty("transfer");
        Assert.True(stock.GetProperty("verified").GetBoolean());
        Assert.Equal("X180",transfer.GetProperty("registration").GetProperty("rotation").GetString());
        foreach(string key in new[]{"fixedSupportColumns","movingSupportColumns","throughColumns"})
            Assert.True(transfer.GetProperty(key).GetInt32()>0);
        double volume=transfer.GetProperty("remainingVolume").GetDouble();
        Assert.Equal(volume/11,stock.GetProperty("passes").EnumerateArray().Last().GetProperty("removed").GetDouble(),5);
        Assert.Equal(supply=="billet",stock.GetProperty("passes").EnumerateArray().Any(p=>p.GetProperty("stage").GetString()=="Profile"));
        Turn(0,"readback","--replay-nc",good);
        string path=Path.Combine(turn,supply=="billet"?"op10.ngc":"op20.ngc");
        string nc=File.ReadAllText(path);
        string altered=supply=="billet"?nc.Replace("X4 Y-3 ","X4 Y3 "):nc.Replace(" Z-1 F"," Z-1.2 F");
        Assert.NotEqual(nc,altered);
        File.WriteAllText(path,altered);
        Assert.Contains("differs",Turn(1,"altered","--replay-nc",good).GetProperty("message").GetString());
        Assert.False(Directory.Exists(Path.Combine(dir,"altered")));
    }

    [Fact]
    public void OpposedArcsOnOnePivotNeedASeparateRotationalStop()
    {
        // Synthetic hook. The upper flat can push but cannot pull.
        var section=new GripSection([
            new(new(new(-17,0),new(1,0)),1),
            new(new(new(1,0),new(9,8),new(9,0),Math.PI*1.5),2),
            new(new(new(9,8),new(-14,8)),3),
            new(new(new(-14,8),new(-17,5),new(-14,5),Math.PI/2),4),
            new(new(new(-17,5),new(-17,0)),5)],
            [[new(new(11.5,0),new(11.5,0),new(9,0),-Math.Tau)]]);
        ContourJawPair Plan(double? pin)=>ContourJaws.Plan(section,0,6,0,6,Design("CNC/shop"),"Production",pin);
        var loose=Plan(null);
        Assert.False(loose.ConstrainedXYTheta);
        Assert.Equal(5,loose.Moving.Seat,6);
        var located=Plan(2);
        Assert.False(located.JawsAloneConstrainXYTheta);
        Assert.True(located.ConstrainedXYTheta);
        Assert.Equal(1,located.Stop!.Face);
        Assert.Equal(-1,located.Stop.Center.Y,6);
        Assert.NotEmpty(ExportPlate(located.Stop.Source));
        var shop=Design("CNC/shop");
        Assert.Contains("turn",Assert.Throws<InvalidDataException>(()=>MountedJawPlan.Create(loose,shop,"ReviewMount")).Message);
        var mounted=MountedJawPlan.Create(located,shop,"ReviewMount");
        Assert.Contains("StopRail",mounted.Steps.Keys);
        Assert.Contains("RegisterRight",mounted.Steps.Keys);
        Assert.Contains("Drill",Assert.Throws<InvalidDataException>(()=>
            new ContourTurn(mounted,section,0,6,0,6,shop,true)).Message);
        var bore=shop.Replace("drill: TwistMount","drill: FiveMount");
        var small=MountedJawPlan.Create(located,bore,"ReviewMount");
        Assert.Contains("--turn preform",Assert.Throws<InvalidDataException>(()=>
            new ContourTurn(small,section,0,6,0,6,bore,false)).Message);
        var turn=new ContourTurn(small,section,0,6,.1,5.9,bore,true);
        Assert.Single(turn.Outstanding);
        Assert.True(turn.Verification.Verified);
        Assert.Contains("stop",turn.Verification.Transfer!.Registration.DatumHole);
        // Leave the bore alone and displace the supplied contour into the fixed jaw.
        static MillPoint Raise(MillPoint p)=>new(p.X,p.Y+.25);
        var shifted=section with {Outline=section.Outline.Select(e=>
            new GripSpan(new(Raise(e.Curve.Start),Raise(e.Curve.End),e.Curve.Center is {} c?Raise(c):null,e.Curve.Sweep),e.Face)).ToArray()};
        Assert.Contains("intersects FixedJaw",Assert.Throws<InvalidDataException>(()=>
            new ContourTurn(small,shifted,0,6,0,6,bore,true)).Message);
        var fixture=mounted.Fixture;
        var events=mounted.Setup.Program!.Events;
        // A tall lip outside cutter and shank reach still hits the holder.
        var obstacle=Array.FindIndex(fixture.Obstacles,o=>o.Name=="FixedCarrier fence");
        fixture.Obstacles[obstacle]=fixture.Obstacles[obstacle] with
            {Name="Tall carrier",Y0=fixture.FixedBlank.Y0+11,Z1=45};
        var contact=Assert.Throws<InvalidDataException>(()=>mounted.CheckAssembly(events));
        Assert.Contains("holder cannot clear Tall carrier",contact.Message);
        small.Fixture.Obstacles[obstacle]=fixture.Obstacles[obstacle] with {Y0=0,Y1=20};
        Assert.Contains("Tall carrier",Assert.Throws<InvalidDataException>(()=>
            new ContourTurn(small,section,0,6,0,6,bore,true)).Message);
        Assert.Contains("smaller",Assert.Throws<InvalidDataException>(()=>Plan(9)).Message);
    }

    private static string Pinned(string text)
    {
        var hash = System.Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
        return $$"""Model SupplierPlate { units: mm InlineStep part { path: "supplier.step" textSha256: "{{hash}}" } }""";
    }

    private static string ExportPlate(string design)
    {
        var built = Aetheris.Kernel.Firmament.FirmamentBuildAndExport.CompileSource(design);
        Assert.True(built.IsSuccess,string.Join(" | ",built.Diagnostics.Select(d => d.Message)));
        return built.Value.StepText.ReplaceLineEndings("\n");
    }

    [Fact]
    public void OnePinnedStepUsesTheSelectedShopInventoryMachineAndPasses()
    {
        var dir=ReviewFolder();
        var asset=Path.Combine(dir,"supplier.step");
        var text=ExportPlate(Design("CNC/step-drill-plate"));
        File.WriteAllText(asset,text);
        int Plan(string profile,string machine)
        {
            var folder=Path.Combine(dir,profile);
            var draft=Run(0,"cnc-setup",asset,"--shop",Path.Combine(dir,"shop.firmament"),
                "--profile",profile,"--flip","--output",folder);
            var root=draft.GetProperty("job").GetString()!;
            Run(0,"lock",root);
            var output=Path.Combine(folder,"post");
            Run(0,"build",root,"--post","linuxcnc","--output",output);
            using var job=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"job.json")));
            var result=job.RootElement;
            Assert.True(result.GetProperty("verification").GetProperty("verified").GetBoolean());
            Assert.All(result.GetProperty("setups").EnumerateArray(),s=>
                Assert.Equal(machine,s.GetProperty("machine").GetProperty("name").GetString()));
            Assert.Equal(text,File.ReadAllText(Path.Combine(folder,"supplier.step")));
            return result.GetProperty("controller").GetProperty("events").GetInt32();
        }
        Assert.True(Plan("Prototype","BenchMill")>Plan("Production","ReviewMill"));
        var shop=Design("CNC/shop");
        string Refusal(string library,string profile,string input)=>Assert.Throws<InvalidDataException>(()=>
            CncSetupProposal.FromStep(input,out _,true,true,library,profile)).Message;
        Assert.Contains("Unknown shop",Refusal(shop,"Absent",text));
        Assert.Contains("share slot T1",Refusal(shop.Replace("slot: 2","slot: 1"),"Production",text));
        Assert.Contains("slots",Refusal(shop.Replace("maxSlot: 6","maxSlot: 4"),"Prototype",text));
        var odd=ExportPlate(Design("CNC/step-drill-plate").Replace("diameter: 6mm","diameter: 5mm"));
        Assert.Contains("Drill",Refusal(shop,"Production",odd));

        // Two millimetres remain between the exit and the left edge. The pad
        // and drill relief fit at Production (1 + 0.5), but not Prototype (1.5 + 0.75).
        var nearEdge=ExportPlate(Design("CNC/step-drill-plate").Replace("-20mm, 5mm","-27mm, 5mm"));
        Assert.Equal(3,CncSetupProposal.FromStep(nearEdge,out _,false,false,shop,"Production").Exits);
        Assert.Contains("2.25 mm",Assert.Throws<InvalidDataException>(()=>
            CncSetupProposal.FromStep(nearEdge,out _,false,false,shop,"Prototype")).Message);
    }

    [Fact]
    public void RecoveryReadsBossPocketAndElevatedDrillWithoutAuthoredHistory()
    {
        var source=Design("Learn/03-machined-block").Split("  Modify body")[0]+"}";
        var step=ExportPlate(source);
        var draft=CncSetupProposal.FromStep(step,out _,true);
        var plate=Assert.IsType<StepPlateEvidence>(draft.RecoveredPlate);
        Assert.Equal(3,plate.Cuts.Length);
        Assert.Equal(6,plate.Sections.Single(s=>s.Kind=="Boss").To-12,6);
        var pocket=plate.Sections.Single(s=>s.Kind=="Pocket");
        Assert.Equal(4,pocket.To-pocket.From,6);
        Assert.Equal(4,pocket.Radius);
        Assert.All(plate.Sections,s=>Assert.Equal(s.WallFaces.Length+1,s.StepEntities.Length));
        Assert.Contains("one setup",Assert.Throws<InvalidDataException>(()=>
            CncSetupProposal.FromStep(step,out _,true,true)).Message);
    }

    [Fact]
    public void PinnedStepDrivesThePostedJobAndMovingOneHoleInvalidatesPreviousMotion()
    {
        var dir = ReviewFolder();
        var design = Design("CNC/step-drill-plate");
        var asset = Path.Combine(dir,"supplier.step");
        CncJob Revision(string input, string version)
        {
            var text = ExportPlate(input);
            File.WriteAllText(asset,text);
            var folder = Path.Combine(dir,version);
            var draft = Run(0,"cnc-setup",asset,"--shop",Path.Combine(dir,"shop.firmament"),"--output",folder);
            Assert.Equal(3,draft.GetProperty("proposal").GetProperty("exits").GetInt32());
            var root = draft.GetProperty("job").GetString()!;
            Run(0,"lock",root);
            var output = Path.Combine(folder,"post");
            var posted = Run(0,"build",root,"--post","linuxcnc","--output",output);
            Assert.True(posted.GetProperty("canPost").GetBoolean());
            var included = Assert.Single(Directory.EnumerateFiles(Path.Combine(output,"inputs"),"supplier.step",SearchOption.AllDirectories));
            Assert.Equal(text,File.ReadAllText(included));
            var job = FirmamentCncCompiler.Compile(root).Job!;
            Assert.True(job.Complete);
            var removal = job.Removal;
            Assert.Equal(0,removal.ResidualVolume,6);
            Assert.Equal(removal.Blank.Volume-removal.StepVolume,removal.RemovalVolume,6);
            Assert.Equal(["Shaft","Counterbore","Countersink"],removal.Features.Where(f => f.Diameter != null).Select(f => f.Kind));
            Assert.All(removal.RecoveredPlate!.Cuts,c => Assert.NotEmpty(c.StepEntities));
            Assert.Equal(3,removal.RecoveredPlate.Cuts.Length);
            return job;
        }
        var original = Revision(design,"first");
        var revised = Revision(design.Replace("-20mm, 5mm","-12mm, 5mm"),"second");
        Assert.Equal(original.Removal.StepVolume,revised.Removal.StepVolume,6);
        Assert.NotEqual(original.Removal.RecoveredPlate!.Hash,revised.Removal.RecoveredPlate!.Hash);
        Assert.Equal(-12,revised.Removal.Features.Single(f => f.Kind == "Shaft").X);
        var stale = StockVerification.Verify(original with { Removal = revised.Removal });
        Assert.False(stale.Verified);
        Assert.Contains(stale.Findings,f => f.Code is "cnc-gouge" or "cnc-residual");

        var first = Path.Combine(dir,"first");
        var refused = Run(1,"cnc-setup",asset,"--shop",Path.Combine(dir,"shop.firmament"),"--output",first);
        Assert.Contains("never overwritten",refused.GetProperty("message").GetString());
        File.Copy(asset,Path.Combine(first,"supplier.step"),overwrite:true);
        var blocked = Path.Combine(first,"stale");
        Run(1,"build",Path.Combine(first,"review.firmament"),"--post","linuxcnc","--output",blocked);
        Assert.False(Directory.Exists(blocked));
    }

    [Fact]
    public void StepSetupRefusesExtraGeometryAndStalePins()
    {
        var block = ExportPlate(Design("Learn/03-machined-block"));
        var resources = new Dictionary<string,string> { ["supplier.step"] = block };
        var error = Assert.Throws<InvalidDataException>(() => CncSetupProposal.Generate(Pinned(block),resources));
        Assert.Contains("STEP plate:",error.Message);
        Assert.Contains("face",error.Message,StringComparison.OrdinalIgnoreCase);
        var plate = ExportPlate(Design("CNC/step-drill-plate"));
        var stale = Assert.Throws<InvalidDataException>(() => CncSetupProposal.Generate(Pinned(plate),resources));
        Assert.Contains("source-pin-mismatch",stale.Message);
        var blind = ExportPlate(Design("Features/Holes/blind-hole"));
        var unsupported = Assert.Throws<InvalidDataException>(() => CncSetupProposal.FromStep(blind,out _));
        Assert.Contains("blind",unsupported.Message,StringComparison.OrdinalIgnoreCase);
        var underside = ExportPlate(Design("Features/Holes/counterbore").Replace("on: +Z","on: -Z"));
        var flip = Assert.Throws<InvalidDataException>(() => CncSetupProposal.FromStep(underside,out _));
        Assert.Contains("Flip the plate",flip.Message);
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
