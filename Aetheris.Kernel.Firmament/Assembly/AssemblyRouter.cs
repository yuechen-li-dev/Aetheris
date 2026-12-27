using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>Something to keep away from, in the axes of the layout.</summary>
/// <param name="Planes">Where it has flat faces that look along an axis: the axis, the place, and which way the face looks. 0 is the middle of a round opening.</param>
/// <param name="Leaves">The straight in front of a port of this part, where the pipe is still leaving it and cannot keep its distance.</param>
internal sealed record RouteObstacle(string Name, Func<Point3D, double> Distance, Point3D Min, Point3D Max, IReadOnlyList<(int Axis, double At, int Side)> Planes)
{
    internal List<(Point3D From, Vector3D Along, double Length)> Leaves { get; } = [];
}

/// <summary>One end of the search. It is a port or a free point, or a corner that is there already and gets its second leg.</summary>
/// <param name="Travel">The way that the path goes there, from start to end. Null when any will do.</param>
/// <param name="Room">For a corner: how much of its other leg the bend may take.</param>
/// <param name="Straight">For a port: how far the path goes straight before it may turn.</param>
internal sealed record RouteEnd(Point3D At, Vector3D? Travel, bool IsCorner, double RadiusMm, double Room, double Straight);

/// <summary>
/// The cheapest way along the axes from one end to the other. Candidate corners lie on a grid of places that matter: the ends, and the
/// faces of the obstacles moved out by the distance to keep. A* goes from corner to corner, so every leg is long enough for its bends.
/// Each leg and bend is checked against the solids themselves. The search is exact on its grid and the same every time.
/// </summary>
internal sealed class AssemblyRouter(IReadOnlyList<RouteObstacle> obstacles, double need, double bend, double turnCost, double step, double lowest)
{
    /// <summary>A stretch shorter than this, whose distance is still in doubt, counts as too close.</summary>
    internal const double Doubt = 0.25;
    private const int MostStates = 300_000;
    private static readonly Vector3D[] Ways = [new(0, 0, 1), new(0, 0, -1), new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0)];
    private readonly Dictionary<(long, int), bool> clear = []; private readonly Dictionary<(long, int, int), bool> turns = [];

    private static double C(Point3D p, int axis) => axis switch { 0 => p.X, 1 => p.Y, _ => p.Z };
    private static int Axis(int way) => way < 2 ? 2 : way < 4 ? 0 : 1;
    private static bool Along(Vector3D v, int way) => (v - Ways[way]).Length < 1e-9;

    internal IReadOnlyList<Point3D>? Find(RouteEnd start, RouteEnd end, out string? why)
    {
        why = null; var grid = Enumerable.Range(0, 3).Select(a => Places(a, start, end)).ToArray(); long ny = grid[1].Length, nz = grid[2].Length;
        int Index(int axis, double v) => Array.FindIndex(grid[axis], x => Math.Abs(x - v) < 1e-9);
        (int X, int Y, int Z) Cell(Point3D p) => (Index(0, p.X), Index(1, p.Y), Index(2, p.Z));
        Point3D At((int X, int Y, int Z) c) => new(grid[0][c.X], grid[1][c.Y], grid[2][c.Z]);
        long Id((int X, int Y, int Z) c) => (c.X * ny + c.Y) * nz + c.Z;

        var first = Cell(start.At); var goal = Cell(end.At); var from = (Cell: first, Way: -1);
        var cost = new Dictionary<(long, int), double> { [(Id(first), -1)] = 0 }; var before = new Dictionary<(long, int), ((int, int, int) Cell, int Way)>();
        var done = new HashSet<(long, int)>(); var queue = new PriorityQueue<((int X, int Y, int Z) Cell, int Way), (double, long)>(); long order = 0;
        queue.Enqueue(from, (Left(start.At, -1), order++));
        while (queue.TryDequeue(out var now, out _))
        {
            var key = (Id(now.Cell), now.Way); if (!done.Add(key)) continue;
            // The goal is only ever queued as a finished path.
            if (now.Way >= 100)
            {
                var path = new List<Point3D>(); var at = now;
                while (true) { path.Add(At(at.Cell)); if (at.Way == -1) break; at = before[(Id(at.Cell), at.Way)]; }
                path.Reverse(); return path;
            }
            if (done.Count > MostStates) { why = "the space is too full to search. Give the path a corner of your own and route up to it with --between."; return null; }
            var here = At(now.Cell); var spent = cost[key];
            for (var way = 0; way < 6; way++)
            {
                // What the turn here takes from the new leg.
                double setback = 0, turn = 0; var bent = false;
                if (now.Way == -1)
                {
                    if (start.Travel is { } travel)
                    {
                        if (!start.IsCorner) { if (!Along(travel, way)) continue; }
                        else if (Corner(travel, Ways[way], start.RadiusMm, start.Room) is { } taken) { setback = taken; bent = taken > 0; turn = bent ? turnCost : 0; }
                        else continue;
                    }
                }
                else { if (Axis(way) == Axis(now.Way)) continue; setback = bend; bent = true; turn = turnCost; }

                var axis = Axis(way); var sign = way % 2 == 0 ? 1 : -1; var cell = now.Cell; var length = 0d; var turned = !bent;
                while (true)
                {
                    var next = axis switch { 0 => (cell.X + sign, cell.Y, cell.Z), 1 => (cell.X, cell.Y + sign, cell.Z), _ => (cell.X, cell.Y, cell.Z + sign) };
                    var i = axis switch { 0 => next.Item1, 1 => next.Item2, _ => next.Item3 };
                    if (i < 0 || i >= grid[axis].Length || !Clear(cell, next, sign > 0 ? way : way ^ 1, sign)) break;
                    length += Math.Abs(grid[axis][i] - C(At(cell), axis)); cell = next;
                    if (length < setback - 1e-9) continue;
                    if (!turned)
                    {
                        // The bend is the same however long the leg after it is.
                        if (!Turn(now.Way, here, now.Way == -1 ? start.Travel!.Value : Ways[now.Way], way, now.Way == -1 ? start.RadiusMm : bend, Id(now.Cell))) break;
                        turned = true;
                    }
                    var there = At(cell); var g = spent + turn + length;
                    if (cell == goal && Arrives(there, way, length, setback) is { } last) Push(cell, way + 100, g + last);
                    if (length >= Math.Max(setback + bend, now.Way == -1 && !start.IsCorner ? start.Straight : 0) - 1e-9) Push(cell, way, g);
                }

                void Push((int, int, int) to, int as_, double g)
                {
                    var k = (Id(to), as_); if (done.Contains(k) || cost.TryGetValue(k, out var known) && known <= g + 1e-9) return;
                    cost[k] = g; before[k] = now; queue.Enqueue((to, as_), (g + (as_ >= 100 ? 0 : Left(At(to), as_)), order++));
                }
            }
        }
        why = "there is no way along the axes that keeps the distance and leaves room for the bends."; return null;

        // Never more than what is really left, so the first path found is the cheapest.
        double Left(Point3D p, int way)
        {
            var d = end.At - p; var straight = Math.Abs(d.X) + Math.Abs(d.Y) + Math.Abs(d.Z);
            var turnsLeft = way >= 0 && (end.Travel is { } t && !end.IsCorner && !Along(t, way) || (d - Ways[way] * d.Dot(Ways[way])).Length > 1e-9 || d.Dot(Ways[way]) < -1e-9);
            return straight + (turnsLeft ? turnCost : 0);
        }

        double? Arrives(Point3D at, int way, double length, double setback)
        {
            if (end.Travel is not { } travel) return 0;
            if (!end.IsCorner) return Along(travel, way) && (setback == 0 || length >= Math.Max(setback, end.Straight) - 1e-9) ? 0 : null;
            if (Corner(Ways[way], travel, end.RadiusMm, end.Room) is not { } taken || length < setback + taken - 1e-9) return null;
            return taken == 0 ? 0 : Bends(at, Ways[way], travel, end.RadiusMm) ? turnCost : null;
        }

        bool Clear((int X, int Y, int Z) a, (int X, int Y, int Z) b, int up, int sign)
        {
            if (sign < 0) (a, b) = (b, a);
            var key = (Id(a), up); if (!clear.TryGetValue(key, out var free)) clear[key] = free = Blocks(new WireStraight(At(a), At(b))) is null;
            return free;
        }

        bool Turn(int arrived, Point3D at, Vector3D before, int way, double radius, long id)
        {
            if (arrived < 0) return Bends(at, before, Ways[way], radius);
            var key = (id, arrived, way); if (!turns.TryGetValue(key, out var free)) turns[key] = free = Bends(at, before, Ways[way], radius);
            return free;
        }
    }

    private double[] Places(int axis, RouteEnd start, RouteEnd end)
    {
        var apart = Math.Ceiling((2 * bend + 1) / step) * step; var near = new List<double>();
        foreach (var e in new[] { start, end })
        {
            var v = C(e.At, axis); near.AddRange([v, v - apart, v + apart]);
            if (e is { IsCorner: false, Travel: { } t }) { var out_ = Math.Ceiling(Math.Max(e.Straight, bend) / step) * step * (e == start ? 1 : -1); near.Add(v + C(new Point3D(t.X, t.Y, t.Z), axis) * out_); }
        }
        foreach (var o in obstacles)
        {
            near.Add(Out(C(o.Min, axis), -1)); near.Add(Out(C(o.Max, axis), 1));
            foreach (var plane in o.Planes) if (plane.Axis == axis) near.Add(plane.Side == 0 ? plane.At : Out(plane.At, plane.Side));
        }
        var ends = new[] { C(start.At, axis), C(end.At, axis) };
        // The ends exactly, and everything else apart from its neighbours.
        var places = new List<double>(ends.Distinct());
        foreach (var v in near) if ((axis != 2 || v >= lowest) && !places.Any(x => Math.Abs(x - v) < step / 2)) places.Add(v);
        places.Sort(); return [.. places];

        double Out(double face, int side) { var v = face + side * (need + Doubt); return (side > 0 ? Math.Ceiling(v / step - 1e-9) : Math.Floor(v / step + 1e-9)) * step; }
    }

    /// <summary>How much of each leg a bend takes. Null when it is too sharp or there is no room for it.</summary>
    internal static double? Corner(Vector3D a, Vector3D b, double radius, double room)
    {
        var angle = Math.Atan2(a.Cross(b).Length, a.Dot(b)); if (angle < 1e-9) return 0;
        var taken = radius * Math.Tan(angle / 2);
        return angle > 2 * Math.PI / 3 + 1e-9 || taken > room + 1e-9 ? null : taken;
    }

    private bool Bends(Point3D at, Vector3D a, Vector3D b, double radius) =>
        new Path3Geometry(at - a * (4 * radius), [new("Turn", at, null, null)], at + b * (4 * radius)).Round(radius, out _)!.OfType<WireBendAir>().All(arc => Blocks(new Arc(arc)) is null);

    private abstract record Stretch(double Length) { internal abstract Point3D At(double t); internal abstract (Point3D Min, Point3D Max) Box { get; } }
    private sealed record WireStraight(Point3D A, Point3D B) : Stretch((B - A).Length)
    {
        internal override Point3D At(double t) => A + (B - A) * t;
        internal override (Point3D, Point3D) Box => AssemblyContactGeometry.Bounds([A, B]);
    }
    private sealed record Arc(WireBendAir Bend) : Stretch(Bend.LengthMm)
    {
        internal override Point3D At(double t) => AssemblyClearance.At(Bend, t);
        // An arc of up to 120° lies in the box of its ends and the corner that it rounds.
        internal override (Point3D, Point3D) Box => AssemblyContactGeometry.Bounds([Bend.Input.Position, Bend.Output.Position, Bend.Input.Position + Bend.Input.Tangent.ToVector() * (Bend.RadiusMm * Math.Tan(Bend.AngleRadians / 2))]);
    }

    /// <summary>The first obstacle that a straight comes too close to.</summary>
    internal string? Blocked(Point3D a, Point3D b) => Blocks(new WireStraight(a, b));

    private string? Blocks(Stretch path)
    {
        var (min, max) = path.Box;
        foreach (var o in obstacles)
        {
            double Gap(double a0, double a1, double b0, double b1) => Math.Max(0, Math.Max(b0 - a1, a0 - b1));
            double x = Gap(min.X, max.X, o.Min.X, o.Max.X), y = Gap(min.Y, max.Y, o.Min.Y, o.Max.Y), z = Gap(min.Z, max.Z, o.Min.Z, o.Max.Z);
            if (x * x + y * y + z * z >= need * need) continue;
            var open = new Stack<(double From, double To)>(); open.Push((0, 1));
            while (open.Count > 0)
            {
                var (from, to) = open.Pop(); var p = path.At((from + to) / 2); var reach = (to - from) * path.Length / 2;
                if (Leaving(o, p, reach)) continue;
                var d = o.Distance(p); if (d - reach >= need) continue;
                if (reach < Doubt || d < need && !Leaving(o, p, -reach)) return o.Name;
                open.Push((from, (from + to) / 2)); open.Push(((from + to) / 2, to));
            }
        }
        return null;

        // Wholly in front of the port when reach is positive, and in part when it is negative. A bend there is still leaving too.
        bool Leaving(RouteObstacle o, Point3D p, double reach)
        {
            foreach (var (from, along, length) in o.Leaves)
            {
                var d = p - from; var s = d.Dot(along); var aside = (d - along * s).Length;
                if (path is Arc ? aside <= 2 * bend && s >= -1e-6 && s <= length + bend && Starts(from, along, length) : aside < 1e-6 && s + reach <= length + 1e-6 && s - reach >= -1e-6) return true;
            }
            return false;
        }
        bool Starts(Point3D from, Vector3D along, double length)
        {
            var arc = ((Arc)path).Bend;
            return new[] { arc.Input.Position, arc.Output.Position }.Any(q => { var d = q - from; var s = d.Dot(along); return (d - along * s).Length < 1e-6 && s >= -1e-6 && s <= length + 1e-6; });
        }
    }
}
