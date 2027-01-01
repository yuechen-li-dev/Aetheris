using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Surfacing;
using Xunit;

namespace Aetheris.Modules.Tests;

public sealed class PlaneTurnedSectionTests
{
    private static readonly SurfaceParameterDomain Wide = new(-1e3, 1e3, -1e3, 1e3);
    private static readonly Point3D Centre = new(3, -2, 5);

    private static (SurfaceGeometry Surface, SurfaceParameterDomain Domain, Func<double, double, Point3D> At) Make(string family, Random random)
    {
        var axis = Way(random); var x = Way(random);
        switch (family)
        {
            case "cone": var cone = new ConeSurface(Centre, axis, .1 + random.NextDouble(), x); return (SurfaceGeometry.FromCone(cone), new(0, double.Tau, .5, 12), cone.Evaluate);
            case "sphere": var ball = new SphereSurface(Centre, axis, 6, x); return (SurfaceGeometry.FromSphere(ball), new(0, double.Tau, -double.Pi / 2, double.Pi / 2), ball.Evaluate);
            case "band": var band = new SphereSurface(Centre, axis, 6, x); return (SurfaceGeometry.FromSphere(band), new(0, double.Tau, -.9, 1.1), band.Evaluate);
            default: var ring = new TorusSurface(Centre, axis, 6, 1 + 2 * random.NextDouble(), x); return (SurfaceGeometry.FromTorus(ring), new(0, double.Tau, 0, double.Tau), ring.Evaluate);
        }
    }
    private static Direction3D Way(Random random) => Direction3D.Create(new(random.NextDouble() - .5, random.NextDouble() - .5, random.NextDouble() - .5));

    // The expected curve is found without the intersector: walk a grid of the surface and bisect wherever it changes sides.
    [Theory]
    [InlineData("cone")]
    [InlineData("sphere")]
    [InlineData("band")]
    [InlineData("torus")]
    public void ThePlaneSectionIsComplete(string family)
    {
        var random = new Random(20270101); var answered = 0;
        for (var n = 0; n < 60; n++)
        {
            var (surface, domain, at) = Make(family, random);
            var plane = new PlaneSurface(Centre + Way(random).ToVector() * (8 * random.NextDouble()), Way(random), Way(random));
            var result = BoundedSurfaceIntersector.Intersect(new("cut", SurfaceGeometry.FromPlane(plane), Wide, "part", surface, domain, 1e-6, 1e-6));
            if (result.Classification is SurfaceIntersectionClassification.TangentContact or SurfaceIntersectionClassification.Ambiguous) continue;
            Assert.True(result.IsSuccess || result.Classification == SurfaceIntersectionClassification.NoIntersection, $"{family} {n}: {string.Join(",", result.Diagnostics)}");
            answered++;
            var traced = result.Branches.SelectMany(b => Enumerable.Range(0, 1501).Select(i => Evaluate(b.Curve3D, b.CurveDomain.Start + (b.CurveDomain.End - b.CurveDomain.Start) * i / 1500))).ToArray();
            double Side(double u, double v) => (at(u, v) - plane.Origin).Dot(plane.Normal.ToVector());
            Assert.All(traced, p => Assert.True(double.Abs((p - plane.Origin).Dot(plane.Normal.ToVector())) < 1e-6));
            const int grid = 40;
            for (var i = 0; i < grid; i++)
                for (var j = 0; j < grid; j++)
                {
                    var u = double.Tau * (i + .5) / grid; double V(int k) => domain.VMin + (domain.VMax - domain.VMin) * k / grid;
                    var (low, high) = (V(j), V(j + 1));
                    if (Side(u, low) * Side(u, high) >= 0) continue;
                    for (var k = 0; k < 50; k++) { var m = (low + high) / 2; if (Side(u, low) * Side(u, m) <= 0) high = m; else low = m; }
                    var q = at(u, low);
                    Assert.True(traced.Length > 0 && traced.Min(p => (p - q).Length) < .03, $"{family} {n}: a crossing at {q} is on no branch.");
                }
        }
        Assert.True(answered > 50);
    }

