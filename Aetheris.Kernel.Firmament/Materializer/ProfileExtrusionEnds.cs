using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>An extrusion end on a plane that is not square to it: its depth rises by X and Y for each mm across the profile.</summary>
public readonly record struct ProfileEndSlope(double X, double Y)
{
    public double At((double X, double Y) point) => X * point.X + Y * point.Y;
    public double Steepness => Math.Sqrt(X * X + Y * Y);
}

/// <summary>
/// The two end depths of an extrusion. A sloped end cuts the same walls by another plane, so lines stay lines and a circular
/// wall ends in an ellipse whose parameter is the circle's angle measured from the slope's direction.
/// </summary>
public sealed record ProfileExtrusionEnds(ProfileEndSlope Start, ProfileEndSlope End)
{
    internal static readonly ProfileExtrusionEnds Square = new(default, default);

    internal double Depth(double axisDepth, (double X, double Y) point, bool isEnd) => axisDepth + (isEnd ? End : Start).At(point);

    internal (CurveGeometry Curve, ParameterInterval Trim) Round(ConstructionPlane frame, (double X, double Y) center, double radius, double axisDepth, bool isEnd, ParameterInterval angles)
    {
        var slope = isEnd ? End : Start; var steep = slope.Steepness;
        var middle = frame.ToWorld(center, Depth(axisDepth, center, isEnd));
        if (steep == 0d) return (CurveGeometry.FromCircle(new Circle3Curve(middle, frame.AxisZ, radius, frame.AxisX)), angles);
        var toward = Math.Atan2(slope.Y, slope.X);
        return (CurveGeometry.FromEllipse(new Ellipse3Curve(middle, Direction3D.Create(frame.ToWorldDirection(new Vector3D(-slope.X, -slope.Y, 1))),
                radius * Math.Sqrt(1 + steep * steep), radius, Direction3D.Create(frame.ToWorldDirection(new Vector3D(slope.X / steep, slope.Y / steep, steep))))),
            // A whole turn keeps its span exactly; the seam vertex is found from the curve's own start.
            new(angles.Start - toward, angles.End - toward));
    }

    internal PlaneSurface Cap(ConstructionPlane frame, double axisDepth, bool isEnd)
    {
        var slope = isEnd ? End : Start; var out1 = isEnd ? 1d : -1d;
        return slope.Steepness == 0d
            ? new(frame.ToWorld((0, 0), axisDepth), isEnd ? frame.AxisZ : Direction3D.Create(-frame.AxisZ.ToVector()), frame.AxisX)
            : new(frame.ToWorld((0, 0), axisDepth), Direction3D.Create(frame.ToWorldDirection(new Vector3D(-slope.X * out1, -slope.Y * out1, out1))),
                Direction3D.Create(frame.ToWorldDirection(new Vector3D(1, 0, slope.X))));
    }

    /// <summary>Why these ends cannot bound the profile, or null. The shortest wall must still have length.</summary>
    internal string? Refusal(IReadOnlyList<LineArcProfileLoop2D> loops, double start, double end, ProfileExtrusionDraft? draft)
    {
        if (this == Square) return null;
        if (draft is not null) return "profile-extrusion-end-unsupported: a drafted Extrude ends square; remove draft or the sloped end.";
        double x = End.X - Start.X, y = End.Y - Start.Y, steep = Math.Sqrt(x * x + y * y), least = double.PositiveInfinity;
        foreach (var curve in loops.SelectMany(l => l.Curves))
        {
            var low = curve switch
            {
                LineArcLineSegment2D line => Math.Min(x * line.Start.X + y * line.Start.Y, x * line.End.X + y * line.End.Y),
                // The whole circle, though an arc may be only a part of it: a bound on the safe side.
                LineArcCircularArc2D arc => x * arc.Center.X + y * arc.Center.Y - steep * arc.Radius,
                LineArcFullCircle2D circle => x * circle.Center.X + y * circle.Center.Y - steep * circle.Radius,
                _ => double.NaN,
            };
            if (double.IsNaN(low)) return "profile-extrusion-end-unsupported: a sloped end cuts straight and circular walls; this Profile has an ellipse or a spline.";
            least = Math.Min(least, end - start + low);
        }
        return least > 1e-6 ? null : "profile-extrusion-ends-cross: the two ends meet inside the Profile, so part of it would have no length. Make the Extrude longer or its ends less steep.";
    }
}
