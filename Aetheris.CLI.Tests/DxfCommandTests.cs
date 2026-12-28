using System.Text.Json;

namespace Aetheris.CLI.Tests;

public sealed class DxfCommandTests
{
    private static readonly string Plate = Path.Combine(CliTestPaths(), "fixtures/Canonical/Profiles/bearing-plate.dxf");
    private static string CliTestPaths() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (d is not null && !File.Exists(Path.Combine(d.FullName, "Aetheris.slnx"))) d = d.Parent; return d!.FullName; }
    private static (int Code, string Out, string Error) Run(params string[] args) { var (o, e) = (new StringWriter(), new StringWriter()); return (CliRunner.Run(["dxf", .. args], o, e), o.ToString(), e.ToString()); }

    [Fact]
    public void ItWritesASourceThatBuildsAndNeverReplacesOneUnasked()
    {
        var folder = Directory.CreateTempSubdirectory("dxf-cli"); var file = Path.Combine(folder.FullName, "plate.firmament");
        try
        {
            var first = Run(Plate, "--thickness", "0.5in", "--tolerance", "m", "--back", "A", "--name", "plate", "--out", file, "--json");
            Assert.Equal((0, ""), (first.Code, first.Error));
            Assert.Equal(2, JsonDocument.Parse(first.Out).RootElement.GetProperty("findings").GetArrayLength());
            Assert.Contains("thickness: Length = 12.7mm", File.ReadAllText(file));
            Assert.Equal(0, CliRunner.Run(["build", file, "--output", Path.Combine(folder.FullName, "plate.step")], TextWriter.Null, TextWriter.Null));
            var again = Run(Plate, "--thickness", "14mm", "--out", file); Assert.Equal(1, again.Code); Assert.Contains("--force", again.Error);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("does not show how thick", "--name", "p")]
    [InlineData("states its own unit, mm", "--thickness", "1mm", "--units", "inch")]
    [InlineData("nothing to read on layer 'X'", "--thickness", "1mm", "--layer", "X")]
    [InlineData("Unexpected or incomplete option '--tolerance'", "--thickness", "1mm", "--tolerance", "q")]
    public void ItSaysWhatIsMissing(string reason, params string[] options) { var run = Run([Plate, .. options]); Assert.Equal(1, run.Code); Assert.Contains(reason, run.Error); }
}
