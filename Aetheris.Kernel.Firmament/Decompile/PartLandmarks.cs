using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Intersections;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Decompile;

/// <summary>One wall of a block: a flat or round face that runs along the pull, leaning by its draft. <paramref name="Draft"/>
/// is positive where the material narrows along the pull.</summary>
public sealed record LandmarkWall(int Group, Vector3D Normal, double Draft, IReadOnlyList<FaceId> Faces, (Point3D Center, double Radius)? Arc);

/// <summary>A closed run of walls seen along a pull, with its rounds taken off: the outline somebody drew. Corner i joins wall i to wall i + 1.</summary>
public sealed record LandmarkBlock(string Name, int Axis, bool Material, IReadOnlyList<LandmarkWall> Walls, double Station, IReadOnlyList<(double X, double Y)> Corners,
    IReadOnlyList<double?> Radii, IReadOnlyList<LandmarkCap> Caps)
{
    /// <summary>The block whose reflection this one is, and across which axis.</summary>
    public (string Of, int Axis, double Station)? Mirror { get; init; }
    /// <summary>The block whose walls these run parallel to, all at one distance.</summary>
    public (string From, double Distance, int Walls)? Offset { get; init; }
}

/// <summary>A flat face that ends a block. <paramref name="Round"/> is the round between it and the walls.</summary>
public sealed record LandmarkCap(FaceId Face, double Station, double TiltDegrees, double? Round, Point3D At, Vector3D Normal);

/// <summary>Coaxial walls that close all the way round on the outside of the part.</summary>
public sealed record LandmarkTurned(string Name, int Axis, Point3D Center, double CapStation, double CapDiameter, double Draft, bool Inside, IReadOnlyList<FaceId> Faces);

/// <summary>A closed curved wall standing on or in the part that is no circle: its rim at the flat end, as the nearest ellipse.</summary>
public sealed record LandmarkOval(string Name, int Axis, double Station, (double X, double Y) Center, double HalfU, double HalfV, double FitError, double Draft, FaceId Cap, IReadOnlyList<FaceId> Faces);

/// <summary>Rounds of one radius between the same two things.</summary>
public sealed record LandmarkRound(double Radius, string Between, string And, bool Inside, IReadOnlyList<FaceId> Faces);

/// <summary>
/// A solid read back as the few things it was drawn from: blocks between flat faces, round holes, turned bosses, and the rounds
/// put on afterwards. Each flat face's boundary is followed through its rounds to the walls behind them, so a corner is where
/// two walls would meet with the round taken off. Measurements come from the exact surfaces. What belongs together is read from
/// shared walls, never from names, and every face that no landmark explains is listed.
/// </summary>
public sealed class PartLandmarks
{
    private const double Coincident = 2e-3, Smooth = .02, MostDraft = 20;
    private readonly BrepBody body;
    private readonly Dictionary<FaceId, SurfaceGeometry> surface;
    private readonly Dictionary<FaceId, SurfaceField> field;
    private readonly Dictionary<LoopId, FaceId> owner;
    private readonly Dictionary<CoedgeId, FaceId> others;
    private readonly Dictionary<FaceId, HashSet<FaceId>> smooth;
    private readonly Dictionary<FaceId, int> group = [];
    private readonly List<List<FaceId>> groups = [];
    private readonly HashSet<FaceId> bored;
    private readonly HashSet<int> rounds = [];
    private readonly Dictionary<FaceId, Vector3D> outward = [];
    private readonly Dictionary<FaceId, Point3D> inside;

    public BrepFeatureSurvey Survey { get; }
    public IReadOnlyList<LandmarkBlock> Blocks { get; private set; } = [];
    /// <summary>A bore that comes out through a leaning or round face, told from the flat face square to it: the side it
    /// can be dimensioned and cut from.</summary>
    private SurveyedHole FromTheSquareSide(SurveyedHole hole)
    {
        if (!hole.Through || Square(hole.Mouth) || !Square(hole.End)) return hole;
        var depth = hole.Depth;
        return new(hole.End, -hole.Direction, [.. hole.Segments.Reverse().Select(s => s with { From = depth - s.To, To = depth - s.From, FromDiameter = s.ToDiameter, ToDiameter = s.FromDiameter })], true, true);

        bool Square(Point3D at) => Survey.Planes.Any(p => double.Abs(p.Normal.Dot(hole.Direction)) > 1 - 1e-9 && double.Abs((p.Inside - at).Dot(p.Normal)) < 1e-6);
    }

