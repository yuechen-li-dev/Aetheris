using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanHornTorus(string name, string trace, BoundaryTorus horn)
    {
        var axis = horn.Axis.ToVector();
        var reference = TransverseReference(horn.Axis);
        var radial = reference.ToVector();
        var rim = new Circle3Curve(horn.Center, horn.Axis, 2d * horn.MajorRadius, reference);
        var support = SurfaceGeometry.FromTorus(new(horn.Center, horn.Axis, horn.MajorRadius, horn.MinorRadius, reference));
        var opposite = horn.Center - radial * rim.Radius;
        var start = horn.Center + radial * rim.Radius;
        var rims = new[]
        {
            new BoundaryEdge(null, CurveGeometry.FromCircle(rim), new(0d, double.Pi), start, opposite),
            new BoundaryEdge(null, CurveGeometry.FromCircle(rim), new(double.Pi, double.Tau), opposite, start)
        };
        var upper = new[] { Meridian(radial, true, start), Meridian(-radial, true, opposite) };
        var lower = new[] { Meridian(radial, false, start), Meridian(-radial, false, opposite) };
        var faces = new List<BoundaryComposeFace>();
        for (var half = 0; half < 2; half++)
        {
            var next = 1 - half;
            var u0 = half * double.Pi;
            var u1 = (half + 1) * double.Pi;
            var ring = rims[half];
            faces.Add(new(name + $".Upper[{half}]", trace, support, [],
                [RimUv(ring.Forward), Along(upper[next].Forward, u1), Along(upper[half].Backward, u0)]));
            faces.Add(new(name + $".Lower[{half}]", trace, support, [],
                [Along(lower[half].Backward, u0), Along(lower[next].Forward, u1), RimUv(ring.Backward)]));
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces, Pinched: true));

        BoundaryEdge Meridian(Vector3D direction, bool north, Point3D equator)
        {
            var circle = new Circle3Curve(horn.Center + direction * horn.MajorRadius,
                Direction3D.Create(direction.Cross(axis)), horn.MinorRadius, Direction3D.Create(direction));
            return north
                ? new(null, CurveGeometry.FromCircle(circle), new(0d, double.Pi), equator, horn.Center)
                : new(null, CurveGeometry.FromCircle(circle), new(-double.Pi, 0d), horn.Center, equator);
        }

        static BoundaryUse Along(BoundaryUse use, double u) => use with
        {
            Pcurve = PcurveGeometry.Line(use.Edge.Interval, new(u, use.Edge.Interval.Start), new(u, use.Edge.Interval.End))
        };
        static BoundaryUse RimUv(BoundaryUse use) => use with
        {
            Pcurve = PcurveGeometry.Line(use.Edge.Interval, new(use.Edge.Interval.Start, 0d), new(use.Edge.Interval.End, 0d))
        };
    }
}
