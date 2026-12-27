using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>
/// Measures how two placed faces meet. The gap and orientation come from the exact surfaces. The overlap area is the
/// intersection of the two faces' triangles in the plane, or unrolled for cylinders, so it is exact for straight boundaries
/// and short by the display chord error on round ones. Only plane on plane and cylinder in cylinder are analysed.
/// </summary>
internal sealed class AssemblyContactGeometry(AssemblyIr ir, AssemblyExecutedGeometry geometry)
{
    private const double AngleTolerance = 1e-7;
    private const double MinimumAreaMm2 = 1e-6;
    private static readonly DisplayTessellationOptions Options = new(double.Pi / 32, .05, 6, 128);

    /// <summary>A face in world coordinates. Outward is the material's outward side at the first triangle.</summary>
    internal sealed record Face(int Id, SurfaceGeometry Surface, (Point3D A, Point3D B, Point3D C)[] Triangles, Vector3D Outward, Point3D Min, Point3D Max)
    {
        internal bool IsPlane => Surface.Plane is not null;
        internal bool IsCylinder => Surface.Cylinder is not null;
        /// <summary>A bore's material is outside its radius.</summary>
        internal bool IsBore
        {
            get
            {
                var c = Surface.Cylinder!.Value; var axis = c.Axis.ToVector(); var d = Mid(Triangles[0]) - c.Origin;
                return (d - axis * d.Dot(axis)).Dot(Outward) < 0;
            }
        }
    }

    /// <summary>Movable: the parts could still meet in another position. Two radii that differ never will.</summary>
    internal sealed record Result(IReadOnlyList<AssemblyContactFacePair> Pairs, string? Code, string? Reason, bool Movable = false);

    private readonly Dictionary<(string Definition, int Face), (Point3D[] Points, Vector3D Normal)?> local = [];
    private readonly Dictionary<(string Occurrence, int Face), Face?> placed = [];

    internal static AssemblyContactStatus Status(double gap) => gap > AssemblyContactAuthoring.TouchToleranceMm ? AssemblyContactStatus.Clearance
        : gap < -AssemblyContactAuthoring.TouchToleranceMm ? AssemblyContactStatus.Interference : AssemblyContactStatus.Touching;

