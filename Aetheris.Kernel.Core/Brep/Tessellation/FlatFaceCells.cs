using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

/// <summary>How densely <see cref="FlatFaceCells"/> fills a flat face.</summary>
internal sealed record FlatFaceCellSettings
{
    /// <summary>How much a cell may grow per unit of distance from the outline.</summary>
    public double Growth { get; init; } = 1;
    /// <summary>A cell splits while it is larger than this many times the size wanted at its centre.</summary>
    public double Coarseness { get; init; } = 1.25;
    /// <summary>How much coarser each row of corners beside a curve is than the one before.</summary>
    public double RowRatio { get; init; } = 2;
    /// <summary>How near a grid corner may come to another vertex, as a part of the cell size there.</summary>
    public double Clearance { get; init; } = 0.42;
    /// <summary>A face with no more outline vertices than this has no web to clear and gains no corners of its own.</summary>
    public int SimpleOutline { get; init; } = 8;
    public int MaximumPointsPerFace { get; init; } = 20_000;

    /// <summary>For the viewport: a flat face shades the same whatever its triangles are, so just enough of them to clear
    /// the web, at under twice an ear clip's count.</summary>
    public static FlatFaceCellSettings Display { get; } = new() { Growth = 1.5, Coarseness = 1.5, RowRatio = 4 };
    /// <summary>For mesh files, whose readers use the cells themselves: near-square, two thirds of them quads.</summary>
    public static FlatFaceCellSettings MeshFile { get; } = new();

    public static FlatFaceCellSettings? For(FlatFaceMeshing meshing) => meshing switch
    {
        FlatFaceMeshing.Display => Display, FlatFaceMeshing.MeshFile => MeshFile, _ => null,
    };
}

/// <summary>
/// Remeshes the flat faces of a finished display mesh as graded cells. An ear-clipped face has no
/// vertices but its outline's, so every sample of a bore is joined to something far away. Here rows of corners follow
/// each curve, every row twice as coarse as the last, and a quadtree fills the rest, fine beside closely sampled outline
/// and coarse elsewhere. Edge flips keep the triangulation Delaunay, in which each undisturbed square survives as two
/// triangles across a diagonal. Outline vertices keep their positions, so neighbours still meet; only a straight edge
/// between two flat faces gains samples, on both at once.
/// </summary>
internal static class FlatFaceCells
{
    public static IReadOnlyList<DisplayFaceMeshPatch> Apply(BrepBody body, IReadOnlyList<DisplayFaceMeshPatch> source, FlatFaceCellSettings settings)
    {
        var faces = new FlatMesh?[source.Count];
        var owners = new Dictionary<(Point3D, Point3D), int>();
        for (var i = 0; i < faces.Length; i++)
        {
            var patch = source[i];
            if (body.TryGetFaceSurfaceGeometry(patch.FaceId, out var surface) && surface?.Plane is { } plane)
                faces[i] = FlatMesh.TryCreate(patch, plane.Normal.ToVector());
            if (faces[i] is not { } face) continue;
            foreach (var (a, b) in face.Outline()) owners[Key(face, a, b)] = owners.GetValueOrDefault(Key(face, a, b)) + 1;
        }

        var fields = faces.Select(face => face is not null && face.OutlineCount > settings.SimpleOutline ? new SizeField(face, settings.Growth) : null).ToArray();
        // Both sides decide from the outlines as they came, so the order of the faces does not matter.
        var splits = new Dictionary<(Point3D, Point3D), SortedSet<double>>();
        for (var i = 0; i < faces.Length; i++)
            if (faces[i] is { } face && fields[i] is { } field)
                foreach (var (a, b) in face.Outline())
                {
                    var key = Key(face, a, b);
                    if (owners[key] != 2) continue;
                    var flip = key.Item1 != face.Position(a);
                    var (start, end) = flip ? (face.Point(b), face.Point(a)) : (face.Point(a), face.Point(b));
                    if (!splits.TryGetValue(key, out var set)) splits[key] = set = [];
                    Bisect(field, start, end, 0d, 1d, set, 0);
                }
        foreach (var face in faces)
            if (face is not null)
                foreach (var (a, b) in face.Outline())
                    if (splits.TryGetValue(Key(face, a, b), out var at) && at.Count > 0)
                    {
                        // Evaluated from the same end on both faces, so the positions agree to the last bit.
                        var (start, end) = Key(face, a, b);
                        var points = at.Select(t => start + ((end - start) * t));
                        face.SplitOutline(a, b, start == face.Position(a) ? points : points.Reverse());
                    }

        var patches = source.ToArray();
        for (var i = 0; i < faces.Length; i++)
        {
            if (faces[i] is not { } face) continue;
            face.Legalize();
            if (fields[i] is { } field)
            {
                // The outline as split, for clearances; the field as it came, for sizes.
                var clear = new SizeField(face, settings.Growth);
                Ring(face, clear, settings.RowRatio);
                Fill(face, field, clear, settings);
            }
            patches[i] = face.ToPatch(patches[i]);
        }
        return patches;
    }

