using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Assembly")]
public sealed class StandardPartsTests
{
    private const string Pad = "Struct Pad { Box Body { size: [10mm, 10mm, 5mm] } Region Up { faces: [Body.face(+Z)] } expose { Region Up; } } ";
    private const string Two = "<Part P = Pad> Placement { from: Origin; to: World } </Part> <Part Q = Pad> Placement { from: Origin; to: World; translateLocal: [0mm, 0mm, 10mm]; rotateLocal: { axis: X; angle: 180deg } } </Part>";
    private const string Steel = "Appearance Plain { Color: [0.6, 0.6, 0.6]; Metallic: 1; Roughness: 0.4; } Material Steel { Identity: \"Standard.Materials.Steel.ASTM_A36\"; Appearance: Plain; } ";

    private static AssemblyM1CompilationResult Compile(string source) => new AssemblyM1Pipeline().Compile(source, "parts.firmament");
    private static string Faults(AssemblyM1CompilationResult r) => string.Join("\n", r.Diagnostics.Select(d => d.Code + ": " + d.Message));
    private static AssemblyM1CompilationResult Built(string source) { var built = Compile(source); Assert.True(built.IsSuccess, Faults(built)); return built; }
    private static string At(int x) => $"Placement {{ from: Origin; to: World; translateLocal: [{x}mm, 0mm, 0mm] }}";

    /// <summary>Volumes against the closed form of the table's own numbers.</summary>
    [Fact]
    public void LibraryPartsHaveTheVolumeOfTheirDimensions()
    {
        var built = Built($"Use Standard.Fasteners; Use Standard.Flanges; Assembly J {{ <Assembly J> <Part A = HexScrew<size: M10, long: 40mm>> {At(0)} </Part> <Part B = SocketScrew<size: M12, long: 40mm>> {At(100)} </Part>"
            + $" <Part C = HexNut<size: M8>> {At(200)} </Part> <Part D = Washer<size: M8>> {At(300)} </Part> <Part E = WeldNeckFlange<spec: NPS_1_CL150>> {At(500)} </Part> <Part F = Reducer<spec: Reducer_2_x_1>> {At(700)} </Part> <Part G = Tee<spec: Tee_1_x_1_2>> {At(900)} </Part> </Assembly> }}");
        var parts = AssemblyPartsList.Of(built.Ir!, built.Geometry!).Parts; Assert.All(parts, p => Assert.True(p.Exact));
        double Volume(string of) => parts.Single(p => p.Definition.StartsWith(of + "<", StringComparison.Ordinal)).VolumeMm3!.Value;
        static double Hex(double flats) => Math.Sqrt(3) / 2 * flats * flats; static double Disc(double d) => Math.PI / 4 * d * d; static double Cone(double a, double b, double h) => Math.PI / 12 * h * (a * a + a * b + b * b);
        Assert.Equal(Hex(16) * 6.4 + Disc(10) * 40, Volume("HexScrew"), 3);
        Assert.Equal(Disc(18) * 12 - Hex(10) * 6 + Disc(12) * 40, Volume("SocketScrew"), 3);
        Assert.Equal((Hex(13) - Disc(6.8)) * 6.8, Volume("HexNut"), 3);
        Assert.Equal((Disc(16) - Disc(8.4)) * 1.6, Volume("Washer"), 3);
        Assert.Equal(Disc(50.8) * 2 + (Disc(110) - 4 * Disc(15.9)) * 10.7 + Cone(49, 33.4, 40.5 - 12.7) + Disc(33.4) * 13.5 - Disc(26.64) * 54, Volume("WeldNeckFlange"), 3);
        Assert.Equal((Disc(60.3) - Disc(52.48)) * 19 + Cone(60.3, 33.4, 38) - Cone(52.48, 26.64, 38) + (Disc(33.4) - Disc(26.64)) * 19, Volume("Reducer"), 3);
        // The branch meets the run in a curve, so this one is against a separate numerical integral.
        Assert.InRange(Volume("Tee"), 27202.7, 27202.9);
    }

