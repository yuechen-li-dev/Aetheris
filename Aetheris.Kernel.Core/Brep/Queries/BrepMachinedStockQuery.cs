using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;
using M = System.Math;

namespace Aetheris.Kernel.Core.Brep.Queries;

public static partial class BrepRectangularPlateQuery
{
    // Drawing recognition is deliberately separate from TryDefine's plain-cylinder
    // contract. In particular, volume lowering must never subtract a stepped hole as a shaft.
    private sealed record Surface(Face Face, SurfaceGeometry Geometry, int Axis, bool Aligned);
    private sealed record Ring(double Z, double Radius, string Key);
    private sealed record Wall(Surface Surface, double U, double V, Ring Low, Ring High);

    /// <summary>Closed recognition of rectangular or L-section stock and axial drilled features.
    /// Each circular boundary is consumed by its two adjacent faces, by edge identity.</summary>
    public static bool TryDefineDrawing(BrepBody body, out RectangularPlateDefinition? definition, out string reason)
    {
        if (TryDefine(body, out definition, out reason)) return true;
        if (body.Topology.Bodies.Count() != 1 || body.Topology.Shells.Count() != 1 ||
            body.FaceOrientationReport is not { } report || report.Shells.Any(s => !s.IsClosedManifold ||
            s.Qualification != FaceOrientationQualification.DerivedQualified)) return false;

        reason = "The stock or its trims do not match a supported rectangular plate or XZ angle with separated drilled holes.";
        var stock = new List<Surface>();
        var planes = new Dictionary<string, Surface>();
        var walls = new List<Wall>();
        var edges = new HashSet<EdgeId>();
        var used = new HashSet<EdgeId>();
        foreach (var face in body.Topology.Faces)
        {
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var geometry) || geometry is null ||
                !body.Bindings.TryGetFaceBinding(face.Id, out var binding)) return false;
            var aligned = binding.Orientation.IsAlignedWithSurface;
            var axis = Axis(geometry.Plane?.Normal.ToVector() ?? geometry.Cylinder?.Axis.ToVector()
                ?? geometry.Cone?.Axis.ToVector() ?? default);
            if (axis < 0) return false;
            var surface = new Surface(face, geometry, axis, aligned);
            if (geometry.Plane is not null)
            {
                var perimeter = 0;
                foreach (var loop in face.LoopIds)
                {
                    var ids = Edges(body, loop);
                    if (ids.Length == 0) return false;
                    if (ids.All(id => body.GetEdgeCurve(id).Circle3.HasValue))
                    {
                        if (!planes.TryAdd(Key(ids), surface)) return false;
                    }
                    else
                    {
                        ++perimeter;
                        foreach (var id in ids) { edges.Add(id); used.Add(id); }
                    }
                }
                if (perimeter > 1 || perimeter == 0 && face.LoopIds.Count is not (1 or 2)) return false;
                if (perimeter == 1) stock.Add(surface);
            }
            else
            {
                if (aligned || axis == 1 || !ReadWall(body, surface, used, out var wall)) return false;
                walls.Add(wall!);
            }
        }
        if (used.Count != body.Topology.Edges.Count() || stock.Count is not (6 or 8)) return false;
        var levels = Enumerable.Range(0, 3).Select(i => stock.Where(p => p.Axis == i)
            .Select(p => Coordinate(p.Geometry.Plane!.Value.Origin, i)).Order().ToArray()).ToArray();
        var angle = stock.Count == 8;
        if (levels[0].Length != (angle ? 3 : 2) || levels[1].Length != 2 || levels[2].Length != levels[0].Length ||
            levels.Any(l => l.Zip(l.Skip(1)).Any(pair => pair.Second - pair.First <= Epsilon))) return false;
        var x = levels[0]; var y = levels[1]; var z = levels[2];
        // The XZ polygon extrudes between the two Y support planes. Match every
        // straight edge of every stock face, including both ends of the reentrant corner.
        (int X, int Z)[] profile = angle ? [(0,0),(2,0),(2,1),(1,1),(1,2),(0,2)] : [(0,0),(1,0),(1,1),(0,1)];
        Point3D Corner(int i, int j) => new(x[profile[i].X], y[j], z[profile[i].Z]);
        var boundaries = new List<(int Axis, int Sign, Point3D[] Points)>
        {
            (1, -1, profile.Select((_, i) => Corner(i, 0)).ToArray()),
            (1, 1, profile.Select((_, i) => Corner(i, 1)).ToArray())
        };
        for (int i = 0; i < profile.Length; i++)
        {
            int j = (i + 1) % profile.Length;
            int dx = profile[j].X - profile[i].X, dz = profile[j].Z - profile[i].Z;
            boundaries.Add((dx == 0 ? 0 : 2, M.Sign(dx == 0 ? dz : -dx), [Corner(i,0),Corner(j,0),Corner(j,1),Corner(i,1)]));
        }
        if (edges.Count != profile.Length * 3) return false;
        foreach (var face in stock)
        {
            var normal = Normal(face);
            var plane = face.Geometry.Plane!.Value;
            var index = boundaries.FindIndex(b => b.Axis == face.Axis && b.Sign == normal &&
                Near(Coordinate(plane.Origin, b.Axis), Coordinate(b.Points[0], b.Axis)));
            if (index < 0) return false;
            var points = boundaries[index].Points;
            boundaries.RemoveAt(index);
            var ids = face.Face.LoopIds.SelectMany(l => Edges(body, l)).Where(edges.Contains).ToArray();
            var found = new HashSet<int>();
            foreach (var id in ids)
            {
                if (!BoundLineMatchesVertices(body, id, out var a, out var b)) return false;
                int i = Array.FindIndex(points, p => (p - a).Length <= Epsilon);
                int j = Array.FindIndex(points, p => (p - b).Length <= Epsilon);
                if (i < 0 || j < 0) return false;
                if ((i + 1) % points.Length != j) (i, j) = (j, i);
                if ((i + 1) % points.Length != j || !found.Add(i)) return false;
            }
            if (found.Count != points.Length) return false;
        }

        var holes = new List<RectangularPlateHole>();
        reason = "A circular feature has an unsupported wall, shoulder, entry side or end condition.";
        foreach (var group in walls.GroupBy(w => (w.Surface.Axis, U: Q(w.U), V: Q(w.V))))
        {
            var first = group.First();
            var side = first.Surface.Axis == 0;
            if (side && !angle) return false;
            var radius = group.Max(w => M.Max(w.Low.Radius, w.High.Radius));
            var u = first.U; var v = first.V;
            if (u - radius <= (side ? y[0] : angle ? x[1] : x[0]) + Epsilon ||
                u + radius >= (side ? y[1] : x[^1]) - Epsilon ||
                v - radius <= (side ? z[1] : y[0]) + Epsilon ||
                v + radius >= (side ? z[^1] : y[1]) - Epsilon) return false;
            if (holes.Any(h => h.Axis == first.Surface.Axis &&
                M.Sqrt(M.Pow(h.X-u,2) + M.Pow(h.Y-v,2)) <= h.EnvelopeDiameter / 2 + radius + Epsilon)) return false;
            double lo = side ? x[0] : z[0], hi = side ? x[1] : z[1];
            var hole = DefineHole(group.OrderBy(w => w.Low.Z).ToArray(), lo, hi, planes);
            if (hole is null) return false;
            holes.Add(hole);
        }
        if (planes.Count != 0) return false;
        definition = new(new(x[0], y[0], z[0]), x[^1]-x[0], y[1]-y[0], z[^1]-z[0],
            holes.OrderByDescending(h => h.Axis).ThenBy(h => h.Y).ThenBy(h => h.X).ToArray(),
            body.Topology.Faces.Select(f => f.Id).ToArray())
        {
            StockEdges = edges.OrderBy(e => e.Value).ToArray(),
            Angle = angle ? new(x[1] - x[0], z[1] - z[0]) : null
        };
        reason = "All planar stock boundaries and axial hole sections verified.";
        return true;
    }

    private static int Normal(Surface s)
    {
        var v = s.Geometry.Plane!.Value.Normal.ToVector();
        return M.Sign(s.Axis == 0 ? v.X : s.Axis == 1 ? v.Y : v.Z) * (s.Aligned ? 1 : -1);
    }

    private static double Coordinate(Point3D p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
    private static string Key(IEnumerable<EdgeId> ids) => string.Join(",", ids.Select(id => id.Value).Order());
    private static EdgeId[] Edges(BrepBody body, LoopId loop) =>
        body.Topology.GetLoop(loop).CoedgeIds.Select(id => body.Topology.GetCoedge(id).EdgeId).ToArray();

    private static bool ReadWall(BrepBody body, Surface s, HashSet<EdgeId> used, out Wall? wall)
    {
        wall = null;
        if (s.Face.LoopIds.Count != 1) return false;
        var origin = s.Geometry.Cylinder?.Origin ?? s.Geometry.Cone!.Value.Apex;
        var axis = s.Axis;
        double U(Point3D p) => axis == 0 ? p.Y : p.X;
        double V(Point3D p) => axis == 0 ? p.Z : p.Y;
        double Radius(double level) => s.Geometry.Cylinder?.Radius ?? (level - Coordinate(origin, axis))
            * (axis == 0 ? s.Geometry.Cone!.Value.Axis.ToVector().X : s.Geometry.Cone!.Value.Axis.ToVector().Z)
            * M.Tan(s.Geometry.Cone!.Value.SemiAngleRadians);
        bool On(Point3D p) => Near(M.Sqrt(M.Pow(U(p)-U(origin),2) + M.Pow(V(p)-V(origin),2)), Radius(Coordinate(p,axis)));
        var rims = new List<(EdgeId Id, double Level, double Sweep)>();
        var seams = new List<(double Start, double End)>();
        foreach (var group in Edges(body, s.Face.LoopIds[0]).GroupBy(e => e))
        {
            var id = group.Key;
            used.Add(id);
            if (body.GetEdgeCurve(id).Circle3 is { } c)
            {
                var level = Coordinate(c.Center, axis);
                if (group.Count() != 1 || !Near(U(c.Center), U(origin)) || !Near(V(c.Center), V(origin)) ||
                    !Near(c.Radius, Radius(level)) || Axis(c.Normal.ToVector()) != axis ||
                    !body.Bindings.TryGetEdgeBinding(id, out var binding) || binding.TrimInterval is not { } interval) return false;
                var edge = body.Topology.GetEdge(id);
                foreach (var vertex in new[] { edge.StartVertexId, edge.EndVertexId })
                    if (!body.TryGetVertexPoint(vertex, out var point) || !Near(Coordinate(point, axis), level) || !On(point)) return false;
                rims.Add((id, level, M.Abs(interval.End - interval.Start)));
            }
            else
            {
                if (group.Count() != 2 || !BoundLineMatchesVertices(body, id, out var a, out var b) || !On(a) || !On(b) ||
                    !On(a + (b-a) * .5)) return false;
                seams.Add((Coordinate(a, axis), Coordinate(b, axis)));
            }
        }
        if (seams.Count != 1) return false;
        var low = M.Min(seams[0].Start, seams[0].End); var high = M.Max(seams[0].Start, seams[0].End);
        Ring? Rim(double level)
        {
            var arcs = rims.Where(r => Near(r.Level, level)).ToArray();
            if (arcs.Length == 0 && Near(Radius(level), 0)) return new(level, 0, "");
            return Radius(level) > Epsilon && Near(arcs.Sum(r => r.Sweep), 2*M.PI)
                ? new(level, Radius(level), Key(arcs.Select(r => r.Id))) : null;
        }
        if (high - low <= Epsilon || rims.Any(r => !Near(r.Level, low) && !Near(r.Level, high)) ||
            Rim(low) is not { } bottom || Rim(high) is not { } top) return false;
        wall = new(s, U(origin), V(origin), bottom, top);
        return true;
    }

    private static RectangularPlateHole? DefineHole(Wall[] walls, double lo, double hi, Dictionary<string, Surface> planes)
    {
        if (walls.Length is not (1 or 2)) return null;
        var low = walls[0].Low; var high = walls[^1].High;
        var axis = walls[0].Surface.Axis;
        bool Consume(Ring ring, int sign, out Surface? face)
        {
            return planes.Remove(ring.Key, out face) && face.Axis == axis && Normal(face) == sign &&
                Near(Coordinate(face.Geometry.Plane!.Value.Origin, axis), ring.Z);
        }
        if (low.Z < lo - Epsilon || high.Z > hi + Epsilon) return null;
        var atLow = Near(low.Z, lo); var atHigh = Near(high.Z, hi);
        if (!atLow && !atHigh || atLow && !Consume(low,-1,out _) || atHigh && !Consume(high,1,out _)) return null;
        bool through = atLow && atHigh;
        bool fromHigh = !atLow || through && high.Radius >= low.Radius;
        var entry = fromHigh ? high : low;
        var far = fromHigh ? low : high;
        var shaft = through ? (fromHigh ? walls[0] : walls[^1]) : (fromHigh ? walls[^1] : walls[0]);
        if (shaft.Surface.Geometry.Cylinder is not { } cylinder) return null;
        var diameter = 2 * cylinder.Radius;
        var detail = new List<FaceId>();
        string kind; double recess = 0, point = 0;
        double? angle = null;
        var depth = high.Z - low.Z;
        if (walls.Length == 1)
        {
            if (through) kind = "Through";
            else
            {
                if (!Consume(far, fromHigh ? 1 : -1, out var floor) || floor!.Face.LoopIds.Count != 1) return null;
                detail.Add(floor.Face.Id);
                kind = "FlatBlind";
            }
        }
        else
        {
            var lower = walls[0].High; var upper = walls[1].Low;
            if (!Near(lower.Z, upper.Z)) return null;
            var extra = ReferenceEquals(walls[0], shaft) ? walls[1] : walls[0];
            detail.Add(extra.Surface.Face.Id);
            if (extra.Surface.Geometry.Cone is { } cone)
            {
                if (lower.Key != upper.Key || lower.Key.Length == 0) return null;
                angle = M.Round(360 * cone.SemiAngleRadians / M.PI, 10);
                if (through)
                {
                    if (entry.Radius <= cylinder.Radius + Epsilon) return null;
                    kind = "Countersink";
                    recess = extra.High.Z - extra.Low.Z;
                }
                else
                {
                    if (far.Radius != 0) return null;
                    kind = "Drill";
                    point = extra.High.Z - extra.Low.Z;
                    depth -= point;
                }
            }
            else
            {
                if (!through || entry.Radius <= cylinder.Radius + Epsilon ||
                    !Consume(lower, fromHigh ? 1 : -1, out var shoulder) ||
                    !Consume(upper, fromHigh ? 1 : -1, out var inner) ||
                    shoulder!.Face.Id != inner!.Face.Id || shoulder.Face.LoopIds.Count != 2) return null;
                detail.Add(shoulder.Face.Id);
                recess = extra.High.Z - extra.Low.Z;
                kind = "Counterbore";
            }
        }
        return new(shaft.Surface.Face.Id, shaft.U, shaft.V, diameter)
        {
            Axis = axis,
            Section = kind == "Through" ? null : new(kind, fromHigh, depth,
                through ? entry.Radius * 2 : diameter, recess, angle, point, detail)
        };
    }
}
