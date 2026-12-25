using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite", "Cnc")]
public sealed class CncBoreCapabilityTests : CncControllerFixture
{
    private static string BoreJob(string candidates = "Fast, Precision", string characteristic = "BoreSize")
    {
        var file = Job(true);
        var list = candidates.Length == 0 ? "" : $"boreCapabilities: [{candidates}]";
        var text = File.ReadAllText(file)
            .Replace("include \"shop\";", "include \"shop\";\ninclude \"bore-capabilities\";")
            .Replace("ProfileTool, EdgeTool]", "ProfileTool, EdgeTool, PresetTool]")
            .Replace("Job BearingMountProduction {", "Job BearingMountProduction {\n    " + list);
        File.WriteAllText(file,text + $$"""

            Assert Manufacturing BearingMountProduction {
                requireBoreCapability: {{characteristic}}
                stockVerification: Verified
                controllerReplay: Verified
                requireInspectionPlan: true
                requireResolvedTolerances: true
            }
            """);
        return file;
    }

    [Fact, Trait("Category","Slow")]
    public void ReplaysTheSlowerPresetAndKeepsOtherControlsOpen()
    {
        var file = BoreJob();
        var dir = Path.GetDirectoryName(file)!;
        var output = Path.Combine(dir,"accepted");
        Run(0,"lock",file);
        var result = Run(0,"build",file,"--post","linuxcnc","--output",output);
        Assert.True(result.GetProperty("canPost").GetBoolean());
        var report = result.GetProperty("manufacturing").GetProperty("boreCapability");
        Assert.Equal("Precision",report.GetProperty("selected").GetString());
        Assert.Equal("Shaft/bore",report.GetProperty("operation").GetString());
        var trials = report.GetProperty("trials");
        Assert.Equal(-0.008,trials[0].GetProperty("margin").GetDouble());
        Assert.Equal("Retarget",trials[0].GetProperty("advice").GetString());
        Assert.Contains("22.008–22.013",trials[0].GetProperty("message").GetString());
        Assert.True(trials[0].GetProperty("boreFeedMinutes").GetDouble() < trials[1].GetProperty("boreFeedMinutes").GetDouble());
        Assert.Equal(22.003,trials[1].GetProperty("lower").GetDouble());
        Assert.Equal(22.019,trials[1].GetProperty("upper").GetDouble());
        Assert.Equal(0.002,trials[1].GetProperty("margin").GetDouble());
        Assert.Contains("BoreSquare",report.GetProperty("otherControls").ToString());
        Assert.Contains("BoreLocation",report.GetProperty("otherControls").ToString());
        Assert.All(report.GetProperty("otherControls").EnumerateArray(),
            x => Assert.Equal("Unknown",x.GetProperty("verdict").GetProperty("outcome").GetString()));
        Assert.Contains("Ra 0.8",report.GetProperty("notes").ToString());
        Assert.Contains("T9 M6",File.ReadAllText(Path.Combine(output,"program.ngc")));
        using var job = JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"job.json")));
        var root = job.RootElement;
        Assert.True(root.GetProperty("controller").GetProperty("stock").GetProperty("verified").GetBoolean());
        var setup = root.GetProperty("setups")[0];
        Assert.Equal(22,setup.GetProperty("holes").EnumerateArray().Single(h =>
            h.GetProperty("name").GetString() == "bore").GetProperty("diameter").GetDouble());
        Assert.Contains("Outside the diameter check",File.ReadAllText(Path.Combine(output,"review.html")));
    }

    [Theory, Trait("Category","Slow")]
    [InlineData("removed","Fast","Disproven","Lower limit")]
    [InlineData("missing","","Unknown","boreCapabilities")]
    [InlineData("wrong","Precision","Unknown","single hole diameter")]
    [InlineData("depth","Precision","Unknown","depth range")]
    [InlineData("adjustment","Precision","Unknown","authorized target adjustment")]
    [InlineData("wide","Precision","Disproven","engineering review")]
    [InlineData("feed","Precision","Unknown","entryMmPerMin")]
    public void RefusalPreservesEvidenceAndWithholdsProgram(string test,string choices,string outcome,string reason)
    {
        var file = BoreJob(choices,test == "wrong" ? "BoreSquare" : "BoreSize");
        var dir = Path.GetDirectoryName(file)!;
        var evidence = Path.Combine(dir,"bore-capabilities.firmament");
        var original = File.ReadAllText(evidence);
        File.WriteAllText(evidence,test switch
        {
            "depth" => original.Replace("maxDepth: 30mm","maxDepth: 27mm"),
            "adjustment" => original.Replace("maxAdjustment: 0.021mm","maxAdjustment: 0.010mm"),
            "wide" => original.Replace("0.008mm","0.013mm"),
            "feed" => original.Replace("entryMmPerMin: 60.0","entryMmPerMin: 80.0"),
            _ => original
        });
        if (test != "feed")
        {
            // These are refused from the declaration alone, so the machining plan is not verified again for each.
            var job = FirmamentCncCompiler.Compile(file).Job!;
            var decision = BorePlanning.Select(job,job.Rules.Single(r => r.Field == "requireBoreCapability").Expected,plan => plan).BoreDecision!;
            Assert.Null(decision.Selected);
            Assert.Equal(outcome,decision.Verdict.Outcome);
            Assert.Contains(reason,decision.Message);
            if (test == "wide")
            {
                var trial = decision.Trials[0];
                Assert.Equal(21.998,trial.Lower);
                Assert.Equal(22.024,trial.Upper);
                Assert.Equal(-0.003,trial.Margin);
                Assert.Equal("ChangeProcess",trial.Advice);
            }
            return;
        }
        Run(0,"lock",file);
        var output = Path.Combine(dir,"rejected");
        var result = Run(1,"build",file,"--post","linuxcnc","--output",output);
        Assert.False(result.GetProperty("canPost").GetBoolean());
        Assert.False(File.Exists(Path.Combine(output,"program.ngc")));
        Assert.True(File.Exists(Path.Combine(output,"review.html")));
        var bore = result.GetProperty("manufacturing").GetProperty("boreCapability");
        Assert.Equal(outcome,bore.GetProperty("verdict").GetProperty("outcome").GetString());
        Assert.Contains(reason,bore.GetProperty("message").GetString());
    }

    [Fact, Trait("Category","Slow")]
    public void BoundaryContactIsAllowedAndFastestAdmissibleWinsOnlyOnTheCheckedPlan()
    {
        var file = BoreJob("Precision, Fast");
        var evidence = Path.Combine(Path.GetDirectoryName(file)!,"bore-capabilities.firmament");
        File.WriteAllText(evidence,File.ReadAllText(evidence).Replace("lowerDeviation: -0.008mm","lowerDeviation: 0mm"));
        Run(0,"lock",file);
        var source = FirmamentCncCompiler.Compile(file).Job!;
        Assert.False(source.CanAttemptPost);
        var plan = ToolPlanning.VerifyAndSelect(source);
        Assert.True(plan.CanAttemptPost);
        var report = plan.Manufacturing.BoreCapability!;
        Assert.All(report.Trials,t => Assert.NotNull(t.Size.Evidence));
        Assert.Equal("Fast",report.Selected);
        Assert.Equal(0,report.Verdict.Evidence!.Value!.Value);
        var renamed = plan with { Setups = [plan.Setups[0] with { Name = "Another" }] };
        Assert.False(renamed.CanAttemptPost);
        Assert.Null(renamed.Manufacturing.BoreCapability);
        plan.Setups[0] = plan.Setups[0] with { Machine = null };
        Assert.False(plan.CanAttemptPost);
        Assert.Null(plan.Manufacturing.BoreCapability);
    }
}
