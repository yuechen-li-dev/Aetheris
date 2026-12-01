using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct BoundaryParaboloid(Point3D Vertex, Direction3D Axis, double FocalLength, double Height)
{
    internal double RadiusAt(double height) => 2d * (double.Sqrt(FocalLength) * double.Sqrt(height));
}

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanParaboloidBelowPlane(string name,
        string paraboloidName, BoundaryParaboloid paraboloid, string planeName, BoundaryPlane plane)
    {
        var axis = paraboloid.Axis.ToVector();
        var height = (plane.Origin - paraboloid.Vertex).Dot(axis);
        if ((plane.Normal.ToVector() + axis).Length > 1e-12d || height > paraboloid.Height
            || !HasParaboloidPatch(paraboloid, height))
            return Fail("paraboloid-plane-unsupported", "Use a plane perpendicular to and facing back along the paraboloid axis. It must cut a positive-height tip at or below the cap.");

        var reference = TransverseReference(paraboloid.Axis);
        var rim = ParaboloidRim(name + ".Rim", paraboloid, reference, height);
        return KernelResult<BoundaryComposePlan>.Success(new(name,
            [ParaboloidWall(paraboloidName, paraboloid, height, rim), ParaboloidCap(planeName, rim)]));
    }

    internal static KernelResult<BoundaryComposePlan> PlanParaboloidAboveBox(string name,
        string paraboloidName, BoundaryParaboloid paraboloid, string boxName, BoundaryBox box)
    {
        var origin = paraboloid.Vertex;
        var exit = box.Max.Z - origin.Z;
        var radius = paraboloid.RadiusAt(exit);
        if (paraboloid.Axis != Up || origin.Z < box.Min.Z || exit <= LinearTolerance
            || paraboloid.Height - exit <= LinearTolerance || !HasParaboloidPatch(paraboloid, paraboloid.Height)
            || origin.X - radius <= box.Min.X + LinearTolerance || origin.X + radius >= box.Max.X - LinearTolerance
            || origin.Y - radius <= box.Min.Y + LinearTolerance || origin.Y + radius >= box.Max.Y - LinearTolerance)
            return Fail("paraboloid-box-unsupported", "Use an upward paraboloid with its vertex inside or on the bottom of the box. Its top opening must clear the box sides and its cap must stand above the box.");

        var lowerRim = ParaboloidRim(name + ".Junction", paraboloid, XAxis, exit);
        var upperRim = ParaboloidRim(name + ".Rim", paraboloid, XAxis, paraboloid.Height);
        var faces = BoxPerimeters(box).Select(side => PlanarBoxFace(side.Side, boxName + "." + side.Side,
            side.Perimeter, side.Side == "Top" ? lowerRim.Backward : null)).ToList();
        faces.Add(ParaboloidWall(paraboloidName, paraboloid, paraboloid.Height, upperRim, lowerRim));
        faces.Add(ParaboloidCap(paraboloidName + ".Top", upperRim));
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));
    }

    internal static KernelResult<BoundaryComposePlan> PlanParaboloidWithBall(string name,
        string paraboloidName, BoundaryParaboloid paraboloid, string sphereName, BoundarySphere sphere)
    {
        var height = paraboloid.Height;
        var axis = paraboloid.Axis.ToVector();
        var capCenter = paraboloid.Vertex + axis * height;
        var bottom = height - sphere.Radius;
        var minimumStation = sphere.Radius - 2d * paraboloid.FocalLength;
        // At a height s above the ball's bottom, the difference of the
        // squared section radii is 4*f*bottom + s*(4*f - 2*R + s).
        // If its minimum is in the interior, compare the square roots.
        if (!HasParaboloidPatch(paraboloid, height) || (sphere.Center - capCenter).Length > 1e-12d * sphere.Radius
            || bottom < 0d || minimumStation > 0d && paraboloid.RadiusAt(bottom) < minimumStation
            || paraboloid.RadiusAt(height) - sphere.Radius <= LinearTolerance)
            return Fail("paraboloid-ball-unsupported", "Center the ball at the paraboloid cap. Its lower hemisphere must fit inside the paraboloid, with room for a positive-width annulus at the cap.");

        var reference = TransverseReference(paraboloid.Axis);
        var outer = ParaboloidRim(name + ".Rim", paraboloid, reference, height);
        var inner = BoundaryEdge.Circle(name + ".Junction", new(capCenter, paraboloid.Axis, sphere.Radius, reference));
        var cap = SphericalFace(new("Hemisphere", sphereName, inner.Name, BoundaryKeep.Outside, paraboloidName, false),
            sphere, inner, positiveSide: true);
        return KernelResult<BoundaryComposePlan>.Success(new(name,
            [ParaboloidWall(paraboloidName, paraboloid, height, outer), ParaboloidCap(paraboloidName + ".Top", outer, inner), cap]));
    }

    internal static bool HasParaboloidPatch(BoundaryParaboloid paraboloid, double height)
    {
        var radius = paraboloid.RadiusAt(height);
        return height > LinearTolerance && radius > LinearTolerance
            && double.IsFinite(2d * (height + radius) + (paraboloid.Vertex - Point3D.Origin).Length);
    }

    private static BoundaryEdge ParaboloidRim(string name, BoundaryParaboloid paraboloid, Direction3D reference, double height) =>
        BoundaryEdge.Circle(name, new(paraboloid.Vertex + paraboloid.Axis.ToVector() * height,
            paraboloid.Axis, paraboloid.RadiusAt(height), reference));

    private static BoundaryComposeFace ParaboloidCap(string trace, BoundaryEdge outer, BoundaryEdge? inner = null)
    {
        var circle = outer.Curve.Circle3!.Value;
        return new("Cap", trace, SurfaceGeometry.FromPlane(new PlaneSurface(circle.Center, circle.Normal, circle.XAxis)),
            [], [outer.Forward], SecondTrim: inner is null ? null : [inner.Backward]);
    }

    private static BoundaryComposeFace ParaboloidWall(string trace, BoundaryParaboloid paraboloid,
        double height, BoundaryEdge outer, BoundaryEdge? inner = null)
    {
        var axis = paraboloid.Axis.ToVector();
        var circle = outer.Curve.Circle3!.Value;
        var x = circle.XAxis.ToVector();
        var y = circle.YAxis.ToVector();
        var radius = circle.Radius;
        double[] linearControls = [-radius, 0d, radius];
        double[] squareControls = [height, -height, height];
        // Bernstein controls for (u, v, (u²+v²)/(4f)). Both parameters are
        // lengths in the transverse plane, so the rim traces are exact UV circles.
        var net = linearControls.Select((u, i) => linearControls.Select((v, j) =>
            paraboloid.Vertex + x * u + y * v + axis * (squareControls[i] + squareControls[j])).ToArray()).ToArray();
        double[] knots = [-radius, radius];
        var support = SurfaceGeometry.FromBSplineSurfaceWithKnots(new(2, 2, net, "QUADRIC_SURF", false, false, false,
            [3, 3], [3, 3], knots, knots, "PIECEWISE_BEZIER_KNOTS"));
        return new("Paraboloid", trace, support, [], [Use(outer, reversed: true)], ReverseSurface: true,
            SecondTrim: inner is null ? null : [Use(inner, reversed: false)], SecondTrimIsHole: inner is not null);

        static BoundaryUse Use(BoundaryEdge rim, bool reversed)
        {
            var r = rim.Curve.Circle3!.Value.Radius;
            return new(rim, reversed, PcurveGeometry.Circle(rim.Interval, new(0d, 0d), r, r));
        }
    }
}
