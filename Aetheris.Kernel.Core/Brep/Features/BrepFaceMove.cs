using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Intersections;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

/// <summary>A solid with some faces moved. <c>Moved</c> is every face that went along: those asked for, and the rounds that
/// stay tangent to them. <c>Retrimmed</c> kept its surface and has a new boundary.</summary>
public sealed record FaceMoveResult(BrepBody Body, IReadOnlyDictionary<FaceId, Vector3D> Moved, IReadOnlySet<FaceId> Retrimmed);

/// <summary>
/// Moves faces of a solid and lets their neighbours follow, with the same faces, edges and vertices before and after. Each
/// boundary is found again as the crossing of its two surfaces. A round that runs smoothly into a moved face goes with it
/// at its own radius. What would need a face to appear, vanish or change shape is refused, and the finished solid is checked
/// for faces that run through one another before it is returned.
/// </summary>
public static partial class BrepThroughHoleRevision
{
    private const double SmoothSine = 5e-3;

    public static KernelResult<FaceMoveResult> MoveFaces(BrepBody source, IReadOnlyCollection<FaceId> faces, Vector3D by,
        double tolerance = .001, double clearance = .1)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            RequireQualified(source, tolerance);
            if (faces.Count == 0 || !double.IsFinite(by.Length) || by.Length <= tolerance)
                throw new ArgumentException($"Choose at least one face and a distance of more than {tolerance:G5} mm.");
            if (!double.IsFinite(clearance) || clearance <= 0) throw new ArgumentException("Choose a positive clearance in mm.");
            var move = new FaceMove(source, faces, by, tolerance);
            var body = move.Build();
            BrepLocalEditValidation.RequireQualified(body, tolerance, source);
            move.RequireEmbedded(body, clearance);
            return KernelResult<FaceMoveResult>.Success(new(body, move.Motion, move.Retrimmed));
        }
        catch (Exception e) when (IsRecognitionFailure(e))
        {
            return KernelResult<FaceMoveResult>.Failure([new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, e.Message, "Brep.FaceMove")]);
        }
    }

    /// <summary>How long a cylindrical face is along its axis, by its corners; null for another surface.</summary>
    public static double? AxialLength(BrepBody body, FaceId face)
    {
        if (Surface(body, face).Cylinder is not { } c) return null;
        var points = Points(body);
        var along = Edges(body, body.Topology.GetFace(face)).Select(body.Topology.GetEdge).SelectMany(e => new[] { e.StartVertexId, e.EndVertexId }).Select(v => (points[v] - c.Origin).Dot(c.Axis.ToVector())).ToArray();
        return along.Max() - along.Min();
    }

    private sealed class FaceMove
    {
        private static readonly Vector3D Still = new(0, 0, 0);
        private readonly BrepBody body;
        private readonly double tolerance;
        private readonly Dictionary<EdgeId, (FaceId A, FaceId B)> sides;
        private readonly Dictionary<VertexId, EdgeId[]> spokes;
        private readonly Dictionary<FaceId, SurfaceField> before = [], after = [];
        private readonly HashSet<EdgeId> smooth;
        private readonly Dictionary<EdgeId, Vector3D?> rails = [];
        private readonly Dictionary<EdgeId, Contact[]> contacts = [];
        private readonly Dictionary<VertexId, Point3D> points;

        public Dictionary<FaceId, Vector3D> Motion { get; }
        public HashSet<FaceId> Retrimmed { get; } = [];

        public FaceMove(BrepBody body, IReadOnlyCollection<FaceId> selected, Vector3D by, double tolerance)
        {
            (this.body, this.tolerance) = (body, tolerance);
            sides = Incidence(body).ToDictionary(p => p.Key, p => p.Value.ToArray() is [var a, var b] ? (a, b) : (p.Value.First(), p.Value.First()));
            spokes = body.Topology.Edges.SelectMany(e => new[] { (e.StartVertexId, e.Id), (e.EndVertexId, e.Id) }).Distinct()
                .GroupBy(p => p.Item1, p => p.Item2).ToDictionary(g => g.Key, g => g.ToArray());
            points = Points(body);
            foreach (var face in body.Topology.Faces) before[face.Id] = new(Surface(body, face.Id));
            smooth = sides.Where(p => p.Value.A != p.Value.B && IsSmooth(p.Key)).Select(p => p.Key).ToHashSet();
            Motion = Carry(selected.ToHashSet(), by);
            foreach (var (face, field) in before) after[face] = Motion.TryGetValue(face, out var t) ? new(Translate(field.Surface, t)) : field;
        }

        private Vector3D By(FaceId face) => Motion.GetValueOrDefault(face, Still);
        private string Name(FaceId face) => body.Bindings.GetFaceBinding(face).SourceStepEntityId is { } id ? $"#{id}" : $"face {face.Value}";
        private (CurveGeometry Curve, ParameterInterval Trim, bool Sense) Path(EdgeId edge)
        {
            var binding = body.Bindings.GetEdgeBinding(edge);
            var (curve, trim) = (Curve(body, edge), binding.TrimInterval ?? throw new ArgumentException("An edge has no trim."));
            // Some writers store a straight edge as a spline, which ends where the edge does. As a line it can run on.
            if (curve.BSpline3 is { } spline && spline.Evaluate(trim.Start) is var from && (spline.Evaluate(trim.End) - from) is var chord && chord.TryNormalizeNonzero(out var way)
                && spline.ControlPoints.All(p => (p - from).Cross(way).Length < 1e-7)) return (CurveGeometry.FromLine(new(from, Direction3D.Create(way))), new(0, chord.Length), binding.OrientedEdgeSense);
            return (curve, trim, binding.OrientedEdgeSense);
        }
        private IEnumerable<Point3D> Samples(EdgeId edge, int count)
        {
            var (curve, trim, _) = Path(edge);
            for (var i = 0; i < count; i++) yield return SurfacePairCurve.Evaluate(curve, trim.Start + (trim.End - trim.Start) * (i + .5) / count);
        }
        private bool IsSmooth(EdgeId edge)
        {
            var (a, b) = sides[edge];
            return Samples(edge, 3).All(p => before[a].TryAt(p, out _, out var na) && before[b].TryAt(p, out _, out var nb) && na.Cross(nb).Length < SmoothSine);
        }

        // A round stays tangent to what it joins if it moves with each neighbour along their common normal. Each smooth edge
        // gives those equations, and the smallest motion that satisfies them is the round's. Neighbours are first held still
        // and join the unknowns only where that is impossible, so a move reaches no farther than it has to.
        private Dictionary<FaceId, Vector3D> Carry(HashSet<FaceId> selected, Vector3D by)
        {
            var known = selected.ToDictionary(f => f, _ => by);
            bool Flat(FaceId f) => before[f].Surface.Plane is not null;
            var joints = smooth.Select(e => (Edge: e, sides[e].A, sides[e].B)).ToArray();
            var unknown = new HashSet<FaceId>();
            foreach (var (_, a, b) in joints)
                foreach (var (from, to) in new[] { (a, b), (b, a) })
                    if (selected.Contains(from) && !selected.Contains(to) && !Flat(to)) unknown.Add(to);
            foreach (var (edge, a, b) in joints) contacts[edge] = Samples(edge, 9).Select(p => Contact.At(p, a, before[a], b, before[b])).OfType<Contact>().ToArray();
            var allowed = double.Max(1e-7, tolerance * .25);
            while (true)
            {
                var order = unknown.ToArray(); var index = order.Select((f, i) => (f, i)).ToDictionary(p => p.f, p => 3 * p.i);
                var solved = new double[3 * order.Length];
                // What the contacts leave open, such as how far a round slides along itself, is settled first by asking joined
                // faces to move alike. Then the contacts alone are met exactly, changing that as little as possible.
                for (var pass = 0; pass < 9; pass++)
                {
                    var step = Solve(order, index, At, alike: pass == 0);
                    for (var i = 0; i < step.Length; i++) solved[i] += step[i];
                    if (step.Length == 0 || pass > 0 && step.Max(double.Abs) < 1e-10) break;
                }
                Vector3D At(FaceId f) => known.TryGetValue(f, out var t) ? t : index.TryGetValue(f, out var i) ? new(solved[i], solved[i + 1], solved[i + 2]) : Still;
                var grown = false; (double Gap, FaceId A, FaceId B) worst = default;
                foreach (var (edge, a, b) in joints)
                {
                    if (At(a) == At(b)) continue;
                    var gap = contacts[edge].Select(c => c.Linear(At(c.Round) - At(c.Other)) is { } at ? double.Abs(at.Gap) : double.PositiveInfinity).DefaultIfEmpty(0).Max();
                    if (gap <= allowed) continue;
                    var free = new[] { a, b }.Where(f => !selected.Contains(f) && !unknown.Contains(f) && !Flat(f)).ToArray();
                    if (gap > worst.Gap && free.Length == 0) worst = (gap, a, b);
                    foreach (var f in free) grown |= unknown.Add(f);
                }
                if (grown) continue;
                if (worst.Gap > 0)
                {
                    var (_, a, b) = worst;
                    var (still, moving) = selected.Contains(a) || unknown.Contains(a) && !unknown.Contains(b) && !selected.Contains(b) ? (b, a) : (a, b);
                    throw new ArgumentException(Flat(still) && Flat(moving)
                        ? $"{Name(still)} continues {Name(moving)} in the same plane. Move both together."
                        : $"{Name(moving)} runs smoothly into {Name(still)}, and the two cannot stay tangent after this move. Move {Name(still)} too, or remove the round between them first.");
                }
                // Motions that agree are one motion, so that what moves together moves rigidly.
                var distinct = new List<Vector3D> { Still, by };
                foreach (var f in selected) if (before[f].Surface.Plane is { } p) distinct.Add(p.Normal.ToVector() * by.Dot(p.Normal.ToVector()));
                foreach (var f in order)
                {
                    var t = At(f);
                    if (distinct.Where(d => (d - t).Length < 2e-7 * (1 + by.Length)).Cast<Vector3D?>().MinBy(d => (d!.Value - t).Length) is { } same) t = same; else distinct.Add(t);
                    if (t != Still) known[f] = t;
                }
                return known;
            }

            double[] Solve(FaceId[] order, Dictionary<FaceId, int> index, Func<FaceId, Vector3D> at, bool alike)
            {
                var n = 3 * order.Length; var x = new double[n];
                if (n == 0) return x;
                var rows = new List<(int A, int B, Vector3D N, double Right)>();
                foreach (var (edge, a, b) in joints)
                {
                    if (!index.ContainsKey(a) && !index.ContainsKey(b)) continue;
                    foreach (var contact in contacts[edge])
                        if (contact.Linear(at(contact.Round) - at(contact.Other)) is { } now)
                        {
                            // A freeform face is only as tangent as its writer's fit. It gives way where the two disagree.
                            var trust = before[contact.Round].Surface.BSplineSurfaceWithKnots is null && before[contact.Other].Surface.BSplineSurfaceWithKnots is null ? 1 : 1e-2;
                            rows.Add((index.GetValueOrDefault(contact.Round, -1), index.GetValueOrDefault(contact.Other, -1), now.Normal * trust, -now.Gap * trust));
                        }
                    if (alike)
                        foreach (var along in new Vector3D[] { new(1e-3, 0, 0), new(0, 1e-3, 0), new(0, 0, 1e-3) })
                            rows.Add((index.GetValueOrDefault(a, -1), index.GetValueOrDefault(b, -1), along, -(at(a) - at(b)).Dot(along)));
                }
                static double At(Vector3D v, int i) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;
                var m = new double[n, n];
                foreach (var (a, b, normal, _) in rows)
                    for (var i = 0; i < 3; i++)
                        for (var j = 0; j < 3; j++)
                        {
                            var w = At(normal, i) * At(normal, j);
                            if (a >= 0) m[a + i, a + j] += w;
                            if (b >= 0) m[b + i, b + j] += w;
                            if (a >= 0 && b >= 0) { m[a + i, b + j] -= w; m[b + i, a + j] -= w; }
                        }
                // Damped, then repeated on what is left: directions that the equations fix come out exact and the rest stay at rest.
                for (var i = 0; i < n; i++) m[i, i] += alike ? 1e-9 : 1e-6;
                var l = new double[n, n];
                for (var i = 0; i < n; i++)
                    for (var j = 0; j <= i; j++)
                    {
                        var sum = m[i, j];
                        for (var k = 0; k < j; k++) sum -= l[i, k] * l[j, k];
                        l[i, j] = i == j ? double.Sqrt(sum) : sum / l[j, j];
                    }
                for (var pass = 0; pass < 5; pass++)
                {
                    var g = new double[n];
                    foreach (var (a, b, normal, right) in rows)
                    {
                        var left = right;
                        for (var i = 0; i < 3; i++) left -= At(normal, i) * ((a >= 0 ? x[a + i] : 0) - (b >= 0 ? x[b + i] : 0));
                        for (var i = 0; i < 3; i++) { if (a >= 0) g[a + i] += At(normal, i) * left; if (b >= 0) g[b + i] -= At(normal, i) * left; }
                    }
                    for (var i = 0; i < n; i++) { for (var k = 0; k < i; k++) g[i] -= l[i, k] * g[k]; g[i] /= l[i, i]; }
                    for (var i = n - 1; i >= 0; i--) { for (var k = i + 1; k < n; k++) g[i] -= l[k, i] * g[k]; g[i] /= l[i, i]; x[i] += g[i]; }
                }
                return x;
            }
        }

        // One point where two faces touch. A round of constant section touches its neighbour as long as the centre of that
        // section keeps its distance from it, however far the round has rolled. Where the centre lies on the neighbour's own
        // axis, or neither face has such a centre, sliding along the common normal is what the contact forbids.
        private sealed record Contact(Point3D Point, Vector3D Normal, FaceId Round, FaceId Other, SurfaceField OtherField, double Arm, double Distance)
        {
            public static Contact? At(Point3D p, FaceId a, SurfaceField fa, FaceId b, SurfaceField fb)
            {
                if (!fa.TryAt(p, out _, out var n) || !fb.TryAt(p, out _, out var m)) return null;
                foreach (var (round, field, normal, other, support) in new[] { (a, fa, n, b, fb), (b, fb, m, a, fa) })
                    if (support.Surface.BSplineSurfaceWithKnots is null && Reach(field.Surface, p) is { } arm && support.TryAt(p - normal * arm, out var distance, out _))
                        if (support.Surface.Plane is not null || Reach(support.Surface, p) is not { } own || double.Abs(own + distance) > 1e-3 * own) return new(p, normal, round, other, support, arm, distance);
                return new(p, n, a, b, fb, 0, double.NaN);
            }
            // From the point in to the centre of the round's section, against the outward normal.
            private static double? Reach(SurfaceGeometry s, Point3D p) => s.Cylinder is { } c ? c.Radius : s.Sphere is { } o ? o.Radius : s.Torus is { } t ? t.MinorRadius
                : s.Cone is { } k ? (p - k.Apex).Length * double.Tan(k.SemiAngleRadians) : null;

            /// <summary>How far the contact is lost when the round moves by this much against the other face, and the direction that changes it.</summary>
            public (double Gap, Vector3D Normal)? Linear(Vector3D by)
            {
                if (double.IsNaN(Distance)) return (by.Dot(Normal), Normal);
                return OtherField.TryAt(Point - Normal * Arm + by, out var d, out var n) ? (d - Distance, n) : null;
            }

            /// <summary>Where the two touch once the round has moved by this much against the other face.</summary>
            public Point3D? Moved(Vector3D by)
            {
                if (double.IsNaN(Distance)) return Point + by;
                var centre = Point - Normal * Arm + by;
                if (!OtherField.TryAt(centre, out var d, out var n) || !OtherField.TryAt(Point - Normal * Arm, out _, out var was)) return null;
                return centre + n * (Arm * double.Sign(was.Dot(Normal)));
            }
        }

        public BrepBody Build()
        {
            var touched = sides.Where(p => Motion.ContainsKey(p.Value.A) || Motion.ContainsKey(p.Value.B)).SelectMany(p => { var e = body.Topology.GetEdge(p.Key); return new[] { e.StartVertexId, e.EndVertexId }; }).ToHashSet();
            var placed = new Dictionary<VertexId, Point3D>(points);
            var slack = new Dictionary<VertexId, double>();
            foreach (var vertex in touched) placed[vertex] = Place(vertex, slack);

            var geometry = body.Geometry.Clone();
            var nextCurve = geometry.Curves.Max(p => p.Key.Value); var nextSurface = geometry.Surfaces.Max(p => p.Key.Value);
            var bindings = new BrepBindingModel();
            foreach (var binding in body.Bindings.FaceBindings)
            {
                if (!Motion.ContainsKey(binding.FaceId)) { bindings.AddFaceBinding(binding); continue; }
                var id = new SurfaceGeometryId(++nextSurface);
                geometry.AddSurface(id, after[binding.FaceId].Surface);
                bindings.AddFaceBinding(binding with { SurfaceGeometryId = id });
            }
            var changed = new HashSet<EdgeId>(); var rigid = new HashSet<EdgeId>();
            foreach (var binding in body.Bindings.EdgeBindings)
            {
                var (a, b) = sides[binding.EdgeId]; var edge = body.Topology.GetEdge(binding.EdgeId);
                if (!touched.Contains(edge.StartVertexId) && !touched.Contains(edge.EndVertexId)) { bindings.AddEdgeBinding(binding); continue; }
                var (first, last) = binding.OrientedEdgeSense ? (edge.StartVertexId, edge.EndVertexId) : (edge.EndVertexId, edge.StartVertexId);
                var span = Follow(edge.Id, first, last, placed, double.Max(slack.GetValueOrDefault(first), slack.GetValueOrDefault(last)), out var carried);
                if (carried is { } t) { if (t == Still && span.Interval == binding.TrimInterval) { bindings.AddEdgeBinding(binding); continue; } if (span.Interval == binding.TrimInterval) rigid.Add(edge.Id); }
                changed.Add(edge.Id);
                if (carried == Still && span.Curve == Curve(body, edge.Id)) { bindings.AddEdgeBinding(binding with { TrimInterval = span.Interval }); continue; }
                var id = new CurveGeometryId(++nextCurve);
                geometry.AddCurve(id, span.Curve);
                bindings.AddEdgeBinding(binding with { CurveGeometryId = id, TrimInterval = span.Interval });
            }
            foreach (var b in body.Bindings.FaceBoundaryRoleBindings) bindings.AddFaceBoundaryRoleBinding(b);
            foreach (var b in body.Bindings.VertexLoopParameterBindings) bindings.AddVertexLoopParameterBinding(b);
            foreach (var b in body.Bindings.PcurveBindings)
            {
                var edge = body.Topology.GetCoedge(b.CoedgeId).EdgeId;
                if (!changed.Contains(edge)) { bindings.AddPcurveBinding(b); continue; }
                if (!Motion.ContainsKey(b.FaceId)) Retrimmed.Add(b.FaceId);
                var support = bindings.GetFaceBinding(b.FaceId).SurfaceGeometryId;
                // Edge and face moved as one: the same trim in the face's own coordinates.
                if (rigid.Contains(edge) && rails.GetValueOrDefault(edge) == By(b.FaceId)) { bindings.AddPcurveBinding(new(b.CoedgeId, b.FaceId, support, b.Pcurve, b.SameSense, Qualification: b.Qualification)); continue; }
                var e = bindings.GetEdgeBinding(edge);
                // A source edge that only got shorter or longer keeps the gap it was imported with.
                var kept = support == b.SurfaceGeometryId && e.CurveGeometryId == body.Bindings.GetEdgeBinding(edge).CurveGeometryId ? b.Qualification : null;
                var trim = BrepPcurveRecovery.TryBuildAtEdgeParameter(geometry.GetSurface(support), geometry.GetCurve(e.CurveGeometryId), e.TrimInterval!.Value,
                        kept is null ? tolerance : double.Max(tolerance, BrepPcurveRecovery.MeasuredAllowance(b)))
                    ?? throw new ArgumentException($"The new boundary of {Name(b.FaceId)} cannot be proved to lie on it within {tolerance:G5} mm.");
                bindings.AddPcurveBinding(new(b.CoedgeId, b.FaceId, support, SameTurn(after[b.FaceId].Surface, b.Pcurve, trim), Qualification: kept));
            }
            return new(body.Topology.Clone(), geometry, bindings, placed, body.ShellRepresentation);
        }

        // Which whole turn of a closed surface a trim is written on is free. Keep the one the face already used.
        private static PcurveGeometry SameTurn(SurfaceGeometry surface, PcurveGeometry old, PcurveGeometry trim)
        {
            static SurfaceParameterPoint Middle(PcurveGeometry c) => c.Evaluate((c.Domain.Start + c.Domain.End) / 2);
            if (surface.Plane is not null || surface.BSplineSurfaceWithKnots is not null) return trim;
            var (was, now) = (Middle(old), Middle(trim));
            var du = double.Tau * double.Round((was.U - now.U) / double.Tau); var dv = surface.Torus is null ? 0 : double.Tau * double.Round((was.V - now.V) / double.Tau);
            return du == 0 && dv == 0 ? trim : trim.Translated(du, dv);
        }

        // The motion of an edge whose curve is known without intersecting anything: both faces moved as one, or they are
        // tangent and the rail stays on both when it goes with one of them.
        private Vector3D? Rail(EdgeId edge)
        {
            if (rails.TryGetValue(edge, out var found)) return found;
            var (a, b) = sides[edge];
            Vector3D? rail = By(a) == By(b) ? By(a) : null;
            if (rail is null && smooth.Contains(edge))
            {
                var samples = Samples(edge, 9).ToArray();
                double Off(Vector3D t) => samples.Max(p => double.Max(after[a].DistanceAt(p + t), after[b].DistanceAt(p + t)));
                // A round that rolls along a curved neighbour takes the rail with it by yet another amount.
                var rolled = contacts[edge].Select(c => c.Moved(By(c.Round) - By(c.Other)) is { } q ? q + By(c.Other) - c.Point : (Vector3D?)null).ToArray();
                var third = rolled.Length > 0 && rolled[0] is { } one && rolled.All(r => r is { } v && (v - one).Length < 1e-6) ? new[] { one } : [];
                // A freeform patch ends at its rail and takes it along; a plane runs on past it and lets it slide.
                int Holds(FaceId f) => before[f].Surface.BSplineSurfaceWithKnots is not null ? 0 : before[f].Surface.Plane is null ? 1 : 2;
                var offers = new[] { a, b }.OrderBy(Holds).Select(By).Concat(third).Select(t => (By: t, Off: Off(t))).ToArray();
                var least = offers.Min(o => o.Off);
                rail = offers.Where(o => o.Off <= tolerance * .5 && o.Off <= (Holds(a) == 0 || Holds(b) == 0 ? double.Max(least + 1e-7, tolerance * .01) : least + 1e-7)).Select(o => (Vector3D?)o.By).FirstOrDefault()
                    ?? throw new ArgumentException($"{Name(a)} and {Name(b)} meet smoothly, and the line between them would change shape.");
            }
            return rails[edge] = rail;
        }

        private Point3D Place(VertexId vertex, Dictionary<VertexId, double> slack)
        {
            var at = points[vertex]; var around = spokes[vertex].SelectMany(e => new[] { sides[e].A, sides[e].B }).Distinct().ToArray();
            var gap = around.Max(f => before[f].DistanceAt(at));
            double Off(Point3D p) => around.Max(f => after[f].DistanceAt(p));
            var limit = double.Max(1e-7, double.Min(2 * gap + 1e-7, tolerance * .5));
            if (around.Select(By).Distinct().ToArray() is [var all]) { slack[vertex] = gap; return at + all; }
            Point3D? best = null; var least = double.PositiveInfinity;
            void Offer(Point3D? p) { if (p is { } q && Off(q) is var off && off < least) (best, least) = (q, off); }
            // On a tangent rail or a seam the surfaces alone do not fix the point along the edge; the edge's own curve does.
            var known = spokes[vertex].Where(e => smooth.Contains(e) || sides[e].A == sides[e].B).Concat(spokes[vertex]).Distinct().Where(e => Rail(e) is not null).ToArray();
            var tangent = known.Any(e => smooth.Contains(e) || sides[e].A == sides[e].B);
            // Where rails meet, the corner goes with the rails that moved together. Touching surfaces alone would only say so roughly.
            var loose = double.Max(limit, tolerance * .01);
            var votes = known.Where(smooth.Contains).GroupBy(e => Rail(e)!.Value).OrderByDescending(g => g.Count()).ThenBy(g => g.Key == Still).Select(g => at + g.Key).ToArray();
            foreach (var bound in new[] { limit, loose }) if (least > loose && votes.Where(p => Off(p) <= bound).Cast<Point3D?>().FirstOrDefault() is { } agreed) Offer(agreed);
            if (!tangent) Offer(SurfacePairCurve.Meet(around.Select(f => after[f]).ToArray(), at));
            foreach (var edge in known) if (least > loose) Offer(Along(edge, vertex, around));
            if (least > loose && tangent) Offer(SurfacePairCurve.Meet(around.Select(f => after[f]).ToArray(), at));
            if (best is not { } placed || least > double.Max(limit, tolerance * .5))
                throw new ArgumentException($"{string.Join(", ", around.Select(Name))} no longer meet in one corner after this move. If one of them is a chamfer on a moved face, move it too.");
            slack[vertex] = least;
            return placed;
        }

        private Point3D? Along(EdgeId edge, VertexId vertex, FaceId[] around)
        {
            var (curve, trim, sense) = Path(edge); var t = Rail(edge)!.Value;
            var others = around.Where(f => f != sides[edge].A && f != sides[edge].B).ToArray();
            var s = body.Topology.GetEdge(edge).StartVertexId == vertex == sense ? trim.Start : trim.End;
            if (others.Length == 0) return SurfacePairCurve.Evaluate(curve, s) + t;
            var h = double.Max(1e-7, (trim.End - trim.Start) * 1e-6); var spline = curve.BSpline3;
            double Clamp(double u) => spline is { } c ? double.Clamp(u, c.DomainStart, c.DomainEnd) : u;
            Point3D At(double u) => SurfacePairCurve.Evaluate(curve, Clamp(u)) + t;
            for (var i = 0; i < 60; i++)
            {
                var (gap, slope) = (0d, 0d); var p = At(s);
                foreach (var f in others)
                    if (after[f].TryAt(p, out var d, out var n) && (At(s + h) - At(s - h)).Dot(n) / (Clamp(s + h) - Clamp(s - h)) is var k && double.Abs(k) > double.Abs(slope)) (gap, slope) = (d, k);
                if (double.Abs(slope) < 1e-9) return null;
                var step = gap / slope; s = Clamp(s - step);
                if (double.Abs(gap) < 1e-11) break;
            }
            return At(s);
        }

        private SurfacePairCurve.Span Follow(EdgeId edge, VertexId first, VertexId last, Dictionary<VertexId, Point3D> placed, double slack, out Vector3D? carried)
        {
            var (curve, trim, _) = Path(edge); var (a, b) = sides[edge]; var (from, to) = (placed[first], placed[last]);
            var (oldFrom, oldTo) = (points[first], points[last]);
            carried = null;
            if (Rail(edge) is { } t)
            {
                carried = t;
                var moved = t == Still ? curve : Translate(curve, t);
                if (from == oldFrom + t && to == oldTo + t) return new(moved, trim);
                if (Cut(moved, trim, from, to, first == last) is { } cut) return new(moved, cut);
                carried = null;
                if (smooth.Contains(edge) || a == b) throw new ArgumentException($"The smooth edge between {Name(a)} and {Name(b)} would have to run past its end.");
            }
            Point3D Guide(double s) => SurfacePairCurve.Evaluate(curve, trim.Start + (trim.End - trim.Start) * s) + (from - oldFrom) * (1 - s) + (to - oldTo) * s;
            if (curve.Line3 is not null && (to - from).Dot(oldTo - oldFrom) <= 0) throw Vanishes();
            var span = SurfacePairCurve.Between(after[a], after[b], from, to, Guide, double.Min(slack * 1.5, tolerance * .5))
                ?? throw new ArgumentException($"{Name(a)} and {Name(b)} no longer meet in one clean edge after this move.");
            var (middle, old) = ((span.Interval.Start + span.Interval.End) / 2, (trim.Start + trim.End) / 2); var (h, k) = ((span.Interval.End - span.Interval.Start) * 1e-3, (trim.End - trim.Start) * 1e-3);
            if ((SurfacePairCurve.Evaluate(span.Curve, middle + h) - SurfacePairCurve.Evaluate(span.Curve, middle - h)).Dot(SurfacePairCurve.Evaluate(curve, old + k) - SurfacePairCurve.Evaluate(curve, old - k)) <= 0) throw Vanishes();
            return span;

            ArgumentException Vanishes() => new($"The edge between {Name(a)} and {Name(b)} would shrink to nothing. Use a smaller distance, or remove one of the two first.");

            // The same curve between its new ends, read near the old ones so that an arc keeps its turn.
            ParameterInterval? Cut(CurveGeometry c, ParameterInterval old, Point3D p, Point3D q, bool closed)
            {
                double? At(Point3D point, double near)
                {
                    double u;
                    if (c.Line3 is { } line) u = (point - line.Origin).Dot(line.Direction.ToVector());
                    else if (c.Circle3 is not null || c.Ellipse3 is not null) u = near + double.Ieee754Remainder(SurfacePairCurve.Angle(c, point) - near, double.Tau);
                    else if (c.Hyperbola3 is { } h) u = double.Asinh((point - h.Center).Dot(h.AxisV.ToVector()) / h.SemiAxisB);
                    else if (c.BSpline3 is { } spline)
                    {
                        u = near;
                        for (var i = 0; i < 40; i++) { var d = spline.EvaluateTangent(u); var step = (point - spline.Evaluate(u)).Dot(d) / d.Dot(d); u = double.Clamp(u + step, spline.DomainStart, spline.DomainEnd); if (double.Abs(step) < 1e-13) break; }
                    }
                    else return null;
                    return (SurfacePairCurve.Evaluate(c, u) - point).Length <= double.Max(1e-6, tolerance * .5) ? u : null;
                }
                if (At(p, old.Start) is not { } start || At(q, old.End) is not { } end) return null;
                if (closed) end = start + (old.End - old.Start);
                if (end - start <= (old.End - old.Start) * 1e-6 || c.Circle3 is not null && end - start > double.Tau + 1e-9) throw Vanishes();
                return new(start, end);
            }
        }

        // Local validity says each face is sound. This asks whether the faces still bound one solid: no moved or retrimmed
        // face may run through another, turn inside out or come closer than the clearance. What the part already had stays allowed.
        public void RequireEmbedded(BrepBody next, double clearance)
        {
            var box = points.Values.ToArray();
            var diagonal = new Vector3D(box.Max(p => p.X) - box.Min(p => p.X), box.Max(p => p.Y) - box.Min(p => p.Y), box.Max(p => p.Z) - box.Min(p => p.Z)).Length;
            var chord = double.Clamp(diagonal / 4000, .002, .1);
            var options = DisplayTessellationOptions.Default with { ChordTolerance = chord, AngularToleranceRadians = double.Pi / 18, MaximumSegments = 1024 };
            DisplayFaceMeshPatch[] Mesh(BrepBody b)
            {
                var mesh = BrepDisplayTessellator.Tessellate(b, options);
                return mesh.IsSuccess ? mesh.Value.FacePatches.Where(p => p.TriangleIndices.Count > 0).ToArray() : throw new ArgumentException("The moved solid could not be meshed to check it. " + mesh.Diagnostics[0].Message);
            }
            var patches = Mesh(next); var rays = new BrepMeshRays(patches);
            var volume = Volume(patches);
            var corners = body.Topology.Faces.ToDictionary(f => f.Id.Value, f => Edges(body, f).Select(body.Topology.GetEdge).SelectMany(e => new[] { e.StartVertexId, e.EndVertexId }).ToHashSet());
            var changed = Motion.Keys.Concat(Retrimmed).Select(f => f.Value).ToHashSet();
            var near = new Dictionary<int, HashSet<int>>();
            HashSet<int> Neighbours(int face) => near.TryGetValue(face, out var n) ? n : near[face] = corners.Where(c => c.Value.Overlaps(corners[face])).Select(c => c.Key).Append(face).ToHashSet();

            var (through, close) = Inspect(patches, null);
            if (through.Count > 0 || close.Count > 0)
            {
                var (oldThrough, oldClose) = Inspect(Mesh(body), [.. through, .. close]);
                through.ExceptWith(oldThrough); close.ExceptWith(oldClose);
            }
            foreach (var face in Motion.Keys.Concat(Retrimmed).Where(f => Tangled(next, f) && !Tangled(body, f)))
                throw new ArgumentException($"The move would carry one boundary of {Name(face)} across another. Use a smaller distance.");
            if (through.Count > 0) { var (a, b) = through.Min(); throw new ArgumentException($"The move would push {Name(new(a))} through {Name(new(b))}. Use a smaller distance."); }
            if (close.Count > 0) { var (a, b) = close.Min(); throw new ArgumentException(FormattableString.Invariant($"The move would leave less than {clearance:G6} mm between {Name(new(a))} and {Name(new(b))}. Use a smaller distance or a smaller clearance.")); }

            var probe = 2 * chord + 1e-3;
            var turned = patches.Where(p => changed.Contains(p.FaceId.Value) && InsideOut(p, rays, volume)).ToArray();
            if (turned.Length > 0)
            {
                var was = Mesh(body); var oldRays = new BrepMeshRays(was); var oldVolume = Volume(was);
                if (turned.FirstOrDefault(p => !InsideOut(was.Single(q => q.FaceId == p.FaceId), oldRays, oldVolume)) is { } face)
                    throw new ArgumentException($"The move would turn {Name(face.FaceId)} inside out. Use a smaller distance.");
            }

            static double Volume(DisplayFaceMeshPatch[] mesh) => mesh.Sum(p => Triangles(p).Sum(t => (t.A - Point3D.Origin).Dot((t.B - Point3D.Origin).Cross(t.C - Point3D.Origin))));
            bool InsideOut(DisplayFaceMeshPatch patch, BrepMeshRays tree, double signed)
            {
                var triangles = Triangles(patch).Where(t => (t.B - t.A).Cross(t.C - t.A).Length > probe * probe).ToArray();
                return triangles.Where((_, i) => i % (1 + triangles.Length / 24) == 0).Any(t =>
                {
                    var n = (t.B - t.A).Cross(t.C - t.A); n *= double.CopySign(1, signed) / n.Length;
                    var centre = t.A + ((t.B - t.A) + (t.C - t.A)) * (1 / 3d);
                    return !tree.Contains(centre - n * probe) && tree.Contains(centre + n * probe);
                });
            }

            (HashSet<(int, int)> Crossing, HashSet<(int, int)> Tight) Inspect(DisplayFaceMeshPatch[] mesh, HashSet<(int, int)>? only)
            {
                // Two faces can only have come together if one of them changed: what stayed is asked about the changed ones alone.
                var moving = mesh.Where(p => changed.Contains(p.FaceId.Value)).ToArray();
                var all = new BrepMeshRays(mesh); var some = new BrepMeshRays(moving);
                static (Point3D Min, Point3D Max) Extent(IEnumerable<Point3D> points) => (new(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)), new(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
                var (low, high) = Extent(moving.SelectMany(p => p.Positions));
                bool Near(Point3D a, Point3D b) => a.X <= high.X + clearance && b.X >= low.X - clearance && a.Y <= high.Y + clearance && b.Y >= low.Y - clearance && a.Z <= high.Z + clearance && b.Z >= low.Z - clearance;
                foreach (var patch in mesh) Neighbours(patch.FaceId.Value);
                var found = Execution.KernelParallel.Map(mesh, patch =>
                {
                    var face = patch.FaceId.Value; var mine = changed.Contains(face); var skip = near[face]; var tree = mine ? all : some;
                    var (crossing, tight) = (new HashSet<int>(), new HashSet<int>());
                    if (only is not null && !only.Any(p => p.Item1 == face || p.Item2 == face)) return (face, crossing, tight);
                    if (!mine && Extent(patch.Positions) is var box && !Near(box.Min, box.Max)) return (face, crossing, tight);
                    var seen = new HashSet<(int, int)>();
                    for (var i = 0; i < patch.TriangleIndices.Count; i += 3)
                        for (var j = 0; j < 3; j++)
                        {
                            var (a, b) = (patch.TriangleIndices[i + j], patch.TriangleIndices[i + (j + 1) % 3]);
                            if (seen.Add((int.Min(a, b), int.Max(a, b)))) crossing.UnionWith(tree.Pierced(patch.Positions[a], patch.Positions[b], f => skip.Contains(f) || crossing.Contains(f)));
                        }
                    if (clearance > 2 * chord) foreach (var p in patch.Positions)
                        if (tree.Closest(p, f => skip.Contains(f) || tight.Contains(f), clearance - 2 * chord) is { } hit) tight.Add(hit.Face);
                    return (face, crossing, tight);
                });
                static HashSet<(int, int)> Pairs(IEnumerable<(int Face, HashSet<int> With)> of) => of.SelectMany(p => p.With.Select(o => (int.Min(p.Face, o), int.Max(p.Face, o)))).ToHashSet();
                return (Pairs(found.Select(f => (f.face, f.crossing))), Pairs(found.Select(f => (f.face, f.tight))));
            }
            static IEnumerable<(Point3D A, Point3D B, Point3D C)> Triangles(DisplayFaceMeshPatch p)
            {
                for (var i = 0; i < p.TriangleIndices.Count; i += 3) yield return (p.Positions[p.TriangleIndices[i]], p.Positions[p.TriangleIndices[i + 1]], p.Positions[p.TriangleIndices[i + 2]]);
            }
        }

        // Two boundaries of one face that cross, or an opening that has left the face it was in. Both can happen with every
        // edge sound and no face pierced: a rib slid past the end of the plate it stands on.
        private static bool Tangled(BrepBody b, FaceId id)
        {
            var surface = Surface(b, id); var turnU = surface.Plane is null && surface.BSplineSurfaceWithKnots is null; var turnV = surface.Torus is not null;
            const int steps = 24;
            var loops = b.Topology.GetFace(id).LoopIds.Select(loop => (Loop: loop, Edges: b.Topology.GetLoop(loop).CoedgeIds.Where(c => b.Bindings.TryGetPcurveBinding(c, out _)).Select(c =>
            {
                var trim = b.Bindings.GetPcurveBinding(c).Pcurve; var flat = trim.Kind == PcurveGeometryKind.Line;
                return Enumerable.Range(0, flat ? 2 : steps + 1).Select(i => trim.Evaluate(trim.Domain.Start + (trim.Domain.End - trim.Domain.Start) * i / (flat ? 1 : steps))).ToArray();
            }).ToArray())).ToArray();
            var edges = loops.SelectMany(l => l.Edges).ToArray();
            for (var i = 0; i < edges.Length; i++)
                for (var j = 0; j < i; j++)
                    foreach (var du in turnU ? new[] { -double.Tau, 0, double.Tau } : [0d])
                        foreach (var dv in turnV ? new[] { -double.Tau, 0, double.Tau } : [0d])
                            if (Cross(edges[i], edges[j], du, dv)) return true;
            if (surface.Plane is null || loops.Length < 2) return false;
            var outer = loops.Single(l => b.Bindings.GetFaceBoundaryRoleBinding(l.Loop).Role == FaceBoundaryRole.Outer);
            return loops.Any(l => l.Loop != outer.Loop && l.Edges.Length > 0 && !Holds(outer.Edges, l.Edges[0][0]));

            static bool Holds(SurfaceParameterPoint[][] ring, SurfaceParameterPoint p) => ring.SelectMany(e => e.Zip(e.Skip(1)))
                .Count(s => s.First.V > p.V != s.Second.V > p.V && p.U < s.First.U + (p.V - s.First.V) / (s.Second.V - s.First.V) * (s.Second.U - s.First.U)) % 2 == 1;

            static bool Cross(SurfaceParameterPoint[] a, SurfaceParameterPoint[] b, double du, double dv)
            {
                if (a.Max(p => p.U) < b.Min(p => p.U) + du || b.Max(p => p.U) + du < a.Min(p => p.U) || a.Max(p => p.V) < b.Min(p => p.V) + dv || b.Max(p => p.V) + dv < a.Min(p => p.V)) return false;
                for (var i = 1; i < a.Length; i++)
                    for (var j = 1; j < b.Length; j++)
                    {
                        var (px, py, qx, qy) = (a[i].U - a[i - 1].U, a[i].V - a[i - 1].V, b[j].U - b[j - 1].U, b[j].V - b[j - 1].V);
                        var det = px * qy - py * qx; if (double.Abs(det) < 1e-9 * double.Hypot(px, py) * double.Hypot(qx, qy)) continue;
                        var (x, y) = (b[j - 1].U + du - a[i - 1].U, b[j - 1].V + dv - a[i - 1].V);
                        var (s, t) = ((x * qy - y * qx) / det, (x * py - y * px) / det);
                        if (s is > 1e-3 and < 1 - 1e-3 && t is > 1e-3 and < 1 - 1e-3) return true;
                    }
                return false;
            }
        }

        private static CurveGeometry Recovered(BSpline3Curve c, SplineRecoveryProvenance? from) => from is null ? CurveGeometry.FromBSpline(c) : CurveGeometry.FromRecoveredBSpline(c, from);
        private static SurfaceGeometry Recovered(BSplineSurfaceWithKnots s, SplineRecoveryProvenance? from) =>
            from is null ? SurfaceGeometry.FromBSplineSurfaceWithKnots(s) : SurfaceGeometry.FromRecoveredBSplineSurfaceWithKnots(s, from);

        private static CurveGeometry Translate(CurveGeometry curve, Vector3D t) =>
            curve.Line3 is { } l ? CurveGeometry.FromLine(new(l.Origin + t, l.Direction))
            : curve.Circle3 is { } c ? CurveGeometry.FromCircle(new(c.Center + t, c.Normal, c.Radius, c.XAxis))
            : curve.Ellipse3 is { } e ? CurveGeometry.FromEllipse(new(e.Center + t, e.Normal, e.MajorRadius, e.MinorRadius, e.XAxis))
            : curve.Hyperbola3 is { } h ? CurveGeometry.FromHyperbola(new(h.Center + t, h.PlaneNormal, h.AxisU, h.SemiAxisA, h.SemiAxisB, h.Branch))
            : curve.BSpline3 is { } s ? Recovered(new BSpline3Curve(s.Degree, s.ControlPoints.Select(p => p + t).ToArray(), s.KnotMultiplicities, s.KnotValues, s.CurveForm, s.ClosedCurve, s.SelfIntersect, s.KnotSpec), curve.RecoveryProvenance)
            : throw new ArgumentException($"A {curve.Kind} edge cannot be moved.");

        private static SurfaceGeometry Translate(SurfaceGeometry surface, Vector3D t) =>
            surface.Plane is { } p ? SurfaceGeometry.FromPlane(new(p.Origin + t, p.Normal, p.UAxis))
            : surface.Cylinder is { } c ? SurfaceGeometry.FromCylinder(new(c.Origin + t, c.Axis, c.Radius, c.XAxis))
            : surface.Cone is { } k ? SurfaceGeometry.FromCone(new(k.PlacementOrigin + t, k.Axis, k.PlacementRadius, k.SemiAngleRadians, k.ReferenceAxis))
            : surface.Sphere is { } s ? SurfaceGeometry.FromSphere(new(s.Center + t, s.Axis, s.Radius, s.XAxis))
            : surface.Torus is { } o ? SurfaceGeometry.FromTorus(new(o.Center + t, o.Axis, o.MajorRadius, o.MinorRadius, o.XAxis))
            : surface.BSplineSurfaceWithKnots is { } b ? Recovered(new BSplineSurfaceWithKnots(b.DegreeU, b.DegreeV, b.ControlPoints.Select(r => (IReadOnlyList<Point3D>)r.Select(q => q + t).ToArray()).ToArray(),
                b.SurfaceForm, b.UClosed, b.VClosed, b.SelfIntersect, b.KnotMultiplicitiesU, b.KnotMultiplicitiesV, b.KnotValuesU, b.KnotValuesV, b.KnotSpec, b.Weights), surface.RecoveryProvenance)
            : throw new ArgumentException($"A {surface.Kind} face cannot be moved.");
    }
}