    private static (Point3D, Point3D) Key(FlatMesh face, int a, int b)
    {
        var (p, q) = (face.Position(a), face.Position(b));
        return (p.X, p.Y, p.Z).CompareTo((q.X, q.Y, q.Z)) < 0 ? (p, q) : (q, p);
    }

    private static void Bisect(SizeField field, Uv a, Uv b, double from, double to, SortedSet<double> found, int depth)
    {
        var middle = Lerp(a, b, (from + to) / 2);
        if (depth == 12 || Distance(a, b) * (to - from) <= 1.5 * field.At(middle)) return;
        found.Add((from + to) / 2);
        Bisect(field, a, b, from, (from + to) / 2, found, depth + 1);
        Bisect(field, a, b, (from + to) / 2, to, found, depth + 1);
    }

    /// <summary>Rows of corners alongside each closely sampled curve, every row twice as coarse as the last, so a bore's
    /// samples are gathered up within about its own radius instead of each reaching for the grid.</summary>
    private static void Ring(FlatMesh face, SizeField field, double ratio)
    {
        var rows = new List<(double Target, Uv Point, double Offset)>();
        foreach (var run in face.CurvedRuns())
        {
            var length = 0d;
            var along = new double[run.Count];
            for (var i = 1; i < run.Count; i++) along[i] = length += Distance(run[i - 1], run[i]);
            var closed = Distance(run[0], run[^1]) <= 1e-9 * length;
            var spacing = length / (run.Count - 1);
            var normals = new Uv[run.Count];
            for (var i = 0; i < run.Count; i++)
            {
                var before = i > 0 ? run[i - 1] : closed ? run[^2] : run[0];
                var after = i < run.Count - 1 ? run[i + 1] : closed ? run[1] : run[^1];
                var chord = Distance(before, after);
                normals[i] = new((before.Y - after.Y) / chord, (after.X - before.X) / chord);
            }
            var turn = 0d;
            for (var i = 1; i < run.Count; i++) turn += double.Atan2((normals[i - 1].X * normals[i].Y) - (normals[i - 1].Y * normals[i].X), (normals[i - 1].X * normals[i].X) + (normals[i - 1].Y * normals[i].Y));
            var offset = 0d;
            for (var target = ratio * spacing; ; target *= ratio)
            {
                offset += 0.62 * target;
                // The row's own length: longer outside a bore, shorter inside a convex corner.
                var rowLength = length - (turn * offset);
                var count = (int)double.Round(rowLength / target);
                // Outside a bore the count levels off near eight and never reaches zero.
                if (closed ? count < 10 : target > length || count < 1) break;
                for (var k = 0; k < count + (closed ? 0 : 1); k++)
                {
                    var at = length * k / count;
                    var i = System.Array.BinarySearch(along, at);
                    if (i < 0) i = int.Max(0, ~i - 1);
                    i = int.Min(i, run.Count - 2);
                    var f = (at - along[i]) / (along[i + 1] - along[i]);
                    var (p, n) = (Lerp(run[i], run[i + 1], f), Lerp(normals[i], normals[i + 1], f));
                    rows.Add((target, new(p.X + (n.X * offset), p.Y + (n.Y * offset)), offset));
                }
            }
        }
        foreach (var (target, point, offset) in rows.OrderBy(r => r.Target))
            if (field.Probe(point) is var (size, distance) && distance > 0.93 * offset && size > 0.8 * target / ratio && field.Contains(point)) face.Insert(point, 0.6 * target);
    }

