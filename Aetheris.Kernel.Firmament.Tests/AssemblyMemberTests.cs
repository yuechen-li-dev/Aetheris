using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>A part stands along a line of a layout, which gives it its length, and a Welded contact cuts two of them to meet.</summary>
[Trait("Suite", "Assembly")]
public sealed class AssemblyMemberTests
{
    private const string Tube = "SquareTube<width: 40mm, wall: 3mm>", Round = "RoundTube<diameter: 40mm, wall: 3mm>", Miter = "a: Rail.End; b: Side.Start; kind: Welded; cut: Miter; weld: Fillet(3mm)";

    private static string Corner(string weld = Miter, string rail = Tube, string side = Tube, string c = "600mm, 400mm, 0mm", string up = "; up: [0, 0, 1]", string more = "") => $$"""
        Use Standard.Sections;
        Concept Struct frame {
            Point3 A { position: [0mm, 0mm, 0mm] }
            Point3 B { position: [600mm, 0mm, 0mm] }
            Point3 C { position: [{{c}}] }
            Point3 M { position: [300mm, 0mm, 0mm] }
            Line3 Rail { from: A; to: B }
            Line3 Side { from: B; to: C }
            Line3 Stem { from: M; to: Point3(300mm, 300mm, 0mm) }
            Line3 Slant { from: M; to: Point3(100mm, 300mm, 80mm) }
        }
        Assembly Corner {
            <Assembly Corner>
                <Part Rail = {{rail}}> Placement { along: frame.Rail{{up}} } </Part>
                <Part Side = {{side}}> Placement { along: frame.Side{{up}} } </Part>
                {{more}}
            </Assembly>
            Interface<Contact> Weld { {{weld}} }
        }
        """.ReplaceLineEndings("\n");

    private static AssemblyM1CompilationResult Compile(string source, string? path = null)
    {
        var compiled = path is null ? new AssemblyM1Pipeline().Compile(source) : new AssemblyM1Pipeline().Compile(source, path);
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        return compiled;
    }

    private static string Fixture(string path) => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures", path));

