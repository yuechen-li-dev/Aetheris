using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// The holes in the faces of a finished body, taken together. Each is cut by the planner for holes between flat faces where that
/// admits it. The others, which open into another hole, through a round side or a sloped end, are cut by <see cref="BrepBoreCut"/>.
/// </summary>
internal static class BoredFaceHoles
{
    internal static PrismaticSectionStackEmissionResult ApplyAll(PrismaticSectionStackEmissionResult host, IReadOnlyList<PrismaticFaceHoleFeature> holes, bool allowConvexRoundedCorner = false)
    {
        var emitted = host;
        foreach (var hole in holes) { emitted = PlanarFaceThroughHole.Apply(emitted, hole, allowConvexRoundedCorner); if (emitted.Body is null) break; }
        if (emitted.Body is not null || holes.Count == 0) return emitted;

        // Where each starts is read off the uncut body, so that no order is needed there. The wider of two crossing holes is cut
        // first, and one that ends in the next opening after all that it may end in.
        var tools = new List<(PrismaticFaceHoleFeature Hole, BoreTool Tool)>();
        foreach (var hole in holes) { if (Tool(host, hole) is not { } tool) return emitted; tools.Add((hole, tool)); }
        var cut = host; var owners = new Dictionary<FaceId, string>();
        foreach (var (hole, tool) in tools.OrderBy(t => t.Tool.End == BoreEnd.ThroughNext).ThenByDescending(t => t.Tool.Radius))
        {
            var plain = PlanarFaceThroughHole.Apply(cut, hole, allowConvexRoundedCorner);
            if (plain.Body is not null) { foreach (var face in plain.Plan!.TopologyPlan!.FaceMappings.Where(m => m.SourceStableId == hole.StableId)) owners.TryAdd(face.FaceId, hole.Name); cut = plain; continue; }
            var bored = BrepBoreCut.Cut(cut.Body!, tool, out var obstacle);
            if (!bored.IsSuccess)
                return new(null, cut.Plan, [string.Join("; ", plain.Diagnostics).TrimEnd('.') + ". " + string.Join(" ", bored.Diagnostics.Select(d => d.Message)) + (obstacle is { } at ? Named(cut, at, owners) : "")]);
            cut = Emission(cut, hole, tool, bored.Value); foreach (var face in bored.Value.Walls) owners[face] = hole.Name;
        }
        return cut;
    }

    private static string Named(PrismaticSectionStackEmissionResult host, FaceId face, IReadOnlyDictionary<FaceId, string> owners) =>
        owners.TryGetValue(face, out var hole) ? $" It meets the hole {hole}."
        : host.Plan?.TopologyPlan?.FaceMappings.FirstOrDefault(m => m.FaceId == face) is { } mapping ? $" It meets {mapping.SourceStableId}." : "";

    private static BoreTool? Tool(PrismaticSectionStackEmissionResult host, PrismaticFaceHoleFeature hole)
    {
        Point3D mouth; Vector3D axis, side;
        if (hole.WorldMouth is { } point && hole.WorldAxis is { } way)
        {
            (mouth, axis) = (point, way); side = hole.FromPlane?.AxisX.ToVector() ?? (double.Abs(way.X) < 0.9 ? new Vector3D(1, 0, 0) : new(0, 1, 0));
        }
        else
        {
            var source = host.Plan?.TopologyPlan; if (source is null || host.Body is null) return null;
            if (source.FaceMappings.Where(m => PlanarFaceThroughHole.Authored(m.SourceStableId) == hole.SupportSource && m.Kind is "PrismaticSide" or "HostFaceReplacement").ToArray() is not [var on]) return null;
            var anchor = source.Correspondence.Descendants.FirstOrDefault(d => d.Face == on.FaceId && d.SupportOrigin is not null)?.SupportOrigin;
            if (PlanarFaceThroughHole.Support(host.Body, on.FaceId, anchor) is not { } frame) return null;
            static Vector3D V(double[] v) => new(v[0], v[1], v[2]);
            mouth = Point3D.Origin + V(frame.Origin) + V(frame.X) * hole.X + V(frame.Y) * hole.Y; axis = -V(frame.Normal); side = V(frame.X);
        }
        var recess = hole.Variant == "Shaft" ? null : new BoreRecess((hole.RecessDiameter ?? double.NaN) / 2, hole.RecessDepth ?? 0, hole.Variant == "Countersink" ? (hole.AngleDegrees ?? double.NaN) * double.Pi / 180 : null);
        return new(mouth, Direction3D.Create(axis), Direction3D.Create(side), hole.Diameter / 2, hole.BlindShaftDepth is null ? hole.StopsAtFirstWall ? BoreEnd.ThroughNext : BoreEnd.ThroughAll : BoreEnd.Blind,
            hole.BlindShaftDepth ?? 0, hole.BlindShaftDepth is null ? null : hole.PointAngleDegrees * double.Pi / 180) { Recess = recess };
    }

