using Aetheris.Kernel.Core.Math;
using System.Numerics;

namespace Aetheris.Cloth3D;

/// <summary>Keeps a triangle sheet from passing through itself. Every vertex may move, between two
/// detections, less than half its distance to the nearest separate piece of cloth. Two pieces that start
/// apart therefore stay apart; no crossing has to be detected or undone afterwards.</summary>
internal sealed class ClothSelfContact3D
{
    private const float Share = .45f;
    private const int Chunks = 16;
    private readonly int[] triangles;
    private readonly (int A, int B)[] edges;
    private readonly int[][] neighbours;
    /// <summary>The vertex of the finished sheet each vertex will belong to. Cloth beside a seam is one piece
    /// already while the seam is being closed.</summary>
    private readonly int[] sewn;
    private readonly int vertexCount;
    private readonly float thickness;
    private readonly float reach;
    private readonly float margin;
    private readonly float cell;
    private readonly Vector3[] detected;
    private readonly Vector3[] listed;
    private readonly float[] bounds;
    private readonly float[][] chunkBounds;
    private readonly List<Pair>[] candidates = Lists();
    private readonly List<Pair>[] near = Lists();
    private readonly bool[] tangled;
    private bool listedOnce;

    private readonly record struct Pair(int A, int B, int C, int D, bool Edge);

    public ClothSelfContact3D(int vertexCount, int[] triangles, (int A, int B)[] edges, float thickness, float meanEdge,
        IReadOnlyList<int>? sewn = null)
    {
        this.sewn = sewn?.ToArray() ?? Enumerable.Range(0, vertexCount).ToArray();
        this.vertexCount = vertexCount;
        this.triangles = triangles;
        this.edges = edges;
        this.thickness = thickness;
        reach = MathF.Max(3 * thickness, .006f);
        margin = reach;
        cell = MathF.Max(meanEdge, reach + 2 * margin);
        detected = new Vector3[vertexCount];
        listed = new Vector3[vertexCount];
        tangled = new bool[vertexCount];
        bounds = new float[vertexCount];
        chunkBounds = Enumerable.Range(0, Chunks).Select(_ => new float[vertexCount]).ToArray();
        var around = Enumerable.Range(0, vertexCount).Select(_ => new HashSet<int>()).ToArray();
        for (int i = 0; i < vertexCount; i++)
        {
            around[this.sewn[i]].Add(this.sewn[i]);
        }
        foreach (var (a, b) in edges)
        {
            around[this.sewn[a]].Add(this.sewn[b]);
            around[this.sewn[b]].Add(this.sewn[a]);
        }
        neighbours = around.Select(set => set.Order().ToArray()).ToArray();
    }

    public int ListBuilds { get; private set; }
    public int Active => near.Sum(list => list.Count);

    /// <summary>Cloth that already passes through itself is let go: contact would only hold it crossed.
    /// It becomes solid again once it has come free.</summary>
    public void Release(IEnumerable<int> vertices)
    {
        Array.Clear(tangled);
        foreach (int vertex in vertices)
        {
            tangled[vertex] = true;
        }
    }

    public void Detect(Vector3[] x)
    {
        float travel = 0;
        if (listedOnce)
        {
            for (int i = 0; i < vertexCount; i++)
            {
                travel = MathF.Max(travel, Vector3.DistanceSquared(x[i], listed[i]));
            }
        }
        if (!listedOnce || travel > margin * margin)
        {
            List(x);
        }
        Array.Copy(x, detected, vertexCount);
        Parallel.For(0, Chunks, chunk =>
        {
            float[] own = chunkBounds[chunk];
            Array.Fill(own, Share * reach);
            var found = near[chunk];
            found.Clear();
            foreach (var pair in candidates[chunk])
            {
                if (tangled[pair.A] || tangled[pair.B] || tangled[pair.C] || tangled[pair.D])
                {
                    continue;
                }
                float distance = MathF.Sqrt(Separation(pair, x, out _, out _).LengthSquared());
                if (distance >= reach)
                {
                    continue;
                }
                float allowed = Share * distance;
                own[pair.A] = MathF.Min(own[pair.A], allowed);
                own[pair.B] = MathF.Min(own[pair.B], allowed);
                own[pair.C] = MathF.Min(own[pair.C], allowed);
                own[pair.D] = MathF.Min(own[pair.D], allowed);
                found.Add(pair);
            }
        });
        for (int i = 0; i < vertexCount; i++)
        {
            float allowed = Share * reach;
            for (int chunk = 0; chunk < Chunks; chunk++)
            {
                allowed = MathF.Min(allowed, chunkBounds[chunk][i]);
            }
            bounds[i] = allowed;
        }
    }

