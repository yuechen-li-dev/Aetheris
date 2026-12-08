using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct BoundaryHyperboloid(Point3D Center, Direction3D Axis,
    double AxialSemiAxis, double RadialSemiAxis, double Height);

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanHyperboloidBelowPlane(string name, string trace,
        BoundaryHyperboloid guide, string planeName, BoundaryPlane plane)
    {
        var axis = guide.Axis.ToVector();
        var pole = guide.Center + axis * guide.AxialSemiAxis;
        var height = (plane.Origin - pole).Dot(axis);
        if ((plane.Normal.ToVector() + axis).Length > 1e-12d || height <= LinearTolerance
            || height - guide.Height > LinearTolerance)
            return Fail("hyperboloid-plane-unsupported",
                "Give the hyperboloid a perpendicular cap plane facing the pole, above the pole and within the guide height.");

        var ratio = height / guide.AxialSemiAxis;
        var scaledRadius = double.Sqrt(ratio) * double.Sqrt(2d + ratio);
        var radius = guide.RadialSemiAxis * scaledRadius;
        var end = double.Asinh(scaledRadius);
        if (!double.IsFinite(radius) || radius <= LinearTolerance || end > 700d)
            return Fail("hyperboloid-radius-invalid", "The hyperboloid cap requires a finite positive rim.");
        var reference = TransverseReference(guide.Axis);
        var meridian = new Hyperbola3Curve(guide.Center, Direction3D.Create(axis.Cross(reference.ToVector())),
            guide.Axis, guide.AxialSemiAxis, guide.RadialSemiAxis, HyperbolaBranch.PositiveAxisU);
        var domain = new ParameterInterval(0d, end);
        var rim = BoundaryEdge.Circle(name + ".Rim", new(pole + axis * height, guide.Axis, radius, reference));
        var directrix = CurveGeometry.FromHyperbola(meridian);
        return KernelResult<BoundaryComposePlan>.Success(PlanRevolvedTip(name, trace, planeName,
            new(directrix, guide.Center, guide.Axis, domain), domain, pole, rim, sameSense: true));
    }

    internal static BoundaryComposePlan PlanRevolvedTip(string name, string trace, string capTrace,
        SurfaceOfRevolutionSurface surface, ParameterInterval domain, Point3D pole, BoundaryEdge rim, bool sameSense)
    {
        var circle = rim.Curve.Circle3!.Value;
        var directrix = surface.Directrix;
        var seam = new BoundaryEdge(null, directrix, domain, pole, rim.Start);
        var wall = SurfaceGeometry.FromSurfaceOfRevolution(surface);
        var cap = SurfaceGeometry.FromPlane(new(circle.Center,
            sameSense ? circle.Normal : Direction3D.Create(-circle.Normal.ToVector()), circle.XAxis));
        BoundaryUse[] wallTrim =
        [
            seam.Forward with { Pcurve = PcurveGeometry.Line(domain, new(double.Tau, domain.Start), new(double.Tau, domain.End)) },
            rim.Backward with { Pcurve = PcurveGeometry.Line(rim.Interval, new(0d, domain.End), new(double.Tau, domain.End)) },
            seam.Backward with { Pcurve = PcurveGeometry.Line(domain, new(0d, domain.Start), new(0d, domain.End)) }
        ];
        if (!sameSense)
            wallTrim = wallTrim.Reverse().Select(use => use with { Reversed = !use.Reversed }).ToArray();
        return new(name, [new("Wall", trace, wall, [], wallTrim, ReverseSurface: !sameSense),
            new("Cap", capTrace, cap, [], [sameSense ? rim.Forward : rim.Backward])]);
    }
}
