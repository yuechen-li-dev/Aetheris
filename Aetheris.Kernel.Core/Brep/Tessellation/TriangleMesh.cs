using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

/// <summary>Final derived triangle-only mesh.  It deliberately has no B-rep or trim knowledge.</summary>
public sealed record TriangleMesh(
    IReadOnlyList<Point3D> Positions,
    IReadOnlyList<Vector3D> Normals,
    IReadOnlyList<int> TriangleIndices,
    IReadOnlySet<(int A, int B)> HardEdges,
    string DeterministicHash)
{
    // Exclusive index offsets in outer-then-void order. Vertex welding for STL
    // preserves triangle order, so the same partition is checked after rounding.
    internal IReadOnlyList<int>? ShellIndexEnds { get; init; }
}

public sealed record TriangleMeshTopologyReport(
    bool IsWatertight,
    bool IsConnected,
    bool IsOutwardOriented,
    int CrackCount,
    int NonManifoldEdgeCount,
    int DuplicateTriangleCount,
    int ZeroAreaTriangleCount,
    int TriangleCount,
    int VertexCount,
    double SignedVolume)
{
    public int OrientationConflictEdgeCount { get; init; }
    public int NonManifoldVertexCount { get; init; }
    public bool IsConsistentlyOriented { get; init; }
    public bool HasValidSignedVolume { get; init; }
}

public static class TriangleMeshValidator
{
    private const double AreaEpsilon = 1e-18d;

