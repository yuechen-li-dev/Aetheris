using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Surfacing;
using Xunit;

namespace Aetheris.Modules.Tests;

public class PlaneSectionTests
{
    private static Direction3D D(double x, double y, double z) => Direction3D.Create(new Vector3D(x,y,z));
    private static readonly CylinderSurface Cylinder = new(new(0,0,0), D(0,0,1), 5, D(1,0,0));
    private static readonly SurfaceParameterDomain Wide = new(-20,20,-20,20);

    [Theory]
    [InlineData(0, 0, -1, 2, 8, 1)]
    [InlineData(0, 0, 1, 2, 8, 1)]
    [InlineData(3, 4, 5, 0, 8, 1)]
    [InlineData(1, 0, 1, 0, 2, 2)]
    [InlineData(1, 0, 0, 2, 8, 2)]
    [InlineData(1, 0, 0, 4.99999, 8, 2)]
    [InlineData(1, 0, 0, 5.00001, 8, 0)]
    public void BothTracesLiftAcrossTheEntireClippedSection(double x, double y, double z, double offset, double extent, int count)
    {
        var plane = new PlaneSurface(new(offset,0,offset), D(x,y,z), D(0,1,0));
        var trim = new SurfaceParameterDomain(0, double.Tau, -extent, extent);
        foreach (var reverse in new[] { false, true })
        {
            var a = SurfaceGeometry.FromPlane(plane);
            var b = SurfaceGeometry.FromCylinder(Cylinder);
            var result = BoundedSurfaceIntersector.Intersect(reverse
                ? new("tube", b, trim, "cut", a, Wide) : new("cut", a, Wide, "tube", b, trim));
            Assert.Equal(count, result.Branches.Count);
            if (count == 0) Assert.Equal(SurfaceIntersectionClassification.NoIntersection, result.Classification);
            foreach (var branch in result.Branches)
            for (int i = 0; i <= 256; ++i)
            {
                var t = branch.CurveDomain.Start + (branch.CurveDomain.End - branch.CurveDomain.Start) * i / 256;
                var uv = (reverse ? branch.PcurveOnB : branch.PcurveOnA).Evaluate(t);
                var st = (reverse ? branch.PcurveOnA : branch.PcurveOnB).Evaluate(t);
                var point = branch.Curve3D.Line3?.Evaluate(t) ?? branch.Curve3D.Circle3?.Evaluate(t) ?? branch.Curve3D.Ellipse3!.Value.Evaluate(t);
                Assert.InRange((point - plane.Evaluate(uv.U, uv.V)).Length, 0, 1e-7);
                Assert.InRange((point - Cylinder.Evaluate(st.U, st.V)).Length, 0, 1e-7);
                Assert.InRange(st.U, -1e-10, double.Tau + 1e-10);
                Assert.InRange(st.V, -extent - 1e-9, extent + 1e-9);
                if ((i == 0 || i == 256) && count == 2)
                    Assert.Equal(extent, Math.Abs(point.Z), 8);
            }
        }
    }

    [Fact]
    public void TangencyIsNotACutAndRespectsThePlaneWindow()
    {
        var p = new PlaneSurface(new(5,0,0), D(1,0,0), D(0,1,0));
        SurfaceIntersectionClassification Check(SurfaceParameterDomain window) =>
            BoundedSurfaceIntersector.Intersect(new("cut", SurfaceGeometry.FromPlane(p), window,
                "tube", SurfaceGeometry.FromCylinder(Cylinder), new(0,double.Tau,-5,5))).Classification;
        Assert.Equal(SurfaceIntersectionClassification.TangentContact, Check(Wide));
        Assert.Equal(SurfaceIntersectionClassification.NoIntersection, Check(new(2,4,-5,5)));
    }

