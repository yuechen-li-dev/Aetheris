using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

public sealed partial class CncControllerTests
{
    private static string Job(bool mount = false, bool block = false)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName,"Aetheris.slnx"))) root = root.Parent!;
        var folder = Path.Combine(root.FullName,"artifacts","local","cnc-tests",Guid.NewGuid().ToString("N"));
        var cnc = Directory.CreateDirectory(Path.Combine(folder,"CNC")).FullName;
        void Copy(string section,string name)
        {
            var dest = Directory.CreateDirectory(Path.Combine(folder,section)).FullName;
            File.Copy(Path.Combine(root.FullName,"fixtures","Canonical",section,name),Path.Combine(dest,name));
        }
        string file = block ? "machined-block.firmament" : mount ? "bearing-mount-production.firmament" : "plate-cycle.firmament";
        Copy("CNC",file);
        Copy("CNC","shop.firmament");
        if (block) Copy("Learn","03-machined-block.firmament");
        else if (mount)
        {
            Copy("PMI","showcase-bearing-mount.firmament");
            Copy("CNC","bore-capabilities.firmament");
        }
        else Copy("CNC","counterbored-plate.firmament");
        return Path.Combine(cnc,file);
    }

    private static JsonElement Run(int expected,params string[] args)
    {
        var output = new StringWriter();
        var errors = new StringWriter();
        int exit = CliRunner.Run([..args,"--json"],output,errors);
        Assert.True(exit == expected,errors + output.ToString());
        using var doc = JsonDocument.Parse(output.ToString());
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData(14,14,4)]
    [InlineData(16,10,5)]
    public void RectangularPadAndCountersinkSurviveControllerReplay(int width,int depth,int radius)
    {
        var source = Job(block:true);
        var dir = Path.GetDirectoryName(source)!;
        var part = Path.Combine(dir,"../Learn/03-machined-block.firmament");
        File.WriteAllText(part,File.ReadAllText(part).Replace("[14mm, 14mm]",$"[{width}mm, {depth}mm]")
            .Replace("radius: 4mm",$"radius: {radius}mm"));
        Run(0,"lock",source);
        var output = Path.Combine(dir,"review");
        var posted = Run(0,"build",source,"--post","linuxcnc","--output",output);
        Assert.True(posted.GetProperty("canPost").GetBoolean());
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"job.json")));
        var job = doc.RootElement;
        Assert.True(job.GetProperty("controller").GetProperty("stock").GetProperty("verified").GetBoolean());
        var ops = job.GetProperty("coverage")[0].GetProperty("operations").EnumerateArray()
            .ToDictionary(x=>x.GetProperty("id").GetString()!);
        Assert.Equal(10,ops.Count);
        Assert.Equal((78*52-width*depth)*6d,ops["Island/pad"].GetProperty("volume").GetDouble(),6);
        Assert.Equal((320-(4-Math.PI)*radius*radius)*4,ops["Pocket/recess"].GetProperty("volume").GetDouble(),6);
        Assert.Equal(36*Math.PI,ops["Seat/mountSouth"].GetProperty("volume").GetDouble(),6);
        Assert.Contains(ops["Seat/mountSouth"].GetProperty("requires").EnumerateArray(),p =>
            p.GetProperty("id").GetString()=="Shaft/mountSouth");
        Assert.Equal(78*52*20-job.GetProperty("removal").GetProperty("stepVolume").GetDouble(),
            ops.Values.Sum(o=>o.GetProperty("volume").GetDouble()),5);
    }

    [Fact]
    public void SharpInsideCornersBlockPostingAndExplainTheRemedy()
    {
        var source = Job(block:true);
        var dir = Path.GetDirectoryName(source)!;
        var part = Path.Combine(dir,"../Learn/03-machined-block.firmament");
        File.WriteAllText(part,File.ReadAllText(part).Replace("RoundedRect2","Rect2").Replace("; radius: 4mm",""));
        Run(0,"lock",source);
        var output = Path.Combine(dir,"review");
        var result = Run(1,"build",source,"--post","linuxcnc","--output",output);
        Assert.False(result.GetProperty("canPost").GetBoolean());
        var refusal = Assert.Single(result.GetProperty("pathRefusals").EnumerateArray());
        Assert.Equal("recess",refusal.GetProperty("feature").GetString());
        Assert.Contains("RoundedRect2",refusal.GetProperty("reason").GetString());
        Assert.False(File.Exists(Path.Combine(output,"program.ngc")));
    }

    [Theory]
    [InlineData("radius: 4mm","radius: 3mm","smaller cutter")]
    [InlineData("90deg","82deg","chamfer mill")]
    [InlineData("countersinkDiameter: 12mm","countersinkDiameter: 14mm","chamfer mill")]
    public void IncompatibleBlockToolsRefuseTheAffectedCut(string original,string change,string reason)
    {
        var source = Job(block:true);
        var part = Path.Combine(Path.GetDirectoryName(source)!,"../Learn/03-machined-block.firmament");
        File.WriteAllText(part,File.ReadAllText(part).Replace(original,change));
        var result = FirmamentCncCompiler.Compile(source);
        Assert.True(result.IsSuccess,string.Join("\n",result.Diagnostics.Select(d=>d.Message)));
        Assert.False(result.Job!.Complete);
        Assert.Contains(result.Job.Setups.Single().Paths,p=>p.Refusal?.Contains(reason)==true);
    }

    [Fact]
    public void StaticAssemblyExplainsTheContractSpelling()
    {
        var file = Job();
        File.WriteAllText(file,File.ReadAllText(file).Replace("Concept Struct SeatTool: ToolAssembly {",
            "Static SeatTool: ToolAssembly = ToolAssembly {"));
        var issue = Assert.Single(FirmamentCncCompiler.Compile(file).Diagnostics);
        Assert.Equal("cnc-instance-required",issue.Code);
        Assert.Contains("Instance SeatTool: ToolAssembly",issue.Message);
    }

    [Fact, Trait("Category","Slow")]
    public void ToolVariantsKeepReferencesAndRecomputePassExpressions()
    {
        var file = Job();
        var source = File.ReadAllText(file).Replace("Concept Struct Cycle: PlateCycle", """
            Instance LongSeat = SeatTool with { stickout: 26mm }
            Instance FinalSeat: ToolAssembly = LongSeat with { slot: 5 }
            Instance Pass: MillPass {
                tool: Rougher
                maxStepDown: tool.cutter.diameter * 0.25
                maxStepOver: tool.cutter.diameter * 0.3
                wallAllowance: 0.1mm
                floorAllowance: 0.1mm
            }
            Instance Custom = Pass with { tool: Finisher }
            Instance Cycle: PlateCycle
            """).Replace("counterbore: SeatTool","counterbore: FinalSeat")
            .Replace("MountDrill, SeatTool]","MountDrill, FinalSeat]").Replace("roughing: Bulk","roughing: Custom");
        File.WriteAllText(file,source);
        Run(0,"lock",file);
        var result = FirmamentCncCompiler.Compile(file);
        Assert.True(result.IsSuccess,string.Join("\n",result.Diagnostics.Select(d => d.Message)));
        var setup = Assert.Single(result.Job!.Setups);
        var seat = Assert.Single(setup.Tools,t => t.Name == "FinalSeat");
        Assert.Equal(26,seat.Stickout);
        Assert.Equal("SeatData",seat.CuttingData!.Name);
        Assert.Equal(1,setup.Roughing.MaxStepDown);
        Assert.Equal(1.2,setup.Roughing.MaxStepOver,8);
        var output = Path.Combine(Path.GetDirectoryName(file)!,"derived");
        Run(0,"build",file,"--post","linuxcnc","--output",output);
        Assert.Contains("T5 M6",File.ReadAllText(Path.Combine(output,"program.ngc")));
        File.WriteAllText(file,source.Replace("26mm","26deg"));
        var issue = Assert.Single(FirmamentCncCompiler.Compile(file).Diagnostics);
        Assert.Equal("cnc-measure",issue.Code);
        Assert.Contains("26deg",source.Replace("26mm","26deg").Substring(issue.SourceSpan!.Start,issue.SourceSpan.Length));
        Assert.Contains("stickout: Expected a length in mm, found an angle (deg).",issue.Message);
        // A data Record in a tool slot names both kinds; a typo lists the instances it could mean.
        File.WriteAllText(file,source.Replace("counterbore: FinalSeat","counterbore: SeatData"));
        issue = Assert.Single(FirmamentCncCompiler.Compile(file).Diagnostics);
        Assert.Contains("'SeatData' is a CuttingData; counterbore needs ToolAssembly.",issue.Message);
        Assert.Contains("FinalSeat",issue.Message);
        File.WriteAllText(file,source.Replace("counterbore: FinalSeat","counterbore: FinalSeta"));
        issue = Assert.Single(FirmamentCncCompiler.Compile(file).Diagnostics);
        Assert.Contains("'FinalSeta' is not declared as ToolAssembly. Available:",issue.Message);
    }

    [Fact, Trait("Category","Slow")]
    public void PatternedBoxUsesTheEmittedStackAndNeedsNoChamferTool()
    {
        var source = Job(true);
        var dir = Path.GetDirectoryName(source)!;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName,"Aetheris.slnx"))) root = root.Parent!;
        File.Copy(Path.Combine(root.FullName,"fixtures/Regression/DrawingGeneration/counterbored-adapter.firmament"),
            Path.Combine(dir,"adapter.firmament"));
        // Reuse the shop, bore and profile passes. Fit the stock and pad reliefs to the adapter.
        var job = WithoutMountInspection(File.ReadAllText(source)).ReplaceLineEndings("\n")
            .Replace("../PMI/showcase-bearing-mount","adapter").Replace(".BearingMount;",".SensorAdapter;")
            .Replace("width: 140mm","width: 122mm").Replace("depth: 100mm","depth: 70mm").Replace("top: 32mm","top: 14mm")
            .Replace("width: 120mm","width: 110mm").Replace("depth: 80mm","depth: 58mm")
            .Replace("[0mm, 0mm, 26mm","[6mm, 3mm, 26mm").Replace("53mm","46mm").Replace("33mm","20mm")
            .Replace("    chamfer: EdgeTool\n","").Replace(", EdgeTool]","]");
        File.WriteAllText(source,job);
        Run(0,"lock",source);
        var output = Path.Combine(dir,"adapter-review");
        var posted = Run(0,"build",source,"--post","linuxcnc","--output",output);
        Assert.True(posted.GetProperty("canPost").GetBoolean());
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"job.json")));
        var removal = doc.RootElement.GetProperty("removal");
        Assert.False(posted.GetProperty("inspectionPlan").GetProperty("complete").GetBoolean());
        Assert.Equal("SensorAdapter", removal.GetProperty("model").GetString());
        var features = removal.GetProperty("features").EnumerateArray().ToArray();
        Assert.Equal(4, features.Count(f => f.GetProperty("kind").GetString()=="Counterbore"));
        var shaft = Assert.Single(features, f => f.GetProperty("kind").GetString()=="Shaft");
        Assert.Equal("sensor",shaft.GetProperty("name").GetString());
        Assert.Equal(6,shaft.GetProperty("x").GetDouble());
        Assert.Equal(3,shaft.GetProperty("y").GetDouble());
        Assert.Empty(removal.GetProperty("outsideStack").EnumerateArray());
        Assert.DoesNotContain("EdgeTool",doc.RootElement.GetProperty("setups")[0].GetRawText());
    }

    [Fact]
    public void MissingToolCannotSilentlyDropAnAuthoredChamfer()
    {
        var source = Job(true);
        File.WriteAllText(source, File.ReadAllText(source).Replace("chamfer: EdgeTool",""));
        var result = FirmamentCncCompiler.Compile(source);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var job = result.Job!;
        Assert.False(job.Complete);
        Assert.Contains(job.Setups.Single().Paths, path => path.Refusal?.Contains("ChamferMill") == true);
    }

    [Fact]
    public void PartCanBeValidatedNextToJobWithoutBypassingItsLock()
    {
        var job = Job();
        var dir = Path.GetDirectoryName(job)!;
        var part = Path.Combine(dir, "counterbored-plate.firmament");
        var other = Path.Combine(dir, "unrelated.firmament");
        File.Copy(part, other);
        Run(0, "lock", job);
        var receipt = Path.Combine(dir, "firmament.lock.toml");
        var hash = Hash(receipt);
        File.AppendAllText(part, "\n// changed");
        Run(0, "validate", part);
        Run(1, "validate", part, "--locked");
        Run(1, "validate", other);
        foreach (var command in new[] { "validate", "lock" })
        {
            var blocked = Run(1, command, job);
            var message = blocked.GetProperty("diagnostics")[0].GetProperty("message").GetString();
            Assert.Contains("aetheris lock ", message);
            Assert.Contains(job, message);
            Assert.Contains("--update", message);
        }
        Assert.Equal(hash, Hash(receipt));
        Run(0, "lock", job, "--update");
        Run(0, "validate", job, "--locked");
    }

    [Fact]
    public void HelpShowsTheCncWorkflow()
    {
        var help = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["--help"], help, new StringWriter()));
        Assert.Contains("schema CNC", help.ToString());
        Assert.Contains("aetheris build job.firmament --require-planned", help.ToString());
        Assert.Contains("--post linuxcnc", help.ToString());
    }

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact, Trait("Category","Slow")]
    public void ApprovedIslandOptionsClearTheSkinAndPostTheRestContour()
    {
        var file = Job(true);
        File.WriteAllText(file, File.ReadAllText(file).Replace("// island","island"));
        Run(0,"lock",file);
        var output = Path.Combine(Path.GetDirectoryName(file)!,"wide");
        Run(0,"build",file,"--post","linuxcnc","--output",output);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"job.json")));
        var root = doc.RootElement;
        Assert.True(root.GetProperty("canPost").GetBoolean());
        var comparison = root.GetProperty("comparison");
        Assert.Equal("WideRough / WideFloor",comparison.GetProperty("selected").GetString());
        var trials = comparison.GetProperty("trials").EnumerateArray().ToArray();
        Assert.Equal(4,trials.Length);
        Assert.All(trials,t => Assert.Equal(JsonValueKind.Null,t.GetProperty("rejection").ValueKind));
        var setup = root.GetProperty("setups")[0];
        var minutes = setup.GetProperty("process").GetProperty("timing").GetProperty("feedMinutes").GetDouble();
        Assert.InRange(minutes,70,71);
        Assert.Equal(trials.Min(t => t.GetProperty("feedMinutes").GetDouble()),minutes);
        var paths = setup.GetProperty("paths").EnumerateArray().ToArray();
        var stages = paths.Single(p => p.GetProperty("kind").GetString()=="Island").GetProperty("stages");
        Assert.Equal(new[]{"ProfileTool","ProfileTool","Finisher","Finisher"},
            stages.EnumerateArray().Select(p => p.GetProperty("tool").GetString()));
        Assert.True(stages[3].GetProperty("restOnly").GetBoolean());
        Assert.True(stages[3].GetProperty("check").GetProperty("previouslyCleared").GetInt32()>0);
        foreach (var pocket in paths.Where(p => p.GetProperty("kind").GetString()=="Pocket"))
            Assert.Equal("Rougher",pocket.GetProperty("stages")[0].GetProperty("tool").GetString());
        Assert.True(root.GetProperty("controller").GetProperty("stock").GetProperty("verified").GetBoolean());
    }

    [Fact, Trait("Category","Slow")]
    public void AdaptiveIslandRollsIntoTheHubAndVerifiesAllPasses()
    {
        var file = Job(true);
        File.WriteAllText(file,File.ReadAllText(file).Replace("// island","island")
            .Replace("// passOrder","islandClearing: \"Adaptive\"\n    passOrder"));
        Run(0,"lock",file);
        string output = Path.Combine(Path.GetDirectoryName(file)!,"adaptive");
        var built = Run(0,"build",file,"--post","linuxcnc","--output",output);
        Assert.True(built.GetProperty("canPost").GetBoolean());
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"job.json")));
        var job = doc.RootElement;
        Assert.True(job.GetProperty("controller").GetProperty("stock").GetProperty("verified").GetBoolean());
        var setup = job.GetProperty("setups")[0];
        var process = setup.GetProperty("process");
        Assert.Equal(10,process.GetProperty("toolChanges").GetInt32());
        Assert.InRange(process.GetProperty("timing").GetProperty("feedMinutes").GetDouble(),77,80);
        var paths = setup.GetProperty("paths").EnumerateArray().ToArray();
        var rough = paths.Single(p => p.GetProperty("kind").GetString()=="Island").GetProperty("stages")[0];
        Assert.Equal(12,rough.GetProperty("diameter").GetDouble());
        Assert.Equal(0,rough.GetProperty("check").GetProperty("missedSamples").GetInt32());
        Assert.Equal(.2,rough.GetProperty("check").GetProperty("wallClearance").GetDouble(),6);
        var assessment = rough.GetProperty("engagement");
        Assert.Equal("Adaptive",assessment.GetProperty("strategy").GetString());
        var trials = assessment.GetProperty("clearingTrials").EnumerateArray().ToDictionary(t => t.GetProperty("strategy").GetString()!);
        int Peak(string name) => trials[name].GetProperty("peakDegrees").GetInt32();
        Assert.Equal(180,Peak("Raster"));
        Assert.True(Peak("ShortReturns") > Peak("Contour"));
        Assert.True(Peak("Contour") > Peak("Adaptive"));
        Assert.InRange(Peak("Adaptive"),60,69);
        Assert.True(Peak("Adaptive") <= Peak("Direct"));
        double Metric(string name, string key) => trials[name].GetProperty("metrics").GetProperty(key).GetDouble();
        Assert.True(Metric("Adaptive","airLength") < .01*Metric("Direct","airLength"));
        Assert.True(Metric("Adaptive","airLength") < Metric("ShortReturns","airLength"));
        Assert.True(Metric("Adaptive","feedLength") < Metric("Direct","feedLength"));
        Assert.True(Metric("Adaptive","travelLength") < Metric("Direct","travelLength"));
        Assert.Equal(5,rough.GetProperty("depths").GetArrayLength());
        Assert.True(trials["Adaptive"].GetProperty("reductions").GetInt32()>0);
        foreach (var t in trials.Values)
            Assert.Equal(assessment.GetProperty("baseline").GetProperty("removedVolume").GetDouble(),
                t.GetProperty("metrics").GetProperty("removedVolume").GetDouble(),5);
        foreach (var pocket in paths.Where(p => p.GetProperty("kind").GetString()=="Pocket"))
            Assert.Equal("ContourReserve",pocket.GetProperty("stages")[0].GetProperty("engagement").GetProperty("strategy").GetString());
    }

    [Fact, Trait("Category","Slow")]
    public void ToolSelectionAndSchedulingPostOneReproducibleProgram()
    {
        var file = Job(true);
        File.WriteAllText(file,File.ReadAllText(file).Replace("// island","island").Replace("// passOrder","passOrder"));
        Run(0,"lock",file);
        var output = Path.Combine(Path.GetDirectoryName(file)!,"scheduled");
        var built = Run(0,"build",file,"--post","linuxcnc","--output",output);
        Assert.True(built.GetProperty("canPost").GetBoolean());
        Assert.Equal("WideRough / WideFloor",built.GetProperty("comparison").GetProperty("selected").GetString());
        var schedule = built.GetProperty("schedule");
        Assert.Equal(12,schedule.GetProperty("originalSelections").GetInt32());
        Assert.Equal(JsonValueKind.Null,schedule.GetProperty("reason").ValueKind);
        using var job = JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"job.json")));
        var process = job.RootElement.GetProperty("setups")[0].GetProperty("process");
        Assert.Equal(10,process.GetProperty("toolChanges").GetInt32());
        Assert.Equal(70.42345,process.GetProperty("timing").GetProperty("feedMinutes").GetDouble(),5);
        Assert.Equal(3684.448,process.GetProperty("timing").GetProperty("rapidMm").GetDouble(),3);
        Assert.Equal(23,process.GetProperty("passes").GetArrayLength());
        Assert.True(job.RootElement.GetProperty("controller").GetProperty("stock").GetProperty("verified").GetBoolean());
        Run(0,"validate",file,"--replay-nc",Path.Combine(output,"program.ngc"));
    }

    [Theory, Trait("Category","Slow")]
    [InlineData(2)]
    [InlineData(8)]
    public void ExtraMountsEitherCompleteTheSearchOrKeepTheVerifiedSequence(int extra)
    {
        string file = Job(true);
        string part = Path.Combine(Path.GetDirectoryName(file)!,"..","PMI","showcase-bearing-mount.firmament");
        string source = File.ReadAllText(part);
        string hole = File.ReadLines(part).Single(line => line.Contains("Hole<Counterbore> mountA "));
        string recipe = File.ReadAllText(file).Replace("// passOrder","passOrder");
        const string relief = "[0mm, 0mm, 26mm, 10mm],";
        int[] xs = extra == 2 ? [-25,25] : [-36,-12,12,36];
        for (int i = 0; i < extra; i++)
        {
            int x = xs[i%xs.Length], y = i < xs.Length ? -33 : 33;
            string copy = hole.Replace("mountA",$"extra{i}").Replace("-mountX, -mountY",$"{x}mm, {y}mm");
            source = source.Replace(hole,hole+"\n"+copy);
            recipe = recipe.Replace(relief,$"{relief}\n        [{x}mm, {y}mm, 10mm, 5mm],");
        }
        File.WriteAllText(part,source);
        File.WriteAllText(file,recipe);
        var original = FirmamentCncCompiler.Compile(file).Job!;
        var job = ToolPlanning.VerifyAndSelect(original);
        Assert.True(job.PlanReady);
        var report = Assert.IsType<ScheduleComparison>(job.Schedule);
        Assert.Equal(22+2*extra,job.Setups[0].Process!.Passes.Length);
        if (extra == 2)
        {
            Assert.Null(report.Reason);
            Assert.Equal(11,job.Setups[0].Process!.ToolChanges);
        }
        else
        {
            Assert.Contains("search states",report.Reason);
            Assert.Same(original.Setups[0].Program,job.Setups[0].Program);
        }
    }

    [Fact, Trait("Category","Slow")]
    public void UnqualifiedOrSlowerAlternativesKeepExactOriginalProgram()
    {
        var file = Job(true);
        File.WriteAllText(file,File.ReadAllText(file)
            .Replace("// islandRoughingOptions: [WideRough]","islandRoughingOptions: [Perimeter, SlowRough, ShortRough]")
            .Replace("tools: [Rougher,", "tools: [ShortTool, Rougher,")
            .Replace("Concept Struct Cycle:", """
                Static ShortMill: FlatEndMill = EM12 with { fluteLength: 10mm }
                Concept Struct ShortTool: ToolAssembly {
                    cutter: ShortMill
                    cuttingData: ProfileData
                    slot: 9
                    stickout: 30mm
                    holderDiameter: 32mm
                }
                Concept Struct ShortRough: MillPass {
                    tool: ShortTool
                    maxStepDown: 3mm
                    maxStepOver: 3.6mm
                    wallAllowance: Roughing.wallAllowance
                    floorAllowance: Roughing.floorAllowance
                }
                Concept Struct SlowRough: MillPass {
                    tool: ProfileTool
                    maxStepDown: 1mm
                    maxStepOver: 1.8mm
                    wallAllowance: Roughing.wallAllowance
                    floorAllowance: Roughing.floorAllowance
                }
                Concept Struct Cycle:
                """));
        var job = FirmamentCncCompiler.Compile(file).Job!;
        var result = ToolPlanning.VerifyAndSelect(job);
        var comparison = Assert.IsType<ToolComparison>(result.Comparison);
        Assert.Equal("Original",comparison.Selected);
        Assert.Contains(comparison.Trials,t => t.Rejection?.Contains("allowances")==true);
        Assert.Contains(comparison.Trials,t => t.Rejection?.Contains("flute")==true);
        Assert.Contains(comparison.Trials,t => t.Rejection?.Contains("No programmed feed")==true);
        Assert.Same(job.Setups[0].Program,result.Setups[0].Program);
        Assert.True(result.PlanReady);
    }

    [Theory]
    [InlineData(false,180,0,0)]
    [InlineData(true,2235,258,112)]
    public void LockedPackageContainsTheActualReplayedProgram(bool mount,int events,int cw,int ccw)
    {
        string file = Job(mount);
        string folder = Path.GetDirectoryName(file)!;
        string output = Path.Combine(folder,"checked");
        string nc = Path.Combine(output,"program.ngc");
        Run(0,"lock",file);
        var result = Run(0,"build",file,"--post","linuxcnc","--output",output);
        Assert.True(result.GetProperty("canPost").GetBoolean());
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output,"replay.json")));
        var root = receipt.RootElement;
        var replay = root.GetProperty("controller");
        Assert.Equal(Hash(nc),replay.GetProperty("sha256").GetString());
        Assert.Equal(Hash(Path.Combine(output,"job.json")),root.GetProperty("jobSha256").GetString());
        Assert.Equal(events,replay.GetProperty("events").GetInt32());
        Assert.Equal(cw,replay.GetProperty("clockwiseArcs").GetInt32());
        Assert.Equal(ccw,replay.GetProperty("counterclockwiseArcs").GetInt32());
        Assert.Equal("Verified",replay.GetProperty("stock").GetProperty("status").GetString());
        Assert.Equal(4,root.GetProperty("inputs").EnumerateObject().Count());
        foreach (var input in root.GetProperty("inputs").EnumerateObject())
            Assert.Equal(Hash(Path.Combine(output,"inputs",input.Name)),input.Value.GetString());
        Assert.Equal(Hash(file),Hash(Path.Combine(output,"inputs",root.GetProperty("root").GetString()!)));
        Assert.True(File.Exists(Path.Combine(output,"review.html")));
        if (mount)
        {
            var job = FirmamentCncCompiler.Compile(file).Job!;
            job = job with { Verification = StockVerification.Verify(job) };
            string text = File.ReadAllText(nc);
            int arc = text.IndexOf("\nG2 ",StringComparison.Ordinal);
            Assert.True(arc > 0);
            var reversed = text.Remove(arc+2,1).Insert(arc+2,"3");
            Assert.Contains("Arc direction",Assert.Throws<InvalidDataException>(() =>
                ControllerReplay.Check(job,Encoding.ASCII.GetBytes(reversed))).Message);
            var offset = text.Replace(" I0 J0 "," I0.05 J0 ");
            Assert.NotEqual(text,offset);
            Assert.Contains("arc radius",Assert.Throws<InvalidDataException>(() =>
                ControllerReplay.Check(job,Encoding.ASCII.GetBytes(offset))).Message);
        }
        else
        {
            var validation = Run(0,"validate",file,"--replay-nc",nc).GetProperty("firmamentV2Validation");
            Assert.Equal(Hash(nc),validation.GetProperty("controller").GetProperty("sha256").GetString());
            var original = File.ReadAllText(nc);
            var changed = Path.Combine(folder,"edited.ngc");
            foreach (var edit in new[]{
                original.Replace("G21 ","G20 "),original.Replace("G90.1","G91.1"),original.Replace("G54 ","G55 "),
                original.Replace("G43 H2","G43 H3"),original.Replace("T2 M6\nG43 H2","T1 M6\nG43 H1"),
                original.Replace("F480","F481"),original.Replace("M3 M8","M3 M9"),original.Replace("S8000","S8100"),
                original.Replace("G0 Z5","G0 Z4"), original.Replace("G1 X27 ","G0 X27 "),
                original.Replace("X6 Y-3","X6 Y3"), original[..original.IndexOf("T4 M6",StringComparison.Ordinal)]+"M2\n",
                original.Replace("M2\n",""), original+"G0 Z1\n",original.Replace("G94 ","G94 G92 X1 ")})
            {
                Assert.NotEqual(original,edit);
                File.WriteAllText(changed,edit);
                var refused = Run(1,"validate",file,"--replay-nc",changed).GetProperty("firmamentV2Validation");
                Assert.True(refused.GetProperty("planReady").GetBoolean());
                Assert.False(refused.GetProperty("canPost").GetBoolean());
                Assert.Equal("cnc-controller-replay",refused.GetProperty("diagnostics")[0].GetProperty("code").GetString());
            }
            // Accept an equivalent spelling. Comparing text with the emitter would fail here.
            File.WriteAllText(changed,original.Replace("F480","F480.000").Replace("\n","\r\n"));
            var other = Run(0,"validate",file,"--replay-nc",changed).GetProperty("firmamentV2Validation");
            Assert.Equal(Hash(changed),other.GetProperty("controller").GetProperty("sha256").GetString());
            Assert.NotEqual(Hash(nc),Hash(changed));
        }
    }

    [Fact]
    public void RefuseUnlockedStaleOrBlockedInputsAndProtectOldOutput()
    {
        var file = Job();
        var shop = Path.Combine(Path.GetDirectoryName(file)!,"shop.firmament");
        var output = Path.Combine(Path.GetDirectoryName(file)!,"post");
        JsonElement Post(int exit) => Run(exit,"build",file,"--post","linuxcnc","--output",output);
        Assert.Equal("firmament-lock-required",Post(1).GetProperty("diagnostics")[0].GetProperty("code").GetString());
        Run(0,"lock",file);
        var text = File.ReadAllText(shop);
        File.WriteAllText(shop,text.Replace("maxRpm: 10000","maxRpm: 5000"));
        Assert.Equal("firmament-lock-dependency-mismatch",Post(1).GetProperty("diagnostics")[0].GetProperty("code").GetString());
        Run(0,"lock",file,"--update");
        Assert.False(Post(1).GetProperty("canPost").GetBoolean());
        Assert.False(File.Exists(Path.Combine(output,"program.ngc")));
        File.WriteAllText(shop,text);
        Run(0,"lock",file,"--update");
        output += "-valid";
        Post(0);
        var before = Hash(Path.Combine(output,"program.ngc"));
        Assert.Equal("cnc-output-directory",Post(1).GetProperty("diagnostics")[0].GetProperty("code").GetString());
        Assert.Equal(before,Hash(Path.Combine(output,"program.ngc")));
    }
}
