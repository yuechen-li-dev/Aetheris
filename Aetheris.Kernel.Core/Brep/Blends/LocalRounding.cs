using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Blends;

/// <summary>
/// Every edge rounded by a rolling ball of one radius, built locally on the body's own face graph. For a radius
/// small against the body the topology is kept: each face stays on its surface and is trimmed back to where the
/// ball touches it, each edge becomes the tube around the ball centre's path (a cylinder around a line, a torus
/// around a circle) and each three-edge corner a piece of the ball. Across a convex edge the ball is inside the
/// material and cuts it away; across a concave edge it is outside and fills the corner (the same tube, facing its
/// axis). The ball centre is where the faces moved by the radius meet, so nothing here is approximated.
///
/// Admits faces on planes, cylinders and cones; line edges between faces that share the line's direction (planes
/// along it, cylinders around it); circle edges between faces that share the circle's axis; corners where three
/// edges of one kind meet; seams of periodic faces. The input's loop and face orientations are not trusted: both are
/// computed from the geometry. Refuses the rest by name, and a radius too large for the body (the ball reaching a
/// face beyond its two) as such.
///
/// A face may be used up exactly: the crest of a rib rounded at half its width, a round boss at its own radius. Its
/// trimmed outline then has no area; its edges have shrunk to points or lie on one another in pairs. The face goes,
/// and the strips on either side share those edges (<see cref="Collapses"/>). A riser shorter than the radius goes
/// too: the strip is the one it would have on a taller riser, cut off by the floor the riser stands on
/// (<see cref="Overruns"/>).
/// </summary>
internal static partial class LocalRounding
{
    internal sealed record Refusal(string Code, string Message)
    {
        /// <summary>The selected edges that would not fit, where the construction knows them.</summary>
        public IReadOnlyList<EdgeId> Edges { get; init; } = [];
    }

    internal sealed class Outcome
    {
        public BrepBody? Body { get; init; }
        public Refusal? Refusal { get; init; }
        /// <summary>The input's faces the rounding used up whole.</summary>
        public IReadOnlyList<UsedFace> Consumed { get; init; } = [];
        /// <summary>Planar faces of the input the rounding left only a sliver of.</summary>
        public IReadOnlyList<Sliver> Slivers { get; init; } = [];
    }

    /// <summary>A face used up by the strip along one of its edges, a point of it, and the radius below which it survives.</summary>
    internal sealed record UsedFace(FaceId Face, EdgeId Edge, SurfaceGeometry Surface, Point3D On, double SurvivesBelow);

    /// <summary>A face left only <paramref name="Width"/> wide beside the strip along one of its edges.</summary>
    internal sealed record Sliver(FaceId Face, EdgeId Edge, SurfaceGeometry Surface, Point3D On, double Width);

    internal const double SliverWidth = 0.1;

    private const double Turn = 2 * double.Pi;

    /// <summary>One face's surface and its outward side, as a distance function.</summary>
    private sealed class Support(FaceId face, SurfaceGeometry surface, double sense)
    {
        public FaceId Face { get; } = face;
        public double Sense { get; set; } = sense;
        public SurfaceGeometry Surface { get; } = surface;
        public SurfaceGeometryKind Kind => Surface.Kind;

        public Point3D Foot(Point3D x)
        {
            switch (Kind)
            {
                case SurfaceGeometryKind.Plane:
                {
                    var p = Surface.Plane!.Value; var n = p.Normal.ToVector();
                    return x - n * n.Dot(x - p.Origin);
                }
                case SurfaceGeometryKind.Cylinder:
                {
                    var c = Surface.Cylinder!.Value; var a = c.Axis.ToVector(); var q = x - c.Origin; var h = q.Dot(a);
                    return c.Origin + a * h + Radial(q, a, c.XAxis.ToVector()) * c.Radius;
                }
                case SurfaceGeometryKind.Sphere:
                {
                    var c = Surface.Sphere!.Value; var q = x - c.Center;
                    return c.Center + (q.Length > 1e-14 ? q * (c.Radius / q.Length) : c.XAxis.ToVector() * c.Radius);
                }
                case SurfaceGeometryKind.Torus:
                {
                    var t = Surface.Torus!.Value; var tube = Tube(t, x); var q = x - tube;
                    return tube + (q.Length > 1e-14 ? q * (t.MinorRadius / q.Length) : t.Axis.ToVector() * t.MinorRadius);
                }
                default:
                {
                    var k = Surface.Cone!.Value; var a = k.Axis.ToVector(); var q = x - k.Apex; var h = q.Dot(a);
                    var (s, co) = (double.Sin(k.SemiAngleRadians), double.Cos(k.SemiAngleRadians));
                    var along = double.Max(0, (q - a * h).Length * s + h * co);
                    return k.Apex + (Radial(q, a, k.XAxis()) * s + a * co) * along;
                }
            }
        }

        /// <summary>Unit outward normal of the body at the foot of the point.</summary>
        public Vector3D Outward(Point3D x)
        {
            Vector3D n;
            switch (Kind)
            {
                case SurfaceGeometryKind.Plane: n = Surface.Plane!.Value.Normal.ToVector(); break;
                case SurfaceGeometryKind.Cylinder:
                {
                    var c = Surface.Cylinder!.Value;
                    n = Radial(x - c.Origin, c.Axis.ToVector(), c.XAxis.ToVector()); break;
                }
                case SurfaceGeometryKind.Sphere: n = Unit(Foot(x) - Surface.Sphere!.Value.Center); break;
                case SurfaceGeometryKind.Torus: n = Unit(Foot(x) - Tube(Surface.Torus!.Value, x)); break;
                default:
                {
                    var k = Surface.Cone!.Value; var a = k.Axis.ToVector();
                    n = Radial(x - k.Apex, a, k.XAxis()) - a * double.Tan(k.SemiAngleRadians);
                    n *= 1 / n.Length; break;
                }
            }
            return n * Sense;
        }

        /// <summary>Signed distance to the surface, positive on the material side.</summary>
        public double Inside(Point3D x) { var f = Foot(x); return -Outward(x).Dot(x - f); }

        /// <summary>The nearest point of the torus's tube circle.</summary>
        private static Point3D Tube(TorusSurface t, Point3D x)
        {
            var a = t.Axis.ToVector(); var r = Radial(x - t.Center, a, t.XAxis.ToVector());
            return t.Center + r * t.MajorRadius;
        }

        private static Vector3D Radial(Vector3D q, Vector3D axis, Vector3D fallback)
        {
            var r = q - axis * q.Dot(axis);
            return r.Length > 1e-14 ? r * (1 / r.Length) : fallback;
        }
    }

    /// <summary>An edge's shape from its start to its end: a segment, an arc about a normal (right-handed), a
    /// trim of a quarter ellipse about <see cref="Mitre"/> (a mitre between two strips), or
    /// an exact cylinder intersection over its whole domain (<see cref="Certified"/>: a strip cut off by a wall).</summary>
    private sealed record Shape(Point3D Start, Point3D End, Point3D? Center, Vector3D Normal, double Sweep, Point3D? Mitre = null,
        QualifiedCylinderIntersectionRepresentation? Certified = null, Vector3D? MitreAxis = null, Traced? Curve = null)
    {
        public bool Arc => Center is not null;

        public Point3D At(double t) => Curve is { } traced ? traced.At(t) : Certified is { } c
            ? c.Authority.Evaluate(c.Authority.Domain.Start + (c.Authority.Domain.End - c.Authority.Domain.Start) * t)
            : Mitre is { } m
            ? m + (Start - m) * double.Cos(t * Sweep) + (MitreAxis ?? (End - m)) * double.Sin(t * Sweep)
            : !Arc ? Start + (End - Start) * t : Rotate(Start, Center!.Value, Normal, Sweep * t);

        public Vector3D Tangent(Point3D p) => Curve is { } traced ? Unit(traced.At(0.5 + 1e-6) - traced.At(0.5 - 1e-6)) : !Arc ? Unit(End - Start) : Unit(Normal.Cross(p - Center!.Value));

        public IEnumerable<Point3D> Points(int arcSegments) =>
            Arc || Mitre is not null || Certified is not null || Curve is not null ? Enumerable.Range(0, arcSegments + 1).Select(i => At(i / (double)arcSegments)) : [Start, End];
    }

    /// <summary>Any other curve over an interval, walked from <paramref name="From"/> to <paramref name="To"/>.</summary>
    private sealed record Traced(CurveGeometry Geometry, double From, double To)
    {
        public Point3D At(double t) => BrepPcurveValidator.Evaluate(Geometry, From + (To - From) * t) ?? throw new Degenerate();
    }

    /// <summary>Which edges a pass rounds: every sharp edge, or only the concave ones (the first pass where convex
    /// and concave edges meet at a corner: fillets before rounds).</summary>
    internal enum Pass { All, ConcaveOnly, Selected }

    /// <summary>A sharp edge offered to a selective rounding: its midpoint, a point just inside each of its two faces
    /// with that face's surface, and whether it is concave.</summary>
    internal sealed record EdgeQuery(EdgeId Edge, Point3D Midpoint, Point3D InsideA, SurfaceGeometry SurfaceA, Point3D InsideB, SurfaceGeometry SurfaceB, bool Concave);

    internal const string MixedCode = "uniform-rounding-mixed-vertex-unsupported";

    /// <summary>A sharp edge to round: its two faces (A walks it forward), its shape and side.</summary>
    private sealed class Sharp
    {
        public required Edge Edge { get; init; }
        public required Shape Shape { get; init; }
        public required Support A { get; set; }
        public required Support B { get; set; }
        public bool Closed => Edge.StartVertexId == Edge.EndVertexId;
        // +1 across a convex edge (the ball inside the material, cutting it away), -1 across a concave one (the ball
        // outside, filling the corner).
        public required double Side { get; init; }
        // The ball's radius along this edge.
        public required double Radius { get; init; }
        // A flat 45 degree strip between the ball's two contacts instead of the ball's own surface: a chamfer.
        public bool Flat { get; init; }
        // Closed circles: the ball centre at the seam's meridian.
        public Point3D Centre { get; set; }
    }

    private enum VertexKind { Untouched, Corner, End, Junction, Mitre, Wall, Split }

    /// <summary>What becomes of a vertex: kept; a piece of the ball where three rounded edges meet; the end of a
    /// rounded edge's strip on the face across it (the two other edges kept); or two rounded edges whose strips
    /// run on into each other where their faces meet tangentially; or two rounded edges on one face mitred where the
    /// kept edge between their other faces stands square to it. One ball centre each.</summary>
    private sealed class Plan
    {
        public required VertexKind Kind { get; init; }
        public Point3D Centre { get; init; }
        // Corner: its three faces. End: the strip's two faces, then the face it ends on. Junction: the common face,
        // then the two tangent faces.
        public FaceId[] Faces { get; init; } = [];
        public EdgeId[] Rounded { get; init; } = [];
        public double Side { get; init; }
        // Mitre or tangent junction: where the kept edge leaves the strips.
        public Point3D Touch { get; init; }
        public double Radius { get; init; }
        // Wall: the strip's floor contact where the wall cuts it off (Touch is its wall contact), and the exact
        // curve along which the wall cuts the strip.
        public Point3D Reach { get; init; }
        public FaceId Floor { get; init; }
        public QualifiedCylinderIntersectionRepresentation? Cut { get; init; }
        // End on a face standing at a slant, or past a short edge onto the faces beyond: what the strip ends on.
        public SlantEnd? Slant { get; init; }
        // Mitre or end: the refusal it is unless the strip runs past its riser or uses it up exactly.
        public Outcome? Past { get; init; }
        // Mitre between walls that lean, or one of them round: its seam, and where each strip ends.
        public Skew? Skew { get; init; }
        public EdgeId Kept { get; init; }
    }

    /// <summary>
    /// The end of a straight strip that is not one circular arc. The strip is cut by the plane of each of
    /// <paramref name="Pieces"/> in turn, from the contact on its first face to the one on its second; each piece names the
    /// vertex where the face's loop is opened for it. <paramref name="Points"/> are the corners between the pieces, the
    /// two contacts first and last. Edges shorter than the strip is wide there are <paramref name="Dropped"/>;
    /// <paramref name="Moved"/> says at which corner the edges from their far ends now start. <paramref name="Lands"/> is a
    /// riser shorter than the strip, whose contact is where the plane beyond it cuts the strip off.
    /// </summary>
    private sealed record SlantEnd(IReadOnlyList<(FaceId Face, VertexId Vertex)> Pieces, IReadOnlyList<Point3D> Points,
        IReadOnlyList<EdgeId> Dropped, IReadOnlyDictionary<(EdgeId Edge, VertexId Vertex), int> Moved, FaceId? Lands = null);

    /// <summary>Every sharp edge rounded, in one pass, or in two where convex and concave edges meet at a corner:
    /// the concave edges filled first, then everything that is still sharp rounded (on a body this construction
    /// built, so its orientation is trusted).</summary>
    internal static Outcome RoundAll(BrepBody body, double radius)
    {
        var outcome = Round(body, radius, Pass.All, trusted: false);
        if (outcome.Refusal?.Code != MixedCode || outcome.Refusal.Message.Contains("two concave", StringComparison.Ordinal)) return outcome;
        var filled = Round(body, radius, Pass.ConcaveOnly, trusted: false);
        return filled.Body is null ? filled : Round(filled.Body, radius, Pass.All, trusted: true);
    }

