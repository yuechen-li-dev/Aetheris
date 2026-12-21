using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;
using Xunit.Abstractions;
using Spike = Aetheris.FEA.Mechanics.LinearElasticSolver.ContactSpike;

namespace Aetheris.FEA.Tests;

/// <summary>Spike 1 of the assembly-FEA proposal: two-sided Nitsche coupling, restricted to a projector of
/// continuous components, between bodies on independent cut-cell lattices.</summary>
public sealed class ContactCouplingSpikeTests(ITestOutputHelper output)
{
    private const double E = 200e9, Sigma = 1e6;
    private static readonly BoundingBox3D Bar = new(new(0, 0, 0), new(0.1, 0.02, 0.02));

    private static Spike.Surface Rectangle(double x, double sign) =>
        new([new(x, 0, 0), new(x, 0.02, 0), new(x, 0.02, 0.02), new(x, 0, 0.02)], new(sign, 0, 0));

    /// <summary>Uniaxial tension with ν = 0 is exactly linear: u = σx/E, σxx = σ everywhere. The bound is the
    /// production cut-cell volume rule's, not the coupling's: the fitted rule places a cut plane from seven
    /// bisections (about 1e-3 of a cell) and falls back to a depth-4 staircase where a body face lies on the
    /// cell's own boundary. With both corrected in an experiment (40 bisections; boundary points relabelled
    /// from just inside the cell), these witnesses reached 2.0e-8 (split bar), 2.6e-8 (oblique) and 5.7e-8
    /// (sliding) of travel: the coupling itself is consistent.</summary>
    private void AssertUniaxial(Spike.Result result, IReadOnlyList<(int Body, Point3D Point)> samples, string label, double displacement, double stress)
    {
        var tip = Sigma * 0.1 / E; var worstU = 0d; var worstS = 0d;
        foreach (var (body, point) in samples)
        {
            var u = result.Displacement[body](point);
            worstU = double.Max(worstU, (u - new Vector3D(Sigma * point.X / E, 0, 0)).Length / tip);
            var s = result.Stress[body](point);
            worstS = double.Max(worstS, double.Max(double.Abs(s[0] - Sigma), s.Skip(1).Max(double.Abs)) / Sigma);
        }
        output.WriteLine($"{label}: dofs {result.Dofs}, {result.Method}, worst displacement {worstU:E2} of tip travel, worst stress {worstS:E2} of nominal");
        Assert.True(result.Converged);
        Assert.InRange(worstU, 0, displacement);
        Assert.InRange(worstS, 0, stress);
    }

    private static IEnumerable<Point3D> Grid(BoundingBox3D box, Func<Point3D, bool> inside)
    {
        for (var i = 0; i <= 10; i++) for (var j = 0; j <= 4; j++) for (var k = 0; k <= 4; k++)
        {
            var p = new Point3D(box.Min.X + (box.Max.X - box.Min.X) * (0.02 + 0.96 * i / 10), box.Min.Y + (box.Max.Y - box.Min.Y) * (0.02 + 0.96 * j / 4), box.Min.Z + (box.Max.Z - box.Min.Z) * (0.02 + 0.96 * k / 4));
            if (inside(p)) yield return p;
        }
    }

    /// <summary>Lattices are fitted to every face but the contact, and do not match across it: the only cut
    /// cells are the ones the contact cuts, so any error is the coupling's own. (A lattice overhanging every face
    /// adds the fitted cut rule's known first-order error at box edges, about 4e-4 here for one body alone.)</summary>
    [Fact]
    public void SplitBar_NonMatchingCutLattices_BondedReproducesTheExactField()
    {
        var a = new BoundingBox3D(new(0, 0, 0), new(0.037, 0.02, 0.02));
        var b = new BoundingBox3D(new(0.037, 0, 0), new(0.1, 0.02, 0.02));
        var bodies = new[]
        {
            new Spike.Body("A", new AxisAlignedBoxRegion(new("A"), a), new LatticeSpec(new(new(0, 0, 0), new(0.0405, 0.02, 0.02)), 8, 4, 4), E, 0),
            new Spike.Body("B", new AxisAlignedBoxRegion(new("B"), b), new LatticeSpec(new(new(0.033, 0, 0), new(0.1, 0.02, 0.02)), 11, 5, 3), E, 0),
        };
        var result = Spike.Solve(bodies,
            [new("Cut", 0, 1, Rectangle(0.037, 1), Spike.Bonded)],
            [new("Clamp", 0, Rectangle(0, -1), Spike.Bonded)],
            [new(1, Rectangle(0.1, 1), new(Sigma, 0, 0))]);
        AssertUniaxial(result, Grid(a, _ => true).Select(p => (0, p)).Concat(Grid(b, _ => true).Select(p => (1, p))).ToArray(), "split bar", 5e-4, 3e-2);
        // The contact carries the section load exactly; the clamp balances it.
        var (force, _, area) = result.ContactForce["Cut"];
        output.WriteLine($"contact force {force}, area {area:E6}, clamp {result.SupportReaction["Clamp"]}");
        Assert.InRange((force - new Vector3D(Sigma * 4e-4, 0, 0)).Length, 0, 1e-6 * Sigma * 4e-4);
        Assert.InRange((result.SupportReaction["Clamp"] + new Vector3D(Sigma * 4e-4, 0, 0)).Length, 0, 1e-6 * Sigma * 4e-4);
    }