    /// <summary>Holes that are made the same way from the same height, under one name.</summary>
    public IReadOnlyList<(string Name, string Kind, IReadOnlyList<SurveyedHole> Members)> Holes { get; }
    public IReadOnlyList<LandmarkTurned> Turned { get; private set; } = [];
    public IReadOnlyList<LandmarkOval> Ovals { get; private set; } = [];
    public IReadOnlyList<LandmarkRound> Rounds { get; private set; } = [];
    /// <summary>The blocks that are one another's reflection across the middle of the part, per axis.</summary>
    public IReadOnlyList<(int Axis, double Station, int Matched, int Of)> Mirrors { get; private set; } = [];
    public IReadOnlyDictionary<FaceId, string> Explained => explained;
    private readonly Dictionary<FaceId, string> explained = [];
    public IReadOnlyList<FaceId> Unexplained => body.Topology.Faces.Select(f => f.Id).Where(f => !explained.ContainsKey(f)).ToArray();
    public SurfaceGeometry Surface(FaceId face) => surface[face];
    public Point3D Inside(FaceId face) => inside.GetValueOrDefault(face);

    public static PartLandmarks? Read(BrepBody body) => BrepFeatureSurvey.Read(body) is { } survey ? new(body, survey) : null;

    private PartLandmarks(BrepBody body, BrepFeatureSurvey survey)
    {
        this.body = body; Survey = survey;
        bored = survey.Holes.SelectMany(h => h.Faces).ToHashSet();
        surface = body.Topology.Faces.ToDictionary(f => f.Id, f => body.TryGetFaceSurfaceGeometry(f.Id, out var s) ? s! : throw new InvalidOperationException("A face has no surface."));
        field = surface.ToDictionary(p => p.Key, p => new SurfaceField(p.Value));
        owner = body.Topology.Faces.SelectMany(f => f.LoopIds.Select(l => (l, f.Id))).ToDictionary(x => x.l, x => x.Id);
        others = body.Topology.Coedges.GroupBy(c => c.EdgeId).Select(g => g.ToArray()).Where(g => g.Length == 2)
            .SelectMany(g => new[] { (g[0].Id, owner[g[1].LoopId]), (g[1].Id, owner[g[0].LoopId]) }).ToDictionary(x => x.Item1, x => x.Item2);
        smooth = body.Topology.Faces.ToDictionary(f => f.Id, _ => new HashSet<FaceId>());
        inside = survey.Patches.Where(p => p.TriangleIndices.Count > 0).GroupBy(p => p.FaceId).ToDictionary(g => g.Key, g => Centre(g.First()));
        foreach (var plane in survey.Planes) outward[plane.Face] = plane.Normal;
        FindSmooth(); FindGroups(); FindRounds();
        Holes = survey.Holes.Select(FromTheSquareSide).GroupBy(LandmarkWriter.Kind).OrderByDescending(g => g.Count()).Select((g, i) => ($"Hole{i + 1}", g.Key, (IReadOnlyList<SurveyedHole>)g.ToArray())).ToArray();
        foreach (var (name, _, members) in Holes) foreach (var f in members.SelectMany(h => h.Faces)) explained.TryAdd(f, name);
        // The flat steps inside a stepped hole.
        foreach (var plane in survey.Planes)
            if (Beside(plane.Face).ToArray() is { Length: > 0 } beside && beside.All(bored.Contains)) explained.TryAdd(plane.Face, explained[beside[0]] + " step");
        ReadBlocks(); ReadOvals(); ReadTurned(); ReadRounds(); ReadMirrors();
    }

    private static Point3D Centre(Core.Brep.Tessellation.DisplayFaceMeshPatch p)
    {
        // The largest triangle's middle lies well inside the face.
        var best = 0; var area = -1d;
        for (var i = 0; i + 2 < p.TriangleIndices.Count; i += 3)
        {
            var (a, b, c) = (p.Positions[p.TriangleIndices[i]], p.Positions[p.TriangleIndices[i + 1]], p.Positions[p.TriangleIndices[i + 2]]);
            if ((b - a).Cross(c - a).Length is var x && x > area) (best, area) = (i, x);
        }
        var (q, r, s) = (p.Positions[p.TriangleIndices[best]], p.Positions[p.TriangleIndices[best + 1]], p.Positions[p.TriangleIndices[best + 2]]);
        return q + ((r - q) + (s - q)) * (1 / 3d);
    }

