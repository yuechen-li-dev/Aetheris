using Aetheris.Kernel.Core.Numerics;

namespace Aetheris.Kernel.Core.Math;

public readonly record struct Direction3D
{
    private Direction3D(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public double X { get; }

    public double Y { get; }

    public double Z { get; }

    public Vector3D ToVector() => new(X, Y, Z);

    public static Direction3D Create(Vector3D vector, ToleranceContext? toleranceContext = null)
    {
        if (!TryCreate(vector, out var direction, toleranceContext))
        {
            throw new ArgumentOutOfRangeException(nameof(vector), "Direction requires a non-zero vector within tolerance.");
        }

        return direction;
    }

    public static bool TryCreate(Vector3D vector, out Direction3D direction, ToleranceContext? toleranceContext = null)
    {
        if (!vector.TryNormalize(out var normalized, toleranceContext))
        {
            direction = default;
            return false;
        }

        direction = new Direction3D(normalized.X, normalized.Y, normalized.Z);
        return true;
    }

    /// <summary>Restores stored unit components without renormalizing them, so a
    /// saved direction reloads bit for bit. Refuses values that are not unit length.</summary>
    internal static Direction3D FromStoredComponents(double x, double y, double z)
    {
        var lengthSquared = (x * x) + (y * y) + (z * z);
        if (!double.IsFinite(lengthSquared) || System.Math.Abs(lengthSquared - 1d) > 1e-12)
            throw new ArgumentOutOfRangeException(nameof(x), "A stored direction must be a finite unit vector.");
        return new Direction3D(x, y, z);
    }

    internal static Direction3D FromNonzeroDisplacement(Vector3D displacement)
    {
        if (!displacement.TryNormalizeNonzero(out var normalized))
        {
            throw new ArgumentOutOfRangeException(nameof(displacement), "Direction requires a finite, non-zero displacement.");
        }

        return new Direction3D(normalized.X, normalized.Y, normalized.Z);
    }
}
