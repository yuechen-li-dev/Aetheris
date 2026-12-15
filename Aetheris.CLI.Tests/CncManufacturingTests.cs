using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

public sealed partial class CncControllerTests
{
    private static JsonElement Check(JsonElement report, string name) => report.GetProperty("checks").EnumerateArray()
        .Single(c => c.GetProperty("rule").GetProperty("field").GetString() == name).GetProperty("verdict");

    [Theory]
    [InlineData("WrongJob { coverage: Complete }", "cnc-assertion-target")]
    [InlineData("PlateReview { maximumFeedTime: 90mm }", "cnc-measure")]
    [InlineData("PlateReview { maximumToolSelections: 2.5 }", "cnc-binding")]
    [InlineData("PlateReview { maximumSampledEngagement: 195deg }", "cnc-binding")]
    [InlineData("PlateReview { coverage: Partial }", "cnc-binding")]
    [InlineData("PlateReview { maximumFeeTime: 1min }", "cnc-unsupported-field")]
    [InlineData("PlateReview { coverage: Complete; coverage: Complete }", "cnc-binding")]
    [InlineData("PlateReview { }", "cnc-binding")]
    public void BadContractsFailAtBinding(string body, string code)
    {
        var source = Job();
        File.AppendAllText(source, "\nAssert Manufacturing " + body);
        var result = FirmamentCncCompiler.Compile(source);
        Assert.Null(result.Job);
        Assert.Equal(code, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void EvidenceOnlyAppearsAfterReplayAndTracksTheProgram()
    {
        var source = Job();
        var directory = Path.GetDirectoryName(source)!;
        File.AppendAllText(source, """

            Static Budget: Time = 10min
            Assert Manufacturing PlateReview {
                maximumFeedTime: Budget
                maximumToolSelections: 3
                stockVerification: Verified
                controllerReplay: Verified
                note: "Review against the quoted batch."
            }
            """);
        Run(0, "lock", source);
        var before = Run(1, "validate", source).GetProperty("firmamentV2Validation");
        var report = before.GetProperty("manufacturing");
        Assert.True(report.GetProperty("planSatisfied").GetBoolean());
        Assert.False(report.GetProperty("satisfied").GetBoolean());
        var missing = Check(report, "controllerReplay");
        Assert.Equal("Unknown", missing.GetProperty("outcome").GetString());
        Assert.False(missing.TryGetProperty("refutation", out _));
        Assert.False(missing.TryGetProperty("evidence", out _));
        var diag = Assert.Single(before.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal("cnc-assertion-unknown", diag.GetProperty("code").GetString());
        Assert.Contains("quoted batch", diag.GetProperty("message").GetString());
        Assert.Contains("controllerReplay",File.ReadLines(source).ElementAt(diag.GetProperty("line").GetInt32()-1));
        var output = Path.Combine(directory, "qualified");
        var response = Run(0, "build", source, "--post", "linuxcnc", "--output", output);
        var path = Path.Combine(output, "program.ngc");
        var final = response.GetProperty("manufacturing");
        Assert.True(final.GetProperty("satisfied").GetBoolean());
        foreach (var input in final.GetProperty("inputs").EnumerateArray())
        {
            var pathInProject = Path.Combine(directory,input.GetProperty("file").GetString()!);
            string actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(pathInProject))));
            Assert.Equal(actual,input.GetProperty("sha256").GetString());
        }
        var replay = Check(final, "controllerReplay");
        Assert.Equal(Hash(path), replay.GetProperty("evidence").GetProperty("sha256").GetString());
        Assert.False(replay.TryGetProperty("refutation", out _));
        Assert.Contains("Feed by feature", File.ReadAllText(Path.Combine(output,"review.html")));
        string changed = Path.Combine(directory, "changed.ngc");
        File.WriteAllText(changed, "invalid");
        var rejected = Run(1, "validate", source, "--replay-nc", changed).GetProperty("firmamentV2Validation");
        Assert.False(rejected.GetProperty("canPost").GetBoolean());
        Assert.Equal("Disproven",Check(rejected.GetProperty("manufacturing"),"controllerReplay").GetProperty("outcome").GetString());
    }

