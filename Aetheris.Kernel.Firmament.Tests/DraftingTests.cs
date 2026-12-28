using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Drafting;
using static Aetheris.Kernel.Firmament.Tests.DraftingSketchpad;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Drawing")]
public class DraftingTests
{
    /// <summary>160 x 100 plate: a step, three R10 corners, a slot, four Ø9 holes and a Ø32 bore.</summary>
    private static DraftingSketchpad Plate(double width = 160, double notch = 50, double pitch = 80)
    {
        var (w, k) = (width, Quarter);
        return new DraftingSketchpad()
            .Line(10, 0, w - 10, 0).Line(w - 10, 0, w, 10, k).Line(w, 10, w, 60).Line(w, 60, w - notch, 60).Line(w - notch, 60, w - notch, 100)
            .Line(w - notch, 100, 10, 100).Line(10, 100, 0, 90, k).Line(0, 90, 0, 10).Line(0, 10, 10, 0, k)
            .Line(w - 35, 24, w - 35, 36).Line(w - 35, 36, w - 19, 36, -1).Line(w - 19, 36, w - 19, 24).Line(w - 19, 24, w - 35, 24, -1)
            .Circle(15, 15, 4.5).Circle(15 + pitch, 15, 4.5).Circle(15 + pitch, 85, 4.5).Circle(15, 85, 4.5).Circle(55, 50, 16)
            .Dim(Across, 0, 10, w, 60, "", .2, .2).Dim(Up, 10, 0, 10, 100).Dim(Across, w - notch, 100, w, 60).Dim(Up, w - 10, 0, w, 60)
            .Dim(Across, 0, 10, 15, 15).Dim(Up, 10, 0, 15, 15).Dim(Across, 15, 15, 15 + pitch, 15, "<>%%p0.1").Dim(Up, 15, 15, 15, 85, "<>%%p0.1")
            .Dim(Across, 0, 10, 55, 50, "", .05, .05).Dim(Up, 10, 0, 55, 50, "", .05, .05)
            .Dim(Across, w - 35, 24, w, 60).Dim(Across, w - 35, 24, w - 19, 24).Dim(Up, 10, 0, w - 35, 24).Dim(Up, w - 35, 24, w - 35, 36)
            .Dia(15, 15, 4.5, "4X %%c9 THRU").Dia(55, 50, 16, "", .025, 0).Rad(10, 10, 10, "3X R<>")
            .Mark("B", 0, 70).Mark("C", 120, 0).Mark(@"{\Fgdt;j}%%v{\Fgdt;n}0.1{\Fgdt;m}%%vA%%vB%%vC", 19.5, 15).Mark(@"{\Fgdt;b}%%v{\Fgdt;n}0.02%%vA", 55, 66);
    }

    [Fact]
    public void ADimensionedPlateBecomesItsParametricPart()
    {
        var part = Plate().Make(14, 'm', 'A');
        var area = 160 * 100 - 50 * 40 - 3 * (100 - 25 * Math.PI) - (16 * 12 + 64 * Math.PI) - 4 * 20.25 * Math.PI - 256 * Math.PI;
        Assert.Equal(14 * area, Volume(part), 6);
        Assert.DoesNotContain(part.Draft.Findings, f => f.Kind == FindingKind.NotDimensioned && f.Message.Contains("across"));

        var pmi = Step242SemanticPmiInspector.Inspect(part.Step!).Items;
        var bore = Assert.Single(pmi, i => (i.AuthoredName ?? i.Name) == "Hole5Diameter");
        Assert.Equal((0.025, 0d), (bore.TolerancePlus, bore.ToleranceMinus));
        var width = Assert.Single(pmi, i => (i.AuthoredName ?? i.Name) == "Width"); Assert.Equal(0.2, width.TolerancePlus);
        // 60 mm has no tolerance of its own, so the title block's class gives it one.
        Assert.Equal(0.3, Assert.Single(pmi, i => (i.AuthoredName ?? i.Name) == "BottomToSide3").TolerancePlus);
        // The position frame touches one hole of a 4X callout and holds for all four.
        Assert.Contains("Position Position { target: [Hole1, Hole2, Hole3, Hole4] tolerance: 0.1mm zone: Cylindrical datumRefs: [A, B, C] modifiers: [MaximumMaterial] }", part.Draft.Source);
        Assert.Contains(pmi, i => (i.AuthoredName ?? i.Name) == "Perpendicularity");
    }

