using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanBoxWithInscribedCylinder(string name,
        string boxName, BoundaryBox box, string cylinderName, BoundaryCylinder cylinder)
    {
        var axis = cylinder.Axis.ToVector();
        var u = TransverseReference(cylinder.Axis).ToVector();
        var v = axis.Cross(u);
        var half = (box.Max - box.Min) * 0.5d;
        var offset = box.Min + half - cylinder.Origin;
        var middle = offset.Dot(axis);
        var lower = middle - HalfExtent(axis);
        var upper = middle + HalfExtent(axis);
        var radius = cylinder.Radius;
        var tolerance = radius * 1e-12d;
        if (!cylinder.IsFinite || (axis != XAxis.ToVector() && axis != -XAxis.ToVector()
                && axis != YAxis.ToVector() && axis != -YAxis.ToVector() && axis != Up.ToVector() && axis != -Up.ToVector())
            || (offset - axis * middle).Length > tolerance || double.Abs(HalfExtent(u) - radius) > tolerance
            || double.Abs(HalfExtent(v) - radius) > tolerance || cylinder.From >= lower - LinearTolerance
            || cylinder.To <= upper + LinearTolerance)
            return Fail("inscribed-cylinder-unsupported", "Use a finite cylinder centered on a box axis, inscribed against all four side faces and extending past both end planes.");

        Vector3D[] radials = [u, v, -u, -v];
        var reference = Direction3D.Create(u + v);
        var start = cylinder.Origin + axis * lower;
        var end = cylinder.Origin + axis * upper;
        var lowerRim = Rim("StartJunction", start);
        var upperRim = Rim("EndJunction", end);
        var lowerSides = BoxEnd(start, lowerRim);
        var upperSides = BoxEnd(end, upperRim);
        var lowerStubs = Rim("StartRim", cylinder.Origin + axis * cylinder.From);
        var upperStubs = Rim("EndRim", cylinder.Origin + axis * cylinder.To);
        var support = SurfaceGeometry.FromCylinder(new CylinderSurface(cylinder.Origin, cylinder.Axis, radius, reference));
        var patches = new List<BoundaryComposeFace>();
        var posts = lowerSides.Select((side, i) => LineEdge(side.Start.End, upperSides[i].Start.End)).ToArray();
        for (var i = 0; i < 4; i++)
        {
            var j = (i + 3) % 4;
            var outward = Direction3D.Create(radials[i]);
            var trace = boxName + "." + Side(radials[i]);
            var plane = SurfaceGeometry.FromPlane(new PlaneSurface(lowerRim[i].Start, outward, cylinder.Axis));
            patches.Add(new(Side(radials[i]), trace, plane, [], [lowerSides[i].Start.Forward, posts[i].Forward,
                upperSides[i].Start.Backward, upperSides[j].End.Backward, posts[j].Backward, lowerSides[j].End.Forward]));
        }
        CapCorners(start, lowerSides, lowerRim, -axis, reverse: true);
        CapCorners(end, upperSides, upperRim, axis, reverse: false);
        patches.Add(new("StartWall", cylinderName + ".Wall", support, [], Forward(lowerStubs), SecondTrim: Backward(lowerRim)));
        patches.Add(new("EndWall", cylinderName + ".Wall", support, [], Forward(upperRim), SecondTrim: Backward(upperStubs)));
        StubCap("Start", lowerStubs, -axis, Backward(lowerStubs));
        StubCap("End", upperStubs, axis, Forward(upperStubs));
        return KernelResult<BoundaryComposePlan>.Success(new(name, patches));

        double HalfExtent(Vector3D direction) => double.Abs(direction.X) * half.X
            + double.Abs(direction.Y) * half.Y + double.Abs(direction.Z) * half.Z;

        BoundaryEdge[] Rim(string label, Point3D center)
        {
            var circle = CurveGeometry.FromCircle(new Circle3Curve(center, cylinder.Axis, radius, reference));
            return radials.Select((radial, i) => new BoundaryEdge(name + "." + label + "." + (i + 1), circle,
                new((2d * i - 1d) * double.Pi / 4d, (2d * i + 1d) * double.Pi / 4d),
                center + radial * radius, center + radials[(i + 1) % 4] * radius)).ToArray();
        }

        (BoundaryEdge Start, BoundaryEdge End)[] BoxEnd(Point3D center, BoundaryEdge[] rim) =>
            rim.Select((edge, i) =>
            {
                // The end plate is four corners. Each contact splits a side
                // boundary edge, while the side face itself stays planar and whole.
                var corner = center + (radials[i] + radials[(i + 1) % 4]) * radius;
                return (LineEdge(edge.Start, corner), LineEdge(corner, edge.End));
            }).ToArray();

        void CapCorners(Point3D center, (BoundaryEdge Start, BoundaryEdge End)[] corners, BoundaryEdge[] rim,
            Vector3D outward, bool reverse)
        {
            var side = Side(outward);
            var trace = boxName + "." + side;
            var plane = SurfaceGeometry.FromPlane(new PlaneSurface(center, Direction3D.Create(outward), reference));
            for (var i = 0; i < 4; i++)
            {
                BoundaryUse[] loop = reverse ? [rim[i].Forward, corners[i].End.Backward, corners[i].Start.Backward]
                    : [corners[i].Start.Forward, corners[i].End.Forward, rim[i].Backward];
                patches.Add(new(side + ".Corner" + (i + 1), trace, plane, [], loop));
            }
        }

        void StubCap(string side, BoundaryEdge[] rim, Vector3D outward, BoundaryUse[] loop)
        {
            var trace = cylinderName + "." + side;
            var plane = SurfaceGeometry.FromPlane(new PlaneSurface(rim[0].Curve.Circle3!.Value.Center, Direction3D.Create(outward), reference));
            patches.Add(new("Stub" + side, trace, plane, [], loop));
        }

        static BoundaryUse[] Forward(BoundaryEdge[] edges) => edges.Select(edge => edge.Forward).ToArray();
        static BoundaryUse[] Backward(BoundaryEdge[] edges) => edges.Reverse().Select(edge => edge.Backward).ToArray();
        static string Side(Vector3D normal) => normal.X < 0d ? "Left" : normal.X > 0d ? "Right"
            : normal.Y < 0d ? "Front" : normal.Y > 0d ? "Back" : normal.Z < 0d ? "Bottom" : "Top";
    }
}