    [Theory]
    [InlineData(0, 0, 1, 1, "circle", 2)] // square to the axis, above the middle: inner and outer parallel
    [InlineData(1, 0, 0, 0, "circle", 2)] // through the axis: two tube circles
    [InlineData(1, 0, 0, 5, "section", 1)] // off the axis, cutting only the far side of the tube
    [InlineData(1, 0, 0, 2, "section", 2)]
    public void TorusSectionsAreNamedForWhatTheyAre(double x, double y, double z, double offset, string kind, int count)
    {
        var n = Direction3D.Create(new(x, y, z));
        var ring = SurfaceGeometry.FromTorus(new(Point3D.Origin, Direction3D.Create(new(0, 0, 1)), 6, 2, Direction3D.Create(new(1, 0, 0))));
        var plane = SurfaceGeometry.FromPlane(new(Point3D.Origin + n.ToVector() * offset, n, Direction3D.Create(new(y + z, x, 0))));
        foreach (var reverse in new[] { false, true })
        {
            SurfaceParameterDomain turn = new(0, double.Tau, 0, double.Tau);
            var result = BoundedSurfaceIntersector.Intersect(reverse ? new("r", ring, turn, "p", plane, Wide) : new("p", plane, Wide, "r", ring, turn));
            Assert.Equal(count, result.Branches.Count);
            Assert.All(result.Branches, b => Assert.Contains("|" + kind, b.StableId));
        }
    }

    [Fact]
    public void ContactsAndCutWindowsAreRefusedByName()
    {
        var up = Direction3D.Create(new(0, 0, 1)); var x = Direction3D.Create(new(1, 0, 0));
        var ring = SurfaceGeometry.FromTorus(new(Point3D.Origin, up, 6, 2, x)); SurfaceParameterDomain turn = new(0, double.Tau, 0, double.Tau);
        SurfaceIntersectionResult Cut(double height, SurfaceParameterDomain window) => BoundedSurfaceIntersector.Intersect(new("p", SurfaceGeometry.FromPlane(new(new(0, 0, height), up, x)), window, "r", ring, turn));
        Assert.Equal(SurfaceIntersectionClassification.TangentContact, Cut(2, Wide).Classification);
        Assert.Equal(SurfaceIntersectionClassification.NoIntersection, Cut(2.1, Wide).Classification);
        Assert.Equal(SurfaceIntersectionClassification.NoIntersection, Cut(1, new(20, 30, 20, 30)).Classification);
        Assert.Contains("surf-turned-window-crosses-section", Cut(1, new(0, 30, -30, 30)).Diagnostics);
        // A bitangent plane meets a torus in two circles that cross. Following either through the crossing would be a guess.
        var lean = double.Asin(2d / 6); var n = Direction3D.Create(new(double.Sin(lean), 0, double.Cos(lean)));
        Assert.Equal(SurfaceIntersectionClassification.TangentContact, BoundedSurfaceIntersector.Intersect(new("p", SurfaceGeometry.FromPlane(new(Point3D.Origin, n, Direction3D.Create(new(0, 1, 0)))), Wide, "r", ring, turn)).Classification);
        var cone = SurfaceGeometry.FromCone(new(Point3D.Origin, up, .5, x));
        Assert.Contains("surf-turned-through-apex", BoundedSurfaceIntersector.Intersect(new("p", SurfaceGeometry.FromPlane(new(Point3D.Origin, x, up)), Wide, "c", cone, new(0, double.Tau, 0, 5))).Diagnostics);
    }

    private static Point3D Evaluate(CurveGeometry c, double t) => c.Circle3?.Evaluate(t) ?? c.Ellipse3?.Evaluate(t) ?? c.Line3?.Evaluate(t) ?? c.BSpline3!.Value.Evaluate(t);
}
