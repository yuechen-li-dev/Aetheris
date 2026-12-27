using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Assembly")]
public sealed class BoltedJointTests
{
    private const string Circle = """
        Template<across: Length, count: Int>
        Concept Struct BoltCircle {
            Points<Point2> Sites { Series { index: n; first: 0; count: count; keyPrefix: B;
                position: Point2(across / 2 * Cos(360deg * (n + 0.5) / count), across / 2 * Sin(360deg * (n + 0.5) / count)); } }
        }
        Template<across: Length>
        Struct Plate {
            Concept Struct Ring = BoltCircle<across: across, count: 4>;
            Circle2 Rim { center: [0mm, 0mm]; diameter: 90mm }
            Profile Section { Loop Outer { Rim |> TraceLoop } }
            Extrude Body { profile: Section; from: 0mm; to: 10mm }
            Feature Drill(center: Point2) -> Hole<Shaft> { return Hole<Shaft> { on: +Z; center: center; diameter: 9mm; end: ThroughAll; } }
            Modify Body { Pattern Holes over Ring.Sites { p => Drill(center: p) } }
            Region Low { faces: [Body.face(-Z)] }
            expose { Region Low; }
        }
        Template<long: Length>
        Struct Bolt {
            RegularPolygon2<6> Hex { center: [0mm, 0mm]; acrossFlats: 13mm }
            Circle2 Rod { center: [0mm, 0mm]; diameter: 8mm }
            Profile Head { Loop Outer { Hex |> TraceLoop } }
            Profile Shank { Loop Outer { Rod |> TraceLoop } }
            Compose Body { Base Cap { profile: Head; from: -5.3mm; to: 0mm } Boss Stem { on: Top; profile: Shank; height: long } }
            Region Seat { faces: [Body.face(Cap.Top)] }
            Region Shaft { faces: [Body.face(Stem.Wall)] }
            expose { Region Seat; Region Shaft; }
        }

        """;
    private const string Bolts = "Pattern Bolts over Ring.Sites { p => <Part Bolt = Bolt<long: 30mm>> Placement { from: Origin; to: World; translateLocal: [p.X, p.Y, 0mm]; } </Part> }";
    private const string Plate = "<Part Plate = Plate<across: 68mm>> Placement { from: Origin; to: World } </Part>";