    [Fact]
    public void ADrawingAtHalfScaleKeepsItsTolerances()
    {
        // 40 x 30 drawn at half size with a linear scale factor of 2. What a frame or a tolerance says is not scaled.
        var part = new DraftingSketchpad().Closed((0, 0), (20, 0), (20, 15), (0, 15)).Circle(5, 5, 2)
            .Dim(Across, 0, 0, 20, 0, "", .1, .1, 2).Dim(Up, 0, 0, 0, 15, factor: 2).Dim(Across, 0, 0, 5, 5, "", .2, .2, 2).Dim(Up, 0, 0, 5, 5, factor: 2, basic: true)
            .Mark("B", 0, 8).Mark(@"{\Fgdt;b}%%v{\Fgdt;n}0.05%%vA", 7, 5).Make(10, 'm', 'A');
        Assert.Equal(10 * (1200 - 16 * Math.PI), Volume(part), 6);
        foreach (var line in new[] { "width: Length = 40mm tol 0.1mm", "tolerance: 0.05mm zone", "origin: face(-X) to: Hole1 dimension:", "origin: face(-Y) to: Hole1 basic: true" }) Assert.Contains(line, part.Draft.Source);
    }

    [Theory]
    [InlineData("width", "180mm tol 0.2mm", 180d, 50d, 80d)]
    [InlineData("side4ToRight", "40mm", 160d, 40d, 80d)]
    [InlineData("hole1ToHole2", "72mm tol 0.1mm", 160d, 50d, 72d)]
    public void ChangingAParameterIsTheSameAsRedrawing(string parameter, string to, double width, double notch, double pitch)
    {
        var source = Plate().Make().Draft.Source!;
        var changed = source.Replace("Family<>", $"Family<{parameter}: {to}>"); Assert.NotEqual(source, changed);
        Assert.Equal(Volume(Plate(width, notch, pitch).Make()), Volume(changed), 6);
    }

    [Theory]
    [InlineData("slotRadius", 6, 6d, 40d)]
    [InlineData("window1Arc2CenterToWindow1Arc4Center", 50, 8d, 50d)]
    public void ASlotFollowsItsCentresAndRadius(string parameter, double to, double radius, double length)
    {
        DraftingSketchpad Slot(double r, double l) => new DraftingSketchpad().Closed((0, 0), (120, 0), (120, 60), (0, 60)).Line(30, 30 - r, 30 + l, 30 - r).Line(30 + l, 30 - r, 30 + l, 30 + r, 1).Line(30 + l, 30 + r, 30, 30 + r).Line(30, 30 + r, 30, 30 - r, 1)
            .Dim(Across, 0, 0, 30, 30).Dim(Across, 30, 30, 30 + l, 30).Dim(Up, 0, 0, 30, 30).Rad(30, 30, r, "2X <>");
        var part = Slot(8, 40).Make(); Assert.Equal(10 * (7200 - 640 - 64 * Math.PI), Volume(part), 6);
        var name = part.Draft.Source!.Split('\n').Select(l => l.Trim().Split(':')[0]).FirstOrDefault(l => l == parameter || parameter.StartsWith("window") && l.StartsWith("window")); Assert.NotNull(name);
        Assert.Equal(Volume(Slot(radius, length).Make()), Volume(part.Draft.Source!.Replace("Family<>", $"Family<{name}: {to}mm>")), 6);
    }

