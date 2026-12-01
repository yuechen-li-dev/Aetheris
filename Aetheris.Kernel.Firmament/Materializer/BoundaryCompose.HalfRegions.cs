using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanOverlappingHalfSphere(string name, string trace, BoundarySphere sphere,
        string firstName, BoundaryPlane first, string secondName, BoundaryPlane second)
    {
        var center = sphere.Center;
        if (!CenteredRightAngle(center, sphere.Radius, first, second)) return HalfRegionsUnsupported();

        var a = first.Normal.ToVector();
        var b = second.Normal.ToVector();
        var poles = a.Cross(b);
        var axis = Direction3D.Create(poles);
        var north = center + poles * sphere.Radius;
        var south = center - poles * sphere.Radius;
        var diameter = LineEdge(north, south);
        var firstRim = HemisphereRim("First", -a, -b, south, north);
        var secondRim = HemisphereRim("Second", -b, -a, north, south);
        var support = SurfaceGeometry.FromSphere(new SphereSurface(center, axis, sphere.Radius, Direction3D.Create(a + b)));
        return KernelResult<BoundaryComposePlan>.Success(new(name,
        [
            new("Sphere", trace, support, [], [firstRim.Backward, secondRim.Backward]),
            Disk("FirstDisk", firstName, -a, -b, firstRim, diameter.Forward),
            Disk("SecondDisk", secondName, -b, -a, secondRim, diameter.Backward)
        ]));

        BoundaryEdge HemisphereRim(string side, Vector3D normal, Vector3D reference, Point3D from, Point3D to) =>
            new(name + "." + side + "Rim", CurveGeometry.FromCircle(new Circle3Curve(center,
                Direction3D.Create(normal), sphere.Radius, Direction3D.Create(reference))),
                new(-double.Pi / 2d, double.Pi / 2d), from, to);

        BoundaryComposeFace Disk(string face, string plane, Vector3D normal, Vector3D reference, BoundaryEdge rim, BoundaryUse closing) =>
            new(face, plane, SurfaceGeometry.FromPlane(new PlaneSurface(center, Direction3D.Create(normal), Direction3D.Create(reference))),
                [], [rim.Forward, closing]);
    }

    internal static KernelResult<BoundaryComposePlan> PlanOverlappingHalfTorus(string name, string trace, BoundaryTorus torus,
        string firstName, BoundaryPlane first, string secondName, BoundaryPlane second)
    {
        var center = torus.Center;
        if (!CenteredRightAngle(center, torus.MajorRadius + torus.MinorRadius, first, second)) return HalfRegionsUnsupported();

        if (double.Abs(second.Normal.ToVector().Dot(torus.Axis.ToVector())) > 1d - 1e-12d)
        {
            (first, second) = (second, first);
            (firstName, secondName) = (secondName, firstName);
        }
        if (first.Normal.ToVector().Cross(torus.Axis.ToVector()).Length > 1e-12d)
            return Fail("half-torus-planes-unsupported", "One plane must be perpendicular to the torus axis and the other must contain it.");
        var axis = first.Normal;
        var reference = second.Normal;
        var arm = axis.ToVector().Cross(reference.ToVector());
        var outerRadius = torus.MajorRadius + torus.MinorRadius;
        var innerRadius = torus.MajorRadius - torus.MinorRadius;
        var outerRight = Equator("OuterRight", outerRadius, 1d);
        var outerLeft = Equator("OuterLeft", outerRadius, -1d);
        var innerRight = Equator("InnerRight", innerRadius, 1d);
        var innerLeft = Equator("InnerLeft", innerRadius, -1d);
        var nearUpper = Meridian("NearUpper", arm, upper: true);
        var nearLower = Meridian("NearLower", arm, upper: false);
        var farUpper = Meridian("FarUpper", -arm, upper: true);
        var farLower = Meridian("FarLower", -arm, upper: false);
        var nearChord = LineEdge(outerRight.End, innerRight.End);
        var farChord = LineEdge(outerRight.Start, innerRight.Start);
        var upperRight = TorusSupport(torus, axis, reference);
        var upperLeft = TorusSupport(torus, axis, Direction3D.Create(-reference.ToVector()));
        var underside = SurfaceGeometry.FromPlane(new PlaneSurface(center, Direction3D.Create(-axis.ToVector()), reference));
        var inside = SurfaceGeometry.FromPlane(new PlaneSurface(center, Direction3D.Create(-reference.ToVector()), axis));
        return KernelResult<BoundaryComposePlan>.Success(new(name,
        [
            new("UpperRight", trace, upperRight, [], [outerRight.Forward, nearUpper.Forward, innerRight.Backward, farUpper.Backward]),
            new("UpperLeft", trace, upperLeft, [], [outerLeft.Forward, farUpper.Forward, innerLeft.Backward, nearUpper.Backward]),
            new("LowerRight", trace, upperRight, [], [innerRight.Forward, nearLower.Forward, outerRight.Backward, farLower.Backward]),
            new("HalfAnnulus", firstName, underside, [], [outerLeft.Backward, nearChord.Forward, innerLeft.Forward, farChord.Backward]),
            new("NearDisk", secondName, inside, [], [nearLower.Backward, nearChord.Backward]),
            new("FarDisk", secondName, inside, [], [farLower.Forward, farChord.Forward])
        ]));

        BoundaryEdge Equator(string edge, double radius, double side)
        {
            var radial = Direction3D.Create(reference.ToVector() * side);
            return new(name + "." + edge, CurveGeometry.FromCircle(new Circle3Curve(center, axis, radius, radial)),
                new(-double.Pi / 2d, double.Pi / 2d), center - arm * (radius * side), center + arm * (radius * side));
        }

        BoundaryEdge Meridian(string edge, Vector3D radial, bool upper)
        {
            var normal = Direction3D.Create(radial.Cross(axis.ToVector()));
            var circle = new Circle3Curve(center + radial * torus.MajorRadius, normal, torus.MinorRadius, Direction3D.Create(radial));
            var outer = center + radial * outerRadius;
            var inner = center + radial * innerRadius;
            return new(name + "." + edge, CurveGeometry.FromCircle(circle), upper ? new(0d, double.Pi) : new(double.Pi, double.Tau),
                upper ? outer : inner, upper ? inner : outer);
        }
    }

    private static bool CenteredRightAngle(Point3D center, double scale, BoundaryPlane first, BoundaryPlane second) =>
        double.Abs(first.Normal.ToVector().Dot(second.Normal.ToVector())) <= 1e-12d
        && double.Abs((center - first.Origin).Dot(first.Normal.ToVector())) <= 1e-12d * scale
        && double.Abs((center - second.Origin).Dot(second.Normal.ToVector())) <= 1e-12d * scale;

    private static KernelResult<BoundaryComposePlan> HalfRegionsUnsupported() =>
        Fail("half-region-planes-unsupported", "Both planes must pass through the center of the common support and meet at a right angle.");
}