    internal static Outcome Round(BrepBody body, double radius, Pass pass = Pass.All, bool trusted = false, Func<EdgeQuery, double?>? select = null,
        double? sourceRound = null, Func<EdgeId, bool>? flat = null, bool consume = false)
    {
        if (pass == Pass.Selected && select is null) throw new ArgumentNullException(nameof(select));
        var topology = body.Topology;
        var points = VertexPoints(body);
        if (points.Count != topology.Vertices.Count())
            return Refuse("uniform-rounding-edge-unsupported", "some vertices of the body have no position");
        var extent = points.Values.Max(p => (p - Point3D.Origin).Length);
        var tol = double.Max(1e-9, (extent + 1) * 1e-10) * 1e2;
        if (pass != Pass.Selected && radius <= 1e3 * tol) return Refuse("uniform-rounding-radius-invalid", $"radius {radius:G6} mm is below the construction tolerance");

        // Faces: supports with their outward side. A body this construction built may carry its own blends.
        // A selective rounding leaves any other face as it is: it only has to stay clear of it.
        var supports = new Dictionary<FaceId, Support>(); var inert = new HashSet<FaceId>(); var verbatim = new HashSet<EdgeId>();
        foreach (var face in topology.Faces.OrderBy(f => f.Id.Value))
        {
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var surface) || surface is null
                || surface.Kind is not (SurfaceGeometryKind.Plane or SurfaceGeometryKind.Cylinder or SurfaceGeometryKind.Cone) && !(trusted && surface.Kind is SurfaceGeometryKind.Sphere or SurfaceGeometryKind.Torus))
            {
                if (pass != Pass.Selected || surface is null || face.LoopIds.Any(l => topology.GetLoop(l).CoedgeIds.Count == 0)) return Refuse("uniform-rounding-curved-face-unsupported", $"rounding every edge supports faces on planes, cylinders and cones for now; face {face.Id.Value} is {surface?.Kind.ToString() ?? "unbound"}");
                inert.Add(face.Id);
            }
            body.Bindings.TryGetFaceBinding(face.Id, out var binding);
            supports.Add(face.Id, new Support(face.Id, surface, binding.Orientation.IsAlignedWithSurface ? 1 : -1));
        }
        var faceOfLoop = topology.Faces.SelectMany(f => f.LoopIds.Select(l => (l, f.Id))).ToDictionary(x => x.l, x => x.Id);
        // Feature edits can retain superseded loop records. The faces own the current coedge uses.
        var uses = faceOfLoop.Keys.SelectMany(id => topology.GetLoop(id).CoedgeIds)
            .Select(topology.GetCoedge).GroupBy(c => c.EdgeId).ToDictionary(g => g.Key, g => g.ToArray());

        // Edges: shapes, seams (one face on both sides) and pairs of faces.
        var shapes = new Dictionary<EdgeId, Shape>();
        var seams = new Dictionary<EdgeId, FaceId>();
        var pairs = new Dictionary<EdgeId, (FaceId F0, FaceId F1)>(); var borders = new Dictionary<EdgeId, (FaceId F0, FaceId F1)>();
        foreach (var edge in topology.Edges.OrderBy(e => e.Id.Value))
        {
            if (!uses.TryGetValue(edge.Id, out var pair) || pair.Length != 2)
                return Refuse("uniform-rounding-edge-unsupported", $"edge {edge.Id.Value} is not shared by exactly two faces");
            var (f0, f1) = (faceOfLoop[pair[0].LoopId], faceOfLoop[pair[1].LoopId]);
            var shape = ShapeOf(body, edge, points);
            if (shape is null && pass == Pass.Selected) { shape = TracedShape(body, edge, points, tol); if (shape is not null) verbatim.Add(edge.Id); }
            if (shape is null)
                return Refuse("uniform-rounding-edge-unsupported", $"edge {edge.Id.Value} has no line or circle geometry this rounding can follow");
            shapes.Add(edge.Id, shape);
            if (inert.Contains(f0) || inert.Contains(f1)) { verbatim.Add(edge.Id); if (f0 != f1) borders.Add(edge.Id, (f0, f1)); continue; }
            if (f0 == f1)
            {
                if (!trusted && (shape.Arc || supports[f0].Kind == SurfaceGeometryKind.Plane))
                    return Refuse("uniform-rounding-edge-unsupported", $"edge {edge.Id.Value} has face {f0.Value} on both sides and is not the seam of a cylinder or cone");
                seams.Add(edge.Id, f0); continue;
            }
            pairs.Add(edge.Id, (f0, f1));
        }
        var boundaries = topology.Faces.ToDictionary(f => f.Id, f => f.LoopIds.SelectMany(l => topology.GetLoop(l).CoedgeIds.Select(c => topology.GetCoedge(c).EdgeId)).Distinct().Select(e => shapes[e]).ToArray());

        // Orientation: every edge of a face walked with the face's interior on its left about the outward normal.
        // A body from elsewhere is not trusted for it (its loops' senses are not even consistent within one loop,
        // and a revolved body's cap can be bound facing into its material): outward sides by ray parity from just
        // off each face, each edge's direction by stepping off it into the face. Seams are walked both ways.
        var oriented = new Dictionary<FaceId, List<List<(EdgeId Edge, bool Reversed)>>>();
        if (trusted)
        {
            foreach (var face in topology.Faces)
                oriented.Add(face.Id, face.LoopIds.Select(l => topology.GetLoop(l).CoedgeIds.Select(topology.GetCoedge).Select(c => (c.EdgeId, c.IsReversed)).ToList()).ToList());
        }
        else
        {
            var span = 1e-6 * (extent + 1);
            // The ray would have to cross every face: beside a face it cannot, the binding's own side is taken. Faces that
            // then disagree across an edge are refused below.
            foreach (var face in topology.Faces.Where(_ => inert.Count == 0 && verbatim.Count == 0).OrderBy(f => f.Id.Value))
            {
                var support = supports[face.Id];
                var edge = face.LoopIds.SelectMany(l => topology.GetLoop(l).CoedgeIds.Select(c => topology.GetCoedge(c).EdgeId)).FirstOrDefault(e => !seams.ContainsKey(e));
                var shape = shapes[edge]; var p = shape.At(0.5); var t = shape.Tangent(p);
                var w = Unit(support.Outward(p).Cross(t));
                var onFace = new[] { support.Foot(p + w * span * 1e3), support.Foot(p - w * span * 1e3) }.Where(q => InsideFace(support, boundaries[face.Id], q)).ToArray();
                if (onFace.Length != 1) return Refuse("uniform-rounding-edge-unsupported", $"could not find the inside of face {face.Id.Value}");
                var normal = support.Outward(onFace[0]) * support.Sense; // the surface's own normal there
                var outside = !Inside(supports.Values, boundaries, onFace[0] + normal * (span * 1e2));
                var inside = Inside(supports.Values, boundaries, onFace[0] - normal * (span * 1e2));
                if (outside != inside) return Refuse("uniform-rounding-edge-unsupported", $"could not tell which side of face {face.Id.Value} the material is on");
                support.Sense = outside ? 1 : -1;
            }
            foreach (var face in topology.Faces.Where(f => !inert.Contains(f.Id)).OrderBy(f => f.Id.Value))
            {
                var support = supports[face.Id];
                var loops = new List<List<(EdgeId, bool)>>();
                foreach (var loopId in face.LoopIds)
                {
                    var loop = new List<(EdgeId, bool)>();
                    foreach (var edge in topology.GetLoop(loopId).CoedgeIds.Select(c => topology.GetCoedge(c).EdgeId).Distinct())
                    {
                        if (seams.ContainsKey(edge)) { loop.Add((edge, false)); loop.Add((edge, true)); continue; }
                        if (shapes[edge].Curve is not null) { loop.Add((edge, AsBound(face, loopId, edge))); continue; }
                        var shape = shapes[edge]; var p = shape.At(0.5); var t = shape.Tangent(p);
                        var w = Unit(support.Outward(p).Cross(t));
                        var (left, right) = (InsideFace(support, boundaries[face.Id], support.Foot(p + w * span)), InsideFace(support, boundaries[face.Id], support.Foot(p - w * span)));
                        if (left == right)
                            return Refuse("uniform-rounding-edge-unsupported", $"could not tell which side of edge {edge.Value} face {face.Id.Value} lies on");
                        loop.Add((edge, !left));
                    }
                    loops.Add(loop);
                }
                oriented.Add(face.Id, loops);
            }
        }

        // An edge on a general curve runs with its loop: the way the loop is stored, or against it where a line or circle
        // of the loop does.
        bool AsBound(Face face, LoopId loopId, EdgeId edge)
        {
            var uses = topology.GetLoop(loopId).CoedgeIds.Select(topology.GetCoedge).ToArray(); var support = supports[face.Id];
            var stored = uses.First(c => c.EdgeId == edge).IsReversed; var step = 1e-6 * (extent + 1);
            foreach (var use in uses.Where(c => shapes[c.EdgeId].Curve is null && !seams.ContainsKey(c.EdgeId)))
            {
                var shape = shapes[use.EdgeId]; var p = shape.At(0.5); var w = Unit(support.Outward(p).Cross(shape.Tangent(p)));
                var left = InsideFace(support, boundaries[face.Id], support.Foot(p + w * step));
                if (left != InsideFace(support, boundaries[face.Id], support.Foot(p - w * step))) return stored ^ use.IsReversed ^ !left;
            }
            if (support.Surface.Plane is not { } plane) return stored;
            var n = support.Outward(plane.Origin); var area = 0d;
            foreach (var use in uses)
            {
                var pts = shapes[use.EdgeId].Points(48).ToArray();
                for (var i = 0; i + 1 < pts.Length; i++) area += (pts[i] - plane.Origin).Cross(pts[i + 1] - plane.Origin).Dot(n) * (use.IsReversed ? -1 : 1);
            }
            var outer = !body.Bindings.TryGetFaceBoundaryRoleBinding(loopId, out var role) || role.Role == FaceBoundaryRole.Outer;
            return stored ^ (area > 0 != outer);
        }

        // Edges between two faces: tangent ones are kept; sharp ones have a side (A walks the edge forward, and across
        // a convex edge B's interior, left of B's direction about its outward normal, lies behind A's tangent plane).
        var sharp = new Dictionary<EdgeId, Sharp>();
        var kept = new Dictionary<EdgeId, (FaceId F0, FaceId F1, double Side)>(); // side 0: tangent
        var split = new List<EdgeId>();
        foreach (var (edge, (f0, f1)) in borders) kept.Add(edge, (f0, f1, 1));
        foreach (var (edgeId, (f0, f1)) in pairs)
        {
            var edge = topology.GetEdge(edgeId); var shape = shapes[edgeId];
            var on0 = oriented[f0].SelectMany(l => l).Where(u => u.Edge == edgeId).ToArray();
            var on1 = oriented[f1].SelectMany(l => l).Where(u => u.Edge == edgeId).ToArray();
            if (on0.Length != 1 || on1.Length != 1 || on0[0].Reversed == on1[0].Reversed)
                return Refuse("uniform-rounding-edge-unsupported", $"faces {f0.Value} and {f1.Value} do not walk edge {edgeId.Value} in opposite directions once oriented");
            var (a, b) = on0[0].Reversed ? (supports[f1], supports[f0]) : (supports[f0], supports[f1]);
            var p = shape.At(0.5);
            var (na, nb) = (a.Outward(p), b.Outward(p));
            if (na.Cross(nb).Length < 1e-7 && na.Dot(nb) > 0)
            {
                // A selective rounding merges a face split in two on one plane (some constructions cut a wall where
                // another operation's outline meets it) back into one face: the edge between them is not an edge of
                // the part, and a strip ending there must see the whole wall.
                if (pass == Pass.Selected && a.Kind == SurfaceGeometryKind.Plane && b.Kind == SurfaceGeometryKind.Plane) { split.Add(edgeId); verbatim.Remove(edgeId); continue; }
                if (pass == Pass.Selected) { kept.Add(edgeId, (f0, f1, 0)); continue; }
                // Two faces on one plane: one face split in two (some constructions leave a wall cut at a pocket's
                // depth). The edge between them is not an edge of the part.
                if (a.Kind == SurfaceGeometryKind.Plane && b.Kind == SurfaceGeometryKind.Plane)
                    return Refuse("uniform-rounding-split-face-unsupported", $"faces {f0.Value} and {f1.Value} lie on one plane and meet at edge {edgeId.Value}: the body has a face split in two, and rounding every edge needs each face whole for now");
                kept.Add(edgeId, (f0, f1, 0)); continue;
            }
            var side = na.Dot(nb.Cross(shape.Tangent(p) * -1)) < 0 ? 1d : -1d;
            if (pass == Pass.ConcaveOnly && side > 0) { kept.Add(edgeId, (f0, f1, side)); continue; }
            if (pass == Pass.Selected)
            {
                // Interiors lie left of each face's walking direction about its outward normal: A walks the edge forward.
                var t = shape.Tangent(p); var step = 1e-4 * (extent + 1);
                var query = new EdgeQuery(edgeId, p, a.Foot(p + Unit(na.Cross(t)) * step), a.Surface, b.Foot(p + Unit(nb.Cross(t * -1)) * step), b.Surface, side < 0);
                if (select!(query) is not { } chosen) { kept.Add(edgeId, (f0, f1, side)); continue; }
                if (shape.Curve is { } general) return Refuse("uniform-rounding-edge-unsupported", $"edge {edgeId.Value} is a {general.Geometry.Kind}; the ball's path along it is not a line or a circle");
                if (chosen <= 1e3 * tol) return Refuse("uniform-rounding-radius-invalid", $"radius {chosen:G6} mm is below the construction tolerance");
                if (!Shares(a, shape, tol) || !Shares(b, shape, tol))
                    return Refuse("uniform-rounding-edge-unsupported", $"edge {edgeId.Value} {(shape.Arc ? "is a circle" : "is a line")} between a {Article(a.Kind)} and a {Article(b.Kind)} face that do not run along it, so the ball's path along it is not a line or a circle");
                sharp.Add(edgeId, new Sharp { Edge = edge, Shape = shape, A = a, B = b, Side = side, Radius = chosen, Flat = flat?.Invoke(edgeId) == true });
                continue;
            }
            if (!Shares(a, shape, tol) || !Shares(b, shape, tol))
                return Refuse("uniform-rounding-edge-unsupported", $"rounding every edge needs each edge's faces to run along its line or around its circle's axis: edge {edgeId.Value} {(shape.Arc ? "is a circle" : "is a line")} between a {Article(a.Kind)} and a {Article(b.Kind)} face that do not, so the ball's path along it is not a line or a circle");
            sharp.Add(edgeId, new Sharp { Edge = edge, Shape = shape, A = a, B = b, Side = side, Radius = radius });
        }
        if (split.Count > 0 && Merge(topology, split, supports, oriented, shapes, sharp, kept, boundaries) is { } unmerged) return Refuse("uniform-rounding-edge-unsupported", unmerged);
        string Kind(EdgeId e) => sharp.TryGetValue(e, out var s) ? s.Side > 0 ? "convex" : "concave" : kept[e].Side > 0 ? "convex" : kept[e].Side < 0 ? "concave" : "tangent";
        FaceId[] FacesOf(EdgeId e) => sharp.TryGetValue(e, out var s) ? [s.A.Face, s.B.Face] : [kept[e].F0, kept[e].F1];

        // Vertices. Each vertex's plan depends on its own edges and faces alone: the vertices are planned
        // concurrently and taken in vertex order, so the first refusal in that order is the one reported.
        var edgesAt = new Dictionary<VertexId, List<Edge>>();
        foreach (var e in topology.Edges)
            foreach (var v in e.StartVertexId == e.EndVertexId ? [e.StartVertexId] : new[] { e.StartVertexId, e.EndVertexId })
            {
                if (!edgesAt.TryGetValue(v, out var list)) edgesAt[v] = list = [];
                list.Add(e);
            }
        var vertexPlans = Execution.KernelParallel.Map(topology.Vertices.OrderBy(v => v.Id.Value).ToArray(), vertex => (vertex.Id, Planned: PlanAt(vertex)));
        var plans = new Dictionary<VertexId, Plan>();
        foreach (var (vertexId, (plan, refusal)) in vertexPlans)
        {
            if (refusal is not null) return Blaming(refusal, (edgesAt.GetValueOrDefault(vertexId) ?? []).Select(e => e.Id).Where(sharp.ContainsKey));
            plans.Add(vertexId, plan!);
        }

        (Plan? Plan, Outcome? Refusal) PlanAt(Vertex vertex)
        {
                var open = (edgesAt.GetValueOrDefault(vertex.Id) ?? []).Where(e => e.StartVertexId != e.EndVertexId && !seams.ContainsKey(e.Id) && shapes.ContainsKey(e.Id)).ToArray();
                var rounded = open.Where(e => sharp.ContainsKey(e.Id)).Select(e => e.Id).ToArray();
                var others = open.Where(e => !sharp.ContainsKey(e.Id)).Select(e => e.Id).ToArray();
                if (rounded.Length == 0) { return (new Plan { Kind = VertexKind.Untouched }, null); }
                if (open.FirstOrDefault(e => verbatim.Contains(e.Id)) is { } general)
                    return (null, Refuse("uniform-rounding-vertex-unsupported", $"the rounded edge {rounded[0].Value} ends at vertex {vertex.Id.Value} on edge {general.Id.Value}, which is not a line or a circle between flat, cylindrical or conical faces"));
                var joins = string.Join(", ", open.Select(e => $"{e.Id.Value} ({Kind(e.Id)})"));
                var sides = rounded.Select(e => sharp[e].Side).Concat(others.Where(e => kept[e].Side != 0).Select(e => kept[e].Side)).Distinct().ToArray();
                var faces = open.SelectMany(e => FacesOf(e.Id)).Distinct().ToArray();
                var side = sharp[rounded[0]].Side;
                // One ball per vertex: edges of different radii do not meet.
                var r = sharp[rounded[0]].Radius;
                if (rounded.Any(e => double.Abs(sharp[e].Radius - r) > tol))
                    return (null, Refuse("uniform-rounding-vertex-unsupported", $"vertex {vertex.Id.Value} joins rounded edges of different radii ({string.Join(", ", rounded.Select(e => $"{e.Value}: {sharp[e].Radius:G6} mm"))}); rounds of different radii meeting at a corner are not built yet"));
                if (pass == Pass.Selected && rounded.Length == 2 && others.Length == 0 && faces.Length == 2 && sides.Length == 1
                    && rounded.All(e => !shapes[e].Arc) && faces.All(f => supports[f].Kind == SurfaceGeometryKind.Plane))
                {
                    // Coplanar wall merging can leave a degree-two split on a straight edge. The two strips share one section there.
                    var p = points[vertex.Id];
                    Vector3D Away(Shape shape) => Unit((shape.Start - p).Length <= tol ? shape.End - p : shape.Start - p);
                    if (Away(shapes[rounded[0]]).Dot(Away(shapes[rounded[1]])) < -1 + 1e-10)
                    {
                        var a = supports[faces[0]].Outward(p);
                        var b = supports[faces[1]].Outward(p);
                        var centre = p - (a + b) * (side * r / (1 + a.Dot(b)));
                        return (new Plan { Kind = VertexKind.Split, Centre = centre, Faces = faces }, null);
                    }
                }
                if (rounded.Length == 3 && others.Length == 0 && faces.Length == 3)
                {
                    if (sides.Length > 1)
                        return (null, Refuse(MixedCode, $"{(pass == Pass.Selected ? "rounding the selected edges" : "rounding every edge")} does not support corners where convex and concave edges meet yet: vertex {vertex.Id.Value} joins edges {joins}"));
                    var centre = Centre(faces.Select(f => supports[f]).ToArray(), points[vertex.Id], [side * r, side * r, side * r], tol);
                    if (centre is null || (centre.Value - points[vertex.Id]).Length > 50 * r)
                        return (null, TooLarge(r, $"the ball does not fit in the corner at vertex {vertex.Id.Value}"));
                    return (new Plan { Kind = VertexKind.Corner, Centre = centre.Value, Faces = faces, Rounded = rounded, Side = side, Radius = r }, null);
                }
                if (rounded.Length == 1 && others.Length == 2 && faces.Length == 3 && others.All(e => kept[e].Side != 0) && pass is Pass.ConcaveOnly or Pass.Selected)
                {
                    // The strip ends on the face across the vertex, which must stand square to it: the ball's
                    // cross-section is then where the strip meets that face.
                    var s = sharp[rounded[0]]; var across = faces.Single(f => f != s.A.Face && f != s.B.Face);
                    var square = supports[across].Kind == SurfaceGeometryKind.Plane
                        && supports[across].Surface.Plane!.Value.Normal.ToVector().Cross(s.Shape.Tangent(points[vertex.Id])).Length <= 1e-9;
                    if (!square && (pass != Pass.Selected || s.Shape.Arc || supports[across].Kind != SurfaceGeometryKind.Plane) || s.Shape.Arc && pass != Pass.Selected)
                        return (null, Refuse("uniform-rounding-vertex-unsupported", $"at vertex {vertex.Id.Value} the {(side < 0 ? "concave" : "convex")} edge {rounded[0].Value} ends on face {across.Value}, which does not stand square to it; {(side < 0 ? "filling" : "rounding")} it there is not built yet"));
                    var centre = Centre([s.A, s.B, supports[across]], points[vertex.Id], [side * r, side * r, 0], tol);
                    if (centre is null || square && new[] { s.A, s.B }.Any(f => double.Abs(supports[across].Inside(f.Foot(centre.Value))) > tol))
                        return (null, TooLarge(r, $"the ball does not fit where edge {rounded[0].Value} ends at vertex {vertex.Id.Value}"));
                    if (pass == Pass.Selected && !s.Shape.Arc)
                    {
                        var (slant, stuck) = Slanted(vertex.Id, s, across, centre.Value, square);
                        if (stuck is not null)
                        {
                            var past = TooLarge(r, $"where edge {rounded[0].Value} ends at vertex {vertex.Id.Value}, {stuck}");
                            return square ? (new Plan { Kind = VertexKind.End, Centre = centre.Value, Faces = [s.A.Face, s.B.Face, across], Rounded = rounded, Side = side, Radius = r, Past = past }, null) : (null, past);
                        }
                        if (slant is not null)
                            return (new Plan { Kind = VertexKind.End, Centre = centre.Value, Faces = [s.A.Face, s.B.Face, .. slant.Pieces.Select(x => x.Face)], Rounded = rounded, Side = side, Radius = r, Slant = slant }, null);
                    }
                    return (new Plan { Kind = VertexKind.End, Centre = centre.Value, Faces = [s.A.Face, s.B.Face, across], Rounded = rounded, Side = side, Radius = r }, null);
                }
                if (rounded.Length == 2 && others.Length == 1 && kept[others[0]].Side == 0 && faces.Length == 3 && sides.Length == 1)
                {
                    // Two strips run on into each other: their common face, and the two faces meeting tangentially.
                    var (e1, e2) = (sharp[rounded[0]], sharp[rounded[1]]);
                    var common = new[] { e1.A.Face, e1.B.Face }.Intersect([e2.A.Face, e2.B.Face]).ToArray();
                    var tangent = shapes[others[0]];
                    if (common.Length != 1 || tangent.Arc)
                        return (null, Refuse("uniform-rounding-vertex-unsupported", $"vertex {vertex.Id.Value} joins edges {joins}; two strips meeting where faces join tangentially need a straight tangent edge and one common face"));
                    var g = common[0]; var (fa, fb) = (kept[others[0]].F0, kept[others[0]].F1);
                    var d = Unit(tangent.End - tangent.Start) * (topology.GetEdge(others[0]).StartVertexId == vertex.Id ? 1 : -1);
                    var centre = Junction(supports[g], supports[fa], points[vertex.Id], d, side * r, tol);
                    if (centre is null || double.Abs(supports[fb].Inside(centre.Value) - side * r) > tol * 1e2)
                        return (null, TooLarge(r, $"the ball does not fit where the strips meet at vertex {vertex.Id.Value}"));
                    var touch = points[vertex.Id] + d * (centre.Value - points[vertex.Id]).Dot(d);
                    return (new Plan { Kind = VertexKind.Junction, Centre = centre.Value, Touch = touch, Faces = [g, fa, fb], Rounded = rounded, Side = side, Radius = r }, null);
                }
                if (rounded.Length == 2 && others.Length == 1 && faces.Length == 3 && kept[others[0]].Side != 0 && pass == Pass.Selected
                    && sharp[rounded[0]].Side == sharp[rounded[1]].Side)
                {
                    // Two strips on one face (the floor) mitre where the kept edge between their walls stands square to the
                    // floor: the strips' axes cross at the ball touching all three planes, and the strips meet in the
                    // plane bisecting the walls along a quarter ellipse.
                    var (e1, e2) = (sharp[rounded[0]], sharp[rounded[1]]);
                    var common = new[] { e1.A.Face, e1.B.Face }.Intersect([e2.A.Face, e2.B.Face]).ToArray();
                    var edge = shapes[others[0]];
                    var bent = new[] { e1, e2 }.Count(e => e.Shape.Arc);
                    if (common.Length != 1 || edge.Arc || edge.Curve is not null || supports[common[0]].Kind != SurfaceGeometryKind.Plane || bent > 1
                        || faces.Count(f => supports[f].Kind != SurfaceGeometryKind.Plane) != bent || bent == 1 && faces.All(f => supports[f].Kind != SurfaceGeometryKind.Cylinder))
                        return (null, Refuse("uniform-rounding-vertex-unsupported", $"vertex {vertex.Id.Value} joins edges {joins}; two rounded edges are mitred between planes, one of which may be a cylinder, with one flat face in common"));
                    var floor = common[0]; var walls = faces.Where(f => f != floor).ToArray();
                    if (sourceRound.HasValue && kept[others[0]].Side >= 0)
                        return (null, Refuse("uniform-rounding-spindle-invalid", "the kept wall edge must be reentrant"));
                    var direction = Unit(edge.End - edge.Start);
                    var leans = supports[floor].Surface.Plane!.Value.Normal.ToVector().Cross(direction).Length > 1e-9;
                    if (leans && (bent == 1 || sourceRound.HasValue || e1.Flat || e2.Flat))
                        return (null, Refuse("uniform-rounding-vertex-unsupported", $"at vertex {vertex.Id.Value} the kept edge {others[0].Value} does not stand square to face {floor.Value}; a chamfer, or a round wall, needs it to"));
                    var centre = Centre([supports[floor], supports[walls[0]], supports[walls[1]]], points[vertex.Id], [side * r, side * r, side * r], tol);
                    if (centre is null || (centre.Value - points[vertex.Id]).Length > 50 * r)
                        return (null, TooLarge(r, $"the ball does not fit in the mitre at vertex {vertex.Id.Value}"));
                    var touch = edge.Start + direction * direction.Dot(centre.Value - edge.Start);
                    Outcome? past = null; Skew? skew = null;
                    if (leans || bent == 1)
                    {
                        skew = leans ? LeaningMitre(supports[floor], supports[walls[0]], supports[walls[1]], centre.Value, r, tol)
                            : RoundWallMitre(supports[floor], supports[walls.Single(w => supports[w].Kind == SurfaceGeometryKind.Plane)], supports[walls.Single(w => supports[w].Kind == SurfaceGeometryKind.Cylinder)], centre.Value, touch, r);
                        if (skew is null || (skew.High - (edge.Start + direction * direction.Dot(skew.High - edge.Start))).Length > 1e-6)
                            return (null, Refuse("uniform-rounding-vertex-unsupported", $"at vertex {vertex.Id.Value} the strips along edges {rounded[0].Value} and {rounded[1].Value} run nearly alongside each other, so they have no mitre"));
                        touch = skew.High;
                        if ((touch - edge.Start).Dot(direction) <= tol || (touch - edge.End).Dot(direction) >= -tol)
                            return (null, TooLarge(r, $"the mitre at vertex {vertex.Id.Value} uses up edge {others[0].Value}"));
                    }
                    if ((touch - edge.Start).Dot(edge.End - edge.Start) <= tol || (touch - edge.End).Dot(edge.Start - edge.End) <= tol)
                        past = TooLarge(r, $"the mitre at vertex {vertex.Id.Value} uses up edge {others[0].Value}");
                    return (new Plan { Kind = VertexKind.Mitre, Centre = centre.Value, Faces = [floor, walls[0], walls[1]], Rounded = rounded, Side = side, Touch = touch, Radius = r, Past = past, Skew = skew, Kept = others[0] }, null);
                }
                if (pass == Pass.Selected && rounded.Length == 1 && others.Length == 2 && faces.Length == 3
                    && others.Count(e => kept[e].Side == 0) == 1 && others.Count(e => kept[e].Side != 0) == 1)
                {
                    // A strip whose floor runs out into a curved wall standing square to it, tangent to the strip's own
                    // wall: the wall carried down through the strip cuts it off (the wall's face grows over the strip's
                    // end), along the exact intersection of the strip's cylinder with the wall's.
                    var s = sharp[rounded[0]];
                    var across = faces.Single(f => f != s.A.Face && f != s.B.Face);
                    var tangentEdge = others.Single(e => kept[e].Side == 0);
                    var wall = kept[tangentEdge].F0 == across ? kept[tangentEdge].F1 : kept[tangentEdge].F0;
                    var floor = wall == s.A.Face ? s.B.Face : s.A.Face;
                    var plan = WallEnd(vertex.Id, s, supports[floor], supports[wall], supports[across], shapes[tangentEdge], points, side, r, tol, out var why);
                    if (plan is null) return (null, Refuse("uniform-rounding-vertex-unsupported", $"vertex {vertex.Id.Value} joins edges {joins}: {why}"));
                    return (plan, null);
                }
                if (sides.Length > 1)
                    return (null, Refuse(MixedCode, rounded.Length == 2 && pass == Pass.ConcaveOnly
                        ? $"rounding every edge does not support corners where two concave edges and a convex one meet: vertex {vertex.Id.Value} joins edges {joins} (filling the concave edges leaves the convex one between two fills, which does not round to a torus)"
                        : $"{(pass == Pass.Selected ? "rounding the selected edges" : "rounding every edge")} does not support corners where convex and concave edges meet yet: vertex {vertex.Id.Value} joins edges {joins}"));
                var position = points[vertex.Id];
                return (null, Refuse("uniform-rounding-vertex-unsupported", $"vertex {vertex.Id.Value} at ({position.X:G8}, {position.Y:G8}, {position.Z:G8}) joins edges {joins}; rounding needs three edges at a corner, or two strips meeting where faces join tangentially"));
        }

        // Where a straight strip ends: null when that is one arc on the face across, square to the strip.
        (SlantEnd? End, string? Stuck) Slanted(VertexId vertex, Sharp s, FaceId across, Point3D centre, bool square)
        {
            var run = Unit(s.Shape.End - s.Shape.Start);
            Point3D Hit(Support face, Support plane)
            {
                var q = face.Foot(centre); var n = plane.Outward(q);
                return q + run * ((plane.Foot(q) - q).Dot(n) / run.Dot(n));
            }
            var (na, nb) = (s.A.Foot(centre) - centre, s.B.Foot(centre) - centre);
            var middle = Unit(na + nb); var reach = Unit(na).Dot(middle);
            // Where an edge between two of the faces it ends on enters the strip.
            Point3D? Enters(Shape edge, VertexId from)
            {
                var p = points[from]; var d = (p - edge.Start).Length <= tol ? edge.End - edge.Start : edge.Start - edge.End;
                if (edge.Arc) return null;
                double[] at;
                if (s.Flat)
                {
                    var n = Unit((s.B.Foot(centre) - s.A.Foot(centre)).Cross(run));
                    at = double.Abs(d.Dot(n)) < 1e-12 ? [] : [(s.A.Foot(centre) - p).Dot(n) / d.Dot(n)];
                }
                else
                {
                    var (o, f) = (Flatten(p - centre, run), Flatten(d, run));
                    var (a, b, c) = (f.Dot(f), 2 * o.Dot(f), o.Dot(o) - s.Radius * s.Radius); var q = b * b - 4 * a * c;
                    at = a < 1e-18 || q < 0 ? [] : [(-b - double.Sqrt(q)) / (2 * a), (-b + double.Sqrt(q)) / (2 * a)];
                }
                // A round cuts the edge back; a fillet carries it on past its end.
                foreach (var t in at.OrderBy(double.Abs))
                    if (double.Abs(t) * d.Length > tol && t * d.Length < d.Length - tol && Unit(Flatten(p + d * t - centre, run)).Dot(middle) >= reach - 1e-9) return p + d * t;
                return null;
            }
            var dropped = new List<EdgeId>(); var ending = new List<(EdgeId Edge, VertexId Vertex, FaceId Face)>(); FaceId? lands = null;
            (List<(FaceId Face, VertexId Vertex, Point3D Corner, EdgeId Between, EdgeId Next)>? Steps, Point3D Contact, string? Stuck) Walk(Support face)
            {
                var steps = new List<(FaceId, VertexId, Point3D, EdgeId, EdgeId)>();
                var (current, at) = (across, vertex);
                var edge = kept.Keys.Single(e => Has(e, vertex) && Joins(e, face.Face, across));
                for (var i = 0; i < 16; i++)
                {
                    var contact = Hit(face, supports[current]); var shape = shapes[edge];
                    var far = topology.GetEdge(edge).StartVertexId == at ? topology.GetEdge(edge).EndVertexId : topology.GetEdge(edge).StartVertexId;
                    if (shape.Arc) return steps.Count == 0 && square ? (steps, contact, null) : (null, default, $"edge {edge.Value} is curved there");
                    var (along, length) = ((contact - points[at]).Dot(Unit(points[far] - points[at])), (points[far] - points[at]).Length);
                    if (double.Abs(along) <= tol) return (null, default, $"the strip ends at the start of edge {edge.Value}");
                    // Round a reentrant corner of the face the edge is carried back to the strip.
                    if (along < 0) return steps.Count == 0 ? (steps, contact, null) : (null, default, $"the ball runs off edge {edge.Value}");
                    if (along < length - tol) return (steps, contact, null);
                    if (!consume) return (steps, contact, null);
                    var others = topology.Edges.Select(e => e.Id).Where(e => e != edge && Has(e, far)).ToArray();
                    if (others.Length != 2 || others.Any(e => !kept.ContainsKey(e))) return (null, default, $"the strip is wider than edge {edge.Value}, and what lies past it is not three plain faces");
                    var between = others.FirstOrDefault(e => !Joins(e, face.Face, null)); var next = others.FirstOrDefault(e => Joins(e, face.Face, null));
                    if (between == default || next == default || !Joins(between, current, null)) return (null, default, $"the strip is wider than edge {edge.Value}, and what lies past it is not three plain faces");
                    if (double.Abs(along - length) <= tol)
                    {
                        // Just as wide as the edge: the strip ends at its far vertex, and so do the two edges beyond.
                        dropped.Add(edge); ending.Add((between, far, face.Face)); ending.Add((next, far, face.Face));
                        return (steps, points[far], null);
                    }
                    var beyond = kept[between].F0 == current ? kept[between].F1 : kept[between].F0;
                    if (steps.Count == 0 && supports[beyond].Kind == SurfaceGeometryKind.Plane && double.Abs(supports[beyond].Outward(centre).Dot(run)) < 1e-9
                        && Enters(shapes[between], far) is { } landing)
                    {
                        lands = face.Face; return (steps, landing, null);
                    }
                    if (supports[beyond].Kind != SurfaceGeometryKind.Plane || double.Abs(supports[beyond].Outward(centre).Dot(run)) < 1e-6)
                        return (null, default, $"the strip is wider than edge {edge.Value}, and face {beyond.Value} past it does not cut the strip off");
                    if (Enters(shapes[between], far) is not { } corner) return (null, default, $"the strip is wider than edge {edge.Value}, and edge {between.Value} past it does not run into the strip");
                    dropped.Add(edge); steps.Add((beyond, far, corner, between, next));
                    (current, at, edge) = (beyond, far, next);
                }
                return (null, default, "the strip crosses too many faces");
            }
            bool Has(EdgeId e, VertexId v) => topology.GetEdge(e).StartVertexId == v || topology.GetEdge(e).EndVertexId == v;
            bool Joins(EdgeId e, FaceId f, FaceId? g) => kept.TryGetValue(e, out var k) && (k.F0 == f && (g is null || k.F1 == g) || k.F1 == f && (g is null || k.F0 == g));
            var (first, a, stuckA) = Walk(s.A); if (stuckA is not null) return (null, stuckA);
            var (second, b, stuckB) = Walk(s.B); if (stuckB is not null) return (null, stuckB);
            if (square && dropped.Count == 0) return (null, lands is { } low ? $"the strip is wider than face {low.Value}" : null);
            List<(FaceId, VertexId)> pieces = [.. Enumerable.Reverse(first!).Select(x => (x.Face, x.Vertex)), (across, vertex), .. second!.Select(x => (x.Face, x.Vertex))];
            List<Point3D> corners = [a, .. Enumerable.Reverse(first!).Select(x => x.Corner), .. second!.Select(x => x.Corner), b];
            var moved = new Dictionary<(EdgeId, VertexId), int>();
            for (var i = 0; i < first!.Count; i++) { moved[(first[i].Between, first[i].Vertex)] = first.Count - i; moved[(first[i].Next, first[i].Vertex)] = 0; }
            for (var i = 0; i < second!.Count; i++) { moved[(second[i].Between, second[i].Vertex)] = first.Count + 1 + i; moved[(second[i].Next, second[i].Vertex)] = corners.Count - 1; }
            foreach (var (edge, at, face) in ending) moved[(edge, at)] = face == s.A.Face ? 0 : corners.Count - 1;
            return (new SlantEnd(pieces, corners, dropped, moved, lands), null);
        }

        // Closed circles: the ball centre at the seam's meridian (or the circle's own start).
        foreach (var s in sharp.Values.Where(s => s.Closed))
        {
            var seam = seams.Where(x => x.Value == s.A.Face || x.Value == s.B.Face).Select(x => shapes[x.Key].Start).ToArray();
            var c = s.Shape.Center!.Value; var nu = s.Shape.Normal;
            var x0 = Unit(s.Shape.Start - c);
            if (seam.Length > 0)
            {
                var meridian = Unit((seam[0] - c) - nu * (seam[0] - c).Dot(nu));
                if (seam.Skip(1).Any(q => Unit((q - c) - nu * (q - c).Dot(nu)).Dot(meridian) < 1 - 1e-9))
                    return Refuse("uniform-rounding-edge-unsupported", $"the faces around circle edge {s.Edge.Id.Value} have seams at different angles");
                x0 = meridian;
            }
            var centre = Meridian(s.A, s.B, c, nu, x0, s.Shape.Start, s.Side * s.Radius, tol, (s.Shape.Start - c).Length);
            if (centre is null) return TooLarge(s.Radius, $"the ball does not fit along circle edge {s.Edge.Id.Value}");
            s.Centre = centre.Value;
        }

        if (sourceRound is { } major)
        {
            var mitres = plans.Values.Where(p => p.Kind == VertexKind.Mitre).ToArray();
            if (mitres.Length == 0 || !(major > tol) || mitres.Any(p => p.Side <= 0 || major >= p.Radius - tol
                || double.Abs(supports[p.Faces[1]].Outward(p.Centre).Dot(supports[p.Faces[2]].Outward(p.Centre))) > 1e-9))
                return Refuse("uniform-rounding-spindle-invalid", "a spindle needs perpendicular reentrant walls and a source radius strictly inside the convex round");
        }
        // A chamfer keeps the ball's contacts, so it follows the vertices whose two strips simply run on or mitre.
        foreach (var (vertex, plan) in plans.OrderBy(p => p.Key.Value))
        {
            var strips = plan.Rounded.Select(e => sharp[e]).ToArray();
            if (!strips.Any(s => s.Flat)) continue;
            if (strips.Any(s => !s.Flat))
                return Refuse("uniform-rounding-vertex-unsupported", $"a chamfered edge and a rounded edge meet at vertex {vertex.Value}");
            if (plan.Kind is not (VertexKind.End or VertexKind.Junction or VertexKind.Mitre) || plan.Kind == VertexKind.Mitre && strips.Any(s => s.Shape.Arc))
                return Refuse("uniform-rounding-vertex-unsupported", $"chamfered edges meet at vertex {vertex.Value} in a corner a chamfer cannot follow yet; chamfer one closed rim, or edges that run on into each other");
        }

        // In a selected pass `radius` is only a scale: name the radii the edges were given.
        var radii = pass == Pass.Selected ? sharp.Values.Select(s => s.Radius).Distinct().Order().ToArray() : [radius];
        try { return Build(body, radii, tol, points, supports, oriented, shapes, sharp, kept, seams, plans, boundaries, sourceRound, consume, inert, verbatim); }
        catch (Degenerate) { return TooLarge(radii, "the rounding shrinks an edge to nothing"); }
    }

    private sealed class Degenerate : Exception;

    private sealed record SpindleCorner(EdgeId Mitre, EdgeId Rim, TorusSurface Torus,
        Dictionary<EdgeId, (VertexId Contact, EdgeId Arc)> Ends);

    /// <summary>The path cut at those of the points that lie on it between its ends, from its start to its end.</summary>
    private static List<Shape> Cut(Shape path, IEnumerable<Point3D> stops, double tol)
    {
        var at = new List<(double T, Point3D P)>();
        foreach (var p in stops)
        {
            var t = !path.Arc ? (p - path.Start).Dot(path.End - path.Start) / (path.End - path.Start).Dot(path.End - path.Start)
                : Angle(path.Start - path.Center!.Value, p - path.Center!.Value, path.Normal) / path.Sweep;
            if (t <= 0 || t >= 1 || (path.At(t) - p).Length > tol || (p - path.Start).Length <= tol || (p - path.End).Length <= tol || at.Any(x => (x.P - p).Length <= tol)) continue;
            at.Add((t, p));
        }
        var made = new List<Shape>(); var (from, t0) = (path.Start, 0d);
        foreach (var (t, p) in at.OrderBy(x => x.T).Append((1d, path.End)))
        {
            made.Add(path with { Start = from, End = p, Sweep = path.Arc ? path.Sweep * (t - t0) : path.Sweep });
            (from, t0) = (p, t);
        }
        return made;
    }

    /// <summary>
    /// The faces whose outline, trimmed by the rounding, encloses nothing: each of its edges has shrunk to a
    /// point, or runs along exactly one other the opposite way. What is left of such a face is its spine: a point (a
    /// dome's pole) or a path (a full round's crest). A face that is only pinched somewhere is not one of them.
    /// </summary>
    private static HashSet<FaceId> Collapses(TopologyModel topology, double tol, Dictionary<VertexId, Point3D> points, Dictionary<FaceId, Support> supports,
        Dictionary<FaceId, List<List<(EdgeId Edge, bool Reversed)>>> oriented, Dictionary<EdgeId, Shape> shapes, Dictionary<EdgeId, Sharp> sharp,
        Dictionary<VertexId, Plan> plans, Dictionary<VertexId, Passed> passedAt)
    {
        var found = new HashSet<FaceId>();
        foreach (var (face, loops) in oriented)
        {
            if (supports[face].Kind is not (SurfaceGeometryKind.Plane or SurfaceGeometryKind.Cylinder) || !loops.Any(l => l.Any(u => sharp.ContainsKey(u.Edge)))) continue;
            if (supports[face].Kind == SurfaceGeometryKind.Plane && loops is [[var only]] && sharp.TryGetValue(only.Edge, out var rim) && rim.Closed)
            {
                if ((supports[face].Foot(rim.Centre) - rim.Shape.Center!.Value).Length <= tol) found.Add(face);
                continue;
            }
            Point3D? Spot(VertexId v) => passedAt.TryGetValue(v, out var passed) && passed.Cap == face ? passed.Contact : plans.GetValueOrDefault(v) switch
            {
                null or { Kind: VertexKind.Untouched } => points[v],
                { Kind: VertexKind.Wall or VertexKind.Split } => null,
                { Kind: VertexKind.End } end when end.Faces.Skip(2).Contains(face) => null,
                { Kind: VertexKind.End, Slant: { } slant } end => slant.Points[end.Faces[0] == face ? 0 : slant.Points.Count - 1],
                { Skew: { } skew } mitre when mitre.Faces[0] != face => skew.Early == face ? skew.Low : skew.High,
                { Kind: VertexKind.Mitre } mitre when mitre.Faces[0] != face => mitre.Touch,
                { } plan => supports[face].Foot(plan.Centre),
            };
            var paths = new List<(Shape Path, bool Reversed)>();
            var known = true;
            foreach (var (id, reversed) in loops.SelectMany(l => l))
            {
                var edge = topology.GetEdge(id);
                if (sharp.TryGetValue(id, out var round) && round.Closed)
                {
                    // Two rims of a ring meet halfway, when their seams stand on one side.
                    var touch = supports[face].Foot(round.Centre);
                    paths.Add((new Shape(touch, touch, round.Shape.Center!.Value, round.Shape.Normal, Turn), reversed));
                    continue;
                }
                if (edge.StartVertexId == edge.EndVertexId || Spot(edge.StartVertexId) is not { } a || Spot(edge.EndVertexId) is not { } b) { known = false; break; }
                if ((a - b).Length <= tol && (!shapes[id].Arc || (a - Axial(a, shapes[id])).Length <= tol)) continue;
                if (Trimmed(shapes[id], a, b, tol) is not { } path) { known = false; break; }
                paths.Add((path, reversed));
            }
            if (!known) continue;
            bool Same(Point3D x, Point3D y) => (x - y).Length <= tol;
            // Where a branch of the spine leaves another, the long edge past it is cut at the branch.
            var stops = paths.SelectMany(p => new[] { p.Path.Start, p.Path.End }).ToArray();
            var pieces = paths.SelectMany(p => Cut(p.Path, stops, tol).Select(c => p.Reversed ? (From: c.End, Mid: c.At(0.5), To: c.Start) : (From: c.Start, Mid: c.At(0.5), To: c.End))).ToArray();
            if (pieces.Select((p, i) => (p, i)).All(x => pieces.Where((_, k) => k != x.i).Count(q => Same(x.p.From, q.To) && Same(x.p.To, q.From) && Same(x.p.Mid, q.Mid)) == 1)) found.Add(face);
        }
        return found;
    }

    /// <summary>
    /// An edge of a cap shorter than the strips beside it leave room for: its strip runs out in a point,
    /// <paramref name="Apex"/>, where the mitres at its two ends cross, and from there the strips either side of it mitre
    /// with one another up to the cap at <paramref name="Contact"/>. <paramref name="Centre"/> is the ball there.
    /// </summary>
    private sealed record Passed(EdgeId Edge, FaceId Cap, VertexId First, VertexId Last, Point3D Apex, Point3D Contact, Point3D Centre, Vector3D WallArm);

    private static Dictionary<EdgeId, Passed> ShortEdges(double tol, Dictionary<FaceId, Support> supports, Dictionary<EdgeId, Shape> shapes,
        Dictionary<EdgeId, Sharp> sharp, Dictionary<VertexId, Plan> plans)
    {
        var found = new Dictionary<EdgeId, Passed>();
        foreach (var s in sharp.Values)
        {
            if (s.Closed || s.Shape.Arc || plans[s.Edge.StartVertexId] is not { Kind: VertexKind.Mitre, Skew: null } p0 || plans[s.Edge.EndVertexId] is not { Kind: VertexKind.Mitre, Skew: null } p1
                || p0.Faces[0] != p1.Faces[0]) continue;
            var cap = supports[p0.Faces[0]]; var along = Unit(s.Shape.End - s.Shape.Start);
            var (whole, left) = ((s.Shape.End - s.Shape.Start).Length, (p1.Centre - p0.Centre).Dot(along));
            if (left > tol) continue;
            var own = s.A.Face == cap.Face ? s.B.Face : s.A.Face;
            var (before, after) = (supports[p0.Faces.Skip(1).First(f => f != own)], supports[p1.Faces.Skip(1).First(f => f != own)]);
            var r = s.Radius; var arm = cap.Foot(p0.Centre) - p0.Centre;
            if (before.Face == after.Face || Centre([cap, before, after], p0.Centre, [s.Side * r, s.Side * r, s.Side * r], tol) is not { } centre) continue;
            // The strip's length falls evenly with the inset; at this one it is nothing.
            var inset = whole / (whole - left);
            var apex = p0.Touch + (p0.Centre - p0.Touch) * inset + arm * (s.Flat ? inset : double.Sqrt(double.Max(0, inset * (2 - inset))));
            var level = new PlaneSurface(centre, cap.Surface.Plane!.Value.Normal, cap.Surface.Plane!.Value.UAxis);
            if (Meeting(before.Surface.Plane!.Value, after.Surface.Plane!.Value, level) is not { } corner) continue;
            found.Add(s.Edge.Id, new Passed(s.Edge.Id, cap.Face, s.Edge.StartVertexId, s.Edge.EndVertexId, apex, cap.Foot(centre), centre, corner - centre));
        }
        // One at a time around a cap: where two such edges are neighbours, more than two strips would meet.
        var crowded = found.Values.SelectMany(m => new[] { m.First, m.Last }).GroupBy(v => v).Any(g => g.Count() > 1);
        return crowded ? [] : found;
    }

    /// <summary>A riser the strip along <paramref name="Sharp"/> runs past: the plane beyond it, their common edge, and
    /// where the strip meets that plane at each end of the rounded edge, with the far edge's vertex there.</summary>
    private sealed record Overrun(Sharp Sharp, Support Floor, EdgeId Far, Dictionary<VertexId, (Point3D Landing, VertexId Foot)> Ends);

    /// <summary>
    /// Risers shorter than their strip: the ball touches the riser's surface beyond the edge it ends at. Where that edge
    /// turns the other way (a low boss on a plate, a shallow step) the strip runs on to the plane beyond and is cut off
    /// there. Where it turns the same way the ball would have to roll over a second edge, which is not this.
    /// </summary>
    private static Dictionary<FaceId, Overrun> Overruns(TopologyModel topology, double tol, Dictionary<FaceId, Support> supports,
        Dictionary<FaceId, List<List<(EdgeId Edge, bool Reversed)>>> oriented, Dictionary<EdgeId, Shape> shapes, Dictionary<EdgeId, Sharp> sharp,
        Dictionary<EdgeId, (FaceId F0, FaceId F1, double Side)> kept, Dictionary<EdgeId, FaceId> seams, Dictionary<VertexId, Plan> plans)
    {
        var found = new Dictionary<FaceId, Overrun>();
        foreach (var s in sharp.Values)
        foreach (var (riser, cap) in new[] { (s.A, s.B), (s.B, s.A) })
        {
            var edges = oriented[riser.Face].SelectMany(l => l).Select(u => u.Edge).Distinct().ToArray();
            if (edges.Count(sharp.ContainsKey) != 1) continue;
            var ends = new[] { s.Edge.StartVertexId, s.Edge.EndVertexId }.Distinct().ToArray();
            var far = edges.Where(e => e != s.Edge.Id && !seams.ContainsKey(e) && !new[] { topology.GetEdge(e).StartVertexId, topology.GetEdge(e).EndVertexId }.Intersect(ends).Any()).ToArray();
            if (far.Length != 1 || edges.Length != (s.Closed ? seams.ContainsValue(riser.Face) ? 3 : 2 : 4)) continue;
            var other = kept[far[0]].F0 == riser.Face ? kept[far[0]].F1 : kept[far[0]].F0;
            if (kept[far[0]].Side != -s.Side || supports[other].Kind != SurfaceGeometryKind.Plane) continue;
            var floor = supports[other]; var landings = new Dictionary<VertexId, (Point3D, VertexId)>();
            foreach (var end in ends)
            {
                var plan = s.Closed ? null : plans[end];
                if (plan is { Skew: not null } || plan is { Slant: { } past } && past.Lands != riser.Face || plan is { Kind: not (VertexKind.End or VertexKind.Junction or VertexKind.Mitre) }) break;
                var foot = s.Closed ? topology.GetEdge(far[0]).StartVertexId
                    : edges.Where(e => e != s.Edge.Id && e != far[0]).Select(topology.GetEdge).Where(e => e.StartVertexId == end || e.EndVertexId == end).Select(e => e.StartVertexId == end ? e.EndVertexId : e.StartVertexId).First();
                if (plans.TryGetValue(foot, out var there) && there.Kind != VertexKind.Untouched) break;
                if (plan is { Slant: { } slant }) { landings.Add(end, (slant.Points[plan.Faces[0] == riser.Face ? 0 : slant.Points.Count - 1], foot)); continue; }
                var centre = s.Closed ? s.Centre : plan!.Centre;
                var (from, to) = (cap.Foot(centre), plan is { Kind: VertexKind.Mitre } ? plan.Touch : riser.Foot(centre));
                if (s.Side * floor.Inside(to) < -tol || s.Side * floor.Inside(from) > -tol) break;
                // The section from the cap's contact to the riser's: a segment, or an ellipse about the centre through both.
                var (u, w) = (from - centre, to - centre);
                if (plan is not { Kind: VertexKind.Mitre }) w = Unit(w - u * (w.Dot(u) / u.Dot(u))) * u.Length;
                Point3D On(double t) => s.Flat ? from + (to - from) * t : centre + u * double.Cos(t) + w * double.Sin(t);
                var n = floor.Surface.Plane!.Value.Normal.ToVector(); double t;
                if (s.Flat) t = (floor.Foot(from) - from).Dot(n) / (to - from).Dot(n);
                else
                {
                    var (a, b, c) = (u.Dot(n), w.Dot(n), (floor.Foot(centre) - centre).Dot(n));
                    var size = double.Sqrt(a * a + b * b);
                    if (size <= double.Abs(c)) break;
                    var (phase, reach) = (double.Atan2(b, a), double.Acos(c / size));
                    t = new[] { phase - reach, phase + reach }.Select(x => x < 0 ? x + Turn : x).Min();
                }
                landings.Add(end, (On(t), foot));
            }
            if (landings.Count == ends.Length) found.Add(riser.Face, new Overrun(s, floor, far[0], landings));
        }
        // Where two strips run on into each other or mitre, their risers go together and end on one plane.
        for (var again = true; again;)
        {
            again = false;
            foreach (var plan in plans.Values.Where(p => p.Kind is VertexKind.Junction or VertexKind.Mitre))
            {
                var (first, second) = (found.GetValueOrDefault(plan.Faces[1]), found.GetValueOrDefault(plan.Faces[2]));
                if (first is null && second is null || first is not null && second is not null && first.Floor.Face == second.Floor.Face) continue;
                again |= found.Remove(plan.Faces[1]) | found.Remove(plan.Faces[2]);
            }
        }
        return found;
    }

    private static Outcome Build(BrepBody body, double[] radii, double tol, Dictionary<VertexId, Point3D> points, Dictionary<FaceId, Support> supports,
        Dictionary<FaceId, List<List<(EdgeId Edge, bool Reversed)>>> oriented, Dictionary<EdgeId, Shape> shapes, Dictionary<EdgeId, Sharp> sharp,
        Dictionary<EdgeId, (FaceId F0, FaceId F1, double Side)> kept, Dictionary<EdgeId, FaceId> seams, Dictionary<VertexId, Plan> plans,
        Dictionary<FaceId, Shape[]> boundaries, double? sourceRound, bool consume, HashSet<FaceId> inert, HashSet<EdgeId> verbatim)
    {
        var topology = body.Topology;
        var builder = new TopologyBuilder();
        var geometry = new BrepGeometryStore();
        var bindings = new BrepBindingModel();
        var positions = new Dictionary<VertexId, Point3D>();
        var built = new Dictionary<EdgeId, Shape>();
        var resultFaces = new List<FaceId>();

        VertexId NewVertex(Point3D p) { var id = builder.AddVertex(); positions[id] = p; return id; }
        EdgeId NewEdge(VertexId a, VertexId b, Shape shape)
        {
            // An edge too short or an arc too small to have a direction: the radius has used it up.
            if (!Direction3D.TryCreate(shape.Arc ? shape.Normal : shape.End - shape.Start, out _) || shape.Arc && !Direction3D.TryCreate(shape.Start - shape.Center!.Value, out _)
                || shape.Arc && shape.Sweep <= 1e-9)
                throw new Degenerate();
            var edge = builder.AddEdge(a, b); var id = new CurveGeometryId(geometry.Curves.Count() + 1);
            if (shape.Curve is { } general)
            {
                geometry.AddCurve(id, general.Geometry);
                bindings.AddEdgeBinding(new(edge, id, new(double.Min(general.From, general.To), double.Max(general.From, general.To)), general.From <= general.To));
            }
            else if (shape.Certified is { } certified)
            {
                geometry.AddCurve(id, CurveGeometry.FromCertifiedIntersection(certified));
                bindings.AddEdgeBinding(new(edge, id, certified.Authority.Domain));
            }
            else if (shape.Mitre is { } m)
            {
                // A spindle pole trims the ellipse before it reaches the second axis.
                var (u, v) = (shape.Start - m, shape.MitreAxis ?? (shape.End - m));
                if (u.Length <= 1e-12 || v.Length <= 1e-12 || u.Cross(v).Length <= 1e-12 * u.Length * v.Length || shape.Sweep <= 1e-9) throw new Degenerate();
                var ahead = 0d;
                if (shape.MitreAxis is not null && double.Abs(Unit(u).Dot(Unit(v))) > 1e-9)
                {
                    // Conjugate half-diameters: turn along the ellipse to its own axes, P(t) = m + p cos(t + ahead) + q sin(t + ahead).
                    ahead = -0.5 * double.Atan2(2 * u.Dot(v), u.Dot(u) - v.Dot(v));
                    (u, v) = (u * double.Cos(ahead) - v * double.Sin(ahead), u * double.Sin(ahead) + v * double.Cos(ahead));
                }
                else if (double.Abs(Unit(u).Dot(Unit(v))) > 1e-7) throw new Degenerate();
                var normal = Unit(u.Cross(v));
                if (u.Length >= v.Length)
                {
                    // P(t) = m + u cos t + v sin t.
                    geometry.AddCurve(id, CurveGeometry.FromEllipse(new Ellipse3Curve(m, Direction3D.Create(normal), u.Length, v.Length, Direction3D.Create(u))));
                    bindings.AddEdgeBinding(new(edge, id, new(ahead, ahead + shape.Sweep)));
                }
                else
                {
                    // Major along v, minor axis Y = normal x v = -u: P(t) = m + v cos t - u sin t, start at t = 3pi/2.
                    geometry.AddCurve(id, CurveGeometry.FromEllipse(new Ellipse3Curve(m, Direction3D.Create(normal), v.Length, u.Length, Direction3D.Create(v))));
                    bindings.AddEdgeBinding(new(edge, id, new(1.5 * double.Pi + ahead, 1.5 * double.Pi + ahead + shape.Sweep)));
                }
            }
            else if (shape.Arc)
            {
                var c = shape.Center!.Value;
                geometry.AddCurve(id, CurveGeometry.FromCircle(new Circle3Curve(c, Direction3D.Create(shape.Normal), (shape.Start - c).Length, Direction3D.Create(shape.Start - c))));
                bindings.AddEdgeBinding(new(edge, id, new(0, shape.Sweep)));
            }
            else
            {
                geometry.AddCurve(id, CurveGeometry.FromLine(new Line3Curve(shape.Start, Direction3D.Create(shape.End - shape.Start))));
                bindings.AddEdgeBinding(new(edge, id, new(0, (shape.End - shape.Start).Length)));
            }
            built.Add(edge, shape); return edge;
        }
        // The first loop is the face's outer boundary, and is bound as such: STEP writes it as the outer bound, and
        // a reader takes the face's side from it.
        void NewFace(IReadOnlyList<IReadOnlyList<(EdgeId Edge, bool Reversed)>> loops, SurfaceGeometry surface, bool aligned)
        {
            var loopIds = new List<LoopId>();
            foreach (var loop in loops)
            {
                var id = builder.AllocateLoopId(); var ids = loop.Select(_ => builder.AllocateCoedgeId()).ToArray();
                for (var i = 0; i < ids.Length; i++)
                    builder.AddCoedge(new(ids[i], loop[i].Edge, id, ids[(i + 1) % ids.Length], ids[(i + ids.Length - 1) % ids.Length], loop[i].Reversed));
                builder.AddLoop(new Loop(id, ids)); loopIds.Add(id);
            }
            var face = builder.AddFace(loopIds); resultFaces.Add(face);
            for (var i = 0; i < loopIds.Count; i++)
                bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(face, loopIds[i], i == 0 ? FaceBoundaryRole.Outer : FaceBoundaryRole.Inner));
            var sid = new SurfaceGeometryId(geometry.Surfaces.Count() + 1); geometry.AddSurface(sid, surface);
            bindings.AddFaceBinding(new FaceGeometryBinding(face, sid, aligned));
        }
        VertexId StartOfEdge(EdgeId e) => builder.Model.GetEdge(e).StartVertexId;

        // A chamfer's strip: the plane or cone through the two contacts, on the far side of the ball's centre.
        (SurfaceGeometry? Surface, bool Aligned) Flat(Sharp s, Point3D a, Point3D b, Point3D centre, Vector3D along, Point3D? axisPoint)
        {
            // Square edges only: there the ball's contacts lie one radius from the edge, which is the setback.
            if (double.Abs((a - b).Length - s.Radius * double.Sqrt(2)) > 1e-7 * (1 + s.Radius)) return (null, false);
            var away = Unit(a + (b - a) * 0.5 - centre);
            // At a mitre the contacts may lie further along the edge than the ball; a plane's normal has no part along it.
            if (axisPoint is not { } c)
                return (SurfaceGeometry.FromPlane(new PlaneSurface(a, Direction3D.Create(Unit(Flatten(away, along))), Direction3D.Create(along))), s.Side > 0);
            double Rho(Point3D p) => ((p - c) - along * (p - c).Dot(along)).Length;
            var (near, far) = Rho(a) < Rho(b) ? (a, b) : (b, a);
            var rise = (far - near).Dot(along);
            if (double.Abs(rise) <= tol || Rho(far) - Rho(near) <= tol) return (null, false);
            var axis = along * double.Sign(rise);
            if (Rho(near) <= tol)
            {
                // Down to a point: placed on its rim, as a cone has no reference circle at its apex.
                var rim = c + along * (far - c).Dot(along); var out1 = Unit(far - rim);
                return (SurfaceGeometry.FromCone(new ConeSurface(rim, Direction3D.Create(axis), Rho(far), double.Atan2(Rho(far), double.Abs(rise)), Direction3D.Create(out1))), s.Side > 0 == away.Dot(out1) > 0);
            }
            var foot = c + along * (near - c).Dot(along);
            var radial = Unit(near - foot);
            return (SurfaceGeometry.FromCone(new ConeSurface(foot, Direction3D.Create(axis), Rho(near), double.Atan2(Rho(far) - Rho(near), double.Abs(rise)), Direction3D.Create(radial))),
                s.Side > 0 == away.Dot(radial) > 0);
        }
        // A ball wider than its ring crosses the axis, but a strip that keeps to the outer half of the tube never does.
        bool OnOuterTube(Point3D axisCentre, Point3D ball, double major, params Point3D[] contacts) =>
            contacts.All(p => (p - axisCentre).Dot(Unit(ball - axisCentre)) >= major - tol);
        static Outcome NotSquare(Sharp s) => Refuse("uniform-rounding-edge-unsupported", $"edge {s.Edge.Id.Value} is not a square corner between a flat face and a straight wall; a chamfer needs one");

        // Edges of a flat cap used up between two mitres; the strips either side of one meet beyond it.
        var passed = consume ? ShortEdges(tol, supports, shapes, sharp, plans) : [];
        var passedAt = passed.Values.SelectMany(m => new[] { (m.First, m), (m.Last, m) }).ToDictionary(x => x.Item1, x => x.m);
        // Faces used up whole. Everything on such a face meets on its spine: points there are one vertex when they
        // coincide, an edge between two of them is made once, and one that has shrunk to a point is not made.
        var collapsed = consume ? Collapses(topology, tol, points, supports, oriented, shapes, sharp, plans, passedAt) : [];
        // A riser exactly as tall as the radius is either; run past, it leaves its far edge where it is.
        var overruns = consume ? Overruns(topology, tol, supports, oriented, shapes, sharp, kept, seams, plans) : [];
        collapsed.ExceptWith(overruns.Keys);
        if (plans.OrderBy(p => p.Key.Value).Select(p => p.Value).FirstOrDefault(p => p.Past is not null && (p.Kind == VertexKind.Mitre ? !overruns.ContainsKey(p.Faces[1]) && !(collapsed.Contains(p.Faces[1]) && collapsed.Contains(p.Faces[2]))
            : !p.Faces.Take(2).Any(f => overruns.ContainsKey(f) || collapsed.Contains(f)))) is { Past: { } refused }) return refused;
        if (plans.Values.FirstOrDefault(p => p.Slant is { Lands: { } riser } && !overruns.ContainsKey(riser)) is { } stranded)
            return TooLarge(radii, $"the strip is wider than face {stranded.Slant!.Lands!.Value.Value} and does not reach the plane beyond it all along");
        // Where the ball touches a face at a vertex of a rounded edge, or where its strip stops short of that.
        Point3D Landed(VertexId vertex, FaceId face, Point3D touch) => overruns.TryGetValue(face, out var over) ? over.Ends[vertex].Landing : touch;
        var spine = new List<(FaceId Face, VertexId Vertex)>();
        VertexId OnSpine(FaceId face, Point3D p)
        {
            foreach (var (f, v) in spine) if (f == face && (positions[v] - p).Length <= tol) return v;
            // A corner of two used-up faces is one vertex.
            var made = spine.FirstOrDefault(x => (positions[x.Vertex] - p).Length <= tol) is { Vertex: var there } && there != default ? there : NewVertex(p);
            spine.Add((face, made)); return made;
        }
        VertexId Touching(FaceId face, Point3D p) => collapsed.Contains(face) ? OnSpine(face, p) : NewVertex(p);
        var crest = new List<(FaceId Face, EdgeId Edge)>();
        // An edge on a used-up face, piece by piece from its start, each with whether it runs the other way there; none
        // when it has shrunk to a point.
        List<(EdgeId Edge, bool Flipped)> CrestEdges(FaceId face, VertexId a, VertexId b, Shape? path)
        {
            var pieces = new List<(EdgeId, bool)>();
            if (a == b || path is null) return pieces;
            foreach (var piece in Cut(path, spine.Where(x => x.Face == face).Select(x => positions[x.Vertex]).ToArray(), tol))
            {
                var (from, to) = (OnSpine(face, piece.Start), OnSpine(face, piece.End));
                (EdgeId, bool)? shared = null;
                foreach (var (f, e) in crest)
                {
                    if (f != face || (built[e].At(0.5) - piece.At(0.5)).Length > tol) continue;
                    var ends = builder.Model.GetEdge(e);
                    if (ends.StartVertexId == from && ends.EndVertexId == to) shared = (e, false);
                    else if (ends.StartVertexId == to && ends.EndVertexId == from) shared = (e, true);
                }
                if (shared is null) { var made = NewEdge(from, to, piece); crest.Add((face, made)); shared = (made, false); }
                pieces.Add(shared.Value);
            }
            return pieces;
        }

        // A concave circular wall with radius equal to the ball radius has
        // a stationary centre. Its floor contacts coincide, while the wall
        // contact is a finite arc. Only that floor-side rail disappears.
        var sphericalStrips = new Dictionary<EdgeId, FaceId>();
        var poleParent = new Dictionary<(VertexId Vertex, FaceId Floor), (VertexId Vertex, FaceId Floor)>();
        (VertexId Vertex, FaceId Floor) Pole((VertexId Vertex, FaceId Floor) key)
        {
            while (poleParent.TryGetValue(key, out var parent)) key = parent;
            return key;
        }
        var sphericalJunctions = new HashSet<VertexId>();
        foreach (var s in sharp.Values)
        {
            if (!s.Shape.Arc || s.Closed) continue;
            var floor = s.A.Kind == SurfaceGeometryKind.Plane ? s.A : s.B;
            var wall = floor == s.A ? s.B : s.A;
            // Around the end of a used-up face the same thing happens on either side of the wall.
            if (!collapsed.Contains(floor.Face) && (s.Side >= 0 || s.Shape.Sweep >= double.Pi)) continue;
            if (floor.Kind != SurfaceGeometryKind.Plane || wall.Surface.Cylinder is not { } cylinder
                || double.Abs(cylinder.Radius - s.Radius) > tol * 1e-3) continue;
            var first = plans[s.Edge.StartVertexId];
            var last = plans[s.Edge.EndVertexId];
            if (first.Kind != VertexKind.Junction || last.Kind != VertexKind.Junction
                || first.Faces[0] != floor.Face || last.Faces[0] != floor.Face
                || (first.Centre - last.Centre).Length > tol * 1e-3
                || (first.Centre - Axial(first.Centre, s.Shape)).Length > tol * 1e-3) continue;
            sphericalStrips.Add(s.Edge.Id, floor.Face);
            sphericalJunctions.Add(s.Edge.StartVertexId);
            sphericalJunctions.Add(s.Edge.EndVertexId);
            var start = Pole((s.Edge.StartVertexId, floor.Face));
            var end = Pole((s.Edge.EndVertexId, floor.Face));
            if (start != end) poleParent.Add(end, start);
        }

        // Vertices: kept ones once; where the ball touches each face at a corner, an end or a junction (both tangent
        // faces at one point); for closed circles, where the ball at the meridian touches each side.
        var keep = new Dictionary<VertexId, VertexId>();
        var besideCollapsed = collapsed.SelectMany(f => oriented[f].SelectMany(l => l).SelectMany(u => new[] { topology.GetEdge(u.Edge).StartVertexId, topology.GetEdge(u.Edge).EndVertexId }.Select(v => (v, f))))
            .GroupBy(x => x.v).ToDictionary(g => g.Key, g => g.First().f);
        VertexId Kept(VertexId v) => keep.TryGetValue(v, out var k) ? k : keep[v] = besideCollapsed.TryGetValue(v, out var f) ? OnSpine(f, points[v]) : NewVertex(points[v]);
        var contact = new Dictionary<(VertexId Vertex, FaceId Face), VertexId>();
        var poles = new Dictionary<(VertexId Vertex, FaceId Face), VertexId>();
        var spindles = new Dictionary<VertexId, SpindleCorner>();
        var apexes = new Dictionary<EdgeId, (VertexId Apex, VertexId Contact)>();
        foreach (var (vertex, plan) in plans.OrderBy(p => p.Key.Value))
        {
            switch (plan.Kind)
            {
                case VertexKind.Corner:
                case VertexKind.Split:
                    foreach (var face in plan.Faces) contact.Add((vertex, face), Touching(face, Landed(vertex, face, supports[face].Foot(plan.Centre))));
                    break;
                case VertexKind.End:
                    foreach (var face in plan.Faces.Take(2))
                        contact.Add((vertex, face), Touching(face, plan.Slant is { } slant ? slant.Points[face == plan.Faces[0] ? 0 : slant.Points.Count - 1]
                            : Landed(vertex, face, supports[face].Foot(plan.Centre))));
                    break;
                case VertexKind.Wall:
                    contact.Add((vertex, plan.Floor), NewVertex(plan.Reach));
                    contact.Add((vertex, plan.Faces[0] == plan.Floor ? plan.Faces[1] : plan.Faces[0]), NewVertex(plan.Touch));
                    break;
                case VertexKind.Mitre:
                    if (passedAt.TryGetValue(vertex, out var over))
                    {
                        if (!apexes.ContainsKey(over.Edge)) apexes[over.Edge] = (NewVertex(over.Apex), Touching(over.Cap, over.Contact));
                        contact.Add((vertex, over.Cap), apexes[over.Edge].Contact);
                    }
                    else if (!sourceRound.HasValue)
                        contact.Add((vertex, plan.Faces[0]), Touching(plan.Faces[0], supports[plan.Faces[0]].Foot(plan.Centre)));
                    if (plan.Skew is { } skew)
                    {
                        var low = Touching(skew.Early, skew.Low); contact.Add((vertex, skew.Early), low);
                        contact.Add((vertex, skew.Late), skew.Upper is null ? low : Touching(skew.Late, skew.High));
                        break;
                    }
                    var touches = Touching(collapsed.Contains(plan.Faces[2]) ? plan.Faces[2] : plan.Faces[1], Landed(vertex, plan.Faces[1], plan.Touch));
                    contact.Add((vertex, plan.Faces[1]), touches); contact.Add((vertex, plan.Faces[2]), touches);
                    if (sourceRound is { } r)
                        spindles.Add(vertex, Spindle(plan, touches, r));
                    break;
                case VertexKind.Junction:
                    var floor = plan.Faces[0];
                    var isSpherical = sphericalJunctions.Contains(vertex);
                    var key = Pole((vertex, floor));
                    var floorContact = isSpherical && poles.TryGetValue(key, out var sharedPole)
                        ? sharedPole : Touching(floor, supports[floor].Foot(plans[key.Vertex].Centre));
                    if (isSpherical) poles.TryAdd(key, floorContact);
                    contact.Add((vertex, floor), floorContact);
                    var touch = Touching(collapsed.Contains(plan.Faces[2]) ? plan.Faces[2] : plan.Faces[1], Landed(vertex, plan.Faces[1], isSpherical ? plan.Touch : supports[plan.Faces[1]].Foot(plan.Centre)));
                    contact.Add((vertex, plan.Faces[1]), touch); contact.Add((vertex, plan.Faces[2]), touch);
                    break;
            }
        }
        // At distance h above the original cap the lateral reach is sqrt(g²-h²).
        // The strips intersect until that reach falls below r. From their common
        // pole to the new cap the intervening face is the regular part of a torus.
        SpindleCorner Spindle(Plan plan, VertexId wall, double r)
        {
            var g = plan.Radius;
            var axis = supports[plan.Faces[0]].Outward(plan.Centre);
            var center = plan.Centre + (plan.Touch - plan.Centre) * (r / g);
            var pole = NewVertex(center + axis * double.Sqrt((g - r) * (g + r)));
            var mitre = NewEdge(wall, pole, new Shape(plan.Touch, positions[pole], null, Vector3D.Zero,
                double.Acos(r / g), plan.Centre, MitreAxis: axis * g));
            var cap = center + axis * g;
            var ends = new Dictionary<EdgeId, (VertexId Contact, EdgeId Arc)>();
            foreach (var edge in plan.Rounded)
            {
                var strip = sharp[edge];
                var side = strip.A.Face == plan.Faces[0] ? strip.B : strip.A;
                var radial = -side.Outward(plan.Centre);
                var v = NewVertex(cap + radial * r);
                var arc = NewEdge(pole, v, Cross(positions[pole], positions[v], center + radial * r, axis.Cross(radial)));
                ends.Add(edge, (v, arc));
            }
            var a = ends[plan.Rounded[0]].Contact;
            var b = ends[plan.Rounded[1]].Contact;
            var rim = NewEdge(a, b, Cross(positions[a], positions[b], cap, axis));
            return new(mitre, rim, new TorusSurface(center, Direction3D.Create(axis), r, g, Direction3D.Create(positions[a] - cap)), ends);
        }
        // Cut short by the plane beyond the walls, a mitre is the same ellipse from the cap to where it meets that plane.
        EdgeId MitreCut(VertexId vertex, VertexId a, VertexId b)
        {
            var plan = plans[vertex]; var m = plan.Centre;
            if (!overruns.TryGetValue(plan.Faces[1], out var over)) return NewEdge(a, b, new Shape(positions[a], positions[b], null, Vector3D.Zero, double.Pi / 2, m));
            var (cap, wall, q) = (supports[plan.Faces[0]].Foot(m) - m, plan.Touch - m, over.Ends[vertex].Landing - m);
            var (from, to) = (positions[a] - m - q).Length <= tol ? (b, a) : (a, b);
            return NewEdge(from, to, new Shape(positions[from], positions[to], null, Vector3D.Zero,
                double.Atan2(q.Dot(wall) / wall.Dot(wall), q.Dot(cap) / cap.Dot(cap)), m, MitreAxis: wall));
        }
        VertexId Contact(VertexId vertex, EdgeId edge, FaceId face) =>
            spindles.TryGetValue(vertex, out var corner) && plans[vertex].Faces[0] == face
                ? corner.Ends[edge].Contact : passed.TryGetValue(edge, out var over) && over.Cap == face ? apexes[edge].Apex : contact[(vertex, face)];

        // Beside a passed edge a mitre has two pieces: from the walls' corner to where the short strip runs out, shared by
        // that strip, and from there to the cap.
        var halves = new Dictionary<VertexId, EdgeId>(); var joints = new Dictionary<EdgeId, EdgeId>();
        List<(EdgeId Edge, FaceId Face, VertexId Vertex)> PassedCut(VertexId vertex, Sharp s)
        {
            var over = passedAt[vertex]; var plan = plans[vertex]; var (apex, top) = apexes[over.Edge]; var flat = sharp[over.Edge].Flat;
            EdgeId Arc(VertexId from, VertexId to, Point3D m, Vector3D cap, Vector3D wall)
            {
                double At(Point3D p) => double.Atan2((p - m).Dot(wall) / wall.Dot(wall), (p - m).Dot(cap) / cap.Dot(cap));
                var (t0, t1) = (At(positions[from]), At(positions[to]));
                return NewEdge(from, to, flat ? new Shape(positions[from], positions[to], null, Vector3D.Zero, 0)
                    : new Shape(positions[from], positions[to], null, Vector3D.Zero, t1 - t0, m, MitreAxis: wall * double.Cos(t0) - cap * double.Sin(t0)));
            }
            var arm = supports[over.Cap].Foot(plan.Centre) - plan.Centre;
            if (!halves.TryGetValue(vertex, out var half)) halves[vertex] = half = Arc(apex, contact[(vertex, plan.Faces[1])], plan.Centre, arm, plan.Touch - plan.Centre);
            var pieces = new List<(EdgeId, FaceId, VertexId)> { (half, default, vertex) };
            if (s.Edge.Id != over.Edge && (over.Contact - over.Apex).Length > tol)
            {
                if (!joints.TryGetValue(over.Edge, out var joint)) joints[over.Edge] = joint = Arc(top, apex, over.Centre, arm, over.WallArm);
                pieces.Add((joint, default, vertex));
            }
            if (s.A.Face == over.Cap) pieces.Reverse();
            return pieces;
        }

        var ring = new Dictionary<(EdgeId Edge, FaceId Face), VertexId>();
        foreach (var s in sharp.Values.Where(s => s.Closed))
        {
            // A dome's pole stands on the axis, where the cap's point nearest the centre is.
            ring.Add((s.Edge.Id, s.A.Face), Touching(s.A.Face, Landed(s.Edge.StartVertexId, s.A.Face, s.A.Foot(s.Centre))));
            ring.Add((s.Edge.Id, s.B.Face), Touching(s.B.Face, Landed(s.Edge.StartVertexId, s.B.Face, s.B.Foot(s.Centre))));
        }

        // Rounded edges: contact edges on each face, the ball's cross-section at each end (shared where two strips
        // meet), and the strip.
        var along = new Dictionary<(EdgeId Edge, FaceId Face), List<(EdgeId Edge, bool Flipped)>>();
        var section = new Dictionary<(EdgeId Edge, VertexId Vertex), EdgeId>();
        var shared = new Dictionary<VertexId, EdgeId>();
        var cornerUse = new Dictionary<(EdgeId Edge, VertexId Vertex), bool>();
        var strips = new List<(Sharp Sharp, SurfaceGeometry Surface, bool Aligned)>();
        // Strip ends of several pieces, the edges those used up, and where the edges past them start.
        var slants = new Dictionary<(EdgeId Edge, VertexId Vertex), List<(EdgeId Edge, FaceId Face, VertexId Vertex)>>();
        var dropped = new HashSet<EdgeId>(); var skewed = new Dictionary<VertexId, (EdgeId Lower, EdgeId? Upper)>();
        var endAt = new Dictionary<(EdgeId Edge, VertexId Vertex), VertexId>();
        foreach (var s in sharp.Values.OrderBy(s => s.Edge.Id.Value))
        {
            var shape = s.Shape;
            if (s.Closed)
            {
                var c = shape.Center!.Value; var nu = shape.Normal;
                // A disc is used up to its centre; a ring to the circle halfway between its rims.
                FaceId? toPoint = null;
                foreach (var face in new[] { s.A, s.B })
                    if (collapsed.Contains(face.Face) && (positions[ring[(s.Edge.Id, face.Face)]] - Axial(positions[ring[(s.Edge.Id, face.Face)]], shape)).Length <= tol) toPoint = face.Face;
                foreach (var face in new[] { s.A, s.B })
                {
                    var v = ring[(s.Edge.Id, face.Face)]; var p = positions[v]; var centre = c + nu * (p - c).Dot(nu);
                    if (toPoint == face.Face) continue;
                    if (collapsed.Contains(face.Face))
                    {
                        if (crest.FirstOrDefault(x => x.Face == face.Face) is { Face: var f, Edge: var other } && f == face.Face)
                            along.Add((s.Edge.Id, f), [(other, built[other].Normal.Dot(nu) < 0)]);
                        else
                        {
                            var made = NewEdge(v, v, new Shape(p, p, centre, nu, Turn)); crest.Add((face.Face, made));
                            along.Add((s.Edge.Id, face.Face), [(made, false)]);
                        }
                        continue;
                    }
                    if ((p - centre).Length <= tol) return TooLarge(s.Radius, $"the contact with face {face.Face.Value} along circle edge {s.Edge.Id.Value} shrinks to a point");
                    along.Add((s.Edge.Id, face.Face), [(NewEdge(v, v, new Shape(p, p, centre, nu, Turn)), false)]);
                }
                var (a, b) = (ring[(s.Edge.Id, s.A.Face)], ring[(s.Edge.Id, s.B.Face)]);
                section.Add((s.Edge.Id, s.Edge.StartVertexId), NewEdge(a, b, s.Flat ? new Shape(positions[a], positions[b], null, Vector3D.Zero, 0)
                    : Cross(positions[a], positions[b], s.Centre, Unit(nu.Cross((toPoint == s.A.Face ? positions[b] : toPoint == s.B.Face ? positions[a] : s.Centre) - c)))));
                if (s.Flat)
                {
                    if (Flat(s, toPoint == s.A.Face ? positions[a] : s.A.Foot(s.Centre), toPoint == s.B.Face ? positions[b] : s.B.Foot(s.Centre), s.Centre, nu, c) is not ({ } cone, var alignedCone)) return NotSquare(s);
                    strips.Add((s, cone, alignedCone));
                    continue;
                }
                var axisCentre = c + nu * (s.Centre - c).Dot(nu); var major = (s.Centre - axisCentre).Length;
                if (toPoint is not null)
                {
                    var rimPoint = positions[toPoint == s.A.Face ? b : a];
                    strips.Add((s, SurfaceGeometry.FromSphere(new SphereSurface(s.Centre, Direction3D.Create(nu), s.Radius, Direction3D.Create(Flatten(rimPoint - s.Centre, nu)))), s.Side > 0));
                    continue;
                }
                if (major <= tol || major <= s.Radius + tol && !OnOuterTube(axisCentre, s.Centre, major, positions[a], positions[b]))
                    return TooLarge(s.Radius, $"the ball along circle edge {s.Edge.Id.Value} reaches the circle's axis");
                strips.Add((s, SurfaceGeometry.FromTorus(new TorusSurface(axisCentre, Direction3D.Create(nu), major, s.Radius, Direction3D.Create(s.Centre - axisCentre))), s.Side > 0));
                continue;
            }

            var (start, end) = (s.Edge.StartVertexId, s.Edge.EndVertexId);
            var (c0, c1) = (plans[start].Centre, plans[end].Centre);
            var spherical = sphericalStrips.TryGetValue(s.Edge.Id, out var collapsedFloor);
            if (spherical && s.Flat && !collapsed.Contains(collapsedFloor)) return TooLarge(s.Radius, $"the chamfer along circle edge {s.Edge.Id.Value} reaches the circle's axis");
            foreach (var face in new[] { s.A, s.B })
            {
                if (spherical && face.Face == collapsedFloor) continue;
                if (passed.TryGetValue(s.Edge.Id, out var over) && over.Cap == face.Face) { along.Add((s.Edge.Id, face.Face), []); continue; }
                var (v0, v1) = (Contact(start, s.Edge.Id, face.Face), Contact(end, s.Edge.Id, face.Face));
                var path = Trimmed(shape, positions[v0], positions[v1], tol);
                if (collapsed.Contains(face.Face))
                {
                    if (CrestEdges(face.Face, v0, v1, path) is { Count: > 0 } pieces) along.Add((s.Edge.Id, face.Face), pieces);
                    continue;
                }
                if (path is null) return TooLarge(s.Radius, $"the rounding uses up edge {s.Edge.Id.Value} on face {face.Face.Value}");
                along.Add((s.Edge.Id, face.Face), [(NewEdge(v0, v1, path), false)]);
            }
            // Between two used-up faces a strip has no length either: the corners at its ends meet along one arc.
            if (!along.ContainsKey((s.Edge.Id, s.A.Face)) && !along.ContainsKey((s.Edge.Id, s.B.Face)))
            {
                if (s.Flat || plans[start].Kind != VertexKind.Corner || plans[end].Kind != VertexKind.Corner)
                    return TooLarge(s.Radius, $"the rounding uses up edge {s.Edge.Id.Value}");
                var (a, b) = (contact[(start, s.A.Face)], contact[(start, s.B.Face)]);
                var arc = NewEdge(a, b, Cross(positions[a], positions[b], c0, shape.Tangent(c0)));
                section.Add((s.Edge.Id, start), arc); section.Add((s.Edge.Id, end), arc);
                cornerUse.Add((s.Edge.Id, start), false); cornerUse.Add((s.Edge.Id, end), true);
                continue;
            }
            foreach (var (vertex, centre) in new[] { (start, c0), (end, c1) })
            {
                if (spindles.TryGetValue(vertex, out var corner))
                {
                    section.Add((s.Edge.Id, vertex), corner.Ends[s.Edge.Id].Arc);
                    continue;
                }
                if (passedAt.ContainsKey(vertex))
                {
                    var cuts = PassedCut(vertex, s);
                    section.Add((s.Edge.Id, vertex), cuts[0].Edge); slants.Add((s.Edge.Id, vertex), cuts);
                    continue;
                }
                if (plans[vertex].Skew is { } skew)
                {
                    var (floor, low, high) = (contact[(vertex, plans[vertex].Faces[0])], contact[(vertex, skew.Early)], contact[(vertex, skew.Late)]);
                    if (!skewed.TryGetValue(vertex, out var seamed))
                    {
                        skewed[vertex] = seamed = (NewEdge(floor, low, skew.Lower), skew.Upper is { } upper ? NewEdge(low, high, upper) : null);
                        endAt[(plans[vertex].Kept, vertex)] = high;
                    }
                    List<(EdgeId Edge, FaceId Face, VertexId Vertex)> pieces = [(seamed.Lower, default, vertex)];
                    if (seamed.Upper is { } above && (s.A.Face == skew.Late || s.B.Face == skew.Late)) pieces.Add((above, skew.Early, vertex));
                    if (s.A.Face != plans[vertex].Faces[0]) pieces.Reverse();
                    section.Add((s.Edge.Id, vertex), pieces[0].Edge); slants.Add((s.Edge.Id, vertex), pieces);
                    continue;
                }
                var joined = plans[vertex].Kind is VertexKind.Junction or VertexKind.Mitre or VertexKind.Split;
                if (joined && shared.TryGetValue(vertex, out var existing)) { section.Add((s.Edge.Id, vertex), existing); continue; }
                var (a, b) = (contact[(vertex, s.A.Face)], contact[(vertex, s.B.Face)]);
                if (plans[vertex].Slant is { } slant)
                {
                    // Each plane cuts the strip's cylinder along its own ellipse about where the axis meets it.
                    var run = Unit(shape.End - shape.Start); var (ra, rb) = (s.A.Foot(centre) - centre, s.B.Foot(centre) - centre);
                    ra = Flatten(ra, run); rb = Unit(Flatten(rb, run) - ra * (rb.Dot(ra) / ra.Dot(ra))) * ra.Length;
                    double Around(Point3D p) => double.Atan2((p - centre).Dot(rb), (p - centre).Dot(ra));
                    var corners = slant.Points.Select((p, i) => i == 0 ? a : i == slant.Points.Count - 1 ? b : NewVertex(p)).ToArray();
                    foreach (var (moved, index) in slant.Moved) endAt[moved] = corners[index];
                    foreach (var gone in slant.Dropped) dropped.Add(gone);
                    var pieces = new List<(EdgeId Edge, FaceId Face, VertexId Vertex)>();
                    for (var i = 0; i < slant.Pieces.Count; i++)
                    {
                        var n = supports[slant.Pieces[i].Face].Outward(centre); var m = centre + run * ((supports[slant.Pieces[i].Face].Foot(centre) - centre).Dot(n) / run.Dot(n));
                        Vector3D Onto(Vector3D v) => v - run * (v.Dot(n) / run.Dot(n));
                        var (t0, t1) = (Around(slant.Points[i]), Around(slant.Points[i + 1]));
                        var arc = s.Flat ? new Shape(slant.Points[i], slant.Points[i + 1], null, Vector3D.Zero, 0)
                            : run.Cross(n).Length <= 1e-9 ? Cross(slant.Points[i], slant.Points[i + 1], m, run)
                            : new Shape(slant.Points[i], slant.Points[i + 1], null, Vector3D.Zero, t1 - t0, m, MitreAxis: Onto(rb * double.Cos(t0) - ra * double.Sin(t0)));
                        pieces.Add((NewEdge(corners[i], corners[i + 1], arc), slant.Pieces[i].Face, slant.Pieces[i].Vertex));
                    }
                    section.Add((s.Edge.Id, vertex), pieces[0].Edge); slants.Add((s.Edge.Id, vertex), pieces);
                    continue;
                }
                if (plans[vertex].Cut is { } exact)
                {
                    // The wall's cut runs its own way: start at whichever contact its domain starts at.
                    var forward = (exact.Authority.Evaluate(exact.Authority.Domain.Start) - positions[a]).Length < (exact.Authority.Evaluate(exact.Authority.Domain.Start) - positions[b]).Length;
                    var (from, to) = forward ? (a, b) : (b, a);
                    section.Add((s.Edge.Id, vertex), NewEdge(from, to, new Shape(positions[from], positions[to], null, Vector3D.Zero, 0, Certified: exact)));
                    continue;
                }
                var cut = s.Flat ? NewEdge(a, b, new Shape(positions[a], positions[b], null, Vector3D.Zero, 0))
                    : plans[vertex].Kind == VertexKind.Mitre ? MitreCut(vertex, a, b)
                    : NewEdge(a, b, Cross(positions[a], positions[b], centre,
                        shape.Tangent(spherical ? points[vertex] : shape.Arc ? Project(centre, shape) : centre)));
                section.Add((s.Edge.Id, vertex), cut);
                if (joined) shared.Add(vertex, cut);
            }
            if (s.Flat)
            {
                var still = collapsed.Contains(s.A.Face) || collapsed.Contains(s.B.Face) || passed.ContainsKey(s.Edge.Id);
                var run = still && !shape.Arc ? Unit(shape.End - shape.Start) : shape.Arc ? shape.Normal : Unit(c1 - c0);
                if (!still && !shape.Arc && (c1 - c0).Dot(shape.End - shape.Start) <= tol)
                    return TooLarge(s.Radius, $"the chamfer uses up edge {s.Edge.Id.Value}");
                var (a, b) = (positions[Contact(start, s.Edge.Id, s.A.Face)], positions[Contact(start, s.Edge.Id, s.B.Face)]);
                if (passedAt.ContainsKey(start)) (a, b) = (s.A.Foot(c0), s.B.Foot(c0));
                if (overruns.ContainsKey(s.A.Face)) a = s.A.Foot(c0);
                if (overruns.ContainsKey(s.B.Face)) b = s.B.Foot(c0);
                // At a mitre the contacts lie along the edge from one another: measure across it.
                if (!shape.Arc) b = a + Flatten(b - a, run);
                if (Flat(s, a, b, c0, run, shape.Arc ? shape.Center : null) is not ({ } flatSurface, var aligned)) return NotSquare(s);
                strips.Add((s, flatSurface, aligned));
            }
            else if (!shape.Arc)
            {
                // On the end of a used-up face the ball may turn on the spot: the strip still runs along its edge.
                var turns = passed.ContainsKey(s.Edge.Id) || (c1 - c0).Length <= tol && (collapsed.Contains(s.A.Face) || collapsed.Contains(s.B.Face));
                if (!turns && ((c1 - c0).Dot(shape.End - shape.Start) <= tol || Unit(c1 - c0).Cross(Unit(shape.End - shape.Start)).Length > 1e-7))
                    return TooLarge(s.Radius, $"the ball's path along edge {s.Edge.Id.Value} folds back");
                var run = turns ? shape.End - shape.Start : c1 - c0;
                var radial = positions[Contact(start, s.Edge.Id, s.A.Face)] - c0;
                if (turns || spindles.ContainsKey(start) || passedAt.ContainsKey(start) || plans[start].Skew is not null) radial = Flatten(radial, Unit(run));
                strips.Add((s, SurfaceGeometry.FromCylinder(new CylinderSurface(c0, Direction3D.Create(run), s.Radius, Direction3D.Create(radial))), s.Side > 0));
            }
            else if (spherical)
            {
                // The poles are kept off the outline or on its vertices: a dome's quarters meet at the pole, their rim on the equator.
                var dome = (collapsed.Contains(s.A.Face) || collapsed.Contains(s.B.Face)) && double.Abs(shape.Sweep) < double.Pi - 1e-9;
                var (axis, reference) = dome ? (shape.Normal, Unit(Flatten(shape.Start - c0, shape.Normal))) : (shape.Tangent(shape.At(0.5d)), shape.Normal);
                strips.Add((s, SurfaceGeometry.FromSphere(new SphereSurface(
                    c0, Direction3D.Create(axis), s.Radius, Direction3D.Create(reference))), s.Side > 0));
            }
            else
            {
                var c = shape.Center!.Value; var nu = shape.Normal; var axisCentre = c + nu * (c0 - c).Dot(nu); var major = (c0 - axisCentre).Length;
                if (major <= tol || major <= s.Radius + tol && !OnOuterTube(axisCentre, c0, major, s.A.Foot(c0), s.B.Foot(c0)))
                    return TooLarge(s.Radius, $"the ball along circle edge {s.Edge.Id.Value} reaches the circle's axis");
                strips.Add((s, SurfaceGeometry.FromTorus(new TorusSurface(axisCentre, Direction3D.Create(nu), major, s.Radius, Direction3D.Create(c0 - axisCentre))), s.Side > 0));
            }
        }

        // Kept edges, trimmed to wherever their ends went: a kept vertex, the contact on the face they share with a
        // strip that ends there, or the tangent faces' common contact.
        VertexId EndOf(EdgeId edge, VertexId vertex)
        {
            if (endAt.TryGetValue((edge, vertex), out var moved)) return moved;
            var plan = plans.GetValueOrDefault(vertex);
            if (plan is null || plan.Kind == VertexKind.Untouched) return Kept(vertex);
            var faces = kept[edge] is var k ? new[] { k.F0, k.F1 } : [];
            return contact[(vertex, faces.First(f => contact.ContainsKey((vertex, f))))];
        }
        // A riser that was run past: its far edge is where the strip lands, its other edges are gone.
        foreach (var (riser, over) in overruns)
            foreach (var (vertex, (_, foot)) in over.Ends) keep[foot] = over.Sharp.Closed ? ring[(over.Sharp.Edge.Id, riser)] : contact[(vertex, riser)];
        var keptEdges = new Dictionary<EdgeId, EdgeId>();
        var onCrest = new Dictionary<EdgeId, List<(EdgeId Edge, bool Flipped)>>();
        foreach (var edge in kept.Keys.Concat(seams.Keys.Where(e => !sharp.Values.Any(s => s.Closed && (s.A.Face == seams[e] || s.B.Face == seams[e])))).OrderBy(e => e.Value))
        {
            var original = topology.GetEdge(edge); var shape = shapes[edge];
            if (dropped.Contains(edge)) { onCrest.Add(edge, []); continue; }
            if (verbatim.Contains(edge)) continue;
            var beside = kept.TryGetValue(edge, out var sides)
                ? overruns.ContainsKey(sides.F0) ? sides.F0 : overruns.ContainsKey(sides.F1) ? sides.F1 : (FaceId?)null
                : overruns.ContainsKey(seams[edge]) ? seams[edge] : null;
            if (beside is { } riser)
            {
                var over = overruns[riser];
                if (edge != over.Far) { onCrest.Add(edge, []); continue; }
                var turned = over.Sharp.Closed ? shape.Normal.Dot(over.Sharp.Shape.Normal) < 0 : over.Ends[over.Sharp.Edge.StartVertexId].Foot != original.StartVertexId;
                onCrest.Add(edge, along[(over.Sharp.Edge.Id, riser)].Select(e => (e.Edge, turned)).ToList());
                continue;
            }
            var (v0, v1) = (EndOf(edge, original.StartVertexId), original.StartVertexId == original.EndVertexId ? EndOf(edge, original.StartVertexId) : EndOf(edge, original.EndVertexId));
            if (kept.TryGetValue(edge, out var between) && (collapsed.Contains(between.F0) ? between.F0 : collapsed.Contains(between.F1) ? between.F1 : (FaceId?)null) is { } gone)
            {
                onCrest.Add(edge, CrestEdges(gone, v0, v1, Trimmed(shape, positions[v0], positions[v1], tol)));
                continue;
            }
            var path = original.StartVertexId == original.EndVertexId ? shape with { Start = positions[v0], End = positions[v0] } : Trimmed(shape, positions[v0], positions[v1], tol);
            if (path is null)
                return Blaming(TooLarge(radii, $"the rounding uses up edge {edge.Value} from {shape.Start} to {shape.End}"),
                    new[] { original.StartVertexId, original.EndVertexId }.SelectMany(v => plans.GetValueOrDefault(v)?.Rounded ?? []));
            keptEdges.Add(edge, NewEdge(v0, v1, path));
        }

        // Every edge of a face left as it is, and every edge on a general curve, is taken over with its curve and interval.
        foreach (var edge in verbatim.OrderBy(e => e.Value))
        {
            var original = topology.GetEdge(edge); var binding = body.Bindings.GetEdgeBinding(edge);
            var made = builder.AddEdge(Kept(original.StartVertexId), Kept(original.EndVertexId)); var id = new CurveGeometryId(geometry.Curves.Count() + 1);
            foreach (var v in new[] { original.StartVertexId, original.EndVertexId })
                if ((positions[Kept(v)] - points[v]).Length > tol || plans.GetValueOrDefault(v) is { Kind: not VertexKind.Untouched })
                    return TooLarge(radii, $"the rounding runs into edge {edge.Value}");
            geometry.AddCurve(id, body.Geometry.GetCurve(binding.CurveGeometryId));
            bindings.AddEdgeBinding(binding with { EdgeId = made, CurveGeometryId = id });
            built.Add(made, shapes[edge]); keptEdges.Add(edge, made);
        }

        // Seams of faces whose rims are rounded: the generator between the contacts at either end.
        var seam = new Dictionary<EdgeId, EdgeId>();
        foreach (var (edge, face) in seams.Where(x => !keptEdges.ContainsKey(x.Key) && !overruns.ContainsKey(x.Value)))
        {
            var shape = shapes[edge];
            VertexId? Nearest(Point3D p) => sharp.Values.Where(s => s.Closed && (s.A.Face == face || s.B.Face == face)).Select(s => (Shape: s.Shape, Vertex: ring[(s.Edge.Id, face)]))
                .Concat(kept.Keys.Where(e => topology.GetEdge(e).StartVertexId == topology.GetEdge(e).EndVertexId && (kept[e].F0 == face || kept[e].F1 == face)).Select(e => (Shape: shapes[e], Vertex: builder.Model.GetEdge(keptEdges[e]).StartVertexId)))
                .OrderBy(x => double.Abs((p - x.Shape.Center!.Value).Dot(x.Shape.Normal))).Select(x => (VertexId?)x.Vertex).FirstOrDefault();
            if (Nearest(shape.Start) is not { } v0 || Nearest(shape.End) is not { } v1 || v0 == v1)
                return Refuse("uniform-rounding-edge-unsupported", $"seam edge {edge.Value} on face {face.Value} does not run between two circle edges");
            if ((positions[v1] - positions[v0]).Dot(shape.End - shape.Start) <= tol || Unit(positions[v1] - positions[v0]).Cross(Unit(shape.End - shape.Start)).Length > 1e-7)
                return TooLarge(radii, $"the rounding uses up face {face.Value} along its seam");
            seam.Add(edge, NewEdge(v0, v1, new Shape(positions[v0], positions[v1], null, Vector3D.Zero, 0)));
        }

        // Strips: the contact on A from the end back to the start, the section at the start across to B, the
        // contact on B, the section at the end back to A. Each section's direction from its own ends.
        var stripUse = new Dictionary<EdgeId, bool>();
        var stripLoops = new List<(bool Aligned, SurfaceGeometry Surface, List<(EdgeId, bool)> Loop)>();
        foreach (var (s, surface, aligned) in strips)
        {
            var a = along.GetValueOrDefault((s.Edge.Id, s.A.Face)) ?? [];
            var b = along.GetValueOrDefault((s.Edge.Id, s.B.Face)) ?? [];
            var first = section[(s.Edge.Id, s.Edge.StartVertexId)];
            var last = s.Closed ? first : section[(s.Edge.Id, s.Edge.EndVertexId)];
            VertexId At(VertexId vertex, FaceId face) => s.Closed ? ring[(s.Edge.Id, face)] : Contact(vertex, s.Edge.Id, face);
            var firstContact = At(s.Edge.StartVertexId, s.A.Face);
            var loop = new List<(EdgeId, bool)>();
            void AddSection(VertexId vertex, EdgeId cut, VertexId from)
            {
                if (slants.TryGetValue((s.Edge.Id, vertex), out var pieces))
                {
                    // The pieces run from the contact on the strip's first face to the one on its second; at the far end they are walked back.
                    var at = from;
                    foreach (var piece in vertex == s.Edge.StartVertexId ? pieces : Enumerable.Reverse(pieces))
                    {
                        var ends = builder.Model.GetEdge(piece.Edge); var reverse = ends.StartVertexId != at;
                        stripUse[piece.Edge] = reverse; loop.Add((piece.Edge, reverse)); at = reverse ? ends.StartVertexId : ends.EndVertexId;
                    }
                }
                else if (spindles.TryGetValue(vertex, out var corner))
                {
                    var reverse = StartOfEdge(corner.Mitre) != from;
                    if (!reverse) loop.Add((corner.Mitre, false));
                    loop.Add((cut, reverse));
                    if (reverse) loop.Add((corner.Mitre, true));
                    stripUse[cut] = reverse;
                }
                else
                {
                    stripUse[cut] = StartOfEdge(cut) != from;
                    loop.Add((cut, stripUse[cut]));
                }
            }
            loop.AddRange(Enumerable.Reverse(a).Select(e => (e.Edge, !e.Flipped)));
            AddSection(s.Edge.StartVertexId, first, firstContact);
            loop.AddRange(b.Select(e => (e.Edge, e.Flipped)));
            if (s.Closed) loop.Add((last, !stripUse[first]));
            else AddSection(s.Edge.EndVertexId, last, At(s.Edge.EndVertexId, s.B.Face));
            stripLoops.Add((aligned, surface, loop));
        }

        // Each loop's uses in walking order, from the new edges' shared vertices.
        List<(EdgeId Edge, bool Reversed)>? Chain(List<(EdgeId Edge, bool Reversed)> uses)
        {
            if (uses.Count == 0) return null;
            VertexId From((EdgeId Edge, bool Reversed) u) { var e = builder.Model.GetEdge(u.Edge); return u.Reversed ? e.EndVertexId : e.StartVertexId; }
            VertexId To((EdgeId Edge, bool Reversed) u) { var e = builder.Model.GetEdge(u.Edge); return u.Reversed ? e.StartVertexId : e.EndVertexId; }
            var rest = uses.ToList(); var ordered = new List<(EdgeId, bool)> { rest[0] }; rest.RemoveAt(0);
            while (rest.Count > 0)
            {
                // A circle closed on the vertex goes first: otherwise a seam's return would leave it behind.
                var next = rest.FindIndex(u => From(u) == To(ordered[^1]) && To(u) == From(u));
                // Then neither the way back along the edge just walked (a seam is walked both ways, and turning straight
                // back along it strands the rims beyond it, as on a hole wall whose rims are split into arcs)...
                // Nor back to the start while other uses remain: the loop would close early around them.
                if (next < 0 && rest.Count > 1) next = rest.FindIndex(u => From(u) == To(ordered[^1]) && u.Edge != ordered[^1].Item1 && To(u) != From(ordered[0]));
                if (next < 0) next = rest.FindIndex(u => From(u) == To(ordered[^1]) && u.Edge != ordered[^1].Item1);
                if (next < 0) next = rest.FindIndex(u => From(u) == To(ordered[^1]));
                if (next < 0) return null;
                ordered.Add(rest[next]); rest.RemoveAt(next);
            }
            return From(ordered[0]) == To(ordered[^1]) ? ordered : null;
        }

        foreach (var (vertex, corner) in spindles)
        {
            var arcs = plans[vertex].Rounded.Select(edge => corner.Ends[edge].Arc).ToArray();
            stripUse[corner.Rim] = !stripUse[arcs[0]];
            var loop = Chain([(arcs[0], !stripUse[arcs[0]]), (arcs[1], !stripUse[arcs[1]]), (corner.Rim, stripUse[corner.Rim])]);
            if (loop is null) return Refuse("uniform-rounding-spindle-invalid", $"the spindle at vertex {vertex.Value} does not close");
            NewFace([loop], SurfaceGeometry.FromTorus(corner.Torus), true);
        }

        // Original faces, trimmed: each edge replaced by its contact edge, kept edge or rebuilt seam, same
        // direction; a strip that ends on the face leaves its end section in the loop where the vertex was.
        var originalLoops = new Dictionary<FaceId, List<List<(EdgeId Edge, bool Reversed)>>>();
        foreach (var face in topology.Faces.Where(f => supports.ContainsKey(f.Id) && !inert.Contains(f.Id) && !collapsed.Contains(f.Id) && !overruns.ContainsKey(f.Id)).OrderBy(f => f.Id.Value))
        {
            var ends = plans.Where(p => p.Value.Kind is VertexKind.End or VertexKind.Wall && p.Value.Slant is null && p.Value.Faces[2] == face.Id)
                .Select(p => (Edge: section[(p.Value.Rounded[0], p.Key)], Vertex: p.Key)).ToList();
            ends.AddRange(slants.Values.SelectMany(p => p).Where(p => p.Face == face.Id).Select(p => (p.Edge, p.Vertex)));
            ends.AddRange(spindles.Where(p => plans[p.Key].Faces[0] == face.Id).Select(p => (p.Value.Rim, p.Key)));
            var loops = new List<List<(EdgeId Edge, bool Reversed)>>();
            foreach (var loop in oriented[face.Id])
            {
                IEnumerable<(EdgeId Edge, bool Reversed)> Mapped((EdgeId Edge, bool Reversed) u) =>
                    sphericalStrips.TryGetValue(u.Edge, out var floor) && floor == face.Id ? []
                    : seam.TryGetValue(u.Edge, out var rebuilt) ? [(rebuilt, u.Reversed)]
                    : keptEdges.TryGetValue(u.Edge, out var k) ? [(k, u.Reversed)]
                    : (onCrest.TryGetValue(u.Edge, out var pieces) ? pieces : along[(u.Edge, face.Id)]).Select(e => (e.Edge, u.Reversed ^ e.Flipped));
                var mapped = loop.SelectMany(Mapped).ToList();
                var touching = ends.Where(x => topology.Edges.Any(e => (e.StartVertexId == x.Vertex || e.EndVertexId == x.Vertex) && loop.Any(u => u.Edge == e.Id))).ToList();
                mapped.AddRange(touching.Select(x => (x.Edge, !stripUse[x.Edge])));
                var chained = Chain(mapped);
                if (chained is null)
                {
                    var walk = string.Join(" ", mapped.Select(u => { var e = builder.Model.GetEdge(u.Item1); return $"{u.Item1.Value}{(u.Item2 ? "-" : "+")}:{e.StartVertexId.Value}>{e.EndVertexId.Value}"; }));
                    return Refuse("uniform-rounding-edge-unsupported", $"a boundary of face {face.Id.Value} does not close after rounding ({walk})");
                }
                loops.Add(chained);
            }
            // Outer first: the loop enclosing the most area (in the plane; a curved face here has one loop).
            if (supports[face.Id].Kind == SurfaceGeometryKind.Plane && loops.Count > 1)
            {
                var plane = supports[face.Id].Surface.Plane!.Value;
                double Enclosed(List<(EdgeId Edge, bool Reversed)> loop) => double.Abs(Area(loop.SelectMany(u => { var pts = built[u.Edge].Points(24).ToList(); if (u.Reversed) pts.Reverse(); return pts.Take(pts.Count - 1); })
                    .Select(p => ((p - plane.Origin).Dot(plane.UAxis.ToVector()), (p - plane.Origin).Dot(plane.VAxis.ToVector()))).ToList()));
                loops = loops.OrderByDescending(Enclosed).ToList();
            }
            originalLoops.Add(face.Id, loops);
            NewFace(loops.Select(l => (IReadOnlyList<(EdgeId, bool)>)l).ToList(), supports[face.Id].Surface, supports[face.Id].Sense > 0);
        }

        // Faces left as they are: their own surface, loops and trims. A loop runs against its neighbours across each edge.
        var walked = originalLoops.Values.SelectMany(l => l).SelectMany(l => l).ToLookup(u => u.Edge, u => u.Reversed).ToDictionary(g => g.Key, g => g.First());
        var waiting = topology.Faces.Where(f => inert.Contains(f.Id)).OrderBy(f => f.Id.Value).ToList();
        while (waiting.Count > 0)
        {
            (Coedge Use, bool Known)[] Uses(Face f) => [.. f.LoopIds.SelectMany(l => topology.GetLoop(l).CoedgeIds).Select(topology.GetCoedge).Select(c => (c, walked.ContainsKey(keptEdges[c.EdgeId])))];
            var face = waiting.FirstOrDefault(f => Uses(f).Any(u => u.Known)) ?? waiting[0]; waiting.Remove(face);
            var flip = Uses(face).Where(u => u.Known).Select(u => walked[keptEdges[u.Use.EdgeId]] == u.Use.IsReversed).FirstOrDefault();
            var loopIds = new List<LoopId>(); var binding = body.Bindings.GetFaceBinding(face.Id);
            var sid = new SurfaceGeometryId(geometry.Surfaces.Count() + 1); geometry.AddSurface(sid, supports[face.Id].Surface);
            var trims = new List<(CoedgeId New, CoedgePcurveBinding Old)>(); var roles = new List<FaceBoundaryRole?>();
            foreach (var loopId in face.LoopIds)
            {
                var old = topology.GetLoop(loopId).CoedgeIds.Select(topology.GetCoedge).ToArray(); if (flip) Array.Reverse(old);
                var id = builder.AllocateLoopId(); var ids = old.Select(_ => builder.AllocateCoedgeId()).ToArray();
                for (var i = 0; i < ids.Length; i++)
                {
                    var edge = keptEdges[old[i].EdgeId]; var reversed = old[i].IsReversed ^ flip;
                    builder.AddCoedge(new(ids[i], edge, id, ids[(i + 1) % ids.Length], ids[(i + ids.Length - 1) % ids.Length], reversed));
                    walked[edge] = reversed;
                    if (body.Bindings.TryGetPcurveBinding(old[i].Id, out var trim)) trims.Add((ids[i], trim));
                }
                builder.AddLoop(new Loop(id, ids)); loopIds.Add(id);
                roles.Add(body.Bindings.TryGetFaceBoundaryRoleBinding(loopId, out var role) ? role.Role : null);
            }
            var made = builder.AddFace(loopIds); resultFaces.Add(made);
            bindings.AddFaceBinding(binding with { FaceId = made, SurfaceGeometryId = sid });
            for (var i = 0; i < loopIds.Count; i++) if (roles[i] is { } role) bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(made, loopIds[i], role));
            foreach (var (id, trim) in trims) bindings.AddPcurveBinding(trim with { CoedgeId = id, FaceId = made, SurfaceGeometryId = sid });
        }

        // A concave strip faces its own axis: the body's outward normal opposes the tube's.
        foreach (var (aligned, surface, loop) in stripLoops)
            NewFace([loop], surface, aligned);

        // Corners: the three sections, each against the direction its strip uses it.
        foreach (var (vertex, plan) in plans.Where(p => p.Value.Kind == VertexKind.Corner).OrderBy(p => p.Key.Value))
        {
            var ordered = Chain(plan.Rounded.Select(e => (section[(e, vertex)], cornerUse.TryGetValue((e, vertex), out var use) ? !use : !stripUse[section[(e, vertex)]])).ToList());
            if (ordered is null) return Refuse("uniform-rounding-vertex-unsupported", $"the corner at vertex {vertex.Value} does not close");
            // In a square corner the ball's axis runs to one contact, so the three arcs are lines of latitude and longitude
            // (the pole on a vertex); in any other it points out through the corner, keeping the poles off the outline.
            var out3 = plan.Faces.Select(f => Unit(supports[f].Outward(plan.Centre))).ToArray();
            var square = Enumerable.Range(0, 3).All(i => double.Abs(out3[i].Dot(out3[(i + 1) % 3])) < 1e-12);
            var axis = square ? out3.MaxBy(n => double.Abs(n.Z)) * plan.Side : Unit(out3.Aggregate(Vector3D.Zero, (n, f) => n + f));
            var reference = square ? out3.First(n => double.Abs(n.Dot(axis)) < 0.5) * plan.Side : Perpendicular(axis);
            NewFace([ordered], SurfaceGeometry.FromSphere(new SphereSurface(plan.Centre, Direction3D.Create(axis), plan.Radius, Direction3D.Create(reference))), plan.Side > 0);
        }

        // Every edge used once each way (a seam twice by one face).
        var wrong = builder.Model.Coedges.GroupBy(c => c.EdgeId).Where(g => g.Count() != 2 || g.First().IsReversed == g.Last().IsReversed).Select(g => g.Key.Value).ToArray();
        if (wrong.Length > 0) return Refuse("uniform-rounding-build-failed", $"the rounded body does not use edges {string.Join(", ", wrong.Take(8))} once each way");

        // Fit: the ball touches nothing beyond its own faces, and planar faces keep their loops simple.
        var refusal = Clearance(points, boundaries, oriented, tol, supports, sharp.Where(x => !passed.ContainsKey(x.Key)).ToDictionary(x => x.Key, x => x.Value), plans, [.. collapsed, .. overruns.Keys],
            inert.ToDictionary(f => f, f => BrepImportedEdgeFinish.FaceBox(body, f))) ?? Planar(radii, tol, supports, built, [.. verbatim.Select(e => keptEdges[e])], originalLoops, along.Values.SelectMany(l => l).Select(e => e.Edge).ToHashSet());
        if (refusal is not null) return new Outcome { Refusal = refusal };

        builder.AddBody([builder.AddShell(resultFaces)]);
        var result = new BrepBody(builder.Model, geometry, bindings, positions);
        var validation = BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true);
        // Within the face, or on its outline where it has a hole in the middle.
        Point3D On(FaceId face) => supports[face].Foot(boundaries[face][0].At(0.5) + boundaries[face].Aggregate(Vector3D.Zero, (v, e) => v + (e.At(0.5) - boundaries[face][0].At(0.5))) * (1d / boundaries[face].Length));
        UsedFace[] Used() => [.. collapsed.Concat(overruns.Keys).OrderBy(f => f.Value).Select(face =>
        {
            if (overruns.TryGetValue(face, out var over))
            {
                // The contact moves down the riser in proportion to the radius, until it reaches the plane beyond.
                var s = over.Sharp; var centre = s.Closed ? s.Centre : plans[s.Edge.StartVertexId].Centre;
                var riser = supports[face]; var foot = riser.Foot(centre);
                var top = s.Shape.Arc ? Project(foot, s.Shape) : s.Shape.Start + (s.Shape.End - s.Shape.Start) * ((foot - s.Shape.Start).Dot(s.Shape.End - s.Shape.Start) / (s.Shape.End - s.Shape.Start).Dot(s.Shape.End - s.Shape.Start));
                var (above, below) = (over.Floor.Inside(top), over.Floor.Inside(foot));
                return new UsedFace(face, s.Edge.Id, riser.Surface, On(face), s.Radius * above / (above - below));
            }
            var by = oriented[face].SelectMany(l => l).Where(u => sharp.ContainsKey(u.Edge)).Select(u => sharp[u.Edge]).MinBy(s => s.Radius)!;
            return new UsedFace(face, by.Edge.Id, supports[face].Surface, On(face), by.Radius);
        })];
        Sliver[] Slivers()
        {
            var found = new List<Sliver>();
            if (!consume) return [];
            foreach (var (face, loops) in originalLoops)
            {
                if (supports[face].Surface.Plane is not { } plane) continue;
                var beside = oriented[face].SelectMany(l => l).Select(u => u.Edge).FirstOrDefault(e => along.ContainsKey((e, face)));
                if (!sharp.ContainsKey(beside)) continue;
                var (area, length) = (0d, 0d);
                foreach (var (edge, reversed) in loops.SelectMany(l => l))
                {
                    var pts = built[edge].Points(48).ToArray();
                    for (var i = 0; i + 1 < pts.Length; i++)
                    {
                        area += (pts[i] - plane.Origin).Cross(pts[i + 1] - plane.Origin).Dot(plane.Normal.ToVector()) * (reversed ? -0.5 : 0.5);
                        length += (pts[i + 1] - pts[i]).Length;
                    }
                }
                // A long strip's area over half its outline is its width; a small compact face is not a sliver.
                var width = 2 * double.Abs(area) / length;
                if (width < SliverWidth && length > 20 * width) found.Add(new Sliver(face, beside, supports[face].Surface, On(face), width));
            }
            return [.. found];
        }
        return validation.IsSuccess ? new Outcome { Body = result, Consumed = Used(), Slivers = Slivers() }
            : Refuse("uniform-rounding-build-failed", string.Join("; ", validation.Diagnostics.Select(d => d.Message)));
    }

    /// <summary>
    /// Merges faces split on one plane into one face across their split edges: the lowest face id of each group
    /// stands for it, its loops are its members' uses without the split edges, re-chained, and every edge and blend
    /// refers to it. All members share the plane and its outward side, so their walking directions agree. Returns
    /// why it could not, or null.
    /// </summary>
    private static string? Merge(TopologyModel topology, List<EdgeId> split, Dictionary<FaceId, Support> supports,
        Dictionary<FaceId, List<List<(EdgeId Edge, bool Reversed)>>> oriented, Dictionary<EdgeId, Shape> shapes,
        Dictionary<EdgeId, Sharp> sharp, Dictionary<EdgeId, (FaceId F0, FaceId F1, double Side)> kept, Dictionary<FaceId, Shape[]> boundaries)
    {
        var parent = supports.Keys.ToDictionary(f => f, f => f);
        FaceId Root(FaceId f) { while (parent[f] != f) f = parent[f] = parent[parent[f]]; return f; }
        var faceOfUse = oriented.SelectMany(x => x.Value.SelectMany(l => l).Select(u => (u.Edge, Face: x.Key))).ToLookup(x => x.Edge, x => x.Face);
        foreach (var edge in split)
        {
            var faces = faceOfUse[edge].Select(Root).Distinct().OrderBy(f => f.Value).ToArray();
            for (var i = 1; i < faces.Length; i++) parent[faces[i]] = faces[0];
        }
        var absorbed = split.ToHashSet();
        foreach (var group in supports.Keys.GroupBy(Root).Where(g => g.Count() > 1).ToArray())
        {
            var root = group.Key;
            var uses = group.OrderBy(f => f.Value).SelectMany(f => oriented[f].SelectMany(l => l)).Where(u => !absorbed.Contains(u.Edge)).ToList();
            VertexId From((EdgeId Edge, bool Reversed) u) { var e = topology.GetEdge(u.Edge); return u.Reversed ? e.EndVertexId : e.StartVertexId; }
            VertexId To((EdgeId Edge, bool Reversed) u) { var e = topology.GetEdge(u.Edge); return u.Reversed ? e.StartVertexId : e.EndVertexId; }
            var loops = new List<List<(EdgeId, bool)>>();
            while (uses.Count > 0)
            {
                var loop = new List<(EdgeId Edge, bool Reversed)> { uses[0] }; uses.RemoveAt(0);
                while (From(loop[0]) != To(loop[^1]))
                {
                    // At a vertex where the merged face's boundary touches itself, keep to the use that turns the
                    // face's interior the same way: the one whose edge is not the reverse of the last.
                    var next = uses.FindIndex(u => From(u) == To(loop[^1]) && u.Edge != loop[^1].Edge);
                    if (next < 0) return $"faces {string.Join(", ", group.Select(f => f.Value))} lie on one plane, but their boundaries do not close once merged";
                    loop.Add(uses[next]); uses.RemoveAt(next);
                }
                loops.Add(loop);
            }
            foreach (var member in group) { if (member != root) { supports.Remove(member); oriented.Remove(member); boundaries.Remove(member); } }
            oriented[root] = loops;
            boundaries[root] = loops.SelectMany(l => l).Select(u => shapes[u.Item1]).ToArray();
        }
        foreach (var edge in split) { shapes.Remove(edge); kept.Remove(edge); }
        foreach (var (edge, k) in kept.ToArray()) kept[edge] = (Root(k.F0), Root(k.F1), k.Side);
        foreach (var s in sharp.Values) { s.A = supports[Root(s.A.Face)]; s.B = supports[Root(s.B.Face)]; }
        return null;
    }

    /// <summary>
    /// The end of a straight strip (floor and wall planes) where its floor runs out into a cylindrical wall that
    /// stands square to the floor and is tangent to the strip's wall along <paramref name="tangent"/>. The strip's
    /// wall contact ends on that tangent line one ball radius off the floor (where the strip touches the cylinder);
    /// its floor contact ends where it crosses the cylinder; between them the cylinder cuts the strip along an exact
    /// cylinder-cylinder curve, certified as a B-spline for export.
    /// </summary>
    private static Plan? WallEnd(VertexId vertex, Sharp s, Support floor, Support wall, Support across, Shape tangent,
        Dictionary<VertexId, Point3D> points, double side, double r, double tol, out string why)
    {
        why = "";
        if (s.Shape.Arc || tangent.Arc || floor.Kind != SurfaceGeometryKind.Plane || wall.Kind != SurfaceGeometryKind.Plane || across.Kind != SurfaceGeometryKind.Cylinder)
        { why = "a strip ends on a wall only along a straight edge between planes, against a cylinder"; return null; }
        var v = points[vertex];
        var cylinder = across.Surface.Cylinder!.Value; var axis = cylinder.Axis.ToVector();
        var nf = floor.Outward(v); var nw = wall.Outward(v);
        var u = Unit(tangent.End - tangent.Start);
        if (axis.Cross(nf).Length > 1e-9 || u.Cross(axis).Length > 1e-9)
        { why = $"the wall face {across.Face.Value} does not stand square to the floor face {floor.Face.Value}"; return null; }
        // Into the strip from this end, along the rounded edge.
        var other = s.Edge.StartVertexId == vertex ? s.Shape.End : s.Shape.Start;
        var d = Unit(other - v); var length = (other - v).Length;
        // Wall contact: on the tangent line, one radius outside (concave) or inside (convex) the floor.
        var touch = v + u * (-side * r / u.Dot(nf));
        var centre = touch - nw * (side * r);
        // Floor contact: the floor's contact line, where it first meets the cylinder going into the strip.
        var foot = floor.Foot(centre);
        var p = foot - cylinder.Origin; p -= axis * p.Dot(axis);
        var (bq, cq) = (p.Dot(d), p.Dot(p) - cylinder.Radius * cylinder.Radius);
        var disc = bq * bq - cq;
        if (disc < 0) { why = "the strip's floor contact never meets the wall"; return null; }
        var mu = new[] { -bq - double.Sqrt(disc), -bq + double.Sqrt(disc) }.Where(m => m > tol).DefaultIfEmpty(double.NaN).Min();
        if (!(mu < length - tol)) { why = "the wall cuts the strip off beyond the rounded edge's far end"; return null; }
        var reach = foot + d * mu;
        // The cut: the wall's cylinder as host, the strip's as cutter, over the section between the two contacts.
        var tool = new CylinderSurface(centre, Direction3D.Create(d), r, Direction3D.Create(nw));
        double Angle(Point3D q)
        {
            var x = Unit(d); var z = axis; var y = z.Cross(x);
            var rel = q - centre; rel -= x * rel.Dot(x);
            return double.Atan2(rel.Dot(z), rel.Dot(y));
        }
        var (tq, tt) = (Angle(reach), Angle(touch));
        tt = tq + double.Ieee754Remainder(tt - tq, 2 * double.Pi);
        var domain = new ParameterInterval(double.Min(tq, tt), double.Max(tq, tt));
        QualifiedCylinderIntersectionRepresentation? best = null;
        foreach (var branch in new[] { CylinderIntersectionBranch.PositiveCutterAxis, CylinderIntersectionBranch.NegativeCutterAxis })
        {
            var curve = CylinderCylinderIntersectionCurve.CreateOffset(cylinder, tool, branch, domain);
            if (!curve.IsSuccess) { why = string.Join("; ", curve.Diagnostics.Select(x => x.Message)); continue; }
            var lo = curve.Value.Evaluate(domain.Start); var hi = curve.Value.Evaluate(domain.End);
            var ends = new[] { reach, touch };
            if (ends.Min(e => (e - lo).Length) > 1e3 * tol || ends.Min(e => (e - hi).Length) > 1e3 * tol) continue;
            var realized = CylinderIntersectionCurveRealizer.Realize(curve.Value);
            if (!realized.IsSuccess) { why = string.Join("; ", realized.Diagnostics.Select(x => x.Message)); return null; }
            best = realized.Value; break;
        }
        if (best is null) { why = why.Length > 0 ? why : "the wall's cut does not run between the strip's contacts"; return null; }
        return new Plan
        {
            Kind = VertexKind.Wall, Centre = centre, Faces = [s.A.Face, s.B.Face, across.Face], Rounded = [s.Edge.Id], Side = side,
            Radius = r, Touch = touch, Reach = reach, Floor = floor.Face, Cut = best,
        };
    }

    /// <summary>The same line or circle between new ends, still running the original way; null if it folded.</summary>
    private static Shape? Trimmed(Shape shape, Point3D p0, Point3D p1, double tol)
    {
        if (!shape.Arc)
            return (p1 - p0).Dot(shape.End - shape.Start) > tol * (shape.End - shape.Start).Length ? new Shape(p0, p1, null, Vector3D.Zero, 0) : null;
        var c = shape.Center!.Value; var nu = shape.Normal; var centre = c + nu * (p0 - c).Dot(nu);
        var sweep = Angle(p0 - centre, p1 - centre, nu);
        return (p0 - centre).Length > tol && sweep > 1e-9 && double.Abs(sweep - shape.Sweep) < double.Pi / 2 ? new Shape(p0, p1, centre, nu, sweep) : null;
    }

    /// <summary>The ball centre at the given signed inward distances from three faces (negative: outside, across
    /// concave edges; zero: on the face), by Newton on their distance functions (whose gradients are the inward
    /// normals); exact in one step on planes.</summary>
    private static Point3D? Centre(Support[] faces, Point3D vertex, double[] targets, double tol)
    {
        var x = vertex - Unit(faces.Zip(targets).Where(p => p.Second != 0).Aggregate(Vector3D.Zero, (n, p) => n + p.First.Outward(vertex))) * targets[0];
        for (var i = 0; i < 60; i++)
        {
            var rows = faces.Select(f => f.Outward(x) * -1).ToArray();
            var residual = faces.Select((f, k) => f.Inside(x) - targets[k]).ToArray();
            if (residual.All(r => double.Abs(r) <= tol * 1e-3)) return x;
            var det = rows[0].Dot(rows[1].Cross(rows[2]));
            if (double.Abs(det) < 1e-12) return null;
            var step = (rows[1].Cross(rows[2]) * -residual[0] + rows[2].Cross(rows[0]) * -residual[1] + rows[0].Cross(rows[1]) * -residual[2]) * (1 / det);
            x += step;
        }
        return faces.Select((f, k) => double.Abs(f.Inside(x) - targets[k])).All(r => r <= tol) ? x : null;
    }

    /// <summary>Where two strips meet across a tangent edge: the ball touching the tangent faces at one point of
    /// the edge and the common face, found along the edge from the vertex.</summary>
    private static Point3D? Junction(Support common, Support tangent, Point3D vertex, Vector3D along, double target, double tol)
    {
        Point3D Ball(double s) { var q = vertex + along * s; return q - tangent.Outward(q) * target; }
        // A plane against a planar or cylindrical generator gives a linear offset equation.
        // Solve it directly so a split in a straight contact rail stays collinear.
        if (common.Kind == SurfaceGeometryKind.Plane && (tangent.Kind == SurfaceGeometryKind.Plane
            || tangent.Surface.Cylinder is { } cylinder && cylinder.Axis.ToVector().Cross(along).Length < 1e-12))
        {
            var first = Ball(0);
            var slope = -common.Outward(vertex).Dot(along);
            if (double.Abs(slope) > 1e-12)
                return first + along * ((target - common.Inside(first)) / slope);
        }
        var t = 0d;
        for (var i = 0; i < 60; i++)
        {
            var f = common.Inside(Ball(t)) - target;
            if (double.Abs(f) <= tol * 1e-3) return Ball(t);
            var h = 1e-6 * (double.Abs(target) + double.Abs(t));
            var slope = (common.Inside(Ball(t + h)) - common.Inside(Ball(t - h))) / (2 * h);
            if (double.Abs(slope) < 1e-12) return null;
            t -= f / slope;
        }
        return null;
    }

    /// <summary>The ball centre at signed inward distance <paramref name="radius"/> from two coaxial faces, in the
    /// half-plane at the meridian.</summary>
    private static Point3D? Meridian(Support a, Support b, Point3D centre, Vector3D axis, Vector3D meridian, Point3D onEdge, double radius, double tol, double rho0)
    {
        var start = centre + meridian * rho0;
        var guess = start - Unit(a.Outward(start) + b.Outward(start)) * radius;
        var (rho, z) = ((guess - centre).Dot(meridian), (guess - centre).Dot(axis));
        for (var i = 0; i < 60; i++)
        {
            var x = centre + meridian * rho + axis * z;
            var (ra, rb) = (a.Inside(x) - radius, b.Inside(x) - radius);
            if (double.Abs(ra) <= tol * 1e-3 && double.Abs(rb) <= tol * 1e-3) return x;
            var (ga, gb) = (a.Outward(x) * -1, b.Outward(x) * -1);
            var (j00, j01, j10, j11) = (ga.Dot(meridian), ga.Dot(axis), gb.Dot(meridian), gb.Dot(axis));
            var det = j00 * j11 - j01 * j10;
            if (double.Abs(det) < 1e-12) return null;
            rho -= (ra * j11 - rb * j01) / det; z -= (rb * j00 - ra * j10) / det;
        }
        return null;
    }

    /// <summary>Opposite sides of a uniformly rounded wall have the same ball path. Only pair complete
    /// tangent chains. A single coincident rail or a different return round cannot certify the wall.</summary>
    private static Dictionary<EdgeId, Sharp> PairedWallRounds(Dictionary<EdgeId, Sharp> sharp, Dictionary<VertexId, Plan> plans,
        Dictionary<FaceId, Support> supports, Dictionary<FaceId, List<List<(EdgeId Edge, bool Reversed)>>> oriented, double tol)
    {
        var pairs = new Dictionary<EdgeId, Sharp>();
        if (!sharp.Values.Any(s => s.Side < 0) || !sharp.Values.Any(s => s.Side > 0)) return pairs;

        // Original cap loops may store their edges in either order, independently of coedge sense.
        var rims = new List<Sharp[]>();
        foreach (var (face, loops) in oriented)
        {
            if (supports[face].Kind != SurfaceGeometryKind.Plane || loops is not [var loop] || loop.Count < 2) continue;
            bool Junction(VertexId id) => plans[id].Kind == VertexKind.Junction && plans[id].Faces[0] == face;
            if (loop.Any(u => !sharp.TryGetValue(u.Edge, out var s) || !Junction(s.Edge.StartVertexId) || !Junction(s.Edge.EndVertexId))) continue;
            var rim = loop.Select(u => sharp[u.Edge]).ToArray();
            if (rim.All(s => s.Side == rim[0].Side && double.Abs(s.Radius - rim[0].Radius) <= tol))
                rims.Add(rim);
        }

        bool Matches(Sharp outer, Sharp inner)
        {
            var a = plans[outer.Edge.StartVertexId].Centre;
            var b = plans[outer.Edge.EndVertexId].Centre;
            var c = plans[inner.Edge.StartVertexId].Centre;
            var d = plans[inner.Edge.EndVertexId].Centre;
            var sameEnds = (a - c).Length <= tol && (b - d).Length <= tol;
            var oppositeEnds = (a - d).Length <= tol && (b - c).Length <= tol;
            if (outer.Shape.Arc != inner.Shape.Arc || (a - b).Length <= tol || !(sameEnds || oppositeEnds)) return false;

            // For square shoulders the offset at the edge midpoint is the sum of the two normal offsets.
            // This third point distinguishes the two arcs between the same ends.
            var p = outer.Shape.At(0.5);
            var q = inner.Shape.At(0.5);
            var x = outer.A.Outward(p);
            var y = outer.B.Outward(p);
            var u = inner.A.Outward(q);
            var v = inner.B.Outward(q);
            return double.Abs(x.Dot(y)) < 1e-9 && double.Abs(u.Dot(v)) < 1e-9
                && ((x + u).Length < 1e-9 && (y + v).Length < 1e-9 || (x + v).Length < 1e-9 && (y + u).Length < 1e-9)
                && (p - q - (x + y) * (outer.Radius - inner.Radius)).Length <= tol;
        }

        foreach (var outer in rims.Where(r => r[0].Side > 0))
        {
            var n = outer.Length;
            var matches = (from inner in rims
                           where inner.Length == n && inner[0].Side < 0 && inner[0].Radius + tol < outer[0].Radius
                           from offset in Enumerable.Range(0, n)
                           where Matches(outer[0], inner[offset])
                           from step in n == 2 ? new[] { 1 } : new[] { 1, -1 }
                           where Enumerable.Range(1, n - 1).All(i => Matches(outer[i], inner[(offset + step * i + n) % n]))
                           select (inner, offset, step)).Take(2).ToArray();
            if (matches is not [var match]) continue;
            for (var i = 0; i < n; i++) pairs.Add(outer[i].Edge.Id, match.inner[(match.offset + match.step * i + n) % n]);
        }
        return pairs;
    }

    /// <summary>Sampled ball centres along every strip and at every corner stay further than r from each face that
    /// is not one of their own (a strip's own include the face it ends on and the faces it meets tangentially),
    /// wherever that face actually is.</summary>
    private static Refusal? Clearance(Dictionary<VertexId, Point3D> points, Dictionary<FaceId, Shape[]> boundaries, Dictionary<FaceId, List<List<(EdgeId Edge, bool Reversed)>>> oriented,
        double tol, Dictionary<FaceId, Support> supports,
        Dictionary<EdgeId, Sharp> sharp, Dictionary<VertexId, Plan> plans, HashSet<FaceId> used,
        Dictionary<FaceId, (Point3D Low, Point3D High)> inert)
    {
        var paired = PairedWallRounds(sharp, plans, supports, oriented, tol);
        // On the spine of a used-up face the ball touches the faces on every side of it at once, and past a riser it dips
        // into the plane beyond.
        var around = used.ToDictionary(f => f, f => oriented[f].SelectMany(l => l).SelectMany(u => oriented.Where(o => o.Value.Any(l => l.Any(x => x.Edge == u.Edge))).Select(o => o.Key)).Distinct().ToArray());
        FaceId[] With(FaceId[] own) => own.Any(used.Contains) ? [.. own.Concat(own.Where(used.Contains).SelectMany(f => around[f])).Distinct()] : own;
        // What the rounding cuts away or fills at a section lies within its corners: the ball's contacts and the edge.
        Point3D[] Corners(Sharp s, Point3D centre) => [s.A.Foot(centre), s.B.Foot(centre), s.Shape.Arc ? Project(centre, s.Shape)
            : s.Shape.Start + (s.Shape.End - s.Shape.Start) * ((centre - s.Shape.Start).Dot(s.Shape.End - s.Shape.Start) / (s.Shape.End - s.Shape.Start).Dot(s.Shape.End - s.Shape.Start))];
        IEnumerable<(Point3D Centre, Point3D[] Corners, FaceId[] Own, string Where, double Radius, EdgeId[] Edges)> Samples()
        {
            foreach (var s in sharp.Values)
            {
                if (s.Closed)
                {
                    var c = s.Shape.Center!.Value;
                    for (var i = 0; i < 24; i++) yield return (Rotate(s.Centre, c, s.Shape.Normal, Turn * i / 24), Corners(s, Rotate(s.Centre, c, s.Shape.Normal, Turn * i / 24)), [s.A.Face, s.B.Face], $"along edge {s.Edge.Id.Value}", s.Radius, [s.Edge.Id]);
                    continue;
                }
                var (p0, p1) = (plans[s.Edge.StartVertexId], plans[s.Edge.EndVertexId]);
                var own = new[] { s.A.Face, s.B.Face }.Concat(new[] { p0, p1 }.Where(p => p.Kind is VertexKind.End or VertexKind.Junction or VertexKind.Mitre or VertexKind.Wall).SelectMany(p => p.Faces)).Distinct().ToArray();
                if (paired.TryGetValue(s.Edge.Id, out var inner))
                    own = [.. own, .. plans[inner.Edge.StartVertexId].Faces, .. plans[inner.Edge.EndVertexId].Faces];
                var (c0, c1) = (p0.Centre, p1.Centre);
                for (var i = 1; i < 8; i++)
                {
                    var t = i / 8d;
                    var at = !s.Shape.Arc ? c0 + (c1 - c0) * t : Rotate(c0, s.Shape.Center!.Value, s.Shape.Normal, Angle(c0 - Axial(c0, s.Shape), c1 - Axial(c0, s.Shape), s.Shape.Normal) * t);
                    yield return (at, Corners(s, at), own, $"along edge {s.Edge.Id.Value}", s.Radius, [s.Edge.Id]);
                }
            }
            foreach (var (vertex, plan) in plans.Where(p => p.Value.Kind == VertexKind.Corner)) yield return (plan.Centre, [.. plan.Faces.Select(f => supports[f].Foot(plan.Centre)), points[vertex]], plan.Faces, $"at vertex {vertex.Value}", plan.Radius, plan.Rounded);
        }
        // Each sample is checked against every face on its own: concurrently, the first refusal in sample order kept.
        var faces = supports.ToArray();
        var refusals = Execution.KernelParallel.Map(Samples().ToArray(), sample =>
        {
            var (centre, corners, faceSet, where, ball, edges) = sample; var own = With(faceSet);
            var middle = corners.Length == 3 ? corners[0] + (corners[1] - corners[0]) * 0.5 : corners[0] + corners.Aggregate(Vector3D.Zero, (v, p) => v + (p - corners[0])) * (1d / corners.Length);
            var reach = corners.Max(p => (p - middle).Length);
            foreach (var (face, support) in faces)
            {
                if (own.Contains(face)) continue;
                if (inert.TryGetValue(face, out var box))
                {
                    // Only its box is known, and what the rounding changes must keep out of it.
                    var (dx, dy, dz) = (double.Max(double.Max(box.Low.X - middle.X, middle.X - box.High.X), 0), double.Max(double.Max(box.Low.Y - middle.Y, middle.Y - box.High.Y), 0),
                        double.Max(double.Max(box.Low.Z - middle.Z, middle.Z - box.High.Z), 0));
                    if (double.Sqrt(dx * dx + dy * dy + dz * dz) > reach + tol) continue;
                    return TooLarge(ball, $"the ball {where} may reach face {face.Value}, a {support.Kind} the rounding cannot measure").Refusal! with { Edges = edges };
                }
                // A foot inside the face lies in the face's box, so a box farther than the ball cannot be reached.
                if (BoundaryBox.Of(boundaries[face]).Distance(centre) > ball + tol) continue;
                var foot = support.Foot(centre);
                // Touching counts: a ball that touches a third face leaves a face pinched to nothing there.
                if ((foot - centre).Length > ball + tol) continue;
                if (!InsideFace(support, boundaries[face], foot)) continue;
                // The far side of a thin plate or a narrow slot: the ball dips into it, what the rounding changes does not.
                if (support.Kind == SurfaceGeometryKind.Plane && (corners.All(p => support.Inside(p) > tol) || corners.All(p => support.Inside(p) < -tol))) continue;
                if ((support.Foot(middle) - middle).Length > reach + tol) continue;
                return TooLarge(ball, $"the ball {where} reaches face {face.Value}").Refusal! with { Edges = edges };
            }
            return null;
        });
        return refusals.FirstOrDefault(refusal => refusal is not null);
    }

    private static bool Encloses(List<(double X, double Y)> outline, (double X, double Y) p)
    {
        var inside = false;
        for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
            if (outline[i].Y > p.Y != outline[j].Y > p.Y && p.X < (outline[j].X - outline[i].X) * (p.Y - outline[i].Y) / (outline[j].Y - outline[i].Y) + outline[i].X) inside = !inside;
        return inside;
    }

    /// <summary>Each planar face's new loops keep their winding, do not cross one another, and keep its holes inside it.</summary>
    private static Refusal? Planar(double[] radii, double tol, Dictionary<FaceId, Support> supports,
        Dictionary<EdgeId, Shape> built, HashSet<EdgeId> verbatim, Dictionary<FaceId, List<List<(EdgeId Edge, bool Reversed)>>> loops, HashSet<EdgeId> contacts)
    {
        // Faces are checked on their own: concurrently, the first refusal in face order kept.
        return Execution.KernelParallel.Map(loops.ToArray(), entry => PlanarFace(entry.Key, entry.Value)).FirstOrDefault(refusal => refusal is not null);

        Refusal? PlanarFace(FaceId face, List<List<(EdgeId Edge, bool Reversed)>> newLoops)
        {
            if (supports[face].Kind != SurfaceGeometryKind.Plane) return null;
            var plane = supports[face].Surface.Plane!.Value;
            var (u, v, n) = (plane.UAxis.ToVector(), plane.VAxis.ToVector(), plane.Normal.ToVector());
            (double X, double Y) Flat(Point3D p) => ((p - plane.Origin).Dot(u), (p - plane.Origin).Dot(v));
            List<(double X, double Y)> Polyline(IEnumerable<(Shape Shape, bool Reversed)> edges) =>
                edges.SelectMany(e => { var pts = e.Shape.Points(24).ToList(); if (e.Reversed) pts.Reverse(); return pts.Take(pts.Count - 1); }).Select(Flat).ToList();
            var total = 0d;
            var segments = new List<((double X, double Y) P, (double X, double Y) Q, EdgeId Edge)>();
            var outlines = new List<List<(double X, double Y)>>();
            for (var i = 0; i < newLoops.Count; i++)
            {
                var polyline = Polyline(newLoops[i].Select(e => (built[e.Edge], e.Reversed)));
                outlines.Add(polyline);
                if (double.Abs(Area(polyline)) <= tol * tol)
                    return TooLarge(radii, $"the rounding shrinks a boundary of face {face.Value} to nothing").Refusal;
                total += Area(polyline);
                foreach (var (edge, reversed) in newLoops[i])
                {
                    var pts = built[edge].Points(24).Select(Flat).ToList();
                    for (var k = 0; k + 1 < pts.Count; k++) segments.Add((pts[k], pts[k + 1], edge));
                }
            }
            // Walked with the interior on the left, the loops enclose a positive area about the outward normal.
            if (total * supports[face].Sense <= tol * tol)
                return TooLarge(radii, $"the rounding turns face {face.Value} inside out").Refusal;
            // Exactly, where a strip's edge comes near another: boundaries that only touch pinch the face to nothing there.
            var edges = newLoops.SelectMany(l => l).Select(e => e.Edge).Distinct().ToArray();
            for (var i = 0; i < edges.Length; i++)
                for (var j = i + 1; j < edges.Length; j++)
                    if ((contacts.Contains(edges[i]) || contacts.Contains(edges[j])) && Meet(built[edges[i]], built[edges[j]], n, tol))
                        return TooLarge(radii, $"the rounding makes the boundaries of face {face.Value} touch").Refusal;
            // Sweep in x: only segments whose x-extents overlap (within the tolerance) can cross.
            var order = Enumerable.Range(0, segments.Count).OrderBy(k => double.Min(segments[k].P.X, segments[k].Q.X)).ToArray();
            for (var a = 0; a < order.Length; a++)
            {
                var i = order[a];
                var maxX = double.Max(segments[i].P.X, segments[i].Q.X) + 2 * tol;
                for (var b = a + 1; b < order.Length; b++)
                {
                    var j = order[b];
                    if (double.Min(segments[j].P.X, segments[j].Q.X) > maxX) break;
                    if (segments[i].Edge != segments[j].Edge && !(verbatim.Contains(segments[i].Edge) && verbatim.Contains(segments[j].Edge)) && Crosses(segments[i].P, segments[i].Q, segments[j].P, segments[j].Q, tol))
                        return TooLarge(radii, $"the rounding makes the boundaries of face {face.Value} cross").Refusal;
                }
            }
            // Boundaries that do not meet can still have passed one another: a hole whose whole mouth the round covers.
            var around = outlines.Where(o => Area(o) * supports[face].Sense > 0).ToArray();
            if (outlines.Any(hole => Area(hole) * supports[face].Sense < 0 && !around.Any(outer => Encloses(outer, hole[0]))))
                return TooLarge(radii, $"the rounding covers a hole in face {face.Value}").Refusal;
            return null;
        }
    }

    /// <summary>Whether two lines or arcs in one plane cross or touch anywhere but at a shared end.</summary>
    private static bool Meet(Shape a, Shape b, Vector3D n, double tol)
    {
        if (a.Curve is not null || b.Curve is not null || a.Mitre is not null || b.Mitre is not null || a.Certified is not null || b.Certified is not null || !a.Arc && !b.Arc) return false;
        if (!a.Arc) (a, b) = (b, a);
        var c = a.Center!.Value; var r = (a.Start - c).Length;
        Point3D middle; Vector3D along; double half;
        if (!b.Arc)
        {
            along = Unit(b.End - b.Start); middle = b.Start + along * (c - b.Start).Dot(along);
            var d = (middle - c).Length;
            if (d > r + tol) return false;
            half = double.Sqrt(double.Max(0, (r - d) * (r + d)));
        }
        else
        {
            var q = b.Center!.Value; var s = (b.Start - q).Length; var d = (q - c).Length;
            if (d <= tol || d > r + s + tol || d < double.Abs(r - s) - tol) return false;
            var to = Unit(q - c); var x = (d * d + r * r - s * s) / (2 * d);
            middle = c + to * x; along = n.Cross(to); half = double.Sqrt(double.Max(0, (r - x) * (r + x)));
        }
        // Tangent neighbours run close together near the end they share.
        var near = double.Sqrt(32 * r * tol) + tol;
        var shared = new[] { a.Start, a.End }.Where(p => (p - b.Start).Length <= tol || (p - b.End).Length <= tol).ToArray();
        return new[] { middle + along * half, middle - along * half }.Any(p => On(a, p) && On(b, p) && shared.All(e => (e - p).Length > near));

        bool On(Shape s, Point3D p)
        {
            if (!s.Arc) { var t = (p - s.Start).Dot(Unit(s.End - s.Start)); return t >= -tol && t <= (s.End - s.Start).Length + tol; }
            if ((p - s.Start).Length <= tol || (p - s.End).Length <= tol) return true;
            return Angle(s.Start - s.Center!.Value, p - s.Center!.Value, s.Normal) <= s.Sweep;
        }
    }

    /// <summary>Whether a point is inside the body: the parity of a ray at a generic direction against every face,
    /// each hit on a face's surface counted when it lies inside that face.</summary>
    private static bool Inside(IEnumerable<Support> faces, Dictionary<FaceId, Shape[]> boundaries, Point3D x)
    {
        var d = Unit(new Vector3D(0.5772156649, 0.6180339887, 0.5335));
        var crossings = 0;
        foreach (var face in faces)
        {
            var boundary = boundaries[face.Face];
            // A face lies within the box of its boundary; a ray that misses the box cannot cross the face.
            if (BoundaryBox.Of(boundary).Misses(x, d)) continue;
            foreach (var t in Hits(face, x, d))
                if (t > 0 && InsideFace(face, boundary, x + d * t)) crossings++;
        }
        return crossings % 2 == 1;
    }

    /// <summary>A box holding a face's boundary, and so the face: arcs by their whole circles, mitred arcs by their
    /// parallelograms. A boundary with a certified intersection curve gets no box.</summary>
    private sealed class BoundaryBox
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Shape[], BoundaryBox> Table = new();
        private readonly Point3D low, high;
        private readonly bool bounded;

        private BoundaryBox(Shape[] boundary)
        {
            var (lx, ly, lz, hx, hy, hz) = (double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity,
                double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
            void Grow(Point3D p, double r = 0)
            {
                lx = double.Min(lx, p.X - r); ly = double.Min(ly, p.Y - r); lz = double.Min(lz, p.Z - r);
                hx = double.Max(hx, p.X + r); hy = double.Max(hy, p.Y + r); hz = double.Max(hz, p.Z + r);
            }
            bounded = boundary.Length > 0;
            foreach (var shape in boundary)
            {
                if (shape.Certified is not null || shape.Curve is not null) { bounded = false; break; }
                Grow(shape.Start); Grow(shape.End);
                if (shape.Mitre is { } m) { Grow(m); Grow(shape.Start + (shape.End - m)); }
                else if (shape.Center is { } c) Grow(c, (shape.Start - c).Length);
            }
            var margin = 1e-7 + 1e-9 * double.Max(double.Max(hx - lx, hy - ly), hz - lz);
            (low, high) = (new(lx - margin, ly - margin, lz - margin), new(hx + margin, hy + margin, hz + margin));
        }

        public static BoundaryBox Of(Shape[] boundary) => Table.GetValue(boundary, static b => new BoundaryBox(b));

        /// <summary>The distance from a point to the box: zero inside it, and nothing for a boundary with no box.</summary>
        public double Distance(Point3D p)
        {
            if (!bounded) return 0d;
            var dx = double.Max(double.Max(low.X - p.X, p.X - high.X), 0d);
            var dy = double.Max(double.Max(low.Y - p.Y, p.Y - high.Y), 0d);
            var dz = double.Max(double.Max(low.Z - p.Z, p.Z - high.Z), 0d);
            return double.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>Whether the ray from x along d, for t > 0, keeps out of the box.</summary>
        public bool Misses(Point3D x, Vector3D d)
        {
            if (!bounded) return false;
            double enter = 0, leave = double.PositiveInfinity;
            return !Slab(x.X, d.X, low.X, high.X) || !Slab(x.Y, d.Y, low.Y, high.Y) || !Slab(x.Z, d.Z, low.Z, high.Z);

            bool Slab(double origin, double direction, double min, double max)
            {
                if (double.Abs(direction) < 1e-300) return origin >= min && origin <= max;
                var (t0, t1) = ((min - origin) / direction, (max - origin) / direction);
                if (t0 > t1) (t0, t1) = (t1, t0);
                enter = double.Max(enter, t0); leave = double.Min(leave, t1);
                return enter <= leave;
            }
        }
    }

    private static IEnumerable<double> Hits(Support face, Point3D x, Vector3D d)
    {
        switch (face.Kind)
        {
            case SurfaceGeometryKind.Plane:
            {
                var p = face.Surface.Plane!.Value; var n = p.Normal.ToVector(); var den = n.Dot(d);
                if (double.Abs(den) > 1e-15) yield return n.Dot(p.Origin - x) / den;
                yield break;
            }
            case SurfaceGeometryKind.Cylinder:
            {
                var c = face.Surface.Cylinder!.Value; var a = c.Axis.ToVector();
                var (q, e) = (Flatten(x - c.Origin, a), Flatten(d, a));
                foreach (var t in Quadratic(e.Dot(e), 2 * q.Dot(e), q.Dot(q) - c.Radius * c.Radius)) yield return t;
                yield break;
            }
            default:
            {
                var k = face.Surface.Cone!.Value; var a = k.Axis.ToVector(); var tan = double.Tan(k.SemiAngleRadians);
                var (q, e) = (x - k.Apex, d);
                var (qa, ea) = (q.Dot(a), e.Dot(a)); var (qr, er) = (Flatten(q, a), Flatten(e, a));
                foreach (var t in Quadratic(er.Dot(er) - tan * tan * ea * ea, 2 * (qr.Dot(er) - tan * tan * qa * ea), qr.Dot(qr) - tan * tan * qa * qa))
                    if (qa + ea * t >= 0) yield return t;
                yield break;
            }
        }
    }

    private static IEnumerable<double> Quadratic(double a, double b, double c)
    {
        if (double.Abs(a) < 1e-15) { if (double.Abs(b) > 1e-15) yield return -c / b; yield break; }
        var disc = b * b - 4 * a * c;
        if (disc < 0) yield break;
        var root = double.Sqrt(disc);
        yield return (-b - root) / (2 * a); yield return (-b + root) / (2 * a);
    }

    /// <summary>Whether a point on the face's surface lies inside the face, by even-odd crossings against its
    /// boundary: in the plane, of a ray at a generic angle with its lines and arcs, exactly; on a cylinder or cone,
    /// of the axial ray with the circles over the point's angle (generators and seams run along the ray).</summary>
    private static bool InsideFace(Support face, IReadOnlyList<Shape> boundary, Point3D q)
    {
        var crossings = 0;
        if (face.Kind == SurfaceGeometryKind.Plane)
        {
            var plane = face.Surface.Plane!.Value; var n = plane.Normal.ToVector();
            var d = plane.UAxis.ToVector() * double.Cos(0.6180339887) + plane.VAxis.ToVector() * double.Sin(0.6180339887);
            foreach (var shape in boundary.SelectMany(Straightened))
            {
                if (!shape.Arc)
                {
                    // q + t d = a + s (b - a), t > 0, 0 <= s < 1, within the plane.
                    var e = shape.End - shape.Start; var den = n.Dot(d.Cross(e));
                    if (double.Abs(den) < 1e-15) continue;
                    var tq = n.Dot((shape.Start - q).Cross(e)) / den; var sq = n.Dot((shape.Start - q).Cross(d)) / den;
                    if (tq > 0 && sq >= 0 && sq < 1) crossings++;
                    continue;
                }
                var c = shape.Center!.Value; var r = (shape.Start - c).Length; var f = q - c;
                var (b, k) = (f.Dot(d), f.Dot(f) - r * r); var disc = b * b - k;
                if (disc <= 0) continue;
                foreach (var t in new[] { -b - double.Sqrt(disc), -b + double.Sqrt(disc) })
                    if (t > 0 && (shape.Sweep >= Turn - 1e-12 || Angle(shape.Start - c, q + d * t - c, shape.Normal) <= shape.Sweep)) crossings++;
            }
            return crossings % 2 == 1;
        }
        // A blend this construction made (a sphere corner, a closed rim's torus) is never asked: it only comes back
        // as a face of a second pass, never in the way of a ball there.
        if (face.Kind is not (SurfaceGeometryKind.Cylinder or SurfaceGeometryKind.Cone)) return false;
        var (origin, axis) = face.Kind == SurfaceGeometryKind.Cylinder
            ? (face.Surface.Cylinder!.Value.Origin, face.Surface.Cylinder!.Value.Axis.ToVector())
            : (face.Surface.Cone!.Value.Apex, face.Surface.Cone!.Value.Axis.ToVector());
        var height = (q - origin).Dot(axis); var radial = Flatten(q - origin, axis);
        foreach (var shape in boundary.Where(x => x.Curve is not null).SelectMany(Straightened))
        {
            // The chord crosses the axial ray where the angle passes the point's.
            var (p0, p1) = (shape.Start - origin, shape.End - origin); var side = axis.Cross(radial);
            var (a0, a1) = (double.Atan2(p0.Dot(side), p0.Dot(radial)), double.Atan2(p1.Dot(side), p1.Dot(radial)));
            if (a0 < 0 == a1 < 0 || double.Abs(a1 - a0) >= double.Pi) continue;
            if (p0.Dot(axis) + (p1 - p0).Dot(axis) * (a0 / (a0 - a1)) > height) crossings++;
        }
        foreach (var shape in boundary.Where(x => x.Arc))
        {
            var c = shape.Center!.Value;
            if ((c - origin).Dot(axis) <= height) continue;
            if (shape.Sweep >= Turn - 1e-12 || Angle(shape.Start - c, radial, shape.Normal) <= shape.Sweep) crossings++;
        }
        return crossings % 2 == 1;
    }

    /// <summary>A general curve as chords, for counting crossings away from it; anything else as itself.</summary>
    private static IEnumerable<Shape> Straightened(Shape shape)
    {
        if (shape.Curve is null) return [shape];
        var points = shape.Points(96).ToArray();
        return points.Skip(1).Select((p, i) => new Shape(points[i], p, null, Vector3D.Zero, 0));
    }

    private static Point3D StartOf(Shape shape, bool reversed) => reversed ? shape.End : shape.Start;

    /// <summary>Vertex positions, falling back to the curve's ends where a body leaves a vertex unplaced.</summary>
    private static Dictionary<VertexId, Point3D> VertexPoints(BrepBody body)
    {
        var points = new Dictionary<VertexId, Point3D>();
        foreach (var vertex in body.Topology.Vertices) if (body.TryGetVertexPoint(vertex.Id, out var p)) points[vertex.Id] = p;
        foreach (var edge in body.Topology.Edges)
        {
            if (points.ContainsKey(edge.StartVertexId) && points.ContainsKey(edge.EndVertexId)) continue;
            if (!body.Bindings.TryGetEdgeBinding(edge.Id, out var b) || b.TrimInterval is not { } t || !body.Geometry.TryGetCurve(b.CurveGeometryId, out var curve) || curve is null) continue;
            Point3D? At(double s) => curve.Kind switch { CurveGeometryKind.Line3 => curve.Line3!.Value.Evaluate(s), CurveGeometryKind.Circle3 => curve.Circle3!.Value.Evaluate(s), _ => null };
            var (first, last) = b.OrientedEdgeSense ? (t.Start, t.End) : (t.End, t.Start);
            if (!points.ContainsKey(edge.StartVertexId) && At(first) is { } a) points[edge.StartVertexId] = a;
            if (!points.ContainsKey(edge.EndVertexId) && At(last) is { } z) points[edge.EndVertexId] = z;
        }
        return points;
    }

    private static Shape? ShapeOf(BrepBody body, Edge edge, Dictionary<VertexId, Point3D> points)
    {
        if (!body.Bindings.TryGetEdgeBinding(edge.Id, out var binding) || !body.Geometry.TryGetCurve(binding.CurveGeometryId, out var curve) || curve is null) return null;
        var (start, end) = (points[edge.StartVertexId], points[edge.EndVertexId]);
        switch (curve.Kind)
        {
            case CurveGeometryKind.Line3:
                return (end - start).Length > 0 ? new Shape(start, end, null, Vector3D.Zero, 0) : null;
            case CurveGeometryKind.Circle3:
            {
                var circle = curve.Circle3!.Value; var c = circle.Center; var n = circle.Normal.ToVector();
                var span = binding.TrimInterval is { } t ? double.Abs(t.End - t.Start) : Turn;
                if (edge.StartVertexId == edge.EndVertexId)
                    return new Shape(start, start, c, binding.OrientedEdgeSense ? n : n * -1, Turn);
                var forward = Angle(start - c, end - c, n);
                // The binding says which way the edge runs round the circle: with the curve's parameter, about its
                // normal, or against it. The endpoints alone cannot tell for a half circle (both ways sweep pi).
                var about = binding.OrientedEdgeSense ? n : n * -1;
                var sweep = binding.OrientedEdgeSense ? forward : Turn - forward;
                if (double.Abs(sweep - span) < 1e-6) return new Shape(start, end, c, about, sweep);
                if (double.Abs(forward - span) < 1e-6) return new Shape(start, end, c, n, forward);
                if (double.Abs(Turn - forward - span) < 1e-6) return new Shape(start, end, c, n * -1, Turn - forward);
                return null;
            }
            default: return null;
        }
    }

    private static Shape? TracedShape(BrepBody body, Edge edge, Dictionary<VertexId, Point3D> points, double tol)
    {
        if (!body.Bindings.TryGetEdgeBinding(edge.Id, out var binding) || binding.TrimInterval is not { } t
            || !body.Geometry.TryGetCurve(binding.CurveGeometryId, out var curve) || curve is null || BrepPcurveValidator.Evaluate(curve, t.Start) is not { } first) return null;
        var (start, end) = (points[edge.StartVertexId], points[edge.EndVertexId]);
        var forward = edge.StartVertexId == edge.EndVertexId ? binding.OrientedEdgeSense : (first - start).Length <= (first - end).Length;
        return new Shape(start, end, null, Vector3D.Zero, 0, Curve: forward ? new Traced(curve, t.Start, t.End) : new Traced(curve, t.End, t.Start));
    }

    /// <summary>The face runs along the edge: a plane containing its line, a cylinder around a parallel axis; or
    /// around the circle's axis: a plane across it, a cylinder or cone on it.</summary>
    private static bool Shares(Support face, Shape shape, double tol)
    {
        var s = face.Surface;
        if (!shape.Arc)
        {
            var d = Unit(shape.End - shape.Start);
            return face.Kind switch
            {
                SurfaceGeometryKind.Plane => double.Abs(s.Plane!.Value.Normal.ToVector().Dot(d)) < 1e-9,
                SurfaceGeometryKind.Cylinder => s.Cylinder!.Value.Axis.ToVector().Cross(d).Length < 1e-9,
                _ => false,
            };
        }
        var (c, n) = (shape.Center!.Value, shape.Normal);
        bool OnAxis(Point3D origin, Vector3D axis) => axis.Cross(n).Length < 1e-9 && ((c - origin) - axis * (c - origin).Dot(axis)).Length <= tol;
        return face.Kind switch
        {
            SurfaceGeometryKind.Plane => s.Plane!.Value.Normal.ToVector().Cross(n).Length < 1e-9,
            SurfaceGeometryKind.Cylinder => OnAxis(s.Cylinder!.Value.Origin, s.Cylinder!.Value.Axis.ToVector()),
            _ => OnAxis(s.Cone!.Value.Apex, s.Cone!.Value.Axis.ToVector()),
        };
    }

    /// <summary>The ball's cross-section at a centre: the arc from one contact to the other the short way round.</summary>
    private static Shape Cross(Point3D a, Point3D b, Point3D centre, Vector3D tangent)
    {
        var sweep = Angle(a - centre, b - centre, tangent);
        return sweep <= double.Pi ? new Shape(a, b, centre, tangent, sweep) : new Shape(a, b, centre, tangent * -1, Turn - sweep);
    }

    private static Point3D Project(Point3D p, Shape arc) => arc.Center!.Value + Unit(Flatten(p - arc.Center!.Value, arc.Normal)) * (arc.Start - arc.Center!.Value).Length;

    private static Point3D Axial(Point3D p, Shape arc) => arc.Center!.Value + arc.Normal * (p - arc.Center!.Value).Dot(arc.Normal);

    private static Vector3D Flatten(Vector3D v, Vector3D n) => v - n * v.Dot(n);

    /// <summary>Angle from a to b about n, in [0, 2π).</summary>
    private static double Angle(Vector3D a, Vector3D b, Vector3D n)
    {
        var (fa, fb) = (Flatten(a, n), Flatten(b, n));
        var angle = double.Atan2(n.Dot(fa.Cross(fb)), fa.Dot(fb));
        return angle < -1e-12 ? angle + Turn : double.Max(angle, 0);
    }

    private static Point3D Rotate(Point3D p, Point3D centre, Vector3D n, double angle)
    {
        var axial = centre + n * (p - centre).Dot(n); var r = p - axial; var y = n.Cross(r);
        return axial + r * double.Cos(angle) + y * double.Sin(angle);
    }

    private static double Area(List<(double X, double Y)> p)
    {
        var area = 0d;
        for (var i = 0; i < p.Count; i++) { var (a, b) = (p[i], p[(i + 1) % p.Count]); area += a.X * b.Y - b.X * a.Y; }
        return area / 2;
    }

    private static bool Crosses((double X, double Y) p, (double X, double Y) q, (double X, double Y) r, (double X, double Y) s, double tol)
    {
        double Cross2((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var (d1, d2, d3, d4) = (Cross2(r, s, p), Cross2(r, s, q), Cross2(p, q, r), Cross2(p, q, s));
        var eps = tol * tol;
        return (d1 > eps && d2 < -eps || d1 < -eps && d2 > eps) && (d3 > eps && d4 < -eps || d3 < -eps && d4 > eps);
    }

    private static Vector3D Unit(Vector3D v) => v * (1 / v.Length);

    private static Vector3D Perpendicular(Vector3D n) => Unit(double.Abs(n.X) < 0.9 ? n.Cross(new Vector3D(1, 0, 0)) : n.Cross(new Vector3D(0, 1, 0)));

    private static string Article(SurfaceGeometryKind kind) => kind.ToString().ToLowerInvariant();

    private static Vector3D XAxis(this ConeSurface cone) => cone.Evaluate(0, 1) - (cone.Apex + cone.Axis.ToVector()) is var r && r.Length > 0 ? r * (1 / r.Length) : Perpendicular(cone.Axis.ToVector());

    private static Outcome Blaming(Outcome refused, IEnumerable<EdgeId> edges) => new() { Refusal = refused.Refusal! with { Edges = [.. edges.Distinct()] } };

    private static Outcome Refuse(string code, string message) => new() { Refusal = new(code, message) };

    private static Outcome TooLarge(double radius, string why) => TooLarge([radius], why);

    private static Outcome TooLarge(double[] radii, string why) => Refuse(UniformRounding.TooLargeCode, radii is [var one]
        ? $"radius {one:G6} mm does not fit: {why}"
        : $"radii {string.Join(", ", radii.Select(r => r.ToString("G6")))} mm do not fit together: {why}");
}
