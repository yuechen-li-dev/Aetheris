using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Tests;

/// <summary>
/// Shapes whose stress is known, solved the way the CLI solves them: quadratic cells, a starting grid chosen from the
/// shape, and refinement at the peak. A change to the solver that loses accuracy fails here.
/// </summary>
[Trait("Category", "Slow")]
public sealed class TextbookBenchmarkTests
{
    private static AdaptiveStudy Study(string fixture, double starting = 1, params DisplacementProbe[] probes)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Aetheris.slnx"))) root = root.Parent;
        var compiled = FirmamentAnalysisCompiler.Compile(File.ReadAllText(Path.Combine(root.FullName, "fixtures", "Canonical", "FEA", fixture + ".firmament")));
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));
        var region = compiled.Analysis!.Body.ContinuumRegion;
        var study = AdaptiveRefinement.Run(compiled.Analysis with { Lattice = AdaptiveRefinement.StartingLattice(region, (int)(250 * starting)) }, new(CellOrder: SolidCellOrder.Quadratic) { Probes = probes });
        Assert.True(study.Final.IsSuccess, string.Join("; ", study.Final.Diagnostics.Select(d => d.Message)));
        Assert.Equal("converged", study.Status);
        Assert.True(study.Final.System.DegreesOfFreedom < 30_000);
        Assert.DoesNotContain(study.Final.Diagnostics, d => d.Code == "fea-elastic-range-exceeded");
        return study;
    }

    // The peak from one starting grid and another; each error is inside the study's own estimate too. Returns the first.
    private static AdaptiveStudy Peak(string fixture, double truth, double tolerance, params DisplacementProbe[] probes)
    {
        var studies = new[] { Study(fixture, 1, probes), Study(fixture, .7) };
        foreach (var study in studies)
        {
            var error = Math.Abs(study.Cycles[^1].PeakVonMisesPascal / truth - 1);
            Assert.InRange(error, 0, tolerance);
            Assert.InRange(error, 0, study.PeakErrorEstimate!.Value);
        }
        return studies[0];
    }

    /// <summary>
    /// Howland's and Heywood's plane-stress factor for d/W = 0.2 is 2.51 on the net section, 31.4 MPa. The plate is 10 mm
    /// thick with a 20 mm hole, so its stress varies through the thickness; twenty-seven-node hexahedra fitted to the
    /// hole, refined until the peak moved by 0.01 MPa, give 30.98 MPa von Mises (32.56 MPa hoop) for these supports.
    /// </summary>
    [Fact]
    public void AHoleInATensionPlate() => Peak("hole-plate-tension", 30.98e6, .015);

    [Fact]
    public void AThickTubeUnderPressure()
    {
        const double p = 50e6, a = .02, b = .04, young = 200e9, poisson = .3;
        double hoop = p * (a * a + b * b) / (b * b - a * a), mises = Math.Sqrt(hoop * hoop + hoop * p + p * p);
        var study = Peak("Textbook/pressurised-tube", mises, .01, new DisplacementProbe("bore", new Point3D(a, 0, .005), DisplacementComponent.X));
        Assert.InRange(study.Final.ProbeValues[0]!.Value / (a * p / young * ((a * a + b * b) / (b * b - a * a) + poisson)), .995, 1.005);
        // The pressure's resultant is that of the bore's two projections.
        var load = Assert.Single(study.Final.BoundaryLoads!);
        Assert.InRange(load.ExactArea / (Math.PI / 2 * a * .01), 1 - 1e-9, 1 + 1e-9);
        Assert.InRange(load.IntegratedResultant.X / (p * a * .01), 1 - 1e-6, 1 + 1e-6);
        Assert.InRange(load.IntegratedResultant.Y / (p * a * .01), 1 - 1e-6, 1 + 1e-6);
    }

    [Fact]
    public void ACurvedBar()
    {
        const double a = .02, b = .04, t = .01, force = 1000;
        double n = a * a - b * b + (a * a + b * b) * Math.Log(b / a);
        Peak("Textbook/curved-bar", Math.Abs(force / (n * t) * (3 * a - b * b / a - (a * a + b * b) / a)), .015);
    }

    [Fact]
    public void ATwistedShaft()
    {
        const double torque = 100, r = .01, length = .1, shear = 200e9 / 2.6;
        double polar = Math.PI * Math.Pow(r, 4) / 2;
        var study = Peak("Textbook/twisted-shaft", Math.Sqrt(3) * torque * r / polar, .005);
        // The rim's travel, and not that of a grid corner outside the shaft.
        Assert.InRange(study.Final.MaximumDisplacementMeters / (torque * length / (shear * polar) * r), .995, 1.005);
        Assert.InRange(study.Final.Equilibrium.Moment!.ReactionNewtonMeters.Z, -torque * (1 + 1e-6), -torque * (1 - 1e-6));
    }

    [Fact]
    public void ABentRoundRod()
    {
        const double force = 100, r = .01, length = .2, young = 200e9;
        double second = Math.PI * Math.Pow(r, 4) / 4;
        var study = Study("Textbook/bent-rod", 1, new DisplacementProbe("middle", new Point3D(0, r * (1 - 1e-6), length / 2), DisplacementComponent.Y), new DisplacementProbe("end", new Point3D(0, 0, length), DisplacementComponent.Y));
        Assert.InRange(study.Final.ProbeStresses[0]!.Value.ZZ / (force * length / 2 * r / second), .995, 1.005);
        double bending = force * Math.Pow(length, 3) / (3 * young * second), shear = force * length / (6 * 1.3 / (7 + 6 * .3) * young / 2.6 * Math.PI * r * r);
        Assert.InRange(-study.Final.ProbeValues[1]!.Value / (bending + shear), .99, 1.005);
    }

    [Fact]
    public void ABentSquareBar()
    {
        const double force = 100, side = .02, length = .12, young = 70e9, poisson = .33;
        double second = Math.Pow(side, 4) / 12;
        var study = Study("cantilever", 1, new DisplacementProbe("middle", new Point3D(length / 2, side * (1 - 1e-6), side / 2), DisplacementComponent.Y),
            new DisplacementProbe("end", new Point3D(length, side / 2, side / 2), DisplacementComponent.Y));
        Assert.InRange(study.Final.ProbeStresses[0]!.Value.XX / (force * length / 2 * side / 2 / second), .99, 1.01);
        double bending = force * Math.Pow(length, 3) / (3 * young * second), shear = force * length / (10 * (1 + poisson) / (12 + 11 * poisson) * young / (2 * (1 + poisson)) * side * side);
        Assert.InRange(-study.Final.ProbeValues[1]!.Value / (bending + shear), .985, 1.005);
    }
}
