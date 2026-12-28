using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    /// <summary>From one of the four outside faces to a feature: the form <see cref="ProjectComposeLocation"/> measures.</summary>
    private static bool FromOutside(string from, string to) => from is "face(+X)" or "face(-X)" or "face(+Y)" or "face(-Y)" && !to.StartsWith("face(", StringComparison.Ordinal);

    /// <summary>The walls of a hole, boss or pocket; null when the end is a face.</summary>
    private static int[]? PlacementFaces(string end, PrismaticProfileCompositionFeature? feature, SemanticTopologyCorrespondence? correspondence,
        IReadOnlyDictionary<string, string>? holes)
    {
        if (end.StartsWith("face(", StringComparison.Ordinal)) return null;
        if (holes?.GetValueOrDefault(end) is { } hole)
            return (correspondence?.Descendants ?? []).Where(d => d.Face.HasValue && (d.SourceStableId == hole || d.ParentStableId == hole)
                    && d.Role is not (SemanticTopologyRole.HoleCounterboreWallFace or SemanticTopologyRole.HoleCountersinkWallFace or SemanticTopologyRole.HoleCounterboreShoulderFace or SemanticTopologyRole.HoleDrillPointFace))
                .Select(d => d.Face!.Value.Value).Distinct().Order().ToArray();
        var profile = (feature?.Bosses ?? []).FirstOrDefault(b => b.Name == end)?.ProfileReference ?? (feature?.Pockets ?? []).FirstOrDefault(p => p.Name == end)?.ProfileReference;
        return profile is null ? [] : ProfileWalls(correspondence, profile).Order().ToArray();
    }

    /// <summary>A <c>Location</c> between two features, or between a feature and any flat face, measured on the built body.</summary>
    private static Step242SemanticPmiDimension MeasurePlacement(FirmamentV2BoundPmiRecord record, string from, BrepBody? body, Func<string, int[]> faces)
    {
        var to = record.Targets[0];
        Step242SemanticPmiDimension Row(string kind, double value, int[] a, int[] b) => new("compose:" + (to.StartsWith("face(", StringComparison.Ordinal) ? from : to) + "#" + record.Name,
            record.Name, kind + (record.Basic ? " basic" : ""), Math.Round(value, 9), record.DimensionTolerance?.Plus, record.DimensionTolerance?.Minus)
            { StandardKind = "linear distance", GeometricFaceIds = [.. a.Concat(b).Distinct().Order()], LocationFaces = (a, b) };
        Step242SemanticPmiDimension No(string reason) => new("compose:" + to + "#" + record.Name, record.Name, "unresolved", 0, null, null)
            { StandardKind = "unresolved", GeometricFaceIds = [-1], Unresolved = reason };
        if (body is null) return No("the part has no body to measure.");

        var (origin, target) = (faces(from), faces(to));
        if (origin.Length == 0) return No($"{from} names no face of the built part.");
        if (target.Length == 0) return No($"{to} names no face of the built part.");
        if (from.StartsWith("face(", StringComparison.Ordinal) || to.StartsWith("face(", StringComparison.Ordinal))
        {
            var (flat, feature, name) = from.StartsWith("face(", StringComparison.Ordinal) ? (origin, target, to) : (target, origin, from);
            if (body.GetFaceSurface(new FaceId(flat[0])).Plane is not { } plane || flat.Any(id => body.GetFaceSurface(new FaceId(id)).Plane is not { } other
                    || other.Normal.ToVector().Cross(plane.Normal.ToVector()).Length > 1e-9 || Math.Abs((other.Origin - plane.Origin).Dot(plane.Normal.ToVector())) > 1e-6))
                return No($"{(from.StartsWith("face(", StringComparison.Ordinal) ? from : to)} is not one flat face.");
            if (Axis(body, feature) is not { } line) return No($"{name} has no axis or centre to measure to.");
            if (Math.Abs(line.Along.Dot(plane.Normal.ToVector())) > 1e-8) return No($"{name} is not parallel to that face, so it has no single distance from it.");
            return Row("location between", Math.Abs((line.At - plane.Origin).Dot(plane.Normal.ToVector())), origin, target);
        }
        if (Axis(body, origin) is not { } a) return No($"{from} has no axis or centre to measure from.");
        if (Axis(body, target) is not { } b) return No($"{to} has no axis or centre to measure to.");
        var gap = b.At - a.At;
        if (record.Along is { } named)
        {
            var axis = named switch { "X" => new Vector3D(1, 0, 0), "Y" => new Vector3D(0, 1, 0), _ => new Vector3D(0, 0, 1) };
            if (Math.Abs(a.Along.Dot(axis)) > 1e-8 || Math.Abs(b.Along.Dot(axis)) > 1e-8) return No($"{from} and {to} do not both run square to {named}.");
            var value = Math.Abs(gap.Dot(axis));
            return value < 1e-9 ? No($"{from} and {to} are at the same {named}.") : Row("location between " + named, value, origin, target) with { Along = axis };
        }
        if (a.Along.Cross(b.Along).Length > 1e-8) return No($"{from} and {to} are not parallel. Say along which axis to measure.");
        var straight = (gap - a.Along * gap.Dot(a.Along)).Length;
        return straight < 1e-9 ? No($"{from} and {to} share one axis.") : Row("location between", straight, origin, target);
    }

    /// <summary>The one axis a feature's round walls share, or the middle of a prismatic feature's walls along their own direction.</summary>
    private static (Point3D At, Vector3D Along)? Axis(BrepBody body, int[] faces)
    {
        var surfaces = faces.Select(id => body.GetFaceSurface(new FaceId(id))).ToArray();
        if (surfaces.All(s => s.Cylinder is not null))
        {
            var first = surfaces[0].Cylinder!.Value; var axis = first.Axis.ToVector();
            if (surfaces.All(s => s.Cylinder!.Value.Axis.ToVector().Cross(axis).Length < 1e-9 && (s.Cylinder.Value.Origin - first.Origin).Cross(axis).Length < 1e-7)) return (first.Origin, axis);
        }
        // The walls of a pocket or boss all run one way: square to each of their normals.
        var normals = surfaces.Where(s => s.Plane is not null).Select(s => s.Plane!.Value.Normal.ToVector()).ToArray();
        var along = surfaces.FirstOrDefault(s => s.Cylinder is not null)?.Cylinder?.Axis.ToVector()
            ?? normals.Select(n => n.Cross(normals[0])).Where(c => c.Length > 1e-6).Select(c => c * (1 / c.Length)).Cast<Vector3D?>().FirstOrDefault();
        if (along is not { } run || normals.Any(n => Math.Abs(n.Dot(run)) > 1e-8) || surfaces.Any(s => s.Cylinder is null && s.Plane is null)) return null;
        var side = Math.Abs(run.X) < .9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
        var u = side - run * side.Dot(run); u *= 1 / u.Length; var v = run.Cross(u);
        // Flat walls reach as far as their planes; round ones as far as their own extreme lines.
        var points = faces.SelectMany(id => body.Topology.GetFace(new FaceId(id)).LoopIds).SelectMany(l => body.Topology.GetLoop(l).CoedgeIds)
            .Select(c => body.Topology.GetEdge(body.Topology.GetCoedge(c).EdgeId)).SelectMany(e => new[] { e.StartVertexId, e.EndVertexId }).Distinct()
            .Select(id => body.TryGetVertexPoint(id, out var p) ? p : (Point3D?)null).OfType<Point3D>().Select(p => p - Point3D.Origin)
            .Concat(surfaces.Where(s => s.Cylinder is not null).SelectMany(s => new[] { u, v }.SelectMany(d => new[] { d, d * -1 }).Select(d => (s, d)))
                .Where(e => surfaces.Any(s => s.Plane is { } p && Math.Abs(Math.Abs(p.Normal.ToVector().Dot(e.d)) - 1) < 1e-9) is false)
                .Select(e => e.s.Cylinder!.Value.Origin - Point3D.Origin + e.d * e.s.Cylinder.Value.Radius)).ToArray();
        if (points.Length == 0) return null;
        double Middle(Vector3D d) => (points.Min(p => p.Dot(d)) + points.Max(p => p.Dot(d))) / 2;
        return (Point3D.Origin + u * Middle(u) + v * Middle(v), run);
    }

    /// <summary>The radius of named Profile segments (<c>Outline.Corner.Radius</c>), counted once per arc.</summary>
    private static Step242SemanticPmiDimension MeasureSegments(FirmamentV2BoundPmiRecord record, BrepBody? body, SemanticTopologyCorrespondence? correspondence)
    {
        var target = "compose:" + string.Join("+", record.Targets.Select(t => t[..^".Radius".Length])) + "#" + record.Name;
        Step242SemanticPmiDimension No(string reason) => new(target, record.Name, "unresolved", 0, null, null)
            { StandardKind = "unresolved", GeometricFaceIds = [-1], Unresolved = reason };
        var all = new List<int>(); double? radius = null;
        foreach (var named in record.Targets)
        {
            var faces = body is null ? [] : SegmentFaces(named, correspondence);
            if (faces.Length == 0) return No($"{named} names no segment of a Profile this part is made from.");
            var walls = faces.Select(id => body!.GetFaceSurface(new FaceId(id)).Cylinder).ToArray();
            if (walls.Any(w => w is null)) return No($"{named[..^".Radius".Length]} is not a round segment.");
            if (Axis(body!, faces) is null) return No($"{named[..^".Radius".Length]} makes more than one round face.");
            var value = Math.Round(walls[0]!.Value.Radius, 9);
            if (radius is { } other && other != value) return No($"the segments differ: {other.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)} mm and {value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)} mm.");
            radius = value; all.AddRange(faces);
        }
        return new(target, record.Name, "radius", radius!.Value, record.DimensionTolerance?.Plus, record.DimensionTolerance?.Minus, record.Targets.Count > 1 ? record.Targets.Count : null)
            { StandardKind = "radius", GeometricFaceIds = [.. all.Distinct().Order()], External = Outside(body!, all) };
    }

    /// <summary>Whether the material lies inside these round faces: a corner of the part, and not of an opening in it.</summary>
    private static bool Outside(BrepBody body, IEnumerable<int> faces) => faces.All(id => body.GetFaceSurface(new FaceId(id)).Cylinder is null
        || body.Bindings.TryGetFaceBinding(new FaceId(id), out var bound) && bound.Orientation.IsAlignedWithSurface);

    internal static int[] SegmentFaces(string named, SemanticTopologyCorrespondence? correspondence)
    {
        var match = FirmamentV2Parser.SegmentRadiusRegex.Match(named);
        // Segment names are unique in a Profile, so the loop need not be named.
        var (head, tail) = ("profile:" + match.Groups["profile"].Value + ".", "." + match.Groups["segment"].Value);
        return (correspondence?.Descendants ?? []).Where(d => d.Face.HasValue && !d.IsTopologyAlias && d.Role is SemanticTopologyRole.ExtrusionSideFace or SemanticTopologyRole.HoleWallFace
                && d.SourceStableId.StartsWith(head, StringComparison.Ordinal) && d.SourceStableId.EndsWith(tail, StringComparison.Ordinal))
            .Select(d => d.Face!.Value.Value).Distinct().Order().ToArray();
    }
}
