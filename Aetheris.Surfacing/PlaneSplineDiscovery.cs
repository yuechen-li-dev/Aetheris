using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using static Aetheris.Surfacing.SectionBernstein;

namespace Aetheris.Surfacing;

internal sealed class PlaneSplineDiscovery
{
    // Each arc is a single-valued function between consecutive events.
    // Order the roots on each fiber instead of following the nearest point.
    internal sealed record Arc(Func<double, Point3D> At, string Method);
    private readonly List<Arc> arcs = [];
    private int budget = 4096;

    internal List<Arc> Find(BSplineSurfaceWithKnots s, PlaneSurface plane, SurfaceParameterDomain domain)
    {
        var n = plane.Normal.ToVector();
        var net = s.ControlPoints.Select((row, i) => row.Select((p, j) =>
            (p - plane.Origin).Dot(n) * (s.Weights?[i][j] ?? 1)).ToArray()).ToArray();
        if (net.Any(row => row.Any(x => !double.IsFinite(x)))) throw new Unresolved("invalid-net");
        foreach (var (rows, u0, u1) in Spans(net, s.FullKnotsU, s.DegreeU, domain.UMin, domain.UMax))
            foreach (var (cols, v0, v1) in Spans(Transpose(rows), s.FullKnotsV, s.DegreeV, domain.VMin, domain.VMax))
                Visit(Transpose(cols), u0, u1, v0, v1, 0);
        return arcs;
    }

    private void Visit(double[][] b, double u0, double u1, double v0, double v1, int depth)
    {
        if (--budget < 0) throw new Unresolved("cell-budget");
        var low = b.Min(r => r.Min());
        var high = b.Max(r => r.Max());
        if (low > 0 || high < 0) return;
        if (low == 0 && high == 0) throw new Unresolved("coincident-patch");
        if (depth == 0)
        {
            // Roundoff during subdivision can split a tangency into two
            // crossings, or erase an isolated point. Check before splitting.
            RejectSingularProjection(b);
            RejectSingularProjection(Transpose(b));
        }
        if (low == 0 || high == 0)
        {
            // A zero of a one-sided net can only be on a boundary.
            if (b[0].All(x => x == 0) || b[^1].All(x => x == 0) || b.All(r => r[0] == 0) || b.All(r => r[^1] == 0))
                throw new Unresolved("edge-contact");
            if (new[] { b[0][0], b[0][^1], b[^1][0], b[^1][^1] }.Contains(0d))
                throw new Unresolved("corner-contact");
            return;
        }
        var bt = Transpose(b);
        foreach (bool quadratic in new[] { false, true })
            foreach (bool transpose in new[] { false, true })
            {
                var rows = transpose ? bt : b;
                if (quadratic && rows[0].Length != 3) continue;
                Point3D Uv(double x, double y) => new(u0 + (u1 - u0) * (transpose ? y : x), v0 + (v1 - v0) * (transpose ? x : y), 0);
                var start = arcs.Count;
                try
                {
                    if (Project(rows, quadratic, Uv)) return;
                }
                catch (Unresolved)
                {
                    arcs.RemoveRange(start, arcs.Count - start);
                }
            }
        if (depth >= 10) throw new Unresolved("critical-cell");
        // Off-centre cuts reduce exact tangencies on artificial boundaries.
        const double t = 3d / 7;
        var xmid = u0 + t * (u1 - u0);
        var ymid = v0 + t * (v1 - v0);
        var halves = bt.Select(col => Split(col, t)).ToArray();
        for (int i = 0; i < 2; i++)
        {
            var rows = Transpose(halves.Select(h => i == 0 ? h.Left : h.Right).ToArray());
            var parts = rows.Select(row => Split(row, t)).ToArray();
            for (int j = 0; j < 2; j++)
                Visit(parts.Select(h => j == 0 ? h.Left : h.Right).ToArray(), i == 0 ? u0 : xmid, i == 0 ? xmid : u1,
                    j == 0 ? v0 : ymid, j == 0 ? ymid : v1, depth + 1);
        }
    }

