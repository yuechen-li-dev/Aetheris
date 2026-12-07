using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

/// <summary>
/// A closed, outward triangle mesh made from the display tessellation, for mesh files (STL, OBJ) when the
/// chart-by-chart SurfaceMeshIR does not cover a face. The display tessellator samples each edge once and every face
/// along it uses those samples, so the faces weld into one shell; the result is accepted only when it is watertight,
/// manifold and consistently oriented, never patched.
/// </summary>
public static class DisplayClosedMesh
{

    public static bool TryBuild(BrepBody body, out TriangleMesh mesh, out string failure)
    {
        mesh = default!;
        var tessellation = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.ForViewport(body));
        if (!tessellation.IsSuccess)
        {
            failure = "display tessellation failed: " + string.Join("; ", tessellation.Diagnostics.Select(d => d.Message));
            return false;
        }
        // Display faces reuse the same edge samples, so welding only absorbs last-bit differences between them. It is
        // as coarse as single precision at the part's size, so an STL's float coordinates can't split or merge a vertex.
        var extent = tessellation.Value.FacePatches.SelectMany(p => p.Positions).Select(p => System.Math.Max(System.Math.Abs(p.X), System.Math.Max(System.Math.Abs(p.Y), System.Math.Abs(p.Z)))).DefaultIfEmpty(1d).Max();
        var Weld = System.Math.Max(1e-7, extent * 1e-6);
        var positions = new List<Point3D>();
        var ids = new Dictionary<(long, long, long), int>();
        var indices = new List<int>();
        int Id(Point3D p)
        {
            var key = ((long)System.Math.Round(p.X / Weld), (long)System.Math.Round(p.Y / Weld), (long)System.Math.Round(p.Z / Weld));
            if (!ids.TryGetValue(key, out var id)) { id = positions.Count; ids.Add(key, id); positions.Add(p); }
            return id;
        }
        foreach (var patch in tessellation.Value.FacePatches)
            for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
            {
                var a = Id(patch.Positions[patch.TriangleIndices[i]]);
                var b = Id(patch.Positions[patch.TriangleIndices[i + 1]]);
                var c = Id(patch.Positions[patch.TriangleIndices[i + 2]]);
                // A sliver whose corners weld together has no area: dropping it keeps the shell closed.
                if (a != b && b != c && a != c) indices.AddRange([a, b, c]);
            }
        mesh = Mesh(positions, indices);
        if (!TriangleMeshValidator.TryValidateClosed(mesh, out var report, out var invalid))
        {
            // A shell wound inside out is the same closed mesh: turn every triangle over.
            if (report is { HasValidSignedVolume: true, SignedVolume: < 0 })
            {
                for (var i = 0; i < indices.Count; i += 3) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
                mesh = Mesh(positions, indices);
                if (TriangleMeshValidator.TryValidateClosed(mesh, out _, out invalid)) { failure = ""; return true; }
            }
            failure = "the display mesh is not a closed oriented shell: " + invalid;
            return false;
        }
        failure = "";
        return true;
    }

    private static TriangleMesh Mesh(List<Point3D> positions, List<int> indices)
    {
        var normals = new Vector3D[positions.Count];
        for (var i = 0; i < indices.Count; i += 3)
        {
            var n = (positions[indices[i + 1]] - positions[indices[i]]).Cross(positions[indices[i + 2]] - positions[indices[i]]);
            foreach (var corner in new[] { indices[i], indices[i + 1], indices[i + 2] }) normals[corner] += n;
        }
        for (var i = 0; i < normals.Length; i++) normals[i] = normals[i].TryNormalize(out var unit) ? unit : new Vector3D(0, 0, 1);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            indices.SelectMany(BitConverter.GetBytes).Concat(positions.SelectMany(p => BitConverter.GetBytes(p.X).Concat(BitConverter.GetBytes(p.Y)).Concat(BitConverter.GetBytes(p.Z)))).ToArray()));
        return new(positions.ToArray(), normals, indices.ToArray(), new HashSet<(int, int)>(), hash);
    }
}
