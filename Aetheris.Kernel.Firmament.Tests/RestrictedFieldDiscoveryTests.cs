using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Firmament.Diagnostics;
using Aetheris.Kernel.Firmament.Execution;
using Xunit.Abstractions;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Surfacing")]
public sealed class RestrictedFieldDiscoveryTests(ITestOutputHelper output)
{
    private static readonly ToleranceContext Band = new(1e-7, 1e-9);
    private const double Offset = 0.0390625;

    private static SdfSubtractNode PlaneSphere(double height) => new(new SdfBoxNode(20, 20, 10),
        new SdfTransformNode(new SdfSphereNode(1),
            Transform3D.CreateTranslation(new Vector3D(Offset, Offset, 5 + height))));

    private static SurfaceRestrictedField Top(SdfSubtractNode root)
    {
        var source = SourceSurfaceExtractor.Extract(root.Left).Descriptors.Single(d => d.ParameterPayloadReference == "top");
        return SurfaceRestrictedFieldFactory.ForSubtractSource(root, source, SubtractOperandSide.Left);
    }

    [Theory]
    [InlineData(0.02)]
    [InlineData(0.5)]
    public void SparseDiscoveryFindsClosedLoopsBetweenSamples(double radius)
    {
        var root = PlaneSphere(double.Sqrt(1 - radius * radius));
        var field = Top(root);
        foreach (var n in new[] { 65, 257 })
        {
            var dense = RestrictedFieldGridSampler.Sample(field, new(n, n), Band);
            var control = RestrictedFieldMarchingSquaresExtractor.Extract(dense, field.Parameterization, Band);
            output.WriteLine($"R={radius} fixed={n} samples={dense.Counts.SampleCount} segments={control.SegmentCount}");
            Assert.Equal(radius > 0.02, control.SegmentCount > 0);
            var matched = RestrictedFieldDiscovery.Discover(field, n == 65 ? 6 : 8, tolerance: Band);
            var local = matched.SampleCandidates();
            var replay = RestrictedFieldMarchingSquaresExtractor.Extract(local, field.Parameterization, Band);
            Assert.Equal(control.Segments.Select(s => (s.A, s.B)), replay.Segments.Select(s => (s.A, s.B)));
            Assert.NotEmpty(matched.Candidates); // Even before a corner enters the small loop.
            Assert.True(local.Samples.Count + matched.Queries < dense.Samples.Count);
            output.WriteLine($"matched={n} queries={matched.Queries} samples={local.Samples.Count} candidates={matched.Candidates.Count}");
        }

        var result = RestrictedFieldDiscovery.Discover(field, 12, tolerance: Band);
        Assert.True(result.Complete);
        var sparse = result.SampleCandidates();
        var extraction = RestrictedFieldMarchingSquaresExtractor.Extract(sparse, field.Parameterization, Band);
        var stitched = SurfaceTrimContourStitcher.Stitch(extraction, Band);
        output.WriteLine($"R={radius} queries={result.Queries} cells={result.Candidates.Count} samples={sparse.Samples.Count} segments={extraction.SegmentCount} closed={stitched.ClosedLoopCount}");
        Assert.True(Assert.Single(stitched.Chains).Closed);
        var denseSamples = (result.Divisions + 1) * (result.Divisions + 1);
        Assert.True(result.Queries + sparse.Samples.Count < denseSamples / 1000);
        if (radius == 0.02) Assert.True(result.Queries + sparse.Samples.Count < 65 * 65);
        Assert.False(extraction.ExactExportAvailable);
        foreach (var segment in extraction.Segments)
        {
            var p = segment.A3D!.Point;
            Assert.InRange(double.Abs(double.Hypot(p.X - Offset, p.Y - Offset) - radius), 0, 0.0002);
        }

        // The integrated candidate pass must work without selected sphere trim geometry.
        var top = FacePatchCandidateGenerator.Generate(root).Candidates.Single(c => c.SourceSurface.ParameterPayloadReference == "top");
        var discovery = RetainedLoopTrimOracleIntegrator.Discover(root, top);
        Assert.True(discovery.Complete);
        Assert.True(discovery.SampleCandidates().Counts.MixedCellCount > 0);
        var report = MaterializationReadinessAnalyzer.Analyze(root);
        var oracle = report.LayerSummaries.Single(layer => layer.LayerName == "trim-oracle-evidence");
        Assert.Equal(discovery.Candidates.Count, oracle.Counts["interval-candidate-cells"]);
        Assert.Equal(1, oracle.Counts["interval-deferred-patches"]);
        Assert.False(report.TopologyEmissionImplemented);
        Assert.DoesNotContain(top.RetainedRegionLoops, l => l.OracleTrimStrongEvidence);
    }