    private static void RejectSingularProjection(double[][] rows)
    {
        if (rows[0].Length != 3) return;
        var a = rows.Select(r => r[0] - 2 * r[1] + r[2]).ToArray();
        var b = rows.Select(r => r[1] - r[0]).ToArray();
        var c = rows.Select(r => r[0]).ToArray();
        if (!(a.Min() > 0 || a.Max() < 0)) return;
        var disc = Product(b, b).Zip(Product(a, c), (x, y) => x - y).ToArray();
        var scale = b.Max(Math.Abs) * b.Max(Math.Abs) + a.Max(Math.Abs) * c.Max(Math.Abs);
        var derivative = disc.Zip(disc.Skip(1), (x, y) => y - x).ToArray();
        var candidates = derivative.All(x => x == 0) ? new List<double> { .5 } : Roots(derivative);
        foreach (var t in candidates)
        {
            var y = -Value(b, t) / Value(a, t);
            if (y is >= 0 and <= 1 && Math.Abs(Value(disc, t)) <= scale * 8e-15)
                throw new Unresolved("singular-projection");
        }
    }

    private bool Project(double[][] rows, bool quadratic, Func<double, double, Point3D> uv)
    {
        var cols = Transpose(rows);
        var events = new List<double> { 0, 1 };
        double[] a = [], halfB = [], disc = [];
        List<double> turns = [];
        if (quadratic)
        {
            // A*y² + 2B*y + C. Zeros of B²-AC are the projection turns.
            a = rows.Select(r => r[0] - 2 * r[1] + r[2]).ToArray();
            if (!(a.Min() > 0 || a.Max() < 0)) return false;
            halfB = rows.Select(r => r[1] - r[0]).ToArray();
            disc = Product(halfB, halfB).Zip(Product(a, cols[0]), (x, y) => x - y).ToArray();
            turns = Roots(disc);
            events.AddRange(turns);
        }
        else
        {
            var diffs = rows.SelectMany(r => r.Zip(r.Skip(1), (x, y) => y - x)).ToArray();
            if (!(diffs.Min() > 0 || diffs.Max() < 0)) return false;
        }
        events.AddRange(Roots(cols[0]));
        events.AddRange(Roots(cols[^1]));
        var knots = events.Distinct().Order().ToArray();
        var before = arcs.Count;
        for (int i = 1; i < knots.Length; i++)
        {
            double l = knots[i - 1], r = knots[i], mid = (l + r) * .5;
            if (r - l < 1e-11) throw new Unresolved("crowded-events");
            var fiber = cols.Select(c => Value(c, mid)).ToArray();
            if (!quadratic)
            {
                if (Math.Sign(fiber[0]) == Math.Sign(fiber[^1])) continue;
                arcs.Add(new(t =>
                {
                    double x = l + (r - l) * t;
                    var f = cols.Select(c => Value(c, x)).ToArray();
                    if (t == 0 || t == 1)
                    {
                        var tol = 1e-12 * f.Max(Math.Abs);
                        if (Math.Abs(f[0]) <= tol) return uv(x, 0);
                        if (Math.Abs(f[^1]) <= tol) return uv(x, 1);
                    }
                    return uv(x, Crossing(f));
                }, "monotone"));
                continue;
            }
            if (Value(disc, mid) < 0) continue;
            // Rebase before taking the square root. Tiny residuals at a known
            // turn become large derivative errors if evaluated in the full chart.
            var local = Split(Split(disc, r).Left, l / r).Right;
            if (turns.Contains(l)) local[0] = 0;
            if (turns.Contains(r)) local[^1] = 0;
            foreach (var side in new[] { -1, 1 })
            {
                double Root(double x, double fraction)
                {
                    var d = Value(local, fraction);
                    if (d < 0) throw new Unresolved("negative-discriminant");
                    return (-Value(halfB, x) + side * Math.Sqrt(d)) / Value(a, x);
                }
                if (Root(mid, .5) is < 0 or > 1) continue;
                arcs.Add(new(t =>
                {
                    // Cosine spacing removes the square-root speed singularity.
                    double fraction = .5 - .5 * Math.Cos(Math.PI * t);
                    double x = t == 0 ? l : t == 1 ? r : l + (r - l) * fraction;
                    double y = Root(x, fraction);
                    if (!double.IsFinite(y) || y is < -1e-8 or > 1.00000001)
                        throw new Unresolved("lost-fiber");
                    return uv(x, Math.Clamp(y, 0, 1));
                }, "turn"));
            }
        }
        if (arcs.Count == before && events.Count > 2)
            throw new Unresolved("unclassified-contact");
        return true;
    }
}
