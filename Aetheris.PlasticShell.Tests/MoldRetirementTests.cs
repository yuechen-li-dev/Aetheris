using Aetheris.Kernel.Core.Step242;
using Xunit;

namespace Aetheris.PlasticShell.Tests;

public sealed class MoldRetirementTests
{
    [Theory]
    [InlineData("drafted-round-cup", 0, 0, 10592.532183829)]
    [InlineData("drafted-cover-standoff", 1, 0, 18442.164531617)]
    [InlineData("drafted-cover-rib", 2, 1, 20332.680943634)]
    [InlineData("drafted-cover-rib-fan", 4, 3, 32000.274876453)]
    [InlineData("drafted-electronics-enclosure", 4, 3, 37248.364157227)]
    [InlineData("rib-standoff-junction", 3, 2, 23020.133220903)]
    [Trait("Category", "Slow")]
    public void ComposeReproducesTheRetiredPartAndTooling(string fixture, int standoffs, int ribs, double referenceVolume)
    {
        var result = MoldFixtures.Compile(Fixture(fixture));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var report = result.Report!;
        Assert.Equal("ComposePlan", report.Provenance!.InteriorOwnership);
        Assert.Empty(report.Provenance.SampledDisagreements);
        Assert.True(report.Summary.VolumeEvaluation!.Exact);
        Assert.Equal(referenceVolume, report.Summary.Volume, 1e-6);
        Assert.Equal(0, report.Summary.UndercutFaces);
        Assert.Single(report.Gates!);
        Assert.All(report.Ejectors!, pin => Assert.Null(pin.Problem));
        Assert.Equal(standoffs, (report.Interior ?? []).Count(f => f.Kind == "Standoff"));
        Assert.Equal(ribs, (report.Interior ?? []).Count(f => f.Kind == "Rib"));

        var step = result.PartStep!;
        Assert.DoesNotContain("RATIONAL_B_SPLINE_SURFACE", step, StringComparison.Ordinal);
        var imported = Step242Importer.ImportBody(step);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Bodies);
        Assert.Single(imported.Value.Topology.Shells);

