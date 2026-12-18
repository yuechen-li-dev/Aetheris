using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Core.Brep;

public static partial class ConvexStockPrimitives
{
    private sealed record ToroidalBore(TorusSurface Lip, double EndRadius, double EndStation, double? Floor);

    internal static KernelResult<BrepBody> CreateRoundBoxWithToroidalBore(Point3D min, Point3D max,
        double radius, TorusSurface lip, double? floor)
    {
        var size = max - min;
        if (!Positive(size.X) || !Positive(size.Y) || !Positive(size.Z) || !Positive(radius)
            || lip.Axis.ToVector() != new Vector3D(0, 0, 1) || floor is { } level && !double.IsFinite(level))
            return Failure("ToroidalBoreInvalid: supply a positive rounded box core and an upward toroidal lip and floor.");

        var r = lip.MajorRadius;
        var g = lip.MinorRadius;
        var z = lip.Center.Z;
        var top = max.Z + radius;
        var tolerance = 1e-13d * double.Max(1d, double.Max(double.Abs(top), double.Max(radius, size.Length)));
        if (floor is null && z - g <= min.Z - radius + tolerance)
            return Failure("ToroidalBoreInvalid: opposed lips need two distinct, ordered rim stations.");
        if (double.Abs(top - (z + g)) > tolerance || floor <= min.Z - radius || floor >= top
            || lip.Center.X - r <= min.X || lip.Center.X + r >= max.X
            || lip.Center.Y - r <= min.Y || lip.Center.Y + r >= max.Y)
            return Failure("ToroidalBoreInvalid: the upper lip must meet the top flat, and the floor and mouth must stay inside the stock.");

        // Follow the upper, inner branch of the tube from the lip until the
        // floor, the axis or its vertical tangent, whichever comes first.
        var q = double.Max(0d, (floor ?? z) - z);
        var radiusAtFloor = double.Sqrt(double.Max(0d, (g - q) * (g + q)));
        ToroidalBore bore;
        if (g >= r && radiusAtFloor >= r - tolerance)
        {
            var pole = z + double.Sqrt((g - r) * (g + r));
            bore = new(lip, 0d, pole, floor);
        }
        else
        {
            var end = double.Max(z, floor ?? z);
            bore = new(lip, r - radiusAtFloor, end, end - floor <= tolerance ? end : floor);
        }

        var center = min + size * 0.5d;
        var points = BoxPoints(size.X, size.Y, size.Z).Select(point => center + (point - Point3D.Origin)).ToArray();
        var faces = Hull(points, tolerance);
        if (faces.Count != 6)
            return Failure("ToroidalBoreInvalid: the core did not produce the six box faces.");
        return Sweep(faces, points, radius, bore);
    }
}
