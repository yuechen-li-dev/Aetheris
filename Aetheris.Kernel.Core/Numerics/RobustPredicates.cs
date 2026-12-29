// Adapted from CADability CDTPredicates. Copyright (c) 2020 SOFA GmbH.
// MIT license and upstream revision in THIRD_PARTY_NOTICES.md.
using System.Numerics;
using Point = (double X, double Y);

namespace Aetheris.Kernel.Core.Numerics;

internal static class RobustPredicates
{
    private const double Epsilon = 1.1102230246251565e-16; // 2^-53
    private const double OrientationError = (3 + 16 * Epsilon) * Epsilon;
    private const double CircleError = (10 + 96 * Epsilon) * Epsilon;

    /// <summary>Exact sign for finite binary64 inputs. Positive means counterclockwise. Never use as an area.</summary>
    internal static int Orient2D(Point a, Point b, Point c)
    {
        var left = (a.X - c.X) * (b.Y - c.Y);
        var right = (a.Y - c.Y) * (b.X - c.X);
        var det = left - right;
        var error = OrientationError * (double.Abs(left) + double.Abs(right));
        if (double.IsNormal(error) && double.Abs(det) > error) return double.Sign(det);
        if (a == b || b == c || a == c || (a.X == b.X && a.X == c.X) || (a.Y == b.Y && a.Y == c.Y)) return 0;
        return ExactOrientation(a, b, c);
    }

    private static int ExactOrientation(Point a, Point b, Point c)
    {
        // Keep all six products and their low bits in range, including during cancellation.
        static bool Safe(double x) => x == 0 || double.Abs(x) is >= 1e-140 and <= 1e140;
        if (!(Safe(a.X) && Safe(a.Y) && Safe(b.X) && Safe(b.Y) && Safe(c.X) && Safe(c.Y)))
        {
            var cx = Units(c.X);
            var cy = Units(c.Y);
            return ((Units(a.X) - cx) * (Units(b.Y) - cy) - (Units(a.Y) - cy) * (Units(b.X) - cx)).Sign;
        }

        // Expand the original coordinates. Subtracting c first could lose significant bits.
        Span<double> terms = stackalloc double[12];
        int count = 0;
        AddProduct(terms, ref count, a.X, b.Y);
        AddProduct(terms, ref count, -a.X, c.Y);
        AddProduct(terms, ref count, -c.X, b.Y);
        AddProduct(terms, ref count, -a.Y, b.X);
        AddProduct(terms, ref count, a.Y, c.X);
        AddProduct(terms, ref count, b.X, c.Y);
        while (count > 0)
            if (terms[--count] != 0) return double.Sign(terms[count]);
        return 0;
    }

    // Rare extreme exponents. Express each finite double exactly in units of 2^-1074.
    private static BigInteger Units(double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        var bits = BitConverter.DoubleToUInt64Bits(value);
        var exponent = (int)((bits >> 52) & 2047);
        var significand = bits & ((1UL << 52) - 1);
        if (exponent != 0) significand |= 1UL << 52;
        var units = new BigInteger(significand) << System.Math.Max(0, exponent - 1);
        return value < 0 ? -units : units;
    }

    private static void AddProduct(Span<double> terms, ref int count, double x, double y)
    {
        var high = x * y;
        var low = double.FusedMultiplyAdd(x, y, -high);
        if (low != 0) Grow(terms, ref count, low);
        if (high != 0) Grow(terms, ref count, high);
    }

    private static void Grow(Span<double> terms, ref int count, double value)
    {
        for (var i = 0; i < count; i++)
        {
            var term = terms[i];
            var sum = value + term;
            var restored = sum - value;
            terms[i] = (value - (sum - restored)) + (term - restored);
            value = sum;
        }
        terms[count++] = value;
    }

    /// <summary>Quality flips only. For CCW abc an inside point gives a positive determinant.
    /// Keep the current diagonal when the filter cannot decide.</summary>
    internal static double FilteredInCircle(Point a, Point b, Point c, Point d)
    {
        double ax = a.X - d.X, ay = a.Y - d.Y;
        double bx = b.X - d.X, by = b.Y - d.Y;
        double cx = c.X - d.X, cy = c.Y - d.Y;
        double aa = ax * ax + ay * ay, bb = bx * bx + by * by, cc = cx * cx + cy * cy;
        double bc = bx * cy, cb = cx * by, ca = cx * ay, ac = ax * cy, ab = ax * by, ba = bx * ay;
        var det = aa * (bc - cb) + bb * (ca - ac) + cc * (ab - ba);
        var error = CircleError * (aa * (double.Abs(bc) + double.Abs(cb))
            + bb * (double.Abs(ca) + double.Abs(ac)) + cc * (double.Abs(ab) + double.Abs(ba)));
        return double.IsNormal(error) && double.Abs(det) > error ? det : 0;
    }
}
