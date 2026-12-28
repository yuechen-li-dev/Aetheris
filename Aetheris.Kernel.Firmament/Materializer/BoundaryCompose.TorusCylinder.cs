using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct BoundaryTorus(Point3D Center, Direction3D Axis, double MajorRadius, double MinorRadius);

internal static partial class BoundaryComposePlanner
{
    private static SurfaceGeometry TorusSupport(BoundaryTorus torus, Direction3D axis, Direction3D reference) =>
        SurfaceGeometry.FromTorus(new TorusSurface(torus.Center, axis, torus.MajorRadius, torus.MinorRadius, reference));

    private static BoundaryComposeFace TorusTube(string name, string trace, SurfaceGeometry tube, BoundaryEdge first, BoundaryEdge second) =>
        new(name, trace, tube, [], [first.Forward], SecondTrim: [second.Backward]);
}