    [Fact]
    public void NearbyGridHitsStayDistinctAndBothDisjointLoopsClose()
    {
        var tiny = PlaneSphere(double.Sqrt(1 - 0.02 * 0.02));
        var large = new SdfTransformNode(new SdfSphereNode(1),
            Transform3D.CreateTranslation(new Vector3D(-4, 2, 5 + double.Sqrt(0.75))));
        var field = Top(new(tiny.Left, new SdfUnionNode(tiny.Right, large)));
        var result = RestrictedFieldDiscovery.Discover(field, 12, tolerance: Band);
        var extraction = RestrictedFieldMarchingSquaresExtractor.Extract(result.SampleCandidates(), field.Parameterization, Band);
        var stitched = SurfaceTrimContourStitcher.Stitch(extraction, Band);
        Assert.Equal(2, stitched.ClosedLoopCount);
        Assert.Equal(2, stitched.Chains.Count);
        Assert.Contains(stitched.Chains, chain => chain.Points.All(p => p.Point3D!.Value.X < -3));
        Assert.Contains(stitched.Chains, chain => chain.Points.All(p => double.Abs(p.Point3D!.Value.X) < 0.1));
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(1.00000005, true)]
    [InlineData(1.0002, false)]
    public void UnbracketedContactSurvivesButClearancePrunes(double height, bool possible)
    {
        var search = RestrictedFieldDiscovery.Discover(Top(PlaneSphere(height)), 12, tolerance: Band);
        Assert.True(search.Complete);
        Assert.Equal(possible, search.Candidates.Count > 0);
        var sparse = search.SampleCandidates();
        Assert.Equal(0, sparse.Counts.MixedCellCount);
        Assert.Empty(RestrictedFieldMarchingSquaresExtractor.Extract(sparse, search.Field.Parameterization, Band).Segments);
        if (!possible) Assert.Equal(1, search.Queries);
        output.WriteLine($"height={height} queries={search.Queries} cells={search.Candidates.Count}");
    }

    [Fact]
    public void TiltedWallBoundsIncludeInteriorAngularExtrema()
    {
        var transform = Transform3D.CreateRotationY(0.7) * Transform3D.CreateRotationX(0.3);
        var shift = Transform3D.CreateTranslation(new Vector3D(14, 8, -3));
        var host = new SdfTransformNode(new SdfTransformNode(new SdfCylinderNode(5, 20), transform), shift);
        var wall = SourceSurfaceExtractor.Extract(host).Descriptors.Single(d => d.Family == SurfacePatchFamily.Cylindrical);
        var field = SurfaceRestrictedFieldFactory.ForSourceAndOpposite(wall, new SdfSphereNode(6), "test");
        var patch = Assert.IsType<CylinderWallParameterization>(field.Parameterization);
        for (var i = 0; i < 8; i++)
        {
            var bounds = patch.Bounds(new(i / 8d, (i + 1) / 8d, 0.2, 0.6));
            for (var j = 0; j <= 100; j++)
            {
                var angle = double.Tau * (i + j / 100d) / 8;
                foreach (var z in new[] { -6d, 2d })
                {
                    var p = shift.Apply(transform.Apply(new Point3D(5 * double.Cos(angle), 5 * double.Sin(angle), z)));
                    Assert.InRange(p.X, bounds.Min.X - 1e-12, bounds.Max.X + 1e-12);
                    Assert.InRange(p.Y, bounds.Min.Y - 1e-12, bounds.Max.Y + 1e-12);
                    Assert.InRange(p.Z, bounds.Min.Z - 1e-12, bounds.Max.Z + 1e-12);
                }
            }
        }
    }

