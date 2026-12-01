using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanVillarceau(string name, string torusName, BoundaryTorus torus,
        string planeName, BoundaryPlane plane)
    {
        var major = torus.MajorRadius;
        var minor = torus.MinorRadius;
        var sine = minor / major;
        var cosine = double.Sqrt((1d - sine) * (1d + sine));
        var center = torus.Center;
        var normal = plane.Normal.ToVector();
        var z = torus.Axis.ToVector();
        if (normal.Dot(z) > 0d) z = -z;
        var axial = normal.Dot(z);
        var radial = normal - z * axial;
        if (double.Abs((plane.Origin - center).Dot(normal)) > 1e-12d * major || double.Abs(axial + cosine) > 1e-12d
            || double.Abs(radial.Length - sine) > 1e-12d || !Direction3D.TryCreate(radial, out var radialAxis))
            return Fail("villarceau-plane-unsupported", "Use a plane through the torus center with the sine of its tilt equal to minorRadius / majorRadius.");

        var x = radialAxis.ToVector();
        var y = Direction3D.Create(z.Cross(x));
        var axis = Direction3D.Create(z);
        var slope = Direction3D.Create(x * cosine + z * sine);
        var cutNormal = Direction3D.Create(slope.ToVector().Cross(y.ToVector()));
        var alpha = double.Atan2(sine, cosine);
        var start = center + slope.ToVector() * (major * cosine);
        var pinch = center - slope.ToVector() * (major * cosine);

        // The plane section factors into two circles with radius R and
        // centers ±r along the line where the cut meets the equatorial plane.
        var plus = new Circle3Curve(center + y.ToVector() * minor, cutNormal, major, slope);
        var minus = new Circle3Curve(center - y.ToVector() * minor, cutNormal, major, slope);
        var positiveOuter = Arc(name + ".PositiveOuter", plus, -alpha, double.Pi + alpha, start, pinch);
        var positiveInner = Arc(name + ".PositiveInner", minus, alpha, double.Pi - alpha, start, pinch);
        var negativeOuter = Arc(name + ".NegativeOuter", minus, double.Pi - alpha, double.Tau + alpha, pinch, start);
        var negativeInner = Arc(name + ".NegativeInner", plus, double.Pi + alpha, double.Tau - alpha, pinch, start);

        // Split the retained tube at a minor angle through the pinch. Its
        // two half circles separate the upper/lower chart on each side. The
        // meridian at the opposite contact is retained in its entirety.
        var splitV = 3d * double.Pi / 2d - alpha;
        var contactV = double.Pi / 2d + alpha;
        var latitude = new Circle3Curve(center - z * (minor * cosine), axis, major * cosine * cosine, radialAxis);
        var join = latitude.Evaluate(0d);
        var positiveJoin = Arc(null, latitude, 0d, double.Pi, join, pinch);
        var negativeJoin = Arc(null, latitude, double.Pi, double.Tau, pinch, join);
        var meridian = new Circle3Curve(center + x * major, Direction3D.Create(-y.ToVector()), minor, radialAxis);
        var shortMeridian = Arc(null, meridian, contactV, splitV, start, join);
        var longMeridian = Arc(null, meridian, splitV, contactV + double.Tau, join, start);

        var positiveTube = TorusSupport(torus, axis, y);
        var negativeTube = TorusSupport(torus, axis, Direction3D.Create(-y.ToVector()));
        var cutPlane = SurfaceGeometry.FromPlane(new PlaneSurface(center, cutNormal, slope));
        return KernelResult<BoundaryComposePlan>.Success(new(name,
        [
            new("PositiveCrescent", planeName, cutPlane, [], [positiveOuter.Forward, positiveInner.Backward]),
            new("NegativeCrescent", planeName, cutPlane, [], [negativeOuter.Forward, negativeInner.Backward]),
            new("PositiveOuterTube", torusName, positiveTube, [], [positiveOuter.Backward, longMeridian.Backward, positiveJoin.Forward]),
            new("PositiveInnerTube", torusName, positiveTube, [], [positiveInner.Forward, positiveJoin.Backward, shortMeridian.Backward]),
            new("NegativeOuterTube", torusName, negativeTube, [], [negativeOuter.Backward, negativeJoin.Forward, longMeridian.Forward]),
            new("NegativeInnerTube", torusName, negativeTube, [], [negativeInner.Forward, shortMeridian.Forward, negativeJoin.Backward])
        ], Pinched: true));

        static BoundaryEdge Arc(string? name, Circle3Curve circle, double from, double to, Point3D start, Point3D end) =>
            new(name, CurveGeometry.FromCircle(circle), new(from, to), start, end);
    }
}
