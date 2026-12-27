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
        var corner = patch.TriangleIndices.ToArray();
        var owners = new Dictionary<(int, int), List<int>>();
        static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
        void Own(int t) { for (var k = 0; k < 3; k++) { var key = Key(corner[t + k], corner[t + ((k + 1) % 3)]); if (!owners.TryGetValue(key, out var list)) owners[key] = list = []; list.Add(t); } }
        void Disown(int t) { for (var k = 0; k < 3; k++) owners[Key(corner[t + k], corner[t + ((k + 1) % 3)])].Remove(t); }
        for (var t = 0; t < corner.Length; t += 3) Own(t);

        var queue = new Queue<int>(Enumerable.Range(0, corner.Length / 3).Select(t => 3 * t).Where(IsUprightEar));
        if (queue.Count == 0) return patch;
        var changed = false;
        for (var budget = corner.Length; budget > 0 && queue.TryDequeue(out var ear); budget--)
        {
            if (!IsUprightEar(ear)) continue;
            var inner = Enumerable.Range(0, 3).Single(k => owners[Key(corner[ear + k], corner[ear + ((k + 1) % 3)])].Count == 2);
            var tip = corner[ear + ((inner + 2) % 3)];
            var across = owners[Key(corner[ear + inner], corner[ear + ((inner + 1) % 3)])].Single(t => t != ear);
            // The triangle across it says which way round is out; the ear cannot.
            var side = Enumerable.Range(0, 3).Single(k => Key(corner[across + k], corner[across + ((k + 1) % 3)]) == Key(corner[ear + inner], corner[ear + ((inner + 1) % 3)]));
            var (a, b, far) = (corner[across + side], corner[across + ((side + 1) % 3)], corner[across + ((side + 2) % 3)]);
            if (owners.TryGetValue(Key(tip, far), out var taken) && taken.Count > 0) continue;
            Disown(ear); Disown(across);
            (corner[ear], corner[ear + 1], corner[ear + 2]) = (a, tip, far);
            (corner[across], corner[across + 1], corner[across + 2]) = (tip, b, far);
            Own(ear); Own(across);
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
            if (inner != 1) return false;
            var (p, q, r) = (patch.Positions[corner[t]], patch.Positions[corner[t + 1]], patch.Positions[corner[t + 2]]);
            var facing = (q - p).Cross(r - p);
            var normal = patch.Normals[corner[t]] + patch.Normals[corner[t + 1]] + patch.Normals[corner[t + 2]];
            var size = facing.Length * normal.Length;
            return size <= 0 || double.Abs(facing.Dot(normal)) < Upright * size;
        }
    }
}
