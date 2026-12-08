using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    private static KernelResult<BoundaryComposePlan> PlanCrossedCylinders(string name, IReadOnlyList<BoundaryFaceRequest> faces,
        string trim, string firstName, BoundaryCylinder first, string secondName, BoundaryCylinder second)
    {
        var wallA = faces.FirstOrDefault(face => face.Trace == firstName + ".Wall" && face.Trim == trim
            && face.Operand == secondName && !face.Reverse);
        var wallB = faces.FirstOrDefault(face => face.Trace == secondName + ".Wall" && face.Trim == trim
            && face.Operand == firstName && !face.Reverse);
        if (wallA is null || wallB is null || wallA.Keep != wallB.Keep || wallA.Keep is not (BoundaryKeep.Inside or BoundaryKeep.Outside))
            return Fail("crossed-faces-invalid", "Trace both outward cylinder walls and use Inside on both or Outside on both.");
        var inside = wallA.Keep == BoundaryKeep.Inside;
        if (faces.Count != (inside ? 2 : 6))
            return Fail("crossed-faces-invalid", "Use both wall declarations for Inside. For Outside, include all four end caps.");

        var a = first.Axis.ToVector();
        var b = second.Axis.ToVector();
        if (ClosestCylinderAxes(first, second) is not { } closest)
            return Fail("crossed-support-unsupported", "Use two nonparallel cylinder axes.");
        var (stationA, stationB, center, secondCenter) = closest;
        var radius = first.Radius;
        var separation = (secondCenter - center).Length;
        if (separation > double.Abs(radius - second.Radius) + LinearTolerance
            && separation < radius + second.Radius - LinearTolerance)
            return PlanGrazingCylinders(name, faces, trim, firstName, first, secondName, second, wallA, wallB,
                center, secondCenter, stationA, stationB, separation, inside);
        if (radius != second.Radius || double.Abs(a.Dot(b)) > 1e-12
            || separation > LinearTolerance || !EndsClear(first, stationA) || !EndsClear(second, stationB))
            return PlanTangentCylinders(name, faces, trim, firstName, first, wallA, secondName, second, wallB, inside);

        var normal = Direction3D.Create(a.Cross(b)).ToVector();
        var north = center + normal * radius;
        var south = center - normal * radius;
        var arcs = new BoundaryEdge[2, 2];
        for (var i = 0; i < 2; i++)
        for (var j = 0; j < 2; j++)
        {
            // x² = y² on the intersection. The two ellipse planes meet at
            // both poles, so each of the four half-ellipses owns the same vertices.
            var midpointDirection = a * Sign(i) + b * Sign(j);
            var majorAxis = Direction3D.Create(-midpointDirection);
            var ellipse = new Ellipse3Curve(center, Direction3D.Create(majorAxis.ToVector().Cross(normal)),
                radius * double.Sqrt(2d), radius, majorAxis);
            arcs[i, j] = new(trim + "." + (i * 2 + j + 1), CurveGeometry.FromEllipse(ellipse),
                new(double.Pi / 2d, 3d * double.Pi / 2d), north, south);
        }

        var patches = new List<BoundaryComposeFace>();
        if (!AddCylinder(wallA, firstName, first, stationA, second.Axis, true)
            || !AddCylinder(wallB, secondName, second, stationB, first.Axis, false))
            return Fail("crossed-faces-invalid", "Trace each untrimmed cylinder Start and End cap exactly once.");
        return KernelResult<BoundaryComposePlan>.Success(new(name, patches));

        bool EndsClear(BoundaryCylinder cylinder, double station) => cylinder.IsFinite
            && cylinder.From < station - radius - LinearTolerance && cylinder.To > station + radius + LinearTolerance;

        bool AddCylinder(BoundaryFaceRequest wall, string cylinderName, BoundaryCylinder cylinder, double station,
            Direction3D otherAxis, bool firstCylinder)
        {
            var direction = cylinder.Axis.ToVector();
            BoundaryEdge Arc(int along, int around) => firstCylinder ? arcs[along, around] : arcs[around, along];
            SurfaceGeometry Support(int around) => SurfaceGeometry.FromCylinder(
                new CylinderSurface(center, cylinder.Axis, radius, Reference(around)));
            Direction3D Reference(int around) => Direction3D.Create(otherAxis.ToVector() * Sign(around));
            bool StartsNorth(int around) => direction.Cross(Reference(around).ToVector()).Dot(normal) < 0d;
            if (inside)
            {
                for (var around = 0; around < 2; around++)
                {
                    var northFirst = StartsNorth(around);
                    patches.Add(new(wall.Name + "." + (around + 1), wall.Trace, Support(around), [],
                        [FromPole(Arc(0, around), northFirst), FromPole(Arc(1, around), !northFirst)], AuthoredName: wall.Name));
                }
                return true;
            }

            for (var along = 0; along < 2; along++)
            {
                var atEnd = along == 1;
                var side = atEnd ? "End" : "Start";
                var capTrace = cylinderName + "." + side;
                var cap = faces.FirstOrDefault(face => face.Trace == capTrace && face.Trim is null
                    && face.Keep == BoundaryKeep.Whole && !face.Reverse);
                if (cap is null) return false;
                var capCenter = center + direction * ((atEnd ? cylinder.To : cylinder.From) - station);
                var capNorth = capCenter + normal * radius;
                var capSouth = capCenter - normal * radius;
                var northSeam = LineEdge(north, capNorth);
                var southSeam = LineEdge(south, capSouth);
                var capUses = new List<BoundaryUse>();
                for (var around = 0; around < 2; around++)
                {
                    var northFirst = StartsNorth(around);
                    var capCircle = new Circle3Curve(capCenter, cylinder.Axis, radius, Reference(around));
                    var capArc = new BoundaryEdge(null, CurveGeometry.FromCircle(capCircle),
                        new(-double.Pi / 2d, double.Pi / 2d), northFirst ? capNorth : capSouth, northFirst ? capSouth : capNorth);
                    var seamFirst = northFirst ? northSeam : southSeam;
                    var seamLast = northFirst ? southSeam : northSeam;
                    BoundaryUse[] strip =
                        [FromPole(Arc(along, around), northFirst), seamLast.Forward, capArc.Backward, seamFirst.Backward];
                    patches.Add(new(wall.Name + "." + side + "." + (around + 1), wall.Trace, Support(around), [],
                        atEnd ? strip : ReverseLoop(strip), AuthoredName: wall.Name));
                    capUses.Add(atEnd ? capArc.Forward : capArc.Backward);
                }
                var capNormal = atEnd ? cylinder.Axis : Direction3D.Create(-direction);
                var support = SurfaceGeometry.FromPlane(new PlaneSurface(capCenter, capNormal, otherAxis));
                patches.Add(new(cap.Name, cap.Trace, support, [], capUses));
            }
            return true;
        }

        static double Sign(int index) => index == 0 ? -1d : 1d;
        static BoundaryUse FromPole(BoundaryEdge edge, bool north) => north ? edge.Forward : edge.Backward;
        static BoundaryUse[] ReverseLoop(IEnumerable<BoundaryUse> loop) =>
            loop.Reverse().Select(use => new BoundaryUse(use.Edge, !use.Reversed)).ToArray();
    }

    private static (double FirstStation, double SecondStation, Point3D FirstFoot, Point3D SecondFoot)? ClosestCylinderAxes(
        BoundaryCylinder first, BoundaryCylinder second)
    {
        var a = first.Axis.ToVector();
        var b = second.Axis.ToVector();
        var cosine = a.Dot(b);
        var sineSquared = a.Cross(b).LengthSquared;
        if (sineSquared < 1e-8d) return null;
        var offset = second.Origin - first.Origin;
        var alongA = offset.Dot(a);
        var alongB = offset.Dot(b);
        var startA = (alongA - cosine * alongB) / sineSquared;
        var startB = (cosine * alongA - alongB) / sineSquared;
        return (startA, startB, first.Origin + a * startA, second.Origin + b * startB);
    }
}