    public static double Along(Vector3D v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
    public static double Along(Point3D v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
    public static Vector3D Unit(int axis) => new(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0);
    /// <summary>The two coordinates a sketch on XY, XZ or YZ uses.</summary>
    public static (int U, int V) Across(int axis) => axis == 2 ? (0, 1) : axis == 1 ? (0, 2) : (1, 2);

    private CurveGeometry Curve(EdgeId edge, out ParameterInterval trim)
    {
        var binding = body.Bindings.GetEdgeBinding(edge); trim = binding.TrimInterval!.Value;
        return body.Geometry.GetCurve(binding.CurveGeometryId);
    }

    private void FindSmooth()
    {
        foreach (var uses in body.Topology.Coedges.GroupBy(c => c.EdgeId).Select(g => g.ToArray()).Where(g => g.Length == 2))
        {
            var (a, b) = (owner[uses[0].LoopId], owner[uses[1].LoopId]);
            if (a == b) continue;
            var curve = Curve(uses[0].EdgeId, out var t);
            var tangent = new[] { .2, .5, .8 }.All(x => BrepExportPreflight.Evaluate(curve, t.Start + (t.End - t.Start) * x) is { } p
                && field[a].TryAt(p, out _, out var n) && field[b].TryAt(p, out _, out var m) && n.Cross(m).Length <= Smooth);
            if (tangent) { smooth[a].Add(b); smooth[b].Add(a); }
        }
    }

    // Faces that were cut from one surface: the halves of a cylinder, the pieces of a wall with something standing on it.
    private void FindGroups()
    {
        foreach (var face in body.Topology.Faces.Select(f => f.Id))
        {
            var index = groups.FindIndex(g => Same(surface[g[0]], surface[face]) && (!outward.TryGetValue(face, out var n) || n.Dot(outward[g[0]]) > 0));
            if (index < 0) { index = groups.Count; groups.Add([]); }
            groups[index].Add(face); group[face] = index;
        }
    }

    private static bool Same(SurfaceGeometry a, SurfaceGeometry b)
    {
        static bool Line(Point3D p, Vector3D d, Point3D q, Vector3D e) => d.Cross(e).Length < 1e-5 && (q - p).Cross(d).Length < Coincident;
        if (a.Plane is { } p && b.Plane is { } q) return p.Normal.ToVector().Cross(q.Normal.ToVector()).Length < 1e-5 && double.Abs((q.Origin - p.Origin).Dot(p.Normal.ToVector())) < Coincident;
        if (a.Cylinder is { } c && b.Cylinder is { } d) return double.Abs(c.Radius - d.Radius) < Coincident && Line(c.Origin, c.Axis.ToVector(), d.Origin, d.Axis.ToVector());
        if (a.Cone is { } k && b.Cone is { } l) return double.Abs(k.SemiAngleRadians - l.SemiAngleRadians) < 1e-5 && (k.Apex - l.Apex).Length < .05 && k.Axis.ToVector().Cross(l.Axis.ToVector()).Length < 1e-5;
        if (a.Sphere is { } s && b.Sphere is { } r) return double.Abs(s.Radius - r.Radius) < Coincident && (s.Center - r.Center).Length < Coincident;
        return ReferenceEquals(a, b);
    }

    // A round is a curved face that runs smoothly into at least two others.
    private void FindRounds()
    {
        for (var g = 0; g < groups.Count; g++)
            if (surface[groups[g][0]].Plane is null && !groups[g].Any(bored.Contains) && !StandsOnFlat(g)
                && groups[g].SelectMany(f => smooth[f]).Select(f => group[f]).Where(x => x != g).Distinct().Count() >= 2)
                rounds.Add(g);
    }

    // A curved wall and its own continuations that alone make up the rim of a flat face: a boss, however it is represented.
    private bool StandsOnFlat(int g) => groups[g].SelectMany(Beside).Distinct().Any(cap => surface[cap].Plane is not null && body.Topology.GetFace(cap).LoopIds.Any(l =>
    {
        var rim = RimOf(l, cap);
        return rim.Any(f => group[f] == g) && rim.All(f => surface[f].Plane is null && !bored.Contains(f) && !smooth[f].Contains(cap) && surface[f].Kind == surface[groups[g][0]].Kind)
            && rim.Select(f => group[f]).Distinct().Count() <= 2 && rim.All(a => rim.All(b => a == b || smooth[a].Contains(b)));
    }));

    private FaceId[] RimOf(LoopId loop, FaceId cap) => body.Topology.GetLoop(loop).CoedgeIds.Select(c => Opposite(c)).OfType<FaceId>().Where(f => f != cap).Distinct().ToArray();
    private FaceId? Opposite(CoedgeId use) => others.TryGetValue(use, out var f) ? f : null;
    private IEnumerable<FaceId> Beside(FaceId face) => body.Topology.GetFace(face).LoopIds.SelectMany(l => RimOf(l, face)).Distinct();

    private bool IsRound(FaceId f) => rounds.Contains(group[f]);

    private double? RadiusOf(FaceId f, Point3D? at = null) => surface[f] switch
    {
        { Cylinder: { } c } => c.Radius, { Sphere: { } s } => s.Radius, { Torus: { } t } => t.MinorRadius,
        { Cone: { } k } when at is { } p => double.Abs((p - k.Apex).Dot(k.Axis.ToVector())) * double.Tan(k.SemiAngleRadians),
        _ => null
    };

    /// <summary>The walls round one loop of a flat face, in order, looking through the rounds, and where the loop goes over from each to the next.
    /// A tilted end may be cut into by other things, which are passed over when <paramref name="lenient"/>.</summary>
    private (List<int> Walls, List<Point3D> Joints)? WallsOf(LoopId loop, FaceId cap, int axis, bool lenient = false)
    {
        var walls = new List<int>(); var joints = new List<Point3D>();
        foreach (var coedge in body.Topology.GetLoop(loop).CoedgeIds.Select(body.Topology.GetCoedge))
        {
            var edge = body.Topology.GetEdge(coedge.EdgeId);
            body.TryGetVertexPoint(coedge.IsReversed ? edge.EndVertexId : edge.StartVertexId, out var from);
            if (Opposite(coedge.Id) is not { } next || bored.Contains(next)) { if (lenient) continue; return null; }
            if (IsRound(next))
            {
                // A round that leaves the cap smoothly hides the wall on its other side; any other round is a corner between walls.
                if (!smooth[next].Any(f => group[f] == group[cap])) { if (!lenient && surface[next].Cylinder is not null && IsWall(next, axis) && !smooth[next].Any(f => IsWall(f, axis))) Add(group[next], from); continue; }
                var behind = smooth[next].Where(f => group[f] != group[cap] && !IsRound(f) && IsWall(f, axis)).Select(f => group[f]).Distinct().ToArray();
                if (behind.Length == 1) Add(behind[0], from);
                continue;
            }
            if (!IsWall(next, axis) || lenient && surface[next].Plane is null) { if (lenient) continue; return null; }
            Add(group[next], from);
        }
        while (walls.Count > 1 && walls[0] == walls[^1]) { joints[0] = joints[^1]; walls.RemoveAt(walls.Count - 1); joints.RemoveAt(joints.Count - 1); }
        return (walls, joints);
        void Add(int g, Point3D at) { if (walls.Count == 0 || walls[^1] != g) { walls.Add(g); joints.Add(at); } }
    }

    private bool IsWall(FaceId f, int axis)
    {
        var limit = double.Sin(MostDraft * double.Pi / 180);
        return surface[f] switch
        {
            { Plane: { } p } => double.Abs(Along(p.Normal.ToVector(), axis)) < limit,
            { Cylinder: { } c } => double.Abs(Along(c.Axis.ToVector(), axis)) > 1 - 1e-9,
            { Cone: { } k } => double.Abs(Along(k.Axis.ToVector(), axis)) > 1 - 1e-9 && k.SemiAngleRadians < MostDraft * double.Pi / 180,
            _ => false
        };
    }

    private void ReadBlocks()
    {
        var levels = Survey.Planes.Where(p => Enumerable.Range(0, 3).Any(a => double.Abs(Along(p.Normal, a)) > 1 - 1e-9)).ToArray();
        var order = Enumerable.Range(0, 3).OrderByDescending(a => levels.Where(p => double.Abs(Along(p.Normal, a)) > .99).Sum(p => p.Area)).ToArray();
        var used = new HashSet<int>(); var blocks = new List<LandmarkBlock>();
        foreach (var axis in order)
        {
            var rings = new List<(List<int> Walls, List<Point3D> Joints, List<LandmarkCap> Caps)>();
            var facing = Survey.Planes.Where(p => !explained.ContainsKey(p.Face) && double.Abs(Along(p.Normal, axis)) > double.Cos(MostDraft * double.Pi / 180) && !used.Contains(group[p.Face])).ToArray();
            foreach (var lenient in new[] { false, true })
            {
                if (lenient) DropUnions();
                foreach (var cap in facing.Where(c => lenient || Level(c, axis)).Where(c => !lenient || !rings.Any(r => r.Caps.Any(x => x.Face == c.Face))))
                    foreach (var loop in body.Topology.GetFace(cap.Face).LoopIds)
                    {
                        if (WallsOf(loop, cap.Face, axis, lenient) is not { Walls.Count: >= 2 } found || found.Walls.Any(used.Contains)) continue;
                        var (walls, joints) = found;
                        if (walls.Distinct().Count() == 2 && walls.All(w => surface[groups[w][0]].Plane is not null)) continue;
                        var round = RimOf(loop, cap.Face).Where(f => IsRound(f) && smooth[f].Contains(cap.Face)).Select(f => RollingRadius(f, cap.Face)).FirstOrDefault(r => r.HasValue);
                        var entry = new LandmarkCap(cap.Face, Along(cap.Inside, axis), double.Acos(double.Min(1, double.Abs(Along(cap.Normal, axis)))) * 180 / double.Pi, round, cap.Inside, cap.Normal);
                        var known = rings.FindIndex(r => r.Walls.Count(walls.Contains) >= double.Max(2, .6 * (lenient ? double.Min(r.Walls.Count, walls.Count) : double.Max(r.Walls.Count, walls.Count))));
                        if (known < 0) { if (!lenient) rings.Add((walls, joints, [entry])); }
                        else
                        {
                            rings[known].Caps.Add(entry);
                            if (!lenient && walls.Count > rings[known].Walls.Count) rings[known] = (walls, joints, rings[known].Caps);
                        }
                    }
            }
            // The outline of several blocks run together says nothing that the blocks do not.
            void DropUnions() => rings.RemoveAll(r => r.Walls.Count > 2 && r.Walls.Select(w => double.Round(DraftOf(w, axis), 2)).Distinct().Count() > 1
                && rings.Where(o => !ReferenceEquals(o.Walls, r.Walls)).SelectMany(o => o.Walls).ToHashSet() is var rest && r.Walls.Count(rest.Contains) >= .8 * r.Walls.Count
                && rings.Any(o => !ReferenceEquals(o.Walls, r.Walls) && o.Walls.Count < r.Walls.Count && o.Walls.Count(r.Walls.Contains) >= .6 * o.Walls.Count));
            foreach (var (walls, joints, caps) in rings)
                if (Block(walls, joints, caps, axis, levels) is { } block) blocks.Add(block);
            foreach (var (walls, _, _) in rings) used.UnionWith(walls);
            used.UnionWith(rings.SelectMany(r => r.Caps).Select(c => group[c.Face]));
        }
        Blocks = blocks.OrderByDescending(b => b.Axis == order[0]).ThenByDescending(Span).Select((b, i) => b with { Name = $"{(b.Material ? "Block" : "Opening")}{i + 1}" }).ToArray();
        foreach (var block in Blocks)
        {
            foreach (var wall in block.Walls) foreach (var f in groups[wall.Group]) explained.TryAdd(f, $"{block.Name} wall");
            foreach (var cap in block.Caps) explained.TryAdd(cap.Face, $"{block.Name} end");
        }
        Blocks = Blocks.Select(Relate).ToArray();
        static double Span(LandmarkBlock b) => (b.Corners.Max(c => c.X) - b.Corners.Min(c => c.X)) * (b.Corners.Max(c => c.Y) - b.Corners.Min(c => c.Y));
    }

    private static bool Level(SurveyedPlane p, int axis) => double.Abs(Along(p.Normal, axis)) > 1 - 1e-9;

    private double DraftOf(int g, int axis) => outward.TryGetValue(groups[g][0], out var n) ? double.Asin(Along(n, axis)) * 180 / double.Pi : 0;

    private LandmarkBlock Relate(LandmarkBlock block)
    {
        foreach (var other in Blocks)
        {
            if (string.CompareOrdinal(other.Name, block.Name) == 0) continue;
            // Facing walls at one distance: a hollow, or a lip that follows an edge.
            if (block.Offset is null && other.Axis == block.Axis && other.Material != block.Material && other.Walls.Count == block.Walls.Count)
            {
                var gaps = block.Walls.Where(w => w.Arc is null).Select(w => other.Walls.Where(o => o.Arc is null && o.Normal.Dot(w.Normal) < -1 + 1e-6)
                    .Select(o => field[groups[o.Group][0]].DistanceAt(surface[groups[w.Group][0]].Plane!.Value.Origin)).ToArray()).ToArray();
                // Parallel walls further round face this one too, so the distance has to be one that every wall has.
                if (gaps.Length > 2 && IndexOf(other) < IndexOf(block) && gaps[0].Where(d => gaps.All(g => g.Any(x => double.Abs(x - d) < 5e-3))).Order().ToArray() is { Length: > 0 } common)
                    block = block with { Offset = (other.Name, common[0], gaps.Length) };
            }
            if (block.Mirror is not null || IndexOf(other) > IndexOf(block) || other.Axis != block.Axis || other.Corners.Count != block.Corners.Count || double.Abs(other.Station - block.Station) > 1e-6) continue;
            foreach (var axis in Enumerable.Range(0, 3).Where(a => a != block.Axis))
            {
                var middle = double.Round((Along(Survey.Minimum, axis) + Along(Survey.Maximum, axis)) / 2, 6); var first = Across(block.Axis).U == axis;
                if (block.Corners.All(c => other.Corners.Any(o => double.Abs((first ? o.X + c.X : o.Y + c.Y) - 2 * middle) < 5e-3 && double.Abs(first ? o.Y - c.Y : o.X - c.X) < 5e-3)))
                    block = block with { Mirror = (other.Name, axis, middle) };
            }
        }
        return block;
        int IndexOf(LandmarkBlock b) => Blocks.Select((x, i) => (x.Name, i)).First(x => x.Name == b.Name).i;
    }

    /// <summary>The ball that touches the neighbour where it touches this round: a radius for any representation.</summary>
    private double? RollingRadius(FaceId round, FaceId beside)
    {
        if (RadiusOf(round) is { } exact) return exact;
        if (!inside.TryGetValue(round, out var p) || !field[round].TryAt(p, out var off, out var n)) return null;
        p -= n * off;
        // Both sides of the round hold such a ball. The one the round was rolled with is the larger.
        double? found = null;
        foreach (var side in new[] { 1d, -1d })
        {
            double Gap(double r) => field[beside].DistanceAt(p + n * (side * r)) - r;
            double low = 1e-3, high = Survey.Size.Length / 4;
            if (Gap(low) <= 0 || Gap(high) >= 0) continue;
            for (var i = 0; i < 60; i++) { var m = (low + high) / 2; if (Gap(m) > 0) low = m; else high = m; }
            if (found is null || low > found) found = low;
        }
        return found;
    }

    private void ReadOvals()
    {
        var found = new List<LandmarkOval>();
        foreach (var cap in Survey.Planes.Where(p => !explained.ContainsKey(p.Face)))
        {
            var axis = Enumerable.Range(0, 3).FirstOrDefault(a => double.Abs(Along(cap.Normal, a)) > 1 - 1e-9, -1);
            if (axis < 0) continue;
            foreach (var loop in body.Topology.GetFace(cap.Face).LoopIds)
            {
                var rim = RimOf(loop, cap.Face);
                if (rim.Length == 0 || !rim.All(f => surface[f].BSplineSurfaceWithKnots is not null && !IsRound(f))) continue;
                var (u, v) = Across(axis);
                var points = body.Topology.GetLoop(loop).CoedgeIds.Select(c => body.Topology.GetCoedge(c).EdgeId).SelectMany(e =>
                {
                    var curve = Curve(e, out var t);
                    return Enumerable.Range(0, 65).Select(i => BrepExportPreflight.Evaluate(curve, t.Start + (t.End - t.Start) * i / 64d)!.Value);
                }).Select(p => (X: Along(p, u), Y: Along(p, v))).ToArray();
                var (x, y) = ((points.Min(p => p.X) + points.Max(p => p.X)) / 2, (points.Min(p => p.Y) + points.Max(p => p.Y)) / 2);
                var (a, b) = ((points.Max(p => p.X) - points.Min(p => p.X)) / 2, (points.Max(p => p.Y) - points.Min(p => p.Y)) / 2);
                var error = points.Max(p => double.Abs(double.Hypot((p.X - x) / a, (p.Y - y) / b) - 1) * double.Min(a, b));
                var leans = rim.Where(inside.ContainsKey).Select(f => field[f].TryAt(inside[f], out _, out var n) ? double.Abs(double.Asin(Along(n, axis))) * 180 / double.Pi : 0).ToArray();
                found.Add(new($"Oval{found.Count + 1}", axis, Along(cap.Inside, axis), (x, y), a, b, error, leans.DefaultIfEmpty(0).Average(), cap.Face, rim));
                foreach (var f in rim) explained.TryAdd(f, found[^1].Name + " wall");
                explained.TryAdd(cap.Face, found[^1].Name + " end");
            }
        }
        Ovals = found;
    }

    private LandmarkBlock? Block(List<int> ring, List<Point3D> joints, List<LandmarkCap> caps, int axis, SurveyedPlane[] levels)
    {
        var (u, v) = Across(axis);
        var walls = ring.Select(g =>
        {
            var f = groups[g][0]; var s = surface[f];
            var n = outward.TryGetValue(f, out var flat) ? flat : Vector3D.Zero;
            var arc = s.Cylinder is { } c ? ((Point3D, double)?)(c.Origin, c.Radius) : null;
            return new LandmarkWall(g, n, flatDraft(n), groups[g], arc);
            double flatDraft(Vector3D m) => m == Vector3D.Zero ? 0 : double.Asin(Along(m, axis)) * 180 / double.Pi;
        }).ToArray();
        // Numbers are roundest at the height the outline was drawn at.
        var stations = caps.Where(c => c.TiltDegrees < 1e-6).Select(c => c.Station).Concat(levels.Where(p => double.Abs(Along(p.Normal, axis)) > .999).Select(p => p.Offset * Along(p.Normal, axis)))
            .Select(x => double.Round(x, 6)).Distinct().ToArray();
        (double Score, double Station, List<(double, double)> Corners)? best = null;
        foreach (var station in stations)
        {
            if (Corners(walls, joints, station, axis, u, v) is not { } corners) continue;
            var score = corners.Sum(c => Roundness(c.Item1) + Roundness(c.Item2)) / (2d * corners.Count) + (caps.Any(c => double.Abs(c.Station - station) < 1e-6) ? .05 : 0);
            if (best is null || score > best.Value.Score + 1e-9) best = (score, station, corners);
        }
        if (best is not { } chosen) return null;
        var centre = (X: chosen.Corners.Average(c => c.Item1), Y: chosen.Corners.Average(c => c.Item2));
        // Material lies behind a wall whose outward normal points away from the middle.
        var vote = 0d;
        for (var i = 0; i < walls.Length; i++)
        {
            if (walls[i].Normal == Vector3D.Zero) continue;
            var (a, b) = (chosen.Corners[(i + walls.Length - 1) % walls.Length], chosen.Corners[i]);
            var mid = ((a.Item1 + b.Item1) / 2 - centre.X, (a.Item2 + b.Item2) / 2 - centre.Y);
            vote += (mid.Item1 * Along(walls[i].Normal, u) + mid.Item2 * Along(walls[i].Normal, v)) * double.Hypot(b.Item1 - a.Item1, b.Item2 - a.Item2);
        }
        var radii = new List<double?>();
        for (var i = 0; i < walls.Length; i++)
        {
            var (a, b) = (walls[i].Group, walls[(i + 1) % walls.Length].Group);
            var between = groups.Where((_, g) => rounds.Contains(g)).SelectMany(g => g).Where(f => smooth[f].Any(x => group[x] == a) && smooth[f].Any(x => group[x] == b)
                && surface[f].Sphere is null && surface[f].BSplineSurfaceWithKnots is null).ToArray();
            var corner = Lift(chosen.Corners[i], chosen.Station, axis);
            radii.Add(between.Length == 0 ? null : RadiusOf(between[0], corner));
            foreach (var f in between) explained.TryAdd(f, "corner");
        }
        // Counter-clockwise from the lower left, as a sketch wants it.
        var count = walls.Length; var at = chosen.Corners;
        if (Enumerable.Range(0, count).Sum(i => at[i].Item1 * at[(i + 1) % count].Item2 - at[(i + 1) % count].Item1 * at[i].Item2) < 0)
        {
            walls = walls.Reverse().ToArray();
            int Back(int i) => (2 * count - 2 - i) % count;
            chosen.Corners = Enumerable.Range(0, count).Select(i => at[Back(i)]).ToList(); radii = Enumerable.Range(0, count).Select(i => radii[Back(i)]).ToList();
        }
        var start = Enumerable.Range(0, count).MinBy(i => (double.Round(chosen.Corners[i].Item2, 3), double.Round(chosen.Corners[i].Item1, 3)));
        walls = Turn(walls); chosen.Corners = Turn(chosen.Corners).ToList(); radii = Turn(radii).ToList();
        T[] Turn<T>(IReadOnlyList<T> items) => Enumerable.Range(0, count).Select(i => items[(i + start) % count]).ToArray();
        return new("", axis, vote > 0 || vote == 0 && walls.All(w => w.Arc is not null), walls, chosen.Station, chosen.Corners, radii, caps.DistinctBy(c => c.Face).OrderBy(c => c.Station).ToArray());
    }

    public static Point3D Lift((double X, double Y) p, double station, int axis) => axis == 2 ? new(p.X, p.Y, station) : axis == 1 ? new(p.X, station, p.Y) : new(station, p.X, p.Y);

    private static double Roundness(double x)
    {
        x = double.Abs(x);
        return double.Abs(x - double.Round(x)) < 1e-3 ? 1 : double.Abs(x * 2 - double.Round(x * 2)) < 1e-3 ? .8 : double.Abs(x * 10 - double.Round(x * 10)) < 2e-3 ? .5 : 0;
    }

    private List<(double, double)>? Corners(LandmarkWall[] walls, List<Point3D> joints, double station, int axis, int u, int v)
    {
        var corners = new List<(double, double)>();
        for (var i = 0; i < walls.Length; i++)
        {
            var (a, b) = (walls[i], walls[(i + 1) % walls.Length]);
            if (a.Arc is null && b.Arc is null)
            {
                var (p, q) = (Trace(a), Trace(b)); var det = p.A * q.B - q.A * p.B;
                if (double.Abs(det) < 1e-6) return null;
                corners.Add(((p.C * q.B - q.C * p.B) / det, (p.A * q.C - q.A * p.C) / det));
                continue;
            }
            // A round wall meets its neighbour where the part's own edge does.
            var at = joints[(i + 1) % walls.Length];
            corners.Add((Along(at, u), Along(at, v)));
        }
        return corners;

        (double A, double B, double C) Trace(LandmarkWall w)
        {
            var plane = surface[w.Faces[0]].Plane!.Value; var n = plane.Normal.ToVector();
            return (Along(n, u), Along(n, v), (plane.Origin - Point3D.Origin).Dot(n) - Along(n, axis) * station);
        }
    }

    private void ReadTurned()
    {
        var turned = new List<LandmarkTurned>();
        for (var g = 0; g < groups.Count; g++)
        {
            var f = groups[g][0]; if (surface[f].Cone is null && surface[f].Cylinder is null) continue;
            if (rounds.Contains(g) || groups[g].Any(bored.Contains) || groups[g].Any(explained.ContainsKey)) continue;
            var axis = surface[f] switch { { Cone: { } k } => k.Axis.ToVector(), { Cylinder: { } c } => c.Axis.ToVector(), _ => Vector3D.Zero };
            var a = Enumerable.Range(0, 3).FirstOrDefault(i => double.Abs(Along(axis, i)) > 1 - 1e-9, -1);
            if (a < 0) continue;
            // The flat end this wall runs to gives the station its size is read at.
            var cap = Survey.Planes.Where(p => double.Abs(Along(p.Normal, a)) > 1 - 1e-9 && groups[g].Any(w => Touch(w, p.Face))).OrderByDescending(p => p.Area).FirstOrDefault();
            if (cap is null) continue;
            var station = Along(cap.Inside, a);
            var (centre, radius, draft) = surface[f] is { Cone: { } q }
                ? (q.Apex, double.Abs(station - Along(q.Apex, a)) * double.Tan(q.SemiAngleRadians), q.SemiAngleRadians * 180 / double.Pi)
                : (surface[f].Cylinder!.Value.Origin, surface[f].Cylinder!.Value.Radius, 0d);
            var twin = turned.FirstOrDefault(t => t.Axis == a && double.Abs(t.CapStation - station) < 1e-3 && double.Abs(t.CapDiameter - 2 * radius) < 5e-3 && double.Abs(t.Draft - draft) < 5e-3 && t.Inside == Concave(f));
            turned.Add(new(twin?.Name ?? $"Turned{turned.Select(t => t.Name).Distinct().Count() + 1}", a, centre, station, 2 * radius, draft, Concave(f), groups[g]));
            foreach (var w in groups[g]) explained.TryAdd(w, turned[^1].Name);
            explained.TryAdd(cap.Face, $"{turned[^1].Name} end");
        }
        Turned = turned;
    }

    private bool Touch(FaceId a, FaceId b)
    {
        var edges = body.Topology.GetFace(a).LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).Select(c => body.Topology.GetCoedge(c).EdgeId).ToHashSet();
        return body.Topology.GetFace(b).LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).Any(c => edges.Contains(body.Topology.GetCoedge(c).EdgeId));
    }

