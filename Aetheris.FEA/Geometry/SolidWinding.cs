using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.FEA.Geometry;

/// <summary>
/// How often a solid's boundary mesh winds around a point: one inside, zero outside. It holds for any trimmed face the
/// tessellator can mesh, and to within the mesh's chord error of the boundary. Far clusters of triangles count as one
/// area vector, so a query visits a few dozen nodes.
/// </summary>
internal sealed class SolidWinding
{
    private const int LeafSize = 8;
    private readonly record struct Triangle(FaceId Face, Point3D A, Point3D B, Point3D C)
    {
        public Point3D Centre => A + ((B - A) + (C - A)) * (1d / 3);
        public Vector3D Area => (B - A).Cross(C - A) * .5;
    }
    private readonly record struct Node(Point3D Centre, double Radius, Vector3D Area, int First, int Count, int Right);
    private readonly Triangle[] triangles;
    private readonly List<Node> nodes = [];

    public BoundingBox3D Bounds { get; }

    private SolidWinding(Triangle[] triangles)
    {
        this.triangles = triangles;
        var points = triangles.SelectMany(t => new[] { t.A, t.B, t.C }).ToArray();
        Bounds = new(new(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)), new(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
        Build(0, triangles.Length);
    }

    /// <summary>Null when a face cannot be meshed.</summary>
    public static SolidWinding? TryCreate(BrepBody body)
    {
        // Its size, from a coarse mesh, sets the chord error of the fine one.
        if (Mesh(body, new(Math.PI / 4, 1e9, 4, 32)) is not { } rough) return null;
        double chord = 2e-4 * (rough.Bounds.Max - rough.Bounds.Min).Length;
        return Mesh(body, new DisplayTessellationOptions(Math.PI / 24, chord, 12, 360) { Presentation = true, SegmentsPerQuarterTurn = true });
    }

    private static SolidWinding? Mesh(BrepBody body, DisplayTessellationOptions options)
    {
        var mesh = BrepDisplayTessellator.Tessellate(body, options);
        if (!mesh.IsSuccess || mesh.Value.FacePatches.Select(p => p.FaceId).Distinct().Count() < body.Topology.Faces.Count()) return null;
        var triangles = new List<Triangle>();
        foreach (var patch in mesh.Value.FacePatches)
            for (int i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
                triangles.Add(new(patch.FaceId, patch.Positions[patch.TriangleIndices[i]], patch.Positions[patch.TriangleIndices[i + 1]], patch.Positions[patch.TriangleIndices[i + 2]]));
        return triangles.Count < 4 ? null : new(triangles.ToArray());
    }

    /// <summary>The largest distance from the middle of a triangle, or of its sides, to the surface it stands for.</summary>
    public double Error(IReadOnlyDictionary<FaceId, Func<Point3D, double>> surfaces)
    {
        double worst = 1e-9 * (Bounds.Max - Bounds.Min).Length;
        foreach (var t in triangles)
            if (surfaces.TryGetValue(t.Face, out var side))
                foreach (var point in new[] { t.Centre, t.A + (t.B - t.A) * .5, t.B + (t.C - t.B) * .5, t.C + (t.A - t.C) * .5 }) worst = Math.Max(worst, Math.Abs(side(point)));
        return worst;
    }

    private int Build(int first, int count)
    {
        var part = triangles.AsSpan(first, count);
        Vector3D area = Vector3D.Zero, weighted = Vector3D.Zero; double total = 0;
        double x0 = double.MaxValue, y0 = x0, z0 = x0, x1 = double.MinValue, y1 = x1, z1 = x1;
        foreach (var t in part)
        {
            var a = t.Area; var c = t.Centre; double w = a.Length;
            area += a; weighted += (c - Point3D.Origin) * w; total += w;
            x0 = Math.Min(x0, c.X); x1 = Math.Max(x1, c.X); y0 = Math.Min(y0, c.Y); y1 = Math.Max(y1, c.Y); z0 = Math.Min(z0, c.Z); z1 = Math.Max(z1, c.Z);
        }
        var centre = total > 0 ? Point3D.Origin + weighted * (1 / total) : part[0].Centre;
        double radius = 0;
        foreach (var t in part) radius = Math.Max(radius, Math.Max((t.A - centre).Length, Math.Max((t.B - centre).Length, (t.C - centre).Length)));
        int at = nodes.Count;
        nodes.Add(new(centre, radius, area, first, count, -1));
        if (count <= LeafSize) return at;
        double dx = x1 - x0, dy = y1 - y0, dz = z1 - z0;
        Comparison<Triangle> order = dx >= dy && dx >= dz ? (a, b) => a.Centre.X.CompareTo(b.Centre.X) : dy >= dz ? (a, b) => a.Centre.Y.CompareTo(b.Centre.Y) : (a, b) => a.Centre.Z.CompareTo(b.Centre.Z);
        part.Sort(order);
        Build(first, count / 2);
        nodes[at] = nodes[at] with { Right = Build(first + count / 2, count - count / 2) };
        return at;
    }

    public bool Inside(Point3D point) => Math.Abs(Number(0, point)) > .5;

    private double Number(int index, Point3D point)
    {
        var node = nodes[index];
        var r = node.Centre - point; double distance = r.Length;
        if (distance > 3 * node.Radius) return node.Area.Dot(r) / (4 * Math.PI * distance * distance * distance);
        if (node.Right >= 0) return Number(index + 1, point) + Number(node.Right, point);
        double sum = 0;
        for (int i = node.First; i < node.First + node.Count; i++)
        {
            var t = triangles[i];
            Vector3D a = t.A - point, b = t.B - point, c = t.C - point;
            double la = a.Length, lb = b.Length, lc = c.Length;
            sum += Math.Atan2(a.Dot(b.Cross(c)), la * lb * lc + a.Dot(b) * lc + b.Dot(c) * la + c.Dot(a) * lb);
        }
        return sum / (2 * Math.PI);
    }
}
