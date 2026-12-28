using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Blends;

/// <summary>
/// Mitres where the kept edge leans on the floor, or one of its walls is round. The two strips share the ball at the
/// corner, so they meet from its floor contact upwards. Between walls that lean differently the strips are not equally
/// high: the lower one ends first, and its wall cuts the other off above that.
/// </summary>
internal static partial class LocalRounding
{
    /// <summary>The seam from the floor to <paramref name="Low"/>, on the wall whose strip ends first
    /// (<paramref name="Early"/>), and that wall's cut through the other strip up to the kept edge at
    /// <paramref name="High"/>, null when the strips are equally high.</summary>
    private sealed record Skew(Point3D Foot, Point3D Low, Point3D High, FaceId Early, FaceId Late, Shape Lower, Shape? Upper);

    private static Skew? LeaningMitre(Support floor, Support first, Support second, Point3D centre, double r, double tol)
    {
        var down = floor.Foot(centre) - centre;
        (Support Wall, Vector3D Run, Vector3D Side, double Angle) Strip(Support wall)
        {
            var to = wall.Foot(centre) - centre; var side = Unit(Flatten(to, Unit(down)));
            return (wall, Unit(Unit(down).Cross(side)), side, double.Atan2(to.Dot(side), to.Dot(Unit(down))));
        }
        var (a, b) = (Strip(first), Strip(second));
        if (a.Angle > b.Angle) (a, b) = (b, a);
        var dot = a.Side.Dot(b.Side); var det = 1 - dot * dot;
        if (det < 1e-6) return null;
        // One radius out from both axes at once: the seam's second half-diameter.
        var across = (a.Side + b.Side) * (r * (1 - dot) / det);
        var foot = centre + down; var low = centre + down * double.Cos(a.Angle) + across * double.Sin(a.Angle);
        var lower = new Shape(foot, low, null, Vector3D.Zero, a.Angle, centre, MitreAxis: across);
        if (b.Angle - a.Angle <= 1e-9) return new(foot, low, low, a.Wall.Face, b.Wall.Face, lower, null);
        // The first wall's plane through the second strip's cylinder.
        var n = a.Wall.Surface.Plane!.Value.Normal.ToVector();
        Vector3D Onto(Vector3D v) => v - b.Run * (v.Dot(n) / b.Run.Dot(n));
        var middle = centre + b.Run * ((a.Wall.Foot(centre) - centre).Dot(n) / b.Run.Dot(n));
        var (cosine, sine) = (Onto(down), Onto(b.Side * r));
        Point3D At(double t) => middle + cosine * double.Cos(t) + sine * double.Sin(t);
        if ((At(a.Angle) - low).Length > 10 * tol) return null;
        var high = At(b.Angle);
        return new(foot, low, high, a.Wall.Face, b.Wall.Face, lower,
            new Shape(low, high, null, Vector3D.Zero, b.Angle - a.Angle, middle, MitreAxis: sine * double.Cos(a.Angle) - cosine * double.Sin(a.Angle)));
    }

    /// <summary>
    /// The seam between the strip along a flat wall and the one round a cylindrical wall, both square to the floor. At
    /// each height one strip is a line and the other a circle; the square of their crossing's distance along the line is
    /// linear in the sine of the ball's angle, which gives the cubics' error bound.
    /// </summary>
    private static Skew? RoundWallMitre(Support floor, Support flat, Support round, Point3D centre, Point3D touch, double r)
    {
        const double tolerance = 1e-6;
        var cylinder = round.Surface.Cylinder!.Value;
        var down = floor.Foot(centre) - centre; var side = Unit(flat.Foot(centre) - centre); var along = Unit(Unit(down).Cross(side));
        var axis = cylinder.Origin + Unit(down) * (centre - cylinder.Origin).Dot(Unit(down));
        var (x, y) = ((centre - axis).Dot(side), (centre - axis).Dot(along));
        var spine = double.Sqrt(x * x + y * y); var outward = cylinder.Radius > spine ? 1 : -1;
        var slope = 2 * r * (outward * spine - x); var least = y * y + double.Min(0, slope);
        if (least <= tolerance) return null;
        Point3D At(double t) => axis + side * (x + r * double.Sin(t)) + along * double.CopySign(double.Sqrt(y * y + slope * double.Sin(t)), y) + down * double.Cos(t);
        Vector3D Tangent(double t) => side * (r * double.Cos(t)) + along * (double.Sign(y) * slope * double.Cos(t) / (2 * double.Sqrt(y * y + slope * double.Sin(t)))) - down * double.Sin(t);
        var q = double.Abs(slope) / least;
        var fourth = r + double.Sqrt(least) * q * (0.5 + q * (1.75 + q * (2.25 + q * 0.9375)));
        const double end = double.Pi / 2;
        var budget = tolerance / 4 - 256 * 2.2204460492503131e-16 * double.Max(1, (axis - Point3D.Origin).Length + spine + r);
        var count = double.Ceiling(end * double.Pow(fourth / (384 * budget), 0.25));
        if (!(count is >= 1 and <= 512) || (At(end) - touch).Length > tolerance) return null;
        var n = (int)count; var knots = Enumerable.Range(0, n + 1).Select(i => end * i / n).ToArray();
        var controls = new List<Point3D> { At(0) };
        for (var i = 0; i < n; i++)
        {
            var third = (knots[i + 1] - knots[i]) / 3;
            controls.AddRange([At(knots[i]) + Tangent(knots[i]) * third, At(knots[i + 1]) - Tangent(knots[i + 1]) * third, At(knots[i + 1])]);
        }
        var curve = new BSpline3Curve(3, controls, knots.Select((_, i) => i == 0 || i == n ? 4 : 3).ToArray(), knots, "UNSPECIFIED", false, false, "UNSPECIFIED");
        var seam = new Shape(At(0), At(end), null, Vector3D.Zero, 0, Curve: new Traced(CurveGeometry.FromBSpline(curve), 0, end));
        return new(At(0), At(end), At(end), flat.Face, round.Face, seam, null);
    }
}
