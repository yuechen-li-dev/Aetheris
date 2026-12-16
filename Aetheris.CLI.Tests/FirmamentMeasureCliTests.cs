using System.Text.Json;

namespace Aetheris.CLI.Tests;

public sealed class FirmamentMeasureCliTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory!.FullName;
    }
    private static string Fixture(string name) => Path.Combine(Root(), "fixtures/Regression/Assertions", name + ".firmament");

    [Fact]
    public void MeasureDistinguishesInheritedLimitsFromInspectionResults()
    {
        var path = Path.Combine(Root(), "fixtures/Canonical/PMI/general-geometry.firmament");
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["measure", path, "--json"], output, error));
        using var json = JsonDocument.Parse(output.ToString());
        var root = json.RootElement;
        Assert.False(root.GetProperty("assertionsEvaluated").GetBoolean());
        var axis = root.GetProperty("geometricRequirements").EnumerateArray()
            .Single(g => g.GetProperty("name").GetString() == "BoreSquare");
        Assert.Equal("FinishMill@2.perpendicularity", axis.GetProperty("provenance").GetString());
        Assert.Equal("NominalGeometryChecked", axis.GetProperty("applicability").GetString());
        Assert.Equal("A", axis.GetProperty("datumReferences")[0].GetString());
        Assert.Equal(1989, root.GetProperty("dimensionalRequirements")[0].GetProperty("edition").GetInt32());
    }

    [Fact]
    public void AdapterHoleTemplatesRoundTripAndReportOneLocatedFailure()
    {
        var adapter = Path.Combine(Root(), "fixtures/Regression/DrawingGeneration/counterbored-adapter.firmament");
        var dir = Directory.CreateDirectory(Path.Combine(Root(), "artifacts/local/cnc-tests", Guid.NewGuid().ToString("N")));
        var path = Path.Combine(dir.FullName, "part.firmament");
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["measure", adapter, "--json"], output, error));
        using var measured = JsonDocument.Parse(output.ToString());
        var holes = measured.RootElement.GetProperty("assertionTemplates").EnumerateArray()
            .Select(e => e.GetString()!).Where(s => s.StartsWith("Assert.Near Hole ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(5, holes.Length);
        Assert.Contains(holes, h => h.Contains("mounts_NW") && h.Contains("counterboreDiameter: 11mm") && h.Contains("counterboreDepth: 6.5mm"));
        // Through-hole stations follow the stock, so templates leave them to the holes array.
        Assert.All(holes, h => Assert.DoesNotContain("entry:", h));
        Assert.All(holes, h => Assert.DoesNotContain("depth: ", h.Replace("counterboreDepth: ", "").Replace("countersinkDepth: ", "")));
        var source = File.ReadAllText(adapter);
        source = source.Insert(source.LastIndexOf('}'), string.Join("\n", holes) + "\n");
        File.WriteAllText(path, source);
        Assert.True(CliRunner.Run(["validate", path], output, error) == 0, error.ToString());
        File.WriteAllText(path, source.Replace("center: [6mm, 3mm]", "center: [-6mm, 3mm]"));
        Assert.Equal(1, CliRunner.Run(["validate", path], output, error));
        const string code = "firmament-v2-assert-hole-failed";
        Assert.Equal(2, error.ToString().Split(code).Length);
        Assert.Contains("sensor.Center", error.ToString());
        Assert.Contains("measured [6, 3]", error.ToString());
    }

    [Fact]
    public void CompilerMeasurementsProvideCopyableAssertionsAndDiscloseTheirLevel()
    {
        var output = new StringWriter(); var error = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["measure", Fixture("box"), "--json"], output, error));
        Assert.Empty(error.ToString());
        using var json = JsonDocument.Parse(output.ToString()); var root = json.RootElement;
        Assert.Equal("MeasuredNotAsserted", root.GetProperty("status").GetString());
        Assert.False(root.GetProperty("assertionsEvaluated").GetBoolean());
        Assert.Equal(480, root.GetProperty("volume").GetProperty("valueMm3").GetDouble());
        Assert.Equal(3, root.GetProperty("assertionTemplates").GetArrayLength());
        Assert.Contains("expected: 480mm^3", root.GetProperty("assertionTemplates")[0].GetString());
        Assert.Equal(6, root.GetProperty("topology").GetProperty("faces").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValidateAndBuildRejectTheSameFailedAssertionOnItsAuthoredLine(bool withExpansion)
    {
        var scratch = Path.Combine(Root(), "artifacts/local/tests/assertions", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var path = Path.Combine(scratch, "bad.firmament"); var destination = Path.Combine(scratch, "bad.step");
            var source = (withExpansion ? "Record Unused { value: Length }\n" : "")
                + File.ReadAllText(Fixture("box")).Replace("expected: 480mm^3", "expected: 479mm^3", StringComparison.Ordinal);
            File.WriteAllText(path, source);
            var expectedLine = source[..source.IndexOf("Assert Volume", StringComparison.Ordinal)].Count(c => c == '\n') + 1;
            foreach (var command in new[] { "validate", "build" })
            {
                var output = new StringWriter(); var error = new StringWriter();
                Assert.Equal(1, CliRunner.Run(command == "build" ? [command, path, "--out", destination, "--json"] : [command, path, "--json"], output, error));
                using var json = JsonDocument.Parse(output.ToString()); var root = json.RootElement;
                if (root.TryGetProperty("firmamentV2Validation", out var validation)) root = validation;
                var failure = root.GetProperty("diagnostics").EnumerateArray().Single(d => d.GetProperty("code").GetString() == "firmament-v2-assert-volume-failed");
                Assert.Equal(expectedLine, failure.GetProperty("line").GetInt32());
            }
            Assert.False(File.Exists(destination));
            var measured = new StringWriter(); var measureError = new StringWriter();
            Assert.Equal(0, CliRunner.Run(["measure", path, "--json"], measured, measureError));
            using var report = JsonDocument.Parse(measured.ToString());
            Assert.False(report.RootElement.GetProperty("assertionsEvaluated").GetBoolean());
        }
        finally { Directory.Delete(scratch, true); }
    }

    [Fact]
    public void AssemblyValidationBuildAndInspectionEnforceTheSameStackupAndPreserveItsSpan()
    {
        var scratch = Path.Combine(Root(), "artifacts/local/tests/assertions", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var source = File.ReadAllText(Path.Combine(Root(), "fixtures/Canonical/Assembly/template-block-pair.firmament"))
                .Replace("Between:", "between:", StringComparison.Ordinal)
                .Replace("Require: Clearance >= 2mm", "require: clearance >= 3mm", StringComparison.Ordinal);
            var path = Path.Combine(scratch, "bad-stackup.firmament"); var destination = Path.Combine(scratch, "bad.step");
            File.WriteAllText(path, source);
            foreach (var command in new[] { "validate", "build", "inspect" })
            {
                var output = new StringWriter(); var error = new StringWriter();
                var args = command == "inspect" ? new[] { "asm", "inspect", path, "--json" }
                    : command == "build" ? [command, path, "--out", destination, "--json"] : [command, path, "--json"];
                Assert.Equal(1, CliRunner.Run(args, output, error));
                using var json = JsonDocument.Parse(output.ToString());
                var failure = json.RootElement.GetProperty("diagnostics").EnumerateArray()
                    .Single(d => d.GetProperty("code").GetString() == "assembly-tolerance-assertion-failure");
                Assert.Contains("worst-case minimum 2", failure.GetProperty("message").GetString());
                var span = failure.GetProperty("sourceSpan");
                Assert.StartsWith("Assert ToleranceStackup", source.Substring(span.GetProperty("start").GetInt32(), span.GetProperty("length").GetInt32()));
                if (command == "inspect")
                {
                    var stack = json.RootElement.GetProperty("assemblyIr").GetProperty("toleranceStackups")[0];
                    Assert.Equal(2, stack.GetProperty("worstCaseMinimum").GetDouble());
                    Assert.False(stack.GetProperty("passed").GetBoolean());
                }
            }
            Assert.False(File.Exists(destination));
        }
        finally { Directory.Delete(scratch, true); }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void SdfMeasuresTheExportedHolesAndExplainsItsCompleteBoundaryQualification()
    {
        var output = new StringWriter(); var error = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["measure", Fixture("through-hole-plate"), "--sdf", "--error", "20", "--json"], output, error));
        using var json = JsonDocument.Parse(output.ToString());
        var volume = json.RootElement.GetProperty("volume");
        Assert.InRange(80 * 50 * 8 - Math.PI * 16 * 8,
            volume.GetProperty("lowerBoundMm3").GetDouble(), volume.GetProperty("upperBoundMm3").GetDouble());
        Assert.False(volume.GetProperty("budgetExhausted").GetBoolean());
        Assert.Equal("CompleteFinalBrepRectangularStockThroughHoles", volume.GetProperty("fieldQualification").GetString());
        Assert.Equal(7, volume.GetProperty("fieldCoveredFaceCount").GetInt32());
        Assert.Equal(64, volume.GetProperty("fieldSourceStepSha256").GetString()!.Length);
    }

    [Fact]
    public void SdfMeasurementCarriesUncertaintyAndKeepsMeshComparisonDiagnosticOnly()
    {
        var output = new StringWriter(); var error = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["measure", Fixture("sphere"), "--sdf", "--compare-mesh", "--error", "50", "--json"], output, error));
        using var json = JsonDocument.Parse(output.ToString()); var root = json.RootElement;
        var volume = root.GetProperty("volume");
        var expected = 4 * Math.PI * 1000 / 3;
        Assert.InRange(expected, volume.GetProperty("lowerBoundMm3").GetDouble(), volume.GetProperty("upperBoundMm3").GetDouble());
        Assert.True(volume.GetProperty("authoritative").GetBoolean());
        Assert.Equal("SdfAdaptiveOccupiedVolumeInterval", volume.GetProperty("method").GetString());
        Assert.False(volume.GetProperty("budgetExhausted").GetBoolean());
        Assert.InRange(volume.GetProperty("errorBoundMm3").GetDouble(), 0, 50);
        Assert.True(volume.GetProperty("regionsVisited").GetInt32() < 100_001);
        Assert.True(volume.GetProperty("affineCutRegions").GetInt32() > 0);
        Assert.True(root.TryGetProperty("meshComparison", out _));
    }
}
