using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Tests;

public sealed class AdaptiveRefinementTests
{
    private static string Fixture(string name)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Aetheris.slnx"))) d = d.Parent;
        return Path.Combine(d!.FullName, "fixtures", "Canonical", "FEA", name);
    }

    private static Aetheris.FEA.Analysis.LinearElasticAnalysisIr Compile(string name)
    {
        var path = Fixture(name);
        var compiled = FirmamentAnalysisCompiler.Compile(File.ReadAllText(path), path, Path.GetDirectoryName(path));
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        return compiled.Analysis!;
    }

    private static readonly string UniformBar = (string)typeof(SolidElementAccuracyTests)
        .GetField("UniformBar", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    [Fact]
    public void RefinedLattice_WithHangingNodes_ReproducesUniformStressExactly()
    {
        var analysis = FirmamentAnalysisCompiler.Compile(UniformBar).Analysis!;
        var middle = new BoundingBox3D(new Point3D(.03, -1, -1), new Point3D(.06, 1, 1));
        var result = LinearElasticSolver.Solve(analysis, new(RelativeResidualTolerance: 1e-12, Refinement: [new RefinementBox(middle, 2)]));
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        Assert.Contains(result.NumericalLowering!.BasisTreatments, t => t.Treatment == ImmersedBasisTreatmentKind.Hanging);
        Assert.Contains(result.Leaves, leaf => leaf.Level == 2);

        const double strain = 5e6 / 70e9;
        var worst = result.Displacements.Max(n => (n.DisplacementMeters - new Vector3D(strain * n.Position.X, 0, 0)).Length);
        Assert.InRange(worst / (strain * .1), 0, 1e-9);
        Assert.InRange(double.Abs(result.RecoveredPeakStress!.VonMisesPascal / 5e6 - 1), 0, 1e-9);
    }

    [Fact]
    public void LeafMesh_KeepsOccupiedNeighboursWithinOneLevel()
    {
        var analysis = FirmamentAnalysisCompiler.Compile(UniformBar).Analysis!;
        var region = analysis.Body.ContinuumRegion;
        var lattice = new LatticeSpec(region.Bounds, 10, 4, 2);
        var grid = ContinuumGridClassifier.Classify(region, lattice, 2);
        var corner = new BoundingBox3D(new Point3D(.049, .009, .004), new Point3D(.051, .011, .006));
        var mesh = LeafMesh.Build(region, lattice, grid, [new RefinementBox(corner, 4)]);
        Assert.Equal(4, mesh.Leaves.Max(leaf => mesh.LevelOf(leaf.Index)));
        var occupied = mesh.Leaves.Where(l => l.Classification != CellClassification.Outside).ToArray();
        foreach (var leaf in occupied)
        {
            var b = leaf.Bounds; var pad = 1e-9;
            foreach (var other in occupied)
            {
                var touches = other.Bounds.Min.X <= b.Max.X + pad && other.Bounds.Max.X >= b.Min.X - pad && other.Bounds.Min.Y <= b.Max.Y + pad &&
                    other.Bounds.Max.Y >= b.Min.Y - pad && other.Bounds.Min.Z <= b.Max.Z + pad && other.Bounds.Max.Z >= b.Min.Z - pad;
                if (touches) Assert.InRange(Math.Abs(mesh.LevelOf(leaf.Index) - mesh.LevelOf(other.Index)), 0, 1);
            }
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void AdaptiveStudy_ResolvesTheHoleConcentrationWithFewUnknowns()
    {
        // TextbookBenchmarkTests has the reference. Linear cells approach it from below.
        var study = AdaptiveRefinement.Run(Compile("hole-plate-tension.firmament"), new(CutCellQuadraturePerAxis: 6));
        Assert.Equal("converged", study.Status);
        var peak = study.Final.RecoveredPeakStress!.VonMisesPascal;
        Assert.InRange(peak / 30.98e6, .95, 1.04);
        Assert.InRange(study.Final.System.DegreesOfFreedom, 1, 20_000);
        Assert.Contains(study.Cycles.SelectMany(c => c.TopDecisions), d => d.Choice == "RefinePeak");
        Assert.True(study.Cycles[^2].PeakLeavesRefined > 0);
    }

    [Fact]
    public void TheEdgeOfAClampIsLeftOutOfThePeak()
    {
        // The rim of a fully clamped face has no finite stress, so the study resolves the peak one cell away from it.
        var analysis = Compile("material-resolved-cantilever.firmament");
        analysis = analysis with { Lattice = AdaptiveRefinement.StartingLattice(analysis.Body.ContinuumRegion) };
        var study = AdaptiveRefinement.Run(analysis, new(CellOrder: SolidCellOrder.Quadratic));
        Assert.Equal("converged", study.Status);
        var clearance = AdaptiveRefinement.SupportClearance(analysis);
        Assert.InRange(study.Final.PeakClearOfSupports!.Position.X, clearance * .999, 2 * clearance);
        Assert.InRange(study.Final.RecoveredPeakStress!.Position.X, 0, 1e-9);
        Assert.True(study.Final.RecoveredPeakStress.VonMisesPascal > 1.1 * study.Cycles[^1].PeakVonMisesPascal);
        Assert.DoesNotContain(study.Final.Leaves, leaf => leaf.NearSupport && leaf.Level > 2);
    }

    [Trait("Category", "Slow")]
    [Theory]
    [InlineData(100, true)]
    [InlineData(1000, false)]
    public void ASharpInnerCornerIsReportedAsHavingNoFiniteStress(int force, bool belowYieldAtFirst)
    {
        var study = AdaptiveRefinement.Run(FirmamentAnalysisCompiler.Compile($$"""
            Model Bracket {
                units: mm
                Profile outline = Polygon2 { points: [[0mm, 0mm], [40mm, 0mm], [40mm, 10mm], [10mm, 10mm], [10mm, 40mm], [0mm, 40mm]] }
                Extrude Angle { profile: outline; from: 0mm; to: 10mm }
                Analysis LinearElastic Load {
                    Body: Angle
                    Material: Standard.Materials.Steel.ASTM_A36
                    Fixed Top { Region: Angle.face(+Y); Components: [X, Y, Z] }
                    Force Tip { Region: Angle.face(+X); Vector: [0N, -{{force}}N, 0N] }
                    Results: [Displacement, Stress]
                }
            }
            """).Analysis!, new(CellOrder: SolidCellOrder.Quadratic));
        Assert.Equal("unresolved", study.Status);
        Assert.Contains("singularity", study.StopReason);
        // Over yield there says nothing about yielding, so it does not fail the study.
        Assert.True(study.Final.IsSuccess);
        Assert.Equal(!belowYieldAtFirst, study.Final.Diagnostics.Any(d => d.Code == "fea-elastic-range-exceeded" && d.Severity == Aetheris.FEA.Analysis.AnalysisDiagnosticSeverity.Warning));
        var at = study.Cycles[^1].PeakPosition!.Value;
        Assert.InRange(Math.Abs(at.X - .010) + Math.Abs(at.Y - .010), 0, 5e-4);
    }
}
