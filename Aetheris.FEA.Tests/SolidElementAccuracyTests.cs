using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Tests;

public sealed class SolidElementAccuracyTests
{
    private const string SlenderCantilever = """
        model SlenderBeam {
            units mm
            solid beam: Box { size: [500, 10, 10] }
            analysis LinearElastic TipLoad {
                body: beam
                material Steel { youngsModulus: 200GPa
                    poissonRatio: 0.3
                    density: 7850kg/m3 }
                fixed Root { region: beam.face(-X)
                    components: [X, Y, Z] }
                force Tip { region: beam.face(+X)
                    vector: [0N, -1N, 0N] }
                results: [Displacement, Stress, ReactionForce]
                lattice: [25, 2, 2]
            }
        }
        """;

    // Poisson ratio zero: a clamped bar in tension then carries exactly uniform stress.
    private const string UniformBar = """
        model UniformBar {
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
                lattice: [10, 4, 2]
            }
        }
        """;

    [Fact]
    public void IncompatibleModes_RemoveBendingLockingOfTheTrilinearCell()
    {
        var analysis = FirmamentAnalysisCompiler.Compile(SlenderCantilever).Analysis!;
        // Euler–Bernoulli tip deflection P L^3 / (3 E I); shear adds under 0.1 percent at L/h = 50.
        var inertia = 0.01 * double.Pow(0.01, 3) / 12;
        var reference = 1 * double.Pow(0.5, 3) / (3 * 200e9 * inertia);

        var enhanced = LinearElasticSolver.Solve(analysis);
        Assert.True(enhanced.IsSuccess, string.Join("; ", enhanced.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        Assert.InRange(enhanced.MaximumDisplacementMeters / reference, 0.9, 1.02);

        // The same cells without the enhancement lock: they bend at a fraction of the true deflection.
        var plain = LinearElasticSolver.Solve(analysis, new(IncompatibleModes: false));
        Assert.True(plain.IsSuccess);
        Assert.InRange(plain.MaximumDisplacementMeters / reference, 0, 0.5);
    }

    [Fact]
    public void ConstantStrain_ActivatesNoIncompatibleModeOnACutCell()
    {
        // A cell occupied only on one side of an oblique plane, as a cut cell is. The modes' mean gradient over the
        // occupied part is subtracted, so a linear displacement field must leave their amplitudes at zero and the
        // enhanced strain must equal the applied one at every occupied point.
        var bounds = new BoundingBox3D(new Point3D(0, 0, 0), new Point3D(.004, .002, .003));
        var points = new List<MechanicsQuadraturePoint>();
        const int n = 6;
        var volume = (bounds.Max.X - bounds.Min.X) * (bounds.Max.Y - bounds.Min.Y) * (bounds.Max.Z - bounds.Min.Z);
        for (int k = 0; k < n; k++) for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
        {
            double xi = -1 + 2d * (i + .5) / n, eta = -1 + 2d * (j + .5) / n, zeta = -1 + 2d * (k + .5) / n;
            if (xi + .7 * eta - .4 * zeta > .3) continue;
            var position = new Point3D(bounds.Min.X + (xi + 1) * .002, bounds.Min.Y + (eta + 1) * .001, bounds.Min.Z + (zeta + 1) * .0015);
            points.Add(new(position, volume / (n * n * n), xi, eta, zeta));
        }
        var plan = new MechanicsQuadraturePlan("test-wedge", points, points.Count * volume / (n * n * n), false);
        var d = LinearElasticSolver.Constitutive(200e9, .3);
        var strains = new LinearElasticSolver.ElementStrains(d);
        LinearElasticSolver.CellStiffness(bounds, plan, d, strains, new(0, 0, 0));

        // u = G x with a general (non-symmetric) gradient: constant strain plus a rigid rotation.
        double[,] gradient = { { 1e-3, 2e-4, -3e-4 }, { -1e-4, -5e-4, 4e-4 }, { 2.5e-4, 1e-4, 7e-4 } };
        var local = new double[24];
        for (int node = 0; node < 8; node++)
        {
            var (sx, sy, sz) = LinearElasticSolver.NaturalSigns[node];
            double[] x = [(sx + 1) * .002, (sy + 1) * .001, (sz + 1) * .0015];
            for (int a = 0; a < 3; a++) local[3 * node + a] = gradient[a, 0] * x[0] + gradient[a, 1] * x[1] + gradient[a, 2] * x[2];
        }
        double[] expected = [gradient[0, 0], gradient[1, 1], gradient[2, 2], gradient[0, 1] + gradient[1, 0], gradient[1, 2] + gradient[2, 1], gradient[0, 2] + gradient[2, 0]];
        foreach (var point in points)
        {
            var strain = strains.Strain(new(0, 0, 0), bounds, point.Xi, point.Eta, point.Zeta, local);
            for (int c = 0; c < 6; c++) Assert.InRange(double.Abs(strain[c] - expected[c]), 0, 1e-12);
        }
    }

    [Fact]
    public void UniformStress_IsReproducedByTheRecoveredPeak()
    {
        var analysis = FirmamentAnalysisCompiler.Compile(UniformBar).Analysis!;
        var result = LinearElasticSolver.Solve(analysis, new(RelativeResidualTolerance: 1e-12));
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Code + ":" + d.Message)));

