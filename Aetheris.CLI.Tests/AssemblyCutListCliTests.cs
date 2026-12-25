using System.Text.Json;

namespace Aetheris.CLI.Tests;

public sealed class AssemblyCutListCliTests
{
    private static string Bench => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures/Canonical/Structural/welded-workbench.firmament"));

    [Fact]
    public void ABuildLeavesTheCutListBesideTheStepFile()
    {
        var folder = Directory.CreateTempSubdirectory("aetheris-cutlist-");
        try
        {
            var step = Path.Combine(folder.FullName, "bench.step"); var output = new StringWriter(); var error = new StringWriter();
            Assert.Equal(0, CliRunner.Run(["build", Bench, "--out", step], output, error)); Assert.Empty(error.ToString());
            using var saved = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(step, ".cutlist.json")));
            Assert.Equal(4, saved.RootElement.GetProperty("pieces").GetArrayLength());
            Assert.Equal(12, saved.RootElement.GetProperty("welds").GetArrayLength());
            Assert.Equal("Miter", saved.RootElement.GetProperty("pieces")[0].GetProperty("start").GetProperty("cut").GetString());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void TheListReadsAsASawAndAWelderNeedIt()
    {
        var output = new StringWriter(); var error = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["asm", "cutlist", Bench], output, error));
        Assert.Contains("10 pieces in 4 shapes, 12 welds, 25.931 kg", output.ToString());
        Assert.Contains("stock 1040 mm, finished 1000 mm, 45° / 45°", output.ToString());
        Assert.Contains("Fillet 3 mm, Bench.Front to Bench.LegFL.End, 160 mm all round", output.ToString());
        foreach (var command in new[] { "validate", "inspect" })
            Assert.True(CliRunner.Run([command, Bench, "--json"], new StringWriter(), error) == 0, command + error);
    }
}
