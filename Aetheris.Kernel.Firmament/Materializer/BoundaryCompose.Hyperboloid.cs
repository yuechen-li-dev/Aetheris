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
        var seam = new BoundaryEdge(null, directrix, domain, pole, rim.Start);
        var wall = SurfaceGeometry.FromSurfaceOfRevolution(new(directrix, guide.Center, guide.Axis, domain));
        var cap = SurfaceGeometry.FromPlane(new(rim.Curve.Circle3!.Value.Center, guide.Axis, reference));
        BoundaryUse[] wallTrim =
        [
            seam.Forward with { Pcurve = PcurveGeometry.Line(domain, new(double.Tau, 0d), new(double.Tau, domain.End)) },
            rim.Backward with { Pcurve = PcurveGeometry.Line(rim.Interval, new(0d, domain.End), new(double.Tau, domain.End)) },
            seam.Backward with { Pcurve = PcurveGeometry.Line(domain, new(0d, 0d), new(0d, domain.End)) }
        ];
        return KernelResult<BoundaryComposePlan>.Success(new(name,
            [new("Wall", trace, wall, [], wallTrim),
             new("Cap", planeName, cap, [], [rim.Forward])]));
    }
}
