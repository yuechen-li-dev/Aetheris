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


}
