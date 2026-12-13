using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Queries;

/// <summary>Distances from the entry surface. Blind depth ends at the full-diameter floor.</summary>
public sealed record HoleSection(string Kind, bool FromHigh, double Depth, double MouthDiameter,
    double RecessDepth, double? IncludedAngle, double PointDepth, IReadOnlyList<FaceId> DetailFaces);
public sealed record AngleStock(double UprightThickness, double FootThickness);

public sealed record RectangularPlateHole(FaceId Wall, double X, double Y, double Diameter)
{
    // For an upright (X drilling axis), X and Y are world Y and Z in the right view.
    public int Axis { get; init; } = 2;
    public HoleSection? Section { get; init; }
    public double EnvelopeDiameter => Section?.MouthDiameter ?? Diameter;
    /// <summary>Every face of the hole's wall: <see cref="Wall"/> alone when it is one seamed face.</summary>
    public IReadOnlyList<FaceId> Walls { get; init; } = [Wall];
}
public sealed record RectangularPlateDefinition(Point3D Origin, double Width, double Height, double Thickness,
    IReadOnlyList<RectangularPlateHole> Holes, IReadOnlyList<FaceId> CoveredFaces)
{
    public AngleStock? Angle { get; init; }
    public IReadOnlyList<EdgeId> StockEdges { get; init; } = [];
}

