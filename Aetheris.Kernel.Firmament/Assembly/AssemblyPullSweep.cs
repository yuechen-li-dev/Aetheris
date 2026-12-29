namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>
/// Directional blocking on a closed triangle mesh. For straight extraction to infinity,
/// a collision exists iff some common projected interior has material ahead of the
/// departing part. Depth is affine on each projected triangle, so its extrema over
/// the intersection polygon occur at vertices. There is no time step to skip a wall.
/// </summary>
internal static class AssemblyPullSweep
{
    internal sealed class Unresolved(string message) : Exception(message);
    internal sealed class Budget
    {
        private int remaining = 12_000_000;
        internal void Spend()
        {
            if (--remaining < 0) throw new Unresolved("Projection work limit reached. Check a smaller subassembly.");
        }
    }

    internal readonly record struct Point(double X, double Y, double Z)
    {
        internal Point Project(int axis) => axis switch { 0 => new(Y,Z,X), 1 => new(Z,X,Y), _ => this };
        internal double At(int axis) => axis switch { 0 => X, 1 => Y, _ => Z };
    }

    internal sealed class Part
    {
        internal readonly AssemblyDisplayMeshOccurrence Item;
        internal readonly double[] Low = new double[3], High = new double[3];
        private readonly Point[] world;
        private readonly int[] triangles;
        private readonly Face[]?[] faces = new Face[3][];
        internal ReadOnlySpan<Point> Vertices => world;
        internal ReadOnlySpan<int> Indices => triangles;
        internal Part(AssemblyDisplayMeshOccurrence item, AssemblyDisplayMeshDefinition definition)
        {
            Item = item;
            var p = definition.Positions;
            var m = item.Transform;
            triangles = definition.Indices;
            if (definition.Prism != null || p.Length == 0 || p.Length % 3 != 0 || triangles.Length < 12 ||
                triangles.Length % 3 != 0 || m.Length != 16 || m.Any(x => !double.IsFinite(x)))
                throw Invalid();
            world = new Point[p.Length / 3];
            var ids = new int[world.Length];
            var points = new Dictionary<Point,int>();
            for (int i = 0; i < p.Length; i += 3)
            {
                double x = p[i], y = p[i+1], z = p[i+2];
                // Coincident display vertices are split for normals and face ownership.
                var key = new Point(Math.Round(x,8), Math.Round(y,8), Math.Round(z,8));
                points.TryAdd(key, points.Count);
                ids[i/3] = points[key];
                double Apply(int k) => x*m[k]+y*m[k+4]+z*m[k+8]+m[k+12];
                var q = world[i/3] = new(Apply(0), Apply(1), Apply(2));
                for (int k = 0; k < 3; k++)
                {
                    if (!double.IsFinite(q.At(k))) throw Invalid();
                    if (i == 0 || q.At(k) < Low[k]) Low[k] = q.At(k);
                    if (i == 0 || q.At(k) > High[k]) High[k] = q.At(k);
                }
            }
            var edges = new HashSet<(int,int)>();
            if (triangles.Any(i => (uint)i >= world.Length)) throw Invalid();
            for (int i = 0; i < triangles.Length; i += 3)
                for (int j = 0; j < 3; j++)
                {
                    var a = ids[triangles[i+j]];
                    var b = ids[triangles[i+(j+1)%3]];
                    if (a == b || !edges.Add((a,b))) throw Invalid();
                }
            foreach (var (a,b) in edges) if (!edges.Contains((b,a))) throw Invalid();
            Unresolved Invalid() => new($"Cannot establish a closed, oriented triangle mesh for {item.Path}. Repair or remesh it before checking removal.");
        }

