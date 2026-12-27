using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Parts that stand on a path, at a Station or at one of its ends.</summary>
[Trait("Suite", "Assembly")]
public sealed class PathFittingTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("fitting-").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    private const string Up = "Corner Up { at: A.Port.At(0mm, 0mm, 150mm) }", Isolate = "Station Isolate { after: 200mm }", Check = "Station Check { before: 120mm }";
    private const string Hub = "<Part Hub = Valve<outer: 70mm, long: 12mm>> Placement { along: lines.Main.from } </Part>";
    private const string Valves = """
        <Part V1 = Valve<outer: 60mm, long: 80mm>> Placement { along: lines.Main.Isolate; up: [1, 0, 0] } </Part>
        <Part V2 = Valve<outer: 50mm, long: 60mm>> Placement { along: lines.Main.Check; reverse: true } </Part>
        """;
    private const string Run = "<Assembly Main = PipeRun<spec: NPS_1_Sch40>> Placement { along: lines.Main } </Assembly>";
    private static readonly string Main = $"Path3 Main {{\n from: A.Port\n {Up}\n {Isolate}\n Corner Across {{ at: Point3(A.Port.X + 150mm, 0mm, 600mm) }}\n {Check}\n to: Point3(900mm, 0mm, 600mm)\n }}";

    // Out of a machine, up, and across: legs of 150, 480 and 650 mm.
    private static string Line(string? path = null, string? parts = null, string more = "") => $$"""
        Use Standard.Piping;
        Use Standard.Sections;
        Template<outer: Length, long: Length>
        Struct Valve {
            Circle2 Outline { center: [0mm, 0mm]; diameter: outer }
            Circle2 Bore { center: [0mm, 0mm]; diameter: 26mm }
            Profile Section { Loop Outer { Outline |> TraceLoop } Loop Inner { Bore |> TraceLoop } }
            Extrude Body { profile: Section; from: 0mm; to: long }
            Region Low { faces: [Body.face(-Z)] }
            Region High { faces: [Body.face(+Z)] }
            expose {
                Semantic In { DatumFrame Frame = [0mm, 0mm, 0mm] x [1, 0, 0] y [0, -1, 0] z [0, 0, -1]; Region Low; }
                Semantic Out { DatumFrame Frame = [0mm, 0mm, long] x [1, 0, 0] y [0, 1, 0] z [0, 0, 1]; Region High; }
                Semantic Side { DatumFrame Frame = [0mm, outer / 2, long / 2] x [1, 0, 0] y [0, 0, -1] z [0, 1, 0]; }
            }
        }
        Template<A: Length> Struct Cube { Box Body { size: [A, A, A] } }
        Assembly Line {
            Concept Struct lines { {{path ?? Main}} }
            Require Clear => Clearance(Main) >= 20mm;
            <Assembly Line>
                <Part A = EquipmentBlock<width: 200mm, depth: 200mm, height: 250mm, port: 120mm>> Placement { from: Origin; to: World } </Part>
                {{parts ?? Run + Valves + Hub}}
            </Assembly>
            {{more}}
        }
        """;

    private static AssemblyM1CompilationResult Built(string source)
    { var result = new AssemblyM1Pipeline().Compile(source, "line.firmament"); Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message))); return result; }
    private static double[] Pipes(AssemblyM1CompilationResult built) => built.Ir!.Instances.Where(i => i.Member is not null).OrderBy(i => i.Path.ToString(), StringComparer.Ordinal).Select(i => Math.Round(i.Member!.StockLengthMm, 3)).ToArray();

    [Fact]
    public void FittingsAreCutIntoTheRunAndWeldedToIt()
    {
        var built = Built(Line(more: "Interface<Contact> Seat { a: Hub.In.Low; b: A.PortSide; kind: Seated }")); var ir = built.Ir!;
        // 150 less the hub and the elbow; 200 less the elbow and half a valve; and so on. An elbow takes 38 of each leg.
        Assert.Equal([150 - 12 - 38, 200 - 38 - 40, 480 - 200 - 40 - 38, 650 - 38 - 120 - 30, 120 - 30], Pipes(built));
        var list = AssemblyCutList.Of(ir)!;
        Assert.Equal(9, list.Welds.Count);
        Assert.Equal(["lines.Main.Check", "lines.Main.Isolate", "lines.Main.from"], list.Inline.SelectMany(i => i.Stations).Order(StringComparer.Ordinal));
        // A valve is centred on its station, with the Y of its Out the way that up looks. A reversed one has its Out upstream.
        var isolate = ir.Instances.Single(i => i.Path.ToString() == "Line.V1").ResolvedTransform!.Matrix; var check = ir.Instances.Single(i => i.Path.ToString() == "Line.V2").ResolvedTransform!.Matrix;
        Assert.Equal([250, 0, 120 + 200 - 40], isolate.Skip(12).Take(3).Select(v => Math.Round(v, 6)));
        Assert.Equal([1, 0, 0], isolate.Skip(4).Take(3).Select(v => Math.Round(v, 6)));
        Assert.Equal([-1, 0, 0], check.Skip(8).Take(3).Select(v => Math.Round(v + 0.0, 6)));
        Assert.Equal(900 - 120 + 30, check[12], 6);
    }

    [Fact]
    public void AnEndFittingShortensABentTubeToo()
    {
        const string bare = "<Part Main = BentTube<diameter: 33.4mm, wall: 3.38mm, bend: 38mm>> Placement { along: lines.Main } </Part>";
        double Length(string parts) => Built(Line(parts: parts)).Ir!.Instances.Single(i => i.Bent is not null).Bent!.LengthMm;
        Assert.Equal(12, Length(bare) - Length(bare + Hub), 6);
    }

    [Fact]
    public void APathMayStartFromAFittingOnAnotherPath()
    {
        // Written ahead of the path that it needs. It starts beside the main, so they part round the valve.
        var branch = "Path3 Vent { from: V1.Side\n to: V1.Side.At(0mm, 0mm, 300mm) }\n" + Main;
        var built = Built(Line(branch, "<Assembly Vent = PipeRun<spec: NPS_1_2_Sch40>> Placement { along: lines.Vent } </Assembly>" + Run + Valves));
        Assert.Contains(300, Pipes(built));
        Assert.DoesNotContain(built.Diagnostics, d => d.Code.StartsWith("assembly-clearance", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("fitting-long", "after: 200mm", "after: 60mm", "needs 18 mm more straight pipe")]
    [InlineData("fitting-in-bend", "after: 200mm", "after: 10mm", null)]
    [InlineData("station", "after: 200mm", "after: 900mm", null)]
    [InlineData("member-path-invalid", "after: 200mm", "after: 200mm; before: 10mm", "takes after")]
    [InlineData("station-taken", "lines.Main.Check;", "lines.Main.Isolate;", "same place")]
    [InlineData("up-parallel", "up: [1, 0, 0]", "up: [0, 0, 1]", null)]
    [InlineData("fitting-ports", "Semantic Out {", "Semantic Far {", "needs an In and an Out")]
    [InlineData("circle", "from: A.Port", "from: V1.Side", null)]
    [InlineData("member-station-unknown", "lines.Main.Check;", "lines.Main.Nowhere;", null)]
    public void WhatDoesNotFitIsRefused(string code, string from, string to, string? says)
    {
        var source = Line(); Assert.Contains(from, source, StringComparison.Ordinal);
        var result = new AssemblyM1Pipeline().Compile(source.Replace(from, to, StringComparison.Ordinal), "line.firmament"); Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code.EndsWith("-" + code, StringComparison.Ordinal) && (says is null || d.Message.Contains(says, StringComparison.Ordinal)));
    }

    [Fact]
    public void AValveInTheMiddleOfABentTubeIsRefused()
    {
        var result = new AssemblyM1Pipeline().Compile(Line(parts: "<Part Main = BentTube<diameter: 33.4mm, wall: 3.38mm, bend: 38mm>> Placement { along: lines.Main } </Part>" + Valves), "line.firmament");
        Assert.Contains(result.Diagnostics, d => d.Code == "assembly-path-fitting-in-tube");
    }

    [Fact]
    public void ARouteKeepsWhatStandsAtItsEnds()
    {
        const string port = "to: B.Port"; var file = Path.Combine(folder, "line.firmament");
        string Way(string steps) => Line($"Path3 Main {{\n    from: A.Port\n    {steps}\n    {port}\n}}", Run + Valves.Replace("up: [1, 0, 0]", "up: [0, 0, 1]") + Hub + "<Part B = EquipmentBlock<width: 200mm, depth: 200mm, height: 250mm, port: 120mm>> Placement { from: Origin; to: World; translateLocal: [900mm, 700mm, 0mm]; rotateLocal: { axis: Z; angle: 180deg } } </Part>");
        File.WriteAllText(file, Way(Isolate + "\n    " + Check)); var found = AssemblyRoute.Find(file, "lines.Main"); Assert.True(found.Source is not null, found.Error);
        // The first corner leaves room for the valve and the bend, and the new corners stand between the two Stations.
        var order = new[] { Isolate, found.Lines[0], found.Lines[^1], Check, port }.Select(s => found.Source!.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.DoesNotContain(-1, order); Assert.Equal(order.Order(), order);
        File.WriteAllText(file, found.Source!); var stands = Built(found.Source!);
        Assert.Contains(stands.Ir!.Instances, i => i.Station == "lines.Main.Isolate");

        // One in the middle would lose the leg it is measured on.
        File.WriteAllText(file, Way($"Corner One {{ at: A.Port.At(0mm, 0mm, 300mm) }}\n    {Isolate}\n    Corner Two {{ at: B.Port.At(0mm, 0mm, 300mm) }}\n    {Check}"));
        Assert.Contains("'Isolate'", AssemblyRoute.Find(file, "lines.Main").Error);
    }

    [Theory]
    [InlineData("26mm", null)]
    [InlineData("24mm", null)]
    [InlineData("12mm", "bore-step")]
    [InlineData("0mm", "bore-closed")]
    public void WhatAPipeIsWeldedToHasToBeOpenAndAsWide(string bore, string? code)
    {
        var source = Line().Replace("Circle2 Bore { center: [0mm, 0mm]; diameter: 26mm }", $"Circle2 Bore {{ center: [0mm, 0mm]; diameter: {bore} }}", StringComparison.Ordinal);
        if (bore == "0mm") source = Line().Replace(" Loop Inner { Bore |> TraceLoop }", "", StringComparison.Ordinal);
        var faults = new AssemblyM1Pipeline().Compile(source, "line.firmament").Diagnostics.Where(d => d.Code.StartsWith("assembly-contact-bore", StringComparison.Ordinal)).ToArray();
        // Two valves of two ends each and a hub of one.
        if (code is null) Assert.Empty(faults);
        else { Assert.Equal(5, faults.Length); Assert.All(faults, d => Assert.EndsWith(code, d.Code, StringComparison.Ordinal)); Assert.Contains("26.64 mm", faults[0].Message, StringComparison.Ordinal); }
    }

    [Theory]
    [InlineData("Dimension Bore = 26mm;", "Joint.Bore == Machine.Bore", null, null)]
    [InlineData("Dimension Bore = outer - 44mm; Int Bolts = 2 + 2;", "Joint.Bore == Machine.Bore", null, null)]
    [InlineData("Dimension Bore = 25mm;", "Joint.Bore == Machine.Bore", "by-failed", "25 mm == 26 mm")]
    [InlineData("Dimension Bore = 25mm;", "Joint.Bore + 1mm >= Machine.Bore", null, null)]
    [InlineData("Dimension Bore = 26mm;", "Joint.Bore == Machine.Bolts", "by-failed", "not of one kind")]
    [InlineData("", "Joint.Bore == Machine.Bore", "by-failed", "publishes no number 'Bore'")]
    [InlineData("Dimension Bore = 26mm;", "2mm > 1mm", "by-invalid", "compares nothing")]
    [InlineData("Int Bolts = 3.5;", "Joint.Bolts == Machine.Bolts", "assembly-port-number-invalid", "whole number")]
    [InlineData("Dimension Bore = 26mm;", "Joint.Bore == Stranger.Bore", "assembly-interface-role-unresolved", "Stranger")]
    public void AContactKeepsToWhatItsPortsPublish(string numbers, string rule, string? code, string? says)
    {
        const string low = "z [0, 0, -1]; Region Low; }";
        var source = $"Interface<Fixed> Bolted {{ Role Joint requires DimensionalCapable;\n Role Machine requires DimensionalCapable;\n Require Agrees => {rule}; }}\n" + Line(parts: Run + Hub + "<Part Block = Pad<deep: 30mm>> Placement { from: Origin; to: World; translateLocal: [0mm, 800mm, 0mm] } </Part><Part Top = Valve<outer: 70mm, long: 20mm>> Placement { from: Origin; to: World; translateLocal: [0mm, 800mm, 30mm] } </Part>",
            more: "Interface<Contact> Seat { a: Top.In.Low; b: Block.Face.Up; kind: Seated; by: Bolted }")
            .Replace(low, low[..^1] + numbers + " }", StringComparison.Ordinal)
            .Replace("Template<A: Length> Struct Cube { Box Body { size: [A, A, A] } }", "Template<deep: Length> Struct Pad { Box Body { size: [100mm, 100mm, deep] } Region Up { faces: [Body.face(+Z)] } expose { Semantic Face { DatumFrame Frame = [0mm, 0mm, 30mm] x [1, 0, 0] y [0, 1, 0] z [0, 0, 1]; Region Up; Dimension Bore = 26mm; Int Bolts = 4; } } }", StringComparison.Ordinal);
        var result = new AssemblyM1Pipeline().Compile(source, "line.firmament"); var all = string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message));
        if (code is null) Assert.True(result.IsSuccess, all);
        else Assert.True(result.Diagnostics.Any(d => d.Code.EndsWith(code, StringComparison.Ordinal) && d.Message.Contains(says!, StringComparison.Ordinal)), all);
    }

    [Fact, Trait("Category", "Slow")]
    public void TheFeedSectionBuildsWithItsBranchAndItsJoints()
    {
        var built = Built(File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Piping/feed-section.firmament"))); var list = AssemblyCutList.Of(built.Ir!)!;
        Assert.Equal((12, 4, 23), (list.Pieces.Sum(p => p.Quantity), list.Fittings.Sum(f => f.Quantity), list.Welds.Count));
        // Assemblies on a path are listed under the name they are written with.
        Assert.Equal(4, list.Inline.Single(i => i.Definition.StartsWith("FlangedEnd<", StringComparison.Ordinal)).Quantity);
        Assert.Contains(list.Inline, i => i.Definition.StartsWith("FlangedJoint<", StringComparison.Ordinal));
        // Every bolt is screwed in and seated. What is left are the shanks in their clearance holes.
        Assert.Equal(16, built.Ir!.Contacts.Count(c => c.Kind == AssemblyContactKind.Threaded && c.Name.Contains("Screws[", StringComparison.Ordinal)));
        Assert.Equal(20, built.Ir.Contacts.Count(c => c.Kind == AssemblyContactKind.Threaded));
        Assert.All(AssemblyContactFinder.Find(built, AssemblyContactFinder.DefaultClearanceMm).Undeclared, c => Assert.Equal(.5, c.GapMm, 6));
    }
}