/// <summary>Exact, deliberately closed recognition of an axis-aligned rectangular plate with
/// separated circular Z-through holes. Every face/loop/edge must be accounted for. No sampled
/// bounding box, feature history or display mesh is used to claim a complete definition.</summary>
public static partial class BrepRectangularPlateQuery
{
    private const double Epsilon = 1e-7;
    public static bool TryDefine(BrepBody body, out RectangularPlateDefinition? definition, out string reason)
    {
        definition = null;
        reason = "Complete dimension planning currently requires six rectangular stock planes and disjoint circular Z-through holes.";
        var planes = new List<(Face Face, PlaneSurface Plane, int Axis)>();
        var walls = new List<(Face Face, CylinderSurface Cylinder)>();
        if (body.Topology.Bodies.Count() != 1 || body.Topology.Shells.Count() != 1) return false;
        if (body.FaceOrientationReport is { } orientation && orientation.Shells.Any(s => !s.IsClosedManifold || s.Qualification != FaceOrientationQualification.DerivedQualified))
        { reason = "Complete dimensions require a qualified closed shell with resolved material-side orientation."; return false; }
        foreach (var face in body.Topology.Faces)
        {
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var surface)) return false;
            if (surface?.Plane is { } plane)
            {
                var n = plane.Normal.ToVector();
                var axis = Axis(n);
                if (axis < 0)
                { reason = $"Face {face.Id.Value} has a non-axis-aligned plane; complete rectangular-stock recognition requires axis-aligned stock planes."; return false; }
                planes.Add((face, plane, axis));
            }
            else if (surface?.Cylinder is { } cylinder && Axis(cylinder.Axis.ToVector()) == 2)
            {
                if (!body.Bindings.TryGetFaceBinding(face.Id, out var binding) || binding.Orientation.IsAlignedWithSurface)
                { reason = $"Face {face.Id.Value} has cylindrical support without inward hole-wall orientation; stock cylinders and bosses are not rectangular-stock through holes."; return false; }
                walls.Add((face, cylinder));
            }
            else
            { reason = $"Face {face.Id.Value} has unsupported stock/hole support {surface?.Kind}; complete recognition admits stock planes and circular Z-through-hole walls."; return false; }
        }
        if (planes.Count != 6 || Enumerable.Range(0, 3).Any(a => planes.Count(p => p.Axis == a) != 2))
        { reason = $"Complete rectangular-stock recognition requires six stock planes (two per axis); found {planes.Count}."; return false; }
        double Coordinate(Point3D p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
        var min = Enumerable.Range(0, 3).Select(a => planes.Where(p => p.Axis == a).Min(p => Coordinate(p.Plane.Origin, a))).ToArray();
        var max = Enumerable.Range(0, 3).Select(a => planes.Where(p => p.Axis == a).Max(p => Coordinate(p.Plane.Origin, a))).ToArray();
        if (Enumerable.Range(0, 3).Any(a => max[a] - min[a] <= Epsilon)) return false;
        var holes = new List<RectangularPlateHole>();
        var ringEdges = new HashSet<EdgeId>();
        // A hole's wall is one face with a seam, or several faces of one cylinder (split at generators) that together
        // go once around; either way its rims are circular arcs at the stock's bottom and top, 2π in all at each.
        var holeEdgeCount = 0;
        foreach (var group in walls.GroupBy(w => (Q(w.Cylinder.Origin.X), Q(w.Cylinder.Origin.Y), Q(w.Cylinder.Radius))))
        {
            var cylinder = group.First().Cylinder;
            var arcs = new HashSet<EdgeId>(); var generators = new Dictionary<EdgeId, int>();
            var sweep = new[] { 0d, 0d };
            foreach (var (face, _) in group)
            {
                if (face.LoopIds.Count != 1) return false;
                var uses = body.Topology.GetLoop(face.LoopIds[0]).CoedgeIds.Select(body.Topology.GetCoedge).ToArray();
                foreach (var use in uses)
                {
                    var edge = use.EdgeId;
                    if (!body.TryGetEdgeCurveGeometry(edge, out var curve)) return false;
                    if (curve?.Circle3 is { } circle)
                    {
                        if (!body.Bindings.TryGetEdgeBinding(edge, out var binding) || binding.TrimInterval is not { } interval) return false;
                        if (!Near(circle.Radius, cylinder.Radius) || !Near(circle.Center.X, cylinder.Origin.X)
                            || !Near(circle.Center.Y, cylinder.Origin.Y) || Axis(circle.Normal.ToVector()) != 2) return false;
                        var level = Near(circle.Center.Z, min[2]) ? 0 : Near(circle.Center.Z, max[2]) ? 1 : -1;
                        if (level < 0 || !arcs.Add(edge) || !ringEdges.Add(edge)) return false;
                        sweep[level] += System.Math.Abs(interval.End - interval.Start);
                        var e = body.Topology.GetEdge(edge);
                        foreach (var vertex in new[] { e.StartVertexId, e.EndVertexId })
                            if (!body.TryGetVertexPoint(vertex, out var point) || !Near(point.Z, circle.Center.Z)
                                || !Near(System.Math.Sqrt(System.Math.Pow(point.X - circle.Center.X, 2) + System.Math.Pow(point.Y - circle.Center.Y, 2)), circle.Radius)) return false;
                    }
                    else if (curve?.Line3 is { } line && Axis(line.Direction.ToVector()) == 2)
                    {
                        if (!BoundLineMatchesVertices(body, edge, out var a, out var b)
                            || !Near(a.X, b.X) || !Near(a.Y, b.Y)
                            || !Near(System.Math.Min(a.Z, b.Z), min[2]) || !Near(System.Math.Max(a.Z, b.Z), max[2])
                            || !Near(System.Math.Sqrt(System.Math.Pow(a.X - cylinder.Origin.X, 2) + System.Math.Pow(a.Y - cylinder.Origin.Y, 2)), cylinder.Radius)) return false;
                        generators[edge] = generators.GetValueOrDefault(edge) + 1;
                    }
                    else return false;
                }
            }
            // Each generator is walked twice, by the faces either side of it (or by a seamed face both ways).
            if (generators.Count == 0 || generators.Values.Any(count => count != 2)
                || sweep.Any(total => System.Math.Abs(total - 2 * System.Math.PI) > Epsilon)) return false;
            holeEdgeCount += arcs.Count + generators.Count;
            var x = cylinder.Origin.X; var y = cylinder.Origin.Y; var r = cylinder.Radius;
            if (x - r <= min[0] + Epsilon || x + r >= max[0] - Epsilon || y - r <= min[1] + Epsilon || y + r >= max[1] - Epsilon) return false;
            if (holes.Any(h => System.Math.Sqrt(System.Math.Pow(h.X - x, 2) + System.Math.Pow(h.Y - y, 2)) <= h.Diameter / 2 + r + Epsilon)) return false;
            holes.Add(new(group.Min(w => w.Face.Id.Value) is var first ? group.First(w => w.Face.Id.Value == first).Face.Id : default, x, y, 2 * r)
                { Walls = group.Select(w => w.Face.Id).OrderBy(id => id.Value).ToArray() });
        }
        var stockEdges = new HashSet<EdgeId>();
        var planeRingUses = new Dictionary<EdgeId, int>();
        foreach (var (face, plane, axis) in planes)
        {
            var rectangles = 0;
            foreach (var loopId in face.LoopIds)
            {
                var edges = body.Topology.GetLoop(loopId).CoedgeIds.Select(body.Topology.GetCoedge).Select(c => c.EdgeId).ToArray();
                if (edges.Length > 0 && edges.All(ringEdges.Contains) && axis == 2)
                {
                    foreach (var edge in edges)
                    {
                        body.TryGetEdgeCurveGeometry(edge, out var ring);
                        if (!Near(ring!.Circle3!.Value.Center.Z, plane.Origin.Z)) return false;
                        planeRingUses[edge] = planeRingUses.GetValueOrDefault(edge) + 1;
                    }
                    continue;
                }
                if (edges.Length != 4 || edges.Distinct().Count() != 4) return false;
                var corners = new HashSet<(int, int, int)>();
                foreach (var id in edges)
                {
                    if (!body.TryGetEdgeCurveGeometry(id, out var curve) || curve?.Kind != CurveGeometryKind.Line3) return false;
                    if (!BoundLineMatchesVertices(body, id, out var a, out var b)) return false;
                    foreach (var point in new[] { a, b })
                    {
                        var indices = new int[3];
                        for (var i = 0; i < 3; i++)
                        {
                            var value = Coordinate(point, i);
                            indices[i] = Near(value, min[i]) ? 0 : Near(value, max[i]) ? 1 : -1;
                            if (indices[i] < 0 || i == axis && !Near(value, Coordinate(plane.Origin, axis))) return false;
                        }
                        corners.Add((indices[0], indices[1], indices[2]));
                    }
                    if (Enumerable.Range(0, 3).Count(i => !Near(Coordinate(a, i), Coordinate(b, i))) != 1) return false;
                    stockEdges.Add(id);
                }
                if (corners.Count != 4) return false;
                rectangles++;
            }
            if (rectangles != 1) return false;
        }
        if (stockEdges.Count != 12 || ringEdges.Any(e => planeRingUses.GetValueOrDefault(e) != 1)
            || body.Topology.Edges.Count() != 12 + holeEdgeCount) return false;
        definition = new(new(min[0], min[1], min[2]), max[0] - min[0], max[1] - min[1], max[2] - min[2],
            holes.OrderBy(h => h.Y).ThenBy(h => h.X).ToArray(), body.Topology.Faces.Select(f => f.Id).ToArray()) { StockEdges = stockEdges.OrderBy(e => e.Value).ToArray() };
        reason = "Every face and boundary is covered by exact stock planes and full circular through-hole walls.";
        return true;
    }

    private static bool Near(double a, double b) => System.Math.Abs(a - b) <= Epsilon;
    private static long Q(double value) => (long)System.Math.Round(value / Epsilon);
    private static bool BoundLineMatchesVertices(BrepBody body, EdgeId id, out Point3D a, out Point3D b)
    {
        a = default; b = default;
        var edge = body.Topology.GetEdge(id);
        if (!body.TryGetVertexPoint(edge.StartVertexId, out a) || !body.TryGetVertexPoint(edge.EndVertexId, out b)
            || !body.TryGetEdgeCurveGeometry(id, out var curve) || curve?.Line3 is not { } line
            || !body.Bindings.TryGetEdgeBinding(id, out var binding) || binding.TrimInterval is not { } interval) return false;
        var start = line.Evaluate(interval.Start); var end = line.Evaluate(interval.End);
        return (a - start).Length <= Epsilon && (b - end).Length <= Epsilon || (a - end).Length <= Epsilon && (b - start).Length <= Epsilon;
    }
    private static int Axis(Vector3D v)
    {
        const double angularEpsilon = 1e-12;
        var values = new[] { System.Math.Abs(v.X), System.Math.Abs(v.Y), System.Math.Abs(v.Z) };
        for (var i = 0; i < 3; i++)
            if (System.Math.Abs(values[i] - 1) <= angularEpsilon && Enumerable.Range(0, 3).Where(a => a != i).All(a => values[a] <= angularEpsilon)) return i;
        return -1;
    }
}
