namespace Aetheris.CLI.Tests;

public sealed class BooleanMigrationCommandTests
{
    [Fact]
    public void MigrationPrintsBuildableSourceAndNeverOverwritesFiles()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var input = Path.Combine(root!.FullName, "fixtures/Compatibility/LegacyV1/Examples/boolean_box_cylinder_hole.firmament");
        var dir = Directory.CreateDirectory(Path.Combine(root.FullName, "artifacts/local/tests/migrate", Guid.NewGuid().ToString("N")));
        var output = Path.Combine(dir.FullName, "converted.firmament");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["migrate", input], stdout, stderr));
        Assert.Contains("Compose Body", stdout.ToString());
        Assert.Equal(0, CliRunner.Run(["migrate", input, "--output", output], stdout, stderr));
        Assert.Equal(stdout.ToString(), File.ReadAllText(output));
        Assert.Equal(0, CliRunner.Run(["build", output, "--out", Path.Combine(dir.FullName, "plate.step")], stdout, stderr));
        File.WriteAllText(output, "existing work");
        Assert.NotEqual(0, CliRunner.Run(["migrate", input, "--output", output], stdout, stderr));
        Assert.Equal("existing work", File.ReadAllText(output));
    }
}
