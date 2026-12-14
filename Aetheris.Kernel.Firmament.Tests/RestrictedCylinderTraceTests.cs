using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Diagnostics;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Surfacing;
using Xunit.Abstractions;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Surfacing")]
public sealed class RestrictedCylinderTraceTests(ITestOutputHelper output)
{
    private static readonly Direction3D X = Direction3D.Create(new Vector3D(1, 0, 0));
    private static readonly Direction3D Z = Direction3D.Create(new Vector3D(0, 0, 1));
    private static readonly SurfaceParameterDomain Full = new(0, double.Tau, -10, 10);

    private static SurfaceIntersectionRequest Request(double radius = 3) => new(
        "a", SurfaceGeometry.FromCylinder(new CylinderSurface(Point3D.Origin, X, 5, Z)), Full,
        "b", SurfaceGeometry.FromCylinder(new CylinderSurface(Point3D.Origin, Z, radius, X)), Full);

    private static SdfSubtractNode Pair(double radius, bool swap, Transform3D pose, double eccentricity = 0)
    {
        var a = new SdfTransformNode(new SdfTransformNode(new SdfCylinderNode(5, 20),
            Transform3D.CreateRotationY(double.Pi / 2)), pose);
        var b = new SdfTransformNode(new SdfCylinderNode(radius, 30),
            Transform3D.CreateTranslation(new Vector3D(0, eccentricity, 0)) * pose);
        return swap ? new(b, a) : new(a, b);
    }

    private static RestrictedFieldDiscovery Wall(SdfSubtractNode root, SubtractOperandSide side)
    {
        var node = side == SubtractOperandSide.Left ? root.Left : root.Right;
        var source = SourceSurfaceExtractor.Extract(node).Descriptors.Single(s => s.Family == SurfacePatchFamily.Cylindrical);
        return RestrictedFieldDiscovery.Discover(SurfaceRestrictedFieldFactory.ForSubtractSource(root, source, side), 8);
    }

    [Theory]
    [InlineData(3, false, false)]
    [InlineData(3, true, true)]
    [InlineData(4.99999, false, true)]
    [InlineData(5.00001, false, false)]
    [InlineData(1, true, true, -3.99999)]
    [InlineData(1.25, false, false, 2.5)]
    public void BothClosedCurvesLiftFromOriginalCharts(double radius, bool swap, bool moved, double eccentricity = 0)
    {
        var pose = moved ? Transform3D.CreateRotationX(0.41) * Transform3D.CreateRotationY(0.77)
            * Transform3D.CreateTranslation(new Vector3D(41, -26, 12)) : Transform3D.Identity;
        var root = Pair(radius, swap, pose, eccentricity);
        var a = Wall(root, SubtractOperandSide.Left);
        var b = Wall(root, SubtractOperandSide.Right);
        var result = RestrictedCylinderTrace.Trace(a, b);
        Assert.True(result.IsSuccess, string.Join(", ", result.Diagnostics));
        Assert.Equal(SurfaceIntersectionClassification.MultipleCurves, result.Classification);
        Assert.Null(result.SelectedBranch);
        Assert.Contains("cir-cylinder-trace-both-walls-checked", result.Diagnostics);
        Assert.Equal(2, result.Branches.Count);
        Assert.Equal(2, result.Branches.Select(x => x.Curve3D.CertifiedIntersection!.Authority.Branch).Distinct().Count());
        foreach (var branch in result.Branches)
        {
            var edge = branch.Curve3D.CertifiedIntersection!;
            var sign = edge.Authority.Branch == CylinderIntersectionBranch.PositiveCutterAxis ? 1 : -1;
            var domain = branch.CurveDomain;
            Assert.Equal(domain, branch.PcurveOnA.Domain);
            Assert.Equal(domain, branch.PcurveOnB.Domain);
            Assert.Equal(0, domain.Start);
            Assert.Equal(double.Tau, domain.End);
            Assert.True(edge.CertifiedDeviationBoundMm <= branch.Evidence.IntersectionTolerance);
            Assert.True(branch.Evidence.MaximumResidual <= branch.Evidence.PcurveTolerance);
            Assert.True((edge.Curve.Evaluate(0) - edge.Curve.Evaluate(double.Tau)).Length < 1e-10);
            var max3D = 0d;
            var maxLift = 0d;
            var large = double.Max(5, radius);
            var small = double.Min(5, radius);
            for (var i = 0; i <= 4096; i++)
            {
                var t = double.Tau * i / 4096;
                var point = branch.Curve3D.BSpline3!.Value.Evaluate(t);
                // Independently solve the two radial equations in the original frame.
                var side = small * double.Cos(t) - eccentricity;
                var height = small * double.Sin(t);
                var axial = sign * double.Sqrt(double.Max(0, large * large - side * side));
                var expected = radius < 5 ? new Point3D(height, -side, axial) : new Point3D(axial, side, height);
                max3D = double.Max(max3D, (point - pose.Apply(expected)).Length);
                maxLift = double.Max(maxLift, (point - Lift(a, branch.PcurveOnA.Evaluate(t))).Length);
                maxLift = double.Max(maxLift, (point - Lift(b, branch.PcurveOnB.Evaluate(t))).Length);
            }
            Assert.InRange(max3D, 0, edge.CertifiedDeviationBoundMm);
            Assert.InRange(maxLift, 0, branch.Evidence.PcurveTolerance);
            foreach (var uv in new[] { branch.PcurveOnA, branch.PcurveOnB })
            {
                var spline = uv.PolynomialCurve!.Value;
                Assert.All(spline.KnotMultiplicities.Skip(1).SkipLast(1), m => Assert.Equal(3, m));
                var isTool = (radius < 5) != swap ? uv == branch.PcurveOnB : uv == branch.PcurveOnA;
                Assert.Equal(isTool ? double.Tau : 0, uv.Evaluate(double.Tau).U - uv.Evaluate(0).U, 9);
            }
            output.WriteLine($"radius={radius} branch={sign} spans={edge.SegmentCount} max3D={max3D:R} maxLift={maxLift:R}");
        }

        static Point3D Lift(RestrictedFieldDiscovery search, SurfaceParameterPoint uv)
        {
            var wall = (CylinderWallParameterization)search.Field.Parameterization!;
            var turn = uv.U / double.Tau;
            return wall.Evaluate(turn - double.Floor(turn), uv.V / wall.Axis.Length);
        }
    }