    [Fact]
    public void PlaneLineStopsAtTheIntersectionOfBothWindows()
    {
        var a = SurfaceGeometry.FromPlane(new PlaneSurface(new(0,0,0), D(0,0,1), D(1,0,0)));
        var b = SurfaceGeometry.FromPlane(new PlaneSurface(new(0,0,0), D(0,1,0), D(1,0,0)));
        var section = BoundedSurfaceIntersector.Intersect(new("a", a, new(-5,3,-1,1), "b", b, new(-1,6,-2,2)));
        var line = Assert.Single(section.Branches);
        var ends = new[] { line.CurveDomain.Start, line.CurveDomain.End }.Select(t => line.Curve3D.Line3!.Value.Evaluate(t).X);
        Assert.Equal(new[] { -1d, 3d }, ends.Order());
    }

    [Fact]
    public void CurvedSplineBoundaryLiftsBetweenTheOldPolylineSamples()
    {
        var patch = new BSplineSurfaceWithKnots(1,2,
            [[new(0,0,0), new(2,5,0), new(4,0,0)], [new(0,0,1), new(2,5,1), new(4,0,1)]],
            "UNSPECIFIED", false, false, false, [2,2], [3,3], [0,1], [0,1], "UNSPECIFIED");
        var a = SurfaceGeometry.FromPlane(new PlaneSurface(new(0,0,0), D(0,0,1), D(1,0,0)));
        var section = BoundedSurfaceIntersector.Intersect(new("a", a, Wide, "b", SurfaceGeometry.FromBSplineSurfaceWithKnots(patch), new(0,1,0,1)));
        var curve = Assert.Single(section.Branches);
        var reversed = BoundedSurfaceIntersector.Intersect(new("b", SurfaceGeometry.FromBSplineSurfaceWithKnots(patch),
            new(0,1,0,1), "a", a, Wide));
        var inverse = Assert.Single(reversed.Branches);
        for (int i = 0; i < 64; ++i)
        {
            var t = (i + .5) / 64;
            var uv = curve.PcurveOnA.Evaluate(t);
            var st = curve.PcurveOnB.Evaluate(t);
            Assert.Equal(uv, inverse.PcurveOnB.Evaluate(t));
            Assert.Equal(st, inverse.PcurveOnA.Evaluate(t));
            Assert.InRange((patch.Evaluate(st.U, st.V) - a.Plane!.Value.Evaluate(uv.U,uv.V)).Length, 0, 1e-10);
        }
    }

    [Fact]
    public void TouchingTheTrimAtOnePointDoesNotAdmitTheEntireCircle()
    {
        var p = new PlaneSurface(new(0,0,0), D(0,0,1), D(1,0,0));
        var result = BoundedSurfaceIntersector.Intersect(new("cut", SurfaceGeometry.FromPlane(p), new(-6,-5,-6,6),
            "tube", SurfaceGeometry.FromCylinder(Cylinder), new(0,double.Tau,-5,5)));
        Assert.Empty(result.Branches);
    }

    [Theory]
    [InlineData(4.99999999)]
    [InlineData(5.00000001)]
    public void UncertainGeneratorDoesNotBecomeACrossingOrExactTangency(double offset)
    {
        var p = new PlaneSurface(new(offset,0,0), D(1,0,0), D(0,1,0));
        var result = BoundedSurfaceIntersector.Intersect(new("cut", SurfaceGeometry.FromPlane(p), Wide,
            "tube", SurfaceGeometry.FromCylinder(Cylinder), new(0,double.Tau,-5,5), 1e-7, 1e-7));
        Assert.Equal(SurfaceIntersectionClassification.Ambiguous, result.Classification);
        Assert.Empty(result.Branches);
    }

    [Fact]
    public void PlaneWindowClipsTheCircularTrace()
    {
        var p = new PlaneSurface(new(0,0,0), D(0,0,1), D(1,0,0));
        var result = BoundedSurfaceIntersector.Intersect(new("cut", SurfaceGeometry.FromPlane(p), new(-3,3,-6,6),
            "tube", SurfaceGeometry.FromCylinder(Cylinder), new(0,double.Tau,-5,5)));
        Assert.Equal(2, result.Branches.Count);
        foreach (var b in result.Branches)
        foreach (var t in new[] { b.CurveDomain.Start, b.CurveDomain.End })
            Assert.Equal(3, Math.Abs(b.Curve3D.Circle3!.Value.Evaluate(t).X), 9);
    }
}
