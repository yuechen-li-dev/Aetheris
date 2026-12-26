using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Xunit.Abstractions;

namespace Aetheris.FEA.Tests;

/// <summary>Slits narrower than a cell. One polynomial per cell would solve them as if they were welded shut.</summary>
public sealed class NarrowGapTests(ITestOutputHelper output)
{
    // A bar held at its left end, slit along its middle from the other end; the upper prong's end is pulled up.
    private static string Fork(double gap, string lattice, double turn = 0, string load = "EndHigh")
    {
        double h = 10 - gap / 2, c = Math.Cos(turn * Math.PI / 180), s = Math.Sin(turn * Math.PI / 180);
        (double X, double Y)[] corners = [(60, 0), (60, h), (10, h), (10, 20 - h), (60, 20 - h), (60, 20), (0, 20)];
        string[] names = ["Low", "EndLow", "SlitLow", "Root", "SlitHigh", "EndHigh", "High"];
        return Part("start: Point2(0mm, 0mm); heading: " + F(turn) + "deg", "", corners.Select((p, i) => (names[i], p.X * c - p.Y * s, p.X * s + p.Y * c)), "Back", "Back", load, (-100 * s, 100 * c), lattice);
    }

    // A block with a bore and a slit from it through the right side; held on the left, the upper jaw pulled up.
    private static string Clamp(double gap, string lattice)
    {
        double g = gap / 2, turn = Math.Asin(g / 10) * 180 / Math.PI;
        (string, double, double)[] lines = [("SlitHigh", 50, 20 + g), ("EndHigh", 50, 40), ("Top", 0, 40), ("Back", 0, 0), ("Bottom", 50, 0), ("EndLow", 50, 20 - g)];
        return Part($"start: Point2({F(20 + Math.Sqrt(100 - g * g))}mm, {F(20 - g)}mm); heading: {F(-90 - turn)}deg", $"Arc Bore {{ Radius: 10mm; Turn: {F(2 * turn - 360)}deg }}", lines, "SlitLow", "Back", "EndHigh", (0, 100), lattice);
    }

    private static string F(double v) => v.ToString("F9", System.Globalization.CultureInfo.InvariantCulture);
    private static string Part(string start, string first, IEnumerable<(string Name, double X, double Y)> lines, string last, string held, string pulled, (double X, double Y) force, string lattice)
    {
        var at = lines.ToArray();
        return $$"""
            Model Slit {
                units: mm
                {{string.Join("\n", at.Select((p, i) => $"Point2 Q{i} {{ position: [{F(p.X)}mm, {F(p.Y)}mm] }}"))}}
                Path Outline { {{start}}
                    {{first}}
                    {{string.Join("\n", at.Select((p, i) => $"Line {p.Name} {{ to: Q{i} }}"))}}
                    Close {{last}} }
                Profile Section from Outline
                Extrude Body { profile: Section; from: 0mm; to: 10mm }
                Region Held { faces: [Body.Side("profile:Section.Outer.{{held}}")] }
                Region Pulled { faces: [Body.Side("profile:Section.Outer.{{pulled}}")] }
                Analysis LinearElastic Bend {
                    Body: Body
                    Material M { YoungsModulus: 200GPa; PoissonRatio: 0.3 }
                    Fixed Wall { Region: Held }
                    Force Load { Region: Pulled; Vector: [{{F(force.X)}}N, {{F(force.Y)}}N, 0N] }
                    Results: [Displacement, Stress, ReactionForce]
                    Lattice: [{{lattice}}]
                }
            }
            """;
    }

    private LinearElasticAnalysisResult Solve(string source, SolidCellOrder order = SolidCellOrder.Quadratic)
    {
        var compiled = FirmamentAnalysisCompiler.Compile(source);
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var result = LinearElasticSolver.Solve(compiled.Analysis!, new MechanicsSolveOptions(CellOrder: order));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        output.WriteLine($"{result.System.DegreesOfFreedom} unknowns, {result.LargestDisplacement!.DisplacementMeters.Length * 1e3:F6} mm");
        return result;
    }
    private double Give(string source) => Solve(source).LargestDisplacement!.DisplacementMeters.Length * 1e3;

    [Fact]
    public void ASlitNarrowerThanACellStaysOpen()
    {
        // 21 cells across put a whole row of them inside a 1 mm slit. In 8 or 6 it lies along a cell side or in one cell.
        var resolved = Give(Fork(1, "12, 21, 2"));
        Assert.InRange(resolved, .036, .041);
        Assert.InRange(Give(Fork(1, "12, 8, 2")), .95 * resolved, 1.02 * resolved);
        Assert.InRange(Give(Fork(1, "12, 7, 2")), .93 * resolved, 1.02 * resolved);
    }

    [Theory]
    [InlineData("12, 6, 2")]
    [InlineData("12, 7, 2")]
    public void AHairlineSlitStaysOpen(string lattice) =>
        // The prong alone gives 0.026 mm by beam theory with a rigid root, and a third more with the root's own give.
        Assert.InRange(Give(Fork(.02, lattice)), .030, .036);

    [Fact]
    public void ASlitAcrossTheLatticeStaysOpen() => Assert.InRange(Give(Fork(1, "14, 11, 2", 30)), .029, .041);

    [Fact]
    public void ALoadGoesToItsOwnSideOfTheSlit()
    {
        var result = Solve(Fork(1, "12, 7, 2"));
        Assert.Equal(-100, result.Reactions.Single().ForceNewton.Y, 1e-3);
        var at = result.LargestDisplacement!.Position;
        Assert.InRange(at.Y * 1e3, 10.4, 20.1);
    }

    [Fact]
    public void ASplitHubOpens()
    {
        // A 2 mm slit on 21 cells has a row of cells inside it.
        var resolved = Give(Clamp(2, "16, 21, 2"));
        Assert.InRange(Give(Clamp(2, "10, 8, 2")), .96 * resolved, 1.01 * resolved);
        Assert.InRange(Give(Clamp(.1, "10, 8, 2")), .96 * resolved, 1.01 * resolved);
    }

    [Fact]
    public void LinearCellsSayThatTheyCloseTheSlit() =>
        Assert.Contains(Solve(Fork(1, "12, 7, 2"), SolidCellOrder.Linear).Diagnostics, d => d.Code == "fea-gap-closed" && d.Severity == AnalysisDiagnosticSeverity.Warning);
}
