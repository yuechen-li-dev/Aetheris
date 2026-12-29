using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aetheris.Interop;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.CLI.Tests;

public sealed class ExchangeCommandTests
{
    [Fact]
    [Trait("Category", "Slow")]
    public void PlanetaryDriveUsesToothCountsAndDistinguishesOrbitFromSpin()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent;
        var source = Path.Combine(root!.FullName, "fixtures/Canonical/AssemblyInterfaces/planetary-drive.firmament");
        var work = Directory.CreateTempSubdirectory("planetary-drive-");
        try
        {
            using var log = new StringWriter();
            var dir = Path.Combine(work.FullName, "job");
            int Stage(string carrier) => CliRunner.Run(["exchange", "out", "fusion", dir, source, "--planetary", carrier, "--json"], log, log);
            Assert.Equal(1, Stage("Input"));
            Assert.Contains("declared carrier Arm", log.ToString());
            Assert.False(Directory.Exists(dir));
            Assert.True(Stage("Arm") == 0, log.ToString());
            var job = JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"request.json")))!;
            Assert.Equal("aetheris.assembly/3", job["schema"]!.ToString());
            var joints = job["joints"]!.AsArray();
            var input = Assert.Single(joints, j => j!["expected"] != null)!;
            var poses = input["expected"]!;
            Assert.Equal("Input", input["child"]!.ToString());
            double angle = 35 * Math.PI / 180;
            double Value(string key, int i) => poses[key]![i]!.GetValue<double>();
            double Rotation(string key) => Math.Atan2(Value(key,1),Value(key,0));
            Assert.Equal(angle, Rotation("Input"), 10);
            Assert.Equal(0, Rotation("FixedRing"), 10);
            Assert.Equal(angle/4, Rotation("Arm"), 10);
            var ringMesh = Assert.Single(joints, j => j!["ratio"]?["mesh"]?["internal"]?.GetValue<bool>() == true)!["ratio"]!["mesh"]!;
            Assert.Equal("FixedRing", ringMesh["first"]!.ToString());
            Assert.Equal(60, ringMesh["firstTeeth"]!.GetValue<int>());
            foreach (var (wheel, x) in new[] { ("Left.Wheel", -40), ("Right.Wheel", 40) })
            {
                Assert.Equal(x * Math.Cos(angle/4), Value(wheel,12), 8);
                Assert.Equal(x * Math.Sin(angle/4), Value(wheel,13), 8);
                Assert.Equal(-angle/2, Rotation(wheel), 10);
                var link = joints.Single(j => j!["child"]!.ToString() == wheel)!["ratio"]!;
                Assert.Equal(-0.75, link["relative"]!.GetValue<double>() / link["denominator"]!.GetValue<double>(), 10);
                Assert.Equal("Input", link["mesh"]!["first"]!.ToString());
                Assert.Equal(wheel, link["mesh"]!["second"]!.ToString());
                Assert.Equal(20, link["mesh"]!["secondTeeth"]!.GetValue<int>());
            }
        }
        finally { work.Delete(true); }
    }

    [Fact]
    public async Task NativeJointChecksRejectFrozenFollowersAndWrongAxesEvenWhenTheRestPoseMatches()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent;
        var source = Path.Combine(root!.FullName, "fixtures/Canonical/AssemblyInterfaces/indexing-slide.firmament");
        var work = Directory.CreateTempSubdirectory("native-joints-");
        try
        {
            var dir = Path.Combine(work.FullName, "job");
            string At(string file) => Path.Combine(dir, file);
            using var log = new StringWriter();
            Assert.True(CliRunner.Run(["exchange", "out", "fusion", dir, source, "--mates", "--json"], log, log) == 0, log.ToString());
            var job = JsonNode.Parse(File.ReadAllText(At("request.json")))!;
            Assert.Equal("aetheris.assembly/2", job["schema"]!.ToString());
            var defs = job["definitions"]!.AsArray();
            foreach (var d in defs.Where(d => d!["sha256"] != null))
                d!["measured"] = JsonSerializer.SerializeToNode(new { volume = 1, area = 1, faces = 1,
                    centroid = new double[3], bounds = new double[6] });
            var joints = job["joints"]!.AsArray();
            var travel = joints.Single(j => j!["name"]!.ToString() == "Travel")!;
            var index = joints.Single(j => j!["name"]!.ToString() == "Index")!;
            Assert.Equal(30, travel["expected"]!["Disk"]![12]!.GetValue<double>(), 8);
            Assert.Equal(Math.Sqrt(0.5), index["expected"]!["Disk"]![0]!.GetValue<double>(), 8);
            Assert.Equal(28, index["expected"]!["Disk"]![12]!.GetValue<double>(), 8);
            File.WriteAllText(At("assembly.f3d"), "simulated archive");
            void Record() => File.WriteAllText(At("fusion.json"), JsonSerializer.Serialize(new {
                schema = "aetheris.assembly/2", version = "test", requestSha256 = Digest(At("request.json")),
                nativeSha256 = Digest(At("assembly.f3d")), definitions = defs,
                joints = joints.Select(j => new { name = j!["name"], kind = j["kind"], observed = j["expected"] }) }));
            Record();
            Assert.Equal(2, (await CadExchange.VerifyAssemblyAsync(dir, false)).MotionChecks);
            var disk = travel["expected"]!["Disk"]!;
            disk[12] = 28;
            Record();
            Assert.Contains("Travel drive misplaced Disk", (await Assert.ThrowsAsync<InvalidDataException>(
                () => CadExchange.VerifyAssemblyAsync(dir, false))).Message);
            disk[14] = 20;
            Record();
            Assert.Contains("Travel drive misplaced Disk", (await Assert.ThrowsAsync<InvalidDataException>(
                () => CadExchange.VerifyAssemblyAsync(dir, false))).Message);
            var receipt = JsonNode.Parse(File.ReadAllText(At("fusion.json")))!;
            receipt.AsObject().Remove("joints");
            File.WriteAllText(At("fusion.json"), receipt.ToJsonString());
            Assert.Contains("Missing reopened native joint", (await Assert.ThrowsAsync<InvalidDataException>(
                () => CadExchange.VerifyAssemblyAsync(dir, false))).Message);
            var loop = Path.Combine(work.FullName, "loop");
            var closure = Path.Combine(Path.GetDirectoryName(source)!, "slider-crank-closure.firmament");
            Assert.Equal(0, CliRunner.Run(["exchange", "out", "solidworks", loop, closure, "--mates", "--json"], log, log));
            var mechanism = JsonNode.Parse(File.ReadAllText(Path.Combine(loop,"request.json")))!["joints"]!.AsArray();
            Assert.Equal(4, mechanism.Count);
            Assert.Single(mechanism, j => j!["kind"]!.ToString() == "Wrist");
            var crank = Assert.Single(mechanism, j => j!["expected"] != null)!;
            Assert.Equal("Crank", crank["name"]!.ToString());
            var angle = Math.PI/12;
            double y = 44*Math.Cos(angle) + Math.Sqrt(145*145 - Math.Pow(44*Math.Sin(angle),2));
            Assert.Equal(y, crank["expected"]!["Piston"]![13]!.GetValue<double>(), 8);
            var unsupported = Path.Combine(work.FullName, "unsupported");
            var nested = Path.Combine(Path.GetDirectoryName(source)!, "nested-occurrence-frames.firmament");
            Assert.Equal(1, CliRunner.Run(["exchange", "out", "solidworks", unsupported, nested, "--mates", "--json"], log, log));
            Assert.Contains("top-level parts", log.ToString());
            Assert.False(Directory.Exists(unsupported));
        }
        finally { work.Delete(true); }
    }

    [Theory]
    [InlineData("fusion")]
    [InlineData("solidworks")]
    public async Task AssemblyChecksSharedReferencesAndNestedWorldFrames(string host)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent;
        var source = Path.Combine(root!.FullName, "fixtures/Canonical/AssemblyInterfaces/nested-occurrence-frames.firmament");
        var work = Directory.CreateTempSubdirectory("assembly-exchange-");
        try
        {
            var dir = Path.Combine(work.FullName, "job");
            string At(string file) => Path.Combine(dir, file);
            using var log = new StringWriter();
            Assert.True(CliRunner.Run(["exchange", "out", host, dir, source, "--json"], log, log) == 0, log.ToString());
            var defs = JsonNode.Parse(File.ReadAllText(At("request.json")))!["definitions"]!.AsArray();
            Assert.Equal(5, defs.Count);
            foreach (var node in defs)
            {
                var d = node!.AsObject();
                var part = d["sha256"] != null;
                if (part)
                {
                    double height = d["name"]!.ToString().Contains("4mm") ? 4 : 1;
                    d["measured"] = JsonSerializer.SerializeToNode(new { volume = Math.PI * height, area = 2*Math.PI*(height+1),
                        centroid = new[]{0d,0,height/2}, bounds = new[]{-1d,-1,0,1,1,height}, faces = 3 });
                }
                if (host == "solidworks")
                {
                    var path = At(d["name"]!.ToString() + (part ? ".SLDPRT" : ".SLDASM"));
                    File.WriteAllText(path, d["name"]!.ToString());
                    d["nativeSha256"] = Digest(path);
                }
            }
            if (host == "fusion") File.WriteAllText(At("assembly.f3d"), "simulated archive");
            var native = host == "fusion" ? "assembly.f3d" : defs[^1]!["name"]!.ToString() + ".SLDASM";
            void Record() => File.WriteAllText(At(host + ".json"), JsonSerializer.Serialize(new {
                schema = "aetheris.assembly/1", version = "test", requestSha256 = Digest(At("request.json")),
                nativeSha256 = Digest(At(native)), definitions = defs }));
            var children = defs[^1]!["children"]!.AsArray();
            var first = children[0]; children.RemoveAt(0); children.Add(first);
            Record();
            var result = await CadExchange.VerifyAssemblyAsync(dir, false);
            Assert.Equal(2, result.PartDefinitions);
            Assert.Equal(4, result.Solids);
            var placements = JsonNode.Parse(File.ReadAllText(result.ReportPath))!["placements"]!.AsArray();
            var tip = placements.Single(x => x!["childPath"]!.ToString().EndsWith(".Tip"));
            Assert.Equal(new double[] { 93,235,351 }, tip!["actual"]!.Deserialize<double[]>()![12..15]);
            var pose = children[0]!["local"]!.AsArray();
            pose[12] = 142;
            Record();
            Assert.Contains("42 mm", (await Assert.ThrowsAsync<InvalidDataException>(() => CadExchange.VerifyAssemblyAsync(dir,false))).Message);
            pose[12] = 100;
            children[1]!["definition"] = 1;
            Record();
            Assert.Contains("substituted", (await Assert.ThrowsAsync<InvalidDataException>(() => CadExchange.VerifyAssemblyAsync(dir,false))).Message);
            File.AppendAllText(At(native),"changed");
            await Assert.ThrowsAsync<InvalidDataException>(() => CadExchange.VerifyAssemblyAsync(dir,false));
        }
        finally { work.Delete(true); }
    }

    [Theory]
    [InlineData("solidworks", "SLDPRT", 1000)]
    [InlineData("fusion", "f3d", 10)]
    public async Task OutboundChecksTheReopenedFileAndTheOriginal(string host, string ext, int units)
    {
        var work = Directory.CreateTempSubdirectory("exchange-out-");
        try
        {
            string At(string file) => Path.Combine(work.FullName, file);
            var source = At("source.firmament");
            File.WriteAllText(source, "Model Plate { units: mm Box Body { size: [4mm,6mm,8mm] } }");
            var job = At("job");
            string[] args = ["exchange", "out", host, job, source, "--json"];
            var output = new StringWriter();
            Assert.True(CliRunner.Run(args, output, new StringWriter()) == 0, output.ToString());
            Assert.Equal(1, CliRunner.Run(args, new StringWriter(), new StringWriter()));
            string FileInJob(string file) => Path.Combine(job, file);
            var native = FileInJob($"0.{ext}");
            File.WriteAllText(native, "simulated vendor output");
            var step = FileInJob("0.step");
            var input = FileInJob("0.input.step");
            File.Copy(input, step);
            void Receipt(double width, double z)
            {
                File.WriteAllText(FileInJob($"{host}.json"), JsonSerializer.Serialize(new
                {
                    schema = $"aetheris.{host}/2", requestSha256 = Digest(FileInJob("request.json")), version = "test",
                    items = new[] { new { index = 0, mmPerUnit = units, sha256 = Digest(input),
                        nativeSha256 = Digest(native), stepSha256 = Digest(step),
                        measured = new { volume = width * 48, area = 2 * (width * 14 + 48), faces = 6,
                            centroid = new[] { 0, 0, z }, bounds = new[] { -width/2, -3, z-4, width/2, 3, z+4 } } } }
                }));
            }
            Receipt(4, 4); // Firmament Box starts on the XY plane.
            var checkedJob = await CadExchange.ConvertAsync(job);
            var row = Assert.Single(checkedJob.Items);
            Assert.Null(row.Error);
            Assert.Equal(native, row.Part!.Native!.Path);
            Assert.Equal(Digest(native), row.Part!.Native!.Sha256);
            File.AppendAllText(native, "changed");
            Assert.Contains("Native delivery digest", (await CadExchange.ConvertAsync(job)).Items[0].Error);
            // The host and return STEP now agree perfectly, but both describe the wrong design.
            File.WriteAllText(step, Step242Exporter.ExportBody(BrepPrimitives.CreateBox(7, 6, 8).Value).Value);
            Receipt(7, 0);
            Assert.Contains("volume/area mismatch", (await CadExchange.ConvertAsync(job)).Items[0].Error);
        }
        finally { work.Delete(true); }
    }

    [Fact]
    public void InteractiveSolidWorksCapturePublishesPinnedWorkspaceAndRejectsStaleMeasurements()
    {
        var work = Directory.CreateTempSubdirectory("exchange-active-");
        try
        {
            string At(string file) => Path.Combine(work.FullName, file);
            var step = At("solidworks-ap214.step");
            File.WriteAllText(step, Step242Exporter.ExportBody(BrepPrimitives.CreateBox(4, 6, 8).Value).Value);
            var capture = At("capture.json");
            File.WriteAllText(capture, JsonSerializer.Serialize(new
            {
                schema = "aetheris.solidworks-document/1", version = "test", stepSha256 = Digest(step),
                measured = new { volume = 192, area = 208, faces = 6, centroid = new[] { 0, 0, 0 },
                    bounds = new[] { -2, -3, -4, 2, 3, 4 } }
            }));
            var output = new StringWriter();
            Assert.Equal(0, CliRunner.Run(["exchange", "receive-solidworks", At("job"), step, capture], output, new StringWriter()));
            using var reply = JsonDocument.Parse(output.ToString());
            var model = reply.RootElement.GetProperty("job").GetProperty("items")[0].GetProperty("source").GetString()!;
            Assert.Equal("part.firmament", Path.GetFileName(model));
            Assert.Contains("textSha256", File.ReadAllText(model));
            Assert.Equal(0, CliRunner.Run(["validate", model], new StringWriter(), new StringWriter()));
            File.AppendAllText(step, "changed");
            Assert.Throws<InvalidDataException>(() => CadExchange.ReceiveSolidWorks(At("stale"), step, capture));
            Assert.False(Directory.Exists(At("stale")));
        }
        finally { work.Delete(true); }
    }

    private static string Digest(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    [Theory]
    [InlineData("sat", "fusion", 1)]
    [InlineData("x_b", "solidworks", 1000)]
    public void HostReceiptIsCheckedPerItemWithoutDesktopSoftware(string format, string provider, int scale)
    {
        var folder = Directory.CreateTempSubdirectory("exchange-test-");
        try
        {
            string FileAt(string name) => Path.Combine(folder.FullName, name);
            static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
            var sources = Enumerable.Range(0, 5).Select(i => FileAt($"sample{i}.{format}")).ToArray();
            foreach (var name in sources) File.WriteAllText(name, $"header\nfixture\n1 0 0\n{name}");
            var job = CadExchange.Prepare(FileAt("job"), sources);
            var step = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(4, 6, 8).Value).Value;
            var items = sources.Select((source, index) =>
            {
                var path = FileAt($"job/{index}.step");
                File.WriteAllText(path, step);
                return new
                {
                    index, sha256 = Hash(source), stepSha256 = Hash(path), mmPerUnit = index == 1 ? scale * 2 : scale,
                    error = index == 3 ? "Host refused this body" : null,
                    measured = new { volume = 192, area = 208, faces = 6,
                        centroid = new[] { index == 2 ? 5 : 0, 0, 0 }, bounds = new[] { -2, -3, -4, 2, 3, 4 } }
                };
            }).ToArray();
            File.AppendAllText(FileAt("job/4.step"), "changed");
            File.WriteAllText(FileAt($"job/{provider}.json"), JsonSerializer.Serialize(new
            {
                schema = $"aetheris.{provider}/1", version = "fake", requestSha256 = Hash(job.RequestPath), items
            }));
            var output = new StringWriter();
            Assert.Equal(1, CliRunner.Run(["exchange", "convert", job.Directory, "--json"], output, new StringWriter()));
            using var reply = JsonDocument.Parse(output.ToString());
            var review = reply.RootElement.GetProperty("job");
            var rows = review.GetProperty("items");
            Assert.True(rows[0].GetProperty("error").ValueKind == JsonValueKind.Null, rows[0].ToString());
            var model = rows[0].GetProperty("source").GetString()!;
            Assert.Contains("textSha256", File.ReadAllText(model));
            Assert.Equal(0, CliRunner.Run(["validate", model], new StringWriter(), new StringWriter()));
            Assert.Contains("unit", rows[1].GetProperty("error").GetString());
            Assert.Contains("centroid", rows[2].GetProperty("error").GetString());
            Assert.Contains("Host refused", rows[3].GetProperty("error").GetString());
            Assert.Contains("digest", rows[4].GetProperty("error").GetString());
            using var report = JsonDocument.Parse(File.ReadAllText(review.GetProperty("reportPath").GetString()!));
            Assert.Equal("aetheris.conversion/1", report.RootElement.GetProperty("schema").GetString());
            Assert.Equal(JsonValueKind.Null, report.RootElement.GetProperty("freeCad").ValueKind);
        }
        finally { folder.Delete(true); }
    }
}
