using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Intersections;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    /// <summary>
    /// A round flat cut square to <paramref name="into"/> at <paramref name="floor"/>: everything of the body in front of it
    /// within the radius goes. The surface it is cut in may lean, and the cut may run out over one round along the edge
    /// of that surface, where the floor leaves the material in a straight line.
    /// </summary>
    internal static BrepBody CutSpotface(BrepBody body, Point3D floor, Direction3D into, double radius)
    {
        const double tol = 1e-7;
        if (!(radius > 1e-6) || !double.IsFinite(radius)) throw new ArgumentException("A spotface needs a positive diameter.");
        var z = into.ToVector();
        var entry = body.Topology.Faces.Where(face => Surface(body, face.Id).Plane is not null)
            .Select(face => (Face: face, Plane: Surface(body, face.Id).Plane!.Value, Out: Outward(body, face.Id)))
            .Where(item => item.Out.Dot(z) < -0.5)
            .Select(item => (item.Face, item.Out, Ahead: (floor - item.Plane.Origin).Dot(item.Out) / z.Dot(item.Out)))
            .Where(item => item.Ahead < -tol || item.Ahead > tol).Select(item => (item.Face, item.Out, Above: -item.Ahead))
            .Where(item => item.Above < 0 && AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, item.Face.Id, floor + z * item.Above, ToleranceContext.Default, default, out var inside) && inside)
            .OrderByDescending(item => item.Above).FirstOrDefault();
        if (entry.Face is null) throw new ArgumentException("The spotface's floor does not lie behind one flat face of the body.");
        var (face, outward, above) = entry;
        var graph = new EdgeGraph(body);
        var any = Direction3D.Create(double.Abs(z.X) < 0.9 ? z.Cross(new(1, 0, 0)) : z.Cross(new(0, 1, 0))).ToVector();
        var around = Enumerable.Range(0, 24).Select(k => any * double.Cos(k * double.Pi / 24) + z.Cross(any) * double.Sin(k * double.Pi / 24)).ToArray();
        bool Beside(Func<Vector3D, Range> extent) => around.Any(way => extent(way).Clears(new(-radius, radius), tol));
        var crossed = face.LoopIds.SelectMany(graph.Walk).Where(use => !Beside(way => CurveRange(body, use.Edge, floor, way))).ToArray();
        if (crossed.Length > 1) throw new ArgumentException("The spotface runs over more than one edge of the face it is cut in.");

        var slope = outward - z * outward.Dot(z);
        var u = slope.Length > 1e-9 ? slope * (1 / slope.Length) : any;
        FaceId? beyond = null;
        if (crossed is [var edge])
        {
            beyond = graph.Across(edge.Edge, face.Id);
            if (Curve(body, edge.Edge).Line3 is null || Surface(body, beyond.Value).Cylinder is null || double.Abs(Along(edge).Dot(z)) > 1e-9)
                throw new ArgumentException("The spotface may run out only over a straight round that lies level with its floor.");
            var to = Point(body, edge.From) - floor;
            u = to - z * to.Dot(z); u -= Along(edge) * u.Dot(Along(edge));
            u *= 1 / u.Length;
        }
        var v = z.Cross(u);
        var mouth = double.Abs(outward.Dot(u) / outward.Dot(z)) * radius;
        var reach = new Range(above - mouth, 0);
        foreach (var other in body.Topology.Faces.Where(item => item.Id != face.Id && item.Id != beyond))
            if (!FaceRange(body, other, floor, z).Clears(reach, -tol) && !Beside(way => FaceRange(body, other, floor, way)))
                throw new ArgumentException($"The spotface may run into face {other.Id.Value} of the body.");

        var patch = new AnalyticPatchBuilder(body);
        var (lifted, side) = (u - z * (outward.Dot(u) / outward.Dot(z)), v - z * (outward.Dot(v) / outward.Dot(z)));
        var centre = floor + z * above;
        var opening = new Ellipse3Curve(centre, Direction3D.Create(lifted.Cross(side)), radius * lifted.Length, radius * side.Length, Direction3D.Create(lifted));
        var wall = new CylinderSurface(floor, into, radius, Direction3D.Create(u));
        var bottom = SurfaceGeometry.FromPlane(new(floor, Direction3D.Create(-z), Direction3D.Create(u)));
        if (beyond is not { } round)
        {
            EdgeId Half(double from) => lifted.Length - 1 < 1e-12 ? patch.Circle(centre, into, radius, Direction3D.Create(u), from, double.Pi)
                : patch.Edge(patch.Vertex(opening.Evaluate(from)), patch.Vertex(opening.Evaluate(from + double.Pi)), CurveGeometry.FromEllipse(opening), new(from, from + double.Pi));
            var (a, b) = (Half(0), Half(double.Pi));
            var (c, d) = (patch.Circle(floor, into, radius, Direction3D.Create(u), 0, double.Pi), patch.Circle(floor, into, radius, Direction3D.Create(u), double.Pi, double.Pi));
            var (p, q) = (patch.Line(patch.Start(a), patch.Start(c)), patch.Line(patch.Start(b), patch.Start(d)));
            patch.Face([patch.Loop([(a, true), (p, false), (c, false), (q, true)])], SurfaceGeometry.FromCylinder(wall), false, "SpotfaceWall");
            patch.Face([patch.Loop([(b, true), (q, false), (d, false), (p, true)])], SurfaceGeometry.FromCylinder(wall), false, "SpotfaceWall");
            patch.Face([patch.Loop([(d, true), (c, true)])], bottom, true, "SpotfaceFloor");
            patch.ReplaceFace(face with { LoopIds = [.. face.LoopIds, patch.Loop([(a, false), (b, false)])] });
            return Closed(patch, "The spotface did not produce a closed shell.");
        }

        var line = crossed[0];
        var along = Along(line);
        // Where the edge enters and leaves the tool, in the order the leaning face walks it.
        var start = Point(body, line.From);
        var off = (start - floor).Dot(u);
        if (!(double.Abs(off) < radius - 1e-4)) throw new ArgumentException("The spotface only grazes the round beside it.");
        var half = double.Sqrt(radius * radius - off * off);
        var level = (start - floor).Dot(z);
        var (enter, leave) = (floor + z * level + u * off - along * half, floor + z * level + u * off + along * half);
        // The floor meets the round along the nearer of the two lines level with it.
        var strip = Surface(body, round).Cylinder!.Value;
        var hub = strip.Origin - floor;
        var rise = hub.Dot(z);
        if (double.Abs(rise) >= strip.Radius) throw new ArgumentException("The spotface's floor passes the round beside it.");
        var sweep = double.Sqrt(strip.Radius * strip.Radius - rise * rise);
        var chord = new[] { hub.Dot(u) - sweep, hub.Dot(u) + sweep }.Where(x => x > off).DefaultIfEmpty(double.NaN).Min();
        if (!(chord < radius - 1e-4)) throw new ArgumentException("The spotface's floor does not run out on the round beside it.");
        var end = double.Sqrt(radius * radius - chord * chord);
        var (near, far) = (floor + u * chord - along * end, floor + u * chord + along * end);
        var extent = CurveRange(body, line.Edge, floor, along);
        if (extent.Low > -half - 1e-3 || extent.High < half + 1e-3) throw new ArgumentException("The spotface reaches the end of the round beside it.");

        var tool = new SurfaceField(SurfaceGeometry.FromCylinder(wall)); var bent = new SurfaceField(SurfaceGeometry.FromCylinder(strip));
        EdgeId Shared(Point3D p, Point3D q) => SurfacePairCurve.Between(tool, bent, p, q, t => p + (q - p) * t) is { } span
            ? patch.Edge(patch.Vertex(p), patch.Vertex(q), span.Curve, span.Interval) : throw new ArgumentException("The spotface's wall does not cross the round cleanly.");
        double Turn(Point3D p) => double.Atan2((p - floor).Dot(v), (p - floor).Dot(u));
        // Both arcs pass the side away from the round.
        var turning = double.Sign(Turn(enter));
        double Sweep(Point3D p) => turning * (double.Tau - 2 * double.Abs(Turn(p)));
        var (first, whole) = (Turn(enter), Sweep(enter));
        var rim = patch.Edge(patch.Vertex(enter), patch.Vertex(leave), CurveGeometry.FromEllipse(opening), whole > 0 ? new(first, first + whole) : new(first + whole, first), whole > 0);
        var (lead, tail) = (Shared(enter, near), Shared(far, leave));
        var edgeOfFloor = patch.Line(patch.Vertex(near), patch.Vertex(far));
        var arc = patch.Circle(floor, into, radius, Direction3D.Create(u), Turn(near), Sweep(near));
        patch.Face([patch.Loop([(rim, true), (lead, false), (arc, false), (tail, false)])], SurfaceGeometry.FromCylinder(wall), false, "SpotfaceWall");
        patch.Face([patch.Loop([(edgeOfFloor, false), (arc, true)])], bottom, true, "SpotfaceFloor");
        var before = patch.Line(patch.Vertex(start), patch.Vertex(enter)); var after = patch.Line(patch.Vertex(leave), patch.Vertex(Point(body, line.To)));
        var rewrite = new LoopRewrite(graph, patch);
        rewrite.Swap(line.Edge, face.Id, (before, false), (rim, false), (after, false));
        rewrite.Swap(line.Edge, round, (after, true), (tail, true), (edgeOfFloor, true), (lead, true), (before, true));
        rewrite.Commit();
        return Closed(patch, "The spotface did not produce a closed shell.", discard: true);

        Vector3D Along(WalkedEdge use)
        {
            var d = Point(body, use.To) - Point(body, use.From);
            return d * (1 / d.Length);
        }
    }
}
