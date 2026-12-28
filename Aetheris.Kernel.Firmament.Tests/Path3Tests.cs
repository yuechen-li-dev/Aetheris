using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Assembly")]
public sealed class Path3Tests
{
    private static string Fixture(string name) => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Paths/" + name)).ReplaceLineEndings("\n");
    private static readonly string Tube = Fixture("bent-tube.firmament"), Lines = Fixture("coolant-lines.firmasm");

    private static AssemblyM1CompilationResult Compile(string source) => new AssemblyM1Pipeline().Compile(source, "lines.firmasm");
    private static string Messages(AssemblyM1CompilationResult result) => string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message));

    private static double Length(IReadOnlyList<WireFormOperationAir> operations) => operations.Sum(o => o.LengthMm);
    private static void Joined(IReadOnlyList<WireFormOperationAir> operations)
    {
        foreach (var (a, b) in operations.Zip(operations.Skip(1)))
        {
            Assert.Equal(0, (a.Output.Position - b.Input.Position).Length, 9);
            Assert.Equal(1, a.Output.Tangent.ToVector().Dot(b.Input.Tangent.ToVector()), 12);
        }
    }

    [Fact]
    public void CornersAreRoundedInsideTheirLegs()
    {
        // A right angle and a 60 degree turn out of its plane.
        var path = new Path3Geometry(Point3D.Origin, [new("A", new(100, 0, 0), null, null), new("B", new(100, 100, 0), null, 30)], new(100, 150, 50 * Math.Sqrt(3)));
        var operations = path.Round(20, out var why)!;
        Assert.Null(why); Joined(operations);
        Assert.Equal(new(100, 150, 50 * Math.Sqrt(3)), operations[^1].Output.Position);
        var setback = 30 * Math.Tan(Math.PI / 6);
        Assert.Equal(80 + 20 * Math.PI / 2 + (100 - 20 - setback) + 30 * Math.PI / 3 + (100 - setback), Length(operations), 9);
        var bends = Path3Geometry.Bends(operations, out var last);
        Assert.Equal((80, 0, 90, 20), (bends[0].StraightMm, bends[0].RotateDegrees, bends[0].AngleDegrees, bends[0].RadiusMm));
        Assert.Equal((60, 30), (bends[1].AngleDegrees, bends[1].RadiusMm)); Assert.Equal(90, Math.Abs(bends[1].RotateDegrees), 6);
        Assert.Equal(100 - setback, last, 6);
    }

    /// <summary>The bend table is what a bender works from, so it alone has to give the path back.</summary>
    [Fact]
    public void TheBendTableRebuildsThePath()
    {
        var path = new Path3Geometry(new(5, -3, 2), [new("A", new(100, 0, 0), null, null), new("B", new(120, 90, 40), null, 12), new("Kept", new(200, 100, 100), new(200, 180, 100), null), new("C", new(150, 260, 0), null, null)], new(20, 260, 30));
        var operations = path.Round(15, out var why); Assert.True(operations is not null, why); Joined(operations!);
        var bends = Path3Geometry.Bends(operations!, out var last);
        var first = (WireBendAir)operations!.First(o => o is WireBendAir);
        Vector3D travel = operations![0].Input.Tangent.ToVector(), plane = first.PlaneNormal.ToVector(); var at = operations![0].Input.Position;
        foreach (var bend in bends)
        {
            at += travel * bend.StraightMm; plane = Turn(plane, travel, bend.RotateDegrees);
            var center = at - travel.Cross(plane) * bend.RadiusMm; var arm = Turn(at - center, plane, bend.AngleDegrees);
            (at, travel) = (center + arm, Turn(travel, plane, bend.AngleDegrees));
        }
        Assert.InRange((at + travel * last - path.To).Length, 0, 1e-4);

        static Vector3D Turn(Vector3D v, Vector3D axis, double degrees) => WireFormAuthoring.Rotate(v, axis, degrees * Math.PI / 180);
    }

    [Theory]
    [InlineData(0, 40, 20, 80)]   // square on, from the side
    [InlineData(-30, 25, 20, 80)] // slanting in from behind
    [InlineData(100, 60, 80, 20)] // the other way along the line
    public void AFollowKeepsExactlyToItsStretch(double x, double y, double from, double to)
    {
        var path = new Path3Geometry(new(x, y, 0), [new("Tray", new(from, 0, 0), new(to, 0, 0), null)], new(to + (to - from), 50, 30));
        var operations = path.Round(10, out var why); Assert.True(operations is not null, why); Joined(operations!);
        var kept = Assert.Single(operations!, o => o.Name == "Tray");
        Assert.Equal(0, (kept.Input.Position - new Point3D(from, 0, 0)).Length, 9); Assert.Equal(0, (kept.Output.Position - new Point3D(to, 0, 0)).Length, 9);
        Assert.All(operations!.OfType<WireBendAir>(), b => Assert.Equal(10, b.RadiusMm));
    }

    [Fact]
    public void ACornerOnAStraightLineIsNoBend()
    {
        var operations = new Path3Geometry(Point3D.Origin, [new("A", new(0, 0, 40), null, null)], new(0, 0, 100)).Round(10, out _);
        Assert.Equal(100, Assert.IsType<WireStraightAir>(Assert.Single(operations!)).LengthMm, 9);
    }

    [Fact]
    public void ATubeIsTheWireLessItsBore()
    {
        static double Volume(string source)
        {
            var built = FirmamentBuildAndExport.CompileSource(source); Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
            return BrepMassProperties.EvaluatePreferredVolume(built.Value.RuntimeBody!).AbsoluteVolume;
        }
        var tube = Volume(Tube); var wire = Volume(Tube.ReplaceRequired("Sweep<Hollow>", "Sweep").ReplaceRequired(" wallThickness: 1.5mm;", ""));
        Assert.Equal((36 - 4.5 * 4.5) / 36, tube / wire, 4);
    }

    [Theory]
    [InlineData("bend: 25mm", "bend: 100mm", "cannot turn onto 'Clipped' before it starts")]
    [InlineData("radius: 20mm", "radius: 200mm", "the bends there take")]
    [InlineData("to: 250mm", "to: 350mm", "which is 300 mm long")]
    [InlineData("along: Tray", "along: Trya", "'Trya' is not one")]
    [InlineData("; bend: 25mm", "", "'Out' needs a radius")]
    [InlineData("bend: 25mm", "bend: 5mm", "more than half its diameter")]
    [InlineData("wallThickness: 1.5mm", "wallThickness: 6mm", "less than half its diameter")]
    [InlineData("at: Point3(60mm, 0mm, 0mm)", "at: Pump.Out.At(0mm, 0mm, 60mm)", "only in an Assembly")]
    [InlineData("Corner Down", "Corner Up", "'Up' is taken")]
    [InlineData("to: Point3(500mm, 100mm, 0mm)", "", "it needs from and to")]
    public void WhatCannotBeBentSaysWhy(string from, string to, string message)
    {
        var result = FirmamentBuildAndExport.CompileSource(Tube.ReplaceRequired(from, to));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void TubesRunFromPortToPortAndEqualOnesAreOnePart()
    {
        // Other names for its corners do not make it another part.
        var result = Compile(Lines.ReplaceRequired("Corner Rise { at: Cooler.Supply", "Corner Lift { at: Cooler.Supply"));
        Assert.True(result.IsSuccess, Messages(result));
        AssemblyInstanceIr Part(string name) => result.Ir!.Instances.Single(i => i.Path.ToString() == "CoolantLines." + name);
        Assert.Equal(Part("Supply").DefinitionIdentity, Part("Return").DefinitionIdentity);
        Assert.Equal(3, result.Geometry!.DefinitionBodies.Count);
        // It starts at its own origin and heads along its own Z, which the port gives it.
        var supply = Transform3D.FromRowMajor(Part("Supply").ResolvedTransform!.Matrix);
        Assert.Equal(0, (supply.Apply(Point3D.Origin) - new Point3D(100, -60, 160)).Length, 9); Assert.Equal(1, supply.Apply(new Vector3D(0, 0, 1)).X, 12);
        var list = AssemblyCutList.Of(result.Ir!)!; Assert.Equal(new[] { 2, 1 }, list.Bent.Select(b => b.Quantity));
        Assert.Equal(new[] { 0d, 180, 0, 180 }, list.Bent[0].Bends.Select(b => b.RotateDegrees)); Assert.Equal(600 + 60 * Math.PI, list.Bent[0].CutLengthMm, 5);
    }

    [Fact]
    public void MovingAMachineRebuildsItsLinesOnly()
    {
        using var session = new FirmamentCompilationSession();
        var before = session.Compile(Lines); var after = session.Compile(Lines.ReplaceRequired("translateLocal: [800mm, 0mm, 0mm]", "translateLocal: [850mm, 0mm, 0mm]"));
        Assert.True(before.IsSuccess && after.IsSuccess, string.Join("\n", after.Diagnostics));
        Assert.Equal((1, 2), (after.Reuse!.ReusedDefinitions, after.Reuse.RebuiltDefinitions));
        Assert.Equal(before.Ir!.Instances.Single(i => i.Name() == "Supply").Bent!.LengthMm + 50, after.Ir!.Instances.Single(i => i.Name() == "Supply").Bent!.LengthMm, 5);
    }

    [Fact]
    public void AUnitNamesThePortsOfItsOwnParts()
    {
        var plant = Lines.ReplaceRequired("Assembly CoolantLines {", "Subassembly CoolantLines {") + """
            Assembly Plant { <Assembly Plant>
                <Assembly One = CoolantLines> Placement { from: Origin; to: World } </Assembly>
                <Assembly Two = CoolantLines> Placement { from: Origin; to: World; translateLocal: [0mm, 900mm, 0mm]; rotateLocal: { axis: Z; angle: 90deg } } </Assembly>
            </Assembly> }
            """;
        var result = Compile(plant); Assert.True(result.IsSuccess, Messages(result));
        Assert.Equal(3, result.Geometry!.DefinitionBodies.Count);
        var start = Transform3D.FromRowMajor(result.Ir!.Instances.Single(i => i.Path.ToString() == "Plant.Two.Supply").ResolvedTransform!.Matrix).Apply(Point3D.Origin);
        Assert.Equal(0, (start - new Point3D(60, 1000, 160)).Length, 9);
    }

    [Theory]
    [InlineData("Rise { at: Pump.Supply.At(0mm, 0mm, 90mm)", "Rise { at: Pump.Supply.At(10mm, 0mm, 90mm)", "assembly-path-port-direction", "leaves the port 'Pump.Supply' 6.34")]
    [InlineData("from: Pump.Supply\n", "from: Pump.Suply\n", "assembly-path-unresolved", "'Pump.Suply'")]
    [InlineData("            Corner Out { at: Pump.Power.At(0mm, 0mm, 40mm) }\n", "", "assembly-path-port-follow", "Put a Corner between them")]
    [InlineData("bend: 30mm>> Placement { along: lines.Supply", "bend: 70mm>> Placement { along: lines.Supply", "assembly-path-unbendable", "from 'Rise' to 'Cross' is 120 mm")]
    [InlineData("along: lines.Supply }", "along: lines.Supply; up: [0, 0, 1] }", "assembly-member-up-invalid", "has no up")]
    [InlineData("RoundWire<diameter: 6mm, bend: 20mm>", "SquareTube<width: 10mm, wall: 1mm>", "assembly-member-path-parameter", "BentTube or RoundWire")]
    [InlineData("Placement { along: lines.Power }", "Bind { A { At: Point3(0mm, 0mm, 0mm); On: Pump.Power; } }", "assembly-bind-removed", "along: lines.Power")]
    public void APathInAnAssemblySaysWhatIsWrong(string from, string to, string code, string message)
    {
        var result = Compile(Lines.ReplaceLineEndings("\n").ReplaceRequired(from, to));
        var found = Assert.Single(result.Diagnostics, d => d.Code == code);
        Assert.Contains(message, found.Message, StringComparison.Ordinal); Assert.NotNull(found.SourceSpan);
    }

    [Fact]
    public void TwoLinesThroughEachOtherAreRefused()
    {
        // The cable's tray raised into the tubes' plane, and moved to the supply line's side.
        var result = Compile(Lines.ReplaceRequired("Point3(200mm, 0mm, 90mm); to: Point3(600mm, 0mm, 90mm)", "Point3(200mm, -200mm, 280mm); to: Point3(600mm, 100mm, 280mm)"));
        Assert.Contains(result.Diagnostics, d => d.Code == "assembly-solid-overlap" && d.Message.Contains("Supply", StringComparison.Ordinal));
    }

    [Fact]
    public void AMovingAssemblyHasNoPathsBetweenPortsYet()
    {
        var result = Compile(Lines.ReplaceRequired("    </Assembly>\n", """
                    <Part Post = Machine<W: 20mm, D: 200mm, H: 60mm>> Placement { from: Origin; to: World; translateLocal: [0mm, 2000mm, 0mm] } </Part>
                    <Part Door = Machine<W: 20mm, D: 200mm, H: 60mm>> </Part>
                </Assembly>
                Interface<Revolute> Hinge { a: CoolantLines.Post.Supply; b: CoolantLines.Door.Return }

            """));
        Assert.Contains(result.Diagnostics, d => d.Code == "assembly-path-moves");
    }

    [Fact]
    public void ALineIsAPathWithoutCorners()
    {
        var result = Compile(Lines.ReplaceRequired("along: lines.Power }", "along: lines.Tray }"));
        Assert.True(result.IsSuccess, Messages(result));
        Assert.Equal((400, 0), (result.Ir!.Instances.Single(i => i.Name() == "Power").Bent!.LengthMm, result.Ir.Instances.Single(i => i.Name() == "Power").Bent!.Bends.Count));
    }

    [Fact]
    public void WireRouteIsAnsweredWithItsReplacement()
    {
        var result = FirmamentBuildAndExport.CompileSource("Model M { units: mm WireRoute Lead { diameter: 1mm; minimumBendRadius: 4mm; Path { Start { at: Point3(0mm,0mm,0mm); } End { at: Point3(0mm,30mm,0mm); } } } }");
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Path3 Lead", StringComparison.Ordinal));
    }
}

file static class Named { internal static string Name(this AssemblyInstanceIr i) => i.Path.Segments[^1]; }
