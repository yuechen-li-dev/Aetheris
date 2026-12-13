using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "EdgeFinish")]
public sealed class FilletProfileModeTests
{
    [Theory]
    [InlineData("Unknown")]
    [InlineData("1")]
    public void InvalidProfileDoesNotSilentlyUseCircularMode(string mode)
    {
        var source = """
            firmament:
              version: 1

            model:
              name: invalid_profile
              units: mm

            ops[2]:
              -
                op: box
                id: base
                size[3]:
                  30
                  20
                  10
              -
                op: fillet
                id: inner_edge_fillet
                from: base
                edges[1]:
                  inner_x_max_y_max
                radius: 1
                profile: CurvatureContinuous
            """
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
}