    [Fact]
    public void APatternPublishesItsRegionsTogether()
    {
        string Joint(string count) => "Use Standard.Fasteners; Template<n: Int> Struct Plate { Concept Struct Ring = BoltCircle<across: 60mm, count: n>; Circle2 Rim { center: [0mm, 0mm]; diameter: 90mm } Profile Section { Loop Outer { Rim |> TraceLoop } }"
            + " Extrude Body { profile: Section; from: 0mm; to: 10mm } Feature Drill(center: Point2) -> Hole<Shaft> { return Hole<Shaft> { on: +Z; center: center; diameter: 9mm; end: ThroughAll; } } Modify Body { Pattern Holes over Ring.Sites { p => Drill(center: p) } } Region Low { faces: [Body.face(-Z)] } expose { Region Low; } }"
            + " Template<n: Int> Subassembly Screws { Concept Struct Ring = BoltCircle<across: 60mm, count: n>; <Assembly Screws> Pattern Set over Ring.Sites { p => <Part Screw = HexScrew<size: M8, long: 20mm>> Placement { from: Origin; to: World; translateLocal: [p.X, p.Y, 0mm] } </Part> } </Assembly> expose { Region Seats = Set.Screw.Seat; } }"
            + $" Assembly J {{ <Assembly J> <Part P = Plate<n: 3>> Placement {{ from: Origin; to: World }} </Part> <Assembly S = Screws<n: 3>> Placement {{ from: Origin; to: World }} </Assembly> </Assembly> Interface<Contact> Heads {{ a: S.Seats; b: P.Low; kind: Seated{count} }} }}";
        Assert.Equal(["Heads[S.Seats_B0, P.Low]", "Heads[S.Seats_B1, P.Low]", "Heads[S.Seats_B2, P.Low]"], Built(Joint("; count: 3")).Ir!.Contacts.Select(c => c.Name));
        Assert.Contains("assembly-contact-count-required: Contact 'Heads' names the Regions of a Pattern", Faults(Compile(Joint(""))), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 4, null)]
    [InlineData(90, 4, null)]
    [InlineData(60, 6, null)]
    [InlineData(30, 4, "Require 'Clocked': 30° == 0°")]
    [InlineData(90, 6, "Require 'Clocked': 30° == 0°")]
    public void TwoPortsAreTurnedBySomeStepsOfTheirBolts(int angle, int bolts, string? wrong)
    {
        var face = $"Struct Face {{ Box Body {{ size: [40mm, 40mm, 5mm] }} Region Up {{ faces: [Body.face(+Z)] }} expose {{ Semantic Port {{ DatumFrame Frame = [0mm, 0mm, 5mm] x [1, 0, 0] y [0, 1, 0] z [0, 0, 1]; Region Up; Int Bolts = {bolts}; }} }} }} ";
        var built = Compile("Interface<Fixed> Same { Role A requires DimensionalCapable; Role B requires DimensionalCapable; Require Clocked => Turn(A, B, A.Bolts) == 0; } " + face + "Assembly J { <Assembly J> <Part P = Face> Placement { from: Origin; to: World } </Part>"
            + $" <Assembly G> <Part Q = Face> Placement {{ from: Origin; to: World; translateLocal: [0mm, 0mm, 10mm]; rotateLocal: {{ axis: X; angle: 180deg }}; }} </Part> </Assembly> <Part T = Face> Placement {{ from: Origin; to: World; translateLocal: [100mm, 0mm, 0mm]; rotateLocal: {{ axis: Z; angle: {angle}deg }} }} </Part>"
            + " <Part U = Face> Placement { from: Origin; to: World; translateLocal: [100mm, 0mm, 10mm]; rotateLocal: { axis: X; angle: 180deg } } </Part> </Assembly> Interface<Contact> One { a: P.Port.Up; b: G.Q.Port.Up; kind: Seated; by: Same } Interface<Contact> Two { a: T.Port.Up; b: U.Port.Up; kind: Seated; by: Same } }");
        if (wrong is null) Assert.True(built.IsSuccess, Faults(built));
        else Assert.Equal($"assembly-contact-by-failed: Contact 'Two' does not meet Interface 'Same', {wrong}.", Faults(built));
    }

    [Theory]
    [InlineData("class: \"6g\"; length: 30mm", null)]
    [InlineData("class: \"2A\"", null)]
    [InlineData("class: \"6H\"", "which is for a hole, and it is on a shank. Write 6g")]
    [InlineData("class: \"fine\"", "which is no tolerance class of a thread")]
    [InlineData("length: 41mm", "is 41 mm long, and its wall is 40 mm long")]
    public void AThreadsClassAndLengthSuitItsWall(string stated, string? wrong)
    {
        var built = FirmamentBuildAndExport.CompileSource("Struct Rod { Circle2 Round { center: [0mm, 0mm]; diameter: 8mm } Profile Section { Loop Outer { Round |> TraceLoop } } Extrude Body { profile: Section; from: 0mm; to: 40mm }"
            + $" Region Shaft {{ faces: [Body.Side(\"profile:Section.Outer.Round_Curve\")] }} Pmi {{ Thread Main {{ target: Shaft; diameter: 8mm; pitch: 1.25mm; {stated} }} }} }}");
        if (wrong is not null) { Assert.Contains(wrong, string.Join("\n", built.Diagnostics.Select(d => d.Message)), StringComparison.Ordinal); return; }
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        if (stated.Contains("30mm", StringComparison.Ordinal)) Assert.Contains("'M8 x 1.25 - 6g x 30'", built.Value.StepText, StringComparison.Ordinal);
    }

