using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class ComposeHollowTests
{
    private static double RoundedRect(double w, double h, double r) => w * h - (4d - double.Pi) * r * r;

    public static TheoryData<string, double> Canonical => new()
    {
        // Exterior minus cavity, from the closed forms of each section.
        { "rounded-tray", RoundedRect(120, 80, 12) * 24 - RoundedRect(116, 76, 10) * 22 },
        {
            "enclosure-boss-pocket",
            RoundedRect(100, 60, 8) * 20 + RoundedRect(30, 30, 6) * 12 - 20 * 24 * 6
            - (RoundedRect(96, 56, 6) * 12 + (RoundedRect(96, 56, 6) - RoundedRect(24, 28, 2)) * 6 + RoundedRect(26, 26, 4) * 12)
        },
        // The reflex corner adds the square of the wall less a quarter disc; the bore's tube grows it by the wall.
        { "bracket-tray", (1275 - 9 * double.Pi) * 15 - (891 + 4 - double.Pi - 25 * double.Pi) * 13 },
        // Revolved walls: Pappus over the wall meridian, computed independently (shapely, 512-segment round erosion).
        { "bottle-revolve", 22657.640 },
        { "sleeve-revolve", 18820.424 },
        // The shell, a 1.2 mm rib across the 56 mm cavity and 10 mm tall, a standoff ring 12 mm tall.
        { "ribbed-enclosure", RoundedRect(100, 60, 8) * 20 - RoundedRect(96, 56, 6) * 18 + 1.2 * 56 * 10 + double.Pi * (3.5 * 3.5 - 1.25 * 1.25) * 12 },
    };

    [Theory]
    [MemberData(nameof(Canonical))]
    public void HollowSectionStacksBuildAtConstantWall(string fixture, double expectedVolume)
    {
        var built = FirmamentBuildAndExport.CompileSource(File.ReadAllText(Fixture("Canonical", fixture)));
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(d => d.Message)));
        var enclosure = BrepMassProperties.EvaluateEnclosure(imported.Value);
        Assert.True(enclosure.IsEnclosed && enclosure.IsOrientationConsistent, string.Join(" | ", enclosure.Diagnostics));
        var volume = BrepMassProperties.Evaluate(imported.Value, new(0.01d, double.Pi / 90d, 1d, MaximumSegments: 256)).AbsoluteVolume;
        Assert.InRange(volume, expectedVolume * (1 - 2e-4), expectedVolume * (1 + 2e-4));
    }

    [Theory]
    [InlineData("narrow-neck", "hollow-wall-offset-collapse")]
    [InlineData("closed-vessel", "firmament-v2-hollow-closed-vessel-unsupported")]
    [InlineData("side-opening", "firmament-v2-hollow-opening-unsupported")]
    [InlineData("revolve-pointed-tip", "revolve-shell-apex-unsupported")]
    [InlineData("revolve-partial-turn", "firmament-v2-hollow-revolve-full-turn-required")]
    [InlineData("interior-rib-too-tall", "hollow-interior-too-tall")]
    [InlineData("interior-rib-outside", "hollow-interior-outside-body")]
    [InlineData("interior-rib-open-tube", "hollow-interior-needs-closed-end")]
    [InlineData("interior-rib-on-solid", "compose-interior-feature-needs-hollow")]
    public void HollowRefusalsNameTheirCause(string fixture, string code)
    {
        var built = FirmamentBuildAndExport.CompileSource(File.ReadAllText(Fixture("Invalid", fixture)));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains(code, StringComparison.Ordinal));
    }

    [Fact]
    public void RoundedBoxPrimitiveHollowsThroughTheSectionStack()
    {
        var result = HollowPrimitives.RoundedBox(120, 80, 24, 12, 2);
        Assert.True(result.IsSuccess, string.Join(", ", result.Diagnostics.Select(x => x.Message)));
        Assert.Equal("InsetRoundedProfile", result.Value.Feature.Witness.Kind);
        Assert.True(result.Value.Plan.IsAuthoritative);
        var step = Aetheris.Kernel.Core.Step242.Step242Exporter.ExportBody(result.Value.Body);
        Assert.True(step.IsSuccess);
        var imported = Step242Importer.ImportBody(step.Value);
        var volume = BrepMassProperties.Evaluate(imported.Value, new(0.01d, double.Pi / 90d, 1d, MaximumSegments: 256)).AbsoluteVolume;
        var expected = RoundedRect(120, 80, 12) * 24 - RoundedRect(116, 76, 10) * 22;
        Assert.InRange(volume, expected * (1 - 2e-4), expected * (1 + 2e-4));
    }

    [Theory]
    [InlineData(120, 80, 24, 12)]
    [InlineData(120, 80, 2, 2)]
    public void RoundedBoxPrimitiveRejectsCollapsedInnerBoundary(double width, double depth, double height, double thickness)
        => Assert.False(HollowPrimitives.RoundedBox(width, depth, height, 12, thickness).IsSuccess);

    [Fact]
    public void ConvexArcsNoLargerThanTheWallVanishIntoSharpCorners()
    {
        // A 20 x 10 rounded rectangle with 1mm corners, inset by 2mm, is a sharp 16 x 6 rectangle.
        var diagnostics = new List<string>();
        var loop = ProfileInset2D.InsetLoop(RoundedRectangle(20, 10, 1), 2, outer: true, "test", diagnostics);
        Assert.NotNull(loop);
        Assert.Equal(4, loop!.Count);
        Assert.All(loop, curve => Assert.IsType<LineArcLineSegment2D>(curve));
        Assert.Equal(96d, ProfileInset2D.SignedArea(loop), 9);
    }

    [Fact]
    public void ConvexArcsLargerThanTheWallStayConcentric()
    {
        var diagnostics = new List<string>();
        var loop = ProfileInset2D.InsetLoop(RoundedRectangle(20, 10, 3), 2, outer: true, "test", diagnostics);
        Assert.NotNull(loop);
        Assert.Equal(RoundedRect(16, 6, 1), ProfileInset2D.SignedArea(loop!), 9);
        Assert.All(loop!.OfType<LineArcCircularArc2D>(), arc => Assert.Equal(1d, arc.Radius, 12));
    }

    [Fact]
    public void HoleLoopsGrowByTheWall()
    {
        var diagnostics = new List<string>();
        var loop = ProfileInset2D.InsetLoop([new LineArcFullCircle2D((0, 0), 3)], 2, outer: false, "test", diagnostics);
        Assert.Equal(5d, Assert.IsType<LineArcFullCircle2D>(Assert.Single(loop!)).Radius, 12);
    }

    private static IReadOnlyList<LineArcProfileCurve2D> RoundedRectangle(double w, double h, double r)
    {
        var (x, y) = (w / 2, h / 2);
        return
        [
            new LineArcLineSegment2D((-x + r, -y), (x - r, -y)),
            new LineArcCircularArc2D((x - r, -y + r), r, -double.Pi / 2, double.Pi / 2),
            new LineArcLineSegment2D((x, -y + r), (x, y - r)),
            new LineArcCircularArc2D((x - r, y - r), r, 0, double.Pi / 2),
            new LineArcLineSegment2D((x - r, y), (-x + r, y)),
            new LineArcCircularArc2D((-x + r, y - r), r, double.Pi / 2, double.Pi / 2),
            new LineArcLineSegment2D((-x, y - r), (-x, -y + r)),
            new LineArcCircularArc2D((-x + r, -y + r), r, double.Pi, double.Pi / 2),
        ];
    }

    [Fact]
    public void DraftedInteriorFeaturesNarrowFromTheCeilingAtTheirOwnDraft()
    {
        // The Mold fixture's part, alone and with each interior feature on its own.
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures/Canonical/Mold/ribbed-cover.firmament"));
        var full = File.ReadAllText(path).ReplaceLineEndings("\n");
        full = full[..full.IndexOf("\nMold ", StringComparison.Ordinal)];
        const string rib = "    Rib stiffener { profile: web; height: 6mm; draft: 0.5deg }\n";
        const string post = "    Standoff screw { profile: post; height: 12mm; draft: 0.5deg }\n";
        Assert.Contains(rib, full, StringComparison.Ordinal);
        Assert.Contains(post, full, StringComparison.Ordinal);
        var shell = Volume(full.Replace(rib, "", StringComparison.Ordinal).Replace(post, "", StringComparison.Ordinal));
        var withRib = Volume(full.Replace(post, "", StringComparison.Ordinal));
        var withPost = Volume(full.Replace(rib, "", StringComparison.Ordinal));
        var both = Volume(full);

        // The ceiling is at 18 mm. Each feature has its full footprint there and erodes by tan 0.5 deg per mm below;
        // the cavity wall it meets is 2 mm normal to the 1.5 deg outer wall, which narrows from the parting face.
        // Each area is a product of two linear functions of z, so Simpson's rule is exact.
        double t5 = double.Tan(0.5 * double.Pi / 180), t15 = double.Tan(1.5 * double.Pi / 180);
        static double Simpson(Func<double, double> f, double a, double b) => (b - a) / 6 * (f(a) + 4 * f((a + b) / 2) + f(b));
        var ribVolume = Simpson(z => (1.2 - 2 * (18 - z) * t5) * 2 * (25 - 2 / double.Cos(1.5 * double.Pi / 180) - z * t15), 12, 18);
        var postVolume = Simpson(z => double.Pi * (double.Pow(2.4 - (18 - z) * t5, 2) - double.Pow(1.25 + (18 - z) * t5, 2)), 6, 18);
        Assert.InRange(withRib - shell, ribVolume * (1 - 1e-4), ribVolume * (1 + 1e-4));
        Assert.InRange(withPost - shell, postVolume * (1 - 1e-4), postVolume * (1 + 1e-4));
        Assert.InRange(both - shell, (ribVolume + postVolume) * (1 - 1e-4), (ribVolume + postVolume) * (1 + 1e-4));
    }

    [Fact]
    public void VerticalRibsJoinVerticalStandoffsInADraftedShell()
    {
        // A vertical rib meets a vertical standoff along a vertical line, so the drafted stack builds the junction.
        static string Part(string name)
        {
            var text = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, $"../../../../fixtures/Canonical/Mold/{name}.firmament")));
            return text[..text.IndexOf("\nMold ", StringComparison.Ordinal)];
        }
        var bare = Volume(Part("autorib-cover"));
        var ribbed = Volume(Part("autorib-cover-ribbed"));
        // Each rib adds its 1.2 mm strip outside the two standoff circles (r 2.4) it ends in, 1.825 mm from their
        // centres, 6 mm tall: the strip less the circular segments inside the circles.
        const double r = 2.4, w = 1.2, d0 = 1.825, h = 6;
        static double F(double y) => (y * double.Sqrt(r * r - y * y) + r * r * double.Asin(y / r)) / 2;
        var insideOne = F(w / 2) - F(-w / 2) - d0 * w;
        double Rib(double centres) => ((centres - 2 * d0) * w - 2 * insideOne) * h;
        var expected = Rib(50) + 2 * Rib(24);
        Assert.InRange(ribbed - bare, expected * (1 - 1e-4), expected * (1 + 1e-4));

        // A drafted rib meets the vertical standoff along a conic: still refused.
        var drafted = FirmamentBuildAndExport.CompileSource(Part("autorib-cover-ribbed").Replace("height: 6mm; draft: 0deg", "height: 6mm; draft: 0.5deg", StringComparison.Ordinal));
        Assert.False(drafted.IsSuccess);
        Assert.Contains(drafted.Diagnostics, x => x.Message.Contains("compose-draft-curved-junction", StringComparison.Ordinal));
    }

    private static double Volume(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(d => d.Message)));
        var enclosure = BrepMassProperties.EvaluateEnclosure(imported.Value);
        Assert.True(enclosure.IsEnclosed && enclosure.IsOrientationConsistent, string.Join(" | ", enclosure.Diagnostics));
        return BrepMassProperties.Evaluate(imported.Value, new(0.01d, double.Pi / 90d, 1d, MaximumSegments: 256)).AbsoluteVolume;
    }

    private static string Fixture(string kind, string name) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, $"../../../../fixtures/{kind}/Hollow/{name}.firmament"));
}
