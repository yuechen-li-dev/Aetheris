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