    private static void Fill(FlatMesh face, SizeField field, SizeField clear, FlatFaceCellSettings settings)
    {
        // The grid runs along the face's longest straight edge and fits its box, so a rectangular outline gets whole cells.
        var axis = face.LongestDirection();
        Uv ToGrid(Uv p) => new((p.X * axis.X) + (p.Y * axis.Y), (p.Y * axis.X) - (p.X * axis.Y));
        Uv ToFace(Uv p) => new((p.X * axis.X) - (p.Y * axis.Y), (p.X * axis.Y) + (p.Y * axis.X));
        var outline = face.Outline().Select(e => ToGrid(face.Point(e.A))).ToArray();
        var (minX, maxX, minY, maxY) = (outline.Min(p => p.X), outline.Max(p => p.X), outline.Min(p => p.Y), outline.Max(p => p.Y));
        var small = double.Min(maxX - minX, maxY - minY);
        if (!(small > 0)) return;
        var (nx, ny) = ((int)double.Clamp(double.Round((maxX - minX) / small), 1, 64), (int)double.Clamp(double.Round((maxY - minY) / small), 1, 64));
        var (sx, sy) = ((maxX - minX) / nx, (maxY - minY) / ny);
        const int depthLimit = 12;
        var corners = new SortedDictionary<(long Y, long X), Uv>();
        for (var j = 0; j < ny; j++)
            for (var i = 0; i < nx; i++)
                Visit(i, j, 0);

        var added = 0;
        foreach (var p in corners.Values)
        {
            var (size, distance) = clear.Probe(p);
            // Half a cell of clearance keeps the row beside the outline from crowding it.
            if (distance < 0.55 * double.Min(size, field.At(p)) || added >= settings.MaximumPointsPerFace) continue;
            if (clear.Contains(p) && face.Insert(p, settings.Clearance * double.Min(size, field.At(p)))) added++;
        }

        void Visit(long i, long j, int depth)
        {
            var scale = double.ScaleB(1, -depth);
            var (w, h) = (sx * scale, sy * scale);
            var center = ToFace(new(minX + ((i + .5) * w), minY + ((j + .5) * h)));
            var size = field.At(center);
            if (depth < depthLimit && double.Max(w, h) > settings.Coarseness * size && corners.Count < settings.MaximumPointsPerFace * 2)
            {
                for (var c = 0; c < 4; c++) Visit((2 * i) + (c & 1), (2 * j) + (c >> 1), depth + 1);
                return;
            }
            var step = 1L << (depthLimit - depth);
            for (var c = 0; c < 4; c++)
            {
                var (x, y) = (i + (c & 1), j + (c >> 1));
                corners.TryAdd((y * step, x * step), ToFace(new(minX + (x * w), minY + (y * h))));
            }
        }
    }

