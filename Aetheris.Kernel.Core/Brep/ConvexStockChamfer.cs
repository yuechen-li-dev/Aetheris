using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep;

internal enum ConvexChamferCorner { Flat, Miter }

public static partial class ConvexStockPrimitives
{
    internal static KernelResult<BrepBody> CreateChamferedBox(double x, double y, double z, double setback, ConvexChamferCorner corner)
    {
        if (!Positive(x) || !Positive(y) || !Positive(z)) return Failure("BoxSizeInvalid: dimensions must be finite and positive.");
        return Chamfer(BoxPoints(x, y, z), setback, corner);
    }

    private readonly record struct ChamferPlane(Vector3D Normal, double Offset)
    {
        public double Residual(Point3D point) => Normal.Dot(point - Point3D.Origin) - Offset;
    }

    /// <summary>Derive all bevel and optional corner half-spaces before emitting the finished face lattice.</summary>
    private static KernelResult<BrepBody> Chamfer(IReadOnlyList<Point3D> points, double setback, ConvexChamferCorner corner)
    {
        var extent = points.Max(p => (p - Point3D.Origin).Length);
        if (!double.IsFinite(extent) || extent < 1e-7)
            return Failure("ConvexChamferStockInvalid: stock is outside the construction range.");
        var tolerance = double.Max(1e-9, extent * 1e-10);
        if (!double.IsFinite(setback) || setback <= tolerance)
            return Failure("ConvexChamferDistanceInvalid: the setback must be finite and above the stock construction tolerance.");
        var stock = Hull(points, tolerance);
        if (stock.Count < 4) return Failure("ConvexChamferStockInvalid: the stock does not span a solid.");

        var supports = stock.Select(f => new ChamferPlane(f.Normal, f.Offset)).ToArray();
        var firstUse = new Dictionary<(int, int), int>();
        var bevels = new Dictionary<(int, int), ChamferPlane>();
        (int, int) EdgeKey(int a, int b) => a < b ? (a, b) : (b, a);
        for (var face = 0; face < stock.Count; face++)
        {
            var ids = stock[face].Vertices;
            for (var i = 0; i < ids.Length; i++)
            {
                var edge = EdgeKey(ids[i], ids[(i + 1) % ids.Length]);
                if (firstUse.TryAdd(edge, face)) continue;
                var a = stock[firstUse[edge]].Normal;
                var b = stock[face].Normal;
                var normal = Direction3D.Create(a + b).ToVector();
                var offset = normal.Dot(points[edge.Item1] - Point3D.Origin) - setback * double.Sqrt((1 - a.Dot(b)) / 2);
                bevels.Add(edge, new(normal, offset));
            }
        }

        var planes = supports.Concat(bevels.Values).ToList();
        if (corner == ConvexChamferCorner.Flat)
        {
            // Intersect the two incident bevel planes on each original face. The resulting
            // inset corners must lie on a single plane to define a flat cap at that vertex.
            var corners = points.Select(_ => new List<Point3D>()).ToArray();
            for (var face = 0; face < stock.Count; face++)
            {
                var ids = stock[face].Vertices;
                for (var i = 0; i < ids.Length; i++)
                {
                    var id = ids[i];
                    var before = bevels[EdgeKey(ids[(i + ids.Length - 1) % ids.Length], id)];
                    var after = bevels[EdgeKey(id, ids[(i + 1) % ids.Length])];
                    if (Intersect(supports[face], before, after) is not { } inset || planes.Any(p => p.Residual(inset) > tolerance))
                        return Failure("ConvexChamferDistanceTooLarge: a setback consumes a corner of the remaining support polygon.");
                    corners[id].Add(inset);
                }
            }
            for (var i = 0; i < corners.Length; i++)
            {
                var ring = corners[i];
                var cross = (ring[1] - ring[0]).Cross(ring[2] - ring[0]);
                if (cross.Length <= tolerance * tolerance)
                    return Failure("ConvexChamferFlatCornerDegenerate: the inset corners cannot bound a flat cap.");
                var normal = cross * (1 / cross.Length);
                if (normal.Dot(points[i] - ring[0]) < 0) normal = -normal;
                var plane = new ChamferPlane(normal, normal.Dot(ring[0] - Point3D.Origin));
                if (ring.Any(p => double.Abs(plane.Residual(p)) > tolerance))
                    return Failure("ConvexChamferFlatCornerNonplanar: the inset corners are not coplanar. Choose Miter.");
                planes.Add(plane);
            }
        }

        var vertices = new List<Point3D>();
        for (var i = 0; i < planes.Count; i++)
        for (var j = i + 1; j < planes.Count; j++)
        for (var k = j + 1; k < planes.Count; k++)
        {
            if (Intersect(planes[i], planes[j], planes[k]) is { } point
                && planes.All(p => p.Residual(point) <= tolerance)
                && vertices.All(v => (v - point).Length > tolerance)) vertices.Add(point);
        }

        var finished = new List<StockFace>();
        foreach (var plane in planes)
        {
            var ring = Enumerable.Range(0, vertices.Count).Where(i => double.Abs(plane.Residual(vertices[i])) <= tolerance).ToArray();
            if (ring.Length < 3)
                return Failure("ConvexChamferDistanceTooLarge: the setback consumes a support, bevel or corner face.");
            var face = OrderFace(vertices, ring, plane.Normal, plane.Offset);
            var anchor = vertices[face.Vertices[0]];
            var area = Vector3D.Zero;
            for (var i = 1; i + 1 < face.Vertices.Length; i++)
                area += (vertices[face.Vertices[i]] - anchor).Cross(vertices[face.Vertices[i + 1]] - anchor);
            if (area.Dot(plane.Normal) <= tolerance * tolerance)
                return Failure("ConvexChamferDistanceTooLarge: a support, bevel or corner face has no area.");
            finished.Add(face);
        }
        return Sweep(finished, vertices.ToArray(), 0);
    }

    private static Point3D? Intersect(ChamferPlane a, ChamferPlane b, ChamferPlane c)
    {
        var cross = b.Normal.Cross(c.Normal);
        var determinant = a.Normal.Dot(cross);
        if (double.Abs(determinant) < 1e-10) return null;
        var point = (cross * a.Offset + c.Normal.Cross(a.Normal) * b.Offset + a.Normal.Cross(b.Normal) * c.Offset) * (1 / determinant);
        return Point3D.Origin + point;
    }
}
