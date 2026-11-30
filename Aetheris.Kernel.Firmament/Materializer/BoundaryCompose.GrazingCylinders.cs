using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    private static KernelResult<BoundaryComposePlan> PlanGrazingCylinders(string name, string trim,
        BoundaryCylinder first, BoundaryCylinder second, BoundaryFaceRequest wallA, BoundaryFaceRequest wallB,
        Point3D firstCenter, Point3D secondCenter, double firstStation, double secondStation, double gap)
    {
        var radius = first.Radius;
        var depth = 2d * radius - gap;
        var reach = double.Sqrt(depth) * double.Sqrt(gap);
        if (!ClearsEnds(first, firstStation) || !ClearsEnds(second, secondStation))
            return Fail("crossed-support-unsupported", "The overlapping wall regions must clear both finite cylinder ends.");
        var spans = TangentTrimSpanCount(radius, depth / 2d);
        if (spans > 1024)
            return Fail("crossed-trim-unsupported", "The grazing intersection requires more than the bounded number of STEP trim spans.");

        var a = first.Axis.ToVector();
        var b = second.Axis.ToVector();
        var normal = Direction3D.FromNonzeroDisplacement(secondCenter - firstCenter);
        var n = normal.ToVector();
        var lower = secondCenter - n * radius;
        var upper = firstCenter + n * radius;
        var scale = double.Sqrt(depth);
        var interval = new ParameterInterval(0d, double.Pi);

        // Four smooth quarter curves meet where the width on either cylinder
        // reaches zero. Use a half-angle so neither derivative divides by
        // that vanishing width at a branch endpoint.
        var plusPlus = Branch(1d, 1d, 1);
        var plusMinus = Branch(1d, -1d, 2);
        var minusMinus = Branch(-1d, -1d, 3);
        var minusPlus = Branch(-1d, 1d, 4);
        BoundaryUse[] clockwise = [plusPlus.Forward, plusMinus.Backward, minusMinus.Forward, minusPlus.Backward];
        var counterClockwise = clockwise.Reverse().Select(use => new BoundaryUse(use.Edge, !use.Reversed)).ToArray();
        var towardsSecond = a.Cross(b).Dot(n) > 0d;
        var supportA = SurfaceGeometry.FromCylinder(new CylinderSurface(firstCenter, first.Axis, radius, normal));
        var supportB = SurfaceGeometry.FromCylinder(new CylinderSurface(secondCenter, second.Axis, radius, Direction3D.Create(-n)));
        return KernelResult<BoundaryComposePlan>.Success(new(name,
        [
            new(wallA.Name, wallA.Trace, supportA, [], towardsSecond ? counterClockwise : clockwise),
            new(wallB.Name, wallB.Trace, supportB, [], towardsSecond ? clockwise : counterClockwise)
        ]));

        bool ClearsEnds(BoundaryCylinder cylinder, double station) => cylinder.IsFinite
            && cylinder.From < station - reach - LinearTolerance && cylinder.To > station + reach + LinearTolerance;

        BoundaryEdge Branch(double xSign, double ySign, int index)
        {
            var xAxis = a * xSign;
            var yAxis = b * ySign;
            var start = lower + yAxis * reach;
            var end = upper + xAxis * reach;
            var fit = FitBoundaryTrim(interval, start, end, spans, Sample);
            return new(trim + "." + index, CurveGeometry.FromBSpline(fit), interval, start, end);

            (Point3D Point, Vector3D Tangent) Sample(double angle)
            {
                var (sine, cosine) = double.SinCos(angle / 2d);
                var rise = depth * sine * sine;
                var fall = depth * cosine * cosine;
                var xRoot = double.Sqrt(2d * radius - rise);
                var yRoot = double.Sqrt(2d * radius - fall);
                return (lower + n * rise + xAxis * (scale * sine * xRoot) + yAxis * (scale * cosine * yRoot),
                    n * (depth * sine * cosine)
                    + xAxis * (0.5d * scale * cosine * (xRoot - rise / xRoot))
                    - yAxis * (0.5d * scale * sine * (yRoot - fall / yRoot)));
            }
        }
    }
}
