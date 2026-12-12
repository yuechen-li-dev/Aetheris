using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class FirmamentAssertionsTests
{
    private static string Source(string name) => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/Assertions/" + name + ".firmament"));

    [Fact]
    public void NamedMeasurementsUseTheFinalRimsAndResolvePatternMembers()
    {
        var source = Source("named-holes");
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        Assert.Equal(2, built.Value.GeometryAssertions.Count);
        var holes = new FirmamentMeasurements(built.Value).Holes;
        Assert.Equal(3, holes.Count);
        var left = Assert.Single(holes, h => h.Name == "mounts_Left");
        Assert.Equal([-18d, 0, 10], left.EntryMm);
        Assert.Equal([-18d, 0, 0], left.ExitMm);
        Assert.Equal([0d, 0, -1], left.Axis);
        Assert.Equal(6, left.DiameterMm);
        Assert.Equal(4, left.CounterboreDepthMm);
        Assert.Null(left.CountersinkDepthMm);
        var mirrored = source.Replace("center: Point2(6mm, 3mm); diameter: 5mm; end", "center: Point2(-6mm, 3mm); diameter: 5mm; end");
        Assert.Contains(FirmamentBuildAndExport.CompileSource(mirrored).Diagnostics,
            d => d.Message.Contains("sensor.Center") && d.Message.Contains("[-6, 3]"));
        Assert.Equal(-6, FirmamentHoleMeasurement.MeasureAll(FirmamentBuildAndExport.CompileForMeasurement(mirrored).Value)
            .Single(h => h.Name == "sensor").EntryMm[0]);
    }

    [Fact]
    public void NamedHoleExpectationsFollowTheParameterAndCatchAFrozenCoordinate()
    {
        var source = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
            "fixtures/Regression/OrientedComposeHoles/parametric-traced-bracket-finished.firmament"));
        var checkedPart = source.Insert(source.LastIndexOf('}'),
            "  Assert.Near Hole mount { center: Point2(13mm, width / 2); diameter: 4mm; tolerance: 0.001mm }\n");
        Assert.True(FirmamentBuildAndExport.CompileSource(checkedPart).IsSuccess);
        var wider = checkedPart.Replace("width: Length = 20mm", "width: Length = 26mm");
        Assert.Contains(FirmamentBuildAndExport.CompileSource(wider).Diagnostics,
            d => d.Message.Contains("mount.Center") && d.Message.Contains("[13, 13]"));
        var following = wider.Replace("Point2(13mm, 10mm)", "Point2(13mm, width / 2)");
        var built = FirmamentBuildAndExport.CompileSource(following);
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        Assert.Equal([13d, 13], Assert.Single(new FirmamentMeasurements(built.Value).Holes).CenterMm);
        Assert.False(FirmamentBuildAndExport.CompileSource(following.Replace("width / 2); diameter: 4mm", "missing / 2); diameter: 4mm")).IsSuccess);
    }

    [Theory]
    [InlineData("counterboreDepth: 4mm", "counterboreDepth: 3mm")]
    [InlineData("counterboreDepth: 4mm", "countersinkDepth: 4mm")]
    [InlineData("Hole mounts_Right", "Hole Missing")]
    [InlineData("tolerance: 0.001mm", "tolerance: 0mm")]
    [InlineData("tolerance: 0.001mm", "tolerance: 1deg")]
    [InlineData("tolerance: 0.001mm", "")]
    [InlineData("entry: [18mm, 0mm, 10mm]", "entry: [18mm, 0mm]")]
    public void NamedHoleChecksFailClosed(string before, string after)
    {
        var original = Source("named-holes");
        var start = original.IndexOf("Assert.Near", StringComparison.Ordinal);
        var source = original[..start] + original[start..].Replace(before, after);
        Assert.NotEqual(original, source);
        Assert.False(FirmamentBuildAndExport.CompileSource(source).IsSuccess);
    }

    [Fact]
    public void CountersinkDepthIsMeasuredToTheShaftJunction()
    {
        var source = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Features/Holes/countersink.firmament"));
        var check = "Assert.Near Hole Mount { countersinkDiameter: 14mm; countersinkDepth: 4mm; tolerance: 0.001mm }";
        var built = FirmamentBuildAndExport.CompileSource(source.Insert(source.LastIndexOf('}'), check));
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        Assert.Equal(4, Assert.Single(new FirmamentMeasurements(built.Value).Holes).CountersinkDepthMm);
    }

    [Fact]
    public void FilletVolumeIsMeasuredFromItsBoundaryAndAWrongAssertionFails()
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/CanonicalGeometry/profile-fillet-convex-two-segment-top.firmament");
        var source = File.ReadAllText(path);
        var accepted = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(accepted.IsSuccess, string.Join("; ", accepted.Diagnostics.Select(d => d.Message)));
        var measurements = new FirmamentMeasurements(accepted.Value);
        var measured = measurements.Volume();
        Assert.Equal("ExactBoundaryIntegral", measured.Method);
        // Against the independent tessellated estimate of the same body.
        var mesh = Aetheris.Kernel.Core.Brep.Verification.BrepMassProperties.Evaluate(measurements.Body);
        Assert.InRange(measured.ValueMm3!.Value / mesh.AbsoluteVolume, 0.995, 1.005);
        source = source.Insert(source.LastIndexOf('}'), "Assert Volume Body { expected: 1mm^3 tolerance: 0mm^3 }\n");
        var rejected = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(rejected.IsSuccess);
        Assert.Contains(rejected.Diagnostics, d => d.Message.StartsWith("firmament-v2-assert-volume-failed:", StringComparison.Ordinal));
        Assert.Equal(accepted.Value.StepText, FirmamentBuildAndExport.CompileForMeasurement(source).Value.StepText);
    }

    [Fact]
    public void ExactVolumeBoundsAndTopologyGateTheRealCompilationWithoutChangingGeometry()
    {
        var source = Source("box");
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        Assert.True(Assert.Single(built.Value.Assertions!).Passed);
        Assert.Equal("Passed", built.Value.Assertions![0].VerificationStatus);
        Assert.Equal(2, built.Value.GeometryAssertions.Count);
        Assert.All(built.Value.GeometryAssertions, a => Assert.True(a.Passed));
        var measured = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(measured.IsSuccess);
        Assert.Equal(measured.Value.StepText, built.Value.StepText);
        var report = new FirmamentMeasurements(measured.Value);
        Assert.Equal("Body", report.TargetBodyId);
        Assert.Equal(480, report.Volume().ValueMm3);
        Assert.Equal([-5d, -4, 0], report.Bounds!.MinimumMm);
    }

    [Fact]
    public void AThroughHoleRemovesTheAnalyticCylinderVolumeAndPreservesStockBounds()
    {
        var source = Source("through-hole-plate");
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        var measured = new FirmamentMeasurements(built.Value);
        Assert.InRange(Math.Abs(measured.Volume().ValueMm3!.Value - (80 * 50 * 8 - Math.PI * 4 * 4 * 8)), 0, 1e-8);
        Assert.Equal([-40d, -25, 0], measured.Bounds!.MinimumMm);
        Assert.Equal([40d, 25, 8], measured.Bounds.MaximumMm);
        Assert.All(built.Value.GeometryAssertions, a => Assert.True(a.Passed));
        Assert.Equal(FirmamentBuildAndExport.CompileForMeasurement(source).Value.StepText, built.Value.StepText);
    }

    [Theory]
    [InlineData("expected: 480mm^3", "expected: 479mm^3", "firmament-v2-assert-volume-failed", "\n")]
    [InlineData("faces: 6", "faces: 5", "firmament-v2-assert-topology-failed", "\n")]
    [InlineData("max: [5mm", "max: [6mm", "firmament-v2-assert-bounds-failed", "\n")]
    [InlineData("expected: 480mm^3", "expected: 479mm^3", "firmament-v2-assert-volume-failed", "\r\n")]
    [InlineData("faces: 6", "faces: 5", "firmament-v2-assert-topology-failed", "\r\n")]
    [InlineData("max: [5mm", "max: [6mm", "firmament-v2-assert-bounds-failed", "\r\n")]
    public void FalseAssertionsFailAtTheirOwnSourceSpan(string before, string after, string code, string newline)
    {
        var source = Source("box").ReplaceLineEndings(newline).Replace(before, after, StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(built.IsSuccess);
        var diagnostic = Assert.Single(built.Diagnostics.Where(d => d.Message.StartsWith(code, StringComparison.Ordinal)));
        Assert.NotNull(diagnostic.SourceSpan);
        Assert.StartsWith("Assert ", source.Substring(diagnostic.SourceSpan!.Start, diagnostic.SourceSpan.Length));
        Assert.True(FirmamentBuildAndExport.CompileForMeasurement(source).IsSuccess);
    }

    [Fact]
    public void SourceLineEndingsDoNotChangeQualifiedGeometry()
    {
        var lf = FirmamentBuildAndExport.CompileSource(Source("box").ReplaceLineEndings("\n"));
        var crlf = FirmamentBuildAndExport.CompileSource(Source("box").ReplaceLineEndings("\r\n"));
        Assert.True(lf.IsSuccess);
        Assert.True(crlf.IsSuccess, string.Join("; ", crlf.Diagnostics.Select(d => d.Message)));
        Assert.Equal(lf.Value.StepText, crlf.Value.StepText);
    }

    [Fact]
    public void UnknownFieldsAndNonExportedTargetsNeverDisappear()
    {
        var unknown = FirmamentV2Parser.Parse(Source("box").Replace("tolerance: 0mm^3", "tolerence: 0mm^3", StringComparison.Ordinal));
        Assert.False(unknown.IsSuccess);
        Assert.Contains(unknown.Diagnostics, d => d.Contains("field-unknown", StringComparison.Ordinal));
        var wrong = FirmamentBuildAndExport.CompileSource(Source("two-bodies"));
        Assert.False(wrong.IsSuccess);
        Assert.Contains(wrong.Diagnostics, d => d.Message.StartsWith("firmament-v2-multiple-material-bodies-unsupported", StringComparison.Ordinal));
    }

    [Fact]
    public void SdfSphereAssertionUsesAnIntervalRatherThanMeshMass()
    {
        var built = FirmamentBuildAndExport.CompileSource(Source("sphere"));
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        var field = new FirmamentMeasurements(built.Value).Volume(4, forceSdf: true);
        Assert.Equal("SdfAdaptiveOccupiedVolumeInterval", field.Method);
        Assert.InRange(4 * Math.PI * 1000 / 3, field.LowerBoundMm3!.Value, field.UpperBoundMm3!.Value);
        Assert.True(field.RegionsVisited > 1);
        Assert.True(field.RegionsVisited < 100_001);
        Assert.False(field.BudgetExhausted);
        Assert.InRange(field.ErrorBoundMm3!.Value, 0, 4);
        Assert.True(field.AffineCutRegions > 0);
    }

    [Fact]
    public void TightSphereAssertionIsExactAndLeavesStepGeometryUnchanged()
    {
        var source = Source("sphere-tight");
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        var assertion = Assert.Single(built.Value.Assertions!);
        Assert.True(assertion.Passed);
        // The exact boundary integral takes precedence over the field; the field route is covered with forceSdf.
        Assert.Equal("ExactBoundaryIntegral", assertion.MeasurementMethod);
        Assert.InRange(assertion.MeasurementErrorBoundMm3!.Value, 0, 1e-6);
        Assert.Equal(FirmamentBuildAndExport.CompileForMeasurement(source).Value.StepText, built.Value.StepText);
    }

    [Fact]
    public void DisplayEligibilityAloneCannotAuthorizeAnSdfVolumeAssertion()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source("sphere"));
        Assert.True(built.IsSuccess);
        var displayOnly = built.Value with { Cir = built.Value.Cir! with { RuntimeRootIsExportedPrimitive = false } };
        var measurement = new FirmamentMeasurements(displayOnly).Volume(forceSdf: true);
        Assert.False(measurement.Authoritative);
        Assert.Null(measurement.ValueMm3);
        Assert.Contains("Display-only or legacy Boolean mirrors", measurement.Diagnostic);
    }

    [Fact]
    public void APartAssertionCannotDisappearInADedicatedRevolveOwner()
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Revolve/sphere.firmament");
        var source = File.ReadAllText(path);
        Assert.True(FirmamentV2Parser.Parse(source).IsSuccess);
        source = source.Insert(source.LastIndexOf('}'), "Assert Topology Ball { shells: 42 }\n");
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.False(parsed.IsSuccess);
        Assert.Contains(parsed.Diagnostics, d => d.Contains("assert-owner-unsupported", StringComparison.Ordinal)
            || d.Contains("declaration-unknown", StringComparison.Ordinal));
    }

    [Fact]
    public void UncertaintyOverlappingTheLimitCannotPassOrPretendToBeADesignMismatch()
    {
        var assertion = new FirmamentV2VolumeAssertion("test", "Body", 480, 1, null, new(0, 1));
        var result = FirmamentV2VolumeAssertionComparer.Compare(assertion,
            new FirmamentVolumeMeasurement(480, 470, 490, "BoundedSdf", true));
        Assert.False(result.Passed);
        Assert.Equal("Unverified", result.VerificationStatus);
        Assert.StartsWith("firmament-v2-assert-volume-unverified:", result.Diagnostic);
    }

    [Fact]
    public void ValidationErrorsRemainErrorsInTheSdkProjection()
    {
        var adapted = Aetheris.Kernel.Firmament.FirmamentV2.FirmamentInterop.FirmamentV2DiagnosticAdapter.FromValidationDiagnostic(
            new("firmament-v2-assert-volume-failed", "error", "The measured volume is outside the allowed range."));
        Assert.Equal(Aetheris.Forge.Abstractions.FirmamentInterop.FirmamentDiagnosticSeverity.Fatal, adapted.Severity);
    }
}
