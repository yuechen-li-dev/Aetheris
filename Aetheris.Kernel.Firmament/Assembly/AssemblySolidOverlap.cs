using System.Runtime.CompilerServices;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>Two parts that are solid in the same place. The witness lies at least DepthMm inside both.</summary>
internal sealed record AssemblyOverlap(AssemblyInstanceIr A, AssemblyInstanceIr B, Point3D Witness, double DepthMm);
internal readonly record struct OverlapResult(Vector3D Offset, OverlapWitness? Witness);
internal sealed record OverlapWitness(Point3D Point, double DepthMm);

/// <summary>
/// Finds parts whose solids overlap, for any surfaces. An overlap is reported only with a point proved to lie inside both
/// solids: farther from each display mesh than that mesh can be from its surface. Where the surfaces do not cross, points are
/// sampled, so a small overlap can be missed; one that is not there is never reported. A declared press fit or thread permits the ring between its two radii.
/// </summary>
/// <param name="content">The content key of each definition, by which a session reuses its meshes and the pairs that did not change.</param>
internal sealed class AssemblySolidOverlap(AssemblyIr ir, AssemblyExecutedGeometry geometry, AssemblyContactGeometry surfaces,
    AssemblyDefinitionCache? cache = null, IReadOnlyDictionary<string, string>? content = null)
{
    private const double Touch = 1e-5;
    // Less than a micrometre is how a part rests on another, not a mistake.
    private const double Least = 1e-3;
    private const int SamplesPerSide = 600;

    private sealed record Placed(AssemblyInstanceIr Part, OverlapMesh Mesh, Transform3D World, Transform3D Local, Point3D Min, Point3D Max, int Basis = -1, Vector3D Offset = default)
    {
        internal double? Depth(Point3D world) { var p = Local.Apply(world); return Mesh.Contains(p) ? Mesh.Clearance(p) : null; }
    }

    /// <summary>A ring around an axis where a declared fit lets two parts overlap.</summary>
    private readonly record struct Ring(Point3D Origin, Vector3D Axis, double Inner, double Outer)
    {
        internal bool Holds(Point3D p) { var d = p - Origin; var r = (d - Axis * d.Dot(Axis)).Length; return r >= Inner - Touch && r <= Outer + Touch; }
    }

    /// <param name="notChecked">Pairs whose boxes overlap but where a part has a face that cannot be meshed.</param>
    internal IReadOnlyList<AssemblyOverlap> Find(out IReadOnlyList<string> notChecked)
    {
        var parts = ir.Instances.Where(i => geometry.InstanceBodies.ContainsKey(i.StableId) && i.ResolvedTransform is not null).OrderBy(i => i.StableId, StringComparer.Ordinal).ToArray();
        notChecked = [];
        if (parts.Length < 2) return [];
        var definitions = parts.Select(p => p.DefinitionIdentity).Distinct(StringComparer.Ordinal).ToArray();
        var built = KernelParallel.Map(definitions.Where(d => Key(d) is not { } key || !cache!.OverlapMeshes.Contains(key)).ToArray(),
            d => (Definition: d, Mesh: geometry.DefinitionBodies.TryGetValue(d, out var body) ? OverlapMesh.Create(body, f => surfaces.Patch(d, f)) : null)).ToDictionary(p => p.Definition, p => p.Mesh, StringComparer.Ordinal);
        var meshes = definitions.ToDictionary(d => d, d => Key(d) is { } key ? cache!.OverlapMeshes.GetOrAdd(key, () => built[d]) : built[d], StringComparer.Ordinal);
        var missing = new List<string>();
        // Translation is added last by Apply. Rotate the actual mesh once per basis so
        // the clipped sampling box stays as tight as transforming every triangle.
        var bounds = new Dictionary<(string, Vector3D, Vector3D, Vector3D), (Point3D Min, Point3D Max, int Id)>();
        var placed = new List<Placed>();
        foreach (var part in parts)
        {
            if (meshes[part.DefinitionIdentity] is not { } mesh) { missing.Add(part.Path.ToString()); continue; }
            var matrix = part.ResolvedTransform!.Matrix;
            var world = Transform3D.FromRowMajor(matrix);
            var offset = new Vector3D(matrix[12], matrix[13], matrix[14]);
            var affine = matrix[3] == 0 && matrix[7] == 0 && matrix[11] == 0 && matrix[15] == 1;
            var basis = (part.DefinitionIdentity, Row(0), Row(4), Row(8));
            Vector3D Row(int i) => new(matrix[i], matrix[i + 1], matrix[i + 2]);
            if (!affine)
            {
                var (lo, hi) = Extents(mesh, world);
                placed.Add(new(part, mesh, world, world.Inverse(), lo, hi));
                continue;
            }
            if (!bounds.TryGetValue(basis, out var box))
            {
                var rotation = world.ToRowMajor();
                rotation[12] = rotation[13] = rotation[14] = 0;
                var (lo, hi) = Extents(mesh, Transform3D.FromRowMajor(rotation));
                bounds.Add(basis, box = (lo, hi, bounds.Count));
            }
            placed.Add(new(part, mesh, world, world.Inverse(), box.Min + offset, box.Max + offset, box.Id, offset));
        }
        notChecked = missing;
        var fits = ir.Contacts.Where(c => c.Fit is { Limits.Rule: AssemblyFitRule.Interference or AssemblyFitRule.Thread })
            .ToLookup(c => Ordered(c.AOccurrenceId, c.BOccurrenceId));
        var pairs = Candidates(placed);
        var representatives = new Dictionary<(int, int, Vector3D), int>();
        var checks = new List<Check>();
        var index = new int[pairs.Count];
        for (var i = 0; i < pairs.Count; i++)
        {
            var (left, right) = pairs[i];
            var a = placed[left]; var b = placed[right];
            var rings = fits[Ordered(a.Part.StableId, b.Part.StableId)].Select(c => Allowance(a.Part, b.Part, c)).ToArray();
            var delta = b.Offset - a.Offset;
            // Sampling uses world axes. Only common translations preserve that search.
            // Fit allowances have world-space origins and stay occurrence specific.
            var relative = rings.Length == 0 && a.Basis >= 0 && b.Basis >= 0 && ExactShift(a.Offset, b.Offset, delta);
            if (relative && !representatives.TryAdd((a.Basis, b.Basis, delta), checks.Count))
            {
                index[i] = representatives[(a.Basis, b.Basis, delta)];
                continue;
            }
            index[i] = checks.Count;
            checks.Add(new(a, b, rings, PairKey(a, b, rings, relative ? delta : null)));
        }

        var changed = checks.Where(c => c.Key is null || !cache!.Overlaps.Contains(c.Key)).ToArray();
        // Face placement populates a shared map. Finish that work before parallel mesh tests.
        var shallow = changed.Select(c => Shallow(c.A, c.B, c.Rings)).ToArray();
        var found = KernelParallel.Map(Enumerable.Range(0, changed.Length).ToArray(),
            i => shallow[i] ?? Deep(changed[i].A, changed[i].B, changed[i].Rings));
        for (var i = 0; i < changed.Length; i++) changed[i].Result = new(changed[i].A.Offset, found[i]);
        foreach (var check in checks)
            if (check.Key is { } key) check.Result = cache!.Overlaps.GetOrAdd(key, () => check.Result);

        var result = new List<AssemblyOverlap>();
        var repeatedHits = 0;
        for (var i = 0; i < pairs.Count; i++)
        {
            var check = checks[index[i]];
            if (check.Result.Witness is not { } witness) continue;
            var a = placed[pairs[i].A]; var b = placed[pairs[i].B];
            // A positive requires a witness in this placement, even after a session edit.
            if (check.Result.Offset != a.Offset)
            {
                repeatedHits++;
                var hit = Shallow(a, b, check.Rings) ?? Deep(a, b, check.Rings);
                if (hit is null) continue;
                witness = hit;
            }
            result.Add(new(a.Part, b.Part, witness.Point, witness.DepthMm));
        }
        BuildPerfTrace.Count("overlap.candidates", pairs.Count);
        BuildPerfTrace.Count("overlap.relativeReuse", pairs.Count - checks.Count);
        BuildPerfTrace.Count("overlap.sessionReuse", checks.Count - changed.Length);
        BuildPerfTrace.Count("overlap.evaluated", changed.Length + repeatedHits);
        return result;
    }

    private sealed class Check(Placed a, Placed b, Ring[] rings, string? key)
    {
        internal readonly Placed A = a, B = b;
        internal readonly Ring[] Rings = rings;
        internal readonly string? Key = key;
        internal OverlapResult Result;
    }

    private static (string, string) Ordered(string a, string b) => string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);

    private static (Point3D Min, Point3D Max) Extents(OverlapMesh mesh, Transform3D world) =>
        AssemblyContactGeometry.Bounds(mesh.Triangles.SelectMany(t => new[] { world.Apply(t.A), world.Apply(t.B), world.Apply(t.C) }));

    private static List<(int A, int B)> Candidates(List<Placed> parts)
    {
        var pairs = new List<(int, int)>();
        if (parts.Count < 2) return pairs;
        // Sweep the axis with the most spread relative to part size.
        static double At(Point3D p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
        var axis = Enumerable.Range(0, 3).MaxBy(k =>
            (parts.Max(p => At(p.Max, k)) - parts.Min(p => At(p.Min, k))) /
            Math.Max(Touch, parts.Sum(p => At(p.Max, k) - At(p.Min, k))));
        var order = Enumerable.Range(0, parts.Count).OrderBy(i => At(parts[i].Min, axis)).ToArray();
        long visited = 0;
        for (var i = 0; i < order.Length; i++)
        {
            var a = parts[order[i]];
            var end = At(a.Max, axis);
            for (var j = i + 1; j < order.Length; j++)
            {
                var b = parts[order[j]];
                if (end - At(b.Min, axis) <= Touch) break;
                visited++;
                if (Meet(a, b) is not null)
                    pairs.Add(order[i] < order[j] ? (order[i], order[j]) : (order[j], order[i]));
            }
        }
        BuildPerfTrace.Count("overlap.axisCandidates", visited);
        pairs.Sort(); // Preserve stable occurrence order and the direction of the mesh test.
        return pairs;
    }

    // Error-free subtraction residual (TwoDiff). Distinct offsets must never
    // coalesce just because their differences round to the same double.
    private static bool ExactShift(Vector3D a, Vector3D b, Vector3D delta)
    {
        return Exact(b.X, a.X, delta.X) && Exact(b.Y, a.Y, delta.Y) && Exact(b.Z, a.Z, delta.Z);

        static bool Exact(double x, double y, double d)
        {
            var v = x - d;
            return double.IsFinite(d) && (x - (d + v)) + (v - y) == 0;
        }
    }

    /// <summary>The least distance found between two parts, or 0 when it is too small to tell. Points are sampled, so the parts can be nearer.</summary>
    internal double? Gap(AssemblyInstanceIr a, AssemblyInstanceIr b)
    {
        if (Place(a) is not { } one || Place(b) is not { } two) return null;
        var least = double.MaxValue; var sure = double.MaxValue; // the distance to the mesh, and that less what the mesh may be off by
        foreach (var (from, into) in new[] { (one, two), (two, one) })
        {
            var corners = from.Mesh.Triangles.SelectMany(t => new[] { t.A, t.B, t.C }).Distinct().Take(4000).Select(from.World.Apply);
            foreach (var p in Samples(from, from.Min, from.Max).Select(s => s.Point).Concat(corners))
            {
                var near = into.Mesh.Nearest(into.Local.Apply(p), least + into.Mesh.Slack);
                least = Math.Min(least, near.Distance); sure = Math.Min(sure, near.Distance - near.Slack - from.Mesh.Slack);
            }
        }
        return sure <= Least ? 0 : least;

        Placed? Place(AssemblyInstanceIr part)
        {
            if (!geometry.DefinitionBodies.TryGetValue(part.DefinitionIdentity, out var body) || part.ResolvedTransform is null) return null;
            if (!local.TryGetValue(part.DefinitionIdentity, out var mesh)) local[part.DefinitionIdentity] = mesh = OverlapMesh.Create(body, f => surfaces.Patch(part.DefinitionIdentity, f));
            if (mesh is null) return null;
            var world = Transform3D.FromRowMajor(part.ResolvedTransform.Matrix);
            var (min, max) = AssemblyContactGeometry.Bounds(mesh.Triangles.SelectMany(t => new[] { world.Apply(t.A), world.Apply(t.B), world.Apply(t.C) }));
            return new(part, mesh, world, world.Inverse(), min, max);
        }
    }
    private readonly Dictionary<string, OverlapMesh?> local = new(StringComparer.Ordinal);

    private string? Key(string definition) => cache is null ? null : content?.GetValueOrDefault(definition);

    private string? PairKey(Placed a, Placed b, Ring[] rings, Vector3D? delta)
    {
        if (Key(a.Part.DefinitionIdentity) is not { } ka || Key(b.Part.DefinitionIdentity) is not { } kb) return null;
        var ma = a.Part.ResolvedTransform!.Matrix; var mb = b.Part.ResolvedTransform!.Matrix;
        if (delta is { } d)
            return string.Join('|', "relative", ka, Numbers(ma.Take(12)), kb, Numbers(mb.Take(12)), Numbers([d.X, d.Y, d.Z]));
        return string.Join('|', new[] { "absolute", ka, Numbers(ma), kb, Numbers(mb) }
            .Concat(rings.Select(r => Numbers([r.Origin.X, r.Origin.Y, r.Origin.Z, r.Axis.X, r.Axis.Y, r.Axis.Z, r.Inner, r.Outer]))));
    }

    private static string Numbers(IEnumerable<double> values) => string.Join(',', values.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));

    private Ring Allowance(AssemblyInstanceIr a, AssemblyInstanceIr b, AssemblyContactIr c)
    {
        var owner = c.AOccurrenceId == a.StableId ? a : b;
        var cylinder = surfaces.Place(owner, c.Faces[0].AFace)!.Surface.Cylinder!.Value;
        var axis = cylinder.Axis.ToVector();
        return new Ring(cylinder.Origin, axis / axis.Length, c.Fit!.BoreDiameterMm / 2, c.Fit.ShaftDiameterMm / 2);
    }

    private static (Point3D Min, Point3D Max)? Meet(Placed a, Placed b)
    {
        var min = new Point3D(Math.Max(a.Min.X, b.Min.X), Math.Max(a.Min.Y, b.Min.Y), Math.Max(a.Min.Z, b.Min.Z));
        var max = new Point3D(Math.Min(a.Max.X, b.Max.X), Math.Min(a.Max.Y, b.Max.Y), Math.Min(a.Max.Z, b.Max.Z));
        return max.X - min.X > Touch && max.Y - min.Y > Touch && max.Z - min.Z > Touch ? (min, max) : null;
    }

    /// <summary>
    /// Two facing planes, or a shaft in a bore, that pass each other by less than a mesh can resolve. The gap comes from the exact
    /// surfaces. Halfway between them, a point is inside a part when no other face of that part is as near.
    /// </summary>
    private OverlapWitness? Shallow(Placed a, Placed b, Ring[] allowed)
    {
        const double deepest = .5;
        var bFaces = b.Mesh.Faces.Select(id => surfaces.Place(b.Part, id)).OfType<AssemblyContactGeometry.Face>().Where(f => f.IsPlane || f.IsCylinder).ToArray();
        foreach (var fa in a.Mesh.Faces.Select(id => surfaces.Place(a.Part, id)).OfType<AssemblyContactGeometry.Face>().Where(f => f.IsPlane || f.IsCylinder))
            foreach (var fb in bFaces)
            {
                if (fa.IsPlane != fb.IsPlane || !AssemblyContactFinder.Near(fa.Min, fa.Max, fb.Min, fb.Max, deepest)) continue;
                var between = new List<Point3D>();
                if (AssemblyContactGeometry.Meet(fa, fb, deepest, between) is not { Gap: < -Least and var gap }) continue;
                foreach (var q in between.Where(q => !allowed.Any(r => r.Holds(q))).Take(64))
                    if (a.Mesh.Clear(a.Local.Apply(q), -gap, fa.Id) && b.Mesh.Clear(b.Local.Apply(q), -gap, fb.Id)) return new(q, -gap / 2);
            }
        return null;
    }

    private static OverlapWitness? Deep(Placed a, Placed b, Ring[] allowed)
    {
        var (min, max) = Meet(a, b)!.Value;
        return Crossing(a, b) ?? Crossing(b, a) ?? Side(a, b) ?? Side(b, a);

        // Where two solids cross, an edge of one mesh goes through the other. Just inside both surfaces there is the overlap, however
        // small it is beside the parts.
        OverlapWitness? Crossing(Placed from, Placed into)
        {
            var tries = 0;
            foreach (var t in from.Mesh.Triangles)
            {
                Point3D pa = from.World.Apply(t.A), pb = from.World.Apply(t.B), pc = from.World.Apply(t.C);
                if (Outside(pa, pb, pc, min, max)) continue;
                var normal = from.World.Apply(t.Normal);
                foreach (var (p, q) in new[] { (pa, pb), (pb, pc), (pc, pa) })
                {
                    if (Outside(p, q, q, min, max)) continue;
                    foreach (var (at, face) in into.Mesh.Pierced(into.Local.Apply(p), into.Local.Apply(q), t.Slack))
                    {
                        var x = into.World.Apply(at); var inward = normal + into.World.Apply(face);
                        if (allowed.Any(r => r.Holds(x))) continue;
                        if (++tries > 200) return null;
                        foreach (var step in new[] { .5, .2, .05 })
                        {
                            var w = x - inward * step;
                            if (!allowed.Any(r => r.Holds(w)) && from.Depth(w) is { } one and > Least && into.Depth(w) is { } other and > Least) return new(w, Math.Min(one, other));
                        }
                    }
                }
            }
            return null;
        }

        // Every point of a's surface that lies in b shows an overlap just under that surface.
        OverlapWitness? Side(Placed from, Placed into)
        {
            foreach (var (p, normal) in Samples(from, min, max))
            {
                var inside = into.Local.Apply(p); var contained = into.Mesh.Contains(inside);
                // Most points are outside and far away: look no farther than the coincident case needs.
                var nearest = into.Mesh.Nearest(inside, contained ? double.MaxValue : Touch + into.Mesh.Slack);
                double[] steps;
                if (nearest.Distance > Touch && contained) steps = [nearest.Distance / 2, nearest.Distance / 8];
                // One surface on the other, with both parts' material on the same side.
                else if (nearest.Distance <= nearest.Slack + Touch && into.World.Apply(nearest.Normal).Dot(normal) > .99) steps = [.02, .2, 2];
                else continue;
                foreach (var step in steps)
                {
                    var q = p - normal * step;
                    if (allowed.Any(r => r.Holds(q))) continue;
                    if (from.Depth(q) is { } one and > Least && into.Depth(q) is { } other and > Least) return new(q, Math.Min(one, other));
                }
            }
            return null;
        }
    }

    private static bool Outside(Point3D a, Point3D b, Point3D c, Point3D min, Point3D max) =>
        Math.Max(a.X, Math.Max(b.X, c.X)) < min.X || Math.Min(a.X, Math.Min(b.X, c.X)) > max.X || Math.Max(a.Y, Math.Max(b.Y, c.Y)) < min.Y
        || Math.Min(a.Y, Math.Min(b.Y, c.Y)) > max.Y || Math.Max(a.Z, Math.Max(b.Z, c.Z)) < min.Z || Math.Min(a.Z, Math.Min(b.Z, c.Z)) > max.Z;

    /// <summary>Points spread over the part of a surface inside a box, each with its outward normal.</summary>
    private static IEnumerable<(Point3D Point, Vector3D Normal)> Samples(Placed part, Point3D min, Point3D max)
    {
        var pieces = new List<(Point3D A, Point3D B, Point3D C, Vector3D Normal)>(); var total = 0d;
        foreach (var t in part.Mesh.Triangles)
        {
            var (a, b, c) = (part.World.Apply(t.A), part.World.Apply(t.B), part.World.Apply(t.C));
            if (Outside(a, b, c, min, max)) continue;
            var polygon = Clip([a, b, c], min, max);
            var normal = part.World.Apply(t.Normal);
            for (var i = 1; i + 1 < polygon.Count; i++)
            {
                var area = (polygon[i] - polygon[0]).Cross(polygon[i + 1] - polygon[0]).Length / 2;
                if (area > 1e-12) { pieces.Add((polygon[0], polygon[i], polygon[i + 1], normal)); total += area; }
            }
        }
        if (pieces.Count == 0) yield break;
        // The middle of each piece first, then a finer pass over the large ones.
        var stride = Math.Max(1, pieces.Count / (SamplesPerSide / 2));
        for (var i = 0; i < pieces.Count; i += stride) yield return (At(pieces[i], 1 / 3d, 1 / 3d), pieces[i].Normal);
        foreach (var piece in pieces)
        {
            var share = (piece.B - piece.A).Cross(piece.C - piece.A).Length / 2 / total * SamplesPerSide / 2;
            var n = (int)Math.Min(16, Math.Sqrt(share));
            if (n < 2) continue;
            for (var i = 0; i < n; i++)
                for (var j = 0; j < n - i; j++) yield return (At(piece, (i + 1 / 3d) / n, (j + 1 / 3d) / n), piece.Normal);
        }

        static Point3D At((Point3D A, Point3D B, Point3D C, Vector3D Normal) t, double u, double v) => t.A + (t.B - t.A) * u + (t.C - t.A) * v;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static List<Point3D> Clip(List<Point3D> polygon, Point3D min, Point3D max)
    {
        for (var side = 0; side < 6 && polygon.Count > 0; side++)
        {
            double Inside(Point3D p) => side switch { 0 => p.X - min.X, 1 => max.X - p.X, 2 => p.Y - min.Y, 3 => max.Y - p.Y, 4 => p.Z - min.Z, _ => max.Z - p.Z };
            if (polygon.TrueForAll(p => Inside(p) >= 0)) continue;
            var next = new List<Point3D>(polygon.Count + 1);
            for (var i = 0; i < polygon.Count; i++)
            {
                var p = polygon[i]; var q = polygon[(i + 1) % polygon.Count]; var dp = Inside(p); var dq = Inside(q);
                if (dp >= 0) next.Add(p);
                if (dp > 0 && dq < 0 || dp < 0 && dq > 0) next.Add(p + (q - p) * (dp / (dp - dq)));
            }
            polygon = next;
        }
        return polygon;
    }
}