    internal Result Measure(AssemblyContactKind kind, double? clearance, AssemblyInstanceIr a, IReadOnlyList<int> aFaces, AssemblyInstanceIr b, IReadOnlyList<int> bFaces, bool anyGap = false)
    {
        const double tolerance = AssemblyContactAuthoring.TouchToleranceMm;
        var pairs = new List<AssemblyContactFacePair>();
        var best = (Rank: -1, Code: "", Reason: "", Movable: false);
        void Miss(int rank, string code, string reason, bool movable = false) { if (rank > best.Rank) best = (rank, code, reason, movable); }
        foreach (var x in aFaces)
            foreach (var y in bFaces)
            {
                if (Place(a, x) is not { } fa || Place(b, y) is not { } fb) { Miss(0, "surface-unsupported", "include a face that cannot be measured."); continue; }
                if (!(fa.IsPlane || fa.IsCylinder) || !(fb.IsPlane || fb.IsCylinder))
                { Miss(0, "surface-unsupported", $"are {fa.Surface.Kind} and {fb.Surface.Kind} surfaces; only planes and cylinders can be checked."); continue; }
                var cylinders = fa.IsCylinder && fb.IsCylinder;
                if (!cylinders && !(fa.IsPlane && fb.IsPlane) || !cylinders && kind is AssemblyContactKind.Journal or AssemblyContactKind.Pressed or AssemblyContactKind.Threaded)
                { Miss(1, "kind-mismatch", $"are a {fa.Surface.Kind} and a {fb.Surface.Kind}; {(kind is AssemblyContactKind.Journal or AssemblyContactKind.Pressed or AssemblyContactKind.Threaded ? $"a {kind} contact is a cylinder in a cylinder" : "the two surfaces must be of the same kind")}."); continue; }
                var meeting = Meet(fa, fb, double.PositiveInfinity);
                if (meeting.Gap is not { } gap) { Miss(2, "not-touching", meeting.Reason!, movable: true); continue; }
                var fits = kind switch
                {
                    _ when anyGap => true, // its own limits judge the fit, and say more
                    AssemblyContactKind.Pressed or AssemblyContactKind.Threaded => gap <= tolerance,
                    AssemblyContactKind.Journal or AssemblyContactKind.Guide => clearance is { } stated && Math.Abs(gap - stated) <= tolerance,
                    _ => Math.Abs(gap) <= tolerance,
                };
                if (fits) { pairs.Add(new(x, y, gap, meeting.Area)); continue; }
                var distance = Math.Abs(gap).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) + " mm";
                if (kind is AssemblyContactKind.Journal or AssemblyContactKind.Guide && clearance is null)
                    Miss(4, "clearance-required", $"are {(gap < 0 ? "overlapping by " : "")}{distance}{(gap < 0 ? "" : " apart")}. State the gap between the surfaces, as clearance: {distance.Replace(" ", "")}, or give the Mate a Fit.");
                else if (kind is AssemblyContactKind.Journal or AssemblyContactKind.Guide)
                    Miss(3, "clearance-mismatch", $"have a gap of {(gap < 0 ? "-" : "")}{distance} between the surfaces, not {clearance!.Value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)} mm.");
                else Miss(3, "not-touching", $"are {(gap < 0 ? "overlapping by " : "")}{distance}{(gap < 0 ? "" : " apart")}.", movable: !cylinders);
            }
        return pairs.Count > 0 ? new(pairs, null, null) : new([], best.Code, best.Reason, best.Movable);
    }

    /// <summary>The signed gap and overlap of two faces of one kind, or why they do not face each other.</summary>
    /// <param name="between">Takes points halfway between the two surfaces, where they lie over each other.</param>
    internal static (double? Gap, double Area, string? Reason) Meet(Face a, Face b, double near, List<Point3D>? between = null, Action<AssemblyContactPatch>? layout = null)
    {
        double gap; Func<Point3D, (double U, double V)> map; Func<double, double, Point3D> middle; Func<double, Vector3D> facing; var period = 0d; double? round = null; double stretch = 1; Vector3D? along = null;
        if (a.Surface.Plane is { } pa && b.Surface.Plane is { } pb)
        {
            var n = a.Outward / a.Outward.Length; var other = b.Outward / b.Outward.Length;
            if (n.Cross(other).Length > AngleTolerance)
                return (null, 0, $"are not parallel: {Math.Atan2(n.Cross(other).Length, Math.Abs(n.Dot(other))) * 180 / Math.PI:G4} degrees apart.");
            if (n.Dot(other) > 0) return (null, 0, "face the same way, so one part's material is behind the other's surface.");
            gap = (pb.Origin - pa.Origin).Dot(n);
            var u = n.Cross(Math.Abs(n.X) < .9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0)); u /= u.Length; var v = n.Cross(u);
            map = p => ((p - pa.Origin).Dot(u), (p - pa.Origin).Dot(v));
            middle = (s, t) => pa.Origin + u * s + v * t + n * (gap / 2);
            facing = _ => n;
        }
        else
        {
            var ca = a.Surface.Cylinder!.Value; var cb = b.Surface.Cylinder!.Value;
            var axis = ca.Axis.ToVector(); axis /= axis.Length; var other = cb.Axis.ToVector();
            if (axis.Cross(other).Length > AngleTolerance * other.Length)
                return (null, 0, $"are not coaxial: their axes are {Math.Asin(Math.Min(1, axis.Cross(other).Length / other.Length)) * 180 / Math.PI:G4} degrees apart.");
            var offset = cb.Origin - ca.Origin; var lateral = (offset - axis * offset.Dot(axis)).Length;
            if (lateral > AssemblyContactAuthoring.TouchToleranceMm) return (null, 0, $"are not coaxial: their axes are {lateral:G6} mm apart.");
            if (a.IsBore == b.IsBore) return (null, 0, a.IsBore ? "are both bores." : "are both shafts.");
            gap = a.IsBore ? ca.Radius - cb.Radius : cb.Radius - ca.Radius;
            var x = axis.Cross(Math.Abs(axis.X) < .9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0)); x /= x.Length; var y = axis.Cross(x);
            var radius = Math.Min(ca.Radius, cb.Radius); period = 2 * Math.PI * radius;
            map = p => { var d = p - ca.Origin; return (Math.Atan2(d.Dot(y), d.Dot(x)) * radius, d.Dot(axis)); };
            middle = (s, t) => ca.Origin + axis * t + (x * Math.Cos(s / radius) + y * Math.Sin(s / radius)) * ((ca.Radius + cb.Radius) / 2);
            var side = a.IsBore ? -1d : 1d;
            facing = s => (x * Math.Cos(s / radius) + y * Math.Sin(s / radius)) * side;
            (round, stretch, along) = ((ca.Radius + cb.Radius) / 2, (ca.Radius + cb.Radius) / 2 / radius, axis);
        }
        if (Math.Abs(gap) > near) return (null, 0, "are apart.");
        var centers = between is null ? null : new List<(double U, double V)>();
        var polygons = layout is null ? null : new List<IReadOnlyList<(double U, double V)>>();
        var area = Overlap(Flatten(a, map, period), Flatten(b, map, period), period, centers, polygons);
        if (polygons is { Count: > 0 }) layout!(new(round, polygons, (s, t) => (middle(s, t), facing(s)), stretch, along));
        if (centers is not null) between!.AddRange(centers.Select(c => middle(c.U, c.V)));
        return area > MinimumAreaMm2 ? (gap + 0.0, area, null) /* never -0 */ : (null, 0, a.IsPlane
            ? Math.Abs(gap) <= AssemblyContactAuthoring.TouchToleranceMm ? "lie in one plane but do not overlap." : $"are {Math.Abs(gap):G6} mm apart and do not overlap."
            : "are coaxial but do not overlap.");
    }

    internal Face? Place(AssemblyInstanceIr occurrence, int id)
    {
        if (placed.TryGetValue((occurrence.StableId, id), out var known)) return known;
        Face? face = null;
        if (geometry.InstanceBodies.TryGetValue(occurrence.StableId, out var body) && body.TryGetFaceSurfaceGeometry(new FaceId(id), out var surface) && surface is not null
            && Local(occurrence.DefinitionIdentity, id) is { } mesh)
        {
            var world = Transform3D.FromRowMajor(occurrence.ResolvedTransform!.Matrix);
            var points = mesh.Points.Select(world.Apply).ToArray();
            var triangles = new (Point3D, Point3D, Point3D)[points.Length / 3];
            for (var i = 0; i < triangles.Length; i++) triangles[i] = (points[3 * i], points[3 * i + 1], points[3 * i + 2]);
            var (min, max) = Bounds(points);
            face = new(id, surface, triangles, world.Apply(mesh.Normal), min, max);
        }
        return placed[(occurrence.StableId, id)] = face;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Definition, int Face), DisplayFaceMeshPatch?> patches = [];

    // One face at a time, without the display exporters' elapsed-time budget: a contact must not depend on machine load.
    internal DisplayFaceMeshPatch? Patch(string definition, int id) => patches.TryGetValue((definition, id), out var known) ? known
        : patches[(definition, id)] = geometry.DefinitionBodies.TryGetValue(definition, out var body)
            && BrepDisplayTessellator.TessellateSingleFace(body, new FaceId(id), Options) is { IsSuccess: true } mesh ? mesh.Value : null;

    private (Point3D[] Points, Vector3D Normal)? Local(string definition, int id)
    {
        if (local.TryGetValue((definition, id), out var known)) return known;
        (Point3D[], Vector3D)? result = null;
        if (Patch(definition, id) is { } patch)
        {
            var points = patch.TriangleIndices.Select(i => patch.Positions[i]).ToArray();
            if (points.Length > 0) result = (points, patch.Normals[patch.TriangleIndices[0]] + patch.Normals[patch.TriangleIndices[1]] + patch.Normals[patch.TriangleIndices[2]]);
        }
        return local[(definition, id)] = result;
    }

    internal static (Point3D Min, Point3D Max) Bounds(IEnumerable<Point3D> points)
    {
        double ax = double.MaxValue, ay = ax, az = ax, bx = double.MinValue, by = bx, bz = bx;
        foreach (var p in points)
        {
            ax = Math.Min(ax, p.X); ay = Math.Min(ay, p.Y); az = Math.Min(az, p.Z);
            bx = Math.Max(bx, p.X); by = Math.Max(by, p.Y); bz = Math.Max(bz, p.Z);
        }
        return (new(ax, ay, az), new(bx, by, bz));
    }

    private static Point3D Mid((Point3D A, Point3D B, Point3D C) t) => new((t.A.X + t.B.X + t.C.X) / 3, (t.A.Y + t.B.Y + t.C.Y) / 3, (t.A.Z + t.B.Z + t.C.Z) / 3);

    private readonly record struct Flat((double U, double V) A, (double U, double V) B, (double U, double V) C)
    {
        internal double MinU => Math.Min(A.U, Math.Min(B.U, C.U)); internal double MaxU => Math.Max(A.U, Math.Max(B.U, C.U));
        internal double MinV => Math.Min(A.V, Math.Min(B.V, C.V)); internal double MaxV => Math.Max(A.V, Math.Max(B.V, C.V));
    }

    private static Flat[] Flatten(Face face, Func<Point3D, (double U, double V)> map, double period) => face.Triangles.Select(t =>
    {
        var (a, b, c) = (map(t.A), map(t.B), map(t.C));
        if (period > 0) { b.U -= Math.Round((b.U - a.U) / period) * period; c.U -= Math.Round((c.U - a.U) / period) * period; }
        // Counter-clockwise, so each edge keeps the inside on its left when it clips.
        return (b.U - a.U) * (c.V - a.V) - (b.V - a.V) * (c.U - a.U) < 0 ? new Flat(a, c, b) : new Flat(a, b, c);
    }).ToArray();

    private static double Overlap(Flat[] a, Flat[] b, double period, List<(double U, double V)>? centers = null, List<IReadOnlyList<(double U, double V)>>? polygons = null)
    {
        var area = 0d;
        Span<(double U, double V)> polygon = stackalloc (double, double)[16];
        Span<(double U, double V)> next = stackalloc (double, double)[16];
        var sorted = b.OrderBy(t => t.MinV).ToArray();
        foreach (var x in a)
            foreach (var y in sorted)
            {
                if (y.MinV >= x.MaxV) break;
                if (y.MaxV <= x.MinV) continue;
                var shifts = period > 0 ? 1 : 0;
                for (var k = -shifts; k <= shifts; k++)
                {
                    var s = k * period;
                    if (y.MinU + s >= x.MaxU || y.MaxU + s <= x.MinU) continue;
                    polygon[0] = x.A; polygon[1] = x.B; polygon[2] = x.C; var count = 3;
                    count = Clip(polygon, count, next, (y.A.U + s, y.A.V), (y.B.U + s, y.B.V));
                    count = Clip(next, count, polygon, (y.B.U + s, y.B.V), (y.C.U + s, y.C.V));
                    count = Clip(polygon, count, next, (y.C.U + s, y.C.V), (y.A.U + s, y.A.V));
                    if (centers is not null && count > 2)
                    {
                        var (u, v) = (0d, 0d); for (var i = 0; i < count; i++) { u += next[i].U; v += next[i].V; }
                        centers.Add((u / count, v / count));
                    }
                    if (polygons is not null && count > 2) polygons.Add(next[..count].ToArray());
                    for (var i = 1; i + 1 < count; i++)
                        area += ((next[i].U - next[0].U) * (next[i + 1].V - next[0].V) - (next[i].V - next[0].V) * (next[i + 1].U - next[0].U)) / 2;
                }
            }
        return area;
    }

    private static int Clip(ReadOnlySpan<(double U, double V)> input, int count, Span<(double U, double V)> output, (double U, double V) from, (double U, double V) to)
    {
        var written = 0;
        for (var i = 0; i < count; i++)
        {
            var p = input[i]; var q = input[(i + 1) % count];
            var dp = (to.U - from.U) * (p.V - from.V) - (to.V - from.V) * (p.U - from.U);
            var dq = (to.U - from.U) * (q.V - from.V) - (to.V - from.V) * (q.U - from.U);
            if (dp >= 0) output[written++] = p;
            if (dp > 0 && dq < 0 || dp < 0 && dq > 0) { var t = dp / (dp - dq); output[written++] = (p.U + t * (q.U - p.U), p.V + t * (q.V - p.V)); }
        }
        return written;
    }
}

