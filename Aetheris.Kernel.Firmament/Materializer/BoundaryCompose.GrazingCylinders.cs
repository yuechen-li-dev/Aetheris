using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    private static KernelResult<BoundaryComposePlan> PlanGrazingCylinders(string name, IReadOnlyList<BoundaryFaceRequest> faces,
        string trim, string firstName, BoundaryCylinder first, string secondName, BoundaryCylinder second,
        BoundaryFaceRequest wallA, BoundaryFaceRequest wallB, Point3D firstCenter, Point3D secondCenter,
        double firstStation, double secondStation, double gap, bool inside)
    {
        var radiusA = first.Radius;
        var radiusB = second.Radius;
        var depth = radiusA + radiusB - gap;
        var (reachA, reachB) = PartialCylinderJunctionReach(first, second, depth);
        if (!CylinderEndsClear(first, firstStation, reachA) || !CylinderEndsClear(second, secondStation, reachB))
            return Fail("crossed-support-unsupported", "The overlapping wall regions must clear both finite cylinder ends.");
        if (PartialCylinderJunction(trim, first, second, firstCenter, secondCenter, gap) is not { } junction)
            return Fail("crossed-trim-unsupported", "The grazing intersection requires more than the bounded number of STEP trim spans.");
        var normal = Direction3D.FromNonzeroDisplacement(secondCenter - firstCenter);
        var opposite = Direction3D.Create(-normal.ToVector());
        if (inside)
            return KernelResult<BoundaryComposePlan>.Success(new(name,
            [
                new(wallA.Name, wallA.Trace, CylinderSupport(first, firstCenter, normal), [], ReverseTrim(junction.First)),
                new(wallB.Name, wallB.Trace, CylinderSupport(second, secondCenter, opposite), [], ReverseTrim(junction.Second))
            ]));

        var patches = new List<BoundaryComposeFace>();
        if (!AddExterior(firstName, first, wallA, normal, (gap - radiusB) / radiusA, junction.First)
            || !AddExterior(secondName, second, wallB, opposite, (gap - radiusA) / radiusB, junction.Second))
            return Fail("crossed-faces-invalid", "Trace each untrimmed cylinder Start and End cap exactly once.");
        return KernelResult<BoundaryComposePlan>.Success(new(name, patches));

        static SurfaceGeometry CylinderSupport(BoundaryCylinder cylinder, Point3D origin, Direction3D reference) =>
            SurfaceGeometry.FromCylinder(new CylinderSurface(origin, cylinder.Axis, cylinder.Radius, reference));

        bool AddExterior(string cylinderName, BoundaryCylinder cylinder, BoundaryFaceRequest wall,
            Direction3D reference, double junctionCosine, BoundaryUse[] rim)
        {
            var direction = cylinder.Axis.ToVector();
            var start = cylinder.Origin + direction * cylinder.From;
            var end = cylinder.Origin + direction * cylinder.To;
            var bands = BuildCylinderBands(wall.Name, wall.Trace, cylinder, reference, junctionCosine, [rim], inward: false);
            patches.AddRange(bands.Walls);
            return AddCap("Start", start, Direction3D.Create(-direction), bands.Start)
                && AddCap("End", end, cylinder.Axis, bands.End);

            bool AddCap(string suffix, Point3D center, Direction3D outward, BoundaryUse[] loop)
            {
                var trace = cylinderName + "." + suffix;
                var cap = faces.FirstOrDefault(face => face.Trace == trace && face.Trim is null
                    && face.Keep == BoundaryKeep.Whole && !face.Reverse);
                if (cap is null) return false;
                var support = SurfaceGeometry.FromPlane(new PlaneSurface(center, outward, reference));
                patches.Add(new(cap.Name, cap.Trace, support, [], loop));
                return true;
            }
        }
    }

    private static bool CylinderEndsClear(BoundaryCylinder cylinder, double station, double reach) => cylinder.IsFinite
        && cylinder.From < station - reach - LinearTolerance && cylinder.To > station + reach + LinearTolerance;

    private static (double First, double Second) PartialCylinderJunctionReach(BoundaryCylinder first, BoundaryCylinder second, double depth)
    {
        var a = first.Axis.ToVector();
        var b = second.Axis.ToVector();
        var sine = a.Cross(b).Length;
        var cosine = double.Abs(a.Dot(b));
        var alongA = depth > second.Radius ? second.Radius : double.Sqrt(depth * (2d * second.Radius - depth));
        var alongB = depth > first.Radius ? first.Radius : double.Sqrt(depth * (2d * first.Radius - depth));
        return ((alongA + cosine * alongB) / sine, (alongB + cosine * alongA) / sine);
    }

    private static (BoundaryUse[] First, BoundaryUse[] Second)? PartialCylinderJunction(string trim,
        BoundaryCylinder first, BoundaryCylinder second, Point3D firstCenter, Point3D secondCenter, double gap)
    {
        var radiusA = first.Radius;
        var radiusB = second.Radius;
        var depth = radiusA + radiusB - gap;
        var scale = double.Sqrt(depth);
        var a = first.Axis.ToVector();
        var b = second.Axis.ToVector();
        var crossing = a.Cross(b);
        var sineBetweenAxes = crossing.Length;
        var n = (secondCenter - firstCenter) / gap;
        var spans = gap >= double.Max(radiusA, radiusB) && double.Abs(a.Dot(b)) <= 1e-12d
            ? int.Max(TangentTrimSpanCount(radiusA, depth / 2d), TangentTrimSpanCount(radiusB, depth / 2d)) : 0;
        var adaptiveKnots = spans == 0 ? CloseCrossingTrimKnots(radiusA, radiusB, depth, sineBetweenAxes) : null;
        if (spans > 1024 || spans == 0 && adaptiveKnots is null) return null;

        var lower = secondCenter - n * radiusB;
        var upper = firstCenter + n * radiusA;
        var reachA = scale * double.Sqrt(2d * radiusB - depth);
        var reachB = scale * double.Sqrt(2d * radiusA - depth);
        var interval = new ParameterInterval(0d, double.Pi);
        // In a plane of constant height along the common perpendicular, the offset axes
        // intersect. Each ordinate along an axis is divided by the sine of the crossing angle.
        var plusPlus = Branch(1d, 1d, 1);
        var plusMinus = Branch(1d, -1d, 2);
        var minusMinus = Branch(-1d, -1d, 3);
        var minusPlus = Branch(-1d, 1d, 4);
        BoundaryUse[] clockwise = [.. Forward(plusPlus), .. Backward(plusMinus), .. Forward(minusMinus), .. Backward(minusPlus)];
        var counterClockwise = ReverseTrim(clockwise);
        return crossing.Dot(n) > 0d ? (clockwise, counterClockwise) : (counterClockwise, clockwise);

        static IEnumerable<BoundaryUse> Forward(BoundaryEdge[] branch) => branch.Select(edge => edge.Forward);
        static IEnumerable<BoundaryUse> Backward(BoundaryEdge[] branch) => branch.Reverse().Select(edge => edge.Backward);

        BoundaryEdge[] Branch(double xSign, double ySign, int index)
        {
            var xAxis = a * (xSign / sineBetweenAxes);
            var yAxis = b * (ySign / sineBetweenAxes);
            var start = lower + yAxis * reachB;
            var end = upper + xAxis * reachA;
            var branchName = trim + "." + index;
            if (adaptiveKnots is null)
                return [new(branchName, CurveGeometry.FromBSpline(FitBoundaryTrim(interval, start, end, spans, Sample)), interval, start, end)];

            // Split at the ends of the high-curvature regions so recovering
            // a face-local chart never has to resolve both sharp bends in
            // one spline fit.
            var knots = adaptiveKnots.ToArray();
            var firstSplit = Array.IndexOf(knots, CloseTrimEndWidth);
            var lastSplit = Array.IndexOf(knots, double.Pi - CloseTrimEndWidth);
            var firstPoint = Sample(knots[firstSplit]).Point;
            var lastPoint = Sample(knots[lastSplit]).Point;
            return
            [
                Segment(1, knots[..(firstSplit + 1)], start, firstPoint),
                Segment(2, knots[firstSplit..(lastSplit + 1)], firstPoint, lastPoint),
                Segment(3, knots[lastSplit..], lastPoint, end)
            ];

            BoundaryEdge Segment(int segment, double[] parameters, Point3D from, Point3D to) =>
                new(branchName + "." + segment, CurveGeometry.FromBSpline(FitBoundaryTrim(parameters, from, to, Sample)),
                    new(parameters[0], parameters[^1]), from, to);

            (Point3D Point, Vector3D Tangent) Sample(double angle)
            {
                var (sine, cosine) = double.SinCos(angle / 2d);
                var rise = depth * sine * sine;
                var fall = depth * cosine * cosine;
                var xRoot = double.Sqrt(2d * radiusB - rise);
                var yRoot = double.Sqrt(2d * radiusA - fall);
                return (lower + n * rise + xAxis * (scale * sine * xRoot) + yAxis * (scale * cosine * yRoot),
                    n * (depth * sine * cosine)
                    + xAxis * (0.5d * scale * cosine * (xRoot - rise / xRoot))
                    - yAxis * (0.5d * scale * sine * (yRoot - fall / yRoot)));
            }
        }
    }

    private const double CloseTrimEndWidth = double.Pi / 64d;

    private static IReadOnlyList<double>? CloseCrossingTrimKnots(double radiusA, double radiusB, double depth, double sineBetweenAxes)
    {
        var knots = new List<double> { 0d };
        return Split(0d, CloseTrimEndWidth) && Split(CloseTrimEndWidth, double.Pi - CloseTrimEndWidth)
            && Split(double.Pi - CloseTrimEndWidth, double.Pi) ? knots : null;

        bool Split(double start, double end)
        {
            if (knots.Count > 1024) return false;

            // Cubic Hermite's position error is bounded by the fourth
            // derivative times the fourth power of span width, divided by 384.
            // Local bounds keep the sharp bends near each endpoint from
            // forcing tiny spans along the rest of the curve.
            var halfDepth = depth / 2d;
            var maxSin = end < double.Pi / 2d ? double.Sin(end)
                : start > double.Pi / 2d ? double.Sin(start) : 1d;
            var firstDerivative = halfDepth * maxSin;
            var cosine = double.Cos(end / 2d);
            var sine = double.Sin(start / 2d);
            var bound = halfDepth + (OrdinateBound(radiusB, cosine) + OrdinateBound(radiusA, sine)) / sineBetweenAxes;
            var width = end - start;
            if (bound * width * width * width * width <= 384d * LinearTolerance * 0.1d)
            {
                knots.Add(end);
                return true;
            }
            var middle = (start + end) / 2d;
            return middle > start && middle < end && Split(start, middle) && Split(middle, end);

            double OrdinateBound(double radius, double minHalfAngleTerm)
            {
                // For sqrt(g), g' and g''' are bounded by max |sin(t)|
                // times halfDepth. g'' and g'''' are bounded by halfDepth.
                var minimum = 2d * radius - depth + depth * minHalfAngleTerm * minHalfAngleTerm;
                var root = double.Sqrt(minimum);
                var a = firstDerivative / minimum;
                var b = halfDepth / minimum;
                var d1 = root * a / 2d;
                var d2 = root * (b / 2d + a * a / 4d);
                var d3 = root * (a / 2d + 3d * a * b / 4d + 3d * a * a * a / 8d);
                var d4 = root * (b / 2d + (4d * a * a + 3d * b * b) / 4d
                    + 18d * a * a * b / 8d + 15d * a * a * a * a / 16d);
                // The other factor is sin(t/2) or cos(t/2).
                return double.Sqrt(depth) * (d4 + 2d * d3 + 1.5d * d2 + 0.5d * d1 + double.Sqrt(2d * radius) / 16d);
            }
        }
    }
}