        var pmi = Step242SemanticPmiInspector.Inspect(step);
        Assert.True(pmi.Success);
        Assert.Single(pmi.Items, item => item.Name.StartsWith("mold:", StringComparison.Ordinal));
        var gate = Assert.Single(pmi.Items, item => item.Name.StartsWith("gate:", StringComparison.Ordinal));
        Assert.Single(gate.GeometricFaceEntityIds);
        var mounts = pmi.Items.Where(item => item.Name.StartsWith("standoff:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(standoffs, mounts.Length);
        var claimed = new HashSet<int>();
        foreach (var mount in mounts)
        {
            Assert.NotEmpty(mount.GeometricFaceEntityIds);
            Assert.All(mount.GeometricFaceEntityIds, id => Assert.True(claimed.Add(id)));
        }
        if (ribs > 0)
        {
            var network = Assert.Single(pmi.Items, item => item.Name.StartsWith("autorib:", StringComparison.Ordinal));
            Assert.NotEmpty(network.GeometricFaceEntityIds);
            Assert.All(network.GeometricFaceEntityIds, id => Assert.DoesNotContain(id, claimed));
        }
    }

    [Fact]
    public void AMoldedExtrude_WritesItsMoldNotesToStep()
    {
        var result = MoldFixtures.Compile(Fixture("gated-plate"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var pmi = Step242SemanticPmiInspector.Inspect(result.PartStep!);
        Assert.Single(pmi.Items, item => item.Name.StartsWith("mold:", StringComparison.Ordinal));
        Assert.Single(Assert.Single(pmi.Items, item => item.Name.StartsWith("gate:", StringComparison.Ordinal)).GeometricFaceEntityIds);
        Assert.Equal(2, pmi.Items.Count(item => item.Name.StartsWith("ejector-pin:", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("drafted-round-cup", "radius: 30mm", "radius: 1mm", MoldDiagnosticCodes.PartBuildFailed, "hollow-wall-offset-collapse")]
    [InlineData("drafted-round-cup", "MinimumDraft: 3deg;", "MinimumDraft: 8deg;", MoldDiagnosticCodes.DraftInsufficient, "8")]
    [InlineData("drafted-round-cup", "at: face(+Z)", "origin: [0mm, 0mm, 15mm]; normal: [1, 0, 0]", MoldDiagnosticCodes.PartingInvalid, "its normal is the pull")]
    [InlineData("drafted-round-cup", "[0mm, 31.5mm, 15mm]", "[0mm, 0mm, 5mm]", MoldDiagnosticCodes.GateMisplaced, "off the part")]
    [InlineData("drafted-round-cup", "[0mm, 0mm, 2mm]", "[40mm, 0mm, 2mm]", MoldDiagnosticCodes.EjectorMisplaced, "off the part")]
    [InlineData("drafted-round-cup", "draft: -5.7105931375deg", "draft: 3.81407483429deg", MoldDiagnosticCodes.Undercut, "cannot release")]
    [InlineData("drafted-cover-standoff", "center: [0mm, 0mm]; radius: 3.5mm", "center: [38mm, 0mm]; radius: 3.5mm", MoldDiagnosticCodes.PartBuildFailed, "hollow-interior-outside-body")]
    [InlineData("drafted-cover-rib-fan", "radius: 3.5mm", "radius: 6mm", MoldDiagnosticCodes.BossWallTooThick, "at its root")]
    [InlineData("drafted-electronics-enclosure", "gate: MainGate; width:", "gate: MainGate; keepOut: [perimeter-ring, gate-fan, shortest-tree]; width:", MoldDiagnosticCodes.AutoRibNoEligibleNetwork, "kept out")]
    public void TheReplacementChecksTheRetiredFailureModes(string fixture, string from, string to, string code, string reason)
    {
        var path = Fixture(fixture);
        var source = File.ReadAllText(path).Replace("stage: Prototype", "stage: Tooling", StringComparison.Ordinal);
        Assert.Contains(from, source, StringComparison.Ordinal);
        source = source.Replace(from, to, StringComparison.Ordinal);
        if (fixture == "drafted-cover-standoff")
            source = source.Replace("center: [0mm, 0mm]; radius: 1.5mm", "center: [38mm, 0mm]; radius: 1.5mm", StringComparison.Ordinal);
        if (fixture == "drafted-cover-rib-fan")
            source = source.Replace("radius: 1.5mm", "radius: 1mm", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, path);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == code && d.Severity == PlasticDiagnosticSeverity.Error
            && d.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("height: 4mm; draft: 0deg", "height: 4mm; draft: 1deg", "compose-draft-curved-junction")]
    [InlineData("[0mm, 12mm, 2mm]", "[0mm, 0mm, 2mm]", MoldDiagnosticCodes.EjectorMisplaced)]
    [Trait("Category", "Slow")]
    public void AutoRibRejectsAFailingCandidateBeforeItCanPublishASidecar(string from, string to, string reason)
    {
        var path = Fixture("drafted-cover-rib");
        var source = File.ReadAllText(path)
            .ReplaceLineEndings("\n")
            .Replace("    Rib Support_A_B { profile: Support_A_BFootprint; height: 4mm; draft: 0deg }\n", "", StringComparison.Ordinal)
            .Replace("stage: Prototype", "stage: Tooling", StringComparison.Ordinal);
        Assert.Contains(from, source, StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source.Replace(from, to, StringComparison.Ordinal), path);
        var autoRib = Assert.Single(result.Report!.AutoRibs!);
        Assert.Null(autoRib.Selected);
        Assert.Null(autoRib.PartSource);
        Assert.All(autoRib.Candidates, candidate =>
            Assert.Contains(candidate.Rejections, rejection => rejection.Contains(reason, StringComparison.Ordinal)));
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.AutoRibNoEligibleNetwork && d.Severity == PlasticDiagnosticSeverity.Error);
    }

    [Fact]
    public void AConnectedTreeCanReplaceTheRetiredCandidates()
    {
        var path = Fixture("drafted-cover-rib");
        var source = File.ReadAllText(path).ReplaceLineEndings("\n")
            .Replace("    Rib Support_A_B { profile: Support_A_BFootprint; height: 4mm; draft: 0deg }\n", "", StringComparison.Ordinal)
            .Replace("[-18mm, 0mm]", "[-15mm, 0mm]", StringComparison.Ordinal)
            .Replace("[18mm, 0mm]", "[15mm, 0mm]", StringComparison.Ordinal)
            .Replace("gate: RearGate; width:", "gate: RearGate; keepOut: [perimeter-ring, gate-fan]; width:", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, path);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var network = Assert.Single(result.Report!.AutoRibs!);
        Assert.Equal("shortest-tree", network.Selected);
        Assert.Single(network.Selection);
        Assert.NotNull(network.PartSource);
    }

    [Fact]
    public void MoldStepNotesCoexistWithAuthoredPmi()
    {
        var path = Fixture("drafted-round-cup");
        var source = File.ReadAllText(path).Replace("  Profile outline",
            "  Pmi { Note Process { text: \"Authored process note\" } }\n  Profile outline", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, path);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var pmi = Step242SemanticPmiInspector.Inspect(result.PartStep!);
        Assert.True(pmi.Success);
        Assert.Contains(pmi.Items, item => item.Name == "Process");
        Assert.Contains(pmi.Items, item => item.Name == "gate:RearGate");
    }

    private static string Fixture(string name) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "Canonical", "Mold", $"{name}.firmament"));
}
