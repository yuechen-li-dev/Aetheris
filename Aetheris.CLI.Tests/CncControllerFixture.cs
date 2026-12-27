using System.Security.Cryptography;
using System.Text.Json;

namespace Aetheris.CLI.Tests;

/// <summary>Fixtures for the CNC controller tests. Each file of them is its own class, so xUnit runs them side by side.</summary>
public abstract class CncControllerFixture
{
    protected static string Job(bool mount = false, bool block = false)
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

    protected static JsonElement Run(int expected,params string[] args)
    {
        var output = new StringWriter();
        var errors = new StringWriter();
        int exit = CliRunner.Run([..args,"--json"],output,errors);
        Assert.True(exit == expected,errors + output.ToString());
        using var doc = JsonDocument.Parse(output.ToString());
        return doc.RootElement.Clone();
    }

    protected static JsonElement Check(JsonElement report, string name) => report.GetProperty("checks").EnumerateArray()
        .Single(c => c.GetProperty("rule").GetProperty("field").GetString() == name).GetProperty("verdict");

    protected static (JsonElement Response, string Output) BuildMount(bool wide, bool adaptive)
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
        return (response, output);
    }

    // The adaptive build takes seconds; two tests read it.
    protected static readonly Lazy<(JsonElement Response, string Output)> AdaptiveMount = new(() => BuildMount(true, true));

    // Wider tools and pass scheduling, posted without a contract; two tests read it.
    protected static readonly Lazy<(JsonElement Response, string Output, string Source)> ScheduledMount = new(() =>
    {
        var file = Job(true);
        File.WriteAllText(file,File.ReadAllText(file).Replace("// island","island").Replace("// passOrder","passOrder"));
        Run(0,"lock",file);
        var output = Path.Combine(Path.GetDirectoryName(file)!,"scheduled");
        return (Run(0,"build",file,"--post","linuxcnc","--output",output),output,file);
    });

    protected static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    protected static string WithoutMountInspection(string text) =>
        text[..text.IndexOf("// Illustrative inspection", StringComparison.Ordinal)] +
        "Job BearingMountProduction {\n" + text[text.IndexOf("    target: Mount", StringComparison.Ordinal)..];
}
