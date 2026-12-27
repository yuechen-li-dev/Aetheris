using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;
using Xunit.Abstractions;

namespace Aetheris.FEA.Tests;

/// <summary>Parts that were loaded and measured in a laboratory, and the supports they stood on.</summary>
public sealed class MeasuredPartTests(ITestOutputHelper output)
{
    private const double Inch = .0254;

    private static LinearElasticAnalysisIr Compile(string source)
    {
        var compiled = FirmamentAnalysisCompiler.Compile(source);
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));
        return compiled.Analysis!;
    }

    private static string Fixture(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Aetheris.slnx"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root.FullName, "fixtures", "Canonical", "FEA", "Measured", name + ".firmament"));
    }

    private static AdaptiveStudy Study(LinearElasticAnalysisIr analysis, IEnumerable<DisplacementProbe> probes) =>
        AdaptiveRefinement.Run(analysis with { Lattice = AdaptiveRefinement.StartingLattice(analysis.Body.ContinuumRegion) }, new(CellOrder: SolidCellOrder.Quadratic) { Probes = probes.ToArray() });

    /// <summary>
    /// Report 56-15, Table 10: the mean of tests 292 and 293, which differ by at most 0.00015 in, less the settlement of
    /// the supports. The gauges stand on the centre line and on a diagonal; the last is at a corner, which rises.
    /// </summary>
    [Fact, Trait("Category", "Slow")]
    public void APlateOnFourPointSupports_DeflectsAsTheDialGaugesRead()
    {
        (double X, double Y, double Measured)[] gauges =
        [
            (0, 0, -.031425), (0, 4, -.0363), (0, 6, -.0373), (0, 10, -.0354), (0, 12.499, -.03435),
            (-7.1 / Math.Sqrt(2), 7.1 / Math.Sqrt(2), -.0296), (-12.499, 12.499, .008775)
        ];
        var study = Study(Compile(Fixture("point-supported-plate")), gauges.Select((g, i) =>
            new DisplacementProbe("gauge" + i, new(g.X * Inch, g.Y * Inch, .125 * Inch), DisplacementComponent.Z)));
        Assert.True(study.Final.IsSuccess);
        output.WriteLine($"{study.Final.System.DegreesOfFreedom} unknowns");
        for (int i = 0; i < gauges.Length; i++)
        {
            double solved = study.Final.ProbeValues[i]!.Value / Inch;
            output.WriteLine($"({gauges[i].X:F1}, {gauges[i].Y:F1}) in: measured {gauges[i].Measured:F5}, solved {solved:F5}");
            // Within 3 % of the largest deflection everywhere.
            Assert.InRange(solved - gauges[i].Measured, -.03 * .0373, .03 * .0373);
        }
        Assert.DoesNotContain(study.Final.Diagnostics, d => d.Code == "fea-support-unresolved");
    }

    /// <summary>
    /// Hyer and Liu, Table 2: the shear along the line where the pin would tear out peaks at 0.50 S, 19 mm on from the
    /// pin's centre, S being the load over the pin's projected area. Their stresses balance 90 to 93 % of the load.
    /// </summary>
    [Fact, Trait("Category", "Slow")]
    public void APinLoadedPlate_ShearsAsMeasured()
    {
        double radius = .0254, s = 1560 / (.0508 * .003);
        var analysis = Compile(Fixture("pin-loaded-plate"));
        var study = Study(analysis, Enumerable.Range(1, 9).Select(i => new DisplacementProbe("x" + i, new(.146 + .045 + i * .005, .1015 + radius, .0015), DisplacementComponent.X)));
        var shear = study.Final.ProbeStresses.Select(p => Math.Abs(p!.Value.XY) / s).ToArray();
        output.WriteLine(string.Join(" ", shear.Select(v => v.ToString("F3"))));
        Assert.InRange(shear.Max(), .45, .55);
        Assert.InRange((Array.IndexOf(shear, shear.Max()) + 1) * 5, 15, 25);
    }

    private static LinearElasticAnalysisIr BlockOnAFoot() => Compile("""
        Model Rock {
            units: mm
            Concept Struct Layout on XY {
                Rect2 Sheet { center: [0mm, 0mm]; size: [16mm, 16mm] }
                Circle2 Foot { center: [0mm, 0mm]; radius: 1mm }
            }
            Profile Outline using Layout { Loop Outer { Sheet.Bottom as South |> Sheet.Right as East |> Sheet.Top as North |> Sheet.Left as West |> Close } }
            Profile FootDisc using Layout { Loop Outer { Foot |> TraceLoop } }
            Struct Test { Compose Plate {
                Base Stock { profile: Outline; from: 0mm; to: 4mm; role: Stock }
                Add Leg { profile: FootDisc; from: -1mm; to: 0mm; role: Boss }
            } }
            Analysis LinearElastic Tilt {
                body: Plate
                Material Aluminium { YoungsModulus: 75GPa; PoissonRatio: 0.336 }
                Fixed Ground { region: Plate.face(-Z) }
                Force Up { region: Plate.face(+X); vector: [0N, 0N, 10N] }
                Force Down { region: Plate.face(-X); vector: [0N, 0N, -10N] }
                results: [Displacement, Stress, ReactionForce]
            }
        }
        """);

    /// <summary>
    /// A block tips on one foot. On this grid slivers of the foot follow the block above it; holding them used to freeze
    /// the block, thirty times too stiff.
    /// </summary>
    [Fact]
    public void AHeldFoot_DoesNotHoldThePartAboveIt()
    {
        var analysis = BlockOnAFoot();
        var result = LinearElasticSolver.Solve(analysis with { Lattice = new(analysis.Body.ContinuumRegion.Bounds, 13, 13, 6) }, new(CellOrder: SolidCellOrder.Quadratic)
        {
            Probes = [new("left", new(-.0079, 0, .002), DisplacementComponent.Z), new("right", new(.0079, 0, .002), DisplacementComponent.Z)]
        });
        Assert.True(result.IsSuccess);
        // 43 N m/rad on a grid of 32 x 32 x 10.
        Assert.InRange(.16 / ((result.ProbeValues[1]!.Value - result.ProbeValues[0]!.Value) / .0158), 40, 55);
    }

    [Fact]
    public void ASupportNarrowerThanItsCells_IsNamed()
    {
        var analysis = BlockOnAFoot();
        LinearElasticAnalysisResult Solve(int across, int high) => LinearElasticSolver.Solve(analysis with { Lattice = new(analysis.Body.ContinuumRegion.Bounds, across, across, high) }, new(CellOrder: SolidCellOrder.Quadratic));
        var warning = Assert.Single(Solve(4, 2).Diagnostics, d => d.Code == "fea-support-unresolved");
        Assert.Equal(AnalysisDiagnosticSeverity.Warning, warning.Severity);
        output.WriteLine(warning.Message);
        Assert.StartsWith("'Ground' holds a patch about 1.7", warning.Message);
        Assert.DoesNotContain(Solve(10, 5).Diagnostics, d => d.Code == "fea-support-unresolved");
    }
}
