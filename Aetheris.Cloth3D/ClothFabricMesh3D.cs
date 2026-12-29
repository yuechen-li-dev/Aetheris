using System.Numerics;

namespace Aetheris.Cloth3D;

/// <summary>One continuous sheet. Every triangle keeps its own flat rest shape in warp/weft coordinates,
/// so pieces cut separately can share vertices along a sewn seam without agreeing on one pattern layout.</summary>
public sealed class ClothFabricMesh3D
{
    public int VertexCount { get; }
    public IReadOnlyList<int> Triangles => triangles;
    /// <summary>Flat rest corners, three per triangle, in metres: X along the warp and Y along the weft.</summary>
    public IReadOnlyList<Vector2> Rest => rest;

    internal readonly int[] triangles;
    internal readonly Vector2[] rest;
    internal readonly float[] areas;
    internal readonly Vector3[] warp;
    internal readonly Vector3[] weft;
    internal readonly (int A, int B)[] edges;
    internal readonly Hinge[] hinges;
    internal readonly float meanEdge;

    internal readonly record struct Hinge(int A, int B, int C, int D, Vector4 Weights, float Area);

    public ClothFabricMesh3D(int vertexCount, IReadOnlyList<int> triangles, IReadOnlyList<Vector2> rest)
    {
        if (vertexCount is < 3 or > 200_000 || triangles.Count == 0 || triangles.Count % 3 != 0 || rest.Count != triangles.Count
            || triangles.Any(index => index < 0 || index >= vertexCount))
        {
            throw new ArgumentException("Cloth needs indexed triangles with one flat rest corner each.");
        }
        VertexCount = vertexCount;
        this.triangles = triangles.ToArray();
        this.rest = rest.ToArray();
        int count = triangles.Count / 3;
        areas = new float[count];
        warp = new Vector3[count];
        weft = new Vector3[count];
        var open = new Dictionary<(int, int), (int Opposite, int Triangle)>();
        var edgeList = new List<(int, int)>();
        var hingeList = new List<Hinge>();
        double lengths = 0;
        for (int t = 0; t < count; t++)
        {
            Vector2 e1 = this.rest[3 * t + 1] - this.rest[3 * t];
            Vector2 e2 = this.rest[3 * t + 2] - this.rest[3 * t];
            float determinant = e1.X * e2.Y - e1.Y * e2.X;
            if (!float.IsFinite(determinant) || MathF.Abs(determinant) < 1e-12f)
            {
                throw new ArgumentException("Cloth triangle " + t + " has no flat rest area.");
            }
            areas[t] = MathF.Abs(determinant) / 2;
            float bu = e2.Y / determinant, cu = -e1.Y / determinant, bv = -e2.X / determinant, cv = e1.X / determinant;
            warp[t] = new(-bu - cu, bu, cu);
            weft[t] = new(-bv - cv, bv, cv);
        }
        for (int t = 0; t < count; t++)
        {
            for (int corner = 0; corner < 3; corner++)
            {
                int a = this.triangles[3 * t + corner];
                int b = this.triangles[3 * t + (corner + 1) % 3];
                int c = this.triangles[3 * t + (corner + 2) % 3];
                if (a == b)
                {
                    throw new ArgumentException("Cloth triangle " + t + " lost an edge when its seam was closed.");
                }
                var key = (Math.Min(a, b), Math.Max(a, b));
                if (open.Remove(key, out var other))
                {
                    var (a0, b0) = Cotangents(t, key.Item1, key.Item2, c);
                    var (a1, b1) = Cotangents(other.Triangle, key.Item1, key.Item2, other.Opposite);
                    // Quadratic bending of an intrinsically flat pair: zero for any flat unfolding, seam or not.
                    hingeList.Add(new(key.Item1, key.Item2, other.Opposite, c,
                        new(b0 + b1, a0 + a1, -a1 - b1, -a0 - b0), areas[t] + areas[other.Triangle]));
                }
                else
                {
                    if (!open.TryAdd(key, (c, t)))
                    {
                        throw new ArgumentException("More than two cloth triangles share one edge.");
                    }
                    edgeList.Add(key);
                    lengths += Vector2.Distance(this.rest[3 * t + corner], this.rest[3 * t + (corner + 1) % 3]);
                }
            }
        }
        edges = [.. edgeList];
        hinges = [.. hingeList];
        meanEdge = (float)(lengths / edgeList.Count);
    }

    private (float AtA, float AtB) Cotangents(int triangle, int a, int b, int c)
    {
        Vector2 pa = Corner(a), pb = Corner(b), pc = Corner(c);
        return (Cotangent(pa, pb, pc), Cotangent(pb, pa, pc));

        Vector2 Corner(int vertex)
        {
            for (int i = 0; i < 3; i++)
            {
                if (triangles[3 * triangle + i] == vertex)
                {
                    return rest[3 * triangle + i];
                }
            }
            throw new InvalidOperationException();
        }

        static float Cotangent(Vector2 at, Vector2 p, Vector2 q)
        {
            Vector2 u = p - at, v = q - at;
            return Vector2.Dot(u, v) / MathF.Max(MathF.Abs(u.X * v.Y - u.Y * v.X), 1e-12f);
        }
    }
}