    [Fact]
    public void ObliqueBondedCut_PassesUniformStressThroughExactly()
    {
        var normal = new Vector3D(1, 0.4, 0.3); normal /= normal.Length;
        var origin = new Point3D(0.05, 0.01, 0.01);
        var offset = normal.X * origin.X + normal.Y * origin.Y + normal.Z * origin.Z;
        bool InA(Point3D p) => normal.X * p.X + normal.Y * p.Y + normal.Z * p.Z < offset - 1e-6;
        bool InB(Point3D p) => normal.X * p.X + normal.Y * p.Y + normal.Z * p.Z > offset + 1e-6;
        var bodies = new[]
        {
            new Spike.Body("A", new ObliqueHalfSpaceRegion(new("A"), Bar, normal, offset), new LatticeSpec(new(new(0, 0, 0), new(0.0705, 0.02, 0.02)), 12, 4, 4), E, 0),
            new Spike.Body("B", new ObliqueHalfSpaceRegion(new("B"), Bar, normal * -1, -offset), new LatticeSpec(new(new(0.031, 0, 0), new(0.1, 0.02, 0.02)), 13, 5, 3), E, 0),
        };
        var result = Spike.Solve(bodies,
            [new("Cut", 0, 1, Spike.PlaneInBox(Bar, origin, normal), Spike.Bonded)],
            [new("Clamp", 0, Rectangle(0, -1), Spike.Bonded)],
            [new(1, Rectangle(0.1, 1), new(Sigma, 0, 0))]);
        AssertUniaxial(result, Grid(Bar, InA).Select(p => (0, p)).Concat(Grid(Bar, InB).Select(p => (1, p))).ToArray(), "oblique cut", 2e-5, 1e-3);
        var (force, _, area) = result.ContactForce["Cut"];
        output.WriteLine($"contact force {force}, area {area:E6} (section / n.x = {4e-4 / normal.X:E6}), skipped pieces {result.SkippedSurfacePieces[0]}");
        Assert.InRange((force - new Vector3D(Sigma * 4e-4, 0, 0)).Length, 0, 1e-6 * Sigma * 4e-4);
        Assert.Equal(4e-4 / normal.X, area, 12);
    }

    private static Spike.Body[] Stack(int nx, int nz) =>
    [
        new("Lower", new AxisAlignedBoxRegion(new("Lower"), new(new(0, 0, 0), new(0.03, 0.03, 0.02))), new LatticeSpec(new(new(0, 0, 0), new(0.03, 0.03, 0.0215)), nx, nx, nz), E, 0),
        new("Upper", new AxisAlignedBoxRegion(new("Upper"), new(new(0, 0, 0.02), new(0.03, 0.03, 0.035))), new LatticeSpec(new(new(0, 0, 0.0185), new(0.03, 0.03, 0.035)), nx + 1, nx - 1, nz), E, 0),
    ];

    private static Spike.Surface Horizontal(double z, double sign) =>
        new([new(0, 0, z), new(0.03, 0, z), new(0.03, 0.03, z), new(0, 0.03, z)], new(0, 0, sign));

    [Fact]
    public void StackedBlocks_SlidingCarriesCompressionExactly()
    {
        var result = Spike.Solve(Stack(5, 3),
            [new("Seat", 0, 1, Horizontal(0.02, 1), Spike.Sliding)],
            [
                new("Ground", 0, Horizontal(0, -1), Spike.Bonded),
                new("SideX", 1, new([new(0, 0, 0.02), new(0, 0.03, 0.02), new(0, 0.03, 0.035), new(0, 0, 0.035)], new(-1, 0, 0)), Spike.Component(new(1, 0, 0))),
                new("SideY", 1, new([new(0, 0, 0.02), new(0.03, 0, 0.02), new(0.03, 0, 0.035), new(0, 0, 0.035)], new(0, -1, 0)), Spike.Component(new(0, 1, 0))),
            ],
            [new(1, Horizontal(0.035, 1), new(0, 0, -Sigma))]);
        var worst = 0d; var top = Sigma * 0.035 / E;
        foreach (var (body, box) in new[] { (0, new BoundingBox3D(new(0, 0, 0), new(0.03, 0.03, 0.02))), (1, new BoundingBox3D(new(0, 0, 0.02), new(0.03, 0.03, 0.035))) })
            foreach (var p in Grid(box, _ => true))
                worst = double.Max(worst, (result.Displacement[body](p) - new Vector3D(0, 0, -Sigma * p.Z / E)).Length / top);
        var (force, _, _) = result.ContactForce["Seat"];
        output.WriteLine($"sliding compression: worst {worst:E2} of top travel; seat force {force}; lateral supports {result.SupportReaction["SideX"]} {result.SupportReaction["SideY"]}");
        Assert.True(result.Converged);
        Assert.InRange(worst, 0, 1e-3);   // the volume rule's bound; 5.7e-8 with it corrected (see AssertUniaxial)
        Assert.InRange((force - new Vector3D(0, 0, -Sigma * 9e-4)).Length, 0, 1e-6 * Sigma * 9e-4);
        // ν = 0 compression has no lateral motion: the supports that stop the free block sliding carry nothing.
        Assert.InRange(result.SupportReaction["SideX"].Length + result.SupportReaction["SideY"].Length, 0, 1e-6 * Sigma * 9e-4);
    }

