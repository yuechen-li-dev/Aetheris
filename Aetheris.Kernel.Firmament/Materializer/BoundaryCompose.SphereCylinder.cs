using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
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