/// <summary>
/// A part's display mesh in a box tree. Slack is how far a triangle can be from the surface it stands for: zero on a plane, and
/// otherwise twice the sagitta of its three edges, added up. The sagitta follows from the surface normals at the corners.
/// </summary>
internal sealed class OverlapMesh
{
    internal readonly record struct Triangle(Point3D A, Point3D B, Point3D C, Vector3D Normal, double Slack, int Face);
    private readonly record struct Node(Point3D Min, Point3D Max, double Slack, int Start, int Count, int Right);
    // Three directions that no ordinary part is aligned with.
    private static readonly Vector3D[] Rays = [Unit(.5377, .8319, .1373), Unit(-.7269, .2137, .6528), Unit(.1791, -.4583, .8706)];

    internal Triangle[] Triangles { get; }
    internal int[] Faces { get; }
    internal double Slack { get; }
    private readonly List<Node> nodes = [];

    private OverlapMesh(Triangle[] triangles) { Triangles = triangles; Faces = triangles.Select(t => t.Face).Distinct().ToArray(); Slack = triangles.Max(t => t.Slack); Build(0, triangles.Length); }

    /// <summary>Null when a face has no mesh, because the solid is then open.</summary>
    internal static OverlapMesh? Create(BrepBody body, Func<int, Core.Brep.Tessellation.DisplayFaceMeshPatch?> mesh)
    {
        var triangles = new List<Triangle>();
        foreach (var face in body.Topology.Faces)
        {
            if (mesh(face.Id.Value) is not { TriangleIndices.Count: > 0 } patch) return null;
            var flat = body.TryGetFaceSurfaceGeometry(face.Id, out var surface) && surface?.Kind == SurfaceGeometryKind.Plane;
            for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
            {
                var (ia, ib, ic) = (patch.TriangleIndices[i], patch.TriangleIndices[i + 1], patch.TriangleIndices[i + 2]);
                var (a, b, c) = (patch.Positions[ia], patch.Positions[ib], patch.Positions[ic]);
                var n = (b - a).Cross(c - a); var size = n.Length; if (size == 0) continue;
                n *= 1 / size;
                var (na, nb, nc) = (patch.Normals[ia], patch.Normals[ib], patch.Normals[ic]);
                if (n.Dot(na + nb + nc) < 0) n = -n;
                triangles.Add(new(a, b, c, n, flat ? 1e-7 : 1e-6 + Sag(b - a, na, nb) + Sag(c - b, nb, nc) + Sag(a - c, nc, na), face.Id.Value));
            }
        }
        return triangles.Count == 0 ? null : new(triangles.ToArray());

        // On an arc, a chord leaves the tangent plane at its end by four times its sagitta. An edge along a straight ruling does not leave it.
        static double Sag(Vector3D edge, Vector3D from, Vector3D to) => Math.Max(Math.Abs(edge.Dot(from)), Math.Abs(edge.Dot(to))) / 2;
    }