    [Fact]
    public void ReadinessReportsBothTracesWithoutEmittingTopology()
    {
        var report = MaterializationReadinessAnalyzer.Analyze(Pair(3, false, Transform3D.Identity));
        var layer = report.LayerSummaries.Single(l => l.LayerName == "trim-oracle-evidence");
        Assert.Equal(2, layer.Counts["traced-cylinder-branches"]);
        Assert.False(report.TopologyEmissionImplemented);
        Assert.Contains("oracle-trim: cir-cylinder-trace-both-walls-checked", layer.Diagnostics);
    }

    [Fact]
    public void MissingDiscoveryEvidenceCannotPass()
    {
        var root = Pair(3, false, Transform3D.Identity);
        var a = Wall(root, SubtractOperandSide.Left);
        var b = Wall(root, SubtractOperandSide.Right);
        var incomplete = RestrictedCylinderTrace.Trace(a with { DeferredReason = "budget" }, b);
        Assert.Empty(incomplete.Branches);
        Assert.Contains("cir-cylinder-discovery-incomplete", incomplete.Diagnostics);
        var missing = RestrictedCylinderTrace.Trace(a, b with { Candidates = [] });
        Assert.Empty(missing.Branches);
        Assert.Contains("cir-cylinder-trace-outside-discovery", missing.Diagnostics);
    }

    [Fact]
    public void SingularOrUnresolvedRadiiStayDeferred()
    {
        var root = Pair(5, false, Transform3D.Identity);
        var result = RestrictedCylinderTrace.Trace(Wall(root, SubtractOperandSide.Left), Wall(root, SubtractOperandSide.Right));
        Assert.Equal(SurfaceIntersectionClassification.Unsupported, result.Classification);
        Assert.Empty(result.Branches);
        Assert.Contains("surf-cylinder-equal-or-unresolved-radii", result.Diagnostics);
        Assert.False(BoundedSurfaceIntersector.Intersect(Request(5 + 1e-8)).IsSuccess);
    }

    [Fact]
    public void WrappedSeedSelectsSameBranchAndOppositeSeedSwitches()
    {
        var r = Request();
        string? Select(double u) => BoundedSurfaceIntersector.Intersect(r with { SeedOnA = new(u, 3) }).SelectedBranch;
        Assert.EndsWith("PositiveCutterAxis", Select(0));
        Assert.Equal(Select(0), Select(double.Tau));
        Assert.EndsWith("NegativeCutterAxis", Select(double.Pi));
        Assert.Null(Select(double.Pi / 2));
    }

    [Fact]
    public void FiniteDomainsNeverSilentlyDropAPartialBranch()
    {
        var r = Request();
        var one = BoundedSurfaceIntersector.Intersect(r with { DomainB = Full with { VMin = 1 } });
        Assert.Equal(SurfaceIntersectionClassification.SingleCurve, one.Classification);
        Assert.EndsWith("PositiveCutterAxis", Assert.Single(one.Branches).StableId);
        var partial = BoundedSurfaceIntersector.Intersect(r with { DomainB = Full with { VMin = -4.5 } });
        Assert.Empty(partial.Branches);
        Assert.Contains("surf-cylinder-axial-trim-required", partial.Diagnostics);
        Assert.Equal(SurfaceIntersectionClassification.NoIntersection,
            BoundedSurfaceIntersector.Intersect(r with { DomainB = Full with { VMin = 6 } }).Classification);
        Assert.False(BoundedSurfaceIntersector.Intersect(r with { DomainA = Full with { UMax = 3 } }).IsSuccess);
    }

    [Fact]
    public void ObliqueAndSideBreakoutPairsAreDeferred()
    {
        var r = Request();
        var shifted = new CylinderSurface(new Point3D(0, 2.2, 0), Z, 3, X);
        var oblique = new CylinderSurface(Point3D.Origin, Direction3D.Create(new Vector3D(1, 0, 1)), 3, X);
        foreach (var support in new[] { shifted, oblique })
            Assert.Empty(BoundedSurfaceIntersector.Intersect(r with { SurfaceB = SurfaceGeometry.FromCylinder(support) }).Branches);
    }
}
