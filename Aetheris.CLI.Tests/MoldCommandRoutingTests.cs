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
