using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

public sealed class CncControllerTests
{
    private static string Job(bool mount = false)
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
        string file = mount ? "bearing-mount-production.firmament" : "plate-cycle.firmament";
        Copy("CNC",file);
        Copy("CNC","shop.firmament");
        if (mount) Copy("PMI","showcase-bearing-mount.firmament");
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

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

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
