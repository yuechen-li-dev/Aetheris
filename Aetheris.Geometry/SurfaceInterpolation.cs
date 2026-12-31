namespace Aetheris.Geometry;

using E = SurfaceScalarExpression;

/// <summary>Derivative envelopes in normalized patch coordinates for tensor interpolation.</summary>
public static class SurfaceInterpolation
{
    public static (double U, double V) SecondDerivativeBounds(SurfacePointExpression point, ParametricDomain domain)
    {
        double Direction(bool u)
        {
            var x = 2 * Bound(point.X, u, domain)[2,0];
            var y = 2 * Bound(point.Y, u, domain)[2,0];
            var z = 2 * Bound(point.Z, u, domain)[2,0];
            var norm = double.Hypot(x, double.Hypot(y,z));
            if (!double.IsFinite(norm)) throw new ArgumentException("Cannot bound surface derivatives over the domain.");
            return Up(norm);
        }
        return (Direction(true), Direction(false));
    }

    // A degree upper bound in each variable suffices for tensor Hermite reproduction.
    // Keep the proof independent of how many samples happen to match.
    public static bool IsBicubic(SurfacePointExpression point) =>
        new[] { point.X, point.Y, point.Z }.All(e => Degree(e,true) <= 3 && Degree(e,false) <= 3);

    private static int Degree(E e, bool u) => e switch
    {
        E.Constant => 0,
        E.Parameter p => p.IsU == u ? 1 : 0,
        E.Sum a => System.Math.Max(Degree(a.Left,u), Degree(a.Right,u)),
        E.Difference a => System.Math.Max(Degree(a.Left,u), Degree(a.Right,u)),
        E.Product a => System.Math.Min(4, Degree(a.Left,u) + Degree(a.Right,u)),
        E.Quotient { Right: E.Constant c } a when double.Abs(c.ConstantValue) > 1e-15 => Degree(a.Left,u),
        E.IntegerPower { Exponent: >= 1 and <= 3 } a => System.Math.Min(4, Degree(a.Operand,u) * a.Exponent),
        _ => 4
    };

    // Hermite error on [0,1] is at most max |fourth derivative| / 384. Coefficient 4
    // already includes 1/4!. Also bound this error for the transverse derivative.
    public static (double Error, double Transverse) CubicErrorBounds(
        SurfacePointExpression point, ParametricDomain domain, bool u)
    {
        var x = Bound(point.X,u,domain);
        var y = Bound(point.Y,u,domain);
        var z = Bound(point.Z,u,domain);
        double Error(int j)
        {
            var norm = double.Hypot(x[4,j], double.Hypot(y[4,j],z[4,j]));
            if (!double.IsFinite(norm)) throw new ArgumentException("Cannot bound surface derivatives over the domain.");
            return Up(norm / 16);
        }
        return (Error(0),Error(1));
    }

    // Absolute Taylor coefficients through degree (4,1). Products convolve.
    // For outer functions only powers through total degree five can contribute.
    private static double[,] Constant(double value)
    {
        var result = new double[5,2];
        result[0,0] = value;
        return result;
    }

    private static double Up(double x) => x == 0 ? 0 : double.BitIncrement(x);

    private static double[,] Sum(double[,] a, double[,] b)
    {
        var result = new double[5,2];
        for (int i=0; i<=4; i++)
        for (int j=0; j<=1; j++)
            result[i,j] = Up(a[i,j] + b[i,j]);
        return result;
    }

    private static double[,] Product(double[,] a, double[,] b)
    {
        var result = new double[5,2];
        for (int i=0; i<=4; i++)
        for (int j=0; j<=1; j++)
        for (int k=0; k<=i; k++)
        for (int l=0; l<=j; l++)
            result[i,j] = Up(result[i,j] + Up(a[k,l]*b[i-k,j-l]));
        return result;
    }

    private static double[,] Compose(double[,] argument, double? reciprocal = null)
    {
        argument[0,0] = 0; // Each expression owns a fresh array. Only the increments enter the series.
        var power = Constant(1);
        var coefficient = reciprocal ?? 1d;
        var result = Constant(coefficient);
        for (int k=1; k<=5; k++)
        {
            power = Product(power,argument);
            coefficient = Up(reciprocal is double r ? coefficient*r : coefficient/k);
            result = Sum(result,Product(Constant(coefficient),power));
        }
        return result;
    }

    private static double[,] Reciprocal(E e, double[,] a, ParametricDomain domain)
    {
        if (!IntervalEvaluator.TryEvaluate(e,domain,out var range) ||
            !double.IsFinite(range.Lower) || !double.IsFinite(range.Upper) ||
            range.Lower <= 1e-15 && range.Upper >= -1e-15)
            throw new ArgumentException("Cannot exclude a zero denominator. Narrow the surface domain.");
        var r = Up(1 / double.Min(double.Abs(range.Lower), double.Abs(range.Upper)));
        return Compose(a,r);
    }

    private static double[,] Bound(E e, bool u, ParametricDomain domain)
    {
        double[,] Of(E part) => Bound(part,u,domain);
        switch (e)
        {
            case E.Constant c: return Constant(double.Abs(c.ConstantValue));
            case E.Parameter p:
                var axis = p.IsU ? domain.U : domain.V;
                var parameter = Constant(double.Max(double.Abs(axis.Minimum),double.Abs(axis.Maximum)));
                parameter[p.IsU == u ? 1 : 0, p.IsU == u ? 0 : 1] = Up(axis.Maximum-axis.Minimum);
                return parameter;
            case E.Sum s: return Sum(Of(s.Left),Of(s.Right));
            case E.Difference d: return Sum(Of(d.Left),Of(d.Right));
            case E.Product m: return Product(Of(m.Left),Of(m.Right));
            case E.Quotient q: return Product(Of(q.Left),Reciprocal(q.Right,Of(q.Right),domain));
            case E.IntegerPower power when power.Exponent is >= -32 and <= 32:
                var a = Of(power.Operand);
                if (power.Exponent < 0) a = Reciprocal(power.Operand,a,domain);
                var result = Constant(1);
                for (int i=0; i<System.Math.Abs(power.Exponent); i++) result = Product(result,a);
                return result;
            case E.Sine or E.Cosine:
                var angle = Of(e is E.Sine sine ? sine.Operand : ((E.Cosine)e).Operand);
                return Compose(angle);
            default: throw new ArgumentException("Surface interpolation requires integer powers between -32 and 32.");
        }
    }
}
