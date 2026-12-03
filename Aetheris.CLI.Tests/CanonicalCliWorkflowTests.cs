using System.Text.Json;

namespace Aetheris.CLI.Tests;

public sealed class CanonicalCliWorkflowTests
{
    [Fact]
    public void Build_Defaults_To_Adjacent_Step_And_Reports_It()
    {
        var directory = Path.Combine(Path.GetTempPath(), "aetheris cli space " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var source = Path.Combine(directory, "plate.firmament");
        var output = Path.ChangeExtension(source, ".step");
        File.WriteAllText(source, """
            Model Plate {
                Units: mm
                Box Body { Size: [10mm, 20mm, 3mm] }
            }
            """);

        try
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exitCode = Aetheris.CLI.CliRunner.Run(["build", source], stdout, stderr);

            Assert.Equal(0, exitCode);
            Assert.True(File.Exists(output), stderr.ToString());
            Assert.Contains("STEP: " + output, stdout.ToString(), StringComparison.Ordinal);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Inspect_Firmament_Reports_Semantic_Model_As_Json()
    {
        var source = Path.Combine(Path.GetTempPath(), $"inspect-{Guid.NewGuid():N}.firmament");
        File.WriteAllText(source, """
            Model Plate {
                Units: mm
                Box Body { Size: [10mm, 20mm, 3mm] }
            }
            """);
        try
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exitCode = Aetheris.CLI.CliRunner.Run(["inspect", source, "--json"], stdout, stderr);

            Assert.Equal(0, exitCode);
            Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()));
            using var document = JsonDocument.Parse(stdout.ToString());
            Assert.Equal("inspect", document.RootElement.GetProperty("command").GetString());
            Assert.True(document.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("Plate", document.RootElement.GetProperty("model").GetString());
        }
        finally { File.Delete(source); }
    }