    [Fact]
    public void NoIslandAndNoInspectionAssignmentCannotPassByVacuousTruth()
    {
        var source = Job();
        File.AppendAllText(source, "\nAssert Manufacturing PlateReview { maximumSampledEngagement: 70deg; requireInspectionPlan: true }");
        Run(0, "lock", source);
        var output = Path.Combine(Path.GetDirectoryName(source)!, "unproven");
        var response = Run(1, "build", source, "--post", "linuxcnc", "--output", output);
        Assert.True(response.GetProperty("planReady").GetBoolean());
        Assert.False(response.GetProperty("canPost").GetBoolean());
        var report = response.GetProperty("manufacturing");
        Assert.All(report.GetProperty("checks").EnumerateArray(), c =>
            Assert.Equal("Unknown", c.GetProperty("verdict").GetProperty("outcome").GetString()));
        Assert.False(File.Exists(Path.Combine(output, "program.ngc")));
        Assert.False(File.Exists(Path.Combine(output, "replay.json")));
        Assert.True(File.Exists(Path.Combine(output, "job.json")));
    }

    [Theory, Trait("Category","Slow")]
    [InlineData(false, false, 141.49793, 13, 180)]
    [InlineData(true, false, 70.42345, 10, 180)]
    [InlineData(true, true, 77.74658, 10, 68)]
    public void BearingMountJudgesOnlyTheSelectedPlan(bool wide, bool adaptive, double time, int selections, int peak)
    {
        var source = Job(true);
        var text = File.ReadAllText(source);
        if (wide) text = text.Replace("// island","island").Replace("// passOrder","passOrder");
        if (adaptive) text = text.Replace("plateCycle: Cycle","islandClearing: \"Adaptive\"\n    plateCycle: Cycle");
        File.WriteAllText(source, text + """

            Assert Manufacturing BearingMountProduction {
                coverage: Complete
                stockVerification: Verified
                controllerReplay: Verified
                maximumToolSelections: 10
                maximumFeedTime: 90min
                maximumSampledEngagement: 70deg
            }
            """);
        Run(0, "lock", source);
        var output = Path.Combine(Path.GetDirectoryName(source)!, "contract");
        var response = Run(adaptive ? 0 : 1, "build", source, "--post", "linuxcnc", "--output", output);
        var report = response.GetProperty("manufacturing");
        Assert.Equal(adaptive, File.Exists(Path.Combine(output, "program.ngc")));
        Assert.Equal(adaptive, response.GetProperty("canPost").GetBoolean());
        Assert.Equal(time, report.GetProperty("feedMinutes").GetDouble(), 5);
        Assert.Equal(selections,report.GetProperty("toolSelections").GetInt32());
        Assert.Equal(peak, Assert.Single(report.GetProperty("islandContacts").EnumerateArray()).GetProperty("peakDegrees").GetInt32());
        var features = report.GetProperty("features").EnumerateArray().ToArray();
        var passes = features.SelectMany(f => f.GetProperty("passes").EnumerateArray()).ToArray();
        Assert.Equal(selections, passes.Count(p => p.GetProperty("selectsTool").GetBoolean()));
        Assert.Equal(Enumerable.Range(0, passes.Length), passes.Select(p => p.GetProperty("index").GetInt32()).Order());
        Assert.Equal(time, features.Sum(f => f.GetProperty("feedMinutes").GetDouble()), 5);
        Assert.Equal(100d, features.Sum(f => f.GetProperty("sharePercent").GetDouble()), 8);
        Assert.Contains(features, f => f.GetProperty("feature").ValueKind == JsonValueKind.Null);
        Assert.Equal("hub", features[0].GetProperty("feature").GetString());
        Assert.Equal(wide ? "Proven" : "Disproven", Check(report,"maximumFeedTime").GetProperty("outcome").GetString());
        Assert.Equal(adaptive ? "Proven" : "Disproven",Check(report,"maximumSampledEngagement").GetProperty("outcome").GetString());
        if (!wide)
        {
            var failure = Check(report,"maximumFeedTime").GetProperty("refutation");
            Assert.Equal(51.49793, failure.GetProperty("excess").GetDouble(), 5);
            Assert.Equal("Floor", failure.GetProperty("witness").GetProperty("stage").GetString());
            Assert.Equal("Island/hub", failure.GetProperty("witness").GetProperty("operation").GetString());
        }
        else if (!adaptive) Assert.Equal(71.07448, features[0].GetProperty("savedMinutes").GetDouble(),5);
    }
}
