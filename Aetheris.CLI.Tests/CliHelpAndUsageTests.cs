using System.Text.Json;

namespace Aetheris.CLI.Tests;

public sealed class CliHelpAndUsageTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void Top_Level_Help_Requests_Return_Zero_And_List_Commands(string flag)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = Aetheris.CLI.CliRunner.Run([flag], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()));
        var text = stdout.ToString();
        Assert.Contains("Usage: aetheris <command> [options]", text, StringComparison.Ordinal);
        Assert.Contains("Commands:", text, StringComparison.Ordinal);
        Assert.Contains("build", text, StringComparison.Ordinal);
        Assert.Contains("analyze", text, StringComparison.Ordinal);
        Assert.Contains("validate", text, StringComparison.Ordinal);
        Assert.Contains("inspect", text, StringComparison.Ordinal);
        Assert.Contains("verify", text, StringComparison.Ordinal);
        Assert.Contains("view", text, StringComparison.Ordinal);
        Assert.Contains("sheetmetal flatten bracket.firmament --step bracket-flat.step --svg bracket-flat.svg --json", text, StringComparison.Ordinal);
        Assert.DoesNotContain("sheetmetal flatten formed.step --output formed-flat.svg", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("build")]
    [InlineData("format")]
    [InlineData("mesh")]
    [InlineData("lock")]
    [InlineData("interop")]
    [InlineData("exchange")]
    [InlineData("measure")]
    [InlineData("inspect-3dm")]
    [InlineData("recover-3dm")]
    [InlineData("fea")]
    [InlineData("drawing")]
    [InlineData("scene")]
    [InlineData("canon")]
    [InlineData("asm")]
    [InlineData("asm", "export")]
    [InlineData("analyze")]
    [InlineData("analyze", "map")]
    [InlineData("analyze", "section")]
    [InlineData("trace")]
    [InlineData("experimental")]
    [InlineData("experimental", "airchamfer-cube")]
    [InlineData("experimental", "airchamfer-corpus")]
    [InlineData("experimental", "prismatic-map")]
    public void Subcommand_Help_Lists_Usage_And_Examples(params string[] prefix)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var args = prefix.Concat(["--help"]).ToArray();

        var exitCode = Aetheris.CLI.CliRunner.Run(args, stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()));
        var text = stdout.ToString();
        Assert.Contains("Usage:", text, StringComparison.Ordinal);
        Assert.Contains("Example", text, StringComparison.Ordinal);
    }


    [Fact]
    public void InteropPrepareStagesAJobWithoutOpeningDesktopSoftware()
    {
        var folder = Directory.CreateTempSubdirectory("cad-prepare-");
        try
        {
            var input = Path.Combine(folder.FullName, "sample.x_b");
            var target = Path.Combine(folder.FullName, "job");
            File.WriteAllBytes(input, [0, 255, 10, 0]);
            string[] args = ["interop", "prepare", target, input, "--json"];
            var output = new StringWriter();
            Assert.Equal(0, CliRunner.Run(args, output, new StringWriter()));
            using var reply = JsonDocument.Parse(output.ToString());
            Assert.Equal("SolidWorks", reply.RootElement.GetProperty("job").GetProperty("host").GetString());
            Assert.Equal(File.ReadAllBytes(input), File.ReadAllBytes(Path.Combine(target, "0.x_b")));
            Assert.Equal(1, CliRunner.Run(args, new StringWriter(), new StringWriter()));
            Assert.Equal(1, CliRunner.Run(["interop", "inspect", input], new StringWriter(), new StringWriter()));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void Invalid_Top_Level_Command_Remains_Nonzero_And_Reports_Usage()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = Aetheris.CLI.CliRunner.Run(["definitely-not-a-command"], stdout, stderr);

        Assert.NotEqual(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stdout.ToString()));
        var text = stderr.ToString();
        Assert.Contains("Unknown command 'definitely-not-a-command'", text, StringComparison.Ordinal);
        Assert.Contains("aetheris --help", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Analyze_Help_Explains_Default_Text_And_Json_Mode()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = Aetheris.CLI.CliRunner.Run(["analyze", "--help"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()));
        var text = stdout.ToString();
        Assert.Contains("default output is human-readable text", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Analyze_Map_Missing_Cols_Has_Clear_Diagnostic()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var stepPath = Path.Combine(RepoRoot, "testdata/step242/golden/firmament-v1/box_basic.step");

        var exitCode = Aetheris.CLI.CliRunner.Run(
            ["analyze", "map", stepPath, "--top", "--rows", "6", "--json"],
            stdout,
            stderr);

        Assert.Equal(1, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stdout.ToString()));
        Assert.Contains("requires both --rows <N> and --cols <N>", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Analyze_Section_Missing_Offset_Has_Clear_Diagnostic()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var stepPath = Path.Combine(RepoRoot, "testdata/step242/golden/firmament-v1/box_basic.step");

        var exitCode = Aetheris.CLI.CliRunner.Run(["analyze", "section", stepPath, "--xy", "--json"], stdout, stderr);

        Assert.Equal(1, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stdout.ToString()));
        Assert.Contains("Analyze section requires --offset <value>", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Analyze_Map_And_Section_Still_Return_Structured_Json_Failure_On_Runtime_Error()
    {
        var missingPath = Path.Combine(RepoRoot, "testdata/step242/golden/firmament-v1/does-not-exist.step");

        var mapStdout = new StringWriter();
        var mapStderr = new StringWriter();
        var mapExitCode = Aetheris.CLI.CliRunner.Run(
            ["analyze", "map", missingPath, "--top", "--rows", "4", "--cols", "4", "--json"],
            mapStdout,
            mapStderr);

        Assert.Equal(1, mapExitCode);
        Assert.True(string.IsNullOrWhiteSpace(mapStderr.ToString()));
        using var mapDoc = JsonDocument.Parse(mapStdout.ToString());
        Assert.False(mapDoc.RootElement.GetProperty("success").GetBoolean());

        var sectionStdout = new StringWriter();
        var sectionStderr = new StringWriter();
        var sectionExitCode = Aetheris.CLI.CliRunner.Run(
            ["analyze", "section", missingPath, "--xy", "--offset", "1.0", "--json"],
            sectionStdout,
            sectionStderr);

        Assert.Equal(1, sectionExitCode);
        Assert.True(string.IsNullOrWhiteSpace(sectionStderr.ToString()));
        using var sectionDoc = JsonDocument.Parse(sectionStdout.ToString());
        Assert.False(sectionDoc.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public void Asm_Export_Missing_Out_Has_Clear_Diagnostic()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var manifestPath = Path.Combine(RepoRoot, "fixtures/Compatibility/Firmasm/LegacyAssembly/examples/occt-nut-bolt/nut-bolt-assembly.firmasm");

        var exitCode = Aetheris.CLI.CliRunner.Run(
            ["asm", "export", manifestPath, "--json"],
            stdout,
            stderr);

        Assert.Equal(1, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stdout.ToString()));
        Assert.Contains("Asm export requires --out <directory>", stderr.ToString(), StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Unable to locate repository root for CLI tests.");
    }
}