    [Fact]
    public void UnsupportedSourceAndInvalidIntervalAreDeferred()
    {
        var root = PlaneSphere(1);
        var sphere = SourceSurfaceExtractor.Extract(root.Right).Descriptors.Single();
        var field = SurfaceRestrictedFieldFactory.ForSubtractSource(root, sphere, SubtractOperandSide.Right);
        var unsupported = RestrictedFieldDiscovery.Discover(field);
        Assert.Equal("source-surface-unsupported:non-planar", unsupported.DeferredReason);
        Assert.False(unsupported.Complete);
        var invalid = RestrictedFieldDiscovery.Discover(Top(new(root.Left, new SdfSphereNode(double.NaN))));
        Assert.Equal("invalid-field-interval", invalid.DeferredReason);
        Assert.False(invalid.Complete);
    }

    [Fact]
    public void CoincidenceCanExhaustBudgetWithoutReportingClearance()
    {
        var field = Top(new(new SdfBoxNode(20, 20, 10), new SdfBoxNode(20, 20, 10)));
        var result = RestrictedFieldDiscovery.Discover(field, queryBudget: 51);
        Assert.False(result.Complete);
        Assert.Equal("interval-query-budget-exhausted", result.DeferredReason);
        Assert.Equal(51, result.Queries);
        Assert.Throws<InvalidOperationException>(() => result.SampleCandidates());
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4.99999)]
    [InlineData(5)]
    [InlineData(5.00001)]
    public void CrossDrillRetainsAnalyticBranchesOnBothWalls(double radius)
    {
        var root = new SdfSubtractNode(
            new SdfTransformNode(new SdfCylinderNode(5, 20), Transform3D.CreateRotationY(double.Pi / 2)),
            new SdfCylinderNode(radius, 30));
        var candidates = FacePatchCandidateGenerator.Generate(root).Candidates
            .Where(c => c.SourceSurface.Family == SurfacePatchFamily.Cylindrical).ToArray();
        var host = RetainedLoopTrimOracleIntegrator.Discover(root, candidates.Single(c => c.CandidateRole == "base-surface-candidate"));
        var tool = RetainedLoopTrimOracleIntegrator.Discover(root, candidates.Single(c => c.CandidateRole == "tool-surface-candidate"));
        Assert.True(host.Complete && tool.Complete);
        Assert.All(candidates, c => Assert.DoesNotContain(c.RetainedRegionLoops, l => l.OracleTrimStrongEvidence));
        var coarse = RestrictedFieldDiscovery.Discover(host.Field, 8, tolerance: Band);
        Assert.True(coarse.Complete);
        Assert.True(coarse.Queries < 4096);
        var coarseCells = Coverage(coarse);
        var hostCells = Coverage(host);
        var toolCells = Coverage(tool);
        // Independent solution of x²+y²=r², y²+z²=25. Parameterize the
        // smaller cylinder so the square root exists around its entire period.
        for (var i = 0; i < 8192; i++)
        {
            var angle = double.Tau * (i + 0.371) / 8192;
            var y = double.Min(5, radius) * double.Sin(angle);
            for (var sign = -1; sign <= 1; sign += 2)
            {
                var x = radius < 5 ? radius * double.Cos(angle) : sign * double.Sqrt(double.Max(0, radius * radius - y * y));
                var z = radius < 5 ? sign * double.Sqrt(double.Max(0, 25 - y * y)) : -5 * double.Cos(angle);
                var u = Turn(y, -z);
                Assert.True(coarseCells(u, (x + 10) / 20));
                Assert.True(hostCells(u, (x + 10) / 20));
                Assert.True(toolCells(Turn(y, x), (z + 15) / 30));
            }
        }
        Assert.True(coarseCells(0, (10 + radius) / 20) && coarseCells(1, (10 + radius) / 20));
        output.WriteLine($"R={radius} queries={coarse.Queries} cells={coarse.Candidates.Count} analytic=16384 missed=0");

        static double Turn(double y, double x) => (double.Atan2(y, x) + double.Tau) % double.Tau / double.Tau;
        static Func<double, double, bool> Coverage(RestrictedFieldDiscovery result)
        {
            var cells = result.Candidates.Select(c => (c.I, c.J)).ToHashSet();
            int Index(double t) => int.Min((int)(result.Divisions * t), result.Divisions - 1);
            return (u, v) => cells.Contains((Index(u), Index(v)));
        }
    }
}
