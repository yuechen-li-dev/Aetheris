using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    private sealed record FootStrip(Coedge Floor, Coedge Wall, FaceId Face, Point3D Start, Point3D End,
        Vector3D Horizontal, double CentreOffset, double Slope, double Rise, Circle3Curve? Arc, SurfaceGeometry Blend,
        bool StopsAtLanding = false);

    private sealed record FootTrim(CurveGeometry Curve, ParameterInterval Domain)
    {
        internal Point3D Start => At(Domain.Start);
        internal Point3D End => At(Domain.End);
        private Point3D At(double t) => BrepPcurveValidator.Evaluate(Curve, t)!.Value;
    }

    private sealed record FootCorner(VertexId Floor, VertexId Low, VertexId High, EdgeId LowerTrim, EdgeId? UpperTrim,
        FootTrim First, FootTrim? Last);

    /// <summary>Rounds one complete inner loop on a planar seat with constant-radius strips and mitred ends.</summary>
    internal static (BrepBody? Body, string? Error) RoundMitredFoot(BrepBody source, IReadOnlyList<EdgeId> selected, double radius)
    {
        try { return (SpliceMitredFoot(source, selected, radius), null); }
        catch (ArgumentException error) { return (null, error.Message); }
    }

    private static BrepBody SpliceMitredFoot(BrepBody source, IReadOnlyList<EdgeId> selected, double radius, EdgeId? landing = null)
    {
        const double tol = 1e-6;
        var topology = source.Topology;
        var rim = selected.ToHashSet();
        if (rim.Count < 3 || !double.IsFinite(radius) || radius <= tol)
            throw new ArgumentException("A mitred foot needs a full inner rim and a finite positive radius.");

        var owner = topology.Faces.SelectMany(face => face.LoopIds.Select(loop => (loop, face.Id))).ToDictionary(item => item.loop, item => item.Id);
        var byEdge = topology.Coedges.ToLookup(use => use.EdgeId);
        var floorLoops = byEdge[selected[0]].Select(use => use.LoopId).Where(loop => Surface(source, owner[loop]).Plane.HasValue
            && source.Bindings.TryGetFaceBoundaryRoleBinding(loop, out var role) && role.Role == FaceBoundaryRole.Inner
            && topology.GetLoop(loop).CoedgeIds.Select(id => topology.GetCoedge(id).EdgeId).ToHashSet().SetEquals(rim)).ToArray();
        if (floorLoops is not [var floorLoop]) throw new ArgumentException("The selected foot must be one complete inner loop of a planar seat.");
        var floor = owner[floorLoop];
        var origin = Surface(source, floor).Plane!.Value.Origin;
        var up = Outward(source, floor);
        var upAxis = Direction3D.Create(up);
        var xAxis = Surface(source, floor).Plane!.Value.UAxis.ToVector();
        var yAxis = up.Cross(xAxis);
        var strips = topology.GetLoop(floorLoop).CoedgeIds.Select(topology.GetCoedge).Select(Strip).ToArray();
        if (strips.Select(s => s.Face).Distinct().Count() != strips.Length || strips.Count(s => s.Arc.HasValue) > 1)
            throw new ArgumentException("The mitred foot needs a separate wall for each segment and at most one circular wall.");
        var height = strips.Max(s => s.Rise);
        var wallFaces = strips.Select(s => s.Face).ToHashSet();
        var otherFaces = topology.Faces.Where(face => face.Id != floor && !wallFaces.Contains(face.Id)).ToArray();
        if (landing is null)
            foreach (var face in otherFaces)
            {
                var heights = Heights(face);
                if (heights.High > tol && heights.Low < height + tol)
                    throw new ArgumentException($"The foot fillet overlaps the height span of face {face.Id.Value}.");
            }

        var retiredVertices = strips.Select(strip => Start(strip.Floor)).ToHashSet();
        var incident = topology.Edges.Where(edge => !rim.Contains(edge.Id)).SelectMany(edge => new[] { (edge.StartVertexId, edge.Id), (edge.EndVertexId, edge.Id) }).ToLookup(item => item.Item1, item => item.Id);
        var patch = new Patch(source, tol, retiredVertices);
        var shortened = new Dictionary<EdgeId, EdgeId>();
        var corners = new FootCorner[strips.Length];
        for (var i = 0; i < strips.Length; i++)
        {
            var a = strips[(i + strips.Length - 1) % strips.Length];
            var b = strips[i];
            var corner = Start(b.Floor);
            var rails = incident[corner].Distinct().ToArray();
            if (rails is not [var rail] || Curve(source, rail).Line3 is not { } line
                || !byEdge[rail].Select(use => owner[use.LoopId]).ToHashSet().SetEquals([a.Face, b.Face]))
                throw new ArgumentException("Each foot corner must have one straight rail shared by its two walls.");
            var (lower, upper) = FootTrims(a, b, b.Start, up, radius, tol);
            var top = upper?.End ?? lower.End;
            if ((top - line.Origin).Cross(line.Direction.ToVector()).Length > tol)
                throw new ArgumentException("The mitre does not end on the old wall rail.");
            var floorVertex = patch.Vertex(lower.Start);
            var lowVertex = patch.Vertex(lower.End);
            var highVertex = upper is null ? lowVertex : patch.Vertex(top);
            var lowerEdge = patch.Edge(floorVertex, lowVertex, lower.Curve, lower.Domain);
            var upperEdge = upper is null ? (EdgeId?)null : patch.Edge(lowVertex, highVertex, upper.Curve, upper.Domain);
            shortened.Add(rail, patch.Shorten(rail, corner, highVertex));
            corners[i] = new(floorVertex, lowVertex, highVertex, lowerEdge, upperEdge, lower, upper);
        }

        var floorUses = new List<Use>(strips.Length);
        var stripBounds = new List<(Range X, Range Y)>(strips.Length);
        for (var i = 0; i < strips.Length; i++)
        {
            var strip = strips[i];
            var start = corners[i];
            var end = corners[(i + 1) % strips.Length];
            var startHigher = start.UpperTrim.HasValue && strip.Rise > strips[(i + strips.Length - 1) % strips.Length].Rise + tol;
            var endHigher = end.UpperTrim.HasValue && strip.Rise > strips[(i + 1) % strips.Length].Rise + tol;
            if (strip.Arc is null)
            {
                var along = Direction3D.Create(strip.End - strip.Start).ToVector();
                if (Bounds(start, along).High + tol >= Bounds(end, along).Low)
                    throw new ArgumentException("The foot radius cannot clear both ends of a straight strip.");
                stripBounds.Add((Join(Bounds(start, xAxis), Bounds(end, xAxis)), Join(Bounds(start, yAxis), Bounds(end, yAxis))));
            }
            else stripBounds.Add(ArcBounds(strip, start, end));
            var floorRail = AddRail(strip, start.Floor, end.Floor, radiusOffset: strip.CentreOffset, heightOffset: 0d);
            floorUses.Add(new(floorRail, false));
            if (strip.StopsAtLanding)
            {
                // The terminating plane owns the exposed sections of the two
                // side rounds and the extended edge where it meets the seat.
                var uses = new List<Use>();
                foreach (var use in topology.GetLoop(strip.Wall.LoopId).CoedgeIds.Select(topology.GetCoedge))
                {
                    if (use.Id == strip.Wall.Id)
                    {
                        uses.Add(new(end.LowerTrim, true));
                        uses.Add(new(floorRail, true));
                        uses.Add(new(start.LowerTrim, false));
                    }
                    else if (shortened.TryGetValue(use.EdgeId, out var replacement)) uses.Add(new(replacement, use.IsReversed));
                    else uses.Add(new(use.EdgeId, use.IsReversed, use.Id));
                }
                patch.Loop(strip.Wall.LoopId, strip.Face, uses, storePcurves: false);
                continue;
            }
            var tangentRail = AddRail(strip, startHigher ? start.High : start.Low, endHigher ? end.High : end.Low,
                radiusOffset: 0d, heightOffset: strip.Rise);
            var blendUses = new List<Use> { new(floorRail, true), new(start.LowerTrim, false) };
            if (startHigher) blendUses.Add(new(start.UpperTrim!.Value, false));
            blendUses.Add(new(tangentRail, false));
            if (endHigher) blendUses.Add(new(end.UpperTrim!.Value, true));
            blendUses.Add(new(end.LowerTrim, true));
            patch.Finish(strip.Blend, blendUses.ToArray(), sameSense: false, storePcurves: false);

            var wallUses = new List<Use>();
            foreach (var use in topology.GetLoop(strip.Wall.LoopId).CoedgeIds.Select(topology.GetCoedge))
            {
                if (use.Id == strip.Wall.Id)
                {
                    if (!endHigher && end.UpperTrim is { } before) wallUses.Add(new(before, true));
                    wallUses.Add(new(tangentRail, true));
                    if (!startHigher && start.UpperTrim is { } after) wallUses.Add(new(after, false));
                }
                else if (shortened.TryGetValue(use.EdgeId, out var replacement)) wallUses.Add(new(replacement, use.IsReversed));
                else wallUses.Add(new(use.EdgeId, use.IsReversed, use.Id));
            }
            patch.Loop(strip.Wall.LoopId, strip.Face, wallUses, storePcurves: false);

            EdgeId AddRail(FootStrip side, VertexId first, VertexId last, double radiusOffset, double heightOffset)
            {
                if (side.Arc is not { } arc)
                {
                    if ((patch.GetPoint(last) - patch.GetPoint(first)).Dot(side.End - side.Start) <= tol)
                        throw new ArgumentException("The foot radius consumes a straight strip.");
                    return patch.Line(first, last);
                }
                var centre = arc.Center + up * heightOffset;
                var from = patch.GetPoint(first) - centre;
                var to = patch.GetPoint(last) - centre;
                var sweep = double.Atan2(arc.Normal.ToVector().Dot(from.Cross(to)), from.Dot(to));
                if (double.Abs(double.Abs(sweep) - double.Pi) < tol) sweep = double.Pi;
                if (sweep <= tol || double.Abs(from.Length - (arc.Radius + radiusOffset)) > tol
                    || double.Abs(to.Length - from.Length) > tol)
                    throw new ArgumentException("The foot radius consumes a circular strip.");
                var trimmed = new Circle3Curve(centre, arc.Normal, arc.Radius + radiusOffset, Direction3D.Create(from));
                return patch.Edge(first, last, CurveGeometry.FromCircle(trimmed), new(0d, sweep));
            }
        }

        // Non-neighboring strips must have disjoint projected bounds throughout the round.
        for (var i = 0; i < strips.Length; i++)
        for (var j = i + 2; j < strips.Length; j++)
        {
            if (i == 0 && j == strips.Length - 1) continue;
            if (!stripBounds[i].X.Clears(stripBounds[j].X, tol) && !stripBounds[i].Y.Clears(stripBounds[j].Y, tol))
                throw new ArgumentException("The foot radius cannot clear two non-neighboring strips.");
        }
        if (landing.HasValue) QualifyClippedSeat();
        patch.Loop(floorLoop, floor, floorUses, storePcurves: false);
        var result = patch.Build(rim.Concat(shortened.Keys));
        if (landing is null) QualifyCircularSeat(result);
        if (!TopologyGraphValidator.Validate(result.Topology).IsSuccess)
            throw new ArgumentException("The mitred foot did not produce valid shared boundaries.");
        return result;

        Range Bounds(FootCorner corner, Vector3D direction)
        {
            var first = CurveRange(corner.First.Curve, corner.First.Domain, origin, direction);
            return corner.Last is { } last ? Join(first, CurveRange(last.Curve, last.Domain, origin, direction)) : first;
        }

        (Range X, Range Y) ArcBounds(FootStrip strip, FootCorner start, FootCorner end)
        {
            var arc = strip.Arc!.Value;
            var x = Direction3D.Create(strip.Start - arc.Center);
            var y = arc.Normal.ToVector().Cross(x.ToVector());
            double Angle(Point3D point, double reference)
            {
                var radial = point - arc.Center;
                return reference + double.Ieee754Remainder(double.Atan2(radial.Dot(y), radial.Dot(x.ToVector())) - reference, double.Tau);
            }
            var authoredTrim = source.Bindings.GetEdgeBinding(strip.Floor.EdgeId).TrimInterval!.Value;
            var originalEnd = authoredTrim.End - authoredTrim.Start;
            var (s0, s1) = (Angle(start.First.Start, 0d), Angle(start.First.End, 0d));
            var (e0, e1) = (Angle(end.First.Start, originalEnd), Angle(end.First.End, originalEnd));
            // At either end the angle varies monotonically: its cosine relative to the upright
            // plane normal is the ratio (plane offset + inset) / (base radius + inset).
            var lower = double.Min(s0, s1);
            var upper = double.Max(e0, e1);
            if (double.Max(s0, s1) + tol >= double.Min(e0, e1) || upper - lower > double.Pi + tol)
                throw new ArgumentException("The foot radius cannot clear both ends of the curved strip.");
            var inner = CurveGeometry.FromCircle(new(arc.Center, arc.Normal, arc.Radius, x));
            var outer = CurveGeometry.FromCircle(new(arc.Center, arc.Normal, arc.Radius + radius, x));
            var trim = new ParameterInterval(lower, upper);
            Range Extent(Vector3D direction) => Join(CurveRange(inner, trim, origin, direction), CurveRange(outer, trim, origin, direction));
            return (Extent(xAxis), Extent(yAxis));
        }

        FootStrip Strip(Coedge use)
        {
            var others = byEdge[use.EdgeId].Where(coedge => coedge.Id != use.Id).ToArray();
            if (others is not [var wall] || use.IsReversed == wall.IsReversed)
                throw new ArgumentException("Every foot edge must have two opposing uses.");
            var face = owner[wall.LoopId];
            var first = Point(source, Start(use));
            var last = Point(source, Start(wall));
            var curve = Curve(source, use.EdgeId);
            var surface = Surface(source, face);
            if (curve.Line3.HasValue && surface.Plane.HasValue)
            {
                var normal = Outward(source, face);
                var vertical = up.Dot(normal);
                var lateral = normal - up * vertical;
                var normalXY = Direction3D.Create(lateral).ToVector();
                if (normalXY.Dot(Direction3D.Create(up.Cross(last - first)).ToVector()) < 1d - tol)
                    throw new ArgumentException("A foot strip must open into the seat around the wall.");
                if (use.EdgeId == landing)
                {
                    if (!(vertical > tol)) throw new ArgumentException("A clipped foot landing needs an inclined termination plane.");
                    return new(use, wall, face, first, last, normalXY, 0d, -vertical / lateral.Length, 0d, null, surface, StopsAtLanding: true);
                }
                var rise = radius * (1d - vertical);
                var offset = rise / lateral.Length;
                var support = new CylinderSurface(first + up * radius + normalXY * offset, Direction3D.Create(last - first), radius, upAxis);
                return new(use, wall, face, first, last, normalXY, offset, -vertical / lateral.Length, rise, null, SurfaceGeometry.FromCylinder(support));
            }
            if (curve.Circle3 is { } circle && surface.Cylinder is { } cylinder && cylinder.Axis.ToVector().Cross(up).Length <= tol
                && (cylinder.Origin - circle.Center).Cross(up).Length <= tol && double.Abs(cylinder.Radius - circle.Radius) <= tol
                && source.Bindings.GetFaceBinding(face).Orientation.IsAlignedWithSurface)
            {
                var binding = source.Bindings.GetEdgeBinding(use.EdgeId);
                var direction = use.IsReversed == binding.OrientedEdgeSense ? Direction3D.Create(-circle.Normal.ToVector()) : circle.Normal;
                var arc = new Circle3Curve(circle.Center, direction, circle.Radius, circle.XAxis);
                var torus = new TorusSurface(circle.Center + up * radius, upAxis, radius + circle.Radius, radius, circle.XAxis);
                return new(use, wall, face, first, last, default, radius, 0d, radius, arc, SurfaceGeometry.FromTorus(torus));
            }
            throw new ArgumentException("A foot strip needs a straight planar wall or an upright exterior cylinder.");
        }

        VertexId Start(Coedge use)
        {
            var edge = topology.GetEdge(use.EdgeId);
            return use.IsReversed ? edge.EndVertexId : edge.StartVertexId;
        }

        Range BoundaryRange(Face face, Vector3D direction)
        {
            var ranges = face.LoopIds.SelectMany(loop => topology.GetLoop(loop).CoedgeIds)
                .Select(id => CurveRange(source, topology.GetCoedge(id).EdgeId, origin, direction)).ToArray();
            return new(ranges.Min(range => range.Low), ranges.Max(range => range.High));
        }

        Range Heights(Face face)
        {
            var support = Surface(source, face.Id);
            var along = support.Cone?.Axis ?? support.Cylinder?.Axis;
            return along is { } axis && axis.ToVector().Cross(up).Length < tol
                ? BoundaryRange(face, up) : FaceRange(source, face, origin, up);
        }

        void QualifyCircularSeat(BrepBody finished)
        {
            if (topology.GetFace(floor).LoopIds.Where(loop => loop != floorLoop).ToArray() is not [var outer])
                throw new ArgumentException("The mitred foot needs an unpierced annular seat.");
            var seatEdges = topology.GetLoop(outer).CoedgeIds.Select(topology.GetCoedge).Select(use => Curve(source, use.EdgeId).Circle3).ToArray();
            if (seatEdges.FirstOrDefault() is not { } seat || seatEdges.Any(arc => arc is null || (arc.Value.Center - seat.Center).Length > tol
                    || double.Abs(arc.Value.Radius - seat.Radius) > tol))
                throw new ArgumentException("The mitred foot needs a circular outside seat boundary.");
            foreach (var use in floorUses)
            {
                var x = CurveRange(finished, use.Edge, seat.Center, xAxis);
                var y = CurveRange(finished, use.Edge, seat.Center, yAxis);
                if (double.Hypot(double.Max(double.Abs(x.Low), double.Abs(x.High)), double.Max(double.Abs(y.Low), double.Abs(y.High))) >= seat.Radius - tol)
                    throw new ArgumentException("The mitred foot cannot clear the outside seat boundary.");
            }
        }

        void QualifyClippedSeat()
        {
            if (!AnalyticPlanarFaceDomain.TryContainsInPlanarFace(source, floor, corners[0].First.Start,
                    ToleranceContext.Default, floorLoop, out var inside) || !inside)
                throw new ArgumentException("The mitred foot must remain within the exposed seat.");
            foreach (var loop in topology.GetFace(floor).LoopIds.Where(loop => loop != floorLoop))
            foreach (var coedge in topology.GetLoop(loop).CoedgeIds)
            {
                var edge = topology.GetCoedge(coedge).EdgeId;
                if (!Clears(CurveRange(source, edge, origin, xAxis), CurveRange(source, edge, origin, yAxis))
                    && !(Curve(source, edge).Circle3 is { } circle && InsideCircle(circle)))
                    throw new ArgumentException("The mitred foot cannot clear another seat boundary.");
            }
            foreach (var face in otherFaces)
            {
                var support = Surface(source, face.Id);
                var heights = Heights(face);
                if (heights.High <= tol || heights.Low >= height + tol
                    || Clears(FaceRange(source, face, origin, xAxis), FaceRange(source, face, origin, yAxis))) continue;
                throw new ArgumentException($"The foot fillet may reach face {face.Id.Value} ({support.Kind}).");
            }

            bool Clears(Range x, Range y) => stripBounds.All(bounds => bounds.X.Clears(x, tol) || bounds.Y.Clears(y, tol));

            bool InsideCircle(Circle3Curve circle)
            {
                var cx = (circle.Center - origin).Dot(xAxis);
                var cy = (circle.Center - origin).Dot(yAxis);
                return stripBounds.All(bounds => double.Hypot(
                    double.Max(double.Abs(bounds.X.Low - cx), double.Abs(bounds.X.High - cx)),
                    double.Max(double.Abs(bounds.Y.Low - cy), double.Abs(bounds.Y.High - cy))) < circle.Radius - tol);
            }
        }

        static Range Join(Range a, Range b) => new(double.Min(a.Low, b.Low), double.Max(a.High, b.High));
    }

    private static (FootTrim Lower, FootTrim? Upper) FootTrims(FootStrip a, FootStrip b, Point3D corner, Vector3D up, double radius, double tol)
    {
        if (a.Arc is not null || b.Arc is not null)
            return (FootArcTrim(a.Arc is not null ? a : b, a.Arc is not null ? b : a, corner, up, radius, tol), null);

        var dot = a.Horizontal.Dot(b.Horizontal);
        var determinant = 1d - dot * dot;
        if (determinant < 1e-6) throw new ArgumentException("The two foot walls do not have an isolated mitre.");
        var da = (a.Horizontal - b.Horizontal * dot) / determinant;
        var db = (b.Horizontal - a.Horizontal * dot) / determinant;
        var centre = corner + up * radius;
        double Parameter(FootStrip strip) => double.Acos(double.Clamp(1d - strip.Rise / radius, -1d, 1d));
        var aEnd = Parameter(a);
        var bEnd = Parameter(b);
        if (a.StopsAtLanding || b.StopsAtLanding)
        {
            var (stop, round, dStop, dRound) = a.StopsAtLanding ? (a, b, da, db) : (b, a, db, da);
            var trim = Conic(centre + dStop * (stop.Slope * radius) + dRound * round.CentreOffset,
                -(up + dStop * stop.Slope) * radius, -dRound * radius, 0d, Parameter(round));
            return (trim, null);
        }
        var lower = Conic(centre + da * a.CentreOffset + db * b.CentreOffset, -up * radius, -(da + db) * radius, 0d, double.Min(aEnd, bEnd));
        if (double.Abs(a.Rise - b.Rise) <= tol) return (lower, null);
        var (early, late, dEarly, dLate) = aEnd < bEnd ? (a, b, da, db) : (b, a, db, da);
        var upper = Conic(centre + dEarly * (early.Slope * radius) + dLate * late.CentreOffset,
            -(up + dEarly * early.Slope) * radius, -dLate * radius, double.Min(aEnd, bEnd), double.Max(aEnd, bEnd));
        return (lower, upper);
    }

    // Diagonalize the Gram matrix of the two sinusoidal directions to get STEP's orthogonal ellipse axes.
    private static FootTrim Conic(Point3D centre, Vector3D cosine, Vector3D sine, double from, double to)
    {
        var angle = double.Atan2(2d * cosine.Dot(sine), cosine.Dot(cosine) - sine.Dot(sine)) / 2d;
        var (s, c) = double.SinCos(angle);
        var major = cosine * c + sine * s;
        var minor = sine * c - cosine * s;
        var normal = Direction3D.Create(major.Cross(minor));
        var reference = Direction3D.Create(major);
        var radius = major.Length;
        var curve = double.Abs(radius - minor.Length) < 1e-10
            ? CurveGeometry.FromCircle(new(centre, normal, radius, reference))
            : CurveGeometry.FromEllipse(new(centre, normal, radius, double.Min(radius, minor.Length), reference));
        var start = from - angle;
        if (start < 0d) start += double.Tau;
        return new(curve, new(start, start + to - from));
    }

    private static FootTrim FootArcTrim(FootStrip round, FootStrip straight, Point3D corner, Vector3D up, double radius, double tol)
    {
        if (round.Arc is not { } arc || straight.Arc is not null || double.Abs(straight.Rise - radius) > tol)
            throw new ArgumentException("A circular foot mitre needs an adjacent upright planar wall.");
        var across = straight.Horizontal;
        var along = up.Cross(across);
        var baseOffset = (corner - arc.Center).Dot(across) + radius;
        var major = arc.Radius + radius;
        var difference = major - baseOffset;
        var lower = major + baseOffset - 2d * radius;
        if (double.Abs(difference) <= tol && double.Abs((corner - arc.Center).Dot(along)) <= tol)
            return Conic(corner + (up + across) * radius, -up * radius, -across * radius, 0d, double.Pi / 2d);
        if (double.Min(difference, lower) <= tol)
            throw new ArgumentException("The circular foot mitre reaches a tangent branch.");
        var root = double.CopySign(double.Sqrt(difference), (corner - arc.Center).Dot(along));
        const double end = double.Pi / 2d;

        // Each transverse section is the isolated line/circle intersection. In the meridian parameter,
        // its discriminant factors into a constant times (major + baseOffset - 2r sin(t)).
        var m = 2d * radius;
        var q = m / lower;
        var fourthDerivative = 2d * radius + double.Abs(root) * m / double.Sqrt(lower)
            * (0.5d + 1.75d * q + 2.25d * q * q + 0.9375d * q * q * q);
        var scale = double.Max(1d, (arc.Center - Point3D.Origin).Length + major);
        var budget = tol / 4d - 256d * 2.2204460492503131e-16d * scale;
        var count = double.Ceiling(end * double.Pow(fourthDerivative / (384d * budget), 0.25d));
        if (!(count >= 1d && count <= 512d)) throw new ArgumentException("The circular foot trim exceeds its interpolation budget.");
        var n = (int)count;
        var knots = Enumerable.Range(0, n + 1).Select(i => end * i / n).ToArray();
        var controls = new List<Point3D> { PointAndTangent(0d).Point };
        for (var i = 0; i < n; i++)
        {
            var start = PointAndTangent(knots[i]);
            var finish = PointAndTangent(knots[i + 1]);
            var third = (knots[i + 1] - knots[i]) / 3d;
            controls.Add(start.Point + start.Tangent * third);
            controls.Add(finish.Point - finish.Tangent * third);
            controls.Add(finish.Point);
        }
        var curve = new BSpline3Curve(3, controls, knots.Select((_, i) => i == 0 || i == n ? 4 : 3).ToArray(), knots,
            "UNSPECIFIED", false, false, "UNSPECIFIED");
        return new(CurveGeometry.FromBSpline(curve), new(0d, end));

        (Point3D Point, Vector3D Tangent) PointAndTangent(double t)
        {
            var (sin, cos) = double.SinCos(t);
            var factor = double.Sqrt(major + baseOffset - m * sin);
            return (arc.Center + across * (baseOffset - radius * sin) + along * (root * factor) + up * (radius * (1d - cos)),
                -across * (radius * cos) - along * (root * radius * cos / factor) + up * (radius * sin));
        }
    }
}
