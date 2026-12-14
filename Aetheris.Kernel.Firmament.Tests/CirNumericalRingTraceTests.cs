using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Firmament.Diagnostics;
using Aetheris.Kernel.Firmament.Execution;
using Xunit.Abstractions;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Surfacing")]
public sealed class CirNumericalRingTraceTests(ITestOutputHelper output)
{
    private static SdfSubtractNode Pair(double tilt, Vector3D center, double radius, Transform3D pose, double height = 24)
    {
        var place = Transform3D.CreateRotationY(tilt) * Transform3D.CreateTranslation(center);
        return new(new SdfTransformNode(new SdfTorusNode(6, 2), pose),
            new SdfTransformNode(new SdfTransformNode(new SdfCylinderNode(radius, height), place), pose));
    }

    private static RestrictedFieldDiscovery Search(SdfSubtractNode root, int depth = 8, int budget = 65536)
    {
        var wall = SourceSurfaceExtractor.Extract(root.Right).Descriptors.Single(s => s.Family == SurfacePatchFamily.Cylindrical);
        return RestrictedFieldDiscovery.Discover(SurfaceRestrictedFieldFactory.ForSubtractSource(root, wall, SubtractOperandSide.Right), depth, budget);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(4, false)]
    [InlineData(2, true)]
    [InlineData(4, true)]
    public void TiltedCylinderFindsAllRegularLoops(int count, bool moved)
    {
        var pose = moved ? Transform3D.CreateRotationX(.45) * Transform3D.CreateRotationZ(-.33) *
            Transform3D.CreateTranslation(new Vector3D(-5, 9, 2)) : Transform3D.Identity;
        var tilt = count == 2 ? .19 : double.Pi / 2 - .07;
        var center = count == 2 ? new Vector3D(6, .1, 0) : new Vector3D(0, .43, .1);
        var radius = count == 2 ? 1.2 : .82;
        var pair = Pair(tilt, center, radius, pose);
        var search = Search(pair);
        var trace = CirNumericalRingTrace.Trace(search);
        Assert.True(trace.IsSuccess, string.Join(", ", trace.Diagnostics));
        Assert.Equal(count, trace.Branches.Count);
        Assert.Contains("cir-ring-sampled-only", trace.Diagnostics);
        var worst = 0d;
        var lift = 0d;
        var inverse = pose.Inverse();
        // Independent windows from the two torus lobes. Evaluate the quartic
        // in the original frame, with no SDF tape or discovered brackets.
        double[] windows = count == 2 ? [-10, 0, 10] : [-10, -6, 0, 6, 10];
        var (sin, cos) = double.SinCos(tilt);
        for (var j = 0; j < count; j++)
        {
            var branch = trace.Branches[j];
            Assert.Null(branch.Curve3D.CertifiedIntersection);
            var curve = branch.Curve3D.BSpline3!.Value;
            Assert.True((curve.Evaluate(0) - curve.Evaluate(double.Tau)).Length < 1e-9);
            for (var i = 0; i < 4096; i++)
            {
                var t = (i + .367) * double.Tau / 4096;
                var (s, c) = double.SinCos(t);
                Point3D Wall(double v) => new(center.X + radius * c * cos + v * sin,
                    center.Y + radius * s, center.Z - radius * c * sin + v * cos);
                double Quartic(double v)
                {
                    var p = Wall(v);
                    var q = p.X * p.X + p.Y * p.Y;
                    return double.Pow(q + p.Z * p.Z + 32, 2) - 144 * q;
                }
                var (lo, hi) = (windows[j], windows[j + 1]);
                var sign = Quartic(lo) > 0;
                Assert.NotEqual(sign, Quartic(hi) > 0);
                for (var k = 0; k < 46; k++)
                {
                    var mid = (lo + hi) / 2;
                    if ((Quartic(mid) > 0) == sign) lo = mid;
                    else hi = mid;
                }
                var p = inverse.Apply(curve.Evaluate(t));
                worst = double.Max(worst, (p - Wall((lo + hi) / 2)).Length);
                var a = branch.PcurveOnA.Evaluate(t);
                Assert.Equal(t, a.U, 10);
                var b = branch.PcurveOnB.Evaluate(t);
                var rho = 6 + 2 * double.Cos(b.V);
                var q = new Point3D(rho * double.Cos(b.U), rho * double.Sin(b.U), 2 * double.Sin(b.V));
                lift = double.Max(lift, double.Max((p - q).Length, (p - Wall(a.V - 12)).Length));
            }
        }
        output.WriteLine($"loops={count} queries={search.Queries} cells={search.Candidates.Count} spans={string.Join(",", trace.Branches.Select(b => b.Curve3D.BSpline3!.Value.KnotValues.Count - 1))} edge={worst:R} lift={lift:R}");
        Assert.InRange(worst, 0, 1e-7);
        Assert.InRange(lift, 0, 1e-7);
    }

