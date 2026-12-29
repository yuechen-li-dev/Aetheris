using System.Numerics;
using Aetheris.Cloth3D;

namespace Aetheris.Kernel.Firmament.Garment;

public static class GarmentFitInspection
{
    private static readonly Vector3[] Samples =
    [
        new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(.5f, .5f, 0), new(0, .5f, .5f), new(.5f, 0, .5f), new(1 / 3f, 1 / 3f, 1 / 3f),
    ];

    public static GarmentFitReport Measure(ClothFabricMesh3D mesh, IReadOnlyList<Vector3> x, IClothBodySurface3D body)
    {
        int count = mesh.Triangles.Count / 3;
        var stretch = new float[count];
        var shear = new float[count];
        var depth = new float[count];
        Parallel.For(0, count, t =>
        {
            (stretch[t], shear[t]) = Strain(mesh, x, t);
            foreach (var sample in Samples)
            {
                var point = x[mesh.Triangles[3 * t]] * sample.X + x[mesh.Triangles[3 * t + 1]] * sample.Y + x[mesh.Triangles[3 * t + 2]] * sample.Z;
                depth[t] = MathF.Max(depth[t], -body.Query(point).SignedDistance);
            }
        });
        return new()
        {
            Vertices = mesh.VertexCount,
            Triangles = count,
            ThreadStretch99 = GarmentFitting.Percentile(stretch, .99f),
            ThreadStretchMaximum = stretch.Max(),
            ShearDegrees95 = GarmentFitting.Percentile(shear, .95f),
            ShearDegreesMaximum = shear.Max(),
            SkinThroughMm = depth.Max() * 1000,
            SkinThroughTriangles = depth.Count(value => value > 0),
            SelfCrossings = SelfCrossings(mesh.Triangles, x),
        };
    }

    /// <summary>Largest thread strain and the shear angle of one triangle.</summary>
    public static (float Stretch, float ShearDegrees) Strain(ClothFabricMesh3D mesh, IReadOnlyList<Vector3> x, int triangle)
    {
        Vector2 a = mesh.Rest[3 * triangle], e1 = mesh.Rest[3 * triangle + 1] - a, e2 = mesh.Rest[3 * triangle + 2] - a;
        Vector3 p = x[mesh.Triangles[3 * triangle]];
        Vector3 d1 = x[mesh.Triangles[3 * triangle + 1]] - p, d2 = x[mesh.Triangles[3 * triangle + 2]] - p;
        float determinant = e1.X * e2.Y - e1.Y * e2.X;
        Vector3 warp = (d1 * e2.Y - d2 * e1.Y) / determinant;
        Vector3 weft = (d2 * e1.X - d1 * e2.X) / determinant;
        float cosine = Vector3.Dot(warp, weft) / MathF.Max(warp.Length() * weft.Length(), 1e-9f);
        return (MathF.Max(warp.Length(), weft.Length()) - 1, MathF.Abs(MathF.Asin(Math.Clamp(cosine, -1, 1))) * 180 / MathF.PI);
    }

    /// <summary>Counts edges that pass through a triangle they do not belong to.</summary>
    public static int SelfCrossings(IReadOnlyList<int> triangles, IReadOnlyList<Vector3> x) => Crossings(triangles, x).Count;

    /// <summary>Every edge and triangle that pass through each other, as five vertices.</summary>
    internal static IReadOnlyList<int[]> Crossings(IReadOnlyList<int> triangles, IReadOnlyList<Vector3> x)
    {
        int count = triangles.Count / 3;
        float size = 0;
        for (int t = 0; t < count; t++)
        {
            size += Vector3.Distance(x[triangles[3 * t]], x[triangles[3 * t + 1]]);
        }
        size = MathF.Max(size / count * 1.5f, 1e-4f);
        var cells = new Dictionary<(int, int, int), List<int>>();
        for (int t = 0; t < count; t++)
        {
            foreach (var key in Keys(t))
            {
                if (!cells.TryGetValue(key, out var list))
                {
                    cells.Add(key, list = []);
                }
                list.Add(t);
            }
        }
        var crossings = new System.Collections.Concurrent.ConcurrentBag<int[]>();
        Parallel.For(0, count, t =>
        {
            var seen = new HashSet<int>();
            foreach (var key in Keys(t))
            {
                foreach (int other in cells[key])
                {
                    if (other == t || !seen.Add(other))
                    {
                        continue;
                    }
                    int a = triangles[3 * other], b = triangles[3 * other + 1], c = triangles[3 * other + 2];
                    for (int e = 0; e < 3; e++)
                    {
                        int p = triangles[3 * t + e], q = triangles[3 * t + (e + 1) % 3];
                        if (p > q || p == a || p == b || p == c || q == a || q == b || q == c)
                        {
                            continue; // Each inner edge is walked in both directions by its two triangles; count one.
                        }
                        if (Pierces(x[p], x[q], x[a], x[b], x[c]))
                        {
                            crossings.Add([p, q, a, b, c]);
                        }
                    }
                }
            }
        });
        return [.. crossings];

        IEnumerable<(int, int, int)> Keys(int t)
        {
            Vector3 a = x[triangles[3 * t]], b = x[triangles[3 * t + 1]], c = x[triangles[3 * t + 2]];
            Vector3 low = Vector3.Min(a, Vector3.Min(b, c)) / size, high = Vector3.Max(a, Vector3.Max(b, c)) / size;
            for (int i = (int)MathF.Floor(low.X); i <= (int)MathF.Floor(high.X); i++)
            {
                for (int j = (int)MathF.Floor(low.Y); j <= (int)MathF.Floor(high.Y); j++)
                {
                    for (int k = (int)MathF.Floor(low.Z); k <= (int)MathF.Floor(high.Z); k++)
                    {
                        yield return (i, j, k);
                    }
                }
            }
        }
    }

    private static bool Pierces(Vector3 p, Vector3 q, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 normal = Vector3.Cross(b - a, c - a);
        float dp = Vector3.Dot(p - a, normal), dq = Vector3.Dot(q - a, normal);
        if (dp * dq >= 0)
        {
            return false;
        }
        Vector3 at = p + (q - p) * (dp / (dp - dq));
        return Vector3.Dot(Vector3.Cross(b - a, at - a), normal) > 0 && Vector3.Dot(Vector3.Cross(c - b, at - b), normal) > 0
            && Vector3.Dot(Vector3.Cross(a - c, at - c), normal) > 0;
    }
}
