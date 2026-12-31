namespace Aetheris.Geometry;

using E = SurfaceScalarExpression;

/// <summary>Absolute derivative envelopes in normalized patch coordinates.
/// Linear interpolation in each direction is a contraction in the sup norm,
/// so its two one-dimensional second derivative error bounds add.</summary>
public static class SurfaceInterpolation
{
    public static (double U, double V) SecondDerivativeBounds(SurfacePointExpression point, ParametricDomain domain)
    {
        double Direction(bool u)
        {
            var x = Bound(point.X, u, domain).Second;
            var y = Bound(point.Y, u, domain).Second;
            var z = Bound(point.Z, u, domain).Second;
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

    private readonly record struct Envelope(double Value, double First, double Second);
    private static double Up(double x) => x == 0 ? 0 : double.BitIncrement(x);
    private static double Mul(double a, double b) => Up(a*b);
    private static double Add(double a, double b) => Up(a+b);

    private static Envelope Sum(Envelope a, Envelope b) =>
        new(Add(a.Value,b.Value), Add(a.First,b.First), Add(a.Second,b.Second));

    private static Envelope Product(Envelope a, Envelope b) =>
        new(Mul(a.Value,b.Value), Add(Mul(a.First,b.Value),Mul(a.Value,b.First)),
            Add(Add(Mul(a.Second,b.Value),Mul(a.Value,b.Second)),Mul(2* a.First,b.First)));

    private static Envelope Reciprocal(E e, Envelope a, ParametricDomain domain)
    {
        if (!IntervalEvaluator.TryEvaluate(e,domain,out var range) ||
            !double.IsFinite(range.Lower) || !double.IsFinite(range.Upper) ||
            range.Lower <= 1e-15 && range.Upper >= -1e-15)
            throw new ArgumentException("Cannot exclude a zero denominator. Narrow the surface domain.");
        var r = Up(1 / double.Min(double.Abs(range.Lower), double.Abs(range.Upper)));
        return new(r, Mul(Mul(r,r),a.First),
            Mul(Mul(r,r),Add(a.Second,Mul(2*r,Mul(a.First,a.First)))));
    }

    private static Envelope Bound(E e, bool u, ParametricDomain domain)
    {
        Envelope Of(E part) => Bound(part,u,domain);
        switch (e)
        {
            case E.Constant c: return new(double.Abs(c.ConstantValue),0,0);
            case E.Parameter p:
                var axis = p.IsU ? domain.U : domain.V;
                return new(double.Max(double.Abs(axis.Minimum),double.Abs(axis.Maximum)),
                    p.IsU == u ? Up(axis.Maximum-axis.Minimum) : 0,0);
            case E.Sum s: return Sum(Of(s.Left),Of(s.Right));
            case E.Difference d: return Sum(Of(d.Left),Of(d.Right));
            case E.Product m: return Product(Of(m.Left),Of(m.Right));
            case E.Quotient q: return Product(Of(q.Left),Reciprocal(q.Right,Of(q.Right),domain));
            case E.IntegerPower power when power.Exponent is >= -32 and <= 32:
                var a = Of(power.Operand);
                if (power.Exponent < 0) a = Reciprocal(power.Operand,a,domain);
                var result = new Envelope(1,0,0);
                for (int i=0; i<System.Math.Abs(power.Exponent); i++) result = Product(result,a);
                return result;
            case E.Sine or E.Cosine:
                var angle = Of(e is E.Sine sine ? sine.Operand : ((E.Cosine)e).Operand);
                return new(1,angle.First,Add(angle.Second,Mul(angle.First,angle.First)));
            default: throw new ArgumentException("Surface interpolation requires integer powers between -32 and 32.");
        }
    }
}
