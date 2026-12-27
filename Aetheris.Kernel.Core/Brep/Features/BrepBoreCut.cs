using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

public enum BoreEnd
{
    /// <summary>Through every wall in the way.</summary>
    ThroughAll,
    /// <summary>To the first opening, such as another bore.</summary>
    ThroughNext,
    Blind,
}

/// <param name="Mouth">On the face that the bore enters, or in the open in front of it.</param>
/// <param name="Axis">Into the material.</param>
/// <param name="Radial">Where the seam of the wall lies.</param>
/// <param name="Depth">Of the full diameter, for a blind bore.</param>
/// <param name="PointAngle">Of a drill point, in radians. Null for a flat floor.</param>
public sealed record BoreTool(Point3D Mouth, Direction3D Axis, Direction3D Radial, double Radius, BoreEnd End, double Depth = 0, double? PointAngle = null)
{
    public BoreRecess? Recess { get; init; }
}

/// <summary>A counterbore of a depth, or a countersink of an included angle in radians.</summary>
public sealed record BoreRecess(double Radius, double Depth, double? Angle = null);

/// <param name="Walls">The shaft, one face for each wall that it goes through.</param>
public sealed record BoreCut(BrepBody Body, IReadOnlyList<FaceId> Walls, FaceId? RecessWall, FaceId? Shoulder, IReadOnlyList<FaceId> Floor);

/// <summary>
/// Cuts one bore into a finished solid by editing the faces it goes through. It may open into another bore, in the side of a round
/// part or on a slanted face. Nothing is guessed: where the bore meets an edge, or a surface at an angle that has no exact or
/// certified curve, it is refused.
/// </summary>
public static class BrepBoreCut
{
    /// <summary>What has to be left between the bore and anything it does not go through.</summary>
    public const double Clearance = 0.01;
    private const double Same = 1e-7;

    private sealed class Refusal(string message, FaceId? face) : Exception(message) { public FaceId? Face { get; } = face; }

    private sealed class SeamInTheWay(BrepBody? moved) : Exception { public BrepBody? Moved { get; } = moved; }

    /// <param name="obstacle">The face that a refusal is about.</param>
    public static KernelResult<BoreCut> Cut(BrepBody body, BoreTool tool, out FaceId? obstacle) => Run(body, tool, s => s.Cut(), out obstacle);

    /// <summary>
    /// The opposite of a bore: a round boss whose flat end is at the mouth and which goes down to the first face that it meets. Its end
    /// is the floor of the result.
    /// </summary>
    public static KernelResult<BoreCut> Raise(BrepBody body, BoreTool tool, out FaceId? obstacle) => Run(body, tool with { End = BoreEnd.ThroughNext, Recess = null, PointAngle = null }, s => s.Raise(), out obstacle);

