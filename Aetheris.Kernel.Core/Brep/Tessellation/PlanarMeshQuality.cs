using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public sealed record PlanarMeshFillResult(IReadOnlyList<Point3D> Points, IReadOnlyList<int> Indices);

/// <summary>Bounded point-distribution refinement and angle-improving flips on an XY triangulation.
/// Existing boundary segments and vertex identities remain unchanged.</summary>
public static class PlanarMeshQuality
{
    /// <summary>Populate a constrained XY triangulation with a bounded triangular lattice,
    /// then legalize its interior edges. Existing vertices and boundary segments are retained.
    /// Clearance avoids packing new interior points beside short authored boundary features;
    /// this is size/point-distribution control, not a guaranteed minimum-angle mesher.</summary>
    public static PlanarMeshFillResult FillInterior(IReadOnlyList<Point3D> sourcePoints,
        IReadOnlyList<int> sourceIndices, double spacing, int maximumVertices = 8192)
        => FillInterior(sourcePoints, sourceIndices, spacing, maximumVertices, requireConvergence: true);

    internal static PlanarMeshFillResult? TryFillChartInterior(IReadOnlyList<Point3D> sourcePoints,
        IReadOnlyList<int> sourceIndices, double spacing)
    {
        try
        {
            return FillInterior(sourcePoints, sourceIndices, spacing, 8192, requireConvergence: false);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("planar-mesh-fill-budget:", StringComparison.Ordinal))
        {
            return null;
        }
    }

    private static PlanarMeshFillResult FillInterior(IReadOnlyList<Point3D> sourcePoints,
        IReadOnlyList<int> sourceIndices, double spacing, int maximumVertices, bool requireConvergence)
    {
        ArgumentNullException.ThrowIfNull(sourceIndices);
        var grid = FillGrid(sourcePoints, spacing, maximumVertices);
        var points = sourcePoints.ToList();
        var indices = Improve(sourcePoints, sourceIndices, requireConvergence).ToList();
        if (indices.Count == 0)
        {
            throw new ArgumentException("Planar fill requires a nonempty constant-Z triangulation.");
        }
        var counts = new Dictionary<(int, int), int>();
        for (int face = 0; face < indices.Count; face += 3)
        {
            for (int edge = 0; edge < 3; edge++)
            {
                int a = indices[face + edge];
                int b = indices[face + (edge + 1) % 3];
                var key = (System.Math.Min(a, b), System.Math.Max(a, b));
                counts.TryGetValue(key, out int count);
                counts[key] = count + 1;
            }
        }
        if (counts.Any(entry => entry.Value > 2))
        {
            throw new ArgumentException("Planar fill requires manifold triangle edges.");
        }
        var boundary = counts.Where(entry => entry.Value == 1).Select(entry => entry.Key).ToArray();
        double clearanceSquared = spacing * spacing * .16;
        for (int row = 0; row < grid.Rows; row++)
        {
            double y = grid.MinimumY + (row + .5) * grid.RowSpacing;
            double offset = row % 2 == 0 ? .5 : 1;
            for (int column = 0; column < grid.Columns; column++)
            {
                var point = new Point3D(grid.MinimumX + (column + offset) * spacing, y, points[0].Z);
                if (boundary.Any(edge => SegmentDistanceSquared(point, points[edge.Item1], points[edge.Item2]) < clearanceSquared)
                    || points.Any(existing => DistanceSquared(point, existing) < clearanceSquared))
                {
                    continue;
                }
                var containing = new List<int>();
                for (int face = 0; face < indices.Count; face += 3)
                {
                    if (Cross(points[indices[face]], points[indices[face + 1]], point) >= -1e-8
                        && Cross(points[indices[face + 1]], points[indices[face + 2]], point) >= -1e-8
                        && Cross(points[indices[face + 2]], points[indices[face]], point) >= -1e-8)
                    {
                        containing.Add(face);
                    }
                }
                if (containing.Count == 0)
                {
                    continue;
                }
                if (points.Count == maximumVertices)
                {
                    throw new InvalidOperationException("planar-mesh-fill-budget: Interior fill exceeds its vertex budget.");
                }
                int inserted = points.Count;
                points.Add(point);
                foreach (int face in containing.OrderDescending())
                {
                    int[] triangle = indices.Skip(face).Take(3).ToArray();
                    indices.RemoveRange(face, 3);
                    for (int edge = 0; edge < 3; edge++)
                    {
                        int a = triangle[edge];
                        int b = triangle[(edge + 1) % 3];
                        if (Cross(points[a], points[b], point) > 1e-8)
                        {
                            indices.AddRange([a, b, inserted]);
                        }
                    }
                }
            }
        }
        return new(points, Improve(points, indices, requireConvergence));

        static double Cross(Point3D a, Point3D b, Point3D c)
        {
            return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        }
        static double DistanceSquared(Point3D a, Point3D b)
        {
            double x = a.X - b.X;
            double y = a.Y - b.Y;
            return x * x + y * y;
        }
        static double SegmentDistanceSquared(Point3D point, Point3D a, Point3D b)
        {
            double x = b.X - a.X;
            double y = b.Y - a.Y;
            double t = System.Math.Clamp(((point.X - a.X) * x + (point.Y - a.Y) * y) / (x * x + y * y), 0, 1);
            return DistanceSquared(point, new(a.X + x * t, a.Y + y * t, a.Z));
        }
    }

    /// <summary>Check fill admission before a caller pays for seed triangulation.
    /// The same checks run in FillInterior; this does not validate polygon topology.</summary>
    public static void ValidateFillBudget(IReadOnlyList<Point3D> points, double spacing, int maximumVertices = 8192)
    {
        _ = FillGrid(points, spacing, maximumVertices);
    }

