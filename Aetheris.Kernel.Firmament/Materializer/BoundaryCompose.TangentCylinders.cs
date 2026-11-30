using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    private static KernelResult<BoundaryComposePlan> PlanTangentCylinders(string name,
        IReadOnlyList<BoundaryFaceRequest> faces, string trim,
        string mainName, BoundaryCylinder main, BoundaryFaceRequest mainWall,
        string branchName, BoundaryCylinder branch, BoundaryFaceRequest branchWall, bool inside)
    {
        if (main.Radius < branch.Radius)
        {
            (mainName, branchName) = (branchName, mainName);
            (main, branch) = (branch, main);
            (mainWall, branchWall) = (branchWall, mainWall);
        }

        var x = main.Axis.ToVector();
        var y = branch.Axis.ToVector();
        var offset = branch.Origin - main.Origin;
        var mainStation = offset.Dot(x);
        var branchStation = -offset.Dot(y);
        var center = main.Origin + x * mainStation;
        var separation = branch.Origin + y * branchStation - center;
        var radius = main.Radius;
        var branchRadius = branch.Radius;
        var gap = radius - branchRadius;
        var crownTolerance = 1e-13 * radius;
        if (gap <= LinearTolerance || double.Abs(x.Dot(y)) > 1e-12
            || double.Abs(separation.Length - gap) > crownTolerance
            || !EndsClear(main, mainStation, branchRadius) || !EndsClear(branch, branchStation, radius))
            return Fail("crossed-support-unsupported",
                "Use finite perpendicular cylinders with ends clear of the crossing. This construction admits equal radii with intersecting axes or unequal radii with a shared crown.");

        // Use the offset to select which crown the cylinders share. The cross
        // product supplies the common normal independently of axis placement.
        var cross = x.Cross(y);
        var handedness = separation.Dot(cross) > 0d ? 1d : -1d;
        var up = Direction3D.Create(cross * handedness).ToVector();
        var crown = center + up * radius;
        var branchCenter = center + up * gap;
        var footHeight = radius - 2d * branchRadius;
        var footWidth = 2d * double.Sqrt(branchRadius * gap);
        Point3D[] feet =
        [
            center - y * footWidth + up * footHeight,
            center + y * footWidth + up * footHeight
        ];
        var spanCount = TangentTrimSpanCount(radius, branchRadius);
        if (spanCount > 1024)
            return Fail("crossed-trim-unsupported", "The common crown requires more than the bounded number of STEP trim spans.");

        var junction = new BoundaryEdge[2, 2][];
        var midpointAngle = double.Pi / 2d;
        var spansPerHalf = (spanCount + 1) / 2;
        for (var xSide = 0; xSide < 2; xSide++)
        for (var ySide = 0; ySide < 2; ySide++)
        {
            var branchDirection = x * Side(xSide);
            var mainDirection = y * Side(ySide);
            var middle = Sample(midpointAngle).Point;
            var edgeName = trim + "." + (xSide * 2 + ySide + 1);
            junction[xSide, ySide] =
            [
                CurveSegment(edgeName + ".1", new(0d, midpointAngle), crown, middle),
                CurveSegment(edgeName + ".2", new(midpointAngle, double.Pi), middle, feet[ySide])
            ];

            BoundaryEdge CurveSegment(string segment, ParameterInterval interval, Point3D start, Point3D end) =>
                new(segment, CurveGeometry.FromBSpline(FitBoundaryTrim(interval, start, end, spansPerHalf, Sample)), interval, start, end);

            (Point3D Point, Vector3D Tangent) Sample(double angle)
            {
                // Factoring the vanishing ordinate at the crown yields a
                // smooth one-sided derivative for each incident trim branch.
                var (sin, cos) = double.SinCos(angle);
                var (halfSin, halfCos) = double.SinCos(angle / 2d);
                var z = radius - 2d * branchRadius * halfSin * halfSin;
                var root = double.Sqrt(radius + z);
                var scale = double.Sqrt(2d * branchRadius);
                var mainOrdinate = scale * halfSin * root;
                var zDerivative = -branchRadius * sin;
                var mainDerivative = 0.5d * scale * (halfCos * root + halfSin * zDerivative / root);
                return (center + branchDirection * (branchRadius * sin) + mainDirection * mainOrdinate + up * z,
                    branchDirection * (branchRadius * cos) + mainDirection * mainDerivative + up * zDerivative);
            }
        }

        var patches = new List<BoundaryComposeFace>();
        if (inside)
        {
            var bottom = LineEdge(feet[0], feet[1]);
            for (var side = 0; side < 2; side++)
            {
                AddWall(mainWall, ".Side" + (side + 1), main, center, y * Side(side),
                    Side(side) * handedness < 0d, [.. Forward(1, side), .. Backward(0, side)]);
                AddWall(branchWall, ".Side" + (side + 1), branch, branchCenter, x * Side(side),
                    -Side(side) * handedness < 0d, [.. Backward(side, 0), .. Forward(side, 1), bottom.Backward]);
            }
        }
        else
        {
            if (!AddExterior(mainName, mainWall, main, center, mainStation, y, handedness, true)
                || !AddExterior(branchName, branchWall, branch, branchCenter, branchStation, x, -handedness, false))
                return Fail("crossed-faces-invalid", "Trace each untrimmed cylinder Start and End cap exactly once.");
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, patches));

        IEnumerable<BoundaryUse> Forward(int xSide, int ySide) => junction[xSide, ySide].Select(edge => edge.Forward);
        IEnumerable<BoundaryUse> Backward(int xSide, int ySide) => junction[xSide, ySide].Reverse().Select(edge => edge.Backward);

        void AddWall(BoundaryFaceRequest wall, string suffix, BoundaryCylinder cylinder, Point3D origin,
            Vector3D reference, bool reverse, BoundaryUse[] loop)
        {
            var support = SurfaceGeometry.FromCylinder(new CylinderSurface(origin, cylinder.Axis, cylinder.Radius,
                Direction3D.Create(reference)));
            patches.Add(new(wall.Name + suffix, wall.Trace, support, [],
                reverse ? loop.Reverse().Select(Flip).ToArray() : loop, AuthoredName: wall.Name));
        }

        bool AddExterior(string cylinderName, BoundaryFaceRequest wall, BoundaryCylinder cylinder,
            Point3D origin, double station, Vector3D reference, double chartSense, bool isMain)
        {
            var axis = cylinder.Axis.ToVector();
            var start = origin + axis * (cylinder.From - station);
            var end = origin + axis * (cylinder.To - station);
            var radial = up * cylinder.Radius;
            var startTop = start + radial;
            var endTop = end + radial;
            var startBottom = start - radial;
            var endBottom = end - radial;
            var topStart = LineEdge(startTop, crown);
            var topEnd = LineEdge(crown, endTop);
            var bottomMiddle = origin - radial;
            var lowerStart = LineEdge(startBottom, isMain ? bottomMiddle : feet[0]);
            var lowerEnd = LineEdge(isMain ? bottomMiddle : feet[1], endBottom);
            var capUses = new BoundaryUse[2, 2];
            for (var side = 0; side < 2; side++)
            {
                var radialReference = reference * Side(side);
                var reverse = chartSense * Side(side) < 0d;
                var startArc = HalfCap(start, startBottom, startTop, radialReference, reverse);
                var endArc = HalfCap(end, endBottom, endTop, radialReference, reverse);
                capUses[0, side] = reverse ? startArc : Flip(startArc);
                capUses[1, side] = reverse ? Flip(endArc) : endArc;
                if (isMain)
                {
                    // Split the retained chart at the axial middle below the
                    // branch. Each face loop then visits the crown only once.
                    var sign = reverse ? -1d : 1d;
                    var footAngle = sign * double.Atan2(footHeight, footWidth);
                    var bottomAngle = -sign * double.Pi / 2d;
                    var circle = new Circle3Curve(origin, cylinder.Axis, cylinder.Radius, Direction3D.Create(radialReference));
                    var middle = new BoundaryEdge(null, CurveGeometry.FromCircle(circle),
                        new(double.Min(footAngle, bottomAngle), double.Max(footAngle, bottomAngle)),
                        reverse ? feet[side] : bottomMiddle, reverse ? bottomMiddle : feet[side]);
                    var down = reverse ? middle.Forward : middle.Backward;
                    AddWall(wall, ".Start." + (side + 1), cylinder, origin, radialReference, reverse,
                        [startArc, topStart.Forward, .. Forward(0, side), down, lowerStart.Backward]);
                    AddWall(wall, ".End." + (side + 1), cylinder, origin, radialReference, reverse,
                        [.. Backward(1, side), topEnd.Forward, Flip(endArc), lowerEnd.Backward, Flip(down)]);
                }
                else
                {
                    AddWall(wall, ".Start." + (side + 1), cylinder, origin, radialReference, reverse,
                        [startArc, topStart.Forward, .. Forward(side, 0), lowerStart.Backward]);
                    AddWall(wall, ".End." + (side + 1), cylinder, origin, radialReference, reverse,
                        [.. Backward(side, 1), topEnd.Forward, Flip(endArc), lowerEnd.Backward]);
                }
            }
            return AddCap("Start", start, Direction3D.Create(-axis), 0)
                && AddCap("End", end, cylinder.Axis, 1);

            BoundaryUse HalfCap(Point3D position, Point3D bottom, Point3D top, Vector3D radialReference, bool reverse)
            {
                var circle = new Circle3Curve(position, cylinder.Axis, cylinder.Radius, Direction3D.Create(radialReference));
                var edge = new BoundaryEdge(null, CurveGeometry.FromCircle(circle),
                    new(-double.Pi / 2d, double.Pi / 2d), reverse ? top : bottom, reverse ? bottom : top);
                return reverse ? edge.Backward : edge.Forward;
            }

            bool AddCap(string side, Point3D position, Direction3D outward, int index)
            {
                var trace = cylinderName + "." + side;
                var cap = faces.FirstOrDefault(face => face.Trace == trace && face.Trim is null
                    && face.Keep == BoundaryKeep.Whole && !face.Reverse);
                if (cap is null) return false;
                var support = SurfaceGeometry.FromPlane(new PlaneSurface(position, outward, Direction3D.Create(reference)));
                patches.Add(new(cap.Name, cap.Trace, support, [], [capUses[index, 0], capUses[index, 1]]));
                return true;
            }
        }

        static double Side(int side) => side == 0 ? -1d : 1d;
        static BoundaryUse Flip(BoundaryUse use) => new(use.Edge, !use.Reversed);
        static bool EndsClear(BoundaryCylinder cylinder, double station, double reach) => cylinder.IsFinite
            && cylinder.From < station - reach - LinearTolerance && cylinder.To > station + reach + LinearTolerance;
    }

    private static int TangentTrimSpanCount(double radius, double branchRadius)
    {
        // Bound the fourth derivative of sin(t/2) * sqrt(R + z(t)).
        // Each coordinate uses cubic Hermite interpolation, with remainder
        // bounded by the fourth derivative times the span width to the fourth / 384.
        var minimum = 2d * (radius - branchRadius);
        var ratio = branchRadius / minimum;
        var factor = branchRadius / double.Sqrt(minimum);
        var first = factor / 2d;
        var second = factor * (0.5d + 0.25d * ratio);
        var third = factor * (0.5d + ratio * (0.75d + 0.375d * ratio));
        var fourth = factor * (0.5d + ratio * (1.75d + ratio * (2.25d + 0.9375d * ratio)));
        var bound = 2d * branchRadius + double.Sqrt(2d * branchRadius) *
            (fourth + 2d * third + 1.5d * second + 0.5d * first + double.Sqrt(2d * radius) / 16d);
        var spans = double.Ceiling(double.Pi * double.Sqrt(double.Sqrt(bound / (384d * LinearTolerance * 0.1d))));
        return spans <= 1024 ? System.Math.Max(1, (int)spans) : 1025;
    }
}
