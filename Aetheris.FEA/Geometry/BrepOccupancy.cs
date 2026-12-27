using System.Collections.Concurrent;
using Aetheris.Continuum.Cir;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.FEA.Geometry;

/// <summary>
/// Fast point occupancy for a solid whose faces lie on planes, cylinders, cones, spheres and tori. Space is divided into
/// blocks, and each block lists the surfaces that reach it. Inside a block the solid's boundary lies on those surfaces
/// only, so which side of each a point is on decides whether it is in the material. A slower query answers for each
/// combination of sides at several points; where they disagree, the block keeps asking it. A block that no surface reaches is wholly in or out. Coordinates are the body's.
/// </summary>
internal sealed class BrepOccupancy
{
    private const int MaximumSurfaces = 12;
    private readonly Func<Point3D, ContinuumPointClassification?> exact;
    private readonly (Func<Point3D, double>? Side, BoundingBox3D Box)[] surfaces;
    private readonly bool[] flat;
    private readonly BoundingBox3D bounds;
    private readonly double step;
    private readonly double trust;           // how far from the surfaces the slower query is right
    private readonly (int X, int Y, int Z) count;
    private readonly ConcurrentDictionary<int, Block> blocks = new();

    /// <summary>Slower queries made so far.</summary>
    internal int Queries;

    private sealed record Block(int[] Surfaces, bool Exact, BoundingBox3D Box)
    {
        public ConcurrentDictionary<int, ContinuumPointClassification?> Answers { get; } = new();
    }

    /// <param name="exact">The slower query, in the body's coordinates.</param>
    /// <param name="mesh">The mesh behind it, if it has one: how far its triangles lie off the surfaces says how close to them it can be trusted.</param>
    public BrepOccupancy(BrepBody body, BoundingBox3D bounds, Func<Point3D, ContinuumPointClassification?> exact, SolidWinding? mesh)
    {
        this.exact = exact;
        this.bounds = bounds;
        var size = bounds.Max - bounds.Min;
        step = Math.Max(size.X, Math.Max(size.Y, size.Z)) / 48;
        int Cells(double length) => Math.Max(1, (int)Math.Ceiling(length / step));
        count = (Cells(size.X), Cells(size.Y), Cells(size.Z));
        var distinct = new List<(string Key, Func<Point3D, double>? Side, BoundingBox3D Box)>();
        foreach (var face in body.Topology.Faces)
        {
            var (key, side, box) = Describe(body, face.Id, bounds);
            // Faces on one surface, such as the two halves of a cylinder, share its side.
            int at = side is null ? -1 : distinct.FindIndex(d => d.Key == key);
            if (at < 0) distinct.Add((key, side, box));
            else distinct[at] = (key, side, Union(distinct[at].Box, box));
        }
        trust = mesh is null ? 1e-6 * step : 2 * mesh.Error(body.Topology.Faces.Select(face => (face.Id, Describe(body, face.Id, bounds).Side)).Where(face => face.Side is not null).ToDictionary(face => face.Id, face => face.Side!));
        surfaces = distinct.Select(d => (d.Side, d.Box)).ToArray();
        flat = distinct.Select(d => d.Key.StartsWith("plane ", StringComparison.Ordinal)).ToArray();
    }

    /// <summary>Whether a point is in the material; Boundary within <paramref name="tolerance"/> of it.</summary>
    public ContinuumPointClassification Classify(Point3D point, double tolerance)
    {
        if (point.X < bounds.Min.X - tolerance || point.X > bounds.Max.X + tolerance || point.Y < bounds.Min.Y - tolerance || point.Y > bounds.Max.Y + tolerance
            || point.Z < bounds.Min.Z - tolerance || point.Z > bounds.Max.Z + tolerance) return ContinuumPointClassification.Outside;
        int Index(double at, double min, int n) => Math.Clamp((int)((at - min) / step), 0, n - 1);
        int i = Index(point.X, bounds.Min.X, count.X), j = Index(point.Y, bounds.Min.Y, count.Y), k = Index(point.Z, bounds.Min.Z, count.Z);
        var block = blocks.GetOrAdd((k * count.Y + j) * count.X + i, _ => Create(i, j, k));
        if (block.Exact) return Ask(point) ?? ContinuumPointClassification.Outside;
        int sides = 0, on = 0;
        for (int s = 0; s < block.Surfaces.Length; s++)
        {
            double distance = surfaces[block.Surfaces[s]].Side!(point);
            if (Math.Abs(distance) <= tolerance) on |= 1 << s;
            else if (distance > 0) sides |= 1 << s;
        }
        if (on == 0) return Answer(block, sides, point);
        // On a surface: it bounds the material here if crossing it changes the answer. Points just off it say so.
        ContinuumPointClassification? first = null;
        for (int part = on; ; part = (part - 1) & on)
        {
            if (Offset(point, block, sides | part, on, tolerance) is { } near)
            {
                var answer = Answer(block, sides | part, near);
                if (first is null) first = answer;
                else if (answer != first) return ContinuumPointClassification.Boundary;
            }
            if (part == 0) break;
        }
        return first ?? Ask(point) ?? ContinuumPointClassification.Outside;
    }

