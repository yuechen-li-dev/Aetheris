using Aetheris.Kernel.Core.Brep.Surgery;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

/// <summary>Closed, coaxial cavity. The entry, exit and every intervening face are proved by adjacency.</summary>
public sealed record ImportedBore(FaceId Entry, FaceId? Exit, FaceId[] Faces, LoopId[] Openings,
    Point3D Center, int Axis, int Sign, double Diameter, double Depth, BoreProfile Profile, double? OpeningWall);

public static partial class BrepThroughHoleRevision
{
    // Start at a complete inner rim. Walk inwards, accepting only a single straight shaft,
    // optionally preceded by a cone or an annular shoulder and optionally ending on a disk.
    public static IReadOnlyList<ImportedBore> DiscoverBores(BrepBody body, double tolerance)
        => DiscoverBores(body, tolerance, includePlain: false);

    private static IReadOnlyList<ImportedBore> DiscoverBores(BrepBody body, double tolerance, bool includePlain)
    {
        var result = new List<ImportedBore>();
        var uses = Incidence(body);
        var candidates = new List<ImportedBore>();
        foreach (var face in body.Topology.Faces)
        {
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var surface) || surface?.Plane is null) continue;
            foreach (var loop in face.LoopIds)
            {
                try
                {
                    if (!Inner(loop) || !EdgesOf(loop).Any(e => Curve(body, e).Circle3.HasValue)) continue;
                    var bore = Follow(face.Id, loop);
                    if (bore is not null) candidates.Add(bore);
                }
                catch (Exception e) when (IsRecognitionFailure(e)) { /* incomplete or unsupported chain */ }
            }
        }
        // A shoulder can itself look like a shaft entry. Prefer the complete cavity
        // regardless of the order in which a STEP writer numbered the faces.
        var accepted = new HashSet<FaceId>();
        foreach (var bore in candidates.OrderByDescending(candidate => candidate.Faces.Length))
        {
            if (bore.Faces.Any(accepted.Contains)) continue;
            accepted.UnionWith(bore.Faces);
            result.Add(bore);
        }
        return result;

        bool Inner(LoopId loop) => body.Bindings.GetFaceBoundaryRoleBinding(loop).Role == FaceBoundaryRole.Inner;
        HashSet<EdgeId> EdgesOf(LoopId loop) => body.Topology.GetLoop(loop).CoedgeIds.Select(c => body.Topology.GetCoedge(c).EdgeId).ToHashSet();
        Vector3D Normal(FaceId id) => Surface(body, id).Plane!.Value.Normal.ToVector() *
            (body.Bindings.GetFaceBinding(id).Orientation.IsAlignedWithSurface ? 1 : -1);

        ImportedBore? Follow(FaceId entry, LoopId mouth)
        {
            var normal = Normal(entry);
            var axis = Array.FindIndex(new[] { 0, 1, 2 }, i => normal.Cross(AxisVector(i)).Length <= Tol);
            if (axis < 0) return null;
            int sign = normal.Dot(AxisVector(axis)) > 0 ? 1 : -1;
            var inward = AxisVector(axis) * -sign;
            var rim = EdgesOf(mouth);
            var start = Ring(rim);
            var center = start.Center;
            var outer = start.Radius;
            var faces = new HashSet<FaceId>();
            double? shoulder = null, angle = null;
            double z = 0, radius = outer;
            FaceId? exit = null;
            var openings = new List<LoopId> { mouth };
            double? wall = Gap(entry, mouth, center, outer);

            for (int pass = 0; pass < 2; pass++)
            {
                // All patches of a split wall must share these exact two rings.
                var from = rim;
                var group = from.SelectMany(e => uses[e]).Where(id => id != entry && !faces.Contains(id)).ToHashSet();
                if (group.Count == 0) return null;
                var next = new HashSet<EdgeId>();
                double? coneAngle = null;
                foreach (var id in group)
                {
                    var f = body.Topology.GetFace(id);
                    if (body.Bindings.GetFaceBinding(id).Orientation.IsAlignedWithSurface || f.LoopIds.Count != 1) return null;
                    var surface = Surface(body, id);
                    if (surface.Cone is { } cone && pass == 0 && cone.Axis.ToVector().Dot(inward) < -1 + Tol)
                    {
                        coneAngle = cone.SemiAngleRadians * 360 / double.Pi;
                        if (angle is { } a && double.Abs(a - coneAngle.Value) > Tol) return null;
                        angle = coneAngle;
                    }
                    else if (surface.Cylinder is not { } cylinder || double.Abs(cylinder.Radius - radius) > Tol ||
                        cylinder.Axis.ToVector().Cross(inward).Length > Tol || Radial(cylinder.Origin - center, axis).Length > Tol) return null;
                    foreach (var edge in Edges(body, f))
                    {
                        if (uses[edge].Length != 2) return null;
                        if (from.Contains(edge)) continue;
                        if (Curve(body, edge).Circle3.HasValue) next.Add(edge);
                        else if (Curve(body, edge).Line3 is null || !uses[edge].All(group.Contains)) return null;
                    }
                }
                if (group.Any(id => Surface(body, id).Cone.HasValue != coneAngle.HasValue)) return null;
                faces.UnionWith(group);
                var end = Ring(next);
                double depth = (end.Center - center).Dot(inward);
                if (depth <= z + tolerance || Radial(end.Center - center, axis).Length > Tol) return null;
                z = depth;
                if (coneAngle.HasValue)
                {
                    if (radius <= end.Radius + tolerance ||
                        double.Abs(radius - end.Radius - depth * double.Tan(coneAngle.Value * double.Pi / 360)) > tolerance) return null;
                    radius = end.Radius;
                    rim = next;
                    continue;
                }
                if (double.Abs(radius - end.Radius) > Tol) return null;
                var other = next.SelectMany(e => uses[e]).Where(id => !group.Contains(id)).Distinct().ToArray();
                if (other.Length != 1 || faces.Contains(other[0]) || other[0] == entry) return null;
                var cap = body.Topology.GetFace(other[0]);
                if (Surface(body, cap.Id).Plane is null) return null;
                var boundary = cap.LoopIds.Single(l => EdgesOf(l).SetEquals(next));
                if (Inner(boundary))
                {
                    if (pass == 0 && (!includePlain || sign < 0) || Normal(cap.Id).Dot(inward) < 1 - Tol) return null;
                    exit = cap.Id;
                    openings.Add(boundary);
                    var otherGap = Gap(cap.Id, boundary, end.Center, radius);
                    wall = wall is { } w && otherGap is { } v ? double.Min(w, v) : null;
                }
                else
                {
                    if (Normal(cap.Id).Dot(inward) > -1 + Tol) return null;
                    faces.Add(cap.Id);
                    if (cap.LoopIds.Count == 2 && pass == 0)
                    {
                        var inner = cap.LoopIds.Single(Inner);
                        rim = EdgesOf(inner);
                        var bore = Ring(rim);
                        if ((bore.Center - end.Center).Length > Tol || radius <= bore.Radius + tolerance) return null;
                        shoulder = z;
                        radius = bore.Radius;
                        continue;
                    }
                    if (cap.LoopIds.Count != 1) return null;
                }
                if (radius <= tolerance) return null;
                return new(entry, exit, faces.OrderBy(id => id.Value).ToArray(), openings.ToArray(), center, axis, sign,
                    2 * radius, z, new(exit is null ? z : null, pass == 0 ? null : 2 * outer, shoulder, angle), wall);
            }
            return null;

            Circle3Curve Ring(HashSet<EdgeId> edges)
            {
                var circle = Curve(body, edges.First()).Circle3 ?? throw new ArgumentException("Expected a circular rim.");
                double total = 0;
                foreach (var id in edges)
                {
                    if (Curve(body, id).Circle3 is not { } arc || (arc.Center - circle.Center).Length > Tol ||
                        arc.Normal.ToVector().Cross(inward).Length > Tol || double.Abs(arc.Radius - circle.Radius) > Tol ||
                        body.Bindings.GetEdgeBinding(id).TrimInterval is not { } trim) throw new ArgumentException("Inconsistent rim.");
                    total += double.Abs(trim.End - trim.Start);
                }
                if (double.Abs(total - double.Tau) > Tol) throw new ArgumentException("Incomplete rim.");
                return circle;
            }

            double? Gap(FaceId owner, LoopId excluded, Point3D c, double r)
            {
                var distance = body.Topology.GetFace(owner).LoopIds.Where(l => l != excluded).SelectMany(EdgesOf)
                    .Select(e => BoundaryDistance(body, e, c, tolerance, axis) ?? double.NaN).DefaultIfEmpty(double.NaN).Min();
                return double.IsFinite(distance) ? distance - r : null;
            }
        }
    }

    internal static BrepBody FillBore(BrepBody body, ImportedBore bore, ThroughHoleEditBounds bounds, double tolerance)
    {
        RequireQualified(body, tolerance);
        var radius = (bore.Profile.MouthDiameter ?? bore.Diameter) / 2;
        var end = bore.Center - AxisVector(bore.Axis) * (bore.Sign * bore.Depth);
        var box = new Box(bounds.Min, bounds.Max);
        for (int i = 0; i < 3; i++)
        {
            var a = Coordinate(bore.Center, i);
            var b = Coordinate(end, i);
            if (i == bore.Axis ? double.Abs(Coordinate(bounds.Min,i) - double.Min(a,b)) > Tol ||
                double.Abs(Coordinate(bounds.Max,i) - double.Max(a,b)) > Tol :
                a - radius <= Coordinate(bounds.Min,i) + tolerance || a + radius >= Coordinate(bounds.Max,i) - tolerance)
                throw new ArgumentException("The edit bounds must contain the complete recess and span its full depth.");
        }
        foreach (var f in body.Topology.Faces)
            if (f.Id != bore.Entry && f.Id != bore.Exit && !bore.Faces.Contains(f.Id) && box.Overlaps(FaceBounds(body,f), tolerance))
                throw new ArgumentException("The hole region may intersect another surface. Isolate the whole bore before editing.");
        var filled = BrepLocalBoundaryRewrite.Apply(body, bore.Faces.ToHashSet(), bore.Openings.ToHashSet());
        BrepLocalEditValidation.RequireQualified(filled, tolerance, body);
        return filled;
    }
}
