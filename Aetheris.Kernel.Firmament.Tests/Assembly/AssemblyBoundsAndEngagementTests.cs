using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class AssemblyBoundsAndEngagementTests
{
    private static string Stage => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/AssemblyInterfaces/planetary-engagement.firmament"));

    [Fact]
    public void CircularSeamDoesNotCollapseTheLocalOrRotatedWorldBounds()
    {
        var result = new AssemblyM1Pipeline().Compile("""
            Units: mm
            Template<R: Length> Struct Pin {
                Circle2 Rim { center: [0mm,0mm]; radius: R }
                Profile Cap { Loop Outer { Rim |> TraceLoop } }
                Extrude Body { profile: Cap; from: 0mm; to: 5mm }
            }
            Assembly Mount {
                <Assembly Mount>
                    <Part A = Pin<R:8mm>></Part>
                    <Part B = Pin<R:8mm>> Placement ImportedOccurrence = [1,0,0,0, 0,0,1,0, 0,-1,0,0, 42,10,3,1]; </Part>
                </Assembly>
                Anchor: Mount.A;
            }
            """);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var artifact = result.Geometry!.Artifact;
        var local = Assert.Single(artifact.Definitions).Metrics;
        Assert.Equal("ExactRuledBoundaryEdgeExtrema", local.BoundsMethod);
        Assert.Equal(new double[] { -8, -8, 0 }, local.Minimum);
        Assert.Equal(new double[] { 8, 8, 5 }, local.Maximum);
        var rotated = Assert.Single(artifact.Instances, i => i.InstanceStableId == "assembly-instance:Mount.B").Metrics;
        Assert.Equal(new double[] { 34, 5, -5 }, rotated.Minimum);
        Assert.Equal(new double[] { 50, 10, 11 }, rotated.Maximum);
    }

    [Theory]
    [InlineData("10")]
    [InlineData("-10")]
    [InlineData("30")]
    public void EveryEquivalentPlanetIndexPassesAllSixMeshes(string phase)
    {
        var result = new AssemblyM1Pipeline().Compile(Stage.Replace("Phase: 10deg", $"Phase: {phase}deg"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var checks = result.Ir!.Mates.Where(m => m.GearResult is not null).ToArray();
        Assert.Equal(6, checks.Length);
        Assert.All(checks, m => Assert.Equal("aligned", m.GearResult!.Engagement!.Status));
        var ring = Assert.Single(result.Geometry!.Artifact.Instances, i => i.InstanceStableId == "assembly-instance:Planetary.Annulus").Metrics;
        Assert.Equal("ConservativeSupportEnvelope", ring.BoundsMethod);
        Assert.Equal(new double[] { -69, -69, 0 }, ring.Minimum);
        Assert.Equal(new double[] { 69, 69, 10 }, ring.Maximum);
    }

    [Fact]
    public void NestedWheelClockingContributesEvenWhenTheExposedAxisIsUnchanged()
    {
        // A quarter turn of an 18-tooth gear advances four and a half pitches.
        var rotated = Stage.Replace("<Part Wheel = Satellite></Part>",
            "<Part Wheel = Satellite>Placement ImportedOccurrence = [0,1,0,0, -1,0,0,0, 0,0,1,0, 0,0,0,1];</Part>")
            .Replace("Anchor: Cell.Wheel;", "Anchor: Cell;");
        var corrected = new AssemblyM1Pipeline().Compile(rotated.Replace("Phase: 10deg", "Phase: 0deg"));
        Assert.True(corrected.IsSuccess, string.Join("\n", corrected.Diagnostics));
        var doubled = new AssemblyM1Pipeline().Compile(rotated);
        Assert.False(doubled.IsSuccess);
        Assert.Equal(6, doubled.Diagnostics.Count(d => d.Code == "firmament-gear-engagement-mismatch"));
    }

    [Fact]
    public void ToothOnToothFailsAllSixAssertionsAndCannotExport()
    {
        var result = new AssemblyM1Pipeline().Compile(Stage.Replace("Phase: 10deg", "Phase: 0deg"));
        Assert.False(result.IsSuccess);
        var failures = result.Diagnostics.Where(d => d.Code == "firmament-gear-engagement-mismatch").ToArray();
        Assert.Equal(6, failures.Length);
        Assert.All(failures, d =>
        {
            Assert.Equal(AssemblyDiagnosticSeverity.Error, d.Severity);
            Assert.Contains("allowance +/-0.12 mm", d.Message);
            Assert.Contains("by 10 deg", d.Message);
        });
        Assert.False(AssemblyIrAp242Exporter.Export(result).IsSuccess);
    }

    [Theory]
    [InlineData("10.1", "0", "phase-mismatch", false)]
    [InlineData("10.1", "0.1", "aligned", true)]
    [InlineData("11", "1", "target-outside-backlash", false)]
    [InlineData("0", null, "outside-backlash", true)]
    public void BacklashCannotOverrideAnAssertionOrViceVersa(string phase, string? expected, string status, bool success)
    {
        var source = Stage.Replace("Phase: 10deg", $"Phase: {phase}deg")
            .Replace("EngagementPhase: 0deg;", expected is null ? "" : $"EngagementPhase: {expected}deg;");
        var result = new AssemblyM0Compiler().Compile(new AssemblyM0Parser().Parse(source).Source!);
        Assert.Equal(success, result.IsSuccess);
        var meshes = result.Ir!.Mates.Where(m => m.GearResult is not null).ToArray();
        Assert.Equal(6, meshes.Length);
        foreach (var mesh in meshes)
        {
            Assert.Equal("compatible", mesh.GearResult!.CompatibilityStatus);
            Assert.Equal(status, mesh.GearResult.Engagement!.Status);
            Assert.Equal(0.12, mesh.GearResult.Engagement.AllowanceMm, 6);
        }
        if (expected is null)
            Assert.Equal(6, result.Diagnostics.Count(d => d.Code == "firmament-gear-engagement-mismatch" && d.Severity == AssemblyDiagnosticSeverity.Warning));
    }
}