    /// <summary>Whether any face may reach a box, by the distance from its centre to each surface.</summary>
    public bool Reaches(BoundingBox3D box) => surfaces.Any(surface => Reaches(surface, box));

    /// <summary>The surfaces that may reach a box.</summary>
    public IEnumerable<SurfaceSide> SidesNear(BoundingBox3D box) => Enumerable.Range(0, surfaces.Length).Where(s => Reaches(surfaces[s], box)).Select(s => new SurfaceSide(surfaces[s].Side, flat[s]));

    private static bool Reaches((Func<Point3D, double>? Side, BoundingBox3D Box) surface, BoundingBox3D box)
    {
        var half = (box.Max - box.Min) * .5;
        double slack = 1e-9 * half.Length;
        if (surface.Box.Min.X > box.Max.X + slack || surface.Box.Max.X < box.Min.X - slack || surface.Box.Min.Y > box.Max.Y + slack || surface.Box.Max.Y < box.Min.Y - slack
            || surface.Box.Min.Z > box.Max.Z + slack || surface.Box.Max.Z < box.Min.Z - slack) return false;
        return surface.Side is null || Math.Abs(surface.Side(box.Min + half)) <= half.Length + slack;
    }

    private Block Create(int i, int j, int k)
    {
        // A little larger than the block, for points offset from its edge.
        double margin = step * 1e-3;
        var min = new Point3D(bounds.Min.X + i * step - margin, bounds.Min.Y + j * step - margin, bounds.Min.Z + k * step - margin);
        double edge = step + 2 * margin;
        var box = new BoundingBox3D(min, min + new Vector3D(edge, edge, edge));
        var reaching = Enumerable.Range(0, surfaces.Length).Where(s => Reaches(surfaces[s], box)).ToArray();
        return new(reaching, reaching.Length > MaximumSurfaces || reaching.Any(s => surfaces[s].Side is null), box);
    }

    // Whether the points of one combination of sides are in the material. Points spread over the part of the block with
    // those sides are asked; if they disagree, a face ends inside the block without another surface there, and each point
    // is asked for itself.
    private ContinuumPointClassification Answer(Block block, int sides, Point3D point)
    {
        var settled = block.Answers.GetOrAdd(sides, _ =>
        {
            var like = Like(block, sides, block.Box);
            // A pocket too small for the block's samples: look for its middle around the point, more and more closely, since
            // the slower query cannot be trusted right beside a surface.
            for (double reach = step / 7; like.Count == 0 && reach > step / 2000; reach /= 4)
                like = Like(block, sides, new(point - new Vector3D(reach, reach, reach), point + new Vector3D(reach, reach, reach)));
            if (like.Count == 0) return Ask(point);
            var first = like.MaxBy(sample => sample.Margin).At;
            var here = Ask(first);
            if (block.Surfaces.Length == 0) return here;
            // Samples too close to a surface would test the slower query's own accuracy.
            var clear = like.Where(sample => sample.Margin > trust).ToArray();
            for (int i = 0, stride = Math.Max(1, clear.Length / (block.Surfaces.Length < 3 ? 8 : 32)); i < clear.Length; i += stride)
                if (here is null || Ask(clear[i].At) != here) return null;
            return here;
        });
        return settled ?? Ask(point) ?? ContinuumPointClassification.Outside;
    }

    private List<(Point3D At, double Margin)> Like(Block block, int sides, BoundingBox3D box)
    {
        var like = new List<(Point3D At, double Margin)>();
        foreach (var sample in Samples(box))
        {
            double nearest = double.PositiveInfinity; int its = 0;
            for (int s = 0; s < block.Surfaces.Length; s++)
            {
                double distance = surfaces[block.Surfaces[s]].Side!(sample);
                nearest = Math.Min(nearest, Math.Abs(distance));
                if (distance > 0) its |= 1 << s;
            }
            if (its == sides && nearest > 0) like.Add((sample, nearest));
        }
        return like;
    }

