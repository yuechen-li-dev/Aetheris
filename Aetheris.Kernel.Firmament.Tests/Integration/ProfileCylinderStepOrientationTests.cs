using System.Globalization;
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

[Trait("Suite", "Profile")]
public sealed class ProfileCylinderStepOrientationTests
{
    [Theory]
    [InlineData("profile-extrude-concave-cylinder.firmament", 3, false)]
    [InlineData("compose-through-notch-concave-cylinder.firmament", 2, false)]
    [InlineData("compose-through-notch-concave-cylinder.firmament", 6, true)]
    public void ExportedFaceNormalPointsAwayFromMaterial(string fixture, int radius, bool sameSense)
    {
        var source = FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/CanonicalGeometry/{fixture}");
        var result = FirmamentBuildAndExport.CompileForMeasurement(File.ReadAllText(source), Path.GetDirectoryName(source));
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));

        // Inspect the written sense directly: reimport can correct it and conceal a bad export.
        var step = result.Value.StepText;
        var radiusToken = radius.ToString(CultureInfo.InvariantCulture);
        var cylinders = Regex.Matches(step, $@"(?m)^#(\d+)=CYLINDRICAL_SURFACE\([^,]*,#\d+,{radiusToken}\);")
            .Select(match => match.Groups[1].Value).ToHashSet();
        Assert.NotEmpty(cylinders);
        var faces = Regex.Matches(step, @"ADVANCED_FACE\([^,]*,\([^)]*\),#(\d+),\.(T|F)\.\);")
            .Where(match => cylinders.Contains(match.Groups[1].Value))
            .ToArray();
        Assert.NotEmpty(faces);
        Assert.All(faces, face => Assert.Equal(sameSense ? "T" : "F", face.Groups[2].Value));
    }
}
