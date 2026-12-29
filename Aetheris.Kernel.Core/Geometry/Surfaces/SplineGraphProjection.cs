using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Geometry.Surfaces;

/// <summary>Find an injective plane chart for trim containment on a polynomial spline.</summary>
public static class SplineGraphProjection
{
    public static bool TryCreate(BSplineSurfaceWithKnots surface, out PlaneSurface projection)
    {
        projection = default;
        if (surface.IsRational || surface.UClosed || surface.VClosed ||
            surface.KnotMultiplicitiesU.Skip(1).SkipLast(1).Any(m => m > surface.DegreeU) ||
            surface.KnotMultiplicitiesV.Skip(1).SkipLast(1).Any(m => m > surface.DegreeV)) return false;
        var net = surface.ControlPoints;
        var origin = net[0][0];
        var u = net[^1][0] - origin;
        var v = net[0][^1] - origin;
        foreach (var normal in new[] { u.Cross(v), new Vector3D(1, 0, 0), new Vector3D(0, 1, 0), new Vector3D(0, 0, 1) })
        {
            if (!Direction3D.TryCreate(normal.Dot(u.Cross(v)) < 0 ? -normal : normal, out var n) ||
                !Direction3D.TryCreate(n.ToVector().Cross(u), out var y)) continue;
            var x = y.ToVector().Cross(n.ToVector());
            // Bound the two projected derivative cones by slopes dy/du_x
            // and dx/dv_y. The determinant of any pair has the sign of
            // 1 - slopeU * slopeV. Positive combinations preserve these
            // bounds, including the two integrated legs of any UV chord.
            double uMin = 0, uMax = 0, vMin = 0, vMax = 0;
            static bool Include(Vector3D d, Vector3D main, Vector3D off, ref double min, ref double max)
            {
                var forward = d.Dot(main);
                if (!(forward > 1e-10 * d.Length)) return false;
                var slope = d.Dot(off) / forward;
                min = double.Min(min, slope);
                max = double.Max(max, slope);
                return true;
            }
            var valid = true;
            for (int i = 0; i < net.Count && valid; i++)
                for (int j = 0; j < net[i].Count && valid; j++)
                {
                    if (i > 0) valid &= Include(net[i][j] - net[i - 1][j], x, y.ToVector(), ref uMin, ref uMax);
                    if (j > 0) valid &= Include(net[i][j] - net[i][j - 1], y.ToVector(), x, ref vMin, ref vMax);
                }
            if (double.Max(uMin * vMin, uMax * vMax) >= 1 - 1e-9) continue;
            if (valid && Direction3D.TryCreate(x, out var axis))
            {
                projection = new(origin, n, axis);
                return true;
            }
        }
        return false;
    }
}
