using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Materializer;
using static Aetheris.Kernel.Firmament.Materializer.RuledBoundaryLoft;

namespace Aetheris.Surfacing;

internal static partial class PatchStockMaterializer
{
    private static SculptResult RealizeRound(PatchStockConstruction recipe, PatchStockRoundFootprint footprint,
        Point3D[][] controls, BSplineSurfaceWithKnots roof)
    {
        const double tolerance = BoundaryComposePlanner.LinearTolerance;
        var floor = recipe.Floor;
        var (cx, cy, radius, boreRadius) = footprint;
        var low = controls[0][0];
        var high = controls[1][1];
        var width = high.X - low.X;
        var depth = high.Y - low.Y;
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(radius) || !double.IsFinite(boreRadius)
            || radius <= tolerance || boreRadius < 0d || (boreRadius > 0d && boreRadius <= tolerance)
            || radius - boreRadius <= tolerance
            || cx - radius < low.X || cx + radius > high.X || cy - radius < low.Y || cy + radius > high.Y)
            return Fail("RoundFootprint requires a positive disk inside the roof and a smaller, optional concentric bore.");

        var twist = (high.Z - controls[1][0].Z - controls[0][1].Z + low.Z) / width / depth;
        var gx = (controls[1][0].Z - low.Z) / width + twist * (cy - low.Y);
        var gy = (controls[0][1].Z - low.Z) / depth + twist * (cx - low.X);
        var centerHeight = roof.Evaluate((cx - low.X) / width, (cy - low.Y) / depth).Z;
        // On the disk, |x*y| <= R²/2 in coordinates relative to its center.
        var lowerBound = centerHeight - radius * double.Hypot(gx, gy) - double.Abs(twist) * radius * radius / 2d;
        if (!double.IsFinite(lowerBound) || lowerBound - floor <= tolerance)
            return Fail("RoundFootprint could not prove positive stock height throughout the disk.");

        // The lifted rim contains first harmonics in X and Y and first and
        // second harmonics in Z. Bound its fourth derivative before fitting.
        var fourthDerivative = radius * (1d + double.Hypot(gx, gy)) + 8d * double.Abs(twist) * radius * radius;
        var sector = double.Pi / 2d;
        var fitSpans = double.Ceiling(sector * double.Pow(fourthDerivative / (384d * 1e-8d), 0.25d));
        if (!double.IsFinite(fitSpans) || fitSpans > 256d)
            return Fail("RoundFootprint exceeds the bounded rim fitting budget.");

        var center = new Point3D(cx, cy, floor);
        var up = Direction3D.Create(new Vector3D(0, 0, 1));
        var right = Direction3D.Create(new Vector3D(1, 0, 0));
        var faces = new List<BoundaryComposeFace>();
        var outer = AddWall(radius, inside: false);
        var inner = boreRadius > 0d ? AddWall(boreRadius, inside: true) : default;
        faces.Add(new("Roof", recipe.BaseId, SurfaceGeometry.FromBSplineSurfaceWithKnots(roof),
            [], outer.Roof, SecondTrim: inner.Roof, SecondTrimIsHole: inner.Roof is not null));
        faces.Add(new("Floor", recipe.BaseId, SurfaceGeometry.FromPlane(new(center, Direction3D.Create(-up.ToVector()), right)),
            [], outer.Floor, SecondTrim: inner.Floor, SecondTrimIsHole: inner.Floor is not null));
        return Complete(recipe, controls, faces);

        (BoundaryUse[] Roof, BoundaryUse[] Floor) AddWall(double r, bool inside)
        {
            var cylinder = SurfaceGeometry.FromCylinder(new(center, up, r, right));
            var circle = new Circle3Curve(center, up, r, right);
            var bottom = Enumerable.Range(0, 4).Select(i => circle.Evaluate(i * sector)).ToArray();
            var top = Enumerable.Range(0, 4).Select(i => Sample(i * sector).Point).ToArray();
            var seams = bottom.Select((point, i) => Line(point, top[i])).ToArray();
            var topUses = new BoundaryUse[4];
            var bottomUses = new BoundaryUse[4];
            var label = inside ? "Bore" : "Wall";
            for (var i = 0; i < 4; i++)
            {
                var next = (i + 1) % 4;
                var domain = new ParameterInterval(i * sector, (i + 1) * sector);
                var bottomEdge = new BoundaryEdge(null, CurveGeometry.FromCircle(circle), domain, bottom[i], bottom[next]);
                var spline = BoundaryComposePlanner.FitBoundaryTrim(domain, top[i], top[next], (int)fitSpans, Sample);
                var topEdge = new BoundaryEdge(null, CurveGeometry.FromBSpline(spline), domain, top[i], top[next]);
                var uv = new BSpline3Curve(spline.Degree, spline.ControlPoints.Select(point =>
                        new Point3D((point.X - low.X) / width, (point.Y - low.Y) / depth, 0d)).ToArray(),
                    spline.KnotMultiplicities, spline.KnotValues, spline.CurveForm, false, false, spline.KnotSpec);
                topUses[i] = topEdge.Forward with { Pcurve = PcurveGeometry.Polynomial(domain, uv) };
                bottomUses[i] = bottomEdge.Forward;
                BoundaryUse[] wall = [bottomEdge.Forward, seams[next].Forward, topEdge.Backward, seams[i].Backward];
                faces.Add(new($"{label}[{i}]", label, cylinder, [], inside ? Reverse(wall) : wall, ReverseSurface: inside));
            }
            return inside ? (Reverse(topUses), bottomUses) : (topUses, Reverse(bottomUses));

            (Point3D Point, Vector3D Tangent) Sample(double angle)
            {
                var (sin, cos) = double.SinCos(angle);
                var x = r * cos;
                var y = r * sin;
                var z = centerHeight + gx * x + gy * y + twist * x * y;
                return (new(cx + x, cy + y, z), new(-y, x, -gx * y + gy * x + twist * (x * x - y * y)));
            }
        }

        static BoundaryUse[] Reverse(BoundaryUse[] loop) =>
            loop.Reverse().Select(use => use with { Reversed = !use.Reversed }).ToArray();

        SculptResult Fail(string message) => SculptResult.Failure([new("sculpt-patch-stock-invalid", message, recipe.BaseId)]);
    }
}
