using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanBandedSphere(string name,
        string sphereName, BoundarySphere sphere, string cylinderName, BoundaryCylinder cylinder)
    {
        var axis = cylinder.Axis.ToVector();
        var offset = sphere.Center - cylinder.Origin;
        var station = offset.Dot(axis);
        var lowerOffset = cylinder.From - station;
        var upperOffset = cylinder.To - station;
        var tolerance = 1e-12 * cylinder.Radius;
        if (!cylinder.IsFinite || !double.IsFinite(station)
            || (offset - axis * station).Length > tolerance || sphere.Radius > cylinder.Radius
            || lowerOffset >= -LinearTolerance || upperOffset <= LinearTolerance)
            return Unsupported();

        var lowerRadius = CircleRadius(sphere.Radius, lowerOffset);
        var upperRadius = CircleRadius(sphere.Radius, upperOffset);
        if (!double.IsFinite(lowerRadius) || !double.IsFinite(upperRadius)
            || lowerRadius <= LinearTolerance || upperRadius <= LinearTolerance
            || cylinder.Radius - lowerRadius <= LinearTolerance || cylinder.Radius - upperRadius <= LinearTolerance)
            return Unsupported();

        var reference = TransverseReference(cylinder.Axis);
        var lowerCenter = cylinder.Origin + axis * cylinder.From;
        var upperCenter = cylinder.Origin + axis * cylinder.To;
        var lowerOuter = Rim("StartRim", lowerCenter, cylinder.Radius);
        var upperOuter = Rim("EndRim", upperCenter, cylinder.Radius);
        var lowerInner = Rim("StartJunction", lowerCenter, lowerRadius);
        var upperInner = Rim("EndJunction", upperCenter, upperRadius);
        var wall = CylinderWall(cylinderName, cylinder, reference, lowerOuter, upperOuter);
        var start = CylinderEndFace("Start", cylinderName, reference, atEnd: false, lowerOuter, lowerInner);
        var end = CylinderEndFace("End", cylinderName, reference, atEnd: true, upperOuter, upperInner);
        var lowerCap = SphericalFace(new("LowerCap", sphereName, lowerInner.Name, BoundaryKeep.Outside, cylinderName, false),
            sphere, lowerInner, positiveSide: false);
        var upperCap = SphericalFace(new("UpperCap", sphereName, upperInner.Name, BoundaryKeep.Outside, cylinderName, false),
            sphere, upperInner, positiveSide: true);
        return KernelResult<BoundaryComposePlan>.Success(new(name, [wall, start, end, lowerCap, upperCap]));

        BoundaryEdge Rim(string suffix, Point3D center, double radius) =>
            BoundaryEdge.Circle(name + "." + suffix, new Circle3Curve(center, cylinder.Axis, radius, reference));

        static KernelResult<BoundaryComposePlan> Unsupported() =>
            Fail("sphere-cylinder-band-unsupported",
                "Use a finite cylinder coaxial with the sphere and at least as wide. Its two end planes must cut the sphere on opposite sides of its center.");
    }

    internal static KernelResult<BoundaryComposePlan> PlanKnifeEdgeDish(string name,
        string cylinderName, BoundaryCylinder cylinder, string sphereName, BoundarySphere sphere)
    {
        var axis = cylinder.Axis.ToVector();
        var bottom = cylinder.Origin + axis * cylinder.From;
        var top = cylinder.Origin + axis * cylinder.To;
        var tolerance = 1e-12 * cylinder.Radius;
        if (!cylinder.IsFinite || (sphere.Center - top).Length > tolerance
            || double.Abs(sphere.Radius - cylinder.Radius) > tolerance
            || cylinder.To - cylinder.From <= sphere.Radius + LinearTolerance)
            return Fail("sphere-cylinder-dish-unsupported",
                "Center a sphere of the cylinder's radius on its end face and leave positive stock depth below the sphere.");

        var reference = TransverseReference(cylinder.Axis);
        var baseRim = BoundaryEdge.Circle(name + ".StartRim",
            new Circle3Curve(bottom, cylinder.Axis, cylinder.Radius, reference));
        var dishRim = BoundaryEdge.Circle(name + ".DishRim",
            new Circle3Curve(top, cylinder.Axis, cylinder.Radius, reference));
        var bowl = SphericalFace(new("Dish", sphereName, dishRim.Name, BoundaryKeep.Inside, cylinderName, true),
            sphere, dishRim, positiveSide: false);
        return KernelResult<BoundaryComposePlan>.Success(new(name,
        [
            CylinderWall(cylinderName, cylinder, reference, baseRim, dishRim),
            CylinderEndFace("Start", cylinderName, reference, atEnd: false, baseRim),
            bowl
        ]));
    }

    private static BoundaryComposeFace CylinderWall(string cylinderName, BoundaryCylinder cylinder,
        Direction3D reference, BoundaryEdge lower, BoundaryEdge upper) =>
        new("Wall", cylinderName + ".Wall",
            SurfaceGeometry.FromCylinder(new CylinderSurface(cylinder.Origin, cylinder.Axis, cylinder.Radius, reference)),
            [], [lower.Forward], SecondTrim: [upper.Backward]);

    private static BoundaryComposeFace CylinderEndFace(string name, string cylinderName, Direction3D reference,
        bool atEnd, BoundaryEdge outer, BoundaryEdge? inner = null)
    {
        var circle = outer.Curve.Circle3!.Value;
        var normal = atEnd ? circle.Normal : Direction3D.Create(-circle.Normal.ToVector());
        var support = SurfaceGeometry.FromPlane(new PlaneSurface(circle.Center, normal, reference));
        return new(name, cylinderName + (atEnd ? ".End" : ".Start"), support, [],
            [atEnd ? outer.Forward : outer.Backward],
            SecondTrim: inner is null ? null : [atEnd ? inner.Backward : inner.Forward]);
    }
}