    private int Build(int start, int count)
    {
        var (min, max) = AssemblyContactGeometry.Bounds(Triangles.Skip(start).Take(count).SelectMany(t => new[] { t.A, t.B, t.C }));
        var slack = 0d; for (var i = start; i < start + count; i++) slack = Math.Max(slack, Triangles[i].Slack);
        var index = nodes.Count; nodes.Add(default);
        if (count <= 4) { nodes[index] = new(min, max, slack, start, count, 0); return index; }
        var size = max - min; var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        Array.Sort(Triangles, start, count, Comparer<Triangle>.Create((s, t) => Key(s).CompareTo(Key(t))));
        Build(start, count / 2);
        nodes[index] = new(min, max, slack, start, 0, Build(start + count / 2, count - count / 2));
        return index;

        double Key(Triangle t) => axis switch { 0 => t.A.X + t.B.X + t.C.X, 1 => t.A.Y + t.B.Y + t.C.Y, _ => t.A.Z + t.B.Z + t.C.Z };
    }

    /// <summary>Three rays must agree, so one that slips through a seam between two faces decides nothing.</summary>
    internal bool Contains(Point3D p)
    {
        foreach (var ray in Rays) if (Crossings(p, ray) % 2 == 0) return false;
        return true;
    }

    /// <summary>How far a point is, at least, from the true surface; negative when the mesh cannot tell.</summary>
    internal double Clearance(Point3D p) { var best = double.MaxValue; Search(p, double.MaxValue, t => best = Math.Min(best, Distance(p, t) - t.Slack)); return best; }

