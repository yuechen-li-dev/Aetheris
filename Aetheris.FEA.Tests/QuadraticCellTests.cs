using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Tests;

/// <summary>The twenty-node cell: what its functions can represent, how it is integrated, and what it gives.</summary>
public sealed class QuadraticCellTests
{
    private static readonly CellBasis Basis = CellBasis.Quadratic;
    private static readonly (double X, double Y, double Z)[] Samples = [(0, 0, 0), (.3, -.7, .2), (-1, .4, 1), (.9, .9, -.8), (1.7, -.2, .5)];

    // Every monomial the twenty functions contain, beyond the ten quadratics.
    private static double Field(double x, double y, double z) =>
        1 + 2 * x - y + 3 * z + x * x - 2 * y * y + .5 * z * z + x * y - y * z + 4 * x * z + x * y * z
        + x * x * y - 2 * x * y * y + x * z * z - y * y * z + x * x * y * z + 3 * x * y * y * z - x * y * z * z;

    private static double Interpolate(double x, double y, double z, Func<double, double, double, double> field)
    {
        var shape = Basis.Shape(x, y, z);
        return Basis.Offsets.Select((o, n) => shape[n] * field(o.X - 1, o.Y - 1, o.Z - 1)).Sum();
    }

    [Fact]
    public void ShapeFunctionsReproduceTheirSpaceAndTheirGradientsMatch()
    {
        Assert.Equal(20, Basis.Count);
        for (var n = 0; n < 20; n++)
        {
            var o = Basis.Offsets[n];
            var at = Basis.Shape(o.X - 1, o.Y - 1, o.Z - 1);
            for (var m = 0; m < 20; m++) Assert.Equal(m == n ? 1 : 0, at[m], 1e-14);
        }
        foreach (var (x, y, z) in Samples)
        {
            Assert.Equal(Field(x, y, z), Interpolate(x, y, z, Field), 1e-11);
            const double h = 1e-6;
            for (var n = 0; n < 20; n++)
            {
                var g = Basis.Gradient(n, x, y, z);
                Assert.Equal((Basis.Shape(x + h, y, z)[n] - Basis.Shape(x - h, y, z)[n]) / (2 * h), g.Xi, 1e-8);
                Assert.Equal((Basis.Shape(x, y + h, z)[n] - Basis.Shape(x, y - h, z)[n]) / (2 * h), g.Eta, 1e-8);
                Assert.Equal((Basis.Shape(x, y, z + h)[n] - Basis.Shape(x, y, z - h)[n]) / (2 * h), g.Zeta, 1e-8);
            }
        }
    }

    [Fact]
    public void TheCutRuleIntegratesEveryProductOfTwoGradients()
    {
        // The cell to the left of x = 0.3 and the one below a slanted plane, against the exact moments.
        const double h = .002, cut = .3;
        var bounds = new BoundingBox3D(new Point3D(0, 0, 0), new Point3D(h, h, h));
        var box = new AxisAlignedBoxRegion(new("cut"), new BoundingBox3D(new Point3D(-1, -1, -1), new Point3D((cut + 1) / 2 * h, 1, 1)));
        var (rule, volume) = LinearElasticSolver.FittedCutRule.Create(box, bounds, Basis.CutCellPoints);
        Assert.Equal(125, rule.Count);
        Assert.InRange(double.Abs(volume / (h * h * h) - (cut + 1) / 2), 0, 5e-6);
        for (var a = 0; a <= 4; a++) for (var b = 0; b <= 4; b++) for (var c = 0; c <= 4; c++)
        {
            var exact = Moment(a, cut) * Moment(b, 1) * Moment(c, 1) * h * h * h / 8;
            var found = rule.Sum(p => p.Weight * double.Pow(p.Xi, a) * double.Pow(p.Eta, b) * double.Pow(p.Zeta, c));
            Assert.InRange(double.Abs(found - exact) / (h * h * h), 0, 1e-5);
        }
        static double Moment(int n, double end) => (double.Pow(end, n + 1) - double.Pow(-1, n + 1)) / (n + 1);
    }