    [Fact]
    public void TheOrderAndDirectionOfLinesDoNotMatter()
    {
        var plain = Plate(); var mixed = Plate(); mixed.Strokes.Reverse();
        mixed.Strokes = [.. mixed.Strokes.Select((s, i) => i % 2 == 0 ? s with { From = s.To, To = s.From, Bulge = -s.Bulge } : s)];
        Assert.Equal(Volume(plain.Make()), Volume(mixed.Make()), 6);
    }

    [Fact]
    public void InchesAndScaledDrawingsBecomeTrueMillimetres()
    {
        var inch = new DraftingSketchpad { Unit = 25.4 }.Closed((0, 0), (4, 0), (4, 2), (0, 2)).Dim(Across, 0, 0, 4, 0, "4.00", .005, .005).Make();
        Assert.Equal(101.6 * 50.8 * 10, Volume(inch), 6); Assert.Contains("width: Length = 101.6mm tol 0.127mm", inch.Draft.Source);
        // Drawn at 1:2, with dimensions that show twice what is drawn. The tolerance is not scaled.
        var half = new DraftingSketchpad().Closed((0, 0), (40, 0), (40, 20), (0, 20)).Dim(Across, 0, 0, 40, 0, "80", .1, .1, 2).Make();
        Assert.Equal(80 * 40 * 10, Volume(half), 6); Assert.Contains("width: Length = 80mm tol 0.1mm", half.Draft.Source);
    }

    [Fact]
    public void ARoundPartIsMeasuredFromItsCentre()
    {
        var part = new DraftingSketchpad().Circle(0, 0, 40).Circle(0, 0, 10).Circle(25, 0, 3).Dia(0, 0, 40, "", .1, .1).Dia(0, 0, 10).Dim(Across, 0, 0, 25, 0).Make(8, 'm');
        Assert.Equal(8 * Math.PI * (1600 - 100 - 9), Volume(part), 6);
        Assert.Contains("center: [rimToHole2, 0mm]", part.Draft.Source); Assert.Contains("Dimension Diameter", part.Draft.Source);
    }

    [Fact]
    public void ARepeatedDimensionIsKeptAsAReference()
    {
        var part = new DraftingSketchpad().Closed((0, 0), (60, 0), (60, 20), (30, 20), (30, 30), (0, 30))
            .Dim(Across, 0, 0, 60, 0, "", .1, .1).Dim(Across, 0, 30, 30, 30).Dim(Across, 30, 30, 60, 20).Make(10, 'm');
        Assert.True(part.Built); Assert.Contains("Reference Side4ToRight", part.Draft.Source);
        Assert.Contains(part.Draft.Findings, f => f.Message.StartsWith("The 30 mm dimension repeats"));
    }

    [Fact]
    public void NothingIsAssumedAboutWhatIsNotDimensioned()
    {
        var part = new DraftingSketchpad().Closed((0, 0), (60, 0), (60, 30), (0, 30)).Circle(10, 10, 3).Circle(50, 10, 3).Dim(Across, 0, 0, 60, 0).Dia(10, 10, 3).Make();
        var said = string.Join("\n", part.Draft.Findings.Select(f => f.Message));
        Assert.Contains("Hole1 (10 mm), Hole2 (50 mm)", said); Assert.Contains("Top (30 mm)", said); Assert.Contains("write how many: 2X", said);
        Assert.Contains("width (60 mm) has no tolerance", said); Assert.DoesNotContain("Distance", part.Draft.Source);
    }

