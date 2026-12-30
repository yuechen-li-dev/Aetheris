using System.Globalization;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Scene;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>Solids that share space are reported for any surfaces, and solids that only touch or nearly touch never are.</summary>
[Trait("Suite", "Assembly")]
public sealed class AssemblySolidOverlapTests
{
    private const string Parts = """
        Template<R: Length, H: Length> Struct Rod {
            Circle2 Outline { center: [0mm,0mm]; radius: R }
            Profile P { Loop Outer { Outline |> TraceLoop } }
            Extrude Body { profile: P; from: 0mm; to: H }
            expose { Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
        }
        Template<R: Length> Struct Ball {
            Sphere Body { radius: R }
            expose { Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
        }
        Template<D: Length> Struct Block {
            Box Body { size: [40mm, 40mm, 20mm] }
            Modify Body { Hole<Shaft> Bore { on: +Z; center: Point2(0mm,0mm); diameter: D; end: ThroughAll } }
            expose { Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
        }

        """;

    private static string Source(string a, string b, string at) => Parts + $$"""
        Assembly Two {
            <Assembly Two>
                <Part A = {{a}}> Placement { from: Foot.Frame; to: World; } </Part>
                <Part B = {{b}}> Placement { from: Foot.Frame; to: World; {{at}} } </Part>
            </Assembly>
            anchor: Two;
        }
        """;