    [Fact]
    public void Inspect_Firmament_Reports_Built_Open_Grooves_And_Drills()
    {
        var root = FindRepositoryRoot();
        var source = Path.Combine(root, "fixtures", "Regression", "Decompile", "ctc-04.firmament");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(0, Aetheris.CLI.CliRunner.Run(["inspect", source, "--json"], stdout, stderr));
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()), stderr.ToString());

        using var json = JsonDocument.Parse(stdout.ToString());
        var inspection = json.RootElement;
        Assert.True(inspection.GetProperty("success").GetBoolean());
        Assert.Equal("Ctc04MachinedPlate", inspection.GetProperty("model").GetString());
        var body = Assert.Single(inspection.GetProperty("bodies").EnumerateArray());
        Assert.Equal("Compose", body.GetProperty("kind").GetString());
        var features = inspection.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()).ToArray();
        Assert.Contains("Groove RailChannel", features);
        Assert.Contains("Groove SecondRailChannel", features);
        Assert.Contains("Hole RailCrossDrill", features);
        Assert.Contains("Hole SecondRailCrossDrill", features);
        Assert.Contains("Hole RightWedgePilots_Nose", features);
        Assert.Contains("Hole LeftWedgeCounterbores_Far", features);
        Assert.Contains("EdgeFinish PlatformRim", features);
        Assert.Contains("EdgeFinish RightSideMouth", features);
        Assert.Contains("EdgeFinish LeftSideMouth", features);
        Assert.Empty(inspection.GetProperty("diagnostics").EnumerateArray());
    }

    [Fact]
    public void Inspect_Firmament_Resolves_Shipped_Standard_Library_Consumers()
    {
        var root = FindRepositoryRoot();
        var source = Path.Combine(root, "fixtures", "Canonical", "Integration", "standard-products", "mounting-plate-library-use.firmament");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = Aetheris.CLI.CliRunner.Run(["inspect", source, "--json"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()), stderr.ToString());
        using var document = JsonDocument.Parse(stdout.ToString());
        Assert.True(document.RootElement.GetProperty("success").GetBoolean());
        Assert.Contains(document.RootElement.GetProperty("templateInstances").EnumerateArray(),
            instance => instance.GetProperty("template").GetString() == "MountingPlateTemplate");
        Assert.DoesNotContain(document.RootElement.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetString() == "firmament-v2-parse-failed");
    }

    [Fact]
    public void Validate_Firmament_Resolves_Shipped_Standard_Library_Consumers()
    {
        var root = FindRepositoryRoot();
        var source = Path.Combine(root, "fixtures", "Canonical", "Integration", "standard-products", "mounting-plate-library-use.firmament");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = Aetheris.CLI.CliRunner.Run(["validate", source, "--json"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()), stderr.ToString());
        using var document = JsonDocument.Parse(stdout.ToString());
        Assert.Equal("valid", document.RootElement.GetProperty("firmamentV2Validation").GetProperty("status").GetString());
    }

    [Fact]
    public void Inspect_Firmament_Reports_Retained_Pattern_Inventory()
    {
        var root = FindRepositoryRoot();
        var source = Path.Combine(root, "fixtures", "Canonical", "Integration", "standard-products", "flanged-adapter-eight-pattern.firmament");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = Aetheris.CLI.CliRunner.Run(["inspect", source, "--json"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()), stderr.ToString());
        using var document = JsonDocument.Parse(stdout.ToString());
        var pattern = Assert.Single(document.RootElement.GetProperty("patterns").EnumerateArray());
        Assert.Equal("BoltPattern", pattern.GetProperty("name").GetString());
        Assert.Equal("FlangeBolt", pattern.GetProperty("generator").GetString());
        Assert.Equal(8, pattern.GetProperty("count").GetInt32());
    }

    [Fact]
    public void Inspect_ConceptPath_ReportsTypedCapabilitiesMembersAndConsumers()
    {
        var root = FindRepositoryRoot();
        var source = Path.Combine(root, "fixtures", "Regression", "CanonicalGeometry", "concept-path-compose-profile.firmament");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = Aetheris.CLI.CliRunner.Run(["inspect", source, "--json"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()));
        using var document = JsonDocument.Parse(stdout.ToString());
        var path = Assert.Single(document.RootElement.GetProperty("conceptPaths").EnumerateArray());
        Assert.Contains(path.GetProperty("capabilities").EnumerateArray(), value => value.GetString() == "ComposeProfileOperand");
        Assert.Contains(path.GetProperty("exposedMembers").EnumerateArray(), member => member.GetProperty("stableId").GetString() == "PlateOutline.South");
        Assert.Contains(path.GetProperty("consumers").EnumerateArray(), consumer => consumer.GetProperty("kind").GetString() == "ComposeOperation");
    }

    [Fact]
    public void Inspect_RadialPath_ReportsOrderedLapAndStart()
    {
        var source = Path.Combine(FindRepositoryRoot(), "fixtures", "Canonical", "Features", "PathFeatures", "bull-nose-flower-groove.firmament");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = Aetheris.CLI.CliRunner.Run(["inspect", source, "--json"], stdout, stderr);
        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()), stderr.ToString());
        using var document = JsonDocument.Parse(stdout.ToString());
        var paths = document.RootElement.GetProperty("conceptPaths").EnumerateArray().ToArray();
        var lap = Assert.Single(paths, path => path.GetProperty("name").GetString() == "Petals");
        Assert.Equal(42d, lap.GetProperty("startX").GetDouble(), 9);
        Assert.Equal(0d, lap.GetProperty("startY").GetDouble(), 9);
        var entries = lap.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(18, entries.Length);
        Assert.Equal(42d, entries[^1].GetProperty("endX").GetDouble(), 9);
        Assert.Equal(0d, entries[^1].GetProperty("endY").GetDouble(), 9);
    }

    [Fact]
    public void Analyze_Rejects_Firmament_With_A_Clear_Route_Hint()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = Aetheris.CLI.CliRunner.Run(["analyze", "part.firmament"], stdout, stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("STEP", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not find the Aetheris repository root.");
    }
}