    private static (double MinimumX, double MinimumY, double Columns, double Rows, double RowSpacing)
        FillGrid(IReadOnlyList<Point3D> points, double spacing, int maximumVertices)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (!double.IsFinite(spacing) || spacing <= 0 || maximumVertices is < 3 or > 65536
            || points.Count > maximumVertices)
        {
            throw new ArgumentException("Invalid planar fill spacing or vertex budget.");
        }
        if (points.Count < 3 || points.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y)
            || !double.IsFinite(point.Z) || System.Math.Abs(point.Z - points[0].Z) > 1e-9))
        {
            throw new ArgumentException("Planar fill requires finite constant-Z points.");
        }
        double minimumX = points.Min(point => point.X);
        double minimumY = points.Min(point => point.Y);
        double rowSpacing = spacing * System.Math.Sqrt(3) * .5;
        double columns = System.Math.Ceiling((points.Max(point => point.X) - minimumX) / spacing);
        double rows = System.Math.Ceiling((points.Max(point => point.Y) - minimumY) / rowSpacing);
        if (!double.IsFinite(columns * rows) || columns * rows > maximumVertices * 16d)
        {
            throw new InvalidOperationException("planar-mesh-fill-budget: Candidate grid exceeds its bounded work budget.");
        }
        return (minimumX, minimumY, columns, rows, rowSpacing);
    }

    public static IReadOnlyList<int> Improve(IReadOnlyList<Point3D> points, IReadOnlyList<int> source)
        => Improve(points, source, requireConvergence: true);

    private static IReadOnlyList<int> Improve(IReadOnlyList<Point3D> points, IReadOnlyList<int> source,
        bool requireConvergence)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(source);
        if (source.Count % 3 != 0 || source.Any(index => index < 0 || index >= points.Count)
            || points.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z)))
        {
            throw new ArgumentException("Expected valid indexed XY triangles.");
        }
        var indices = source.ToArray();
        for (int face = 0; face < indices.Length; face += 3)
        {
            if (Cross(indices[face], indices[face + 1], indices[face + 2]) <= 0)
            {
                throw new ArgumentException("Expected nondegenerate counterclockwise XY triangles.");
            }
        }
        var sides = new Dictionary<(int Start, int End), (int Face, int Opposite)>(indices.Length);
        for (var face = 0; face < indices.Length; face += 3)
            AddSides(face);

        // A flip only changes the four surrounding candidates. Shared boundary
        // segments have one owner and cannot enter the flip.
        var pending = new Stack<(int Start, int End)>(
            sides.Keys.Where(side => side.Start < side.End && sides.ContainsKey((side.End, side.Start))).Order());
        var remaining = 64L * indices.Length;
        while (pending.TryPop(out var edge))
        {
            if (remaining-- == 0)
            {
                if (requireConvergence)
                    throw new InvalidOperationException("planar-mesh-quality-budget: Delaunay flips exceeded the work budget.");
                break;
            }

            var (a, b) = edge;
            if (!sides.TryGetValue((a, b), out var left) || !sides.TryGetValue((b, a), out var right))
                continue;

            var (c, d) = (left.Opposite, right.Opposite);
            if (c == d || Cross(a, d, c) <= 1e-13 || Cross(d, b, c) <= 1e-13
                || sides.ContainsKey((c, d)) || sides.ContainsKey((d, c)))
                continue;
            var before = double.Min(SmallestAngleSine(a, b, c), SmallestAngleSine(b, a, d));
            var after = double.Min(SmallestAngleSine(a, d, c), SmallestAngleSine(d, b, c));
            if (after <= before + 1e-10)
                continue;

            RemoveSides(left.Face);
            RemoveSides(right.Face);
            Set(left.Face, a, d, c);
            Set(right.Face, d, b, c);
            AddSides(left.Face);
            AddSides(right.Face);
            pending.Push((a, d));
            pending.Push((d, b));
            pending.Push((b, c));
            pending.Push((c, a));
        }
        return indices;

        double Cross(int a, int b, int c)
        {
            return (points[b].X - points[a].X) * (points[c].Y - points[a].Y)
                - (points[b].Y - points[a].Y) * (points[c].X - points[a].X);
        }

        double SmallestAngleSine(int a, int b, int c)
        {
            var ab = DistanceSquared(a, b);
            var bc = DistanceSquared(b, c);
            var ca = DistanceSquared(c, a);
            return Cross(a, b, c) / double.Sqrt(double.Max(ab * bc, double.Max(bc * ca, ca * ab)));
        }
        double DistanceSquared(int a, int b)
        {
            var delta = points[a] - points[b];
            return delta.X * delta.X + delta.Y * delta.Y;
        }

        void AddSides(int face)
        {
            var (a, b, c) = (indices[face], indices[face + 1], indices[face + 2]);
            if (!sides.TryAdd((a, b), (face, c)) || !sides.TryAdd((b, c), (face, a)) || !sides.TryAdd((c, a), (face, b)))
                throw new ArgumentException("Expected manifold directed triangle sides.");
        }

        void RemoveSides(int face)
        {
            var (a, b, c) = (indices[face], indices[face + 1], indices[face + 2]);
            sides.Remove((a, b));
            sides.Remove((b, c));
            sides.Remove((c, a));
        }

        void Set(int face, int a, int b, int c)
        {
            indices[face] = a;
            indices[face + 1] = b;
            indices[face + 2] = c;
        }
    }
}
