using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests.Edit;

/// <summary>
/// A domed post (wall radius 4, dome radius 5 about z = 3) with a junction round whose radius approaches the
/// limit 4, where the round's torus collapses onto the axis (major radius 4 − ρ) and the dome shrinks to a
/// polar cap of about 5(4 − ρ). Every radius either builds the exact torus or is refused with a diagnostic
/// that names the limit; none fails with a message about geometry the author did not write.
/// </summary>
[Trait("Suite", "EdgeFinish")]
public sealed class SpindleRoundLimitTests
{
    private static string Source(string radius) => File.ReadAllLines(Path.Combine(FirmamentCorpusHarness.RepoRoot(),
            "fixtures", "Regression", "Edit", "BrepBench", "domed-post-cap-turned-rounds-deleted.firmament"))
        .Where(line => !line.Contains("Remove<Round>", StringComparison.Ordinal))
        .Select(line => line.Replace("radius: 1mm }", $"radius: {radius}mm }}", StringComparison.Ordinal))
        .Aggregate((a, b) => a + "\n" + b);

    [Theory]
    [InlineData("1")]
    [InlineData("3.9")]
    [InlineData("3.99")]
    [InlineData("3.998")]
    [InlineData("3.999")] // tangent rim–dome contact; was rejected as a crossing
    [InlineData("3.9995")]
    [InlineData("3.9999")]
    [InlineData("3.99999")]
    [InlineData("3.999999")]
    public void RoundBuildsTheExactTorusUpToTheSliverBound(string radius)
    {
        var rho = double.Parse(radius, System.Globalization.CultureInfo.InvariantCulture);
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(radius));
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<BrepBody>(built.Value.RuntimeBody);
        Assert.Equal(5, body.Topology.Faces.Count());
        // The dome's seam twist splits the round into two patches; both carry the exact torus.
        var tori = body.Topology.Faces.Select(face =>
        {
            Assert.True(body.TryGetFaceSurfaceGeometry(face.Id, out var support));
            return support!;
        }).Where(support => support.Torus is not null).Select(support => support.Torus!.Value).ToArray();
        Assert.Equal(2, tori.Length);
        Assert.All(tori, torus =>
        {
            Assert.Equal(rho, torus.MinorRadius, 12);
            Assert.InRange(torus.MajorRadius - (4d - rho), -1e-12, 1e-12);
        });

        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(d => d.Message)));
        var measured = BrepMassProperties.Evaluate(imported.Value);
        Assert.True(measured.IsEnclosed && measured.IsOrientationConsistent, string.Join(" | ", measured.Diagnostics));
    }

    [Theory]
    [InlineData("3.9999999", "leaves 5E-07 mm of 'Dome'")]
    [InlineData("3.99999999", "replaces 'Dome' entirely")]
    [InlineData("3.9999999999", "replaces 'Dome' entirely")]
    [InlineData("4", "replaces 'Dome' entirely")]
    [InlineData("4.2", "the radius is too large")]
    public void RoundAtOrPastTheLimitIsRefusedNamingTheLimit(string radius, string reason)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Source(radius));
        Assert.False(built.IsSuccess);
        var message = Assert.Single(built.Diagnostics, d => d.Message.Contains("junction round 'Rim'", StringComparison.Ordinal)).Message;
        Assert.Contains(reason, message, StringComparison.Ordinal);
        Assert.Contains("4 mm is the limit", message, StringComparison.Ordinal);
    }
}