    /// <summary>Push layers closer than one thickness apart, with Coulomb friction between them.</summary>
    public void Resolve(Vector3[] x, Vector3[] previous, float[] inverseMass, float friction)
    {
        foreach (var list in near)
        {
            foreach (var pair in list)
            {
                Vector3 gap = Separation(pair, x, out Vector2 first, out Vector3 second);
                float squared = gap.LengthSquared();
                if (squared >= thickness * thickness || squared < 1e-16f)
                {
                    continue;
                }
                float distance = MathF.Sqrt(squared);
                Vector3 normal = gap / distance;
                Vector4 weights = pair.Edge
                    ? new(first.X, first.Y, -second.X, -second.Y)
                    : new(1, -second.X, -second.Y, -second.Z);
                float denominator = inverseMass[pair.A] * weights.X * weights.X + inverseMass[pair.B] * weights.Y * weights.Y
                    + inverseMass[pair.C] * weights.Z * weights.Z + inverseMass[pair.D] * weights.W * weights.W;
                if (denominator < 1e-12f)
                {
                    continue;
                }
                float push = thickness - distance;
                Vector3 motion = (x[pair.A] - previous[pair.A]) * weights.X + (x[pair.B] - previous[pair.B]) * weights.Y
                    + (x[pair.C] - previous[pair.C]) * weights.Z + (x[pair.D] - previous[pair.D]) * weights.W;
                Vector3 slide = motion - normal * Vector3.Dot(motion, normal);
                float slip = slide.Length();
                float held = slip < 1e-12f ? 0 : MathF.Min(1, friction * push / slip);
                Vector3 impulse = (normal * push - slide * held) / denominator;
                x[pair.A] += impulse * (inverseMass[pair.A] * weights.X);
                x[pair.B] += impulse * (inverseMass[pair.B] * weights.Y);
                x[pair.C] += impulse * (inverseMass[pair.C] * weights.Z);
                x[pair.D] += impulse * (inverseMass[pair.D] * weights.W);
            }
        }
    }

    /// <summary>Apply the movement bound. Returns how many vertices were held back.</summary>
    public int Truncate(Vector3[] x)
    {
        int held = 0;
        for (int i = 0; i < vertexCount; i++)
        {
            Vector3 move = x[i] - detected[i];
            float squared = move.LengthSquared();
            float bound = bounds[i];
            if (squared > bound * bound)
            {
                x[i] = detected[i] + move * (bound * .9999f / MathF.Sqrt(squared));
                held++;
            }
        }
        return held;
    }

    private Vector3 Separation(Pair pair, Vector3[] x, out Vector2 first, out Vector3 second)
    {
        if (!pair.Edge)
        {
            var closest = TriangleSurface3D.ClosestPoint(x[pair.A], x[pair.B], x[pair.C], x[pair.D]);
            first = default;
            second = closest.Barycentric;
            return x[pair.A] - closest.Point;
        }
        Vector3 d1 = x[pair.B] - x[pair.A];
        Vector3 d2 = x[pair.D] - x[pair.C];
        Vector3 r = x[pair.A] - x[pair.C];
        float a = d1.LengthSquared();
        float e = d2.LengthSquared();
        float f = Vector3.Dot(d2, r);
        float c = Vector3.Dot(d1, r);
        float b = Vector3.Dot(d1, d2);
        float determinant = a * e - b * b;
        float s = determinant > 1e-9f * a * e ? Math.Clamp((b * f - c * e) / determinant, 0, 1) : 0;
        float t = (b * s + f) / MathF.Max(e, 1e-20f);
        if (t < 0)
        {
            t = 0;
            s = Math.Clamp(-c / MathF.Max(a, 1e-20f), 0, 1);
        }
        else if (t > 1)
        {
            t = 1;
            s = Math.Clamp((b - c) / MathF.Max(a, 1e-20f), 0, 1);
        }
        first = new(1 - s, s);
        second = new(1 - t, t, 0);
        return r + d1 * s - d2 * t;
    }