    [Theory]
    [InlineData(10, 4, "cir-ring-sampled-only")]
    [InlineData(11, 0, "cir-ring-unresolved-contact")]
    [InlineData(29, 0, "cir-ring-incomplete-turn")]
    [InlineData(30, 0, "cir-ring-interval-exclusion")]
    public void TiltTransitionDoesNotConfuseUnresolvedWithEmpty(int degrees, int expected, string diagnostic)
    {
        var root = Pair(double.Pi / 2 - degrees * double.Pi / 180, new(0, .43, .1), .82, Transform3D.Identity);
        var trace = CirNumericalRingTrace.Trace(Search(root));
        Assert.Equal(expected, trace.Branches.Count);
        Assert.Contains(diagnostic, trace.Diagnostics);
        Assert.Equal(degrees == 30, trace.Classification == Aetheris.Surfacing.SurfaceIntersectionClassification.NoIntersection);
    }

    [Fact]
    public void PeriodicDiscoverySeesTheLoopsEvenWhenTheAxialFitDefers()
    {
        // Independent closed wire counts from FreeCAD 1.0 Part.section, sampled
        // at integer degrees above the torus plane. No fitted curves as seeds.
        var tolerance = new ToleranceContext(1e-10, 1e-10);
        for (var degrees = 0; degrees <= 30; degrees++)
        {
            var root = Pair(double.Pi / 2 - degrees * double.Pi / 180, new(0, .43, .1), .82, Transform3D.Identity);
            var search = Search(root);
            Assert.True(search.Complete);
            var extraction = RestrictedFieldMarchingSquaresExtractor.Extract(search.SampleCandidates(),
                search.Field.Parameterization, tolerance);
            // Only identify the two copies of the cylindrical seam for counting.
            // These wrapped UV coordinates cannot be used as continuous pcurves.
            static SurfaceTrimContourPoint2D Wrap(SurfaceTrimContourPoint2D p) => p.U == 1 ? p with { U = 0 } : p;
            var wrapped = extraction with
            {
                Segments = extraction.Segments.Select(s => s with { A = Wrap(s.A), B = Wrap(s.B) }).ToArray()
            };
            var result = SurfaceTrimContourStitcher.Stitch(wrapped, tolerance);
            var expected = degrees switch { <= 10 => 4, <= 12 => 3, <= 27 => 2, <= 29 => 1, _ => 0 };
            Assert.True(result.ClosedLoopCount == expected && result.Chains.Count == expected,
                $"At {degrees} degrees expected {expected} loops, got {result.ClosedLoopCount} closed of {result.Chains.Count}.");
            Assert.False(result.ExactExportAvailable);
        }
    }

    [Fact]
    public void DiagnosticOnlyAndFailClosed()
    {
        var root = Pair(.19, new(6, .1, 0), 1.2, Transform3D.Identity);
        var report = MaterializationReadinessAnalyzer.Analyze(root);
        var layer = report.LayerSummaries.Single(l => l.LayerName == "trim-oracle-evidence");
        Assert.Equal(2, layer.Counts["sampled-ring-branches"]);
        Assert.False(report.TopologyEmissionImplemented);
        Assert.Empty(CirNumericalRingTrace.Trace(Search(root, budget: 1)).Branches);
        Assert.Empty(CirNumericalRingTrace.Trace(Search(root), maxSpans: 64).Branches);
        foreach (var pair in new[] {
            Pair(0, new(6, 0, 0), 2, Transform3D.Identity),
            Pair(0, new(7.5, 0, 0), 1, Transform3D.Identity),
            Pair(0, new(6, 0, 0), 1, Transform3D.Identity, 3.6)
        })
        {
            var failed = CirNumericalRingTrace.Trace(Search(pair));
            Assert.Empty(failed.Branches);
            Assert.False(failed.IsSuccess);
        }
    }
}