    public static TheoryData<string, string> Wrong => new()
    {
        { "gap", "The outline is open at (160, 50); the nearest loose end is 0.5 mm away." }, { "branch", "3 lines meet" }, { "typed", "A dimension says 58, but it is drawn 60." },
        { "deep", "asks for a depth" }, { "bore", "asks for a depth or a second diameter" }, { "two", "2 separate outlines" }, { "nested", "lies inside another opening" },
        { "count", "A callout says 3X Ø6, but 2 of that size are drawn." }, { "twin", "Two identical circles" }, { "scale", "different scale factors" }, { "empty", "Nothing here forms a closed outline." },
    };
    [Theory, MemberData(nameof(Wrong))]
    public void AnythingThatCouldBeReadTwoWaysIsRefused(string what, string why)
    {
        var s = new DraftingSketchpad();
        if (what == "gap") s.Line(0, 0, 60, 0).Line(60, .5, 60, 30).Line(60, 30, 0, 30).Line(0, 30, 0, 0); else if (what != "empty") s.Closed((0, 0), (60, 0), (60, 30), (0, 30));
        s = what switch
        {
            "branch" => s.Line(60, 0, 70, 0), "typed" => s.Dim(Across, 0, 0, 60, 0, "58"), "two" => s.Closed((100, 0), (120, 0), (120, 10)),
            "deep" => s.Circle(10, 10, 3).Dia(10, 10, 3, "%%c<> DEEP 5"), "bore" => s.Circle(10, 10, 3).Dia(10, 10, 3, @"%%c6 THRU\PCBORE %%c10"),
            "nested" => s.Circle(20, 15, 8).Circle(20, 15, 4), "count" => s.Circle(10, 10, 3).Circle(50, 10, 3).Dia(10, 10, 3, "3X <>"),
            "twin" => s.Circle(10, 10, 3).Circle(10, 10, 3), "scale" => s.Dim(Across, 0, 0, 60, 0).Dim(Up, 0, 0, 0, 30, "", null, null, 2), _ => s,
        };
        var part = s.Make(); Assert.False(part.Built); Assert.Contains(part.Errors, e => e.Contains(why));
    }

    [Theory]
    [InlineData("", null, null, null, "")]
    [InlineData("4X %%c9 THRU", 4, 9d, null, "THRU")]
    [InlineData(@"{\fArial|b0|i0;2x <>}", 2, null, null, "")]
    [InlineData("(<>)", null, null, null, "")]
    [InlineData("%%c12.5%%p0.05", null, 12.5, 0.05, "")]
    [InlineData(@"\A1;20{\H0.7x;\S+0.10^ -0.05;}", null, 20d, 0.1, "")]
    [InlineData("M8x1.25", null, null, null, "M8x1.25")]
    [InlineData("width=120", null, 120d, null, "")]
    [InlineData("R8 TYP", null, 8d, null, "TYP")]
    public void DimensionTextIsReadForWhatItSays(string text, int? count, double? value, double? plus, string rest)
    {
        var typed = DraftText.Read(text); Assert.Equal((count, value, plus, rest), (typed.Count, typed.Value, typed.Plus, typed.Rest));
        Assert.Equal(text == "(<>)", typed.Reference); Assert.Equal(text.StartsWith("width") ? "width" : null, typed.Name);
    }

    [Theory]
    [InlineData(@"{\Fgdt;j}%%v{\Fgdt;n}0.1{\Fgdt;m}%%vA%%vB%%vC", "Position|0.1|True|MaximumMaterial|ABC||")]
    [InlineData(@"{\Fgdt;c}%%v0.05%%v%%v%%v%%v", "Flatness|0.05|False|||||")]
    [InlineData(@"%%vA", "|0|False|||A|")]
    [InlineData(@"{\Fgdt;j}%%v0.1%%vA{\Fgdt;m}", "|0|False||||a datum has a material modifier")]
    [InlineData(@"{\Fgdt;r}%%v0.1%%vA", "|0|False||||symmetry and concentricity are not supported")]
    [InlineData(@"{\Fgdt;j}%%v0.1%%vA^J{\Fgdt;j}%%v0.05%%vA", "|0|False||||it has more than one row")]
    public void ToleranceFramesAreReadOrLeftOutWithTheReason(string text, string expected)
    {
        var f = ToleranceFrame.Read(text);
        Assert.Equal(expected.TrimEnd('|'), FormattableString.Invariant($"{f.Control}|{f.Value}|{f.Cylindrical}|{f.Modifier}|{string.Concat(f.Datums)}|{f.Datum}|{f.Problem}").TrimEnd('|'));
    }