    private static AssemblyDiagnostic[] Overlaps(AssemblyM1CompilationResult built)
    {
        var found = built.Diagnostics.Where(d => d.Code == "assembly-solid-overlap").ToArray();
        Assert.True(built.Diagnostics.Count == found.Length, string.Join("\n", built.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        return found;
    }

    [Theory]
    [InlineData("Rod<R:20mm, H:30mm>", "Rod<R:20mm, H:30mm>", "translateLocal: [5mm, 0mm, 0mm];")] // the two sleeves that used to export
    [InlineData("Rod<R:20mm, H:30mm>", "Rod<R:20mm, H:30mm>", "")] // one inside the other exactly
    [InlineData("Rod<R:20mm, H:30mm>", "Rod<R:5mm, H:10mm>", "translateLocal: [0mm, 0mm, 10mm];")] // buried, touching no surface
    [InlineData("Block<D:10mm>", "Rod<R:5.005mm, H:30mm>", "")] // an undeclared press fit, below what a mesh can see
    [InlineData("Block<D:10mm>", "Rod<R:5mm, H:30mm>", "translateLocal: [0.5mm, 0mm, 0mm];")] // off the bore's axis
    [InlineData("Ball<R:10mm>", "Rod<R:4mm, H:30mm>", "translateLocal: [0mm, 0mm, 9mm];")]
    [InlineData("Rod<R:4mm, H:60mm>", "Rod<R:4mm, H:60mm>", "translateLocal: [0mm, 30mm, 30mm]; rotateLocal: { axis: X; angle: 90deg; }")] // crossed
    public void SharedSpaceIsReported(string a, string b, string at)
    {
        var found = Assert.Single(Overlaps(new AssemblyM1Pipeline().Compile(Source(a, b, at))));
        Assert.Equal(AssemblyDiagnosticSeverity.Error, found.Severity);
        Assert.StartsWith("'Two.A' and 'Two.B' overlap: at [", found.Message, StringComparison.Ordinal);
    }

    /// <summary>A Scene shows an Assembly and does not build it, so there the same overlap is a warning.</summary>
    [Theory]
    [InlineData("Rod<R:20mm, H:30mm>", "assembly-solid-overlap")]
    [InlineData("Cube<S:20mm>", "assembly-solid-volume-interference")]
    public void UnderASceneItIsAWarning(string part, string code)
    {
        const string cube = "Template<S: Length> Struct Cube { Box Body { size: [S, S, S] } expose { Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } } }\n";
        var two = cube + Source(part, part, "translateLocal: [5mm, 0mm, 0mm];");
        Assert.Equal((code, AssemblyDiagnosticSeverity.Error), Assert.Single(new AssemblyM1Pipeline().Compile(two).Diagnostics.Select(d => (d.Code, d.Severity))));
        const string root = "work/shown.firmament";
        var shown = new FirmamentSceneSession().CompileProject(new FirmamentProjectSnapshot(root, new Dictionary<string, string>
        {
            [root] = "Scene Shown {\n  units: mm;\n  <Assembly two = AssemblyFile<\"two.firmament\">> Placement { from: Origin; to: World; } </Assembly>\n}\n",
            ["work/two.firmament"] = two,
        }));
        Assert.True(shown.Scene is not null, string.Join("\n", shown.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.Equal((code, AssemblyDiagnosticSeverity.Warning), Assert.Single(shown.Diagnostics.Select(d => (d.Code, d.Severity))));
    }

    [Theory]
    [InlineData("Rod<R:20mm, H:30mm>", "Rod<R:20mm, H:30mm>", "translateLocal: [40mm, 0mm, 0mm];")] // tangent
    [InlineData("Rod<R:20mm, H:30mm>", "Rod<R:20mm, H:30mm>", "translateLocal: [0mm, 0mm, 30mm];")] // end on end
    [InlineData("Block<D:10mm>", "Rod<R:5mm, H:30mm>", "")] // line to line
    [InlineData("Block<D:10mm>", "Rod<R:4.999mm, H:30mm>", "")] // a micrometre clear
    [InlineData("Block<D:10mm>", "Rod<R:4.99mm, H:30mm>", "translateLocal: [0.009mm, 0mm, 0mm];")]
    [InlineData("Ball<R:10mm>", "Rod<R:4mm, H:30mm>", "translateLocal: [0mm, 0mm, 10mm];")]
    public void PartsThatOnlyTouchAreNot(string a, string b, string at) => Assert.Empty(Overlaps(new AssemblyM1Pipeline().Compile(Source(a, b, at))));

    /// <summary>The witness is checked against the two cylinders themselves, not a mesh.</summary>
    [Fact]
    public void TheReportedPointIsInsideBoth()
    {
        var message = Assert.Single(Overlaps(new AssemblyM1Pipeline().Compile(Source("Rod<R:20mm, H:30mm>", "Rod<R:3mm, H:30mm>", "translateLocal: [22.7mm, 0mm, 5mm];")))).Message;
        var p = message.Split('[', ']')[1].Split(',').Select(t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray();
        Assert.True(Math.Sqrt(p[0] * p[0] + p[1] * p[1]) < 20 && Math.Sqrt((p[0] - 22.7) * (p[0] - 22.7) + p[1] * p[1]) < 3 && p[2] is > 5 and < 30, message);
    }

    /// <summary>The Fit lets the shank and the bore overlap, and nothing else.</summary>
    [Fact]
    public void AFitPermitsItsOwnRingOnly()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures/Canonical/AssemblyInterfaces/press-fit.firmament"));
        const string hole = "diameter: 10mm; end: ThroughAll";
        Assert.Contains(hole, source);
        var blind = source.Replace(hole, "diameter: 10mm; end: Blind(8mm)", StringComparison.Ordinal).Replace("Engagement >= 10mm", "Engagement >= 5mm", StringComparison.Ordinal);
        Assert.Empty(Overlaps(new AssemblyM1Pipeline().Compile(source)));
        // The pin now runs into the bottom of the hole.
        Assert.StartsWith("'Pinned.Bracket' and 'Pinned.Pin' overlap", Assert.Single(Overlaps(new AssemblyM1Pipeline().Compile(blind))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RepeatedBoresAndOneBadPlacementMatchEveryPairInIsolation()
    {
        // Stable ID order differs from spatial order. Include tangent blocks and
        // two identical collisions so a borrowed world witness would be visible.
        var rows = new List<string>();
        foreach (var (x, shift) in new[] { (120, 0), (-80, 1), (0, 0), (40, 1), (500, 0) })
        {
            Add("Block<D:10mm>", x);
            Add("Rod<R:4.9mm, H:30mm>", x + shift);
        }
        Add("Rod<R:4.9mm, H:30mm>", 500, "rotateLocal: { axis: Y; angle: 90deg; };");
        void Add(string type, int x, string rotate = "") => rows.Add(
            $"<Part P{rows.Count:D2} = {type}> Placement {{ from: Foot.Frame; to: World; translateLocal: [{x}mm,0mm,0mm]; {rotate} }} </Part>");

        var built = new AssemblyM1Pipeline().Compile(Parts +
            "Assembly Two {\n<Assembly Two>\n" + string.Join("\n", rows) + "\n</Assembly>\nanchor: Two;\n}");
        Assert.NotEmpty(Overlaps(built));
        // Check raw witnesses before the diagnostic groups repeated findings by definition.
        var ir = built.Ir!;
        var geometry = built.Geometry!;
        var instances = ir.Instances.Where(p => geometry.InstanceBodies.ContainsKey(p.StableId))
            .OrderBy(p => p.StableId, StringComparer.Ordinal).ToArray();
        Assert.Equal(rows.Count, instances.Length);
        IReadOnlyList<AssemblyOverlap> Run(AssemblyIr input)
        {
            var hits = new AssemblySolidOverlap(input, geometry, new AssemblyContactGeometry(input, geometry)).Find(out var missing);
            Assert.Empty(missing);
            return hits;
        }
        var expected = new List<AssemblyOverlap>();
        for (var i = 0; i < instances.Length; i++)
            for (var j = i + 1; j < instances.Length; j++)
                expected.AddRange(Run(ir with { Instances = [instances[i], instances[j]] }));
        Assert.Contains(expected, m => m.A.Path.ToString() == "Two.P02" && m.B.Path.ToString() == "Two.P03");
        Assert.Contains(expected, m => m.A.Path.ToString() == "Two.P06" && m.B.Path.ToString() == "Two.P07");
        Assert.Contains(expected, m => m.A.Path.ToString() == "Two.P08" && m.B.Path.ToString() == "Two.P10");
        Assert.Equal(expected, Run(ir));
    }

    [Fact]
    public void RelativeSessionChecksFollowWorldMovesAndInvalidateOnGeometryOrOffsetChanges()
    {
        using var session = new FirmamentCompilationSession();
        foreach (var (x, shift, r, expected) in new[] {
            (0, 0, "4.99", 0), (80, 0, "4.99", 0), (80, 1, "4.99", 1),
            (160, 1, "4.99", 1), (160, 1, "3", 0), (160, 1, "4.99", 1) })
        {
            var source = Source("Block<D:10mm>", $"Rod<R:{r}mm, H:30mm>", $"translateLocal: [{x + shift}mm,0mm,0mm];")
                .Replace("to: World; }", $"to: World; translateLocal: [{x}mm,0mm,0mm]; }}", StringComparison.Ordinal);
            var warm = session.Compile(source);
            Assert.Equal(expected, warm.Diagnostics.Count(d => d.Code == "assembly-solid-overlap"));
            Assert.Equal(Overlaps(new AssemblyM1Pipeline().Compile(source)).Select(d => d.Message), warm.Diagnostics.Select(d => d.Message));
        }
    }

    [Fact]
    public void AnEditingSessionFindsWhatAFreshBuildFinds()
    {
        using var session = new FirmamentCompilationSession();
        string At(string x) => Source("Rod<R:20mm, H:30mm>", "Rod<R:20mm, H:30mm>", $"translateLocal: [{x}, 0mm, 0mm];");
        foreach (var (x, count) in new[] { ("50mm", 0), ("5mm", 1), ("5mm", 1), ("50mm", 0) })
        {
            var warm = session.Compile(At(x));
            Assert.Equal(count, warm.Diagnostics.Count(d => d.Code == "assembly-solid-overlap"));
            Assert.Equal(new AssemblyM1Pipeline().Compile(At(x)).Diagnostics.Select(d => d.Message), warm.Diagnostics.Select(d => d.Message));
        }
    }
}