    public static bool TryValidateClosed(TriangleMesh mesh, out TriangleMeshTopologyReport report, out string? failure)
    {
        var edges = new Dictionary<(int A, int B), (int Count, int Balance)>();
        var triangles = new HashSet<(int A, int B, int C)>();
        const int Unseen = int.MinValue;
        var parentOrSize = new int[mesh.Positions.Count];
        Array.Fill(parentOrSize, Unseen);
        var components = 0;
        var zero = 0; var duplicate = 0;
        if (mesh.Positions.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)))
        { failure = "Triangle mesh contains a nonfinite position."; report = Empty(mesh); return false; }
        for (var i = 0; i < mesh.TriangleIndices.Count; i += 3)
        {
            if (i + 2 >= mesh.TriangleIndices.Count) { failure = "Triangle index buffer is not a multiple of three."; report = Empty(mesh); return false; }
            var a = mesh.TriangleIndices[i]; var b = mesh.TriangleIndices[i + 1]; var c = mesh.TriangleIndices[i + 2];
            if (a < 0 || b < 0 || c < 0 || a >= mesh.Positions.Count || b >= mesh.Positions.Count || c >= mesh.Positions.Count) { failure = "Triangle references an invalid vertex."; report = Empty(mesh); return false; }
            var (low, middle, high) = (a, b, c);
            if (low > middle) (low, middle) = (middle, low);
            if (middle > high) (middle, high) = (high, middle);
            if (low > middle) (low, middle) = (middle, low);
            if (!triangles.Add((low, middle, high))) duplicate++;
            if (((mesh.Positions[b] - mesh.Positions[a]).Cross(mesh.Positions[c] - mesh.Positions[a])).Length <= AreaEpsilon) zero++;
            AddEdge(a, b); AddEdge(b, c); AddEdge(c, a);
            Join(a, b);
            Join(b, c);
        }
        var cracks = edges.Count(pair => pair.Value.Count == 1);
        var nonmanifold = edges.Count(pair => pair.Value.Count != 2);
        var conflicts = edges.Count(pair => pair.Value.Count == 2 && pair.Value.Balance != 0);
        var connected = components == 1;
        var volume = SignedVolume(mesh, 0, mesh.TriangleIndices.Count);
        var shellLayoutValid = mesh.ShellIndexEnds is { } ends ? CheckShells(ends) : connected;
        var consistent = cracks == 0 && nonmanifold == 0 && conflicts == 0;
        var splitFans = consistent && duplicate == 0 && zero == 0 ? CountSplitVertexFans(mesh) : 0;
        var validVolume = consistent && splitFans == 0 && shellLayoutValid && duplicate == 0 && zero == 0 && double.IsFinite(volume);
        var outward = validVolume && volume > 0d;
        report = new TriangleMeshTopologyReport(outward, connected, outward, cracks, nonmanifold, duplicate, zero,
            mesh.TriangleIndices.Count / 3, mesh.Positions.Count, volume)
        { OrientationConflictEdgeCount = conflicts, NonManifoldVertexCount = splitFans, IsConsistentlyOriented = consistent, HasValidSignedVolume = validVolume };
        failure = report.IsWatertight ? null : $"Triangle mesh topology failed: cracks={cracks}, nonmanifold={nonmanifold}, nonmanifoldVertices={splitFans}, orientationConflicts={conflicts}, duplicates={duplicate}, zeroArea={zero}, connected={connected}, signedVolumeValid={validVolume}, signedVolume={volume:R}.";
        return report.IsWatertight;

        bool CheckShells(IReadOnlyList<int> ends)
        {
            if (ends.Count != components || ends.Count == 0 || ends[^1] != mesh.TriangleIndices.Count) return false;
            var roots = new HashSet<int>();
            var start = 0;
            foreach (var end in ends)
            {
                if (end <= start || end > mesh.TriangleIndices.Count || end % 3 != 0) return false;
                var root = Root(mesh.TriangleIndices[start]);
                if (!roots.Add(root)) return false;
                for (var i = start; i < end; i += 3)
                    if (Root(mesh.TriangleIndices[i]) != root) return false;
                var signed = SignedVolume(mesh, start, end);
                if (!double.IsFinite(signed) || (start == 0 ? signed <= 0 : signed >= 0)) return false;
                start = end;
            }
            return true;
        }

        void AddEdge(int x, int y)
        {
            var edge = x < y ? (x, y) : (y, x);
            var old = edges.GetValueOrDefault(edge);
            edges[edge] = (old.Count + 1, old.Balance + (x < y ? 1 : -1));
        }

        // Track connectivity as triangles arrive. A negative root stores the
        // component size, and unused positions never enter a component.
        int Root(int vertex)
        {
            if (parentOrSize[vertex] == Unseen)
            {
                parentOrSize[vertex] = -1;
                components++;
                return vertex;
            }
            var root = vertex;
            while (parentOrSize[root] >= 0) root = parentOrSize[root];
            while (vertex != root)
            {
                var next = parentOrSize[vertex];
                parentOrSize[vertex] = root;
                vertex = next;
            }
            return root;
        }

        void Join(int a, int b)
        {
            var first = Root(a);
            var second = Root(b);
            if (first == second) return;
            if (parentOrSize[first] > parentOrSize[second]) (first, second) = (second, first);
            parentOrSize[first] += parentOrSize[second];
            parentOrSize[second] = first;
            components--;
        }
    }

    private static TriangleMeshTopologyReport Empty(TriangleMesh mesh) => new(false, false, false, 0, 0, 0, 0, mesh.TriangleIndices.Count / 3, mesh.Positions.Count, 0d);

    private static int CountSplitVertexFans(TriangleMesh mesh)
    {
        // At an edge-closed, consistently oriented vertex, the incident
        // triangle corners must form one cycle.
        var links = new List<(int From, int To)>?[mesh.Positions.Count];
        for (var i = 0; i < mesh.TriangleIndices.Count; i += 3)
        {
            var a = mesh.TriangleIndices[i]; var b = mesh.TriangleIndices[i + 1]; var c = mesh.TriangleIndices[i + 2];
            (links[a] ??= []).Add((b, c));
            (links[b] ??= []).Add((c, a));
            (links[c] ??= []).Add((a, b));
        }
        var count = 0;
        foreach (var fan in links)
        {
            if (fan is null || fan.Count < 6) continue;
            var successors = fan.ToDictionary(corner => corner.From, corner => corner.To);
            var start = fan[0].From;
            var next = successors[start];
            var visited = 1;
            while (next != start && visited < fan.Count)
            {
                next = successors[next];
                visited++;
            }
            if (visited != fan.Count) count++;
        }
        return count;
    }

    private static double SignedVolume(TriangleMesh mesh, int start, int end)
    {
        if (start == end) return 0;
        // A nearby anchor avoids cancellation for closed parts far from world
        // zero. This is numerical conditioning, not a closure/orientation proof.
        var origin = mesh.Positions[mesh.TriangleIndices[start]];
        var volume = 0d; var compensation = 0d;
        for (var i = start; i < end; i += 3)
        {
            var a = mesh.Positions[mesh.TriangleIndices[i]]; var b = mesh.Positions[mesh.TriangleIndices[i + 1]]; var c = mesh.Positions[mesh.TriangleIndices[i + 2]];
            var term = (a - origin).Dot((b - origin).Cross(c - origin)) / 6d;
            var corrected = term - compensation;
            var next = volume + corrected;
            compensation = (next - volume) - corrected;
            volume = next;
        }
        return volume;
    }
}
