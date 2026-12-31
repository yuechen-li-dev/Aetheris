using Aetheris.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

/// <summary>Analytic one-sided derivatives of the actual spline net. A span owns
/// both endpoints, including its own limit of the second derivative.</summary>
public sealed class CubicSurfaceJets
{
    private readonly BSplineSurfaceWithKnots surface;
    private readonly Axis u, v;

    public CubicSurfaceJets(BSplineSurfaceWithKnots surface)
    {
        if (surface.KnotMultiplicitiesU[0] != surface.DegreeU+1 || surface.KnotMultiplicitiesV[0] != surface.DegreeV+1)
            throw new ArgumentException("Expected clamped surface boundaries.");
        if (surface.IsRational || surface.DegreeU is not (3 or 5) || surface.DegreeV is not (3 or 5))
            throw new ArgumentException("Surface review requires a polynomial cubic or quintic support.");
        this.surface = surface;
        u = new(surface.KnotValuesU,surface.KnotMultiplicitiesU);
        v = new(surface.KnotValuesV,surface.KnotMultiplicitiesV);
    }

    internal readonly record struct Weight(double Value, double First, double Second);

    internal sealed class Axis
    {
        private readonly double[] expanded;
        private readonly int[] indices;
        public Axis(IReadOnlyList<double> knots, IReadOnlyList<int> counts)
        {
            if (knots[0] != 0 || knots[^1] != 1 || counts[0] != counts[^1])
                throw new ArgumentException("Expected a clamped spline with normalized knots.");
            expanded = knots.SelectMany((k,i) => Enumerable.Repeat(k,counts[i])).ToArray();
            indices = new int[knots.Count-1];
            int index = -1;
            for (int i=0; i<indices.Length; i++) indices[i] = index += counts[i];
        }

        // Differentiate the Cox-de Boor recurrence on one specified open interval.
        public int Basis(int span, double t, Span<Weight> w)
        {
            var k = indices[span];
            if (t < expanded[k] || t > expanded[k+1]) throw new ArgumentOutOfRangeException(nameof(t));
            var p = w.Length-1;
            w.Clear();
            w[p] = new(1,0,0);
            for (int degree=1; degree<=p; degree++)
            for (int i=p-degree; i<=p; i++)
            {
                var j = k-p+i;
                Weight Blend(int lo, int hi, Weight b, bool right)
                {
                    var width = expanded[hi]-expanded[lo];
                    if (width == 0) return default;
                    var f = (right ? expanded[hi]-t : t-expanded[lo])/width;
                    var slope = (right ? -1 : 1)/width;
                    return new(f*b.Value,f*b.First+slope*b.Value,f*b.Second+2*slope*b.First);
                }
                var a = Blend(j,j+degree,w[i],false);
                var b = i == p ? default : Blend(j+1,j+degree+1,w[i+1],true);
                w[i] = new(a.Value+b.Value,a.First+b.First,a.Second+b.Second);
            }
            return k-p;
        }
    }

    public static int SpanAt(IReadOnlyList<double> knots, double t)
    {
        if (!double.IsFinite(t) || t < 0 || t > 1) throw new ArgumentOutOfRangeException(nameof(t));
        var index = 0;
        while (index+2 < knots.Count && t >= knots[index+1]) index++;
        return index;
    }

    public PatchJet2 Evaluate(double x,double y) =>
        Evaluate(SpanAt(surface.KnotValuesU,x),SpanAt(surface.KnotValuesV,y),x,y);

    public PatchJet2 Evaluate(int i, int j, double x, double y)
    {
        Span<Weight> a = stackalloc Weight[surface.DegreeU+1], b = stackalloc Weight[surface.DegreeV+1];
        int row = u.Basis(i,x,a), col = v.Basis(j,y,b);
        var origin = surface.ControlPoints[row][col];
        Vector3D p = default, du = default, dv = default, duu = default, duv = default, dvv = default;
        for (var m=0; m<a.Length; m++)
        for (var n=0; n<b.Length; n++)
        {
            var d = surface.ControlPoints[row+m][col+n]-origin;
            p += d*(a[m].Value*b[n].Value);
            du += d*(a[m].First*b[n].Value);
            dv += d*(a[m].Value*b[n].First);
            duu += d*(a[m].Second*b[n].Value);
            duv += d*(a[m].First*b[n].First);
            dvv += d*(a[m].Value*b[n].Second);
        }
        return new(origin+p,du,dv,duu,duv,dvv,du.Cross(dv).TryNormalize(out _)
            ? DifferentialSingularityKind.Regular : DifferentialSingularityKind.Singular);
    }
}
