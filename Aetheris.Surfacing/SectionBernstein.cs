using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

/// <summary>A spline trim has no resolved set of discrete crossing events.</summary>
public class SplineSectionException(string reason) : InvalidOperationException(reason);

// Scalar restriction to a plane. For rational surfaces the coefficients
// are signed distance times weight. Positive weights preserve the zero set.
internal static class SectionBernstein
{
    internal sealed class Unresolved(string why) : SplineSectionException(why);

    internal static (double[] Left, double[] Right) Split(double[] b, double t)
    {
        var tmp = b.ToArray();
        var l = new double[b.Length];
        var r = new double[b.Length];
        for (int i = 0; i < b.Length; i++)
        {
            l[i] = tmp[0];
            r[^(i + 1)] = tmp[b.Length - i - 1];
            for (int j = 0; j < b.Length - i - 1; j++) tmp[j] += t * (tmp[j + 1] - tmp[j]);
        }
        return (l, r);
    }

    internal static double Value(double[] b, double t)
    {
        Span<double> a = stackalloc double[b.Length];
        b.CopyTo(a);
        for (int n = a.Length - 1; n > 0; n--)
            for (int j = 0; j < n; j++) a[j] += t * (a[j + 1] - a[j]);
        return a[0];
    }

    // Variation one gives exactly one interior root. Keep boundary events
    // separate, and refuse unresolved multiple roots instead of merging them.
    internal static List<double> Roots(double[] b)
    {
        var roots = new List<double>();
        if (b.All(x => x == 0)) throw new Unresolved("coincident-edge");
        if (b[0] == 0) roots.Add(0);
        Visit(b, 0, 1, 0);
        if (b[^1] == 0) roots.Add(1);
        return roots;

        void Visit(double[] a, double start, double end, int depth)
        {
            int sign = 0, changes = 0;
            foreach (var c in a)
            {
                if (c == 0) continue;
                if (sign != 0 && Math.Sign(c) != sign) changes++;
                sign = Math.Sign(c);
            }
            if (changes == 0) return;
            if (changes == 1 && a[0] != 0 && a[^1] != 0)
            {
                roots.Add(start + (end - start) * Crossing(a));
                return;
            }
            if (depth >= 40) throw new Unresolved("unseparated-roots");
            var (l, r) = Split(a, .5);
            var mid = (start + end) * .5;
            Visit(l, start, mid, depth + 1);
            if (l[^1] == 0) roots.Add(mid);
            Visit(r, mid, end, depth + 1);
        }
    }

    internal static double Crossing(double[] a)
    {
        if (a[0] == 0) return 0;
        if (a[^1] == 0) return 1;
        if (Math.Sign(a[0]) == Math.Sign(a[^1])) throw new Unresolved("lost-bracket");
        double lo = 0, hi = 1;
        for (int i = 0; i < 52; ++i)
        {
            var mid = (lo + hi) * .5;
            var v = Value(a, mid);
            if (v == 0) return mid;
            if ((v > 0) == (a[0] > 0)) lo = mid; else hi = mid;
        }
        return (lo + hi) * .5;
    }

    internal static double[] Product(double[] a, double[] b)
    {
        static double Choose(int n, int k)
        {
            double r = 1;
            for (int i = 1; i <= k; i++) r *= (double)(n - i + 1) / i;
            return r;
        }
        var c = new double[a.Length + b.Length - 1];
        for (int i = 0; i < a.Length; i++)
            for (int j = 0; j < b.Length; j++)
                c[i + j] += a[i] * b[j] * Choose(a.Length - 1, i) * Choose(b.Length - 1, j) / Choose(c.Length - 1, i + j);
        return c;
    }

    // Knot insertion operates on whole rows so every adjacent chart shares
    // its boundary coefficients. Crop at the requested domain before discovery.
    internal static IEnumerable<(double[][] Net, double Start, double End)> Spans(
        double[][] rows, IReadOnlyList<double> full, int degree, double start, double end)
    {
        var k = full.ToList();
        if (degree is < 1 or > 16 || k[0] != k[degree] || k[^1] != k[^(degree + 1)] ||
            start < k[0] || end > k[^1] || !(end > start)) throw new Unresolved("invalid-knot-window");
        var breaks = k.Distinct().Order().ToArray();
        if (breaks.Length > 257) throw new Unresolved("span-budget");
        foreach (var t in breaks.Skip(1).SkipLast(1))
        {
            int m = k.LastIndexOf(t) - k.IndexOf(t) + 1;
            if (m > degree) throw new Unresolved("discontinuous-knot");
            for (; m < degree; m++)
            {
                int j = k.LastIndexOf(t);
                var next = rows.ToList();
                next.Insert(j, rows[j]);
                for (int i = j - degree + 1; i <= j; i++)
                {
                    var alpha = (t - k[i]) / (k[i + degree] - k[i]);
                    next[i] = rows[i - 1].Zip(rows[i], (a, b) => a + (b - a) * alpha).ToArray();
                }
                rows = next.ToArray();
                k.Insert(j + 1, t);
            }
        }
        for (int i = 0; i + 1 < breaks.Length; i++)
        {
            double a = breaks[i], b = breaks[i + 1], lo = Math.Max(a, start), hi = Math.Min(b, end);
            if (lo >= hi) continue;
            var part = rows[(i * degree)..(i * degree + degree + 1)];
            if (lo > a) part = Transpose(Transpose(part).Select(x => Split(x, (lo - a) / (b - a)).Right).ToArray());
            if (hi < b) part = Transpose(Transpose(part).Select(x => Split(x, (hi - lo) / (b - lo)).Left).ToArray());
            yield return (part, lo, hi);
        }
    }

    internal static double[][] Transpose(double[][] net) =>
        Enumerable.Range(0, net[0].Length).Select(j => net.Select(r => r[j]).ToArray()).ToArray();

    internal static List<double> EdgeRoots(BSpline3Curve edge, double start, double end, PlaneSurface plane)
    {
        var n = plane.Normal.ToVector();
        var controls = edge.ControlPoints.Select(p => new[] { (p - plane.Origin).Dot(n) }).ToArray();
        var roots = new List<double>();
        foreach (var (net, a, b) in Spans(controls, edge.FullKnots, edge.Degree, Math.Min(start, end), Math.Max(start, end)))
            foreach (var t in Roots(net.Select(row => row[0]).ToArray()))
            {
                double u = a + (b - a) * t;
                if (roots.Count == 0 || roots[^1] != u) roots.Add(u);
            }
        return roots;
    }
}
