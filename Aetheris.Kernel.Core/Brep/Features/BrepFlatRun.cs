using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    /// <summary>
    /// Rounds one run of edges along a flat face: the edges that follow one another round that face while the faces on
    /// their other side run tangentially into each other. The run may close on itself or end on other flat faces, at any
    /// angle, and may turn either way, so a wall's inside and outside corners are one run once its upright corners are
    /// round. Every face beside the flat one (a plane, a cylinder, a cone, at any lean) has one normal along each of its
    /// rulings, so the ball's centre on a ruling solves one linear equation. Straight lengths are cylinders, corners of
    /// the ball's own radius are spheres, square corners are tori; any other corner is a spline through exact sections.
    /// Every face keeps its id. Returns the edges of <paramref name="chosen"/> it used.
    /// </summary>
    /// <param name="partner">Faces whose clearance is settled elsewhere: the other side of a wall that gets a concentric round too.</param>
    internal static (BrepBody Body, IReadOnlySet<EdgeId> Used) RoundFlatRun(BrepBody body, IReadOnlySet<EdgeId> chosen, double radius, Func<FaceId, bool>? partner = null)
    {
        if (chosen.Count == 0 || !(radius > 1e-6) || !double.IsFinite(radius)) throw new ArgumentException("A round needs edges and a positive radius.");
        var graph = new EdgeGraph(body);
        var runs = new List<Run>(); string? why = null;
        foreach (var (face, seed) in chosen.OrderBy(edge => edge.Value).SelectMany(edge => graph.Uses(edge).Select(use => (use.Face, edge))).Where(item => Surface(body, item.Face).Plane is not null))
            if (!runs.Any(run => run.Flat == face && run.Steps.Any(step => step.Edge == seed)) && Follow(graph, chosen, face, seed, ref why) is { } found) runs.Add(found);
        if (runs.Count == 0) throw new ArgumentException(why ?? "None of these edges lies on a flat face.");
        // The longest first; one that cannot go yet (a corner still sharp across a thin wall) does not hold up the others.
        why = null;
        foreach (var run in runs.OrderByDescending(run => run.Steps.Count))
            try { return (RoundRun(graph, run, radius, partner), run.Steps.Select(step => step.Edge).Where(chosen.Contains).ToHashSet()); }
            catch (ArgumentException error) { why ??= error.Message; }
        throw new ArgumentException(why);
    }

    /// <summary>Turns a flat face onto another plane. Its neighbours are flat and keep their planes: each corner slides
    /// along the edge that leads away from the face.</summary>
    internal static BrepBody TiltFlatFace(BrepBody body, FaceId face, PlaneSurface onto)
    {
        var graph = new EdgeGraph(body);
        var target = body.Topology.GetFace(face);
        var outward = Outward(body, face);
        if (onto.Normal.ToVector().Dot(outward) < 0.5) throw new ArgumentException("The new plane has to face the same way as the end it replaces.");
        var patch = new AnalyticPatchBuilder(body);
        var rewrite = new LoopRewrite(graph, patch);
        var boundary = target.LoopIds.SelectMany(graph.Walk).ToArray();
        if (boundary.Any(use => Surface(body, graph.Across(use.Edge, face)).Plane is null))
            throw new ArgumentException("Only an end between flat walls can be tilted; round its corners afterwards.");
        foreach (var use in boundary)
        {
            if (graph.At(use.From).Where(edge => graph.Uses(edge).All(other => other.Face != face)).ToArray() is not [var rail])
                throw new ArgumentException("A corner of the tilted end has more than three faces.");
            var (p, q) = (Point(body, use.From), Point(body, graph.Other(rail, use.From)));
            var n = onto.Normal.ToVector();
            var t = (onto.Origin - p).Dot(n) / (q - p).Dot(n);
            if (!(t < 1 - 1e-9) || !double.IsFinite(t)) throw new ArgumentException("The tilted plane passes beyond the far end of a wall.");
            rewrite.Trim(rail, use.From, p + (q - p) * t);
            foreach (var edge in graph.At(use.From).Where(edge => edge != rail)) rewrite.Trim(edge, use.From, p + (q - p) * t);
        }
        rewrite.Commit();
        return Closed(patch, "The tilted end did not produce a closed shell.", discard: true, retarget: (face, SurfaceGeometry.FromPlane(onto)));
    }

    private readonly record struct WalkedEdge(EdgeId Edge, bool Reversed, VertexId From, VertexId To);

    /// <summary>A body's edges by the faces and corners they belong to.</summary>
    private sealed class EdgeGraph
    {
        private readonly Dictionary<EdgeId, List<(FaceId Face, LoopId Loop)>> uses = [];
        private readonly Dictionary<VertexId, List<EdgeId>> corners = [];
        public BrepBody Body { get; }

        public EdgeGraph(BrepBody body)
        {
            Body = body;
            foreach (var face in body.Topology.Faces)
                foreach (var loop in face.LoopIds)
                    foreach (var id in body.Topology.GetLoop(loop).CoedgeIds)
                    {
                        var edge = body.Topology.GetCoedge(id).EdgeId;
                        if (!uses.TryGetValue(edge, out var list)) uses[edge] = list = [];
                        list.Add((face.Id, loop));
                    }
            foreach (var edge in uses.Keys.Select(body.Topology.GetEdge))
                foreach (var vertex in new[] { edge.StartVertexId, edge.EndVertexId }.Distinct())
                {
                    if (!corners.TryGetValue(vertex, out var list)) corners[vertex] = list = [];
                    list.Add(edge.Id);
                }
        }

        public IReadOnlyList<(FaceId Face, LoopId Loop)> Uses(EdgeId edge) => uses.GetValueOrDefault(edge) ?? [];
        public IReadOnlyList<EdgeId> At(VertexId vertex) => corners[vertex];
        public VertexId Other(EdgeId edge, VertexId vertex) => Body.Topology.GetEdge(edge) is var e && e.StartVertexId == vertex ? e.EndVertexId : e.StartVertexId;
        public FaceId Across(EdgeId edge, FaceId face) => uses[edge] is [var a, var b] && a.Face != b.Face ? a.Face == face ? b.Face : a.Face
            : throw new ArgumentException($"Edge {edge.Value} does not separate two faces.");

        public WalkedEdge[] Walk(LoopId loop) => [.. Body.Topology.GetLoop(loop).CoedgeIds.Select(Body.Topology.GetCoedge).Select(use =>
        {
            var edge = Body.Topology.GetEdge(use.EdgeId);
            return use.IsReversed ? new WalkedEdge(edge.Id, true, edge.EndVertexId, edge.StartVertexId) : new WalkedEdge(edge.Id, false, edge.StartVertexId, edge.EndVertexId);
        })];

        public Point3D Middle(EdgeId edge)
        {
            var trim = Body.Bindings.GetEdgeBinding(edge).TrimInterval!.Value;
            return BrepPcurveValidator.Evaluate(Curve(Body, edge), (trim.Start + trim.End) / 2)!.Value;
        }
    }

    /// <summary>Collects what becomes of edges (moved ends, another edge in one face's outline, an edge let in at a
    /// corner) and rewrites the outline of every face that uses one of them.</summary>
    private sealed class LoopRewrite(EdgeGraph graph, AnalyticPatchBuilder patch)
    {
        private readonly Dictionary<EdgeId, Dictionary<VertexId, Point3D>> moved = [];
        private readonly Dictionary<(EdgeId Edge, FaceId Face), (EdgeId Edge, bool Reversed)[]> swapped = [];
        private readonly Dictionary<(FaceId Face, VertexId Corner), (Point3D From, EdgeId Edge)> let = [];

        /// <summary>Moves one end of a straight edge along its line.</summary>
        public void Trim(EdgeId edge, VertexId corner, Point3D to)
        {
            if (!moved.TryGetValue(edge, out var ends)) moved[edge] = ends = [];
            ends[corner] = to;
        }

        /// <summary>In one face's outline, the edge gives way to others, in order and walked as said, or to nothing.</summary>
        public void Swap(EdgeId edge, FaceId face, params (EdgeId Edge, bool Reversed)[] with) => swapped[(edge, face)] = with;

        /// <summary>An edge that closes the gap at a corner of a face, starting at a point.</summary>
        public void Insert(FaceId face, VertexId corner, Point3D from, EdgeId edge) => let[(face, corner)] = (from, edge);

        public void Commit()
        {
            var body = graph.Body;
            var fresh = new Dictionary<EdgeId, EdgeId>();
            foreach (var (id, ends) in moved)
            {
                var edge = body.Topology.GetEdge(id);
                var (from, to) = (Point(body, edge.StartVertexId), Point(body, edge.EndVertexId));
                var (a, b) = (ends.GetValueOrDefault(edge.StartVertexId, from), ends.GetValueOrDefault(edge.EndVertexId, to));
                if (Curve(body, id).Line3 is null && (ends.Count != 2)) throw new ArgumentException("The round ends on a curved edge.");
                if ((b - a).Length < 1e-5 || (b - a).Dot(to - from) <= 0) throw new ArgumentException("An edge beside the round is too short for it.");
                fresh[id] = patch.Line(patch.Vertex(a), patch.Vertex(b));
            }
            var touched = moved.Keys.SelectMany(edge => graph.Uses(edge).Select(use => use.Face)).Concat(swapped.Keys.Select(key => key.Face)).ToHashSet();
            foreach (var id in touched)
            {
                var face = body.Topology.GetFace(id);
                var loops = new List<(LoopId Loop, bool Outer)>();
                foreach (var loop in face.LoopIds)
                {
                    var outer = !body.Bindings.TryGetFaceBoundaryRoleBinding(loop, out var role) ? loops.Count == 0 : role.Role == FaceBoundaryRole.Outer;
                    var walk = graph.Walk(loop);
                    if (!walk.Any(use => fresh.ContainsKey(use.Edge) || swapped.ContainsKey((use.Edge, id)))) { loops.Add((loop, outer)); continue; }
                    var edges = new List<(EdgeId, bool)>();
                    foreach (var use in walk)
                    {
                        if (swapped.TryGetValue((use.Edge, id), out var with)) edges.AddRange(with);
                        else edges.Add((fresh.GetValueOrDefault(use.Edge, use.Edge), use.Reversed));
                        if (!let.TryGetValue((id, use.To), out var link)) continue;
                        // The corner is left where the edge just walked now ends: the link runs on from there.
                        var at = moved.GetValueOrDefault(use.Edge)?.GetValueOrDefault(use.To) ?? throw new ArgumentException("The round's end does not join its face.");
                        edges.Add((link.Edge, (at - link.From).Length > 1e-7));
                    }
                    loops.Add((patch.Loop([.. edges]), outer));
                }
                patch.ReplaceFace(face with { LoopIds = [.. loops.OrderByDescending(loop => loop.Outer).Select(loop => loop.Loop)] });
            }
        }
    }

    /// <summary>One edge of a run as the flat face walks it, the face beyond it, and whether it starts from the edge before.</summary>
    private sealed record RunStep(EdgeId Edge, VertexId From, VertexId To, FaceId Beside);
    private sealed record Run(FaceId Flat, IReadOnlyList<RunStep> Steps, bool Closes);

    private static Run? Follow(EdgeGraph graph, IReadOnlySet<EdgeId> chosen, FaceId flat, EdgeId seed, ref string? why)
    {
        var loop = graph.Uses(seed).First(use => use.Face == flat).Loop;
        var walk = graph.Walk(loop);
        var steps = walk.Select(use => new RunStep(use.Edge, use.From, use.To, graph.Across(use.Edge, flat))).ToArray();
        var at = Array.FindIndex(steps, step => step.Edge == seed);
        var run = new List<RunStep> { steps[at] };
        string? sharp = null;
        bool RunsOn(RunStep a, RunStep b)
        {
            if (a.Beside == b.Beside) return false;
            var p = Point(graph.Body, a.To);
            if (Normal(graph.Body, a.Beside, p) is { } m && Normal(graph.Body, b.Beside, p) is { } n && (m - n).Length < 1e-6) return graph.At(a.To).Count == 3;
            // A fill beside a cut is an end: the one that turns the corner goes first. Two of a kind meet at a corner of their own.
            if (chosen.Contains(a.Edge) && chosen.Contains(b.Edge) && Fills(graph, flat, a) == Fills(graph, flat, b)) sharp = "Two of the edges meet at a sharp corner; round the upright corner there first.";
            return false;
        }
        for (var i = 1; i < steps.Length; i++)
        {
            var next = steps[(at + i) % steps.Length];
            if (!RunsOn(run[^1], next)) break;
            run.Add(next);
        }
        var closes = run.Count == steps.Length && steps.Length > 1 && RunsOn(run[^1], run[0]);
        if (!closes)
            for (var i = 1; run.Count < steps.Length; i++)
            {
                var before = steps[(at - i + steps.Length) % steps.Length];
                if (!RunsOn(before, run[0])) break;
                run.Insert(0, before);
            }
        // Nor may the run stop at a corner that another of the edges leaves the same way: the ball would have to turn it.
        if (!closes)
            foreach (var (corner, last) in new[] { (run[0].From, run[0]), (run[^1].To, run[^1]) })
                foreach (var edge in graph.At(corner).Where(edge => edge != last.Edge && chosen.Contains(edge)))
                    if (graph.Uses(edge).FirstOrDefault(use => Surface(graph.Body, use.Face).Plane is not null) is { Face: var on } && on != default
                        && graph.Walk(graph.Uses(edge).First(use => use.Face == on).Loop).First(use => use.Edge == edge) is var walked
                        && Fills(graph, on, new(edge, walked.From, walked.To, graph.Across(edge, on))) == Fills(graph, flat, last))
                        sharp = "Two of the edges meet at a sharp corner; round the upright corner there first.";
        if (sharp is not null) { why = sharp; return null; }
        return new(flat, run, closes);
    }

    /// <summary>Whether a round along an edge beside a flat face would add material; null where neither face is flat.</summary>
    internal static bool? RoundWouldFill(BrepBody body, EdgeId edge)
    {
        var graph = new EdgeGraph(body);
        foreach (var use in graph.Uses(edge).Where(use => Surface(body, use.Face).Plane is not null))
        {
            var walked = graph.Walk(use.Loop).First(item => item.Edge == edge);
            return Fills(graph, use.Face, new(edge, walked.From, walked.To, graph.Across(edge, use.Face)));
        }
        return null;
    }

    /// <summary>Whether the faces look at each other across the edge, so that a round there adds material.</summary>
    private static bool? Fills(EdgeGraph graph, FaceId flat, RunStep step) => Normal(graph.Body, step.Beside, graph.Middle(step.Edge)) is { } n
        ? Outward(graph.Body, flat).Cross(Point(graph.Body, step.To) - Point(graph.Body, step.From)).Dot(n) > 0 : null;

    /// <summary>A face's outward normal at a point of it, where the face has one normal along each ruling.</summary>
    private static Vector3D? Normal(BrepBody body, FaceId id, Point3D p)
    {
        var surface = Surface(body, id);
        var side = body.Bindings.GetFaceBinding(id).Orientation.IsAlignedWithSurface ? 1d : -1d;
        if (surface.Plane is { } plane) return plane.Normal.ToVector() * side;
        if (surface.Cylinder is { } cylinder)
        {
            var (a, q) = (cylinder.Axis.ToVector(), p - cylinder.Origin);
            var radial = q - a * q.Dot(a);
            return radial * (side / radial.Length);
        }
        if (surface.Cone is { } cone)
        {
            var (a, q) = (cone.Axis.ToVector(), p - cone.Apex);
            var radial = q - a * q.Dot(a);
            return (radial * (double.Cos(cone.SemiAngleRadians) / radial.Length) - a * double.Sin(cone.SemiAngleRadians)) * side;
        }
        return null;
    }

    /// <summary>The ball on one ruling: its centre and where it touches the flat face and the one beside it.</summary>
    private readonly record struct Contact(Point3D Centre, Point3D Flat, Point3D Beside, Vector3D Normal, Point3D Edge);

    private static BrepBody RoundRun(EdgeGraph graph, Run run, double radius, Func<FaceId, bool>? partner)
    {
        var body = graph.Body;
        var up = Outward(body, run.Flat);
        var flat = Surface(body, run.Flat).Plane!.Value;
        var steps = run.Steps;
        // Fill where the faces look at each other across the edge, cut where they look away.
        var first = steps[0];
        var fills = Fills(graph, run.Flat, first) ?? throw new ArgumentException("The run passes a freeform face.");
        var side = fills ? 1d : -1d;

        // The ball on the ruling through p along d, where the face beside has normal n.
        Contact On(Point3D p, Vector3D d, Vector3D n)
        {
            var centre = p + n * (side * radius);
            centre += d * ((side * radius - (centre - flat.Origin).Dot(up)) / d.Dot(up));
            return new(centre, centre - up * (side * radius), centre - n * (side * radius), n, p - d * ((p - flat.Origin).Dot(up) / d.Dot(up)));
        }
        // At a corner inside the run the edge between the two faces beside is their common ruling.
        (Contact At, Point3D P, Vector3D D, EdgeId Rail) Joint(VertexId corner, FaceId after)
        {
            var rail = graph.At(corner).Single(edge => graph.Uses(edge).All(use => use.Face != run.Flat));
            if (Curve(body, rail).Line3 is null) throw new ArgumentException("The faces beside the run meet along a curve.");
            var p = Point(body, corner);
            var d = Point(body, graph.Other(rail, corner)) - p;
            d *= 1 / d.Length;
            return (On(p, d, Normal(body, after, p)!.Value), p, d, rail);
        }

        var patch = new AnalyticPatchBuilder(body);
        var rewrite = new LoopRewrite(graph, patch);
        var count = steps.Count;
        var joints = new (Contact At, Point3D P, Vector3D D, EdgeId Rail)?[count + 1];
        for (var i = 0; i <= count; i++)
            if (run.Closes || i > 0 && i < count) joints[i] = Joint(steps[i % count].From, steps[i % count].Beside);
        var pieces = new List<(EdgeId? Flat, EdgeId Beside, EdgeId Start, EdgeId End, SurfaceGeometry Surface, bool Aligned)>();
        var sections = new Dictionary<int, EdgeId>();
        EdgeId Section(int i)
        {
            i = run.Closes ? i % count : i;
            if (sections.TryGetValue(i, out var made)) return made;
            return sections[i] = Arc(joints[i]!.Value.At);
        }
        for (var i = 0; i < count; i++)
        {
            var step = steps[i];
            var (from, to) = (joints[i], joints[i + 1]);
            var surface = Surface(body, step.Beside);
            var clear = new List<Contact>();
            if (surface.Plane is not null)
            {
                var n = Normal(body, step.Beside, default)!.Value;
                var along = Way(step);
                Contact Sliding(Point3D p)
                {
                    // Anywhere on the ball's straight path: the corner's own if there is one, else from the two offsets.
                    if ((from ?? to)?.At is { } known) return known;
                    var centre = p + (up + n) * (side * radius / (1 + up.Dot(n)));
                    return new(centre, centre - up * (side * radius), centre - n * (side * radius), n, p);
                }
                var line = Sliding(Point(body, step.From));
                var start = from?.At ?? default; var end = to?.At ?? default;
                var startArc = from is null ? End(step, step.From, line, along, n, out start) : Section(i);
                var endArc = to is null ? End(step, step.To, line, along, n, out end) : Section(i + 1);
                if ((end.Flat - start.Flat).Dot(along) < 1e-6 || (end.Beside - start.Beside).Dot(along) < 1e-6)
                    throw new ArgumentException($"A {radius:0.###} mm round uses up a straight length of the run.");
                clear.AddRange([start, end]);
                pieces.Add((Straight(start.Flat, end.Flat), Straight(start.Beside, end.Beside), startArc, endArc,
                    SurfaceGeometry.FromCylinder(new(line.Centre, Direction3D.Create(along), radius, Direction3D.Create(-up * side))), !fills));
            }
            else
            {
                if (from is not { } a || to is not { } b) throw new ArgumentException("The run ends on a round corner; it has to end on a flat side.");
                var (origin, axis) = surface.Cylinder is { } cylinder ? (cylinder.Origin, cylinder.Axis.ToVector()) : (surface.Cone!.Value.Apex, surface.Cone!.Value.Axis.ToVector());
                var n = a.At.Normal;
                double Turned(Vector3D v) => double.Atan2(axis.Dot(n.Cross(v)), (n - axis * n.Dot(axis)).Dot(v));
                var (turn, middle) = (Turned(b.At.Normal), Turned(Normal(body, step.Beside, graph.Middle(step.Edge))!.Value));
                if (middle > 0 && turn < 0) turn += double.Tau; else if (middle < 0 && turn > 0) turn -= double.Tau;
                Contact At(double u)
                {
                    var angle = turn * u;
                    return On(origin + Rotated(a.P - origin, angle), Rotated(a.D, angle), Rotated(n, angle));
                }
                Vector3D Rotated(Vector3D v, double angle) => v * double.Cos(angle) + axis.Cross(v) * double.Sin(angle) + axis * (axis.Dot(v) * (1 - double.Cos(angle)));
                var samples = Enumerable.Range(0, 17).Select(k => At(k / 16d)).ToArray();
                clear.AddRange(samples);
                var ball = samples.All(contact => (contact.Centre - a.At.Centre).Length < 1e-7);
                foreach (var (p, q) in samples.Zip(samples.Skip(1)))
                    if ((q.Beside - p.Beside).Dot(q.Edge - p.Edge) <= 0 || !ball && (q.Flat - p.Flat).Dot(q.Edge - p.Edge) <= 0)
                        throw new ArgumentException($"A {radius:0.###} mm round does not fit a corner of the run.");
                EdgeId? foot; EdgeId head; SurfaceGeometry strip;
                var square = axis.Cross(up).Length < 1e-12;
                var centre = origin + axis * (a.At.Centre - origin).Dot(axis);
                var reach = (a.At.Centre - centre).Length;
                if (ball)
                {
                    foot = null;
                    head = surface.Cylinder is not null ? Round(a.At.Beside, b.At.Beside, axis, turn) : Traced(contact => contact.Beside, a.At.Beside, b.At.Beside);
                    // About the flat face's normal both sections are meridians from the pole, which trims hold exactly.
                    strip = SurfaceGeometry.FromSphere(new(a.At.Centre, Direction3D.Create(up), radius, Direction3D.Create(n - up * n.Dot(up))));
                }
                else if (square)
                {
                    foot = Round(a.At.Flat, b.At.Flat, axis, turn);
                    head = Round(a.At.Beside, b.At.Beside, axis, turn);
                    strip = reach > radius * (1 + 1e-9) ? SurfaceGeometry.FromTorus(new(centre, Direction3D.Create(axis), reach, radius, Direction3D.Create(a.At.Centre - centre))) : Skinned();
                }
                else
                {
                    foot = Traced(contact => contact.Flat, a.At.Flat, b.At.Flat);
                    head = Traced(contact => contact.Beside, a.At.Beside, b.At.Beside);
                    strip = Skinned();
                }
                pieces.Add((foot, head, Section(i), Section(i + 1), strip, strip.BSplineSurfaceWithKnots is not null || !fills));

                EdgeId Round(Point3D p, Point3D q, Vector3D about, double sweep)
                {
                    var hub = origin + about * (p - origin).Dot(about);
                    return patch.Circle(hub, Direction3D.Create(about * double.Sign(sweep)), (p - hub).Length, Direction3D.Create(p - hub), 0, double.Abs(sweep));
                }
                int Spans() => int.Max(2, (int)double.Ceiling(double.Abs(turn) / double.Pi * 24));
                EdgeId Traced(Func<Contact, Point3D> of, Point3D p, Point3D q)
                {
                    var (controls, multiplicities, knots) = Quintic(Spans(), u => of(At(u)) is var c ? [c.X, c.Y, c.Z] : []);
                    var points = controls.Select(c => new Point3D(c[0], c[1], c[2])).ToArray();
                    (points[0], points[^1]) = (p, q);
                    return patch.Edge(patch.Vertex(p), patch.Vertex(q), CurveGeometry.FromBSpline(new(5, points, multiplicities, knots, "UNSPECIFIED", false, false, "UNSPECIFIED")), new(0, 1));
                }
                SurfaceGeometry Skinned()
                {
                    // Rows run so that the surface looks out of the material: from the flat face up where the ball fills.
                    var (controls, multiplicities, knots) = Quintic(Spans(), u =>
                    {
                        var c = At(u);
                        var (p, q) = (c.Beside - c.Centre, c.Flat - c.Centre);
                        var half = double.Cos(double.Atan2(p.Cross(q).Length, p.Dot(q)) / 2);
                        var middle = c.Centre + (p + q) * (1 / (2 * half * half));
                        return [c.Beside.X, c.Beside.Y, c.Beside.Z, 1, middle.X * half, middle.Y * half, middle.Z * half, half, c.Flat.X, c.Flat.Y, c.Flat.Z, 1];
                    });
                    var points = controls.Select(c => (IReadOnlyList<Point3D>)Enumerable.Range(0, 3).Select(j => new Point3D(c[4 * j] / c[4 * j + 3], c[4 * j + 1] / c[4 * j + 3], c[4 * j + 2] / c[4 * j + 3])).ToArray()).ToArray();
                    var weights = controls.Select(c => (IReadOnlyList<double>)[c[3], c[7], c[11]]).ToArray();
                    return SurfaceGeometry.FromBSplineSurfaceWithKnots(new(5, 2, points, "UNSPECIFIED", false, false, false, multiplicities, [3, 3], knots, [0, 1], "UNSPECIFIED", weights));
                }
            }
            Clear(i, clear);
        }
        for (var i = 0; i < count; i++)
        {
            var (foot, head, start, end, strip, aligned) = pieces[i];
            var outline = new List<(EdgeId, bool)>();
            if (foot is { } below) outline.Add((below, true));
            outline.AddRange([(start, false), (head, false), (end, true)]);
            patch.Face([patch.Loop([.. outline])], strip, aligned, "RunRound");
            // Both new edges run as the flat face walks; the face beside walks the other way.
            rewrite.Swap(steps[i].Edge, run.Flat, foot is { } mine ? [(mine, false)] : []);
            rewrite.Swap(steps[i].Edge, steps[i].Beside, (head, true));
            if (joints[i] is { } joint) rewrite.Trim(joint.Rail, steps[i].From, joint.At.Beside);
        }
        rewrite.Commit();
        return Closed(patch, "The round did not produce a closed shell.", discard: true);

        Vector3D Way(RunStep step)
        {
            var d = Point(body, step.To) - Point(body, step.From);
            return d * (1 / d.Length);
        }

        EdgeId Straight(Point3D p, Point3D q) => patch.Line(patch.Vertex(p), patch.Vertex(q));

        EdgeId Arc(Contact contact)
        {
            var (p, q) = (contact.Flat - contact.Centre, contact.Beside - contact.Centre);
            return patch.Circle(contact.Centre, Direction3D.Create(p.Cross(q)), radius, Direction3D.Create(p), 0, double.Atan2(p.Cross(q).Length, p.Dot(q)));
        }

        // Where the run stops: the flat face across the corner cuts the straight round in an exact ellipse.
        EdgeId End(RunStep step, VertexId corner, Contact line, Vector3D along, Vector3D n, out Contact cut)
        {
            var edges = graph.At(corner);
            if (edges.Count != 3) throw new ArgumentException("The run ends where more than three faces meet.");
            var onFlat = edges.Single(edge => edge != step.Edge && graph.Uses(edge).Any(use => use.Face == run.Flat));
            var onBeside = edges.Single(edge => edge != step.Edge && edge != onFlat);
            var across = graph.Across(onFlat, run.Flat);
            if (Surface(body, across).Plane is not { } wall) throw new ArgumentException("The run ends on a curved face.");
            var m = wall.Normal.ToVector();
            var slope = along.Dot(m);
            if (double.Abs(slope) < 0.05) throw new ArgumentException("The run ends on a face almost along it.");
            Point3D Slide(Point3D p) => p + along * ((wall.Origin - p).Dot(m) / slope);
            cut = new(Slide(line.Centre), Slide(line.Flat), Slide(line.Beside), n, Point(body, corner));
            rewrite.Trim(onFlat, corner, cut.Flat);
            rewrite.Trim(onBeside, corner, cut.Beside);
            EdgeId edge;
            if (double.Abs(slope) > 1 - 1e-12) edge = Arc(cut);
            else
            {
                // Lifted from the ball's own circle along the run: the same angle on both.
                var u = Direction3D.Create(m - along * slope); var v = Direction3D.Create(along.Cross(u.ToVector()));
                var longAxis = u.ToVector() - along * (m.Dot(u.ToVector()) / slope);
                var (p, q) = (line.Flat - line.Centre, line.Beside - line.Centre);
                var (from, to) = (double.Atan2(p.Dot(v.ToVector()), p.Dot(u.ToVector())), double.Atan2(q.Dot(v.ToVector()), q.Dot(u.ToVector())));
                var sweep = double.Ieee754Remainder(to - from, double.Tau);
                var curve = new Ellipse3Curve(cut.Centre, Direction3D.Create(longAxis.Cross(v.ToVector())), radius * longAxis.Length, radius, Direction3D.Create(longAxis));
                edge = patch.Edge(patch.Vertex(cut.Flat), patch.Vertex(cut.Beside), CurveGeometry.FromEllipse(curve),
                    sweep > 0 ? new(from, from + sweep) : new(from + sweep, from), sweep > 0);
            }
            rewrite.Insert(across, corner, cut.Flat, edge);
            return edge;
        }

        // Nothing else of the body reaches the round, and no other edge of its two faces lies under it.
        void Clear(int i, List<Contact> path)
        {
            var step = steps[i];
            var hull = path.SelectMany(contact => new[] { contact.Flat, contact.Beside, contact.Edge }).ToArray();
            var origin = hull[0];
            var n = path[path.Count / 2].Normal;
            var t = Direction3D.Create(up.Cross(n)).ToVector();
            var s = up.Cross(t);
            var ways = Enumerable.Range(0, 12).SelectMany(k => (double.Cos(k * double.Pi / 12), double.Sin(k * double.Pi / 12)) is var (c, d)
                ? new[] { s * c + t * d, up * c + s * d, up * c + t * d } : []).Append(n).ToArray();
            var held = ways.Select(way => Project(hull, origin, way)).ToArray();
            var neighbours = new HashSet<FaceId> { run.Flat, step.Beside, steps[(i + 1) % count].Beside, steps[(i - 1 + count) % count].Beside };
            foreach (var corner in new[] { step.From, step.To }) foreach (var edge in graph.At(corner)) foreach (var use in graph.Uses(edge)) neighbours.Add(use.Face);
            foreach (var face in body.Topology.Faces.Where(face => !neighbours.Contains(face.Id) && partner?.Invoke(face.Id) != true))
                if (!ways.Where((way, k) => FaceRange(body, face, origin, way).Clears(held[k], 1e-7)).Any()
                    && !Across(face).Any(way => FaceRange(body, face, origin, way).Clears(Project(hull, origin, way), 1e-7)) && !Misses(face))
                    throw new ArgumentException($"The round may run into face {face.Id.Value} of the body.");
            // The other face's own directions: a flat's normal, and those square to a leaning cylinder's or cone's axis.
            IEnumerable<Vector3D> Across(Face face)
            {
                var surface = Surface(body, face.Id);
                if (surface.Plane is { } plane) return [plane.Normal.ToVector()];
                if ((surface.Cylinder?.Axis ?? surface.Cone?.Axis)?.ToVector() is not { } axis) return [];
                var x = axis.Cross(double.Abs(axis.Dot(n)) < 0.9 ? n : up); x *= 1 / x.Length;
                var y = axis.Cross(x);
                return Enumerable.Range(0, 24).Select(k => x * double.Cos(k * double.Pi / 24) + y * double.Sin(k * double.Pi / 24));
            }
            // A flat face that bends round the run is missed when its plane cuts the round's hull clear of it.
            bool Misses(Face face)
            {
                if (Surface(body, face.Id).Plane is not { } plane) return false;
                var m = plane.Normal.ToVector();
                var signed = hull.Select(p => (p - plane.Origin).Dot(m)).ToArray();
                var cut = new List<Point3D>();
                for (var a = 0; a < hull.Length; a++)
                {
                    if (double.Abs(signed[a]) < 1e-7) cut.Add(hull[a]);
                    for (var b = a + 1; b < hull.Length; b++)
                        if (signed[a] * signed[b] < 0) cut.Add(hull[a] + (hull[b] - hull[a]) * (signed[a] / (signed[a] - signed[b])));
                }
                if (cut.Count == 0) return true;
                var (x, y) = (plane.UAxis.ToVector(), plane.VAxis.ToVector());
                var within = Enumerable.Range(0, 24).Select(k => x * double.Cos(k * double.Pi / 24) + y * double.Sin(k * double.Pi / 24)).ToArray();
                var spans = within.Select(way => Project(cut, plane.Origin, way)).ToArray();
                if (face.LoopIds.SelectMany(graph.Walk).Any(use => !within.Where((way, k) => CurveRange(body, use.Edge, plane.Origin, way).Clears(spans[k], 1e-7)).Any())) return false;
                var middle = cut.Aggregate(Point3D.Origin, (sum, p) => sum + (p - Point3D.Origin) * (1d / cut.Count));
                return Queries.AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, face.Id, middle, Numerics.ToleranceContext.Default, default, out var inside) && !inside;
            }
            var mine = new[] { step.From, step.To }.SelectMany(graph.At).ToHashSet();
            foreach (var id in new[] { run.Flat, step.Beside }.Where(id => Surface(body, id).Plane is not null))
                foreach (var edge in body.Topology.GetFace(id).LoopIds.SelectMany(graph.Walk).Select(use => use.Edge).Where(edge => !mine.Contains(edge)))
                    if (!ways.Where((way, k) => CurveRange(body, edge, origin, way).Clears(held[k], 1e-7)).Any()
                        && !(Curve(body, edge).Line3 is { } straight && Surface(body, id).Plane!.Value.Normal.ToVector().Cross(straight.Direction.ToVector()) is var off
                            && CurveRange(body, edge, origin, off).Clears(Project(hull, origin, off), 1e-7)))
                        throw new ArgumentException($"The round reaches another edge of face {id.Value}.");
        }
    }
}
