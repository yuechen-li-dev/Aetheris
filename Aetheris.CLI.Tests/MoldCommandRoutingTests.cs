using System.Text.Json;

namespace Aetheris.CLI.Tests;

public sealed class MoldCommandRoutingTests
{
    [Theory]
    [InlineData("Model Legacy { units: mm PlasticShell Cup { } }")]
    [InlineData("schema PlasticShell\nModel Legacy { units: mm }")]
    public void RetiredSourceReceivesTheMigrationDiagnostic(string source)
    {
        var directory = EvidenceDirectory();
        var input = Path.Combine(directory, "legacy.firmament");
        var step = Path.Combine(directory, "legacy.step");
        try
        {
            File.WriteAllText(input, source);
            foreach (var command in new[] { "validate", "build", "inspect", "verify" })
            {
                var output = new StringWriter();
                string[] args = command == "build" ? [command, input, "--out", step, "--json"] : [command, input, "--json"];
                Assert.Equal(1, CliRunner.Run(args, output, new StringWriter()));
                Assert.Contains("firmament-plastic-shell-retired", output.ToString(), StringComparison.Ordinal);
                Assert.Contains("Mold block", output.ToString(), StringComparison.Ordinal);
            }
            Assert.False(File.Exists(step));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void MoldInspectReadsTheBuiltPartAndItsTooling()
    {
        var file = Path.Combine(Repository(), "fixtures", "Canonical", "Mold", "drafted-round-cup.firmament");
        var output = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["inspect", file, "--json"], output, new StringWriter()));
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Equal("Mold", json.RootElement.GetProperty("domain").GetString());
        var report = json.RootElement.GetProperty("report");
        Assert.Single(report.GetProperty("gates").EnumerateArray());
        Assert.Single(report.GetProperty("ejectors").EnumerateArray());
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void MoldBuildWritesStableSuggestionSidecarsThatCanBeAuthoredTogether()
    {
        var source = File.ReadAllText(Path.Combine(Repository(), "fixtures", "Canonical", "Mold", "drafted-hollow-cover.firmament"));
        source = source.Replace("  parting: Plane { at: face(-Z) }", "  suggest: [Ejector, Parting, Gate]", StringComparison.Ordinal);
        var directory = EvidenceDirectory();
        try
        {
            var input = Path.Combine(directory, "cover.firmament");
            var step = Path.Combine(directory, "cover.step");
            File.WriteAllText(input, source);
            var first = Build(step);
            var second = Build(Path.Combine(directory, "again.step"));
            Assert.Equal(new[] { "ejector", "gate", "parting" }, first.Keys.Order(StringComparer.Ordinal));
            Assert.All(first, item => Assert.Equal(item.Value, second[item.Key]));
            Assert.All(first.Values, bytes => Assert.Contains("(Proposed)", System.Text.Encoding.UTF8.GetString(bytes)));
            Assert.Equal(source, File.ReadAllText(input));
            var original = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(step, ".mold.json")));
            using (original)
            {
                var report = original.RootElement.GetProperty("report");
                Assert.Empty(report.GetProperty("gates").EnumerateArray());
                Assert.Empty(report.GetProperty("ejectors").EnumerateArray());
                Assert.Equal(JsonValueKind.Null, report.GetProperty("intent").GetProperty("parting").ValueKind);
            }

            var declarations = string.Concat(first.Values.Select(bytes => System.Text.Encoding.UTF8.GetString(bytes)));
            source = source.Replace("  suggest: [Ejector, Parting, Gate]", declarations, StringComparison.Ordinal);
            File.WriteAllText(input, source);
            var applied = Path.Combine(directory, "applied.step");
            Assert.Empty(Build(applied));
            using var rebuilt = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(applied, ".mold.json")));
            var review = rebuilt.RootElement.GetProperty("report");
            var gate = Assert.Single(review.GetProperty("gates").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, gate.GetProperty("problem").ValueKind);
            var pins = review.GetProperty("ejectors").EnumerateArray().ToArray();
            Assert.Equal(2, pins.Length);
            Assert.All(pins, p => Assert.Equal(JsonValueKind.Null, p.GetProperty("problem").ValueKind));
            static double Axis(JsonElement tool, string axis) => tool.GetProperty("at").GetProperty(axis).GetDouble();
            Assert.All(pins, pin => Assert.True(Math.Sqrt(new[] { "x", "y", "z" }.Sum(axis =>
                Math.Pow(Axis(gate, axis) - Axis(pin, axis), 2))) >= 3));
            Assert.True(review.GetProperty("partingLine").GetProperty("onDeclaredPlane").GetBoolean());

            Dictionary<string, byte[]> Build(string output)
            {
                var stdout = new StringWriter();
                var stderr = new StringWriter();
                Assert.True(CliRunner.Run(["build", input, "--out", output, "--json"], stdout, stderr) == 0, stdout + stderr.ToString());
                using var json = JsonDocument.Parse(stdout.ToString());
                return json.RootElement.GetProperty("suggestions").EnumerateObject()
                    .ToDictionary(p => p.Name, p => File.ReadAllBytes(p.Value.GetString()!));
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string EvidenceDirectory()
    {
        var directory = Path.Combine(Repository(), "artifacts", "local", "tests", "mold-retirement", Guid.NewGuid().ToString("N"));
        return Directory.CreateDirectory(directory).FullName;
    }

    private static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory!.FullName;
    }
}