        internal Face[] Projection(int axis)
        {
            if (faces[axis] is { } ready) return ready;
            var result = new List<Face>();
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = world[triangles[i]].Project(axis);
                var b = world[triangles[i+1]].Project(axis);
                var c = world[triangles[i+2]].Project(axis);
                var area = Cross(a,b,c);
                if (area != 0) result.Add(area > 0 ? new(a,b,c) : new(a,c,b));
            }
            return faces[axis] = result.OrderBy(f => f.X0).ToArray();
        }
    }

    internal readonly struct Face(Point a, Point b, Point c)
    {
        internal readonly Point A = a, B = b, C = c;
        internal readonly double X0 = Math.Min(a.X, Math.Min(b.X,c.X)), X1 = Math.Max(a.X, Math.Max(b.X,c.X));
        internal readonly double Y0 = Math.Min(a.Y, Math.Min(b.Y,c.Y)), Y1 = Math.Max(a.Y, Math.Max(b.Y,c.Y));
    }

    // Bits 1 and 2 respectively block positive and negative travel of a relative to b.
    internal static int Blocked(Part a, Part b, int axis, Budget budget)
    {
        const double eps = 1e-8;
        for (int k = 0; k < 3; k++)
            if (k != axis && (a.High[k] <= b.Low[k]+eps || b.High[k] <= a.Low[k]+eps)) return 0;
        var left = a.Projection(axis);
        var right = b.Projection(axis);
        int mask = 0, start = 0;
        foreach (ref readonly var f in left.AsSpan())
        {
            while (start < right.Length && right[start].X1 <= f.X0+eps) start++;
            for (int i = start; i < right.Length && right[i].X0 < f.X1-eps; i++)
            {
                budget.Spend();
                ref readonly var g = ref right[i];
                if (g.X1 <= f.X0+eps || f.Y1 <= g.Y0+eps || g.Y1 <= f.Y0+eps) continue;
                mask |= Compare(f,g,eps);
                if (mask == 3) return mask;
            }
        }
        return mask;
    }

    internal static double Cross(Point a, Point b, Point p) => (b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X);

    // Both contact patches and straight pulls use the same projected interior.
    internal static int Intersect(in Face f, in Face g, double eps, Span<Point> polygon)
    {
        scoped Span<Point> source = stackalloc Point[8], dest = polygon;
        source[0] = f.A; source[1] = f.B; source[2] = f.C;
        int n = 3;
        var a = g.C;
        for (int side = 0; side < 3; side++)
        {
            var b = side == 0 ? g.A : side == 1 ? g.B : g.C;
            int count = 0;
            var p = source[n-1];
            double d = Cross(a,b,p);
            for (int i = 0; i < n; i++)
            {
                var q = source[i];
                double e = Cross(a,b,q);
                if ((d < 0 && e > 0) || (d > 0 && e < 0))
                {
                    double t = d/(d-e);
                    dest[count++] = new(p.X+t*(q.X-p.X), p.Y+t*(q.Y-p.Y), p.Z+t*(q.Z-p.Z));
                }
                if (e >= 0) dest[count++] = q;
                p = q;
                d = e;
            }
            if (count < 3) return 0;
            n = count;
            var temp = source; source = dest; dest = temp;
            a = b;
        }
        double area = 0, perimeter = 0;
        for (int i = 0; i < n; i++)
        {
            var p = source[i]; var q = source[(i+1)%n];
            area += Cross(source[0], p, q);
            perimeter += Math.Abs(p.X-q.X)+Math.Abs(p.Y-q.Y);
        }
        // A line or point contact, including a sliding nominal seat, has no interior.
        return area <= eps * perimeter ? 0 : n; // three clip sides leave the result in polygon
    }

    private static int Compare(in Face f, in Face g, double eps)
    {
        Span<Point> source = stackalloc Point[8];
        int n = Intersect(f,g,eps,source);
        if (n == 0) return 0;
        var denominator = Cross(g.A,g.B,g.C);
        int mask = 0;
        for (int i = 0; i < n; i++)
        {
            var p = source[i];
            var gap = (Cross(g.B,g.C,p)*(g.A.Z-p.Z) + Cross(g.C,g.A,p)*(g.B.Z-p.Z) +
                Cross(g.A,g.B,p)*(g.C.Z-p.Z)) / denominator;
            if (!double.IsFinite(gap)) throw new Unresolved("Unresolved triangle depth. Check the model scale.");
            if (gap > eps) mask |= 1;
            if (gap < -eps) mask |= 2;
        }
        return mask;
    }
}
