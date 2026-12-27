using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Assembly")]
public sealed class PipeRunTests
{
    private static string Fixture(string name) => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Piping/" + name));
    private static readonly string Skid = Fixture("pump-skid.firmament"), Offset = Fixture("offset-run.firmament");

    private static AssemblyM1CompilationResult Compile(string source) => new AssemblyM1Pipeline().Compile(source, "pipes.firmament");
    private static string Messages(AssemblyM1CompilationResult result) => string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message));
    private static AssemblyM1CompilationResult Built(string source) { var result = Compile(source); Assert.True(result.IsSuccess, Messages(result)); return result; }
    private static string With(string from, string to) { Assert.Contains(from, Skid, StringComparison.Ordinal); return Skid.Replace(from, to, StringComparison.Ordinal); }

    // One run between two points, for what does not need the skid.
    private static string Run(string path, string more = "", string spec = "NPS_1_Sch40", string place = "along: lines.Main") => $$"""
        Use Standard.Piping;
        Template<A: Length> Struct Cube { Box Body { size: [A, A, A] } }
        Assembly One {
            Concept Struct lines { Path3 Main { {{path}} } }
            {{more}}
            <Assembly One>
                <Assembly Main = PipeRun<spec: {{spec}}>> Placement { {{place}} } </Assembly>
                <Part Block = Cube<A: 100mm>> Placement { from: Origin; to: World; translateLocal: [100mm, 200mm, 0mm] } </Part>
            </Assembly>
        }
        """;
    private const string Bent = "from: Point3(0mm, 0mm, 0mm) Corner A { at: Point3(200mm, 0mm, 0mm) } to: Point3(200mm, 0mm, 200mm)";

    [Fact]
    public void ARunIsStraightPipesAndElbowsThatShareTheirShapes()
    {
        var result = Built(Skid); var ir = result.Ir!; var list = AssemblyCutList.Of(ir)!;
        // Two runs of five pipes and four elbows, in four lengths and one elbow.
        Assert.Equal([524, 324, 224, 112], list.Pieces.Select(p => p.StockLengthMm).OrderDescending());
        Assert.Equal(10, list.Pieces.Sum(p => p.Quantity));
        var elbow = Assert.Single(list.Fittings); Assert.Equal((8, 90, 38), (elbow.Quantity, elbow.AngleDegrees, elbow.RadiusMm));
        Assert.Equal(16, list.Welds.Count(w => w.Kind == AssemblyWeldKind.Butt));
        Assert.All(list.Welds, w => Assert.Equal(33.4 * Math.PI, w.AroundMm!.Value, 2));
        var run = ir.Instances.Single(i => i.Path.ToString() == "PumpSkid.Supply").Run!;
        Assert.Equal((5, 4, "Pipe1", "Pipe5"), (run.Pipes, run.Elbows, run.First, run.Last));
        // The centreline is the length of the pipes and the quarter circles.
        Assert.Equal(2 * 112 + 2 * 324 + 524 + 4 * 38 * Math.PI / 2, run.LengthMm, 5);
        Assert.Equal(7, ir.Instances.Where(i => i.Kind == AssemblyInstanceKind.Part).Select(i => i.DefinitionIdentity).Distinct().Count());

        var length = ir.Instances.Sum(i => i.Run?.LengthMm ?? 0);
        var metal = Math.PI * 3.38 * (33.4 - 3.38); const double density = 7850;
        Assert.Equal(metal * 38 * Math.PI / 2, elbow.VolumeMm3, 2);
        Assert.Equal(metal * length, list.Pieces.Sum(p => p.Quantity * p.VolumeMm3) + 8 * elbow.VolumeMm3, 1);
        // The solids themselves, not only the list.
        var solids = result.Geometry!.InstanceBodies.Where(b => ir.Instances.Single(i => i.StableId == b.Key) is { Fitting: not null } or { Member: not null }).Sum(b => BrepMassProperties.EvaluatePreferredVolume(b.Value).AbsoluteVolume);
        Assert.Equal(metal * length, solids, 0);
        Assert.InRange(list.MassKg!.Value / (metal * length * 1e-9 * density), 0.99, 1.01);
    }

    [Fact]
    public void EveryPieceStandsOnThePathWhereItsNeighbourEnds()
    {
        var ir = Built(Skid).Ir!;
        var welds = ir.Contacts.Where(c => c.Kind == AssemblyContactKind.Welded).ToArray(); Assert.Equal(17, welds.Length);
        Point3D Start(string name) => Transform3D.FromRowMajor(ir.Instances.Single(i => i.Path.ToString() == "PumpSkid.Supply." + name).ResolvedTransform!.Matrix).Apply(Point3D.Origin);
        // Pump.Low is at [150, -80, 100]. The corners are 150 out and then up to 500, and an elbow takes 38 of each leg.
        foreach (var (name, at) in new[] { ("Pipe1", new Point3D(150, -80, 100)), ("Rise", new(262, -80, 100)), ("Pipe2", new(300, -80, 138)), ("Cross", new(300, -80, 462)), ("Pipe3", new(338, -80, 500)), ("Drop", new(862, -80, 500)) })
            Assert.InRange((Start(name) - at).Length, 0, 1e-6);
    }

    [Fact]
    public void ElbowsOfAnyAngleAndRunsInAnAssemblyUsedTwice()
    {
        var result = Built(Offset); var list = AssemblyCutList.Of(result.Ir!)!;
        var elbow = Assert.Single(list.Fittings); Assert.Equal((4, 45, 76), (elbow.Quantity, elbow.AngleDegrees, elbow.RadiusMm));
        Assert.Equal(300 - 76 * Math.Tan(Math.PI / 8), list.Pieces.Single(p => p.Quantity == 4).StockLengthMm, 2);
        // A pipe of 60.3 mm passes a post of 60 mm, 120 mm from axis to axis, wherever the two are placed.
        Assert.Equal(["Two.L1.Free", "Two.L2.Free"], result.Ir!.Clearances.Select(c => c.Name));
        Assert.All(result.Ir.Clearances, c => Assert.InRange(c.LeastMm!.Value, 120 - 30 - 30.15 - 1e-3, 120 - 30 - 30.15 + 0.05));
    }

    [Fact]
    public void TheLeastDistanceIsFoundAndSaidWhereItIs()
    {
        // The pipe's axis is at y = 0 and the block's near face at y = 150.
        var ok = Built(Run(Bent, "Require Clear => Clearance(Main, Block) >= 133mm;"));
        Assert.Equal(150 - 16.7, ok.Ir!.Clearances.Single().LeastMm!.Value, 3);
        var close = Compile(Run(Bent, "Require Clear => Clearance(Main) >= 134mm;"));
        Assert.Contains("assembly-clearance-short: Require 'Clear': 'Main' comes within 133.3 mm of 'One.Block'", Messages(close));
        // Past the outside of an elbow, the distance is that to the bend, not to the corner.
        var round = Built(Run(Bent, "Require Clear => Clearance(Main, Block) >= 1mm;").Replace("[100mm, 200mm, 0mm]", "[250mm, 0mm, -150mm]", StringComparison.Ordinal));
        Assert.Equal(Math.Sqrt(38 * 38 + 88 * 88) - 38 - 16.7, round.Ir!.Clearances.Single().LeastMm!.Value, 3);
    }

    [Fact]
    public void RunsThatCrossAreRefused()
    {
// Both runs at one height, and the return goes across the supply and back.
        var crossing = With("            Corner Drop { at: Point3(Tank.Low.X", """
                        Corner Out { at: Point3(500mm, 80mm, 400mm) }
                        Corner Beyond { at: Point3(500mm, -200mm, 400mm) }
                        Corner Along { at: Point3(700mm, -200mm, 400mm) }
                        Corner Back { at: Point3(700mm, 80mm, 400mm) }
                        Corner Drop { at: Point3(Tank.Low.X
            """.TrimEnd()).Replace("500mm)", "400mm)", StringComparison.Ordinal);
        Assert.Contains("assembly-solid-overlap", Messages(Compile(crossing.Replace("Require SupplyClear => Clearance(Supply) >= 30mm;", "", StringComparison.Ordinal))));
        Assert.Contains("'Supply' comes within 0 mm of 'PumpSkid.Return'", Messages(Compile(crossing)));
    }

    [Theory]
    [InlineData("a: Supply.Start", "a: Supply", "assembly-contact-run-end-required")]
    [InlineData("Low { DatumFrame Frame = [width / 2,", "Low { DatumFrame Frame = [width / 2 + 2mm,", "assembly-contact-not-touching")]
    [InlineData("Clearance(Return, Motor)", "Clearance(Return, Tank)", "assembly-clearance-touches")]
    [InlineData("Clearance(Return, Motor)", "Clearance(Return, Moto)", "assembly-clearance-unresolved")]
    [InlineData("Clearance(Return, Motor)", "Clearance(Motor, Pump)", "assembly-clearance-not-a-tube")]
    [InlineData("Clearance(Return, Motor) >=", "Clearance(Return, Motor) <=", "assembly-clearance-invalid")]
    [InlineData("Clearance(Return, Motor) >= 30mm", "Return.Length >= 30mm", "assembly-require-unsupported")]
    [InlineData("Corner Cross { at: Point3(Pump.High.X", "Corner Pipe2 { at: Point3(Pump.High.X", "assembly-path-run-name")]
    [InlineData("material: Steel; Placement { along: lines.Return }", "material: Stel; Placement { along: lines.Return }", "assembly-appearance-unknown-material")]
    [InlineData("Placement { along: lines.Return } </Assembly>", "Placement { along: lines.Return; up: [0, 0, 1] } </Assembly>", "assembly-member-field-unknown")]
    [InlineData("Placement { along: lines.Return } </Assembly>", "Placement { along: lines.Return } <Part X = Block<width: 3mm, depth: 3mm, height: 2mm>> Placement { from: Origin; to: World } </Part> </Assembly>", "assembly-member-run-content")]
    [InlineData("Return = PipeRun<spec: NPS_1_Sch40>", "Return = RoundWire<diameter: 8mm, bend: 20mm>", "assembly-member-run-solid")]
    public void Refused(string from, string to, string code) =>
        Assert.Contains(code + ":", Messages(Compile(With(from, to).Replace("Use Standard.Piping;", "Use Standard.Piping;\nUse Standard.Sections;", StringComparison.Ordinal))));

    [Fact]
    public void ARunOnAStraightLineIsOnePipe_AndABentTubeCanBeARun()
    {
        var one = Built(Run("from: Point3(0mm, 0mm, 0mm) to: Point3(0mm, 0mm, 250mm)")); var list = AssemblyCutList.Of(one.Ir!)!;
        Assert.Equal(250, Assert.Single(list.Pieces).StockLengthMm); Assert.Empty(list.Fittings); Assert.Empty(list.Welds);
        var tube = Built(Run(Bent).Replace("Use Standard.Piping;", "Use Standard.Piping;\nUse Standard.Sections;", StringComparison.Ordinal).Replace("PipeRun<spec: NPS_1_Sch40>", "BentTube<diameter: 20mm, wall: 2mm, bend: 40mm>", StringComparison.Ordinal));
        Assert.Equal(40, Assert.Single(AssemblyCutList.Of(tube.Ir!)!.Fittings).RadiusMm);
        // Without the library there is nothing to make the run of.
        Assert.Contains("assembly-member-run-parts: 'Main' is made of Pipe and Elbow, and there is no 'Pipe'. Write Use Standard.Piping;", Messages(Compile(Run(Bent)
            .Replace("Use Standard.Piping;", "Use Standard.Sections;", StringComparison.Ordinal).Replace("PipeRun<spec: NPS_1_Sch40>", "BentTube<diameter: 20mm, wall: 2mm, bend: 40mm>", StringComparison.Ordinal))));
    }

    [Fact]
    public void TheEndsOfABentTubeCanBeSeated()
    {
        var bent = With("<Assembly Supply = PipeRun<spec: NPS_1_Sch40>> material: Steel; Placement { along: lines.Supply } </Assembly>", "<Part Supply = PipeRun<spec: NPS_1_Sch40>> material: Steel; Placement { along: lines.Supply } </Part>");
        Assert.Equal(Math.PI * 33.4, AssemblyCutList.Of(Built(bent).Ir!)!.Welds.Single(w => w.Name == "SupplyAtTank").AroundMm!.Value, 1);
        Assert.Contains("'PumpSkid.Supply.Start' and 'PumpSkid.Pump.Side' are 2 mm apart", Messages(Compile(bent.Replace("Low { DatumFrame Frame = [width / 2,", "Low { DatumFrame Frame = [width / 2 + 2mm,", StringComparison.Ordinal))));
    }

    [Theory]
    [InlineData("NPS_1_2_Sch40", 21.3, 2.77, 38)]
    [InlineData("NPS_3_4_Sch40", 26.7, 2.87, 38)]
    [InlineData("NPS_1_1_4_Sch40", 42.2, 3.56, 48)]
    [InlineData("NPS_1_1_2_Sch40", 48.3, 3.68, 57)]
    [InlineData("NPS_2_Sch40", 60.3, 3.91, 76)]
    public void LibrarySizes(string spec, double diameter, double wall, double bend)
    {
        var fitting = Built(Run(Bent, spec: spec)).Ir!.Instances.Single(i => i.Fitting is not null).Fitting!;
        Assert.Equal((diameter, wall, bend, 90), (fitting.DiameterMm, fitting.WallMm, fitting.RadiusMm, fitting.AngleDegrees));
    }

    [Theory]
    [InlineData("schema Piping\nModel M { units: mm }")]
    [InlineData("Model M { units: mm PipingSystem Old { PipePolicy P { outerDiameter: 25mm; } } }")]
    public void TheOldSystemSaysWhatReplacesIt(string source)
    {
        var selected = FirmamentFrontendSchemas.Select(source);
        Assert.Equal(["firmament-piping-system-retired"], selected.Diagnostics);
        Assert.Contains("PipeRun<spec: NPS_1_Sch40>", Assert.Single(selected.LocatedDiagnostics).Message);
    }
}