    [Fact]
    public void AStructWithoutParametersIsAPart()
    {
        var direct = Built(Pad + $"Assembly J {{ <Assembly J> {Two} </Assembly> Interface<Contact> C {{ a: P.Up; b: Q.Up; kind: Seated }} }}");
        Assert.Equal(100, Assert.Single(direct.Ir!.Contacts).AreaMm2, 6);
        var nested = Built(Pad + $"Template<gap: Length> Subassembly Pair {{ <Assembly Pair> {Two.Replace("0mm, 0mm, 10mm", "0mm, 0mm, gap", StringComparison.Ordinal)} </Assembly> Interface<Contact> C {{ a: P.Up; b: Q.Up; kind: Seated }} }} Assembly J {{ <Assembly J> <Assembly A = Pair<gap: 10mm>> Placement {{ from: Origin; to: World }} </Assembly> </Assembly> }}");
        Assert.Equal(100, Assert.Single(nested.Ir!.Contacts).AreaMm2, 6);
    }

    [Fact]
    public void TheMaterialOfASubassemblyIsThatOfItsPartsWithoutOne()
    {
        var built = Built(Steel + "Material Brass { Identity: \"House.Brass\"; Appearance: Plain; } " + Pad + $"Template<gap: Length> Subassembly Pair {{ <Assembly Pair> {Two.Replace("<Part Q = Pad>", "<Part Q = Pad> Material: Brass;", StringComparison.Ordinal)} </Assembly> }}"
            + " Assembly J { <Assembly J> <Assembly A = Pair<gap: 1mm>> material: Steel; Placement { from: Origin; to: World } </Assembly> </Assembly> }");
        var list = AssemblyPartsList.Of(built.Ir!, built.Geometry!);
        Assert.Equal([("House.Brass", (double?)null), ("Standard.Materials.Steel.ASTM_A36", .003925)], list.Parts.Select(p => (p.Material!, p.MassKg)));
        Assert.Null(list.MassKg);
    }

    [Fact]
    public void AssemblyMassAndCentreCountEveryPart()
    {
        var built = Built(Steel + Pad + $"Assembly J {{ <Assembly J> {Two.Replace("Placement", "Material: Steel; Placement", StringComparison.Ordinal)} <Part R = Pad> Material: Steel; {At(30)} </Part> </Assembly> }}");
        var list = AssemblyPartsList.Of(built.Ir!, built.Geometry!);
        Assert.Equal(3 * 500 * 7850e-9, list.MassKg!.Value, 6); Assert.Equal([10, 0, 12.5 / 3], list.CentreMm!.Select(x => x).ToArray(), (a, b) => Math.Abs(a - b) < 1e-5);
    }

    private const string Loop = "Use Standard.Piping; Assembly Ring { Concept Struct lines { Path3 Loop { from: Point3(200mm, 0mm, 0mm) Corner A { at: Point3(400mm, 0mm, 0mm) } Corner Over { at: Point3(400mm, 300mm, 0mm) } Corner C { at: Point3(0mm, 300mm, 0mm) } Corner D { at: Point3(0mm, 0mm, 0mm) } to: Point3(200mm, 0mm, 0mm) } }";

    [Fact]
    public void APathThatEndsWhereItStartsIsARing()
    {
        var ring = Built(Loop + " <Assembly Ring> <Assembly Loop = PipeRun<spec: NPS_1_Sch40>> Placement { along: lines.Loop } </Assembly> </Assembly> }");
        // Five pipes and four elbows have nine joints when they close.
        Assert.Equal(9, ring.Ir!.Contacts.Count(c => c.Kind == AssemblyContactKind.Welded));
        Assert.Contains("Ring.Loop.Over", ring.Ir.Instances.Select(i => i.Path.ToString()));
        // One bent tube would touch itself.
        Assert.Contains("runs into itself", Faults(Compile(Loop.Replace("Use Standard.Piping;", "Use Standard.Sections;", StringComparison.Ordinal) + " <Assembly Ring> <Part Loop = BentTube<diameter: 20mm, wall: 2mm, bend: 40mm>> Placement { along: lines.Loop } </Part> </Assembly> }")), StringComparison.Ordinal);
    }

    /// <summary>Flanges, gaskets, studs, nuts, a reducer and a tee, all from the library and all touching what they should.</summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void ASpoolOfLibraryPartsCloses()
    {
        var built = Built(File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Piping/flanged-spool.firmament")));
        Assert.Equal(64, built.Ir!.Contacts.Count); Assert.Empty(AssemblyContactFinder.Find(built, .4).Undeclared);
        // Everything but the three gaskets has a density.
        Assert.Equal(3, AssemblyPartsList.Of(built.Ir, built.Geometry!).Parts.Where(p => p.MassKg is null).Sum(p => p.Quantity));
    }
}
