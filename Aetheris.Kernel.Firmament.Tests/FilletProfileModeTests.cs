using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "EdgeFinish")]
public sealed class FilletProfileModeTests
{
    [Fact]
    public void LegacyConcaveFilletReportsRetiredUnionBeforeAnyProfileIsBuilt()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Fillet/concave-curvature-continuous.firmament");
        var result = CompatibilityBuild(source);
        Assert.False(result.IsSuccess);
        Assert.Contains("aetheris migrate", Assert.Single(result.Diagnostics).Message);
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("1")]
    public void InvalidProfileDoesNotSilentlyUseCircularMode(string mode)
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Fillet/concave-curvature-continuous.firmament")
            .Replace("profile: CurvatureContinuous", "profile: " + mode);
        var parsed = new global::Aetheris.Kernel.Firmament.Compatibility.V1.LegacyFirmamentV1SourceReader().ReadAuto(source);
        Assert.True(parsed.IsSuccess);
        var result = Validation.FirmamentBooleanRequiredFieldValidator.Validate(parsed.Value);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("BoundedFilletProfileUnsupported"));
    }

    [Fact]
    public void ProfileBoundaryRouteDoesNotPretendToSupportSmoothContactShells()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Invalid/Fillet/smooth-loop-contact-shell.firmament");
        var profile = ProfileAuthoringParser.ResolveNamedProfile(source, "Section", out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.NotNull(profile);
        Assert.False(ProfileBoundaryChamferSourceBinder.TryBindFillet(source, profile!, "Body", out _, out _, out _, out var diagnostic));
        Assert.Equal("ProfileBoundaryFilletProfileModeUnsupported:CurvatureContinuous:polynomial-contact-shell-required", diagnostic);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
    }
    private static Aetheris.Kernel.Core.Results.KernelResult<FirmamentBuildAndExportResult> CompatibilityBuild(string source)
    {
        var directory = Path.Combine(FirmamentCorpusHarness.RepoRoot(), "artifacts", "local", "fillet-profile-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "input.firmament");
        File.WriteAllText(file, source);
        return FirmamentBuildAndExport.Run(file, Path.Combine(directory, "result.step"));
    }
}