    [Theory]
    [InlineData(Tube, 444)]
    [InlineData("RectangularTube<width: 30mm, height: 50mm, wall: 3mm>", 444)]
    [InlineData(Round, Math.PI * 111)]
    [InlineData("Angle<width: 40mm, height: 30mm, thickness: 4mm>", 264)]
    [InlineData("FlatBar<width: 40mm, thickness: 5mm>", 200)]
    [InlineData("RoundBar<diameter: 12mm>", Math.PI * 36)]
    public void AMiterCutsBothMembersOnOnePlane(string section, double area)
    {
        var compiled = Compile(Corner(rail: section, side: section, c: "800mm, 400mm, 0mm"));
        var contact = Assert.Single(compiled.Ir!.Contacts);
        var cut = Math.Cos(Math.Atan2(400, 200) / 2);
        Assert.Equal(AssemblyContactKind.Welded, contact.Kind); Assert.Equal(AssemblyContactStatus.Touching, contact.Status);
        Assert.Equal(area / cut, contact.AreaMm2, area * 0.01);
        Assert.DoesNotContain(compiled.Diagnostics, d => d.Code.Contains("overlap", StringComparison.Ordinal));
        // What the cut list says a piece weighs is what its solid holds.
        foreach (var part in compiled.Ir.Instances.Where(i => i.Member is not null))
        {
            var body = compiled.Geometry!.InstanceBodies[part.StableId];
            Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass));
            Assert.Equal(mass.AbsoluteVolume, part.Member!.VolumeMm3, 2e-5 * mass.AbsoluteVolume);
            Assert.Equal(area, part.Member.AreaMm2, 6);
        }
    }

    [Theory]
    [InlineData("Stem", 280d, 444d)] // the line runs 300 mm from the middle of the rail
    [InlineData("Slant", null, null)]
    public void AButtStopsAtTheWallOfTheMemberThatRunsThrough(string line, double? finished, double? area)
    {
        var compiled = Compile(Corner("a: Rail; b: Stem.Start; kind: Welded; cut: Butt; weld: Fillet(3mm)", c: "600mm, 0mm, 400mm", more: $"<Part Stem = {Tube}> Placement {{ along: frame.{line}; up: [0, 0, 1] }} </Part>")
            .Replace($"<Part Side = {Tube}> Placement {{ along: frame.Side; up: [0, 0, 1] }} </Part>", ""));
        var stem = compiled.Ir!.Instances.Single(i => i.Path.Segments[^1] == "Stem").Member!;
        Assert.Equal(AssemblyEndCutKind.Butt, stem.Start.Cut); Assert.Equal("Rail", stem.Start.Against); Assert.Equal(AssemblyEndCutKind.Square, stem.End.Cut);
        var contact = Assert.Single(compiled.Ir.Contacts);
        if (finished is null) Assert.True(stem.Start.AngleDegrees > 30); else { Assert.Equal(finished.Value, stem.FinishedLengthMm, 9); Assert.Equal(area!.Value, contact.AreaMm2, 6); }
        // The one that runs through keeps its length.
        Assert.Equal(600, compiled.Ir.Instances.Single(i => i.Path.Segments[^1] == "Rail").Member!.StockLengthMm, 9);
    }

    [Fact]
    public void TheBenchHasTheCutListThatItsLinesAsk()
    {
        var compiled = new AssemblyM1Pipeline().CompileFile(Fixture("Canonical/Structural/welded-workbench.firmament"));
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Message)));
        Assert.Empty(compiled.Diagnostics);
        var list = AssemblyCutList.Of(compiled.Ir!)!;
        Assert.Equal([(2, 1040d, 1000d, 45d, 45d), (4, 780, 780, 0, 0), (2, 640, 600, 45, 45), (2, 560, 560, 0, 0)],
            list.Pieces.Select(p => (p.Quantity, p.StockLengthMm, p.FinishedLengthMm, p.Start.AngleDegrees, p.End.AngleDegrees)));
        Assert.Equal(25.931376, list.MassKg!.Value, 6);
        Assert.Equal(12, list.Welds.Count);
        Assert.Equal(4, list.Welds.Count(w => w.Cut == AssemblyEndCutKind.Miter));
        // Ten tubes, four solids: pieces cut alike are one part.
        var step = AssemblyIrAp242Exporter.Export(compiled).Value;
        var imported = Step242AssemblyImporter.Import(step).Value;
        Assert.Equal(10, imported.Occurrences.Count); Assert.Equal(4, imported.Definitions.Count(d => d.Geometry is not null));
        Assert.Equal(list.ToJson(), AssemblyCutList.Of(new AssemblyM1Pipeline().CompileFile(Fixture("Canonical/Structural/welded-workbench.firmament")).Ir!)!.ToJson());
    }

    [Fact]
    public void ARailOfAPictureFrameIsATrapezoid()
    {
        var compiled = new AssemblyM1Pipeline().CompileFile(Fixture("Regression/LanguageBurnIn/frame/frame.firmament"));
        Assert.True(compiled.IsSuccess);
        var rail = compiled.Ir!.Instances.Single(i => i.Path.Segments[^1] == "AB");
        var body = compiled.Geometry!.InstanceBodies[rail.StableId];
        // Outside 740, inside 660: both ends lean the same way in, which a parallelogram's do not.
        var depths = body.Topology.Vertices.Select(v => { Assert.True(body.TryGetVertexPoint(v.Id, out var p)); return Math.Round(p.X, 6); }).ToHashSet();
        Assert.Superset(new HashSet<double> { -20, 720, 20, 680 }, depths);
        Assert.Equal(740, rail.Member!.StockLengthMm, 9);
    }

    [Fact]
    public void MembersWorkInsideASubassemblyAndAPattern()
    {
        var pair = Compile(Corner().Replace("Assembly Corner {\n    <", "Subassembly Corner {\n    <") + """

            Linear Sites feet { keys: [left, right]; start: [100mm, 0mm, 900mm]; step: [400mm, 0mm, 0mm]; }
            Assembly Pair {
                <Assembly Pair>
                    <Assembly One = Corner> Placement { from: Origin; to: World } </Assembly>
                    <Assembly Two = Corner> Placement { from: Origin; to: World; translateLocal: [0mm, 0mm, 500mm]; rotateLocal: { axis: X; angle: 30deg } } </Assembly>
                    Pattern Legs over feet { site => {
                        Concept Struct leg { Line3 Axis { from: Point3(site.X, site.Y, site.Z); to: Point3(site.X, site.Y, site.Z + 200mm) } }
                        <Part Leg = SquareTube<width: 40mm, wall: 3mm>> Placement { along: leg.Axis } </Part>
                    } }
                </Assembly>
            }
            """);
        Assert.Equal(6, pair.Ir!.Instances.Count(i => i.Member is not null));
        Assert.Equal(["Pair.One.Weld", "Pair.Two.Weld"], pair.Ir.Contacts.Select(c => c.Name).Order());
        Assert.All(pair.Ir.Contacts, c => Assert.Equal(444 * Math.Sqrt(2), c.AreaMm2, 4));
        Assert.Equal(2, AssemblyCutList.Of(pair.Ir)!.Pieces.Single(p => p.StockLengthMm == 200).Quantity);
    }

    [Fact]
    public void AFrameWithParametersIsCutForEachUse()
    {
        var path = Fixture("Canonical/Structural/parametric-frame.firmament");
        foreach (var source in new[] { File.ReadAllText(path), File.ReadAllText(path).Replace("Use Standard.Sections;", OwnTube) })
        {
            var list = AssemblyCutList.Of(Compile(source, path).Ir!)!;
            Assert.Equal([1540d, 1240, 820, 820], list.Pieces.Select(p => p.StockLengthMm)); Assert.Equal([1, 1, 2, 2], list.Pieces.Select(p => p.Quantity));
        }
    }

    // Written in the document, where a unit's own text does not hold it.
    private const string OwnTube = """
        Template<width: Length, wall: Length, run: Length> Struct SquareTube {
            Rect2 Outline { center: [0mm, 0mm]; size: [width, width] }
            Profile Section { Loop Outer { Outline |> TraceLoop } Loop Inner { Outline |> TraceLoop |> Inset(wall, Round) } }
            Extrude Bar { profile: Section; from: 0mm; to: run }
        }
        """;

    [Fact]
    public void AnAuthorsOwnSectionStandsForTheLibrarys()
    {
        var compiled = Compile(Corner() + """

            Template<width: Length, wall: Length, run: Length> Struct SquareTube {
                Rect2 Outline { center: [0mm, 0mm]; size: [width, width] }
                Profile Solid { Loop Outer { Outline |> TraceLoop } }
                Extrude Bar { profile: Solid; from: 0mm; to: run }
            }
            """);
        Assert.All(compiled.Ir!.Instances.Where(i => i.Member is not null), i => Assert.Equal(1600, i.Member!.AreaMm2, 9));
    }

    [Theory]
    [InlineData("disconnected-joint", "assembly-member-cut-apart")]
    [InlineData("invalid-section-dimensions", "assembly-member-section-invalid")]
    [InlineData("joint-unknown-member", "assembly-member-cut-needs-members")]
    [InlineData("missing-section-orientation", "assembly-member-up-required")]
    [InlineData("round-butt-unsupported", "assembly-member-cut-curved")]
    [InlineData("wall-thickness-too-large", "assembly-member-section-invalid")]
    [InlineData("weld-larger-than-wall", "assembly-contact-weld-size")]
    [InlineData("welded-without-cut", "assembly-contact-not-touching")]
    [InlineData("zero-length-member", "assembly-member-line-empty")]
    public void EachMistakeIsRefusedWhereItIsWritten(string file, string code)
    {
        var compiled = new AssemblyM1Pipeline().CompileFile(Fixture($"Invalid/Structural/{file}.firmament"));
        Assert.False(compiled.IsSuccess);
        var error = compiled.Diagnostics.First(d => d.Severity == AssemblyDiagnosticSeverity.Error);
        Assert.Equal(code, error.Code); Assert.NotNull(error.SourceSpan);
    }

    [Theory]
    [InlineData("a: Rail.End; b: Side.Start; kind: Welded; cut: Butt", "assembly-member-cut-primary")]
    [InlineData("a: Rail; b: Side.Start; kind: Welded; cut: Miter", "assembly-member-cut-end-required")]
    [InlineData("a: Rail.End; b: Side.Start; kind: Welded; cut: Scarf", "assembly-contact-cut-invalid")]
    [InlineData("a: Rail.End; b: Side.Start; kind: Welded; cut: Miter; weld: Fillet", "assembly-contact-weld-invalid")]
    [InlineData("a: Rail.End; b: Side.Start; kind: Welded; cut: Miter; primary: Rail", "assembly-contact-primary-invalid")]
    [InlineData("a: Corner.Rail.End; b: Corner.Side.Start; kind: Seated; cut: Miter", "assembly-contact-cut-invalid")]
    public void AWeldSaysWhatItNeeds(string weld, string code) => Refused(Corner(weld), code);

    [Fact]
    public void MembersSayWhatTheyNeed()
    {
        Refused(Corner(side: "SquareTube<width: 30mm, wall: 3mm>"), "assembly-contact-not-touching");
        Refused(Corner(c: "900mm, 400mm, 200mm"), "assembly-contact-miter-mismatch");
        Refused(Corner(c: "600mm, 15mm, 0mm"), "assembly-member-cuts-cross");
        Refused(Corner(side: "SquareTube<width: 40mm, wall: 3mm, length: 400mm>"), "assembly-member-length-parameter");
        Refused(Corner(side: "SquareTube<width: 40mm>"), "assembly-member-length-parameter");
        Refused(Corner(up: "; from: Origin"), "assembly-member-field-unknown");
        Refused(Corner().Replace("along: frame.Side", "along: frame.Sid"), "assembly-member-line-unresolved");
        Refused(Corner().Replace("along: frame.Side; up: [0, 0, 1]", "along: frame.Side; up: [0, 1, 0]"), "assembly-member-up-parallel");
        Refused(Corner(more: $"<Part Stem = {Tube}> Placement {{ along: frame.Stem }} </Part>") .Replace("    Interface<Contact> Weld",
            "    Interface<Contact> Second { a: Stem.Start; b: Rail.End; kind: Welded; cut: Butt; primary: Stem }\n    Interface<Contact> Weld"), "assembly-member-cut-twice");
    }

    [Fact]
    public void AnAssemblyRefusesWhatNothingWouldRead()
    {
        Refused(Corner().Replace("Assembly Corner {\n", "Assembly Corner {\n    Fillet Lost { radius: 1mm }\n"), "assembly-statement-unknown");
        Refused(Corner().Replace("Assembly Corner {\n", "Assembly Corner {\n    Require Never => 1mm > 2mm\n"), "assembly-require-unsupported");
        Refused("Require Never => 1mm > 2mm\n" + Corner(), "assembly-require-failed");
        Compile("Static Width: Length = 40mm\nRequire Wide => Width > 2mm\n" + Corner());
    }

    private static void Refused(string source, string code)
    {
        var compiled = new AssemblyM1Pipeline().Compile(source);
        Assert.False(compiled.IsSuccess);
        Assert.Contains(compiled.Diagnostics, d => d.Severity == AssemblyDiagnosticSeverity.Error && d.Code == code);
    }

    [Fact]
    public void TheOldStructureSyntaxSaysWhatReplacedIt()
    {
        var built = FirmamentBuildAndExport.CompileSource(File.ReadAllText(Fixture("Invalid/Structural/retired-structure.firmament")));
        Assert.False(built.IsSuccess);
        Assert.Equal("firmament-structure-retired", FirmamentFrontendSchemas.SelectAuthored(File.ReadAllText(Fixture("Invalid/Structural/retired-structure.firmament"))).LocatedDiagnostics.Single().Code);
    }
}
