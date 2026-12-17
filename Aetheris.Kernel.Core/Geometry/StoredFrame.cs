using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Geometry;

/// <summary>
/// Validation for geometry restored from a stored representation. Restoring keeps
/// every stored component bit for bit instead of re-deriving it, so a saved body
/// reloads identically; these checks only refuse values no constructor could make.
/// </summary>
internal static class StoredFrame
{
    private const double Tolerance = 1e-9;

    public static Direction3D Direction(double x, double y, double z) => Direction3D.FromStoredComponents(x, y, z);

    public static void RequireOrthonormal(Direction3D normal, Direction3D x, Direction3D y)
    {
        var n = normal.ToVector(); var u = x.ToVector(); var v = y.ToVector();
        if (System.Math.Abs(n.Dot(u)) > Tolerance || System.Math.Abs(n.Dot(v)) > Tolerance || System.Math.Abs(u.Dot(v)) > Tolerance
            || (n.Cross(u) - v).Length > Tolerance)
            throw new ArgumentException("A stored frame must be right-handed and orthonormal.");
    }

    public static void RequirePositive(params double[] values)
    {
        if (values.Any(value => !double.IsFinite(value) || value <= 0d))
            throw new ArgumentOutOfRangeException(nameof(values), "Stored radii must be finite and greater than zero.");
    }
}
