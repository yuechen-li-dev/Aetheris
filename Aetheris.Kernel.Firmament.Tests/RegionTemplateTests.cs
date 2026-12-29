using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Analysis;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>
/// Regions as Templates, swept through the sizes at which faces lie flush, touch or come apart. The volumes are worked out by hand.
/// scripts/region-fuzz.py varies the shape of the region instead of its numbers.
/// </summary>
[Trait("Suite", "Language")]
public sealed class RegionTemplateTests
{
    private static string Fixture(string name, string use) =>
        File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Region/{name}.firmament")) + $"\nModel Probe = {use}\n";

    /// <summary>Builds, reads its own STEP back, and has the same volume from the exact boundary and from a closed mesh.</summary>
    internal static (BrepBody Body, double Volume) Solid(string source)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var body = imported.Value;
        Assert.Single(body.Topology.Bodies);
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass));
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default), out var document, out var failure), failure);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document, out _, out var report), report.ToString());
        Assert.InRange(report.SignedVolume, mass.AbsoluteVolume * 0.97, mass.AbsoluteVolume * 1.03);
        return (body, mass.AbsoluteVolume);
    }

    [Theory]
    [InlineData(4.9975)]
    [InlineData(4.99999)]
    [InlineData(4.999999)]
    [InlineData(4.9999997)]
    [InlineData(4.9999999)]
    [InlineData(5)]
    [InlineData(5.0000001)]
    [InlineData(5.0000003)]
    [InlineData(5.000001)]
    [InlineData(5.00001)]
    [InlineData(5.0025)]
    public void CrossedCylinderIntervalCoversIndependentSectionsAfterStep(double radius)
    {
        var source = Fixture("crossed-cylinders", FormattableString.Invariant($"CrossedCylinders<otherRadius: {radius:R}mm>"));
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var measurements = new FirmamentMeasurements(built.Value);
        var volume = measurements.Volume();
        Assert.Equal("ExactBoundaryIntegral", volume.Method);
        Assert.True(volume.Authoritative);
        var reference = radius == 5 ? 2000d / 3 : BySections(double.Min(5, radius), double.Max(5, radius));
        Assert.InRange(reference, volume.LowerBoundMm3!.Value, volume.UpperBoundMm3!.Value);
        Assert.InRange(double.Abs(volume.ValueMm3!.Value - reference), 0, 0.0002);
        Assert.InRange(volume.ErrorBoundMm3!.Value, 0, 0.003);
        if (radius == 5)
        {
            // The 3D ellipses are exact. Their cubic UV fits deviate inside the spans.
            Assert.Contains(measurements.Body.Bindings.PcurveBindings, use =>
                use.Qualification is { Origin: PcurveBindingOrigin.SourceValidated, LiftSamples: > 67,
                    MaximumLiftDeviationMillimetres: > 1e-6 and < 2e-6 });
        }

        // Integrate rectangular sections perpendicular to Y. Substitute y = a sin(t)
        // to remove the square-root endpoint at the smaller radius.
        static double BySections(double a, double b)
        {
            const int n = 16384;
            var h = double.Pi / (2 * n);
            var sum = 0d;
            for (var i = 0; i <= n; i++)
            {
                var x = a * double.Cos(i * h);
                var weight = i == 0 || i == n ? 1 : i % 2 == 0 ? 2 : 4;
                sum += weight * x * x * double.Sqrt((b - a) * (b + a) + x * x);
            }
            return 8 * h * sum / 3;
        }
    }

    private static string Refusal(string source)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.False(built.IsSuccess);
        return string.Join(" | ", built.Diagnostics.Select(d => d.Message));
    }

    private static double Cap(double radius, double height) => double.Pi * height * height * (3 * radius - height) / 3;

    [Theory]
    [InlineData("0mm", "25mm", "0.0", "0.0", "1.0")]
    [InlineData("-25mm", "0mm", "0.0", "0.0", "1.0")]
    [InlineData("-3mm", "25mm", "1.0", "0.0", "0.0")]
    [InlineData("0mm", "25mm", "1.0", "2.0", "-2.0")]
    public void ABallOnAPostNeedsNoFilletAndNoDirection(string foot, string head, string x, string y, string z)
    {
        var (_, volume) = Solid(Fixture("ball-and-post", $"BallAndPost<ball: 10mm, post: 4mm, foot: {foot}, head: {head}, x: {x}, y: {y}, z: {z}>"));
        // The ball, and the post beyond the circle where it comes out, less the cap that stands in it.
        var rim = double.Sqrt(100 - 16); Assert.Equal(4000 * double.Pi / 3 + 16 * double.Pi * (25 - rim) - Cap(10, 10 - rim), volume, 5);
    }

    [Fact]
    public void APostThroughTheBallComesOutOnBothSides()
    {
        var (_, volume) = Solid(Fixture("ball-and-post", "BallAndPost<ball: 10mm, post: 4mm, foot: -20mm, head: 25mm>"));
        var rim = double.Sqrt(100 - 16); Assert.Equal(4000 * double.Pi / 3 + 16 * double.Pi * (45 - 2 * rim) - 2 * Cap(10, 10 - rim), volume, 5);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)] // It touches the wall from within, and the wall stays whole.
    [InlineData(3.5)]
    [InlineData(5)]
    [InlineData(7.9)]
    public void APegSlidesOutThroughTheSideOfABlock(double offset)
    {
        var (body, volume) = Solid(Fixture("peg-beside-block", FormattableString.Invariant($"PegBesideBlock<offset: {offset}mm>")));
        // What stands out past the wall is a segment of the peg.
        var inside = 5 - offset; var segment = inside >= 3 ? 0 : 9 * double.Acos(inside / 3) - inside * double.Sqrt(9 - inside * inside);
        Assert.Equal(800 + 8 * segment, volume, 5);
        if (segment == 0) Assert.Equal(6, body.Topology.Faces.Count());
    }

    [Theory]
    [InlineData("8mm", "region-pinched")]
    [InlineData("8.1mm", "separate solids")]
    public void APegThatLeavesTheBlockIsNoLongerOneSolid(string offset, string reason) =>
        Assert.Contains(reason, Refusal(Fixture("peg-beside-block", $"PegBesideBlock<offset: {offset}>")));

    [Fact]
    public void ABallThatOnlyTouchesTheEndOfItsPostSaysWhere() =>
        Assert.Contains("one point, at [0, 0, 10]", Refusal(Fixture("ball-and-post", "BallAndPost<ball: 10mm, post: 4mm, foot: 10mm, head: 25mm>")));

    [Theory]
    [InlineData(5, 3, 2)]
    [InlineData(5, 5, 2)] // The holes reach the neck and the rim.
    [InlineData(2, 1, 7)]
    public void AHubTakesItsHolesFromOneExpression(double bore, double hole, int holes)
    {
        var plain = Solid(Fixture("bored-hub", FormattableString.Invariant($"BoredHub<bore: {bore}mm, hole: {hole - 0.5}mm, cross: 2mm, holes: {holes}>"))).Volume;
        if (hole == 5) { Assert.Contains("region-pinched", Refusal(Fixture("bored-hub", FormattableString.Invariant($"BoredHub<bore: {bore}mm, hole: {hole}mm, cross: 2mm, holes: {holes}>")))); return; }
        var wider = Solid(Fixture("bored-hub", FormattableString.Invariant($"BoredHub<bore: {bore}mm, hole: {hole}mm, cross: 2mm, holes: {holes}>"))).Volume;
        Assert.Equal(5 * holes * double.Pi * (hole * hole - (hole - 0.5) * (hole - 0.5)), plain - wider, 5);
    }

    [Theory]
    [InlineData("AllOf(Layout.Ball, Except(Layout.Post, Layout.Ball))", "region-empty")]
    [InlineData("Layout.Post", null)]
    [InlineData("AnyOf(Layout.Ball, Layout.Ball)", null)]
    [InlineData("Except(Layout.Ball, AllOf(Layout.Ball, Layout.Post))", null)]
    public void OperandsMayRepeatNestOrStandAlone(string region, string? refusal)
    {
        var source = Fixture("ball-and-post", "BallAndPost<ball: 10mm, post: 4mm, foot: 0mm, head: 25mm>").Replace("AnyOf(Layout.Ball, Layout.Post)", region, StringComparison.Ordinal);
        if (refusal is not null) Assert.Contains(refusal, Refusal(source)); else Solid(source);
    }

    [Fact]
    public void ACavityThatReachesAWallOpensIt()
    {
        var closed = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/Shell/BrepBench/box-hollowed.firmament"));
        Assert.Equal(2, Solid(closed).Body.Topology.Shells.Count());
        Assert.Single(Solid(closed.Replace("[1mm, 1mm, 1mm]", "[0mm, 1mm, 1mm]", StringComparison.Ordinal)).Body.Topology.Shells);
    }

    [Fact]
    public void APatternOfAnyVolumeIsOneOperand()
    {
        const string source = """
            Model Plate {
                units: mm
                Concept Struct Layout {
                    Axis Main { origin: [0mm, 0mm, 0mm]; direction: [0, 0, 1] }
                    Cylinder Disc { axis: Main; radius: 20mm; from: 0mm; to: 4mm }
                    Points<Point3> Sites { Series { index: i; first: 0; count: 4; keyPrefix: Site; position: Point3(12mm * Cos(90deg * i), 12mm * Sin(90deg * i), 0mm) } }
                    Pattern Holes over Layout.Sites { site => Box Slot { min: [site.X - 2mm, site.Y - 2mm, 0mm]; max: [site.X + 2mm, site.Y + 2mm, 4mm] } }
                }
                Compose Body { region: Except(Layout.Disc, Layout.Holes) }
            }
            """;
        Assert.Equal(1600 * double.Pi - 256, Solid(source).Volume, 5);
    }
}