    private void List(Vector3[] x)
    {
        listedOnce = true;
        ListBuilds++;
        Array.Copy(x, listed, vertexCount);
        float radius = reach + 2 * margin;
        var byTriangle = new Grid(cell, triangles.Length / 3, i => Box(x, triangles[3 * i], triangles[3 * i + 1], triangles[3 * i + 2]));
        var byEdge = new Grid(cell, edges.Length, i => Box(x, edges[i].A, edges[i].B, edges[i].B));
        Parallel.For(0, Chunks, chunk =>
        {
            var output = candidates[chunk];
            output.Clear();
            var seen = new HashSet<int>();
            for (int v = chunk * vertexCount / Chunks; v < (chunk + 1) * vertexCount / Chunks; v++)
            {
                seen.Clear();
                byTriangle.Visit(x[v], x[v], radius, t =>
                {
                    int a = triangles[3 * t], b = triangles[3 * t + 1], c = triangles[3 * t + 2];
                    if (!seen.Add(t) || Near(v, a) || Near(v, b) || Near(v, c))
                    {
                        return;
                    }
                    if (Vector3.DistanceSquared(x[v], TriangleSurface3D.ClosestPoint(x[v], x[a], x[b], x[c]).Point) < radius * radius)
                    {
                        output.Add(new(v, a, b, c, false));
                    }
                });
            }
            for (int e = chunk * edges.Length / Chunks; e < (chunk + 1) * edges.Length / Chunks; e++)
            {
                seen.Clear();
                var (p, q) = edges[e];
                byEdge.Visit(Vector3.Min(x[p], x[q]), Vector3.Max(x[p], x[q]), radius, other =>
                {
                    if (other <= e || !seen.Add(other))
                    {
                        return;
                    }
                    var (r, s) = edges[other];
                    if (Near(p, r) || Near(p, s) || Near(q, r) || Near(q, s))
                    {
                        return;
                    }
                    var pair = new Pair(p, q, r, s, true);
                    if (Separation(pair, x, out _, out _).LengthSquared() < radius * radius)
                    {
                        output.Add(pair);
                    }
                });
            }
        });

        static (Vector3, Vector3) Box(Vector3[] x, int a, int b, int c)
        {
            return (Vector3.Min(x[a], Vector3.Min(x[b], x[c])), Vector3.Max(x[a], Vector3.Max(x[b], x[c])));
        }
    }

    private bool Near(int a, int b) => Array.BinarySearch(neighbours[sewn[a]], sewn[b]) >= 0;
    private static List<Pair>[] Lists() => Enumerable.Range(0, Chunks).Select(_ => new List<Pair>()).ToArray();

    /// <summary>Uniform grid stored as a counting sort: cell starts, then item ids.</summary>
    private sealed class Grid
    {
        private readonly Vector3 origin;
        private readonly float size;
        private readonly int nx, ny, nz;
        private readonly int[] starts;
        private readonly int[] items;

        public Grid(float size, int count, Func<int, (Vector3 Low, Vector3 High)> box)
        {
            var boxes = new (Vector3 Low, Vector3 High)[count];
            Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
            for (int i = 0; i < count; i++)
            {
                boxes[i] = box(i);
                low = Vector3.Min(low, boxes[i].Low);
                high = Vector3.Max(high, boxes[i].High);
            }
            Vector3 extent = high - low;
            size = MathF.Max(size, MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) / 160);
            this.size = size;
            origin = low;
            nx = (int)(extent.X / size) + 1;
            ny = (int)(extent.Y / size) + 1;
            nz = (int)(extent.Z / size) + 1;
            starts = new int[nx * ny * nz + 1];
            foreach (var (from, to) in boxes)
            {
                Each(from, to, key => starts[key + 1]++);
            }
            for (int i = 1; i < starts.Length; i++)
            {
                starts[i] += starts[i - 1];
            }
            items = new int[starts[^1]];
            int[] next = starts[..^1];
            for (int i = 0; i < count; i++)
            {
                int item = i;
                Each(boxes[i].Low, boxes[i].High, key => items[next[key]++] = item);
            }
        }

        public void Visit(Vector3 low, Vector3 high, float radius, Action<int> visit)
        {
            Each(low - new Vector3(radius), high + new Vector3(radius), key =>
            {
                for (int i = starts[key]; i < starts[key + 1]; i++)
                {
                    visit(items[i]);
                }
            });
        }

        private void Each(Vector3 low, Vector3 high, Action<int> visit)
        {
            Vector3 a = (low - origin) / size;
            Vector3 b = (high - origin) / size;
            for (int k = Clamp(a.Z, nz); k <= Clamp(b.Z, nz); k++)
            {
                for (int j = Clamp(a.Y, ny); j <= Clamp(b.Y, ny); j++)
                {
                    for (int i = Clamp(a.X, nx); i <= Clamp(b.X, nx); i++)
                    {
                        visit((k * ny + j) * nx + i);
                    }
                }
            }

            static int Clamp(float value, int count) => Math.Clamp((int)MathF.Floor(value), 0, count - 1);
        }
    }
}
