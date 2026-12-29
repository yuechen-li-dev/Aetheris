using static Aetheris.Kernel.Firmament.Assembly.AssemblyPullSweep;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>Distances in the tool frame. A capsule-shaped handle sweeps the sector
/// of its centerline dilated by half its width. Clip to the axial slab before
/// projecting, including triangles seen edge-on. No angular sampling.</summary>
internal static class AssemblyToolEnvelope
{
    // A triangle gains at most one vertex per half-plane. Intersect with n.p >= d.
    internal static int Clip(ReadOnlySpan<Point> polygon, Span<Point> result, Point n, double d = 0)
    {
        if (polygon.IsEmpty) return 0;
        double Side(Point p) => n.X*p.X + n.Y*p.Y + n.Z*p.Z - d;
        int count = 0;
        var a = polygon[^1];
        double u = Side(a);
        foreach (var b in polygon)
        {
            double v = Side(b);
            if (u < 0 && v > 0 || v < 0 && u > 0)
            {
                double t = u/(u-v);
                result[count++] = new(a.X+t*(b.X-a.X), a.Y+t*(b.Y-a.Y), a.Z+t*(b.Z-a.Z));
            }
            if (v >= 0) result[count++] = b;
            a = b;
            u = v;
        }
        return count;
    }

    internal static double Radius(ReadOnlySpan<Point> polygon, double x = 0, double y = 0)
    {
        if (polygon.IsEmpty) return double.PositiveInfinity;
        bool left = false, right = false;
        double best = double.PositiveInfinity;
        var a = polygon[^1];
        foreach (var b in polygon)
        {
            double dx = b.X-a.X, dy = b.Y-a.Y, px = x-a.X, py = y-a.Y;
            double side = dx*py-dy*px;
            left |= side > 0;
            right |= side < 0;
            double norm = dx*dx+dy*dy;
            double t = norm == 0 ? 0 : Math.Clamp((px*dx+py*dy)/norm, 0, 1);
            best = Math.Min(best, double.Hypot(px-t*dx, py-t*dy));
            a = b;
        }
        // The center lies in the polygon. A collinear projection can have no
        // signs at all; in that case the segment distances are authoritative.
        return left != right ? 0 : best;
    }

    // Closest projection onto a radial segment lies on an end cap or inside
    // the perpendicular strip, where the distance is simply |lateral|.
    internal static double Handle(ReadOnlySpan<Point> polygon, Point ray, double length)
    {
        Span<Point> a = stackalloc Point[8], b = stackalloc Point[8];
        int count = Clip(polygon, a, ray);
        count = Clip(a[..count], b, new(-ray.X,-ray.Y,0), -length);
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var p in b[..count])
        {
            double lateral = ray.X*p.Y - ray.Y*p.X;
            low = Math.Min(low, lateral);
            high = Math.Max(high, lateral);
        }
        return Math.Min(Math.Max(0, Math.Max(low,-high)),
            Math.Min(Radius(polygon), Radius(polygon,ray.X*length,ray.Y*length)));
    }

    internal static double Swing(ReadOnlySpan<Point> polygon, Point start, Point end, double length)
    {
        // Inside the angular interval, radial projection onto the arc is nearest.
        // Outside, the closest point is on one of its two straight boundaries.
        Span<Point> a = stackalloc Point[8], b = stackalloc Point[8];
        int count = Clip(polygon, a, new(-start.Y,start.X,0));
        count = Clip(a[..count], b, new(end.Y,-end.X,0));
        return Math.Min(Math.Max(0, Radius(b[..count])-length),
            Math.Min(Handle(polygon,start,length), Handle(polygon,end,length)));
    }
}