    private static IEnumerable<Point3D> Samples(BoundingBox3D box)
    {
        const int n = 7;
        var size = box.Max - box.Min;
        for (int k = 0; k < n; k++) for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
            yield return new(box.Min.X + size.X * (i + .5) / n, box.Min.Y + size.Y * (j + .5) / n, box.Min.Z + size.Z * (k + .5) / n);
    }

    private ContinuumPointClassification? Ask(Point3D point)
    {
        Interlocked.Increment(ref Queries);
        return exact(point);
    }

    // A point near `point` with the wanted sides of the surfaces it is on, and unchanged sides of the others.
    private Point3D? Offset(Point3D point, Block block, int wanted, int on, double tolerance)
    {
        var at = point;
        double reach = Math.Max(4 * tolerance, step * 1e-4);
        for (int round = 0; round < 3; round++)
        {
            bool settled = true;
            for (int s = 0; s < block.Surfaces.Length; s++)
            {
                if ((on >> s & 1) == 0) continue;
                var side = surfaces[block.Surfaces[s]].Side!;
                double target = (wanted >> s & 1) != 0 ? reach : -reach, distance = side(at);
                if (Math.Sign(distance) == Math.Sign(target) && Math.Abs(distance) > reach / 2) continue;
                settled = false;
                double h = step * 1e-5;
                var slope = new Vector3D(side(at + new Vector3D(h, 0, 0)) - side(at - new Vector3D(h, 0, 0)), side(at + new Vector3D(0, h, 0)) - side(at - new Vector3D(0, h, 0)),
                    side(at + new Vector3D(0, 0, h)) - side(at - new Vector3D(0, 0, h))) / (2 * h);
                if (!(slope.LengthSquared > 1e-6)) return null;
                at += slope * ((target - distance) / slope.LengthSquared);
            }
            if (settled) break;
        }
        for (int s = 0; s < block.Surfaces.Length; s++)
        {
            double distance = surfaces[block.Surfaces[s]].Side!(at);
            if (Math.Abs(distance) <= tolerance || distance > 0 != ((wanted >> s & 1) != 0)) return null;
        }
        return at;
    }

    // The signed distance to the face's whole surface, positive on one side, and a box that holds the face.
    private static (string Key, Func<Point3D, double>? Side, BoundingBox3D Box) Describe(BrepBody body, FaceId id, BoundingBox3D bounds)
    {
        if (!body.TryGetFaceSurface(id, out var surface) || surface is null) return ("", null, bounds);
        static string K(params double[] v) => string.Join(",", v.Select(x => Math.Round(x, 7) + 0d));
        static string P(Point3D p) => K(p.X, p.Y, p.Z);
        static string V(Vector3D d) => K(d.X, d.Y, d.Z);
        switch (surface.Kind)
        {
            case SurfaceGeometryKind.Plane:
            {
                var plane = surface.Plane!.Value; var normal = plane.Normal.ToVector(); var origin = plane.Origin;
                // One key for a plane however it is written.
                double first = Math.Abs(normal.X) > 1e-9 ? normal.X : Math.Abs(normal.Y) > 1e-9 ? normal.Y : normal.Z;
                if (first < 0) normal *= -1;
                double offset = normal.Dot(origin - Point3D.Origin);
                return ("plane " + V(normal) + K(offset), p => normal.Dot(p - Point3D.Origin) - offset, Box(body, id, bounds));
            }
            case SurfaceGeometryKind.Cylinder:
            {
                var c = surface.Cylinder!.Value; var axis = c.Axis.ToVector(); var origin = c.Origin; var radius = c.Radius;
                var foot = Point3D.Origin + ((origin - Point3D.Origin) - axis * axis.Dot(origin - Point3D.Origin));
                if ((Math.Abs(axis.X) > 1e-9 ? axis.X : Math.Abs(axis.Y) > 1e-9 ? axis.Y : axis.Z) < 0) axis *= -1;
                return ("cylinder " + V(axis) + P(foot) + K(radius), p => { var d = p - origin; return (d - axis * axis.Dot(d)).Length - radius; }, Around(body, id, bounds, origin, axis, _ => radius));
            }
            case SurfaceGeometryKind.Cone:
            {
                var c = surface.Cone!.Value; var axis = c.Axis.ToVector(); var apex = c.Apex; double cos = Math.Cos(c.SemiAngleRadians), sin = Math.Sin(c.SemiAngleRadians), tan = sin / cos;
                // The nappe opens along the axis. Behind the apex the value stays positive and no larger than the distance.
                return ("cone " + V(axis) + P(apex) + K(cos), p => { var d = p - apex; double h = axis.Dot(d); return (d - axis * h).Length * cos - h * sin; }, Around(body, id, bounds, apex, axis, h => Math.Abs(h) * tan));
            }
            case SurfaceGeometryKind.Sphere:
            {
                var s = surface.Sphere!.Value; var center = s.Center; var radius = s.Radius; var r = new Vector3D(radius, radius, radius);
                return ("sphere " + P(center) + K(radius), p => (p - center).Length - radius, new(center - r, center + r));
            }
            case SurfaceGeometryKind.Torus:
            {
                var t = surface.Torus!.Value; var axis = t.Axis.ToVector(); var center = t.Center; double major = t.MajorRadius, minor = t.MinorRadius;
                // A spindle torus crosses itself; its sides are not two.
                if (minor >= major) return ("", null, bounds);
                var r = new Vector3D(major + minor, major + minor, major + minor);
                return ("torus " + V(axis) + P(center) + K(major, minor), p => { var d = p - center; double h = axis.Dot(d); return Math.Sqrt(Math.Pow((d - axis * h).Length - major, 2) + h * h) - minor; }, new(center - r, center + r));
            }
            default: return ("", null, bounds);
        }
    }