    private static KernelResult<BoreCut> Run(BrepBody body, BoreTool tool, Func<Session, BoreCut> work, out FaceId? obstacle)
    {
        obstacle = null;
        try
        {
            // The seam of a round face lies where it was drawn from. It moves out of the way of the opening.
            for (var tries = 0; tries < 4; tries++)
                try { return KernelResult<BoreCut>.Success(work(new Session(body, tool))); }
                catch (SeamInTheWay seam) when (seam.Moved is { } moved) { body = moved; }
            throw new Refusal("The seam of a round face cannot be moved out of the way.", null);
        }
        catch (Refusal refusal) { obstacle = refusal.Face; return KernelResult<BoreCut>.Failure([new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, refusal.Message, "Brep.BoreCut")]); }
    }

    /// <summary>Where the bore goes through one surface. Depths are along the axis from the mouth.</summary>
    private sealed record Crossing(SurfaceGeometry Surface, double Least, double Most, bool Far)
    {
        /// <summary>Angles about the axis where the curve has a corner.</summary>
        public double[] Corners { get; init; } = [];
        /// <summary>For a round host: the angle of its common perpendicular with the bore, the offset along that, and the height of the bore on it.</summary>
        public double Turn { get; init; }
        public double Offset { get; init; }
        public List<Split> Splits { get; } = [];
        public List<(double From, double To, FaceId Face)> Arcs { get; } = [];
        public bool Enters { get; set; }
        public FaceId Face => Arcs[0].Face;
    }

    /// <summary>A generator of a round host that the opening goes over. One angle when they only touch.</summary>
    private sealed record Split(EdgeId Edge, double[] Angles);

    private sealed class Session
    {
        private readonly BrepBody body; private readonly BoreTool tool; private readonly Point3D mouth; private readonly Vector3D d, x, y;
        private readonly AnalyticPatchBuilder patch; private bool raising;
        private readonly Dictionary<FaceId, List<(LoopId? Kept, List<(EdgeId Edge, bool Reversed)> Uses)>> edited = [];
        private readonly Dictionary<EdgeId, Point3D[]> samples = [];

        internal Session(BrepBody body, BoreTool tool)
        {
            this.body = body; this.tool = tool; mouth = tool.Mouth; d = tool.Axis.ToVector();
            var side = tool.Radial.ToVector(); side -= d * side.Dot(d); x = side / side.Length; y = d.Cross(x); patch = new(body);
        }

        private double Depth(Point3D p) => (p - mouth).Dot(d);
        private double Off(Point3D p) { var v = p - mouth; return (v - d * v.Dot(d)).Length; }
        private double Angle(Vector3D v) { var a = double.Atan2(v.Dot(y), v.Dot(x)); return a < 0 ? a + double.Tau : a; }
        private Vector3D Out(double angle) => x * double.Cos(angle) + y * double.Sin(angle);
        private SurfaceGeometry Surface(FaceId face) => body.Geometry.GetSurface(body.Bindings.GetFaceBinding(face).SurfaceGeometryId);
        private static string Mm(double value) => FormattableString.Invariant($"{value:0.###} mm");

        internal BoreCut Cut()
        {
            var r = tool.Radius; var recess = tool.Recess; var tip = tool.PointAngle is { } point ? r / double.Tan(point / 2) : 0;
            if (body.Topology.Shells.Count() != 1) throw new Refusal("The solid has more than one shell.", null);
            if (!(r > Clearance) || !double.IsFinite(r + tip) || tool.End == BoreEnd.Blind && !(tool.Depth > Clearance)) throw new Refusal("The bore needs a positive diameter and depth.", null);
            var sunk = 0d;
            if (recess is not null)
            {
                sunk = recess.Angle is { } angle ? (recess.Radius - r) / double.Tan(angle / 2) : recess.Depth;
                if (!(recess.Radius > r + Clearance) || !(sunk > Clearance)) throw new Refusal("The recess has to be wider than the bore and have a depth.", null);
                if (tool.End == BoreEnd.Blind && sunk > tool.Depth - Clearance) throw new Refusal("The recess is as deep as the bore.", null);
            }

            var all = Crossings(r); var entry = all.Count == 0 ? throw new Refusal("The bore does not meet the solid.", null) : all[0];
            // Pairs of an opening in and an opening out.
            List<(Crossing In, Crossing? Out)> walls = [];
            for (var i = 0; i < all.Count; i += 2)
            {
                if (tool.End == BoreEnd.Blind && all[i].Least >= tool.Depth + tip + Clearance) break;
                if (!all[i].Enters) throw new Refusal(i == 0 ? "The bore starts inside the material." : "The bore meets two faces that do not bound one wall.", all[i].Face);
                if (i + 1 == all.Count || all[i + 1].Enters) throw new Refusal("The bore meets a face that it cannot leave the material through.", all[i].Face);
                foreach (var j in new[] { i, i + 1 }) if (j > 0 && all[j].Least < all[j - 1].Most + Clearance)
                    throw new Refusal(all[j].Corners.Length > 0 ? "The two bores are of one size, so this one splits the wall of the other in two. End it in the other with ThroughNext, or make it narrower." : "The bore goes into one face before it is out of the other.", all[j].Face);
                walls.Add((all[i], all[i + 1])); if (tool.End == BoreEnd.ThroughNext) break;
                if (tool.End != BoreEnd.Blind) continue;
                if (all[i + 1].Most <= tool.Depth && i + 2 < all.Count) continue;
                if (i + 2 == all.Count && all[i + 1].Least < tool.Depth + tip + Clearance) throw new Refusal($"The bore comes out on the other side, {Mm(all[i + 1].Least)} from where it starts. Make it less deep than {Mm(all[i + 1].Least - tip - Clearance)}, or use ThroughAll.", all[i + 1].Face);
                if (all[i].Most > tool.Depth - Clearance || all[i + 1].Least < tool.Depth + tip + Clearance)
                    throw new Refusal($"The bore ends in the middle of an opening. Make it less deep than {Mm(all[i + 1].Least - tip)} or deeper than {Mm(all[i + 1].Most)}{(walls.Count == 1 ? ", or use ThroughNext" : "")}.", all[i + 1].Face);
                walls[^1] = (all[i], null); break;
            }
            foreach (var crossing in walls.SelectMany(w => new[] { w.In, w.Out }).OfType<Crossing>())
                if (crossing.Splits is [var seam] && MoveSeam(crossing, seam.Edge) is { } moved) throw new SeamInTheWay(moved);
            var end = walls[^1].Out?.Most ?? tool.Depth + tip;
            Clear(r, walls.SelectMany(w => new[] { w.In, w.Out }).OfType<Crossing>().ToArray(), end);
            if (recess is not null)
            {
                if (entry.Most - entry.Least > Same || double.Abs(entry.Least) > Same) throw new Refusal("A recess needs a flat face that is square to the bore.", entry.Face);
                var wide = Crossings(recess.Radius, sunk);
                if (wide is not [var only] || only.Face != entry.Face) throw new Refusal("The recess meets another face.", wide.Skip(1).FirstOrDefault()?.Face ?? wide.FirstOrDefault()?.Face);
                Clear(recess.Radius, wide, sunk);
            }

            var faces = new List<FaceId>(); FaceId? recessWall = null, shoulder = null; var floor = new List<FaceId>();
            foreach (var (into, away) in walls)
            {
                List<EdgeId> top;
                if (into == entry && recess is not null)
                {
                    var rim = Ring(null, 0, recess.Radius); Open(into, rim, null); top = Ring(null, sunk, r);
                    if (recess.Angle is { } angle)
                        recessWall = Wall(rim, top, SurfaceGeometry.FromCone(new(mouth + d * (recess.Radius / double.Tan(angle / 2)), Direction3D.Create(-d), angle / 2, Direction3D.Create(x))), "Countersink");
                    else
                    {
                        var low = Ring(null, sunk, recess.Radius); recessWall = Wall(rim, low, Tube(recess.Radius), "Counterbore");
                        shoulder = patch.Face([patch.Loop(Back(low)), patch.Loop(Along(top))], SurfaceGeometry.FromPlane(new(mouth + d * sunk, Direction3D.Create(-d), Direction3D.Create(x))), true, "Shoulder");
                    }
                }
                else { top = Ring(into, 0, r); Open(into, top, into); }
                List<EdgeId> bottom;
                if (away is not null) { bottom = Ring(away, 0, r); Open(away, bottom, away); }
                else
                {
                    bottom = Ring(null, tool.Depth, r);
                    if (tip == 0) floor.Add(patch.Face([patch.Loop(Back(bottom))], SurfaceGeometry.FromPlane(new(mouth + d * tool.Depth, Direction3D.Create(-d), Direction3D.Create(x))), true, "Floor"));
                    else
                    {
                        var apex = mouth + d * (tool.Depth + tip); var end_ = patch.Vertex(apex); var lines = bottom.Select(e => patch.Line(patch.Start(e), end_)).ToArray();
                        var cone = SurfaceGeometry.FromCone(new(apex, Direction3D.Create(-d), tool.PointAngle!.Value / 2, Direction3D.Create(x)));
                        for (var i = 0; i < bottom.Count; i++) floor.Add(patch.Face([patch.Loop([(bottom[i], true), (lines[i], false), (lines[(i + 1) % bottom.Count], true)])], cone, false, "DrillPoint"));
                    }
                }
                faces.Add(Wall(top, bottom, Tube(r), "Wall"));
            }
            return new(Finish(), faces, recessWall, shoulder, floor);
        }

        internal BoreCut Raise()
        {
            raising = true; var r = tool.Radius; if (!(r > Clearance)) throw new Refusal("The boss needs a positive diameter.", null);
            if (body.Topology.Shells.Count() != 1) throw new Refusal("The solid has more than one shell.", null);
            var all = Crossings(r); var foot = all.Count == 0 ? throw new Refusal("The boss does not meet the solid.", null) : all[0];
            if (!foot.Enters || foot.Least < Clearance) throw new Refusal("The end of the boss has to stand clear of the solid.", foot.Face);
            if (foot.Splits is [var seam] && MoveSeam(foot, seam.Edge) is { } moved) throw new SeamInTheWay(moved);
            Clear(r, [foot], foot.Most, open: true);
            var rim = Ring(foot, 0, r); Open(foot, rim, foot); var end = Ring(null, 0, r);
            var wall = Wall(rim, end, Tube(r), "Boss", outward: true);
            var cap = patch.Face([patch.Loop(Back(end))], SurfaceGeometry.FromPlane(new(mouth, Direction3D.Create(-d), Direction3D.Create(x))), true, "BossEnd");
            return new(Finish(), [wall], null, null, [cap]);
        }

        private SurfaceGeometry Tube(double radius) => SurfaceGeometry.FromCylinder(new(mouth, tool.Axis, radius, Direction3D.Create(x)));
        private static (EdgeId, bool)[] Along(List<EdgeId> ring) => ring.Select(e => (e, false)).ToArray();
        private static (EdgeId, bool)[] Back(List<EdgeId> ring) => ring.AsEnumerable().Reverse().Select(e => (e, true)).ToArray();
        private FaceId Wall(List<EdgeId> top, List<EdgeId> bottom, SurfaceGeometry surface, string role, bool outward = false)
        {
            var seam = patch.Line(patch.Start(top[0]), patch.Start(bottom[0]));
            return patch.Face([patch.Loop([.. Back(top), (seam, false), .. Along(bottom), (seam, true)])], surface, outward, role);
        }

        // The surfaces that the bore goes through, from its mouth on, with what lies in its way but cannot be gone through refused.
        private List<Crossing> Crossings(double r, double until = double.PositiveInfinity)
        {
            var result = new List<Crossing>(); var blocked = new List<(double Depth, FaceId Face, string Why)>(); var seen = new List<(SurfaceGeometry, bool)>();
            foreach (var face in body.Topology.Faces)
            {
                var surface = Surface(face.Id); var box = Box(face, surface);
                if (box.High < -Same || box.Low > until + Clearance || box.Beside >= r + Clearance) continue;
                if (surface.Plane is { } plane)
                {
                    var n = plane.Normal.ToVector(); var square = n.Dot(d); var away = (plane.Origin - mouth).Dot(n);
                    if (double.Abs(square) < 1e-9)
                    { if (double.Abs(away) < r + Clearance) blocked.Add((box.Low, face.Id, "The bore runs along a flat face and cuts into it.")); continue; }
                    var at = away / square; var lean = double.Abs(square) > 1 - 1e-14 ? 0 : r * double.Sqrt(1 - square * square) / double.Abs(square);
                    Add(new(surface, at - lean, at + lean, false));
                }
                else if (surface.Cylinder is { } host)
                {
                    var a = host.Axis.ToVector(); var square = double.Abs(a.Dot(d)); var size = host.Radius;
                    if (square < 1e-12)
                    {
                        var side = a.Cross(d); var off = (mouth - host.Origin).Dot(side); var least = double.Abs(off); var middle = (host.Origin - mouth).Dot(d);
                        if (least >= size + r + Clearance) continue;
                        var equal = least <= 1e-9 && double.Abs(size - r) <= 1e-9;
                        if (!equal && least + r > size - Clearance)
                        { blocked.Add((box.Low, face.Id, least + size < r ? "The bore is wider than the round face it meets. Swap which of the two is cut into the other." : "The bore only partly meets a round face, so that they leave a thin edge. Bring the axes nearer together, or make the bore narrower.")); continue; }
                        double High(double v) => double.Sqrt(double.Max(0, size * size - v * v));
                        double from = High(least + r), to = least > r ? High(least - r) : size;
                        var turn = Angle(side);
                        foreach (var far in new[] { false, true })
                            Add(new(surface, far ? middle + from : middle - to, far ? middle + to : middle - from, far)
                            { Turn = turn, Offset = off, Corners = equal ? [turn, (turn + double.Pi) % double.Tau] : [] });
                    }
                    else if (square > 1 - 1e-12)
                    {
                        var apart = Off(host.Origin);
                        if (apart < size + r + Clearance && apart + r > size - Clearance) blocked.Add((box.Low, face.Id, "The bore cuts into a round face that runs the same way."));
                    }
                    else blocked.Add((box.Low, face.Id, "The bore meets a round face that is not square to it."));
                }
                else blocked.Add((box.Low, face.Id, $"The bore may meet a face of a kind that it cannot go through ({surface.Kind})."));

                void Add(Crossing crossing)
                {
                    if (crossing.Most < -Same || crossing.Least > until + Clearance || seen.Any(s => s.Item2 == crossing.Far && SameSurface(s.Item1, surface))) return;
                    seen.Add((surface, crossing.Far)); result.Add(crossing);
                }
            }
            foreach (var crossing in result.ToArray())
            {
                foreach (var edge in Generators(crossing, r)) crossing.Splits.Add(edge);
                var cuts = Cuts(crossing); var hosts = body.Topology.Faces.Where(f => SameSurface(Surface(f.Id), crossing.Surface)).ToArray(); var missing = 0;
                for (var i = 0; i < cuts.Length; i++)
                {
                    double from = cuts[i], to = i + 1 == cuts.Length ? cuts[0] + double.Tau : cuts[i + 1]; var p = At(crossing, from + (to - from) * 0.41421356, r); // not above a corner of the face
                    if (hosts.FirstOrDefault(f => Contains(f, crossing.Surface, p)) is { } on) crossing.Arcs.Add((from, to, on.Id)); else missing++;
                }
                if (missing == cuts.Length) { result.Remove(crossing); continue; }
                if (missing > 0) blocked.Add((crossing.Least, crossing.Face, "The bore goes over the edge of a face."));
                var outward = Outward(crossing.Face, At(crossing, crossing.Arcs[0].From + (crossing.Arcs[0].To - crossing.Arcs[0].From) * 0.41421356, r)); crossing.Enters = outward.Dot(d) < 0;
            }
            result.Sort((a, b) => a.Least.CompareTo(b.Least));
            var last = tool.End == BoreEnd.Blind ? tool.Depth + (tool.PointAngle is { } angle ? tool.Radius / double.Tan(angle / 2) : 0) : tool.End == BoreEnd.ThroughNext && result.Count > 1 ? result[1].Most : until;
            // The bore of a pipe is behind the wall that a boss lands on, however wide the boss is.
            if (raising && result is [{ Surface.Cylinder: { } wall }, ..]) blocked.RemoveAll(b => Surface(b.Face).Cylinder is { } inner && inner.Radius < wall.Radius - Clearance
                && double.Abs(inner.Axis.ToVector().Dot(wall.Axis.ToVector())) > 1 - 1e-12 && (inner.Origin - wall.Origin).Cross(wall.Axis.ToVector()).Length < Same);
            foreach (var (depth, face, why) in blocked.OrderBy(b => b.Depth)) if (depth < double.Min(last, until) + Clearance) throw new Refusal(why, face);
            return result;
        }

        private static double[] Cuts(Crossing? crossing) => crossing is null ? [0, double.Pi]
            : new[] { 0, double.Pi }.Concat(crossing.Corners).Concat(crossing.Splits.SelectMany(s => s.Angles)).Select(a => a >= double.Tau - 1e-9 ? 0 : a).Order()
                .Aggregate(new List<double>(), (l, a) => { if (l.Count == 0 || a - l[^1] > 1e-9) l.Add(a); return l; }).ToArray();

        private Point3D At(Crossing crossing, double angle, double r)
        {
            var side = mouth + Out(angle) * r;
            if (crossing.Surface.Plane is { } plane) { var n = plane.Normal.ToVector(); return side + d * ((plane.Origin - side).Dot(n) / d.Dot(n)); }
            var host = crossing.Surface.Cylinder!.Value; var v = crossing.Offset + r * double.Cos(angle - crossing.Turn); var half = double.Sqrt(double.Max(0, host.Radius * host.Radius - v * v));
            return side + d * ((host.Origin - mouth).Dot(d) + (crossing.Far ? half : -half));
        }

        // Straight lines between two parts of one round face, such as its seam, that the opening goes over.
        private IEnumerable<Split> Generators(Crossing crossing, double r)
        {
            if (crossing.Surface.Cylinder is not { } host) yield break;
            var side = Out(crossing.Turn); var a = host.Axis.ToVector();
            foreach (var edge in body.Topology.Edges)
            {
                if (body.GetEdgeCurve(edge.Id).Line3 is null || !Joined(edge.Id, crossing.Surface)) continue;
                var p = Sample(edge.Id)[0]; var beside = (p - mouth).Dot(side);
                if (double.Abs(beside) > r + Same || Depth(p) > (host.Origin - mouth).Dot(d) != crossing.Far) continue;
                if (double.Abs(beside) >= r - Same)
                { if (crossing.Corners.Length > 0) yield return new(edge.Id, [Norm(crossing.Turn + (beside > 0 ? 0 : double.Pi))]); continue; }
                var t = double.Acos(beside / r); yield return new(edge.Id, [Norm(crossing.Turn + t), Norm(crossing.Turn - t)]);
            }
            static double Norm(double angle) => (angle % double.Tau + double.Tau) % double.Tau;
        }

        private bool Joined(EdgeId edge, SurfaceGeometry surface) => body.Topology.Coedges.Where(c => c.EdgeId == edge).All(c => body.Topology.Faces.Any(f => f.LoopIds.Contains(c.LoopId) && SameSurface(Surface(f.Id), surface)));

        // Puts the seam of a face that goes all the way round where no opening is, this one included.
        private BrepBody? MoveSeam(Crossing crossing, EdgeId seam)
        {
            var uses = body.Topology.Coedges.Where(c => c.EdgeId == seam).ToArray(); if (uses is not [var one, var two] || one.LoopId != two.LoopId) return null;
            var face = body.Topology.Faces.First(f => f.LoopIds.Contains(one.LoopId)); var host = crossing.Surface.Cylinder!.Value; var a = host.Axis.ToVector();
            var loop = body.Topology.GetLoop(one.LoopId).CoedgeIds.Select(body.Topology.GetCoedge).Select(c => (Edge: c.EdgeId, Reversed: c.IsReversed)).ToList();
            var at = loop.FindIndex(u => u.Edge == seam); loop = [.. loop.Skip(at), .. loop.Take(at)]; var back = loop.FindIndex(1, u => u.Edge == seam);
            var rims = new[] { loop[1..back], loop[(back + 1)..] }; if (rims.Any(rim => rim.Count == 0)) return null;
            double Round(Point3D p) { var v = p - host.Origin; return double.Atan2(v.Dot(host.YAxis.ToVector()), v.Dot(host.XAxis.ToVector())); }
            static double Apart(double p, double q) { var by = double.Abs(p - q) % double.Tau; return double.Min(by, double.Tau - by); }
            // What the openings take of the way round.
            var taken = face.LoopIds.Where(l => l != one.LoopId).SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).SelectMany(c => Sample(body.Topology.GetCoedge(c).EdgeId)).Select(Round).ToList();
            for (var i = 0; i < 64; i++) taken.Add(Round(At(crossing, i * double.Tau / 64, tool.Radius)));
            var was = Round(Sample(seam)[0]);
            // At a corner that is there already, if one is free, and else anywhere.
            var (best, room) = (0d, 0d);
            foreach (var angle in rims[0].Concat(rims[1]).Select(u => Round(Sample(u.Edge)[0])).Concat(Enumerable.Range(1, 71).Select(i => was + i * double.Tau / 72)))
            { var free = taken.Min(t => Apart(t, angle)); if (Apart(angle, was) > 0.05 && free > room + (room > 0.2 ? 0.1 : 1e-9)) (best, room) = (angle, free); }
            if (room < 0.02) return null;

            var edits = new Dictionary<EdgeId, (EdgeId Edge, bool Reversed)[]>(); var starts = new List<VertexId>(); var turned = new List<List<(EdgeId Edge, bool Reversed)>>();
            foreach (var rim in rims)
            {
                var cut = false;
                for (var i = 0; i < rim.Count && !cut; i++)
                {
                    var edge = body.Topology.GetEdge(rim[i].Edge); var from = rim[i].Reversed ? edge.EndVertexId : edge.StartVertexId;
                    if (Apart(Round(patch.Point(from)), best) < 1e-9) { turned.Add([.. rim.Skip(i), .. rim.Take(i)]); starts.Add(from); cut = true; }
                }
                for (var i = 0; i < rim.Count && !cut; i++)
                {
                    var edge = body.Topology.GetEdge(rim[i].Edge); var binding = body.Bindings.GetEdgeBinding(edge.Id); var curve = body.Geometry.GetCurve(binding.CurveGeometryId);
                    if (curve.Circle3 is not { } circle || binding.TrimInterval is not { } trim) continue;
                    var target = host.Origin + host.XAxis.ToVector() * (host.Radius * double.Cos(best)) + host.YAxis.ToVector() * (host.Radius * double.Sin(best)); target += a * (circle.Center - target).Dot(a);
                    var v = target - circle.Center; var t = double.Atan2(v.Dot(circle.YAxis.ToVector()), v.Dot(circle.XAxis.ToVector())); t += double.Tau * double.Ceiling((trim.Start - t) / double.Tau); if (t <= trim.Start + 1e-9 || t >= trim.End - 1e-9) continue;
                    var spot = patch.Vertex(circle.Evaluate(t));
                    if (edge.StartVertexId == edge.EndVertexId)
                    {
                        // A whole circle only begins somewhere else.
                        var whole = patch.Edge(spot, spot, curve, new(t, t + trim.End - trim.Start), binding.OrientedEdgeSense); edits[edge.Id] = [(whole, false)]; turned.Add([(whole, rim[i].Reversed)]);
                    }
                    else
                    {
                        var low = binding.OrientedEdgeSense ? new ParameterInterval(trim.Start, t) : new(t, trim.End); var high = binding.OrientedEdgeSense ? new ParameterInterval(t, trim.End) : new(trim.Start, t);
                        var first = patch.Edge(edge.StartVertexId, spot, curve, low, binding.OrientedEdgeSense); var second = patch.Edge(spot, edge.EndVertexId, curve, high, binding.OrientedEdgeSense); edits[edge.Id] = [(first, false), (second, false)];
                        turned.Add(rim[i].Reversed ? [(first, true), .. rim.Skip(i + 1), .. rim.Take(i), (second, true)] : [(second, false), .. rim.Skip(i + 1), .. rim.Take(i), (first, false)]);
                    }
                    starts.Add(spot); cut = true;
                }
                if (!cut) return null;
            }
            // The seam ran from the end of the second rim to the start of the first.
            var line = patch.Line(starts[1], starts[0]);
            foreach (var other in body.Topology.Faces)
            {
                if (!Edges(other).Any(edits.ContainsKey) && other.Id != face.Id) continue;
                var loops = Loops(other.Id);
                for (var l = 0; l < loops.Count; l++)
                    if (other.Id == face.Id && loops[l].Kept == one.LoopId) loops[l] = (null, [(line, false), .. turned[0], (line, true), .. turned[1]]);
                    else if (loops[l].Uses.Any(u => edits.ContainsKey(u.Edge)))
                        loops[l] = (null, loops[l].Uses.SelectMany(u => !edits.TryGetValue(u.Edge, out var parts) ? [u] : u.Reversed ? parts.Reverse().Select(p => (p.Edge, !p.Reversed)) : parts.AsEnumerable()).ToList());
            }
            return Finish();
        }

        // No edge comes into the bore, but for the generators that its openings go over.
        private void Clear(double r, IReadOnlyList<Crossing> crossings, double end, bool open = false)
        {
            var start = open ? 0 : crossings[0].Least;
            foreach (var edge in body.Topology.Edges)
            {
                if (crossings.Any(c => c.Splits.Any(s => s.Edge == edge.Id)))
                {
                    var split = crossings.SelectMany(c => c.Splits.Select(s => (c, s))).Where(i => i.s.Edge == edge.Id).ToArray(); if (split.Length > 1) throw new Refusal("The bore opens twice over one line of a round face.", null);
                    var ends = Sample(edge.Id); var way = ends[^1] - ends[0]; var length = way.Length; way /= length;
                    if (split[0].s.Angles.Any(a => (At(split[0].c, a, r) - ends[0]).Dot(way) is var s && (s < Clearance || s > length - Clearance))) throw new Refusal("The bore goes over the edge of a round face.", split[0].c.Face);
                    continue;
                }
                // What lies behind the wall that a boss lands on is not in its way.
                if (raising && crossings[0].Surface.Cylinder is { } wall && Sample(edge.Id).All(p => (p - wall.Origin).Cross(wall.Axis.ToVector()).Length < wall.Radius - Clearance)) continue;
                var least = Nearest(edge.Id, start - Clearance, end + Clearance);
                if (least < r + Clearance) throw new Refusal($"The bore is {(least < r ? "cut by" : "nearer than " + Mm(Clearance) + " to")} the edge of a face.",
                    body.Topology.Coedges.Where(c => c.EdgeId == edge.Id).Select(c => body.Topology.Faces.First(f => f.LoopIds.Contains(c.LoopId)).Id).OrderBy(f => crossings.Any(c => c.Arcs.Any(a => a.Face == f))).First());
            }
        }

        private double Nearest(EdgeId edge, double from, double to)
        {
            if (body.GetEdgeCurve(edge).Line3 is not null)
            {
                var ends = Sample(edge); Point3D p = ends[0], q = ends[^1]; double s = Depth(p), t = Depth(q);
                if (double.Max(s, t) < from || double.Min(s, t) > to) return double.PositiveInfinity;
                double lo = 0, hi = 1; if (double.Abs(t - s) > 1e-12) { var u = (from - s) / (t - s); var v = (to - s) / (t - s); lo = double.Clamp(double.Min(u, v), 0, 1); hi = double.Clamp(double.Max(u, v), 0, 1); }
                Vector3D Flat(Vector3D v) => v - d * v.Dot(d); var o = Flat(p - mouth); var w = Flat(q - p); var ww = w.Dot(w);
                return (o + w * double.Clamp(ww < 1e-24 ? 0 : -o.Dot(w) / ww, lo, hi)).Length;
            }
            var points = Sample(edge); var best = double.PositiveInfinity;
            // Between two samples a curve strays from the chord by no more than a small part of it.
            for (var i = 1; i < points.Length; i++)
            {
                Point3D p = points[i - 1], q = points[i]; if (double.Max(Depth(p), Depth(q)) < from || double.Min(Depth(p), Depth(q)) > to) continue;
                Vector3D Flat(Vector3D v) => v - d * v.Dot(d); var o = Flat(p - mouth); var w = Flat(q - p); var ww = w.Dot(w);
                best = double.Min(best, (o + w * double.Clamp(ww < 1e-24 ? 0 : -o.Dot(w) / ww, 0, 1)).Length - (q - p).Length * 0.004);
            }
            return best;
        }

        private Point3D[] Sample(EdgeId id)
        {
            if (samples.TryGetValue(id, out var points)) return points;
            var binding = body.Bindings.GetEdgeBinding(id); var curve = body.Geometry.GetCurve(binding.CurveGeometryId); var trim = binding.TrimInterval ?? throw new Refusal("An edge of the solid has no ends.", null);
            var count = curve.Line3 is not null ? 1 : 256;
            points = Enumerable.Range(0, count + 1).Select(i => BrepPcurveValidator.Evaluate(curve, trim.Start + (trim.End - trim.Start) * i / count) ?? throw new Refusal("The solid has an edge of an unknown kind.", null)).ToArray();
            if (!binding.OrientedEdgeSense) Array.Reverse(points);
            return samples[id] = points;
        }

        private IEnumerable<EdgeId> Edges(Face face) => face.LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).Select(c => body.Topology.GetCoedge(c).EdgeId);

        // How deep a face lies, and how near it can come to the axis. Generous where the surface bulges out of its edges.
        private (double Low, double High, double Beside) Box(Face face, SurfaceGeometry surface)
        {
            var points = Edges(face).SelectMany(Sample).ToList(); double pad;
            if (surface.Cone is { } cone) { points.Add(cone.Apex); pad = 0; }
            else if (surface.Torus is { } torus) { points.AddRange([torus.Center]); pad = torus.MinorRadius * 2; }
            else if (surface.Sphere is { } ball) { points = [ball.Center]; pad = ball.Radius; }
            else if (surface.BSplineSurfaceWithKnots is { } spline) { points.AddRange(spline.ControlPoints.SelectMany(r => r)); pad = 0; }
            else pad = surface.Cylinder is { } c ? c.Radius * 1e-4 : 0;
            if (points.Count == 0) return (double.NegativeInfinity, double.PositiveInfinity, 0);
            (double Low, double High) Along(Vector3D v) { double low = double.PositiveInfinity, high = double.NegativeInfinity; foreach (var p in points) { var s = (p - mouth).Dot(v); low = double.Min(low, s); high = double.Max(high, s); } return (low - pad, high + pad); }
            var (from, to) = Along(d); var beside = 0d;
            foreach (var turn in new[] { 0, double.Pi / 6, double.Pi / 4, double.Pi / 3, double.Pi / 2, 2 * double.Pi / 3, 3 * double.Pi / 4, 5 * double.Pi / 6 })
            { var (low, high) = Along(Out(turn)); beside = double.Max(beside, double.Max(low, -high)); }
            return (from, to, beside);
        }

        private static bool SameSurface(SurfaceGeometry a, SurfaceGeometry b)
        {
            if (a.Plane is { } p && b.Plane is { } q) return double.Abs(p.Normal.ToVector().Dot(q.Normal.ToVector())) > 1 - 1e-12 && double.Abs((p.Origin - q.Origin).Dot(q.Normal.ToVector())) < Same;
            return a.Cylinder is { } c && b.Cylinder is { } e && double.Abs(c.Radius - e.Radius) < Same && double.Abs(c.Axis.ToVector().Dot(e.Axis.ToVector())) > 1 - 1e-12 && (c.Origin - e.Origin).Cross(e.Axis.ToVector()).Length < Same;
        }

        // Counts the edges above the point, on the plane or on the unrolled cylinder.
        private bool Contains(Face face, SurfaceGeometry surface, Point3D p)
        {
            var round = surface.Cylinder; Point3D origin; Vector3D u, v;
            if (round is { } c) { origin = c.Origin; u = c.XAxis.ToVector(); v = c.Axis.ToVector(); }
            else { var plane = surface.Plane!.Value; origin = plane.Origin; var a = plane.UAxis.ToVector(); var b = plane.VAxis.ToVector(); u = a * 0.8253356149096783 + b * 0.5646424733950354; v = b * 0.8253356149096783 - a * 0.5646424733950354; }
            var w = v.Cross(u); double U(Point3D q) => round is null ? (q - origin).Dot(u) : double.Atan2((q - origin).Dot(w), (q - origin).Dot(u)); double V(Point3D q) => (q - origin).Dot(v);
            double Wrap(double a) => round is null ? a : a - double.Tau * double.Round(a / double.Tau);
            var (pu, pv) = (U(p), V(p)); var inside = false;
            foreach (var edge in Edges(face))
            {
                var points = Sample(edge); var a = Wrap(U(points[0]) - pu); var va = V(points[0]);
                for (var i = 1; i < points.Length; i++)
                {
                    var next = Wrap(U(points[i]) - pu); var b = round is null || double.Abs(next - a) <= double.Pi ? next : a + Wrap(next - a); var vb = V(points[i]);
                    if (a < 0 != b < 0 && va + (vb - va) * a / (a - b) > pv) inside = !inside;
                    a = next; va = vb;
                }
            }
            return inside;
        }

        private Vector3D Outward(FaceId face, Point3D p)
        {
            var surface = Surface(face); var n = surface.Plane?.Normal.ToVector() ?? default;
            if (surface.Cylinder is { } c) { var out_ = p - c.Origin; out_ -= c.Axis.ToVector() * out_.Dot(c.Axis.ToVector()); n = out_ / out_.Length; }
            return body.Bindings.GetFaceBinding(face).Orientation.IsAlignedWithSurface ? n : -n;
        }

        // The edge of an opening in pieces, by rising angle about the axis from the seam on.
        private List<EdgeId> Ring(Crossing? crossing, double depth, double r)
        {
            var cuts = Cuts(crossing); var result = new List<EdgeId>(); CurveGeometry? whole = null;
            for (var i = 0; i < cuts.Length; i++)
            {
                double from = cuts[i], to = i + 1 == cuts.Length ? double.Tau : cuts[i + 1];
                if (crossing?.Surface.Plane is null && crossing is not null) result.Add(Round(crossing, from, to));
                else if (crossing?.Surface.Plane is { } plane && crossing.Most - crossing.Least > 1e-9)
                {
                    // Seen along the axis the ellipse is the circle of the bore, so its angle is that of the bore but for a shift.
                    var n = plane.Normal.ToVector(); if (n.Dot(d) < 0) n = -n; var center = mouth + d * ((plane.Origin - mouth).Dot(n) / d.Dot(n)); var minor = d.Cross(n); minor /= minor.Length; var major = minor.Cross(n);
                    var turn = Angle(major);
                    result.Add(Piece(CurveGeometry.FromEllipse(new(center, Direction3D.Create(n), r / n.Dot(d), r, Direction3D.Create(major))), from - turn, to - turn)); 
                }
                else
                {
                    var center = mouth + d * (crossing is null ? depth : (crossing.Least + crossing.Most) / 2);
                    result.Add(Piece(CurveGeometry.FromCircle(new(center, tool.Axis, r, Direction3D.Create(x))), from, to));
                }
            }
            return result;

            EdgeId Piece(CurveGeometry curve, double start, double end) =>
                patch.Edge(patch.Vertex(BrepPcurveValidator.Evaluate(curve, start)!.Value), patch.Vertex(BrepPcurveValidator.Evaluate(curve, end)!.Value), curve, new(start, end));

            EdgeId Round(Crossing on, double from, double to)
            {
                var host = on.Surface.Cylinder!.Value; var sign = on.Far ? 1 : -1;
                if (on.Corners.Length > 0)
                {
                    // Bores of one size meet in two halves of an ellipse.
                    var middle = (from + to) / 2 - on.Turn; var up = double.Sin(middle) > 0 ? 1 : -1; var side = Out(on.Turn); var high = d.Cross(side); var center = mouth + d * (host.Origin - mouth).Dot(d);
                    var major = Direction3D.Create(high * up + d * sign); var minor = -side * up;
                    // side * cos + (high + ...) * sin, as major * cos(t - 90°) + minor' * sin(t - 90°)
                    var start = from - on.Turn - up * double.Pi / 2; var ellipse = new Ellipse3Curve(center, Direction3D.Create(major.ToVector().Cross(-side * up)), r * double.Sqrt(2), r, major);
                    var a = At(on, from, r); var b = At(on, to, r); var p0 = ellipse.Evaluate(start); if ((p0 - a).Length > 1e-7 || (ellipse.Evaluate(start + to - from) - b).Length > 1e-7) throw new Refusal("The curve between two bores of one size does not close.", null);
                    return patch.Edge(patch.Vertex(a), patch.Vertex(b), CurveGeometry.FromEllipse(ellipse), new(start, start + to - from));
                }
                if (whole is null)
                {
                    var made = CylinderCylinderIntersectionCurve.CreateOffset(host, new(mouth, tool.Axis, r, Direction3D.Create(x)), on.Far ? CylinderIntersectionBranch.PositiveCutterAxis : CylinderIntersectionBranch.NegativeCutterAxis, new(-on.Turn, double.Tau - on.Turn));
                    if (!made.IsSuccess) throw new Refusal(string.Join(" ", made.Diagnostics.Select(m => m.Message)), on.Face);
                    var fitted = CylinderIntersectionCurveRealizer.Realize(made.Value); if (!fitted.IsSuccess) throw new Refusal(string.Join(" ", fitted.Diagnostics.Select(m => m.Message)), on.Face);
                    whole = CurveGeometry.FromCertifiedIntersection(fitted.Value);
                }
                // An end that rounding puts just beside a knot would leave a piece of no length between them.
                double Knot(double t) => whole.BSpline3!.Value.KnotValues.FirstOrDefault(k => double.Abs(k - t) < 1e-9, t);
                return Piece(whole, Knot(from - on.Turn), Knot(to - on.Turn));
            }
        }

        // Takes the opening out of the faces it lies on.
        private void Open(Crossing crossing, List<EdgeId> ring, Crossing? shaped)
        {
            var cuts = Cuts(shaped); var into = crossing.Enters;
            if (crossing.Splits.Count == 0 || shaped is null) { Loops(crossing.Face).Add((null, [.. into ? Along(ring) : Back(ring)])); return; }
            if (crossing.Splits is not [var split]) throw new Refusal("The opening of the bore reaches across a whole face from side to side.", crossing.Face);
            var ends = Sample(split.Edge); var from = body.Topology.GetEdge(split.Edge); var way = ends[^1] - ends[0];
            var spots = split.Angles.Select(a => (Index: Array.FindIndex(cuts, c => double.Abs(c - a) < 1e-8 || double.Abs(c - a) > double.Tau - 1e-8), S: (At(crossing, a, tool.Radius) - ends[0]).Dot(way))).OrderBy(s => s.S).ToArray();
            var first = patch.Line(from.StartVertexId, patch.Start(ring[spots[0].Index])); var second = patch.Line(patch.Start(ring[spots[^1].Index]), from.EndVertexId);
            var center = At(crossing, 0, 0); var touch = spots.Length == 1;
            foreach (var face in body.Topology.Coedges.Where(c => c.EdgeId == split.Edge).Select(c => body.Topology.Faces.First(f => f.LoopIds.Contains(c.LoopId)).Id).Distinct().ToArray())
            {
                var loops = Loops(face);
                for (var l = 0; l < loops.Count; l++)
                {
                    if (loops[l].Uses.All(u => u.Edge != split.Edge)) continue;
                    var uses = new List<(EdgeId, bool)>();
                    foreach (var use in loops[l].Uses)
                    {
                        if (use.Edge != split.Edge) { uses.Add(use); continue; }
                        int a = spots[use.Reversed ? ^1 : 0].Index, b = spots[use.Reversed ? 0 : ^1].Index;
                        uses.Add(use.Reversed ? (second, true) : (first, false));
                        // At a point where they only touch, the whole opening belongs to the side that it lies on.
                        var left = Outward(face, patch.Point(patch.Start(ring[a]))).Cross(use.Reversed ? -way : way);
                        if (!touch || (center - patch.Point(patch.Start(ring[a]))).Dot(left) > 0)
                        {
                            var i = a; var ahead = into;
                            bool Mine(int k) => crossing.Arcs.Any(arc => arc.Face == face && double.Abs(arc.From - cuts[k]) < 1e-8);
                            // Of the two ways round from one end to the other, the one that lies on this face.
                            if (!touch && !Mine(ahead ? a : (a + ring.Count - 1) % ring.Count)) ahead = !ahead;
                            do { if (ahead) { uses.Add((ring[i], false)); i = (i + 1) % ring.Count; } else { i = (i + ring.Count - 1) % ring.Count; uses.Add((ring[i], true)); } } while (i != b);
                        }
                        uses.Add(use.Reversed ? (first, true) : (second, false));
                    }
                    loops[l] = (null, uses);
                }
            }
        }

        private List<(LoopId? Kept, List<(EdgeId Edge, bool Reversed)> Uses)> Loops(FaceId id) => edited.TryGetValue(id, out var loops) ? loops : edited[id] = body.Topology.GetFace(id).LoopIds
            .Select(l => ((LoopId?)l, body.Topology.GetLoop(l).CoedgeIds.Select(body.Topology.GetCoedge).Select(c => (c.EdgeId, c.IsReversed)).ToList())).ToList();

        private BrepBody Finish()
        {
            foreach (var (id, loops) in edited) patch.ReplaceFace(body.Topology.GetFace(id) with { LoopIds = loops.Select(l => l.Kept ?? patch.Loop(l.Uses.ToArray())).ToArray() });
            var result = patch.Build(discardReplacedBoundaries: true);
            // Emitters do not all wind their loops alike, so the direction of the two uses is only checked on what is new.
            if (result.Topology.Coedges.GroupBy(c => c.EdgeId).Any(g => g.Count() != 2 || !body.Topology.Edges.Any(e => e.Id == g.Key) && g.All(c => edited.Values.All(loops => loops.All(l => l.Kept is not null || !l.Uses.Contains((c.EdgeId, c.IsReversed))))) && g.First().IsReversed == g.Last().IsReversed))
                throw new Refusal("The bore leaves an open shell.", null);
            result.PcurveRecoveryReport = BrepPcurveRecovery.Populate(result.Topology, result.Geometry, result.Bindings);
            if (!result.PcurveRecoveryReport.IsSuccess) throw new Refusal("The bore's edges do not lie on its faces: " + string.Join("; ", result.PcurveRecoveryReport.Diagnostics.Select(i => i.Message)), null);
            var bound = BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true); if (!bound.IsSuccess) throw new Refusal(string.Join("; ", bound.Diagnostics.Select(i => i.Message)), null);
            var preflight = BrepExportPreflight.Validate(result);
            if (!preflight.IsValid) throw new Refusal(string.Join("; ", preflight.Diagnostics.Where(i => i.Severity == BrepExportPreflightSeverity.Error).Select(i => i.Code + ": " + i.Message)), null);
            return result;
        }
    }
}
