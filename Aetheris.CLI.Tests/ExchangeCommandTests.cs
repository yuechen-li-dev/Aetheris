using System.Security.Cryptography;
using System.Text.Json;
using Aetheris.Interop;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.CLI.Tests;

public sealed class ExchangeCommandTests
{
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