    private void ReadRounds()
    {
        var found = new List<(double Radius, string A, string B, bool Inside, FaceId Face)>();
        foreach (var face in rounds.SelectMany(g => groups[g]))
        {
            if (explained.ContainsKey(face)) continue;
            var joined = smooth[face].Where(f => !IsRound(f)).Select(f => explained.GetValueOrDefault(f, $"face {f.Value}")).Order(StringComparer.Ordinal).ToArray();
            if (joined.Length < 2 || RollingRadius(face, smooth[face].Where(f => !IsRound(f)).OrderByDescending(f => surface[f].Plane is not null).First()) is not { } radius) { explained[face] = "where rounds meet"; continue; }
            found.Add((surface[face].BSplineSurfaceWithKnots is null ? double.Round(radius, 3) : double.Round(radius * 2) / 2, joined[0], joined[1], Concave(face), face)); explained[face] = "round";
        }
        Rounds = found.GroupBy(x => (x.Radius, x.A, x.B, x.Inside)).Select(g => new LandmarkRound(g.Key.Radius, g.Key.A, g.Key.B, g.Key.Inside, g.Select(x => x.Face).ToArray())).ToArray();
        // A patch in a corner of rounds has no other meaning.
        foreach (var f in body.Topology.Faces.Select(f => f.Id)) if (!explained.ContainsKey(f) && surface[f].Plane is null && !bored.Contains(f) && smooth[f].Count > 0 && smooth[f].All(IsRound)) explained[f] = "where rounds meet";
    }