    internal readonly record struct Uv(double X, double Y);
    private static double Distance(Uv a, Uv b) => double.Hypot(a.X - b.X, a.Y - b.Y);
    private static Uv Lerp(Uv a, Uv b, double t) => new(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t));

    /// <summary>The cell size wanted at a point: each outline segment asks for its own length beside it, growing with
    /// distance. Segments sit in a box tree whose nodes know their shortest segment, so few are looked at.</summary>
    private sealed class SizeField
    {
        private readonly record struct Node(double X0, double Y0, double X1, double Y1, double Shortest, int First, int Count, int Right);
        private readonly (Uv A, Uv B, double Length)[] _segments;
        private readonly Node[] _nodes;
        private int _built;
        private readonly double _growth;

        public SizeField(FlatMesh face, double growth)
        {
            _growth = growth;
            _segments = [.. face.Outline().Select(e => (face.Point(e.A), face.Point(e.B), Distance(face.Point(e.A), face.Point(e.B))))];
            _nodes = new Node[int.Max(1, 2 * _segments.Length)];
            Build(0, _segments.Length);
        }

        private int Build(int first, int count)
        {
            var part = _segments.AsSpan(first, count);
            var (x0, y0, x1, y1, shortest) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MaxValue);
            foreach (var (a, b, length) in part)
            {
                (x0, x1) = (double.Min(x0, double.Min(a.X, b.X)), double.Max(x1, double.Max(a.X, b.X)));
                (y0, y1) = (double.Min(y0, double.Min(a.Y, b.Y)), double.Max(y1, double.Max(a.Y, b.Y)));
                shortest = double.Min(shortest, length);
            }
            var id = _built++;
            _nodes[id] = new(x0, y0, x1, y1, shortest, first, count, -1);
            if (count <= 6) return id;
            if (x1 - x0 > y1 - y0) part.Sort((p, q) => (p.A.X + p.B.X).CompareTo(q.A.X + q.B.X));
            else part.Sort((p, q) => (p.A.Y + p.B.Y).CompareTo(q.A.Y + q.B.Y));
            Build(first, count / 2);
            _nodes[id] = _nodes[id] with { Right = Build(first + (count / 2), count - (count / 2)) };
            return id;
        }

        public double At(Uv p)
        {
            var (size, distance) = (double.MaxValue, 0d);
            Visit(0, Gap(0, p), p, ref size, ref distance);
            return size;
        }

        public (double Size, double Distance) Probe(Uv p)
        {
            var (size, distance) = (double.MaxValue, double.MaxValue);
            Visit(0, Gap(0, p), p, ref size, ref distance);
            return (size, distance);
        }

        private double Gap(int id, Uv p)
        {
            ref readonly var n = ref _nodes[id];
            var x = double.Max(0, double.Max(n.X0 - p.X, p.X - n.X1));
            var y = double.Max(0, double.Max(n.Y0 - p.Y, p.Y - n.Y1));
            return double.Sqrt((x * x) + (y * y));
        }

        // The nearer half first: what it finds usually rules the other out. A distance that starts at zero is never improved,
        // so a caller who wants only the size does not pay for it.
        private void Visit(int id, double gap, Uv p, ref double size, ref double distance)
        {
            ref readonly var n = ref _nodes[id];
            if (gap >= distance && n.Shortest + (_growth * gap) >= size) return;
            if (n.Right >= 0)
            {
                var (near, far) = (id + 1, n.Right);
                var (nearGap, farGap) = (Gap(near, p), Gap(far, p));
                if (farGap < nearGap) (near, far, nearGap, farGap) = (far, near, farGap, nearGap);
                Visit(near, nearGap, p, ref size, ref distance);
                Visit(far, farGap, p, ref size, ref distance);
                return;
            }
            foreach (ref readonly var segment in _segments.AsSpan(n.First, n.Count))
            {
                var d = ToSegment(p, segment.A, segment.B);
                distance = double.Min(distance, d);
                size = double.Min(size, segment.Length + (_growth * d));
            }
        }

        /// <summary>Whether a point is on the material: an odd number of outline segments lie to its right.</summary>
        public bool Contains(Uv p)
        {
            var inside = false;
            Visit(0);
            return inside;

            void Visit(int id)
            {
                var n = _nodes[id];
                if (p.Y < n.Y0 || p.Y > n.Y1 || p.X > n.X1) return;
                if (n.Right >= 0) { Visit(id + 1); Visit(n.Right); return; }
                foreach (var (a, b, _) in _segments.AsSpan(n.First, n.Count))
                    if (a.Y > p.Y != b.Y > p.Y && p.X < a.X + ((p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X))) inside = !inside;
            }
        }

        private static double ToSegment(Uv p, Uv a, Uv b)
        {
            var (x, y) = (b.X - a.X, b.Y - a.Y);
            var length2 = (x * x) + (y * y);
            var t = length2 > 0 ? double.Clamp((((p.X - a.X) * x) + ((p.Y - a.Y) * y)) / length2, 0, 1) : 0;
            var (dx, dy) = (p.X - a.X - (x * t), p.Y - a.Y - (y * t));
            return double.Sqrt((dx * dx) + (dy * dy));
        }
    }

    /// <summary>A flat triangulation with neighbours. Triangle t has corners 3t..3t+2, counter-clockwise; side k runs from
    /// corner k to the next, and _twin[k] is the matching side of the neighbour or -1 on the outline.</summary>
    private sealed class FlatMesh
    {
        private readonly List<Point3D> _positions = [];
        private readonly List<Uv> _points = [];
        private readonly List<int> _corner = [];
        private readonly List<int> _twin = [];
        private readonly Dictionary<(int, int), int> _outline = [];
        private readonly Point3D _origin;
        private readonly Vector3D _u, _v, _normal;
        private readonly Vector3D _shading;
        private readonly double _tolerance;
        private readonly Queue<int> _queue = [];
        private readonly Dictionary<(int, int), int> _hints = [];
        private double _bucket;
        private int _last;

        public int OutlineCount { get; private set; }
        public Point3D Position(int vertex) => _positions[vertex];
        public Uv Point(int vertex) => _points[vertex];
        private static int Next(int side) => side % 3 == 2 ? side - 2 : side + 1;

        private FlatMesh(DisplayFaceMeshPatch patch, Vector3D normal)
        {
            _shading = patch.Normals.Count > 0 ? patch.Normals[0] : normal;
            var area = new Vector3D(0, 0, 0);
            for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
            {
                var a = patch.Positions[patch.TriangleIndices[i]];
                area += (patch.Positions[patch.TriangleIndices[i + 1]] - a).Cross(patch.Positions[patch.TriangleIndices[i + 2]] - a);
            }
            _normal = area.Dot(normal) < 0 ? normal * -1 : normal;
            _origin = patch.Positions[0];
            var reference = double.Abs(_normal.X) < .9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
            var v = _normal.Cross(reference);
            _v = v * (1 / v.Length);
            _u = _v.Cross(_normal);
            var ids = new Dictionary<Point3D, int>();
            int Id(Point3D p)
            {
                if (ids.TryGetValue(p, out var id)) return id;
                ids.Add(p, id = _positions.Count);
                _positions.Add(p); _points.Add(Project(p));
                return id;
            }
            foreach (var index in patch.TriangleIndices) { _corner.Add(Id(patch.Positions[index])); _twin.Add(-1); }
            _tolerance = _points.Max(p => double.Max(double.Abs(p.X), double.Abs(p.Y))) * 1e-12;
            _bucket = 32e-12 / double.Max(_tolerance, 1e-300);
        }

        public static FlatMesh? TryCreate(DisplayFaceMeshPatch patch, Vector3D normal)
        {
            if (patch.TriangleIndices.Count < 3 || !normal.TryNormalize(out var unit)) return null;
            var mesh = new FlatMesh(patch, unit);
            if (!mesh.TryLink()) return null;
            mesh.OutlineCount = mesh._outline.Count;
            // Ear clipping leaves slivers so thin that conforming the edges by a few microns can turn one over.
            return !mesh.IsFolded || (mesh.TryReseed() && !mesh.IsFolded) ? mesh : null;
        }

        private bool TryLink()
        {
            _outline.Clear();
            var sides = new Dictionary<(int, int), int>(_corner.Count);
            for (var side = 0; side < _corner.Count; side++)
                if (_corner[side] == _corner[Next(side)] || !sides.TryAdd((_corner[side], _corner[Next(side)]), side)) return false;
            foreach (var ((a, b), side) in sides) Link(side, sides.TryGetValue((b, a), out var other) ? other : -1);
            return true;
        }

        private bool IsFolded
        {
            get
            {
                for (var t = 0; t < _corner.Count; t += 3) if (Turn(_corner[t], _corner[t + 1], _corner[t + 2]) < -1e-9 * Scale) return true;
                return false;
            }
        }

        // Triangulates again from the outline alone.
        private bool TryReseed()
        {
            var after = new Dictionary<int, int>();
            foreach (var (a, b) in _outline.Keys) if (!after.TryAdd(a, b)) return false;
            var loops = new List<int[]>();
            var left = new SortedSet<int>(after.Keys);
            while (left.Count > 0)
            {
                var loop = new List<int>();
                for (var v = left.Min; left.Remove(v); v = after[v]) loop.Add(v);
                loops.Add([.. loop]);
            }
            double Area(int[] loop) => loop.Select((v, i) => Turn(new(0, 0), _points[v], _points[loop[(i + 1) % loop.Length]])).Sum();
            loops = [.. loops.OrderByDescending(Area)];
            if (Area(loops[0]) <= 0 || loops.Skip(1).Any(l => Area(l) >= 0)) return false;
            var rings = loops.Select(l => (IReadOnlyList<(double, double)>)l.Select(v => (_points[v].X, _points[v].Y)).ToArray()).ToArray();
            if (!EarCutTriangulator.TryTriangulate(rings[0], rings[1..], out _, out var indices)) return false;
            var vertex = loops.SelectMany(l => l).ToArray();
            _corner.Clear(); _twin.Clear();
            for (var i = 0; i < indices.Count; i += 3)
            {
                var (a, b, c) = (vertex[indices[i]], vertex[indices[i + 1]], vertex[indices[i + 2]]);
                if (Turn(a, b, c) < 0) (b, c) = (c, b);
                Add(a, b, c);
            }
            if (!TryLink()) return false;
            // Ear clipping skips samples along a straight run. Put them back.
            foreach (var (a, b) in _outline.Keys.ToArray())
                for (var (from, v) = (a, after[a]); v != b; v = after[v])
                {
                    if (v == a) return false;
                    SplitOutline(ref from, b, v);
                }
            return true;
        }

        private double Scale => _tolerance * _tolerance * 1e24;
        private Uv Project(Point3D p) { var d = p - _origin; return new(d.Dot(_u), d.Dot(_v)); }
        private double Turn(int a, int b, int c) => Turn(_points[a], _points[b], _points[c]);
        private static double Turn(Uv a, Uv b, Uv c) => ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));

        public List<(int A, int B)> Outline()
        {
            var outline = new List<(int, int)>();
            for (var side = 0; side < _twin.Count; side++) if (_twin[side] < 0) outline.Add((_corner[side], _corner[Next(side)]));
            return outline;
        }

        /// <summary>Stretches of outline made of three or more short segments that turn gently: sampled arcs and splines.
        /// The material is on their left; a closed one repeats its first point.</summary>
        public List<List<Uv>> CurvedRuns()
        {
            var after = new Dictionary<int, int>();
            // Where the face touches itself at a corner, the outline comes by twice, and no curve runs through.
            var twice = Outline().GroupBy(side => side.A).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            foreach (var (a, b) in Outline()) if (!twice.Contains(a) && !twice.Contains(b)) after[a] = b;
            var before = after.ToDictionary(p => p.Value, p => p.Key);
            bool Smooth(int v)
            {
                if (!before.TryGetValue(v, out var u) || !after.TryGetValue(v, out var w)) return false;
                var (p, q, r) = (_points[u], _points[v], _points[w]);
                var (l1, l2) = (Distance(p, q), Distance(q, r));
                return double.Max(l1, l2) < 1.6 * double.Min(l1, l2) && double.Abs(Turn(p, q, r)) < 0.6 * l1 * l2
                    && ((q.X - p.X) * (r.X - q.X)) + ((q.Y - p.Y) * (r.Y - q.Y)) > 0;
            }
            var runs = new List<List<Uv>>();
            var seen = new HashSet<int>();
            foreach (var v in after.Keys.Order())
            {
                if (seen.Contains(v) || !Smooth(v)) continue;
                var start = v;
                do start = before[start]; while (start != v && Smooth(start));
                var run = new List<Uv> { _points[start] };
                var at = start;
                do { seen.Add(at); at = after[at]; run.Add(_points[at]); } while (at != start && Smooth(at));
                if (run.Count >= 4) runs.Add(run);
            }
            return runs;
        }

        public Uv LongestDirection()
        {
            var totals = new Dictionary<int, (double Length, Uv Direction)>();
            foreach (var (a, b) in Outline())
            {
                var (x, y) = (_points[b].X - _points[a].X, _points[b].Y - _points[a].Y);
                var length = double.Hypot(x, y);
                if (length <= _tolerance) continue;
                // Directions a quarter turn apart share a grid.
                var angle = double.Atan2(y, x) % (double.Pi / 2);
                if (angle < 0) angle += double.Pi / 2;
                var bin = (int)double.Round(angle / (double.Pi / 2) * 720) % 720;
                var old = totals.GetValueOrDefault(bin);
                totals[bin] = (old.Length + length, old.Length > 0 ? old.Direction : new(x / length, y / length));
            }
            return totals.Count == 0 ? new(1, 0) : totals.OrderByDescending(t => t.Value.Length).ThenBy(t => t.Key).First().Value.Direction;
        }

        /// <summary>Puts points, in order, on the outline segment from a to b.</summary>
        public void SplitOutline(int a, int b, IEnumerable<Point3D> at)
        {
            foreach (var p in at)
            {
                _positions.Add(p); _points.Add(Project(p));
                SplitOutline(ref a, b, _positions.Count - 1);
            }
        }

        private void SplitOutline(ref int a, int b, int id)
        {
            if (!_outline.Remove((a, b), out var side)) return;
            Link(Halve(side, id), -1); Link(side, -1);
            a = id;
        }

        private void Link(int side, int twin)
        {
            _twin[side] = twin;
            if (twin >= 0) _twin[twin] = side;
            else _outline[(_corner[side], _corner[Next(side)])] = side;
        }
        private int Add(int a, int b, int c) { _corner.Add(a); _corner.Add(b); _corner.Add(c); _twin.Add(-1); _twin.Add(-1); _twin.Add(-1); return _corner.Count - 3; }

        // Puts vertex id on a side, splitting the one or two triangles that share it.
        private void SplitSide(int side, int id)
        {
            var other = _twin[side];
            var half = Halve(side, id);
            var otherHalf = Halve(other, id);
            Link(side, otherHalf); Link(half, other);
            Relax([side, half, other, otherHalf]);
        }

        // Triangle (a,b,c) on side ab becomes (a,id,c) in place and (id,b,c), whose side id-b is returned.
        private int Halve(int side, int id)
        {
            var bc = Next(side); var ca = Next(bc);
            var (b, c, far) = (_corner[bc], _corner[ca], _twin[bc]);
            var t = Add(id, b, c);
            _corner[bc] = id;
            Link(t + 1, far); Link(bc, t + 2);
            return t;
        }

        public bool Insert(Uv p, double clearance)
        {
            var side = Locate(p);
            if (side < 0) return false;
            var t = side - (side % 3);
            for (var k = 0; k < 3; k++)
            {
                if (Distance(p, _points[_corner[t + k]]) < clearance) return false;
                // The nearest corner can be just across a side.
                if (_twin[t + k] is >= 0 and var across && Distance(p, _points[_corner[Next(Next(across))]]) < clearance) return false;
            }
            var id = _positions.Count;
            for (var k = 0; k < 3; k++)
            {
                var (a, b) = (_points[_corner[t + k]], _points[_corner[Next(t + k)]]);
                if (Turn(a, b, p) > 1e-7 * Distance(a, b) * Distance(a, b)) continue;
                if (_twin[t + k] < 0) return false;
                AddPoint(p);
                SplitSide(t + k, id);
                return true;
            }
            AddPoint(p);
            var (c0, c1, c2) = (_corner[t], _corner[t + 1], _corner[t + 2]);
            var (n1, n2) = (_twin[t + 1], _twin[t + 2]);
            var t1 = Add(c1, c2, id); var t2 = Add(c2, c0, id);
            _corner[t + 2] = id;
            Link(t1, n1); Link(t2, n2);
            Link(t + 1, t1 + 2); Link(t1 + 1, t2 + 2); Link(t2 + 1, t + 2);
            Relax([t, t1, t2]);
            return true;
        }

        private void AddPoint(Uv p) { _points.Add(p); _positions.Add(_origin + (_u * p.X) + (_v * p.Y)); }

        // Walks toward p; where a hole or a notch blocks the walk, looks at every triangle.
        private int Locate(Uv p)
        {
            var bucket = ((int)double.Floor(p.X * _bucket), (int)double.Floor(p.Y * _bucket));
            if (_hints.TryGetValue(bucket, out var hint)) _last = hint;
            var t = _last - (_last % 3);
            for (var steps = 0; steps < _corner.Count; steps++)
            {
                var exit = -1;
                for (var k = 0; k < 3 && exit < 0; k++)
                {
                    var side = t + ((k + steps) % 3);
                    if (Turn(_points[_corner[side]], _points[_corner[Next(side)]], p) < 0) exit = side;
                }
                if (exit < 0) return _hints[bucket] = _last = t;
                if (_twin[exit] < 0) break;
                t = _twin[exit] - (_twin[exit] % 3);
            }
            for (t = 0; t < _corner.Count; t += 3)
                if (Turn(_points[_corner[t]], _points[_corner[t + 1]], p) >= 0 && Turn(_points[_corner[t + 1]], _points[_corner[t + 2]], p) >= 0
                    && Turn(_points[_corner[t + 2]], _points[_corner[t]], p) >= 0) return _hints[bucket] = _last = t;
            return -1;
        }

        private bool ShouldFlip(int side)
        {
            var twin = _twin[side];
            var (a, b, c, d) = (_points[_corner[side]], _points[_corner[Next(side)]], _points[_corner[Next(Next(side))]], _points[_corner[Next(Next(twin))]]);
            // Both new triangles must turn the right way, by more than roundoff.
            var span = Distance(c, d) * Distance(a, b);
            if (Turn(a, d, c) <= 1e-9 * span || Turn(d, b, c) <= 1e-9 * span) return false;
            // Opposite angles over a half turn: d lies inside the circle through a, b and c. Equality keeps the diagonal.
            var (cx, cy, dx, dy) = ((a.X - c.X) * (b.X - c.X) + (a.Y - c.Y) * (b.Y - c.Y), Turn(c, a, b), (a.X - d.X) * (b.X - d.X) + (a.Y - d.Y) * (b.Y - d.Y), Turn(d, b, a));
            var scale = Distance(a, c) * Distance(b, c) * Distance(a, d) * Distance(b, d);
            return (cy * dx) + (cx * dy) < -1e-9 * scale;
        }

        // Triangles (a,b,c) and (b,a,d) become (d,c,a) and (c,d,b), in the same two slots.
        private void Flip(int side)
        {
            var twin = _twin[side];
            var (bc, ca, ad, db) = (Next(side), Next(Next(side)), Next(twin), Next(Next(twin)));
            var (a, b, c, d) = (_corner[side], _corner[bc], _corner[ca], _corner[db]);
            var (nbc, nca, nad, ndb) = (_twin[bc], _twin[ca], _twin[ad], _twin[db]);
            _corner[side] = d; _corner[bc] = c; _corner[ca] = a;
            _corner[twin] = c; _corner[ad] = d; _corner[db] = b;
            Link(side, twin); Link(bc, nca); Link(ca, nad); Link(ad, ndb); Link(db, nbc);
        }

        public void Legalize() => Relax(Enumerable.Range(0, _corner.Count / 3).Select(t => 3 * t).ToArray());

        // Lawson's flips, starting from the given triangles. They end by themselves; the cap only bounds a cycle that
        // roundoff could start.
        private void Relax(ReadOnlySpan<int> triangles)
        {
            _queue.Clear();
            foreach (var side in triangles) for (var k = 0; k < 3; k++) _queue.Enqueue(side - (side % 3) + k);
            for (var budget = 60L * (_corner.Count + 10); budget > 0 && _queue.TryDequeue(out var side); budget--)
            {
                if (_twin[side] < 0 || !ShouldFlip(side)) continue;
                var twin = _twin[side];
                Flip(side);
                _queue.Enqueue(Next(side)); _queue.Enqueue(Next(Next(side))); _queue.Enqueue(Next(twin)); _queue.Enqueue(Next(Next(twin)));
            }
        }

        public DisplayFaceMeshPatch ToPatch(DisplayFaceMeshPatch source) =>
            source with { Positions = _positions, Normals = Enumerable.Repeat(_shading, _positions.Count).ToArray(), TriangleIndices = _corner, Cells = Pair() };

        /// <summary>Triangles joined two by two across their longest shared side where the result is close to a rectangle.</summary>
        private IReadOnlyList<SurfaceMeshCell> Pair()
        {
            var ranked = new List<(double Badness, int Side)>();
            for (var side = 0; side < _corner.Count; side++)
            {
                if (_twin[side] < side) continue;
                int[] ring = [_corner[side], _corner[Next(Next(_twin[side]))], _corner[Next(side)], _corner[Next(Next(side))]];
                var worst = 0d;
                for (var k = 0; k < 4; k++)
                {
                    var (p, q, r) = (_points[ring[(k + 3) % 4]], _points[ring[k]], _points[ring[(k + 1) % 4]]);
                    var angle = double.Atan2(Turn(q, r, p), ((r.X - q.X) * (p.X - q.X)) + ((r.Y - q.Y) * (p.Y - q.Y)));
                    worst = double.Max(worst, double.Abs(angle - (double.Pi / 2)));
                }
                if (worst < double.Pi * 0.28) ranked.Add((worst, side));
            }
            var taken = new bool[_corner.Count / 3];
            var cells = new List<SurfaceMeshCell>();
            foreach (var (_, side) in ranked.OrderBy(r => double.Round(r.Badness, 6)).ThenBy(r => r.Side))
            {
                var twin = _twin[side];
                if (taken[side / 3] || taken[twin / 3]) continue;
                taken[side / 3] = taken[twin / 3] = true;
                cells.Add(new QuadCell([_corner[side], _corner[Next(Next(twin))], _corner[Next(side)], _corner[Next(Next(side))]]));
            }
            for (var t = 0; t < taken.Length; t++) if (!taken[t]) cells.Add(new TriangleCell([_corner[3 * t], _corner[(3 * t) + 1], _corner[(3 * t) + 2]]));
            return cells;
        }
    }
}
