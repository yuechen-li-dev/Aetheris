using System.Security.Cryptography;
using System.Text.Json;
using Aetheris.Interop;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.CLI.Tests;

public sealed class ExchangeCommandTests
{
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