    // The outward side of a round wall points at its own centre where material surrounds it.
    private bool Concave(FaceId face) => Survey.Patches.FirstOrDefault(p => p.FaceId == face) is { } patch && inside.TryGetValue(face, out var p)
        && (RollingCentre(face, p) ?? p) is var centre && Facing(patch).Dot(centre - p) > 0;

    private Point3D? RollingCentre(FaceId face, Point3D p)
    {
        if (!field[face].TryAt(p, out _, out var n)) return null;
        if (surface[face].BSplineSurfaceWithKnots is null) return p - n;
        // A spline has no centre of its own: a step along the surface tells which way it bends.
        var patch = Survey.Patches.First(q => q.FaceId == face);
        var bend = patch.Positions.Where(q => (q - p).Length > 1e-3).Sum(q => (q - p).Dot(n) / (q - p).LengthSquared);
        return p + n * double.Sign(bend);
    }

    private Vector3D Facing(Core.Brep.Tessellation.DisplayFaceMeshPatch p)
    {
        var sum = Vector3D.Zero;
        for (var i = 0; i + 2 < p.TriangleIndices.Count; i += 3)
        {
            var (a, b, c) = (p.Positions[p.TriangleIndices[i]], p.Positions[p.TriangleIndices[i + 1]], p.Positions[p.TriangleIndices[i + 2]]);
            sum += (b - a).Cross(c - a);
        }
        return sum * Survey.Orientation;
    }

    private void ReadMirrors()
    {
        var found = new List<(int, double, int, int)>();
        for (var axis = 0; axis < 3; axis++)
        {
            var middle = (Along(Survey.Minimum, axis) + Along(Survey.Maximum, axis)) / 2;
            var n = Unit(axis); var station = middle;
            Point3D Point(Point3D p) => p - n * (2 * (Along(p, axis) - station));
            var matched = body.Topology.Faces.Count(f => inside.TryGetValue(f.Id, out var p) && Point(p) is var q && groups.Any(g => field[g[0]].DistanceAt(q) < 5e-2 && surface[g[0]].Kind == surface[f.Id].Kind));
            found.Add((axis, middle, matched, surface.Count));
        }
        Mirrors = found;
    }
}