    internal (double Distance, double Slack, Vector3D Normal) Nearest(Point3D p, double within = double.MaxValue)
    {
        var best = within; Triangle found = default;
        Search(p, double.MaxValue, t => { var d = Distance(p, t); if (d < best) { best = d; found = t; } return best; });
        return (best, found.Slack, found.Normal);
    }

    /// <summary>No face but the named one comes within the radius.</summary>
    internal bool Clear(Point3D p, double radius, int except)
    {
        var clear = true;
        Search(p, radius, t => { if (clear && t.Face != except && Distance(p, t) <= radius + t.Slack) clear = false; return clear ? radius : double.MinValue; });
        return clear;
    }

    // Visits every triangle that could be nearer than the last bound returned, plus its own slack.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)] // hot from the first call, in a process that may run only once
    private void Search(Point3D p, double bound, Func<Triangle, double> visit)
    {
        Span<int> stack = stackalloc int[128]; var depth = 0; stack[depth++] = 0;
        while (depth > 0)
        {
            var index = stack[--depth]; var node = nodes[index];
            if (Box(p, node) > bound + node.Slack) continue;
            if (node.Count > 0) { for (var i = node.Start; i < node.Start + node.Count; i++) bound = visit(Triangles[i]); continue; }
            var left = index + 1; var right = node.Right;
            // The nearer half last, so it is taken first.
            if (Box(p, nodes[left]) < Box(p, nodes[right])) { stack[depth++] = right; stack[depth++] = left; } else { stack[depth++] = left; stack[depth++] = right; }
        }
    }

