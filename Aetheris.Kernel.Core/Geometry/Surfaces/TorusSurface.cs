using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Geometry.Surfaces;

public readonly record struct TorusSurface
{
    private readonly Direction3D _xAxis;
    private readonly Direction3D _yAxis;

    public TorusSurface(Point3D center, Direction3D axis, double majorRadius, double minorRadius, Direction3D referenceAxis)
    {
        if (double.IsNaN(majorRadius) || double.IsInfinity(majorRadius) || majorRadius <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(majorRadius), "Major radius must be positive and finite.");
        }

        if (double.IsNaN(minorRadius) || double.IsInfinity(minorRadius) || minorRadius <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(minorRadius), "Minor radius must be positive and finite.");
        }

        Center = center;
        Axis = axis;
        MajorRadius = majorRadius;
        MinorRadius = minorRadius;

        var rawU = referenceAxis.ToVector();
        if (!rawU.TryNormalize(out var u))
        {
            throw new ArgumentException("Reference axis must be non-degenerate.", nameof(referenceAxis));
        }
        var z = axis.ToVector();
        // A reference direction only has to avoid the axis. Left as given when it is already square to it.
        if (double.Abs(u.Dot(z)) > 1e-12 && (u - z * u.Dot(z)).TryNormalize(out var square)) u = square;
        var v = z.Cross(u);
        if (v.LengthSquared <= 1e-24d)
        {
            throw new ArgumentException("Reference axis must not be collinear with axis.", nameof(referenceAxis));
        }

        _xAxis = Direction3D.Create(u);
        _yAxis = Direction3D.Create(v);
    }

    /// <summary>Restores a stored torus without re-deriving its frame.</summary>
    internal static TorusSurface Restore(Point3D center, Direction3D axis, double majorRadius, double minorRadius, Direction3D xAxis, Direction3D yAxis)
    {
        StoredFrame.RequirePositive(majorRadius, minorRadius);
        StoredFrame.RequireOrthonormal(axis, xAxis, yAxis);
        return new TorusSurface(center, axis, majorRadius, minorRadius, xAxis, yAxis, restored: true);
    }

    private TorusSurface(Point3D center, Direction3D axis, double majorRadius, double minorRadius, Direction3D xAxis, Direction3D yAxis, bool restored)
    {
        _ = restored;
        Center = center; Axis = axis; MajorRadius = majorRadius; MinorRadius = minorRadius; _xAxis = xAxis; _yAxis = yAxis;
    }

    public Point3D Center { get; }

    public Direction3D Axis { get; }

    public double MajorRadius { get; }

    public double MinorRadius { get; }

    public Direction3D XAxis => _xAxis;

    public Direction3D YAxis => _yAxis;

    internal bool TryCollapsedLatitude(Point3D point, out double latitude)
    {
        latitude = 0d;
        if (MajorRadius > MinorRadius) return false;
        var delta = point - Center;
        var axis = Axis.ToVector();
        var height = delta.Dot(axis);
        var tolerance = 1e-8d * double.Max(1d, MinorRadius);
        if ((delta - axis * height).Length > tolerance
            || double.Abs(double.Hypot(MajorRadius, height) - MinorRadius) > tolerance) return false;
        latitude = double.Atan2(height, -MajorRadius);
        return true;
    }

    internal (double U, double V) ProjectNonAxial(Vector3D planar, double z)
    {
        var radius = planar.Length;
        var u = double.Atan2(planar.Dot(_yAxis.ToVector()), planar.Dot(_xAxis.ToVector()));
        // Compare the two generating circles in the meridian plane. The
        // inner sheet of a spindle uses negative signed radius and U + pi.
        if (UsesInnerSheet(radius, z))
            return (u + double.Pi, double.Atan2(z, -radius - MajorRadius));
        return (u, double.Atan2(z, radius - MajorRadius));
    }

    internal double DistanceToSurface(Point3D point)
    {
        var offset = point - Center;
        var axis = Axis.ToVector();
        var z = offset.Dot(axis);
        var r = (offset - axis * z).Length;
        return double.Abs(double.Hypot((UsesInnerSheet(r, z) ? -r : r) - MajorRadius, z) - MinorRadius);
    }

    private bool UsesInnerSheet(double radius, double z) => MajorRadius < MinorRadius
        && double.Abs(double.Hypot(radius + MajorRadius, z) - MinorRadius)
            < double.Abs(double.Hypot(radius - MajorRadius, z) - MinorRadius);

    public Point3D Evaluate(double u, double v)
    {
        var cosU = double.Cos(u);
        var sinU = double.Sin(u);
        var cosV = double.Cos(v);
        var sinV = double.Sin(v);

        var majorDirection = (_xAxis.ToVector() * cosU) + (_yAxis.ToVector() * sinU);
        var radialDistance = MajorRadius + (MinorRadius * cosV);
        return Center + (majorDirection * radialDistance) + (Axis.ToVector() * (MinorRadius * sinV));
    }

    public Direction3D Normal(double u, double v)
    {
        var cosU = double.Cos(u);
        var sinU = double.Sin(u);
        var cosV = double.Cos(v);
        var sinV = double.Sin(v);

        var majorDirection = (_xAxis.ToVector() * cosU) + (_yAxis.ToVector() * sinU);
        var normal = (majorDirection * cosV) + (Axis.ToVector() * sinV);
        // On the inner spindle sheet, increasing U moves the physical
        // radial direction backwards. Match the oriented surface Jacobian.
        return Direction3D.Create(MajorRadius + MinorRadius * cosV < 0d ? -normal : normal);
    }
}