    [Fact]
    public void ThePictureShowsOnlyWhatTheEyeWouldSee()
    {
        var box = new DraftingSketchpad().Closed((0, 0), (60, 0), (60, 30), (0, 30)).Make();
        // A box shows nine of its twelve edges, and three faces at the isometric foreshortening.
        var lines = box.Picture(); Assert.Equal(9, lines.Count);
        Assert.Equal((3 * 60 + 3 * 30 + 3 * 10) * Math.Sqrt(2d / 3), lines.Sum(l => l.Zip(l.Skip(1), (a, b) => (b - a).Length).Sum()), 6);
    }

    /// <summary>Random plates with random dimensions. The volume is known from the drawing, whatever was dimensioned.</summary>
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public void RandomPlatesKeepTheirDrawnVolume(int seed)
    {
        var (sheet, area) = Random(new Random(seed)); Assert.Equal(area * 10, Volume(sheet.Make(10, 'm')), 5);
    }

    internal static (DraftingSketchpad Sheet, double Area) Random(Random r)
    {
        double N(double a, double b) => Math.Round(a + (b - a) * r.NextDouble(), 2);
        var s = new DraftingSketchpad(N(-500, 500), N(-500, 500)); var (w, h) = (N(80, 200), N(60, 140)); var step = r.Next(2) == 0;
        var (nx, ny) = step ? (N(10, w * .3), N(10, h * .3)) : (0, 0);
        P2[] c = step ? [new(0, 0), new(w, 0), new(w, h - ny), new(w - nx, h - ny), new(w - nx, h), new(0, h)] : [new(0, 0), new(w, 0), new(w, h), new(0, h)];
        var area = w * h - nx * ny; var round = c.Select(_ => r.Next(2) == 0 ? N(1, 4.9) : 0).ToArray();
        for (var i = 0; i < c.Length; i++)
        {
            var j = (i + 1) % c.Length; var along = (c[j] - c[i]) * (1 / (c[j] - c[i]).Length); var (a, b) = (c[i] + along * round[i], c[j] - along * round[j]); s.Line(a.X, a.Y, b.X, b.Y);
            if (round[j] == 0) continue;
            var next = c[(j + 1) % c.Length] - c[j]; var e = c[j] + next * (round[j] / next.Length); var left = P2.Cross(along, next) > 0;
            s.Line(b.X, b.Y, e.X, e.Y, left ? Quarter : -Quarter); area -= (left ? 1 : -1) * round[j] * round[j] * (1 - Math.PI / 4);
        }
        // Holes sit in a grid of cells so that they never meet.
        for (var i = 0; i < 6; i++)
        {
            if (r.Next(3) == 0) continue; var (cw, ch) = (w * .65 / 3, h * .65 / 2); var d = N(2, Math.Min(cw, ch) * .35);
            var (x, y) = (N(8 + cw * (i % 3) + d, 8 + cw * (i % 3 + 1) - d), N(8 + ch * (i / 3) + d, 8 + ch * (i / 3 + 1) - d)); s.Circle(x, y, d); area -= Math.PI * d * d;
            if (r.Next(2) == 0) s.Dia(x, y, d); if (r.Next(2) == 0) s.Dim(Across, 0, round[0], x, y, "", .1, .1); if (r.Next(2) == 0) s.Dim(Up, round[0], 0, x, y);
        }
        for (var i = 0; i < 6; i++) { var (a, b) = (c[r.Next(c.Length)], c[r.Next(c.Length)]); s.Dim(r.Next(2) == 0 ? Across : Up, a.X, a.Y, b.X, b.Y); }
        s.Strokes = [.. s.Strokes.OrderBy(_ => r.Next()).Select(l => r.Next(2) == 0 ? l : l with { From = l.To, To = l.From, Bulge = -l.Bulge })];
        return (s, area);
    }
}