    private static AssemblyM1CompilationResult Compile(string source) => new AssemblyM1Pipeline().Compile(source, "joint.firmament");
    private static string Faults(AssemblyM1CompilationResult r) => string.Join("\n", r.Diagnostics.Select(d => d.Code + ": " + d.Message));
    private static string[] Gaps(AssemblyM1CompilationResult built)
    {
        Assert.True(built.IsSuccess, Faults(built));
        return AssemblyContactFinder.Find(built, .6).Undeclared.Where(c => c.Surface == Kernel.Core.Geometry.SurfaceGeometryKind.Cylinder).Select(c => $"{c.APath} {Math.Round(c.GapMm, 6)}").Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void OneCircleDrivesTheHolesAndTheBolts()
    {
        var gaps = Gaps(Compile(Circle + $"Assembly J {{ Concept Struct Ring = BoltCircle<across: 68mm, count: 4>; <Assembly J> {Plate} {Bolts} </Assembly> }}"));
        Assert.Equal(["J.Bolts.B0.Bolt 0.5", "J.Bolts.B1.Bolt 0.5", "J.Bolts.B2.Bolt 0.5", "J.Bolts.B3.Bolt 0.5"], gaps);
    }

    [Fact]
    public void AJointOfAnySizeKeepsItsOwnCircle()
    {
        var joint = $"Template<across: Length> Subassembly Joint {{ Concept Struct Ring = BoltCircle<across: across, count: 4>; <Assembly Joint> {Plate.Replace("68mm", "across", StringComparison.Ordinal)} {Bolts} </Assembly> }}\n";
        var built = Compile(Circle + joint + "Assembly J { <Assembly J> <Assembly One = Joint<across: 68mm>> Placement { from: Origin; to: World } </Assembly> <Assembly Two = Joint<across: 60mm>> Placement { from: Origin; to: World; translateLocal: [0mm, 0mm, 100mm] } </Assembly> </Assembly> }");
        var gaps = Gaps(built); Assert.Equal(8, gaps.Length); Assert.All(gaps, g => Assert.EndsWith(" 0.5", g, StringComparison.Ordinal));
    }

    [Fact]
    public void TwoSubassembliesMayUseTheSameNames()
    {
        string Unit(string name, string across, int count) => $"Subassembly {name} {{ Concept Struct Ring = BoltCircle<across: {across}, count: {count}>; <Assembly {name}> {Bolts} </Assembly> }}\n";
        var built = Compile(Circle + Unit("L", "68mm", 3) + Unit("M", "50mm", 5) + "Assembly J { <Assembly J> <Assembly One = L> Placement { from: Origin; to: World } </Assembly> <Assembly Two = M> Placement { from: Origin; to: World; translateLocal: [0mm, 0mm, 100mm] } </Assembly> </Assembly> }");
        Assert.True(built.IsSuccess, Faults(built));
        var bolts = built.Ir!.Instances.Where(i => i.Path.ToString().EndsWith(".Bolt", StringComparison.Ordinal)).ToArray(); Assert.Equal(8, bolts.Length);
        // Each comes from one Pattern, over the layout under the name that it was written with.
        Assert.All(bolts, b => Assert.StartsWith("Set:Ring.Sites;", Assert.Single(b.Provenance!, p => p.Stage == "assembly-pattern").Evidence, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("M8x4", "")]
    [InlineData("Ring", "Concept Struct Ring { Points<Point2> Sites { B0: Point2(24mm, 24mm); B1: Point2(-24mm, 24mm); B2: Point2(-24mm, -24mm); B3: Point2(24mm, -24mm) } }")]
    public void ALayoutOfTheDocumentServesBoth(string layout, string own)
    {
        // Either the part takes the document's layout, or it has one of its own under that name.
        var source = Circle.Replace("Concept Struct Ring = BoltCircle<across: across, count: 4>;", own, StringComparison.Ordinal).Replace("Pattern Holes over Ring.Sites", $"Pattern Holes over {layout}.Sites", StringComparison.Ordinal)
            + $"Concept Struct {layout} {{ Points<Point2> Sites {{ B0: Point2(24mm, 24mm); B1: Point2(-24mm, 24mm); B2: Point2(-24mm, -24mm); B3: Point2(24mm, -24mm) }} }}\n"
            + $"Assembly J {{ <Assembly J> {Plate} {Bolts.Replace("Ring.Sites", layout + ".Sites", StringComparison.Ordinal)} </Assembly> }}";
        Assert.Equal(4, Gaps(Compile(source)).Length);
    }

    [Fact]
    public void ASeatUnderAHeadCanBeNamed()
    {
        var source = Circle + $"Assembly J {{ Concept Struct Ring = BoltCircle<across: 68mm, count: 4>; <Assembly J> {Plate} {Bolts} </Assembly>\n Interface<Contact> Under {{ a: Bolts.B0.Bolt.Seat; b: Plate.Low; kind: Seated }} }}";
        var built = Compile(source); Assert.True(built.IsSuccess, Faults(built));
        // A hexagon of 13 mm across flats, less the hole.
        Assert.Equal(Math.Sqrt(3) / 2 * 169 - Math.PI * 4.5 * 4.5, Assert.Single(built.Ir!.Contacts).AreaMm2, .5);
        var refused = Faults(Compile(source.Replace("face(Cap.Top)", "face(Cap.Rim)", StringComparison.Ordinal)));
        Assert.Contains("Body.face(Cap.Top)", refused, StringComparison.Ordinal); Assert.Contains("Body.face(Stem.Wall)", refused, StringComparison.Ordinal);
    }

    private const string Nut = """
        Template<hole: Length>
        Struct Nut {
            RegularPolygon2<6> Hex { center: [0mm, 0mm]; acrossFlats: 13mm }
            Circle2 Eye { center: [0mm, 0mm]; diameter: hole }
            Profile Section { Loop Outer { Hex |> TraceLoop } Loop Inner { Eye |> TraceLoop } }
            Extrude Body { profile: Section; from: 0mm; to: 6.8mm }
            Region Bore { faces: [Body.Side("profile:Section.Inner.Eye_Curve")] }
            Pmi { Thread Main { target: Bore; diameter: 8mm; pitch: 1.25mm; class: "6H" } }
            expose { Region Bore; }
        }
        Template<deep: Length>
        Struct Block {
            Box Body { size: [40mm, 40mm, 20mm] }
            Modify Body {
                Hole<Shaft> H1 { on: +Z; center: Point2(10mm, 0mm); diameter: 6.8mm; end: Blind(deep) }
                Hole<Shaft> H2 { on: +Z; center: Point2(-10mm, 0mm); diameter: 6.8mm; end: Blind(deep) }
            }
            Region Tap { feature: Body.H1 }
            Pmi { Thread Taps { target: [H1, H2]; diameter: 8mm; pitch: 1.25mm; class: "6H" } }
            expose { Region Tap; }
        }

        """;
    private static readonly string Screwed = Circle.Replace("expose { Region Seat;", "Pmi { Thread Main { target: Shaft; diameter: 8mm; pitch: 1.25mm; class: \"6g\" } Note Finish { text: \"ZINC PLATED\" } }\n expose { Region Seat;", StringComparison.Ordinal) + Nut + """
        Assembly J {
            <Assembly J>
                <Part B = Bolt<long: 30mm>> Placement { from: Origin; to: World } </Part>
                <Part N = Nut<hole: 6.8mm>> Placement { from: Origin; to: World; translateLocal: [0mm, 0mm, 15mm] } </Part>
                <Part C = Bolt<long: 12mm>> Placement { from: Origin; to: World; translateLocal: [110mm, 0mm, 20mm]; rotateLocal: { axis: X; angle: 180deg } } </Part>
                <Part P = Block<deep: 15mm>> Placement { from: Origin; to: World; translateLocal: [100mm, 0mm, 0mm] } </Part>
            </Assembly>
            Interface<Contact> Nutted { a: B.Shaft; b: N.Bore; kind: Threaded; engagement: 6mm }
            Interface<Contact> Tapped { a: C.Shaft; b: P.Tap; kind: Threaded }
        }
        """;

    [Fact]
    public void AThreadIsPmiOnItsWall()
    {
        var built = Compile(Screwed); Assert.True(built.IsSuccess, Faults(built));
        Assert.Equal([(6.8, 1.25), (12, 1.25)], built.Ir!.Contacts.Select(c => (Math.Round(c.Fit!.EngagementMm, 2), c.Fit.Limits.PitchMm!.Value)));
        // In the part's STEP it is a note that is attached to the round wall, and nothing is cut.
        var step = FirmamentBuildAndExport.CompileSource(Screwed[Screwed.IndexOf("Template<long", StringComparison.Ordinal)..Screwed.IndexOf("Template<hole", StringComparison.Ordinal)] + "Struct M8 = Bolt<long: 30mm>;");
        Assert.True(step.IsSuccess, string.Join("\n", step.Diagnostics.Select(d => d.Message)));
        var notes = Aetheris.Kernel.Core.Step242.Step242SemanticPmiInspector.Inspect(step.Value.StepText).Items;
        Assert.Contains("'note:Main','M8 x 1.25 - 6g'", step.Value.StepText, StringComparison.Ordinal); Assert.Contains("'note:Finish','ZINC PLATED'", step.Value.StepText, StringComparison.Ordinal);
        Assert.NotEmpty(notes); Assert.Contains("GEOMETRIC_ITEM_SPECIFIC_USAGE('firmament semantic target','target=Main'", step.Value.StepText, StringComparison.Ordinal);
        Assert.True(Aetheris.Kernel.Core.Step242.Step242Importer.ImportBody(step.Value.StepText).IsSuccess);
    }

    [Theory]
    [InlineData("Nut<hole: 6.8mm>", "Nut<hole: 8mm>", "firmament-thread-size", "tap drill is 6.65 to 7.32 mm")]
    [InlineData("target: Shaft; diameter: 8mm", "target: Shaft; diameter: 10mm", "firmament-thread-size", "drawn at 8 mm")]
    [InlineData("target: Shaft;", "target: Seat;", "firmament-thread-target", "round wall")]
    [InlineData("target: Shaft;", "target: Nothing;", "firmament-region-thread-target", null)]
    [InlineData("pitch: 1.25mm; class: \"6g\"", "class: \"6g\"", "firmament-region-thread", null)]
    [InlineData("pitch: 1.25mm; class: \"6g\"", "pitch: 1mm; class: \"6g\"", "thread-mismatch", "M8 x 1 - 6g")]
    [InlineData("target: [H1, H2];", "target: H2;", "thread-unknown", "J.P.Tap")]
    [InlineData("engagement: 6mm", "engagement: 9mm", "engagement-short", null)]
    [InlineData("b: P.Tap; kind: Threaded", "b: P.Tap; kind: Threaded; pitch: 1mm", "thread-mismatch", "pitch of 1 mm")]
    public void AThreadThatDoesNotFitIsRefused(string from, string to, string code, string? says)
    {
        Assert.Contains(from, Screwed, StringComparison.Ordinal);
        var faults = Faults(Compile(Screwed.Replace(from, to, StringComparison.Ordinal)));
        Assert.Contains(code, faults, StringComparison.Ordinal); if (says is not null) Assert.Contains(says, faults, StringComparison.Ordinal);
    }
}
