using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

/// <summary>
/// Where a curved face's boundary runs on without a corner, three samples in a row can make a triangle of their own. It
/// lies in the boundary's plane, not in the surface's: it stands on edge, faces neither way, and the neighbour across
/// the edge can make the very same one. Each is traded away by flipping its one inner side.
/// </summary>
internal static class UprightEars
{
    // A chord triangle inside the angular tolerance leans a few degrees from its surface; one on edge leans a right angle.
    private const double Upright = 0.2;

    public static DisplayFaceMeshPatch Remove(DisplayFaceMeshPatch patch)
    {
        if (patch.Normals.Count != patch.Positions.Count) return patch;
        // A flip needs both the angular test and the two boundary sides.
        // Most patches have no angular candidate and need no adjacency map.
        var source = patch.TriangleIndices;
        var first = 0;
        while (first < source.Count && !UprightAt(source, first)) first += 3;
        if (first == source.Count) return patch;
        var corner = source.ToArray();
        // We ask for the opposite triangle only on a side used exactly twice.
        // XOR cancels the known owner, even as a flip removes and adds sides.
        // Count still distinguishes boundaries and non-manifold edges.
        var owners = new Dictionary<(int, int), (int Count, int Xor)>(corner.Length / 2);
        static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
        void Update(int t, int change)
        {
            for (var k = 0; k < 3; k++)
            {
                var key = Key(corner[t + k], corner[t + ((k + 1) % 3)]);
                ref var use = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(owners, key, out _);
                use.Count += change;
                use.Xor ^= t;
            }
        }
        for (var t = 0; t < corner.Length; t += 3) Update(t, 1);

        var queue = new Queue<int>(Enumerable.Range(0, corner.Length / 3).Select(t => 3 * t).Where(IsUprightEar));
        if (queue.Count == 0) return patch;
        var changed = false;
        for (var budget = corner.Length; budget > 0 && queue.TryDequeue(out var ear); budget--)
        {
            if (!IsUprightEar(ear)) continue;
            var inner = Enumerable.Range(0, 3).Single(k => owners[Key(corner[ear + k], corner[ear + ((k + 1) % 3)])].Count == 2);
            var tip = corner[ear + ((inner + 2) % 3)];
            var across = owners[Key(corner[ear + inner], corner[ear + ((inner + 1) % 3)])].Xor ^ ear;
            // The triangle across it says which way round is out; the ear cannot.
            var side = Enumerable.Range(0, 3).Single(k => Key(corner[across + k], corner[across + ((k + 1) % 3)]) == Key(corner[ear + inner], corner[ear + ((inner + 1) % 3)]));
            var (a, b, far) = (corner[across + side], corner[across + ((side + 1) % 3)], corner[across + ((side + 2) % 3)]);
            if (owners.TryGetValue(Key(tip, far), out var taken) && taken.Count > 0) continue;
            Update(ear, -1); Update(across, -1);
            (corner[ear], corner[ear + 1], corner[ear + 2]) = (a, tip, far);
            (corner[across], corner[across + 1], corner[across + 2]) = (tip, b, far);
            Update(ear, 1); Update(across, 1);
            queue.Enqueue(ear); queue.Enqueue(across);
            changed = true;
        }
        return changed ? patch with { TriangleIndices = corner, Cells = null } : patch;

        bool IsUprightEar(int t)
        {
            var inner = 0;
            for (var k = 0; k < 3; k++)
            {
                var uses = owners[Key(corner[t + k], corner[t + ((k + 1) % 3)])].Count;
                if (uses == 2) inner++;
                else if (uses != 1) return false;
            }
            return inner == 1 && UprightAt(corner, t);
        }

        bool UprightAt(IReadOnlyList<int> indices, int t)
        {
            var (a, b, c) = (indices[t], indices[t + 1], indices[t + 2]);
            var (p, q, r) = (patch.Positions[a], patch.Positions[b], patch.Positions[c]);
            var facing = (q - p).Cross(r - p);
            var normal = patch.Normals[a] + patch.Normals[b] + patch.Normals[c];
            var size = facing.Length * normal.Length;
            return size <= 0 || double.Abs(facing.Dot(normal)) < Upright * size;
        }
    }
}