    private static List<Point3D> EdgePoints(BrepBody body, FaceId id)
    {
        var points = new List<Point3D>();
        foreach (var loop in body.GetLoopIds(id))
            foreach (var coedge in body.GetCoedgeIds(loop))
            {
                var edge = body.Topology.GetCoedge(coedge).EdgeId;
                if (!body.TryGetEdgeCurve(edge, out var curve) || curve is null || !body.Bindings.TryGetEdgeBinding(edge, out var binding)) return [];
                var interval = binding.TrimInterval ?? new Aetheris.Kernel.Core.Geometry.ParameterInterval(0, 1);
                int n = curve.Kind == CurveGeometryKind.Line3 ? 1 : 64;
                for (int i = 0; i <= n; i++)
                {
                    try { points.Add(ImportedBrepAnalysisRegion.Evaluate(curve, interval.Start + (interval.End - interval.Start) * i / n)); }
                    catch (NotSupportedException) { return []; }
                }
            }
        return points;
    }

    // Padded for the sag between samples; a box that is too large only lists a surface where it is not needed.
    private static BoundingBox3D Box(BrepBody body, FaceId id, BoundingBox3D bounds)
    {
        var points = EdgePoints(body, id);
        if (points.Count == 0) return bounds;
        var min = new Point3D(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z));
        var max = new Point3D(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z));
        double pad = (max - min).Length * 2e-3 + 1e-6;
        return new(min - new Vector3D(pad, pad, pad), max + new Vector3D(pad, pad, pad));
    }

    // The whole band of a surface of revolution between the axial extremes of a face's edges.
    private static BoundingBox3D Around(BrepBody body, FaceId id, BoundingBox3D bounds, Point3D origin, Vector3D axis, Func<double, double> radius)
    {
        var points = EdgePoints(body, id);
        if (points.Count == 0) return bounds;
        double low = points.Min(p => axis.Dot(p - origin)), high = points.Max(p => axis.Dot(p - origin)), pad = (high - low) * 2e-3 + 1e-6, r = Math.Max(radius(low), radius(high)) * (1 + 1e-6) + pad;
        double Lateral(double a) => r * Math.Sqrt(Math.Max(0, 1 - a * a)) + pad;
        var side = new Vector3D(Lateral(axis.X), Lateral(axis.Y), Lateral(axis.Z));
        Point3D a = origin + axis * low, b = origin + axis * high;
        return new(new Point3D(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)) - side, new Point3D(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z)) + side);
    }

    private static BoundingBox3D Union(BoundingBox3D a, BoundingBox3D b) =>
        new(new(Math.Min(a.Min.X, b.Min.X), Math.Min(a.Min.Y, b.Min.Y), Math.Min(a.Min.Z, b.Min.Z)), new(Math.Max(a.Max.X, b.Max.X), Math.Max(a.Max.Y, b.Max.Y), Math.Max(a.Max.Z, b.Max.Z)));
}