    [Fact]
    public void StackedBlocks_SlidingIsAMechanismWhereBondedIsNot()
    {
        Spike.Result Run(Func<Vector3D, double[,]> projector) => Spike.Solve(Stack(2, 2),
            [new("Seat", 0, 1, Horizontal(0.02, 1), projector)],
            [new("Ground", 0, Horizontal(0, -1), Spike.Bonded)],
            [new(1, Horizontal(0.035, 1), new(Sigma, 0, 0))], checkDefiniteness: true);
        var sliding = Run(Spike.Sliding); var bonded = Run(Spike.Bonded);
        output.WriteLine($"dofs {sliding.Dofs}: sliding positive definite {sliding.PositiveDefinite}, bonded {bonded.PositiveDefinite}");
        Assert.False(sliding.PositiveDefinite);
        Assert.True(bonded.PositiveDefinite);
    }

    [Fact]
    public void Cantilever_SplitAndBondedMatchesOnePiece()
    {
        // ν = 0.3, 100 N tip shear. One body on a 20 x 4 x 4 lattice against two halves.
        const double Nu = 0.3, Load = 100;
        var traction = new Vector3D(0, -Load / 4e-4, 0);
        Vector3D Tip(Spike.Result r, int body) => Enumerable.Range(0, 5).SelectMany(j => Enumerable.Range(0, 5).Select(k => r.Displacement[body](new(0.1, 0.0005 + 0.019 * j / 4, 0.0005 + 0.019 * k / 4)))).Aggregate(Vector3D.Zero, (s, v) => s + v) / 25;
        var one = Spike.Solve([new("Beam", new AxisAlignedBoxRegion(new("Beam"), Bar), new LatticeSpec(Bar, 20, 4, 4), E, Nu)],
            [], [new("Clamp", 0, Rectangle(0, -1), Spike.Bonded)], [new(0, Rectangle(0.1, 1), traction)]);
        var halfA = new BoundingBox3D(new(0, 0, 0), new(0.05, 0.02, 0.02)); var halfB = new BoundingBox3D(new(0.05, 0, 0), new(0.1, 0.02, 0.02));
        Spike.Result Split(LatticeSpec la, LatticeSpec lb) => Spike.Solve(
            [new("A", new AxisAlignedBoxRegion(new("A"), halfA), la, E, Nu), new("B", new AxisAlignedBoxRegion(new("B"), halfB), lb, E, Nu)],
            [new("Cut", 0, 1, Rectangle(0.05, 1), Spike.Bonded)], [new("Clamp", 0, Rectangle(0, -1), Spike.Bonded)], [new(1, Rectangle(0.1, 1), traction)]);
        var matching = Split(new(halfA, 10, 4, 4), new(halfB, 10, 4, 4));
        var shifted = Split(new(new(new(-0.002, -0.001, -0.0015), new(0.0525, 0.0215, 0.021)), 11, 5, 4), new(new(new(0.0475, -0.0015, -0.001), new(0.1035, 0.021, 0.0212)), 12, 4, 5));
        var reference = Tip(one, 0).Y; var m = Tip(matching, 1).Y; var s = Tip(shifted, 1).Y;
        output.WriteLine($"tip uy: one piece {reference:E6} m; bonded halves, matching lattices {m:E6} ({(m / reference - 1) * 100:F3}%); non-matching cut lattices {s:E6} ({(s / reference - 1) * 100:F3}%)");
        output.WriteLine($"contact force (matching) {matching.ContactForce["Cut"].Force}; clamp {matching.SupportReaction["Clamp"]}");
        Assert.InRange(double.Abs(m / reference - 1), 0, 0.01);
        Assert.InRange(double.Abs(s / reference - 1), 0, 0.03);
        // The section carries the full shear, whatever the lattices.
        Assert.InRange((matching.ContactForce["Cut"].Force - new Vector3D(0, -Load, 0)).Length, 0, 1e-6 * Load);
        Assert.InRange((shifted.ContactForce["Cut"].Force - new Vector3D(0, -Load, 0)).Length, 0, 1e-6 * Load);
    }
}
