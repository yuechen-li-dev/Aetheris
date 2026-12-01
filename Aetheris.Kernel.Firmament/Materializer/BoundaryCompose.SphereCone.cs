using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct BoundaryCone(Point3D Apex, Direction3D Axis, double Radius, double Height);

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanPinchedConeShell(string name,
        string outerName, BoundaryCone outer, string innerName, BoundaryCone inner)
    {
        var tolerance = 1e-12d * outer.Height;
        if ((outer.Apex - inner.Apex).Length > tolerance || (outer.Axis.ToVector() - inner.Axis.ToVector()).Length > 1e-12d
            || double.Abs(outer.Height - inner.Height) > tolerance || outer.Radius - inner.Radius <= LinearTolerance)
            return Fail("pinched-cone-unsupported", "Use coaxial cones with the same apex and base plane, and a positive-width base annulus.");

        var center = outer.Apex + outer.Axis.ToVector() * outer.Height;
        var reference = TransverseReference(outer.Axis);
        var exterior = Rim("Outer", outer.Radius);
        var interior = Rim("Inner", inner.Radius);
        var cap = SurfaceGeometry.FromPlane(new PlaneSurface(center, outer.Axis, reference));
        return KernelResult<BoundaryComposePlan>.Success(new(name,
        [
            Wall("OuterWall", outerName, exterior, reverse: false),
            Wall("InnerWall", innerName, interior, reverse: true),
            new("Base", outerName + ".Base", cap, [], [exterior.Forward], SecondTrim: [interior.Backward])
        ], Pinched: true));

        BoundaryEdge Rim(string suffix, double radius) => BoundaryEdge.Circle(name + "." + suffix, new(center, outer.Axis, radius, reference));

        BoundaryComposeFace Wall(string label, string trace, BoundaryEdge rim, bool reverse)
        {
            var surface = SurfaceGeometry.FromCone(new ConeSurface(outer.Apex, outer.Axis,
                double.Atan2(rim.Curve.Circle3!.Value.Radius, outer.Height), reference));
            var generator = LineEdge(outer.Apex, rim.Start);
            return new(label, trace + ".Wall", surface, [], [generator.Forward, new(rim, !reverse), generator.Backward], ReverseSurface: reverse);
        }
    }

    internal static KernelResult<BoundaryComposePlan> PlanTangentSphereCone(string name,
        string sphereName, BoundarySphere sphere, string coneName, BoundaryCone cone)
    {
        var axis = cone.Axis.ToVector();
        var fromApex = sphere.Center - cone.Apex;
        var sphereStation = fromApex.Dot(axis);
        var aboveRim = sphereStation - cone.Height;
        var slope = cone.Radius / cone.Height;
        var angle = double.Atan(slope);
        var rimRadius = double.Hypot(cone.Radius, aboveRim);
        var tolerance = 1e-12 * double.Max(cone.Height, double.Max(cone.Radius, sphere.Radius));

        // In an axial section the sphere meets the cone at a point on its base
        // rim. Perpendicularity of the sphere radius and the cone generator
        // selects the tangent join. It also puts the base disk inside the ball.
        if (!double.IsFinite(rimRadius) || aboveRim <= 0d || angle <= 0d || angle >= double.Pi / 2d
            || (fromApex - axis * sphereStation).Length > tolerance
            || double.Abs(aboveRim - cone.Radius * slope) > tolerance
            || double.Abs(rimRadius - sphere.Radius) > tolerance)
            return Fail("sphere-cone-tangency-unsupported",
                "Use a sphere centered on the cone axis beyond its base, tangent to the cone along the base rim.");

        var baseCenter = cone.Apex + axis * cone.Height;
        var reference = TransverseReference(cone.Axis);
        var rim = BoundaryEdge.Circle(name + ".Junction", new Circle3Curve(baseCenter, cone.Axis, cone.Radius, reference));
        var generatorLength = (rim.Start - cone.Apex).Length;
        if (!double.IsFinite(generatorLength) || generatorLength <= LinearTolerance)
            return Fail("cone-invalid", "The positioned cone must have a finite generator with distinct endpoints.");
        var generator = LineEdge(cone.Apex, rim.Start);
        var coneWall = new BoundaryComposeFace("ConeWall", coneName + ".Wall",
            SurfaceGeometry.FromCone(new ConeSurface(cone.Apex, cone.Axis, angle, reference)), [],
            Trim: [generator.Forward, rim.Backward, generator.Backward]);
        var cap = SphericalFace(new("SphereCap", sphereName, rim.Name, BoundaryKeep.Outside, coneName, false),
            sphere, rim, positiveSide: true);
        return KernelResult<BoundaryComposePlan>.Success(new(name, [coneWall, cap]));
    }
}