        const double nominal = 1000 / (0.02 * 0.01);
        var peak = Assert.IsType<RecoveredStressPeak>(result.RecoveredPeakStress);
        Assert.InRange(double.Abs(peak.VonMisesPascal / nominal - 1), 0, 1e-6);
        Assert.All(result.StressFields!, field => Assert.InRange(double.Abs(field.VonMisesPascal / nominal - 1), 0, 1e-6));
    }

    [Fact]
    public void RotatedBar_ReproducesTheLinearFieldOnCutCells()
    {
        // The bar crosses the lattice obliquely in all three axes, so every face is cut. With Poisson ratio zero the
        // exact field is u = eps ((x - x0) . t) t; the discrete solution must reproduce it up to the surface moments.
        var source = FirmamentAnalysisCompiler.Compile(UniformBar).Analysis!;
        var analysis = source with { Lattice = new LatticeSpec(source.Body.ContinuumRegion.Bounds, 20, 8, 4) };
        var center = new Vector3D(.05, .01, .005);
        var rotation = Transform3D.CreateTranslation(-center) * Transform3D.CreateRotationZ(23 * double.Pi / 180) *
            Transform3D.CreateRotationY(11 * double.Pi / 180) * Transform3D.CreateTranslation(center);
        var result = LinearElasticSolver.Solve(analysis, new(RelativeResidualTolerance: 1e-12, DomainTransform: rotation));
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        Assert.True(result.System.CutCells > 0);
        // Slivers elsewhere in the body must not push the clamp off Nitsche onto nearest nodes.
        Assert.Equal(BoundaryEnforcementKind.SymmetricNitsche, Assert.Single(result.NumericalLowering!.BoundaryEnforcements).Enforcement);

        var axis = rotation.Apply(new Vector3D(1, 0, 0)); axis.TryNormalize(out axis);
        var root = rotation.Apply(new Point3D(0, .01, .005));
        const double strain = 5e6 / 70e9;
        IContinuumRegion region = new TransformedContinuumRegion(analysis.Body.ContinuumRegion, rotation);
        var worst = result.Displacements.Where(n => region.Contains(n.Position))
            .Max(n => (n.DisplacementMeters - axis * (strain * (n.Position - root).Dot(axis))).Length);
        Assert.InRange(worst / (strain * .1), 0, 2e-3);
    }

    [Fact]
    public void FittedCutRule_IntegratesTheOccupiedVolumeOfAnObliqueCut()
    {
        // A plane through the cell centre with normal (1,1,1) leaves exactly half the cell occupied.
        var bounds = new BoundingBox3D(new Point3D(0, 0, 0), new Point3D(.002, .002, .002));
        var region = new ObliqueTestRegion(new Point3D(.001, .001, .001), new Vector3D(1, 1, 1));
        var (rule, volume) = LinearElasticSolver.FittedCutRule.Create(region, bounds);
        Assert.Equal(27, rule.Count);
        Assert.InRange(double.Abs(volume / 8e-9 - .5), 0, 1e-6);
        Assert.InRange(double.Abs(rule.Sum(p => p.Weight) / 8e-9 - .5), 0, 1e-6);
    }

    /// <summary>The cut need not land on a bisection point, and body faces may lie on the cell's own faces, which is the
    /// usual case: the default lattice fits the body's bounds. A sliver under a quarter of a cell against such a face
    /// used to vanish, and any cut between such faces fell back to a staircase.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FittedCutRule_PlacesAFlatCutAnywhereInTheCell(bool facesOnCell)
    {
        const double h = .002;
        var bounds = new BoundingBox3D(new Point3D(0, 0, 0), new Point3D(h, h, h));
        foreach (var fraction in new[] { .013, .1, .237, .25, .3712, .5, .6181, .75, .9, .987 })
        {
            var box = facesOnCell ? new BoundingBox3D(new Point3D(0, 0, 0), new Point3D(fraction * h, h, h))
                : new BoundingBox3D(new Point3D(-1, -1, -1), new Point3D(fraction * h, 1, 1));
            var (_, volume) = LinearElasticSolver.FittedCutRule.Create(new AxisAlignedBoxRegion(new("cut"), box), bounds);
            Assert.InRange(double.Abs(volume / (h * h * h) - fraction), 0, 5e-6);
        }
    }

    [Fact]
    public void FittedCutRule_IntegratesACurvedCutBetweenFacesOnTheCell()
    {
        // A plate one cell thick with a 5 mm hole crossing the cell, as every holed plate on a fitted lattice has.
        const double h = .002, radius = .005; var worst = 0d;
        for (var i = 0; i < 4; i++) for (var j = 0; j < 4; j++)
        {
            var bounds = new BoundingBox3D(new Point3D(i * h, j * h, 0), new Point3D((i + 1) * h, (j + 1) * h, h));
            var region = new BlockWithCylindricalHoleRegion(new("plate"), new(new(-.02, -.02, 0), new(.02, .02, h)), radius, new Point3D(0, 0, 0));
            double exact = 0; const int n = 20000;
            for (var k = 0; k < n; k++) { var x = (i + (k + .5) / n) * h; var y = x < radius ? double.Sqrt(radius * radius - x * x) : 0; exact += Math.Clamp((j + 1) * h - y, 0, h) / h / n; }
            worst = double.Max(worst, double.Abs(LinearElasticSolver.FittedCutRule.Create(region, bounds).Volume / (h * h * h) - exact));
        }
        Assert.InRange(worst, 0, 5e-4);
    }

    private sealed class ObliqueTestRegion(Point3D origin, Vector3D normal) : IContinuumRegion
    {
        public RegionId Id => new("oblique-test");
        public BoundingBox3D Bounds => new(new Point3D(-1, -1, -1), new Point3D(1, 1, 1));
        public ContinuumPointClassification Classify(Point3D point, double tolerance = 1e-9)
        {
            var side = (point - origin).Dot(normal);
            return side < -tolerance ? ContinuumPointClassification.Inside : side > tolerance ? ContinuumPointClassification.Outside : ContinuumPointClassification.Boundary;
        }
    }
}