    private const string Bar = """
        model Bar {
            units mm
            solid bar: Box { size: [100, 20, 10] }
            analysis LinearElastic Pull {
                body: bar
                material Plain { youngsModulus: 70GPa
                    poissonRatio: 0
                    density: 2700kg/m3 }
                fixed Root { region: bar.face(-X)
                    components: [X, Y, Z] }
                force End { region: bar.face(+X)
                    vector: [1000N, 0N, 0N] }
                results: [Displacement, Stress, ReactionForce]
                lattice: [5, 2, 1]
            }
        }
        """;

    // A constant stress has to survive neighbours of different sizes, where the small cell's nodes follow the large one.
    [Fact]
    public void ARefinedNeighbourKeepsAUniformStressUniform()
    {
        var analysis = FirmamentAnalysisCompiler.Compile(Bar).Analysis!;
        var min = analysis.Lattice.Bounds.Min;
        var corner = new RefinementBox(new BoundingBox3D(min, min + new Vector3D(.03, .006, .006)), 2);
        var result = LinearElasticSolver.Solve(analysis, new(CellOrder: SolidCellOrder.Quadratic, Refinement: [corner]));
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.All(result.CellFields, cell => Assert.InRange(double.Abs(cell.StressPascal.XX / 5e6 - 1), 0, 1e-7));
        Assert.InRange(double.Abs(result.RecoveredPeakStress!.VonMisesPascal / 5e6 - 1), 0, 1e-7);
        Assert.InRange(double.Abs(result.MaximumDisplacementMeters / (5e6 / 70e9 * .1) - 1), 0, 1e-7);
    }

    // The section turned 30 degrees about X cuts every cell, so slivers follow whole quadratic cells.
    [Fact]
    public void AUniformStressSurvivesCutCells()
    {
        var analysis = FirmamentAnalysisCompiler.Compile(Bar.Replace("[5, 2, 1]", "[5, 5, 5]")).Analysis!;
        var result = LinearElasticSolver.Solve(analysis, new(CellOrder: SolidCellOrder.Quadratic, DomainTransform: Transform3D.CreateRotationX(Math.PI / 6)));
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.True(result.System.AggregatedDegreesOfFreedom > 0);
        Assert.InRange(double.Abs(result.MaximumDisplacementMeters / (5e6 / 70e9 * .1) - 1), 0, 5e-3);
        Assert.InRange(double.Abs(result.RecoveredPeakStress!.VonMisesPascal / 5e6 - 1), 0, .03);
    }

    [Fact]
    public void OneCellThroughTheDepthBendsABeam()
    {
        var source = Bar.Replace("[100, 20, 10]", "[500, 10, 10]").Replace("poissonRatio: 0\n", "poissonRatio: 0.3\n").Replace("[1000N, 0N, 0N]", "[0N, -1N, 0N]");
        var inertia = double.Pow(.01, 4) / 12;
        double Ratio(int along)
        {
            var result = LinearElasticSolver.Solve(FirmamentAnalysisCompiler.Compile(source.Replace("[5, 2, 1]", $"[{along}, 1, 1]")).Analysis!, new(CellOrder: SolidCellOrder.Quadratic));
            Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
            return result.MaximumDisplacementMeters / (double.Pow(.5, 3) / (3 * 70e9 * inertia));
        }
        // Curvature is constant along a cell, so ten cells are a little stiff and twenty less so.
        Assert.InRange(Ratio(10), .975, 1.005);
        Assert.InRange(Ratio(20), .99, 1.005);
    }

    // Twenty-node fitted hexahedra, refined three times until the peak changed by 0.02 MPa, give 31.4 MPa.
    [Fact]
    public void AnAdaptiveQuadraticStudyFindsThePeakBesideAHole()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Aetheris.slnx"))) root = root.Parent;
        var analysis = FirmamentAnalysisCompiler.Compile(File.ReadAllText(Path.Combine(root.FullName, "fixtures", "Canonical", "FEA", "hole-plate-tension.firmament"))).Analysis!;
        foreach (var (x, y, z) in new[] { (24, 12, 1), (20, 10, 2) })
        {
            var study = AdaptiveRefinement.Run(analysis with { Lattice = new LatticeSpec(analysis.Lattice.Bounds, x, y, z) }, new(CellOrder: SolidCellOrder.Quadratic));
            Assert.Equal("converged", study.Status);
            Assert.InRange(study.Cycles[^1].PeakVonMisesPascal / 31.4e6, .98, 1.02);
            Assert.True(study.Final.System.DegreesOfFreedom < 16_000);
        }
    }
}