    /// <summary>
    /// Where a mesh edge of another part goes through this one, with the outward normal there. It must go on past the surface on both
    /// sides by more than the two meshes can be off, so parts that touch, or a shaft in its bore, give nothing.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal List<(Point3D At, Vector3D Normal)> Pierced(Point3D from, Point3D to, double slack)
    {
        List<(Point3D, Vector3D)> found = []; var d = to - from;
        Point3D min = new(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Min(from.Z, to.Z)), max = new(Math.Max(from.X, to.X), Math.Max(from.Y, to.Y), Math.Max(from.Z, to.Z));
        Span<int> stack = stackalloc int[128]; var depth = 0; stack[depth++] = 0;
        while (depth > 0)
        {
            var index = stack[--depth]; var n = nodes[index];
            if (n.Max.X < min.X || n.Min.X > max.X || n.Max.Y < min.Y || n.Min.Y > max.Y || n.Max.Z < min.Z || n.Min.Z > max.Z) continue;
            if (n.Count == 0) { stack[depth++] = index + 1; stack[depth++] = n.Right; continue; }
            for (var i = n.Start; i < n.Start + n.Count; i++)
            {
                var t = Triangles[i]; double before = (from - t.A).Dot(t.Normal), after = (to - t.A).Dot(t.Normal), least = t.Slack + slack + 1e-3;
                if (before * after >= 0 || Math.Min(Math.Abs(before), Math.Abs(after)) <= least) continue;
                var x = from + d * (before / (before - after));
                if ((t.B - t.A).Cross(x - t.A).Dot(t.Normal) * Turn(t) < 0 || (t.C - t.B).Cross(x - t.B).Dot(t.Normal) * Turn(t) < 0 || (t.A - t.C).Cross(x - t.C).Dot(t.Normal) * Turn(t) < 0) continue;
                found.Add((x, t.Normal));
            }
        }
        return found;

        // The normal points out of the solid, whichever way the corners go round.
        static double Turn(Triangle t) => (t.B - t.A).Cross(t.C - t.A).Dot(t.Normal);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int Crossings(Point3D p, Vector3D d)
    {
        var hits = 0; Span<int> stack = stackalloc int[128]; var depth = 0; stack[depth++] = 0;
        while (depth > 0)
        {
            var index = stack[--depth]; var node = nodes[index];
            if (!Hits(p, d, node)) continue;
            if (node.Count == 0) { stack[depth++] = index + 1; stack[depth++] = node.Right; continue; }
            for (var i = node.Start; i < node.Start + node.Count; i++)
            {
                var t = Triangles[i]; var e1 = t.B - t.A; var e2 = t.C - t.A; var h = d.Cross(e2); var det = e1.Dot(h);
                if (Math.Abs(det) < 1e-14) continue;
                var s = p - t.A; var u = s.Dot(h) / det; if (u < 0 || u > 1) continue;
                var q = s.Cross(e1); var v = d.Dot(q) / det; if (v < 0 || u + v > 1) continue;
                if (e2.Dot(q) / det > 0) hits++;
            }
        }
        return hits;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Hits(Point3D p, Vector3D d, Node n)
    {
        double near = 0, far = double.MaxValue;
        return Slab(p.X, d.X, n.Min.X, n.Max.X) && Slab(p.Y, d.Y, n.Min.Y, n.Max.Y) && Slab(p.Z, d.Z, n.Min.Z, n.Max.Z);
        bool Slab(double o, double v, double lo, double hi)
        {
            var a = (lo - 1e-9 - o) / v; var b = (hi + 1e-9 - o) / v; if (a > b) (a, b) = (b, a);
            near = Math.Max(near, a); far = Math.Min(far, b); return near <= far;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static double Box(Point3D p, Node n)
    {
        var x = Math.Max(0, Math.Max(n.Min.X - p.X, p.X - n.Max.X)); var y = Math.Max(0, Math.Max(n.Min.Y - p.Y, p.Y - n.Max.Y)); var z = Math.Max(0, Math.Max(n.Min.Z - p.Z, p.Z - n.Max.Z));
        return Math.Sqrt(x * x + y * y + z * z);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static double Distance(Point3D p, Triangle t)
    {
        var ab = t.B - t.A; var ac = t.C - t.A; var ap = p - t.A; var d1 = ab.Dot(ap); var d2 = ac.Dot(ap);
        if (d1 <= 0 && d2 <= 0) return ap.Length;
        var bp = p - t.B; var d3 = ab.Dot(bp); var d4 = ac.Dot(bp); if (d3 >= 0 && d4 <= d3) return bp.Length;
        var vc = d1 * d4 - d3 * d2; if (vc <= 0 && d1 >= 0 && d3 <= 0) return (p - (t.A + ab * (d1 / (d1 - d3)))).Length;
        var cp = p - t.C; var d5 = ab.Dot(cp); var d6 = ac.Dot(cp); if (d6 >= 0 && d5 <= d6) return cp.Length;
        var vb = d5 * d2 - d1 * d6; if (vb <= 0 && d2 >= 0 && d6 <= 0) return (p - (t.A + ac * (d2 / (d2 - d6)))).Length;
        var va = d3 * d6 - d5 * d4; if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return (p - (t.B + (t.C - t.B) * ((d4 - d3) / (d4 - d3 + (d5 - d6))))).Length;
        var sum = va + vb + vc; return (p - (t.A + ab * (vb / sum) + ac * (vc / sum))).Length;
    }

    private static Vector3D Unit(double x, double y, double z) { var v = new Vector3D(x, y, z); return v / v.Length; }
}