/// <summary>Two parts whose surfaces meet, found from geometry alone.</summary>
/// <param name="Contact">The contact that declares every one of these face pairs, if one does.</param>
public sealed record AssemblyFoundContact(string AOccurrenceId, string APath, string BOccurrenceId, string BPath, SurfaceGeometryKind Surface,
    double GapMm, double AreaMm2, IReadOnlyList<AssemblyContactFacePair> Faces, string? Contact)
{
    public AssemblyContactStatus Status => AssemblyContactGeometry.Status(GapMm);
}

/// <param name="NotAnalysed">Face pairs that are near each other but involve a surface this check cannot measure, by surface kinds.</param>
public sealed record AssemblyContactSurvey(IReadOnlyList<AssemblyFoundContact> Contacts, IReadOnlyDictionary<string, int> NotAnalysed, int NotAnalysedPartPairs)
{
    public IReadOnlyList<AssemblyFoundContact> Undeclared => Contacts.Where(c => c.Contact is null).ToArray();
}

/// <summary>Finds every pair of parts that touch, or nearly touch, at the compiled configuration.</summary>
public static class AssemblyContactFinder
{
    public const double DefaultClearanceMm = .5;

    public static AssemblyContactSurvey Find(AssemblyM1CompilationResult compiled, double clearanceMm = DefaultClearanceMm)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        if (compiled.Ir is not { } ir || compiled.Geometry is not { } geometry) throw new ArgumentException("Contacts need a compiled Assembly.", nameof(compiled));
        if (!double.IsFinite(clearanceMm) || clearanceMm < 0) throw new ArgumentOutOfRangeException(nameof(clearanceMm));
        var measure = new AssemblyContactGeometry(ir, geometry);
        var parts = ir.Instances.Where(i => geometry.InstanceBodies.ContainsKey(i.StableId)).OrderBy(i => i.Path.ToString(), StringComparer.Ordinal).ToArray();
        var faces = parts.Select(part =>
        {
            var body = geometry.InstanceBodies[part.StableId];
            return body.Topology.Faces.OrderBy(f => f.Id.Value).Select(f =>
            {
                var kind = body.TryGetFaceSurfaceGeometry(f.Id, out var surface) ? surface!.Kind : default;
                var analysed = surface is not null && kind is SurfaceGeometryKind.Plane or SurfaceGeometryKind.Cylinder;
                // A free-form face only needs a box, and its control net already bounds it.
                if (surface?.BSplineSurfaceWithKnots is { } spline)
                { var (min, max) = AssemblyContactGeometry.Bounds(spline.ControlPoints.SelectMany(row => row)); return new Candidate(kind, null, min, max); }
                var face = measure.Place(part, f.Id.Value);
                // A face with no mesh is treated as near everything its part is near, so it is counted, never dropped.
                return face is null ? new Candidate(kind, null, new(double.MinValue, double.MinValue, double.MinValue), new(double.MaxValue, double.MaxValue, double.MaxValue))
                    : new Candidate(kind, analysed ? face : null, face.Min, face.Max);
            }).ToArray();
        }).ToArray();
        var boxes = faces.Select(list =>
        {
            var real = list.Where(f => f.Min.X > double.MinValue).ToArray();
            return real.Length == 0 ? (new Point3D(double.MinValue, double.MinValue, double.MinValue), new Point3D(double.MaxValue, double.MaxValue, double.MaxValue))
                : AssemblyContactGeometry.Bounds(real.SelectMany(f => new[] { f.Min, f.Max }));
        }).ToArray();
        var declared = ir.Contacts.SelectMany(c => c.Faces.SelectMany(f => new[]
            { (Key: (c.AOccurrenceId, f.AFace, c.BOccurrenceId, f.BFace), c.Name), (Key: (c.BOccurrenceId, f.BFace, c.AOccurrenceId, f.AFace), c.Name) }))
            .GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First().Name);
        var fused = new AssemblyFusion(ir);
        var result = new List<AssemblyFoundContact>(); var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal); var skippedPairs = 0;
        for (var i = 0; i < parts.Length; i++)
            for (var j = i + 1; j < parts.Length; j++)
            {
                if (!Near(boxes[i].Item1, boxes[i].Item2, boxes[j].Item1, boxes[j].Item2, clearanceMm)) continue;
                // Within one physical piece there is no contact to declare.
                if (fused.Joins(parts[i].StableId, parts[j].StableId)) continue;
                var found = new List<(SurfaceGeometryKind Kind, AssemblyContactFacePair Pair, string? Contact)>(); var before = skipped.Values.Sum();
                foreach (var a in faces[i])
                    foreach (var b in faces[j])
                    {
                        if (!Near(a.Min, a.Max, b.Min, b.Max, clearanceMm)) continue;
                        if (a.Face is null || b.Face is null)
                        {
                            var key = string.Join(" and ", new[] { a.Kind.ToString(), b.Kind.ToString() }.Order(StringComparer.Ordinal));
                            skipped[key] = skipped.GetValueOrDefault(key) + 1; continue;
                        }
                        // A plane and a cylinder meet in a line at most, which carries no area.
                        if (a.Kind != b.Kind || AssemblyContactGeometry.Meet(a.Face, b.Face, clearanceMm) is not { Gap: { } gap, Area: var area }) continue;
                        found.Add((a.Kind, new(a.Face.Id, b.Face.Id, gap, area), declared.GetValueOrDefault((parts[i].StableId, a.Face.Id, parts[j].StableId, b.Face.Id))));
                    }
                if (skipped.Values.Sum() > before) skippedPairs++;
                foreach (var group in found.GroupBy(f => (f.Kind, Status: AssemblyContactGeometry.Status(f.Pair.GapMm), f.Contact)))
                    result.Add(new(parts[i].StableId, parts[i].Path.ToString(), parts[j].StableId, parts[j].Path.ToString(), group.Key.Kind,
                        group.MaxBy(f => Math.Abs(f.Pair.GapMm)).Pair.GapMm, group.Sum(f => f.Pair.AreaMm2), group.Select(f => f.Pair).ToArray(), group.Key.Contact));
            }
        return new(result, skipped, skippedPairs);
    }

    private sealed record Candidate(SurfaceGeometryKind Kind, AssemblyContactGeometry.Face? Face, Point3D Min, Point3D Max);

    internal static bool Near(Point3D aMin, Point3D aMax, Point3D bMin, Point3D bMax, double near) =>
        aMin.X <= bMax.X + near && bMin.X <= aMax.X + near && aMin.Y <= bMax.Y + near && bMin.Y <= aMax.Y + near && aMin.Z <= bMax.Z + near && bMin.Z <= aMax.Z + near;
}
