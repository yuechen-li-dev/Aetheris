using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanRoundedCorner(string name, string sphereName, BoundarySphere ball,
        string firstName, BoundaryCylinder first, string secondName, BoundaryCylinder second)
    {
        var center = ball.Center;
        var radius = ball.Radius;
        if (Run(first) is not { } a || Run(second) is not { } b)
            return Fail("rounded-corner-guides-invalid", "Use two finite cylinders with the sphere's radius and one end centered on the sphere.");
        var cross = a.Axis.Cross(b.Axis);
        if (cross.Length <= 1e-12d)
            return Fail("rounded-corner-angle-invalid", "The cylinder axes must meet at a non-collinear angle.");
        var normal = Direction3D.Create(cross);
        var pole = normal.ToVector() * radius;
        var north = center + pole;
        var south = center - pole;
        var bisector = Direction3D.Create(a.Axis + b.Axis);
        var sine = bisector.ToVector().Cross(a.Axis).Length;
        var reach = radius * bisector.ToVector().Dot(a.Axis) / sine;
        if (double.Min(a.Length, b.Length) <= double.Max(radius, reach) + LinearTolerance)
            return Fail("rounded-corner-ends-too-close", "The remote caps must clear the sphere and the intersection of the cylinder walls.");

        // The inside junction is the half-ellipse in the angle bisector.
        // The other half of each cylinder ends on a great semicircle of the sphere.
        var ellipse = new Ellipse3Curve(center, Direction3D.Create(bisector.ToVector().Cross(normal.ToVector())),
            radius / sine, radius, bisector);
        var inner = new BoundaryEdge("InsideJunction", CurveGeometry.FromEllipse(ellipse),
            new(-double.Pi / 2d, double.Pi / 2d), south, north);
        var faces = new List<BoundaryComposeFace>();
        var rimA = AddRun(firstName, a, b.Axis, "First");
        var rimB = AddRun(secondName, b, a.Axis, "Second");
        faces.Add(new("Corner", sphereName, SurfaceGeometry.FromSphere(new SphereSurface(center, normal, radius, rimA.Reference)),
            [], [rimA.Use, rimB.Use]));
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));

        (Vector3D Axis, double Length, string Cap)? Run(BoundaryCylinder cylinder)
        {
            if (!cylinder.IsFinite || double.Abs(cylinder.Radius - radius) > LinearTolerance) return null;
            var axis = cylinder.Axis.ToVector();
            if ((cylinder.Origin + axis * cylinder.From - center).Length <= LinearTolerance)
                return (axis, cylinder.To - cylinder.From, "End");
            if ((cylinder.Origin + axis * cylinder.To - center).Length <= LinearTolerance)
                return (-axis, cylinder.To - cylinder.From, "Start");
            return null;
        }

        (BoundaryUse Use, Direction3D Reference) AddRun(string guide, (Vector3D Axis, double Length, string Cap) run,
            Vector3D other, string label)
        {
            var axis = Direction3D.Create(run.Axis);
            var inside = Direction3D.Create(other - run.Axis * other.Dot(run.Axis));
            var outside = Direction3D.Create(-inside.ToVector());
            var innerStartsNorth = run.Axis.Cross(inside.ToVector()).Dot(normal.ToVector()) < 0;
            var capCenter = center + run.Axis * run.Length;
            var capNorth = capCenter + pole;
            var capSouth = capCenter - pole;
            var northRail = LineEdge(north, capNorth);
            var southRail = LineEdge(south, capSouth);
            var outer = Semicircle(label + "SphereRim", center, outside, !innerStartsNorth, north, south);
            var innerCap = AddWall("Inside", inside, innerStartsNorth, innerStartsNorth ? inner.Backward : inner.Forward);
            var outerCap = AddWall("Outside", outside, !innerStartsNorth, outer.Forward);
            faces.Add(new(label + "Cap", guide + "." + run.Cap,
                SurfaceGeometry.FromPlane(new PlaneSurface(capCenter, axis, inside)), [], [innerCap.Forward, outerCap.Forward]));
            return (outer.Backward, outside);

            BoundaryEdge AddWall(string side, Direction3D radial, bool startsNorth, BoundaryUse start)
            {
                var cap = Semicircle(null, capCenter, radial, startsNorth, capNorth, capSouth);
                var from = startsNorth ? northRail : southRail;
                var to = startsNorth ? southRail : northRail;
                var trace = guide + ".Wall";
                var support = SurfaceGeometry.FromCylinder(new CylinderSurface(center, axis, radius, radial));
                faces.Add(new(label + side, trace, support, [], [start, to.Forward, cap.Backward, from.Backward]));
                return cap;
            }

            BoundaryEdge Semicircle(string? edge, Point3D origin, Direction3D reference, bool startsNorth,
                Point3D upper, Point3D lower) => new(edge, CurveGeometry.FromCircle(new Circle3Curve(origin, axis, radius, reference)),
                new(-double.Pi / 2d, double.Pi / 2d), startsNorth ? upper : lower, startsNorth ? lower : upper);
        }
    }
}