    /// <summary>The names of what a bore leaves, as every other hole has them.</summary>
    internal static IReadOnlyList<SemanticTopologyDescendant> Descendants(string hole, BoreCut cut)
    {
        SemanticTopologyDescendant Of(FaceId face, SemanticTopologyRole role, string name) => new($"{hole}:{name}", "Face", role, hole, Face: face, ParentStableId: hole, Addressability: SemanticTopologyAddressability.DerivedStable);
        return [.. cut.Walls.Select((f, i) => Of(f, SemanticTopologyRole.HoleWallFace, $"wall:{SemanticTopologyRole.HoleWallFace}{(i == 0 ? "" : $":{i + 1}")}")),
            .. cut.RecessWall is { } wall ? [cut.Shoulder is null ? Of(wall, SemanticTopologyRole.HoleCountersinkWallFace, "wall:HoleCountersinkWallFace") : Of(wall, SemanticTopologyRole.HoleCounterboreWallFace, "wall:HoleCounterboreWallFace")] : Array.Empty<SemanticTopologyDescendant>(),
            .. cut.Shoulder is { } shoulder ? [Of(shoulder, SemanticTopologyRole.HoleCounterboreShoulderFace, "shoulder")] : Array.Empty<SemanticTopologyDescendant>()];
    }

    private static PrismaticSectionStackEmissionResult Emission(PrismaticSectionStackEmissionResult host, PrismaticFaceHoleFeature hole, BoreTool tool, BoreCut cut)
    {
        var source = host.Plan!.TopologyPlan!; var body = cut.Body;
        var made = cut.Walls.Concat(new[] { cut.RecessWall, cut.Shoulder }.OfType<FaceId>()).Concat(cut.Floor).ToArray();
        // A face that has other loops than before was opened by this hole.
        var trimmed = body.Topology.Faces.Where(f => source.Topology.TryGetFace(f.Id, out var before) && !before!.LoopIds.SequenceEqual(f.LoopIds)).Select(f => f.Id).ToHashSet();
        var mappings = source.FaceMappings.Select(m => !trimmed.Contains(m.FaceId) ? m : m with
        {
            Kind = m.Kind == "PrismaticSide" ? "HostFaceReplacement" : m.Kind,
            ComposeOrigin = m.ComposeOrigin is { } origin ? origin with { TrimmedBy = (origin.TrimmedBy ?? []).Append(hole.Name).Distinct(StringComparer.Ordinal).ToArray() } : null,
        }).ToArray();
        var correspondence = source.Correspondence with { Descendants = [.. source.Correspondence.Descendants, .. Descendants(hole.StableId, cut)], ProvenanceChain = [.. source.Provenance, "BrepBoreCut"] };
        mappings = [.. mappings, .. made.Select(face => new PrismaticSectionStackFacePlanMapping(face, "FaceHoleWall", hole.StableId, hole.StableId, null, null, correspondence.ProvenanceChain) { ComposeOrigin = new(hole.Name, ComposeFaceRole.HoleWall) })];
        var points = body.Topology.Vertices.ToDictionary(v => v.Id, v => body.TryGetVertexPoint(v.Id, out var p) ? p : throw new InvalidOperationException("A vertex of the bored body has no place."));
        var deep = tool.End == BoreEnd.Blind ? tool.Depth + tool.Radius / double.Tan(tool.PointAngle!.Value / 2)
            : body.Topology.GetFace(cut.Walls[^1]).LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).Select(c => body.Topology.GetEdge(body.Topology.GetCoedge(c).EdgeId)).Max(e => (points[e.StartVertexId] - tool.Mouth).Dot(tool.Axis.ToVector())) + tool.Radius;
        var plan = new PrismaticSectionStackTopologyPlan(source.StableId, body.Topology, body.Geometry, body.Bindings, points, mappings, correspondence, correspondence.ProvenanceChain)
        { FaceHoleCavities = [.. source.FaceHoleCavities, new(hole.StableId, tool.Mouth, tool.Axis.ToVector(), deep, tool.Recess?.Radius ?? tool.Radius, made)] };
        return new(body, host.Plan! with { TopologyPlan = plan, Correspondence = correspondence, Vertices = points.Count, Edges = body.Topology.Edges.Count(), Faces = body.Topology.Faces.Count() }, host.Diagnostics, correspondence);
    }
}
