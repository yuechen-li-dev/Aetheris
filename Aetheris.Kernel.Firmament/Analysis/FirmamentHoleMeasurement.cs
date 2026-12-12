using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Materializer;
using static Aetheris.Kernel.Firmament.Materializer.SemanticTopologyRole;

namespace Aetheris.Kernel.Firmament.Analysis;

/// <summary>The local centre belongs to the evaluated support frame. World stations and
/// diameters come from the circular trims of the named feature on the final B-rep.</summary>
public sealed record FirmamentHoleMeasurement(string FeatureId, string Name, string Kind, string Support,
    double[] CenterMm, double[] EntryMm, double[] ExitMm, double[] Axis, double DiameterMm, double DepthMm,
    double? CounterboreDiameterMm, double? CounterboreDepthMm, double? CountersinkDiameterMm, double? CountersinkDepthMm)
{
    public string Method => "SemanticPlacementAndBrepRims";

    public static IReadOnlyList<FirmamentHoleMeasurement> MeasureAll(FirmamentStepExportResult product)
    {
        if (product.RuntimeBody is not { } body || product.RuntimeCorrespondence is not { } map
            || product.Features is not { Count: > 0 } holes) return [];
        var byOwner = map.Descendants.ToLookup(d => d.SourceStableId, StringComparer.Ordinal);
        var result = new List<FirmamentHoleMeasurement>();
        foreach (var hole in holes)
        {
            var owner = byOwner.Contains(hole.FeatureId) ? hole.FeatureId : "hole:" + hole.FeatureId;
            if (Measure(body, hole, byOwner[owner].ToArray()) is { } measurement) result.Add(measurement);
        }
        return result;
    }

    private static FirmamentHoleMeasurement? Measure(BrepBody body, FirmamentHoleFeatureReport hole,
        SemanticTopologyDescendant[] descendants)
    {
        const double eps = 1e-7;
        Circle3Curve? Rim(params SemanticTopologyRole[] roles)
        {
            var loops = descendants.Where(d => roles.Contains(d.Role) && d.Loop.HasValue)
                .Select(d => d.Loop!.Value).Distinct().ToArray();
            if (loops.Length != 1 || !body.TryGetCoedgeIds(loops[0], out var edges) || edges is null) return null;
            Circle3Curve? first = null;
            foreach (var coedge in edges)
            {
                if (!body.TryGetCoedgeEdgeId(coedge, out var edge) || !body.TryGetEdgeCurve(edge, out var curve)
                    || curve?.Circle3 is not { } circle) return null;
                first ??= circle;
                if (!double.IsFinite(circle.Radius) || circle.Radius <= 0 || (first.Value.Center - circle.Center).Length > eps || Math.Abs(first.Value.Radius - circle.Radius) > eps) return null;
            }
            return first;
        }

        if (Rim(HoleEntryLoop, HoleCounterboreMouthLoop) is not { } entry || Rim(HoleExitLoop) is not { } exit) return null;
        var travel = exit.Center - entry.Center;
        var depth = travel.Length;
        if (!double.IsFinite(depth) || depth <= eps || Math.Abs(2 * exit.Radius - hole.Diameter) > eps) return null;
        var axis = travel * (1 / depth);
        if (Math.Abs(axis.Dot(entry.Normal.ToVector())) < 1 - eps || Math.Abs(axis.Dot(exit.Normal.ToVector())) < 1 - eps) return null;

        var bore = descendants.Any(d => d.Role == HoleCounterboreWallFace);
        var sink = descendants.Any(d => d.Role == HoleCountersinkWallFace);
        double? recess = null;
        if (bore || sink)
        {
            if (bore && sink || entry.Radius <= exit.Radius) return null;
            // The second circular trim on the named recess wall is the shoulder
            // (or the cone/shaft junction). A split or ambiguous stack is not guessed.
            var walls = descendants.Where(d => (d.Role is HoleCounterboreWallFace or HoleCountersinkWallFace) && d.Face.HasValue);
            foreach (var wall in walls)
            {
                foreach (var edge in body.GetEdges(wall.Face!.Value))
                {
                    if (body.GetEdgeCurve(edge).Circle3 is not { } rim) continue;
                    var delta = rim.Center - entry.Center;
                    if (delta.Length <= eps) continue;
                    var distance = delta.Dot(axis);
                    if (distance <= eps || distance >= depth || (delta - axis * distance).Length > eps
                        || Math.Abs(rim.Radius - (bore ? entry.Radius : exit.Radius)) > eps
                        || recess is double prior && Math.Abs(prior - distance) > eps) return null;
                    recess = distance;
                }
            }
            if (!recess.HasValue) return null;
        }
        else if (Math.Abs(entry.Radius - exit.Radius) > eps) return null;
        static double[] Point(Point3D p) => [p.X, p.Y, p.Z];
        return new(hole.FeatureId, hole.Name, hole.Kind, hole.PlacementFace,
            [hole.LocalU, hole.LocalV], Point(entry.Center), Point(exit.Center), [axis.X, axis.Y, axis.Z],
            2 * exit.Radius, depth, bore ? 2 * entry.Radius : null, bore ? recess : null,
            sink ? 2 * entry.Radius : null, sink ? recess : null);
    }
}
