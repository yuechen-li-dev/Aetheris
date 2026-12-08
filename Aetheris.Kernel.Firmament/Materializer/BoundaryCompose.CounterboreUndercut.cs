using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanCounterboreUndercut(string name, string stockName, BoundaryCylinder stock,
        string counterboreName, BoundaryCylinder counterbore, string shaftName, BoundaryCylinder shaft, string mouthName, BoundaryFrustum mouth)
    {
        var bottom = stock.Origin.Z + stock.From;
        var top = stock.Origin.Z + stock.To;
        var floor = counterbore.Origin.Z + counterbore.From;
        var holeBottom = shaft.Origin.Z + shaft.From;
        var throat = shaft.Origin.Z + shaft.To;
        var boreRadius = counterbore.Radius;
        var mouthRadius = mouth.TopRadius;
        var boreCenter = At(stock.Origin, floor);
        var mouthCenter = At(shaft.Origin, floor);
        var between = mouthCenter - boreCenter;
        var separation = between.Length;
        if (stock.Axis != Up || counterbore.Axis != Up || shaft.Axis != Up || mouth.Axis != Up
            || !stock.IsFinite || !counterbore.IsFinite || !shaft.IsFinite
            || (At(counterbore.Origin, floor) - boreCenter).Length > LinearTolerance
            || (At(mouth.Origin, floor) - mouthCenter).Length > LinearTolerance
            || counterbore.Origin.Z + counterbore.To < top - LinearTolerance
            || !(bottom + LinearTolerance < holeBottom && holeBottom + LinearTolerance < throat
                && throat + LinearTolerance < floor && floor + LinearTolerance < top)
            || double.Abs(mouth.Origin.Z + mouth.From - throat) > LinearTolerance
            || double.Abs(mouth.Origin.Z + mouth.To - floor) > LinearTolerance
            || double.Abs(mouth.BottomRadius - shaft.Radius) > LinearTolerance
            || mouthRadius <= shaft.Radius + LinearTolerance
            || separation <= double.Abs(boreRadius - mouthRadius) + LinearTolerance
            || separation >= boreRadius - LinearTolerance
            || double.Max(boreRadius, separation + mouthRadius) >= stock.Radius - LinearTolerance)
            return Fail("counterbore-undercut", "Use a concentric counterbore and a vertical blind shaft with a widening mouth flush to its floor, crossing the foot of the counterbore wall.");

        var x = Direction3D.Create(between);
        var y = Up.ToVector().Cross(x.ToVector());
        var along = 0.5d * (separation + (boreRadius - mouthRadius) / separation * (boreRadius + mouthRadius));
        var offset = CircleRadius(boreRadius, along);
        var high = boreCenter + x.ToVector() * along + y * offset;
        var low = boreCenter + x.ToVector() * along - y * offset;
        var a = double.Atan2(offset, along);
        var b = double.Atan2(offset, along - separation);
        var floorInsideMouth = Arc(boreCenter, boreRadius, -a, a, low, high);
        var floorOutsideMouth = Arc(boreCenter, boreRadius, a, double.Tau - a, high, low);
        var mouthOutsideFloor = Arc(mouthCenter, mouthRadius, -b, b, low, high);
        var mouthInsideFloor = Arc(mouthCenter, mouthRadius, b, double.Tau - b, high, low);
        var topOuter = Ring(At(boreCenter, top), stock.Radius);
        var bottomOuter = Ring(At(boreCenter, bottom), stock.Radius);
        var topInner = Ring(At(boreCenter, top), boreRadius);
        var shaftBottom = Ring(At(mouthCenter, holeBottom), shaft.Radius);
        var shaftTop = Ring(At(mouthCenter, throat), shaft.Radius);
        var cone = new ConeSurface(At(mouthCenter, throat), Up, shaft.Radius,
            double.Atan2(mouthRadius - shaft.Radius, floor - throat), x);
        return KernelResult<BoundaryComposePlan>.Success(new(name,
        [
            Flat("Bottom", stockName, bottomOuter.Start, false, [bottomOuter.Backward]),
            Flat("Top", stockName, topOuter.Start, true, [topOuter.Forward]) with { SecondTrim = [topInner.Backward] },
            new("StockWall", stockName, Cylinder(boreCenter, stock.Radius), [], [bottomOuter.Forward], SecondTrim: [topOuter.Backward]),
            new("CounterboreWall", counterboreName, Cylinder(boreCenter, boreRadius), [],
                [floorOutsideMouth.Backward, floorInsideMouth.Backward], ReverseSurface: true, SecondTrim: [topInner.Forward]),
            Flat("CounterboreFloor", counterboreName, boreCenter, true, [floorOutsideMouth.Forward, mouthInsideFloor.Backward]),
            Flat("UndercutCeiling", mouthName, mouthCenter, false, [floorInsideMouth.Forward, mouthOutsideFloor.Backward]),
            new("MouthWall", mouthName, SurfaceGeometry.FromCone(cone), [], [shaftTop.Backward], ReverseSurface: true,
                SecondTrim: [mouthOutsideFloor.Forward, mouthInsideFloor.Forward]),
            new("ShaftWall", shaftName, Cylinder(mouthCenter, shaft.Radius), [], [shaftBottom.Backward], ReverseSurface: true, SecondTrim: [shaftTop.Forward]),
            Flat("ShaftFloor", shaftName, shaftBottom.Start, true, [shaftBottom.Forward]),
        ]));

        static Point3D At(Point3D point, double z) => new(point.X, point.Y, z);
        SurfaceGeometry Cylinder(Point3D center, double radius) => SurfaceGeometry.FromCylinder(new CylinderSurface(center, Up, radius, x));
        BoundaryEdge Ring(Point3D center, double radius) => BoundaryEdge.Circle(null, new(center, Up, radius, x));
        BoundaryEdge Arc(Point3D center, double radius, double start, double end, Point3D p, Point3D q) =>
            new(null, CurveGeometry.FromCircle(new(center, Up, radius, x)), new(start, end), p, q);
        BoundaryComposeFace Flat(string label, string trace, Point3D origin, bool positive, BoundaryUse[] edges) =>
            new(label, trace, SurfaceGeometry.FromPlane(new PlaneSurface(origin, positive ? Up : Direction3D.Create(-Up.ToVector()), x)), [], edges);
    }
}
