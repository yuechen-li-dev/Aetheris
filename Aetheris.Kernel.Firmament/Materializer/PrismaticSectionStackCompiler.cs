using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>Construction-owned face identity used by feature planners; never recovered from final geometry.</summary>
public sealed record PrismaticSectionStackFacePlanMapping(
    FaceId FaceId, string Kind, string SourceStableId, string ConstructionStableId,
    double? SlabFrom, double? SlabTo, IReadOnlyList<string> Provenance)
{
    public ComposeFaceOrigin? ComposeOrigin { get; init; }
    internal PrismaticSectionRegion? UpwardRegion { get; init; }
}

public enum ComposeFaceRole { Side, Bore, Tip, Floor, Ceiling, Cap, HoleWall }

// Owner and role identify a face group across edits. Face IDs identify its pieces in this materialization.
public sealed record ComposeFaceOrigin(string Operation, ComposeFaceRole Role, IReadOnlyList<string>? TrimmedBy = null);

/// <summary>
/// Immutable-by-convention entity plan for a normalized section stack.  The
/// materializer may instantiate this topology but must not decide its faces,
/// senses, bindings, or provenance.
/// </summary>
public sealed record PrismaticSectionStackTopologyPlan(
    string StableId, TopologyModel Topology, BrepGeometryStore Geometry, BrepBindingModel Bindings,
    IReadOnlyDictionary<VertexId, Point3D> VertexPoints, IReadOnlyList<PrismaticSectionStackFacePlanMapping> FaceMappings,
    SemanticTopologyCorrespondence Correspondence, IReadOnlyList<string> Provenance)
{
    public IReadOnlyList<PlanarHoleCavity> FaceHoleCavities { get; init; } = [];
}

public sealed record PrismaticSectionStackBrepPlan(string Signature, int Vertices, int Edges, int Faces, string Policy, bool Authoritative,
    SemanticTopologyCorrespondence? Correspondence = null, PrismaticSectionStackTopologyPlan? TopologyPlan = null);
public sealed record PrismaticSectionStackEmissionResult(BrepBody? Body, PrismaticSectionStackBrepPlan? Plan, IReadOnlyList<string> Diagnostics, SemanticTopologyCorrespondence? Correspondence = null);
public sealed record PrismaticSectionStackPlanResult(PrismaticSectionStackBrepPlan? Plan, IReadOnlyList<string> Diagnostics, SemanticTopologyCorrespondence? Correspondence = null);

/// <summary>Instantiates a section-stack body from a fully-decided plan.</summary>
public static class PrismaticSectionStackBrepMaterializer
{
    public static (BrepBody? Body, IReadOnlyList<string> Diagnostics) TryMaterialize(PrismaticSectionStackTopologyPlan plan)
    {
        var diagnostics = new List<string>();
        if (plan.Topology.Bodies.Count() != 1 || plan.Topology.Shells.Count() != 1)
            diagnostics.Add("SectionStackPlanInvalidShellCardinality");
        foreach (var face in plan.Topology.Faces)
            if (!plan.Bindings.TryGetFaceBinding(face.Id, out _)) diagnostics.Add($"SectionStackPlanMissingFaceBinding:face={face.Id.Value}");
        foreach (var edge in plan.Topology.Edges)
            if (!plan.Bindings.TryGetEdgeBinding(edge.Id, out _)) diagnostics.Add($"SectionStackPlanMissingEdgeBinding:edge={edge.Id.Value}");
        if (diagnostics.Count != 0) return (null, diagnostics);
        // A body must not share the plan's mutable backing stores.  Feature
        // planners can retain the immutable plan as the authority while the
        // materialized body remains an independently instantiable snapshot.
        return (new BrepBody(CloneTopology(plan.Topology), CloneGeometry(plan.Geometry), CloneBindings(plan.Bindings),
            plan.VertexPoints.ToDictionary(x => x.Key, x => x.Value)), diagnostics);
    }

    private static TopologyModel CloneTopology(TopologyModel source)
    {
        var clone = new TopologyModel();
        foreach (var vertex in source.Vertices.OrderBy(x => x.Id.Value)) clone.AddVertex(vertex);
        foreach (var edge in source.Edges.OrderBy(x => x.Id.Value)) clone.AddEdge(edge);
        foreach (var coedge in source.Coedges.OrderBy(x => x.Id.Value)) clone.AddCoedge(coedge);
        foreach (var loop in source.Loops.OrderBy(x => x.Id.Value)) clone.AddLoop(new Loop(loop.Id, loop.CoedgeIds.ToArray()));
        foreach (var face in source.Faces.OrderBy(x => x.Id.Value)) clone.AddFace(new Face(face.Id, face.LoopIds.ToArray()));
        foreach (var shell in source.Shells.OrderBy(x => x.Id.Value)) clone.AddShell(new Shell(shell.Id, shell.FaceIds.ToArray()));
        foreach (var body in source.Bodies.OrderBy(x => x.Id.Value)) clone.AddBody(new Body(body.Id, body.ShellIds.ToArray()));
        return clone;
    }

    private static BrepGeometryStore CloneGeometry(BrepGeometryStore source)
    {
        var clone = new BrepGeometryStore();
        foreach (var curve in source.Curves.OrderBy(x => x.Key.Value)) clone.AddCurve(curve.Key, curve.Value);
        foreach (var surface in source.Surfaces.OrderBy(x => x.Key.Value)) clone.AddSurface(surface.Key, surface.Value);
        return clone;
    }

    private static BrepBindingModel CloneBindings(BrepBindingModel source)
    {
        var clone = new BrepBindingModel();
        foreach (var binding in source.EdgeBindings.OrderBy(x => x.EdgeId.Value)) clone.AddEdgeBinding(binding);
        foreach (var binding in source.FaceBindings.OrderBy(x => x.FaceId.Value)) clone.AddFaceBinding(binding);
        foreach (var binding in source.PcurveBindings.OrderBy(x => x.CoedgeId.Value)) clone.AddPcurveBinding(binding);
        foreach (var binding in source.FaceBoundaryRoleBindings.OrderBy(x => x.LoopId.Value)) clone.AddFaceBoundaryRoleBinding(binding);
        return clone;
    }
}

/// <summary>Normalizes bounded line/arc Profiles through a planar material arrangement into slabs.</summary>
public static class PrismaticSectionStackCompiler
{
    private const double Tol = 1e-7;

    private sealed record Cavity(string StableId, string Name, double X, double Y, double From, double To, Func<double, double> RadiusAt, string Code);

    /// <summary>
    /// A variable cavity is legal only where its complete footprint lies in the material the other operations leave.
    /// Each level band's host is arranged once without any cavity, and a cavity whose disk lies inside it and clear of
    /// every other cavity there is admitted without an arrangement of its own: removing the other cavities' disks can
    /// only shrink that host. Only a cavity the shared host cannot admit is arranged on its own, as before.
    /// </summary>
    private static void CheckCavities(PrismaticProfileCompositionParseResult parsed, IReadOnlyList<Cavity> cavities, List<string> d)
    {
        if (cavities.Count == 0) return;
        var feature = parsed.Feature!;
        var cavityIds = cavities.Select(c => c.StableId).ToHashSet(StringComparer.Ordinal);
        // Every band a cavity crosses gets its shared host, arranged concurrently, before any cavity is checked.
        var bandsInUse = cavities.SelectMany(cavity => feature.CriticalLevels.Zip(feature.CriticalLevels.Skip(1))
            .Where(p => p.First >= cavity.From - Tol && p.Second <= cavity.To + Tol)).Distinct().ToArray();
        var built = KernelParallel.Map(bandsInUse, pair => ProfileArrangementBuilder.Compose(feature.Frame,
            feature.Operations.Where(o => o.From <= pair.First && pair.Second <= o.To && (o.SemanticFeatureId is null || !cavityIds.Contains(o.SemanticFeatureId))).ToArray(),
            parsed.Profiles, $"cavity-host:{pair.First:R}..{pair.Second:R}"));
        var hosts = new Dictionary<(double, double), ProfileArrangementResult>();
        for (var index = 0; index < bandsInUse.Length; index++) hosts[bandsInUse[index]] = built[index];
        foreach (var cavity in cavities)
            foreach (var pair in feature.CriticalLevels.Zip(feature.CriticalLevels.Skip(1)).Where(p => p.First >= cavity.From - Tol && p.Second <= cavity.To + Tol))
            {
                var radius = cavity.RadiusAt(pair.Second);
                if (!hosts.TryGetValue(pair, out var shared))
                {
                    var withoutCavities = feature.Operations
                        .Where(o => o.From <= pair.First && pair.Second <= o.To && (o.SemanticFeatureId is null || !cavityIds.Contains(o.SemanticFeatureId))).ToArray();
                    hosts[pair] = shared = ProfileArrangementBuilder.Compose(feature.Frame, withoutCavities, parsed.Profiles, $"cavity-host:{pair.First:R}..{pair.Second:R}");
                }
                if (shared.Arrangement.Diagnostics.Count == 0 && ClearOfOtherCavities(cavity, radius, pair, cavities)
                    && shared.MaterialRegions.Any(region => PrismaticSectionStackHoleTraversal.CheckDisk(region, (cavity.X, cavity.Y), radius, pair.First, pair.Second).Classification == SectionStackFootprintClassification.InsideMaterial))
                    continue;
                var active = feature.Operations
                    .Where(o => o.From <= pair.First && pair.Second <= o.To && o.SemanticFeatureId != cavity.StableId).ToArray();
                var host = ProfileArrangementBuilder.Compose(feature.Frame, active, parsed.Profiles, $"cavity-host:{cavity.StableId}:{pair.First:R}..{pair.Second:R}");
                d.AddRange(host.Arrangement.Diagnostics);
                if (!host.MaterialRegions.Any(region => PrismaticSectionStackHoleTraversal.CheckDisk(region, (cavity.X, cavity.Y), radius, pair.First, pair.Second).Classification == SectionStackFootprintClassification.InsideMaterial))
                    d.Add($"{cavity.Code}:{cavity.Name}:interval={pair.First:R}..{pair.Second:R}:radius={radius:R}:require=complete-contiguous-material");
            }
    }

    /// <summary>Whether a cavity's disk keeps strictly clear of every other cavity cut through the same band, each taken at
    /// its widest across the band.</summary>
    private static bool ClearOfOtherCavities(Cavity cavity, double radius, (double First, double Second) band, IReadOnlyList<Cavity> cavities)
    {
        foreach (var other in cavities)
        {
            if (ReferenceEquals(other, cavity) || other.To < band.First - Tol || other.From > band.Second + Tol) continue;
            var reach = Math.Max(Math.Max(other.RadiusAt(band.First), other.RadiusAt(band.Second)), other.RadiusAt((band.First + band.Second) / 2d));
            if (double.Hypot(other.X - cavity.X, other.Y - cavity.Y) <= radius + reach + 1e-6) return false;
        }
        return true;
    }

    public static PrismaticSectionStackConstruction? Normalize(PrismaticProfileCompositionParseResult parsed, out IReadOnlyList<string> diagnostics)
    {
        var d = parsed.Diagnostics.ToList();
        if (parsed.Feature is null) { diagnostics = d; return null; }
        // A slab has two level ends. Building one would drop the slope without a word.
        if (parsed.Feature.Ends is not null)
        { diagnostics = [.. d, $"profile-extrusion-end-unsupported:{parsed.Feature.Name}: this body ends on a sloped Plane and is not a stack of level sections."]; return null; }
        if (DraftedSectionStack.HasVaryingSections(parsed.Feature))
        {
            if (parsed.Feature.Hollow is not null)
            {
                var hollowed = DraftedSectionStack.DeriveHollow(parsed, d);
                if (hollowed is null) { diagnostics = d.Distinct().ToArray(); return null; }
                parsed = hollowed;
            }
            return DraftedSectionStack.Normalize(parsed, d, out diagnostics);
        }
        if (parsed.Feature.Hollow is not null)
        {
            var hollowed = PrismaticHollowCavity.Derive(parsed, out var hollowDiagnostics);
            if (hollowed is null) { diagnostics = d.Concat(hollowDiagnostics).Distinct().ToArray(); return null; }
            parsed = hollowed;
        }
        // A variable cavity is legal only where its complete footprint lies in
        // actual material. A Base-profile check alone misses pockets, slots,
        // local height changes and disconnected material spans.
        var cavities = new List<Cavity>();
        foreach (var hole in parsed.Feature.CountersinkHoles ?? [])
            cavities.Add(new(hole.StableId, hole.Name, hole.CenterX, hole.CenterY, hole.From, hole.To, hole.RadiusAt, "ComposeCountersinkFootprintLeavesProfileMaterial"));
        foreach (var hole in parsed.Feature.CounterboreHoles ?? [])
            cavities.Add(new(hole.StableId, hole.Name, hole.CenterX, hole.CenterY, hole.From, hole.To,
                z => z > hole.To - hole.CounterboreDepth + Tol ? hole.CounterboreDiameter / 2d : hole.Diameter / 2d,
                "ComposeCounterboreFootprintLeavesProfileMaterial"));
        CheckCavities(parsed, cavities, d);
        if (d.Count != 0) { diagnostics = d.Distinct().ToArray(); return null; }
        var profiles = parsed.Feature.Operations.Select(operation => operation.ProfileReference).Distinct()
            .ToDictionary(reference => reference, reference => parsed.Profiles[reference], StringComparer.Ordinal);
        var scale = SectionArrangementWorkspace.ChooseScale(profiles.Values);
        if (scale != 1d)
            profiles = profiles.ToDictionary(pair => pair.Key,
                pair => SectionArrangementWorkspace.Scale(pair.Value, scale), StringComparer.Ordinal);
        var slabs = new List<PrismaticSectionSlab>();
        // Each level band's section depends on that band's operations alone: the bands are arranged concurrently and
        // taken in order.
        var bands = parsed.Feature.CriticalLevels.Zip(parsed.Feature.CriticalLevels.Skip(1))
            .Select(pair => (Pair: pair, Active: parsed.Feature.Operations.Where(o => o.From <= pair.First && pair.Second <= o.To).ToArray()))
            .Where(band => band.Active.Length > 0).ToArray();
        var arranged = KernelParallel.Map(bands, band =>
            ProfileArrangementBuilder.Compose(parsed.Feature.Frame, band.Active, profiles, $"slab=({band.Pair.First:R},{band.Pair.Second:R})", scale));
        for (var index = 0; index < bands.Length; index++)
        {
            var (pair, active) = bands[index];
            var arrangement = arranged[index];
            d.AddRange(arrangement.Arrangement.Diagnostics);
            if (arrangement.MaterialRegions.Count > 0) slabs.Add(new(pair.First, pair.Second, arrangement.MaterialRegions[0], active.Select(x => x.Name).Order().ToArray(), arrangement.Arrangement, arrangement.MaterialRegions));
        }
        // An empty stack is usually the consequence of a rejected arrangement, which has already said why; reporting
        // the consequence as well used to make it the last and most visible line.
        if (slabs.Count == 0)
        {
            if (!d.Any(x => x.StartsWith("arrangement-rejected", StringComparison.Ordinal))) d.Add("compose-no-material-slabs");
            diagnostics = d.Distinct().ToArray();
            return null;
        }
        var transitions = new List<PrismaticSectionTransition>();
        // Slab endpoints are taken directly from CriticalLevels. Their identity
        // is exact even when the distance between two levels is sub-tolerance.
        var endingAt = slabs.ToDictionary(slab => slab.To);
        var startingAt = slabs.ToDictionary(slab => slab.From);
        var levels = parsed.Feature.CriticalLevels.ToArray();
        var differences = KernelParallel.Map(levels, level =>
        {
            var below = endingAt.GetValueOrDefault(level)?.MaterialRegions ?? [];
            var above = startingAt.GetValueOrDefault(level)?.MaterialRegions ?? [];
            return (Up: ProfileArrangementBuilder.Difference(parsed.Feature.Frame, below, above, $"transition={level:R}:below-minus-above", scale),
                Down: ProfileArrangementBuilder.Difference(parsed.Feature.Frame, above, below, $"transition={level:R}:above-minus-below", scale));
        });
        for (var index = 0; index < levels.Length; index++)
        {
            var level = levels[index];
            var (upwardResult, downwardResult) = differences[index];
            d.AddRange(upwardResult.Arrangement.Diagnostics);
            d.AddRange(downwardResult.Arrangement.Diagnostics);
            var upward = upwardResult.MaterialRegions;
            var downward = downwardResult.MaterialRegions;
            if (upward.Count > 0 || downward.Count > 0) transitions.Add(new(level, upward, downward));
        }
        diagnostics = d.Distinct().ToArray();
        if (d.Any(x => x.Contains("rejected", StringComparison.Ordinal))) return null;
        if (scale != 1d)
        {
            var factor = 1d / scale;
            for (var i = 0; i < slabs.Count; i++)
            {
                var slab = slabs[i];
                var regions = Unscale(slab.MaterialRegions);
                slabs[i] = slab with
                {
                    Region = regions[0], RegionSet = regions,
                    Arrangement = SectionArrangementWorkspace.Scale(slab.Arrangement!, factor)
                };
            }
            for (var i = 0; i < transitions.Count; i++)
            {
                var cap = transitions[i];
                transitions[i] = cap with { UpwardRegions = Unscale(cap.UpwardRegions), DownwardRegions = Unscale(cap.DownwardRegions) };
            }
            PrismaticSectionRegion[] Unscale(IReadOnlyList<PrismaticSectionRegion> regions) =>
                regions.Select(region => SectionArrangementWorkspace.Scale(region, factor)).ToArray();
        }
        var volume = slabs.Sum(s => s.MaterialRegions.Sum(Area) * (s.To - s.From))
            - (parsed.Feature.CountersinkHoles ?? []).Sum(h => h.AdditionalVoidVolume);
        return new(parsed.Feature, slabs, transitions, volume, diagnostics) { PlanarWorkspaceScale = scale };
    }

    public static double Area(PrismaticSectionRegion region) => Math.Abs(ProfileArea(region.Outer)) - region.Holes.Sum(x => Math.Abs(ProfileArea(x)));
    /// <summary>Signed source-loop area in the owning profile frame, retained for inspection evidence.</summary>
    public static double ProfileArea(ResolvedProfile2D profile) =>
        ResolvedProfile2DValidator.LoopArea(profile.Loops[0].Segments.Select(segment => segment.Geometry)).Area;
}

/// <summary>One topology plan and one body for the normalized stack.  Slab partitions are preserved for stable semantic selection.</summary>
public static class PrismaticSectionStackEmitter
{
    private const double Tol = 1e-6;
    public static PrismaticSectionStackEmissionResult Emit(PrismaticSectionStackConstruction stack)
    {
        var planned = TryPlan(stack);
        if (planned.Plan?.TopologyPlan is null) return new(null, planned.Plan, planned.Diagnostics, planned.Correspondence);
        var materialized = PrismaticSectionStackBrepMaterializer.TryMaterialize(planned.Plan.TopologyPlan);
        return new(materialized.Body, planned.Plan, planned.Diagnostics.Concat(materialized.Diagnostics).Distinct().ToArray(), planned.Correspondence);
    }

    /// <summary>
    /// The authoritative construction phase.  It makes every topology and
    /// provenance decision before the materializer is permitted to create a
    /// <see cref="BrepBody"/>.
    /// </summary>
    public static PrismaticSectionStackPlanResult TryPlan(PrismaticSectionStackConstruction stack)
    {
        var d = stack.Diagnostics.ToList();
        if (!stack.Feature.Placement.TryResolveConstructionPlane(out var resolvedFrame, out var frameDiagnostic))
            return new(null, d.Append(frameDiagnostic!).Distinct().ToArray());
        var frame = resolvedFrame!;
        var roof = stack.Feature.Roof;
        var roofPatches = roof?.Partition(stack, d);
        if (roof is not null && roofPatches is null) return new(null, d.Distinct().ToArray());
        bool OnRoof((double X, double Y) point, double station) => roofPatches is not null && roof!.AffectsStation(station)
            && (roof.BandBase.HasValue || roofPatches.Any(patch => ProfileArrangementBuilder.PointInProfile(patch.Region.Outer, point) != ArrangementPointLocation.Outside
                && patch.Region.Holes.All(hole => ProfileArrangementBuilder.PointInProfile(hole, point) != ArrangementPointLocation.Inside)));
        var builder = new TopologyBuilder(); var points = new Dictionary<VertexId, Point3D>(); var curves = new Dictionary<EdgeId, CurveGeometry>(); var profileCurves = new Dictionary<EdgeId, LineArcProfileCurve2D>();
        var liftedTrims = new Dictionary<EdgeId, (ParameterInterval Trim, bool Sense)>();
        var vertices = new Dictionary<((long X, long Y) Planar, double Station), VertexId>(); var edges = new Dictionary<string, EdgeId>();
        var sideFaces = new List<(LoopId Loop, SurfaceGeometry Surface, bool SameSense, string Source, string Construction, double From, double To, ComposeBoundaryOrigin? Origin)>();
        var capFaces = new List<(FaceId Face, double Z, bool Up, PrismaticSectionRegion Region)>();
        var roofSurfaces = new Dictionary<FaceId, SurfaceGeometry>();
        var capLoopRoles = new List<FaceBoundaryRoleBinding>();
        var countersinks = stack.Feature.CountersinkHoles ?? [];
        var countersinkPrefixes = countersinks.Select(h => (Hole: h, Prefix: $"profile:{h.ShaftProfileReference}.Outer.")).ToArray();
        var countersinkBySource = new Dictionary<string, PrismaticCountersinkHoleFeature?>(StringComparer.Ordinal);
        PrismaticCountersinkHoleFeature? CountersinkFor(string source)
        {
            if (countersinkPrefixes.Length == 0) return null;
            if (countersinkBySource.TryGetValue(source, out var known)) return known;
            var id = SourceId(source);
            return countersinkBySource[source] = countersinkPrefixes.Where(h => id.StartsWith(h.Prefix, StringComparison.Ordinal)).Select(h => h.Hole).SingleOrDefault();
        }
        LineArcProfileCurve2D AtStation(LineArcProfileCurve2D curve, double z, string source) =>
            curve is LineArcCircularArc2D arc && CountersinkFor(source) is { } hole ? arc with { Radius = hole.RadiusAt(z) } : curve;
        SurfaceGeometry WallSurface(LineArcProfileCurve2D curve, double from, double to, bool isHole, string source) =>
            CountersinkFor(source) is { } hole && to > hole.ConeFrom + Tol
                ? SurfaceGeometry.FromCone(new ConeSurface(new Point3D(hole.CenterX, hole.CenterY, hole.ConeFrom),
                    Direction3D.Create(new Vector3D(0, 0, 1)), hole.Diameter / 2d, hole.SemiAngle, Direction3D.Create(new Vector3D(1, 0, 0))))
                : SideSurface(curve, from, isHole);
        var variableIntervals = stack.VariableOuterIntervals ?? [];
        foreach (var interval in variableIntervals)
            d.AddRange(VariableOuterSectionIntervalValidator.Validate(interval).Diagnostics);
        if (d.Any(x => x.StartsWith("VariableOuterSectionInterval", StringComparison.Ordinal)))
            return new(null, d.Distinct().ToArray());
        var drafted = stack.Slabs.Any(s => s.UpperRegionSet is not null);
        var planarTolerance = Tol / stack.PlanarWorkspaceScale;
        (long X, long Y) PlanarKey((double X, double Y) point) =>
            (Quantize(point.X, planarTolerance), Quantize(point.Y, planarTolerance));
        var splitPoints = stack.Slabs.SelectMany(s => s.MaterialRegions.SelectMany(Loops)).Concat(stack.Transitions.SelectMany(t =>
                t.UpwardRegions.Concat(t.DownwardRegions).SelectMany(Loops)))
            .Concat((roofPatches ?? []).SelectMany(patch => Loops(patch.Region)))
            .SelectMany(x => x.Profile.Loops[0].Segments).Concat(variableIntervals.SelectMany(v => v.LowerOuter.Loops.Concat(v.UpperOuter.Loops).Concat(v.InnerLoops.SelectMany(i => i.LowerLoop.Loops))).SelectMany(x => x.Segments))
            .SelectMany(x => Ends(x.Geometry)).DistinctBy(PlanarKey).ToArray();
        ((long X, long Y) Planar, double Station) Key((double X, double Y) p, double z) => (PlanarKey(p), z == 0d ? 0d : z);
        VertexId Vertex((double X, double Y) p, double z) { var key = Key(p, z); if (vertices.TryGetValue(key, out var id)) return id; id = builder.AddVertex(); vertices[key] = id; points[id] = new(p.X, p.Y, OnRoof(p, z) ? roof!.Height(p.Y, z) : z); return id; }
        (EdgeId Edge, bool Reverse) Edge(LineArcProfileCurve2D curve, double z)
        {
            var endpoints = Ends(curve); var a = endpoints[0]; var b = endpoints[1]; var station = z == 0d ? 0d : z;
            var forward = CurveKey(curve, station, a, b, planarTolerance);
            var reverse = CurveKey(curve, station, b, a, planarTolerance);
            if (edges.TryGetValue(forward, out var existing)) return (existing, false);
            if (edges.TryGetValue(reverse, out existing)) return (existing, true);
            var start = Vertex(a, z); var end = Vertex(b, z);
            var created = builder.AddEdge(start, end);
            edges[forward] = created;
            curves[created] = Curve(curve, z);
            profileCurves[created] = curve;
            if (roof is not null && roof.AffectsStation(z))
            {
                var mid = ((a.X + b.X) / 2d, (a.Y + b.Y) / 2d);
                if (curve is LineArcCircularArc2D arc)
                {
                    var sample = PrismaticCylindricalRoof.OnArc(arc, 0.5d);
                    mid = (sample.X, sample.Y);
                }
                if (OnRoof(mid, z))
                {
                    if (roof.Lift(curve, mid, points[start], points[end], z) is { } lifted)
                    {
                        curves[created] = lifted.Curve;
                        liftedTrims.Add(created, (lifted.Trim, lifted.Sense));
                    }
                    else d.Add($"compose-roof-trim-unsupported:{roof.Owner}: A lifted boundary exceeds the supported trim complexity.");
                }
            }
            return (created, false);
        }
        (EdgeId Edge, bool Reverse) Vertical((double X, double Y) p, double from, double to)
        {
            var key = $"V:{Key(p, from)}:{Key(p, to)}"; var reverse = $"V:{Key(p, to)}:{Key(p, from)}";
            if (edges.TryGetValue(key, out var e)) return (e, false); if (edges.TryGetValue(reverse, out e)) return (e, true);
            var created = builder.AddEdge(Vertex(p, from), Vertex(p, to)); edges[key] = created; curves[created] = CurveGeometry.FromLine(new Line3Curve(points[Vertex(p, from)], Direction3D.FromNonzeroDisplacement(points[Vertex(p, to)] - points[Vertex(p, from)]))); return (created, false);
        }
        (EdgeId Edge, bool Reverse) Transition((double X, double Y) from, (double X, double Y) to, double lower, double upper)
        {
            var key = $"T:{Key(from, lower)}:{Key(to, upper)}"; var reverse = $"T:{Key(to, upper)}:{Key(from, lower)}";
            if (edges.TryGetValue(key, out var e)) return (e, false); if (edges.TryGetValue(reverse, out e)) return (e, true);
            var created = builder.AddEdge(Vertex(from, lower), Vertex(to, upper)); edges[key] = created;
            curves[created] = CurveGeometry.FromLine(new Line3Curve(points[Vertex(from, lower)], Direction3D.Create(points[Vertex(to, upper)] - points[Vertex(from, lower)]))); return (created, false);
        }
        // A drafted stack's sections differ at every level, so a point splits curves only at its own level.
        IReadOnlyList<(double X, double Y)> LevelPoints(double z)
        {
            if (!drafted) return splitPoints;
            var segments = stack.Slabs.Where(s => s.From == z).SelectMany(s => s.MaterialRegions.SelectMany(Loops))
                .Concat(stack.Slabs.Where(s => s.To == z).SelectMany(s => s.UpperRegions.SelectMany(Loops)))
                .Concat(stack.Transitions.Where(t => t.Level == z).SelectMany(t => t.UpwardRegions.Concat(t.DownwardRegions).SelectMany(Loops)))
                .Concat(roof is not null && roof.AffectsStation(z) ? roofPatches!.SelectMany(patch => Loops(patch.Region)) : [])
                .SelectMany(x => x.Profile.Loops[0].Segments).Select(x => x.Geometry).ToArray();
            var pointsAtLevel = segments.SelectMany(Ends);
            if (roof?.BandBase is not null && roof.AffectsStation(z))
                pointsAtLevel = pointsAtLevel.Concat(segments.SelectMany(roof.SeamPoints));
            return pointsAtLevel.DistinctBy(PlanarKey).ToArray();
        }
        foreach (var slab in stack.Slabs.Where(s => s.UpperRegionSet is not null))
        {
            var lowerLoops = slab.MaterialRegions.SelectMany(Loops).ToArray(); var upperLoops = slab.UpperRegions.SelectMany(Loops).ToArray();
            for (var li = 0; li < lowerLoops.Length; li++)
            {
                var lowerSegments = lowerLoops[li].Profile.Loops[0].Segments; var upperSegments = upperLoops[li].Profile.Loops[0].Segments;
                var (signedArea, _) = ResolvedProfile2DValidator.LoopArea(lowerSegments.Select(segment => segment.Geometry));
                var materialOnLeft = (signedArea > 0d) != lowerLoops[li].IsHole;
                for (var si = 0; si < lowerSegments.Count; si++)
                {
                    var lower = lowerSegments[si].Geometry; var upper = upperSegments[si].Geometry;
                    var source = SourceId(lowerSegments[si].Provenance.StableId);
                    var a = Ends(lower); var b = Ends(upper);
                    // Another region meeting this wall at either level (a rib running into it) splits the wall's edge
                    // there, so the faces either side of the level share the same pieces.
                    var bottom = Split(lower, LevelPoints(slab.From), planarTolerance).Select(c => Edge(c, slab.From)).Select(e => new Use(e.Edge, e.Reverse));
                    var top = Split(upper, LevelPoints(slab.To), planarTolerance).Select(c => Edge(c, slab.To)).Reverse().Select(e => new Use(e.Edge, !e.Reverse));
                    var v0 = Transition(a[0], b[0], slab.From, slab.To); var v1 = Transition(a[1], b[1], slab.From, slab.To);
                    var loop = AddLoop(builder, [.. bottom, new(v1.Edge, v1.Reverse), .. top, new(v0.Edge, !v0.Reverse)]);
                    var sameSense = lower is not LineArcCircularArc2D arc || (arc.SweepAngleRadians > 0d) == materialOnLeft;
                    sideFaces.Add((loop, DraftedWall(lower, upper, slab.From, slab.To, lowerLoops[li].IsHole), sameSense, source,
                        $"slab:{slab.From:R}..{slab.To:R}:{lowerSegments[si].Provenance.Derivation}", slab.From, slab.To, lowerSegments[si].Provenance.ComposeOrigin));
                }
            }
        }
        // Straight walls. A wall whose curve continues unchanged through the next slab, with no cap using its edge at
        // the level between, is one face over both: a box side does not split where a counterbore floor sits, nor a
        // hole's wall where it passes a level.
        var walls = new List<(LineArcProfileCurve2D Curve, double From, double To, bool IsHole, string Source, ResolvedProfileSegment2D Segment, bool MaterialOnLeft)>();
        foreach (var slab in stack.Slabs.Where(s => s.UpperRegionSet is null))
            foreach (var item in slab.MaterialRegions.SelectMany(Loops))
            {
                var segments = item.Profile.Loops[0].Segments;
                var (signedArea, _) = ResolvedProfile2DValidator.LoopArea(segments.Select(segment => segment.Geometry));
                var materialOnLeft = (signedArea > 0d) != item.IsHole;
                foreach (var segment in segments)
                foreach (var curve in Split(segment.Geometry, splitPoints, planarTolerance))
                    walls.Add((curve, slab.From, slab.To, item.IsHole, SourceId(segment.Provenance.StableId), segment, materialOnLeft));
            }
        var mergeWalls = !drafted && roof is null;
        var capKeys = new HashSet<string>(StringComparer.Ordinal);
        if (mergeWalls)
            foreach (var transition in stack.Transitions)
                foreach (var item in transition.UpwardRegions.Concat(transition.DownwardRegions).SelectMany(Loops))
                    foreach (var segment in item.Profile.Loops[0].Segments)
                        foreach (var curve in Split(segment.Geometry, splitPoints, planarTolerance))
                        {
                            var ends = Ends(curve);
                            capKeys.Add(CurveKey(curve, transition.Level, ends[0], ends[1], planarTolerance));
                            capKeys.Add(CurveKey(curve, transition.Level, ends[1], ends[0], planarTolerance));
                        }
        // A countersink's shaft is an ordinary wall below its cone.
        bool Cylindrical(string source, double to) => CountersinkFor(source) is not { } sink || to <= sink.ConeFrom + Tol;
        var wallGroups = new List<List<int>>();
        var open = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < walls.Count; i++)
        {
            var wall = walls[i]; var ends = Ends(wall.Curve);
            var identity = $"{wall.Source}|{wall.IsHole}|{wall.MaterialOnLeft}|{CurveKey(wall.Curve, 0d, ends[0], ends[1], planarTolerance)}";
            // A countersink's cone is one face across levels too, but never joins its shaft.
            if (mergeWalls && open.TryGetValue(identity, out var group) && walls[group[^1]].To == wall.From
                && Cylindrical(wall.Source, wall.To) == Cylindrical(wall.Source, walls[group[^1]].To)
                && !capKeys.Contains(CurveKey(wall.Curve, wall.From, ends[0], ends[1], planarTolerance)))
            { group.Add(i); continue; }
            var created = new List<int> { i }; wallGroups.Add(created); open[identity] = created;
        }
        // A hole passing unchanged through a variable interval (a chamfered or drafted rim above it) continues the
        // wall below: the interval's inner wall joins that face rather than splitting it at the interval's floor.
        var continuedInner = new HashSet<(VariableOuterSectionInterval Interval, string Key)>();
        if (mergeWalls)
            foreach (var interval in variableIntervals)
                foreach (var inner in interval.InnerLoops)
                {
                    var innerSegments = inner.LowerLoop.Loops[0].Segments;
                    var (innerArea, _) = ResolvedProfile2DValidator.LoopArea(innerSegments.Select(s => s.Geometry));
                    var innerMaterialOnLeft = !(innerArea > 0d);
                    foreach (var segment in innerSegments)
                    foreach (var curve in Split(segment.Geometry, splitPoints, planarTolerance))
                    {
                        var source = SourceId(segment.Provenance.StableId);
                        foreach (var (candidate, materialOnLeft) in new[] { (curve, innerMaterialOnLeft), (Reverse(curve), !innerMaterialOnLeft) })
                        {
                            var ends = Ends(candidate);
                            var identity = $"{source}|True|{materialOnLeft}|{CurveKey(candidate, 0d, ends[0], ends[1], planarTolerance)}";
                            // A countersink's cone continues its cone; its cylindrical shaft does not become one.
                            if (!open.TryGetValue(identity, out var group) || walls[group[^1]].To != interval.LowerStation
                                || Cylindrical(source, walls[group[^1]].To) != Cylindrical(source, interval.UpperStation)
                                || capKeys.Contains(CurveKey(candidate, interval.LowerStation, ends[0], ends[1], planarTolerance))) continue;
                            walls.Add((candidate, interval.LowerStation, interval.UpperStation, true, source, segment, materialOnLeft));
                            group.Add(walls.Count - 1);
                            var own = Ends(curve);
                            continuedInner.Add((interval, CurveKey(curve, 0d, own[0], own[1], planarTolerance)));
                            break;
                        }
                    }
                }
        // A vertical line is cut at every level where a wall ending on it starts or stops, so walls either side share pieces.
        var verticalLevels = new Dictionary<(long X, long Y), SortedSet<double>>();
        void Level((double X, double Y) point, double from, double to)
        {
            if (!verticalLevels.TryGetValue(PlanarKey(point), out var levels)) verticalLevels[PlanarKey(point)] = levels = [];
            levels.Add(from); levels.Add(to);
        }
        foreach (var interval in variableIntervals)
            foreach (var inner in interval.InnerLoops)
                foreach (var segment in inner.LowerLoop.Loops[0].Segments)
                    foreach (var curve in Split(segment.Geometry, splitPoints, planarTolerance))
                    {
                        var ends = Ends(curve);
                        if (continuedInner.Contains((interval, CurveKey(curve, 0d, ends[0], ends[1], planarTolerance)))) continue;
                        foreach (var end in ends) Level(end, interval.LowerStation, interval.UpperStation);
                    }
        foreach (var group in wallGroups)
        {
            var ends = Ends(walls[group[0]].Curve);
            foreach (var end in ends) Level(end, walls[group[0]].From, walls[group[^1]].To);
        }
        IEnumerable<Use> Up((double X, double Y) p, double from, double to)
        {
            var levels = verticalLevels[PlanarKey(p)].GetViewBetween(from, to).ToArray();
            for (var i = 0; i < levels.Length - 1; i++) { var e = Vertical(p, levels[i], levels[i + 1]); yield return new(e.Edge, e.Reverse); }
        }
        foreach (var group in wallGroups)
        {
            var first = walls[group[0]]; var from = first.From; var to = walls[group[^1]].To;
            var curve = first.Curve; var source = first.Source; var segment = first.Segment;
            var lower = AtStation(curve, from, source); var upper = AtStation(curve, to, source);
            var a = Ends(lower); var b = Ends(upper); var bottom = Edge(lower, from); var top = Edge(upper, to);
            Use[] right, left;
            if (Cylindrical(source, to)) { right = Up(a[1], from, to).ToArray(); left = Up(a[0], from, to).Reverse().Select(u => new Use(u.Edge, !u.Reverse)).ToArray(); }
            else { var v0 = Transition(a[0], b[0], from, to); var v1 = Transition(a[1], b[1], from, to); right = [new(v1.Edge, v1.Reverse)]; left = [new(v0.Edge, !v0.Reverse)]; }
            var loop = AddLoop(builder, [new(bottom.Edge, bottom.Reverse), .. right, new(top.Edge, !top.Reverse), .. left]);
            // The wall faces away from the material, whichever way the loop runs (font outlines run clockwise): a plane
            // is built facing that way; an extrusion faces right of its curve and a cylinder outward from its axis, so
            // their sense says whether that is away. A trimmed arc on the outer contour can still be the wall of a cut.
            var sameSense = curve switch
            {
                LineArcCircularArc2D arc => (arc.SweepAngleRadians > 0d) == first.MaterialOnLeft,
                LineArcCubicBezier2D => first.MaterialOnLeft,
                _ => true,
            };
            sideFaces.Add((loop, WallSurface(curve, from, to, !first.MaterialOnLeft, source), sameSense, source, $"slab:{from:R}..{to:R}:{segment.Provenance.Derivation}", from, to, segment.Provenance.ComposeOrigin));
        }
        foreach (var interval in variableIntervals)
        {
            var lower = interval.LowerOuter.Loops.Single(x => x.IsOuter); var upper = interval.UpperOuter.Loops.Single(x => x.IsOuter);
            for (var i = 0; i < lower.Segments.Count; i++)
            {
                var l = (LineArcLineSegment2D)lower.Segments[i].Geometry; var u = (LineArcLineSegment2D)upper.Segments[i].Geometry;
                var bottom = Edge(l, interval.LowerStation); var top = Edge(u, interval.UpperStation); var end = Transition(l.End, u.End, interval.LowerStation, interval.UpperStation); var start = Transition(l.Start, u.Start, interval.LowerStation, interval.UpperStation);
                var loop = AddLoop(builder, [new(bottom.Edge, bottom.Reverse), new(end.Edge, end.Reverse), new(top.Edge, !top.Reverse), new(start.Edge, !start.Reverse)]);
                var origin = points[Vertex(l.Start, interval.LowerStation)]; var normal = (points[Vertex(l.End, interval.LowerStation)] - origin).Cross(points[Vertex(u.Start, interval.UpperStation)] - origin);
                sideFaces.Add((loop, SurfaceGeometry.FromPlane(new PlaneSurface(origin, Direction3D.Create(normal), Direction3D.Create(points[Vertex(l.End, interval.LowerStation)] - origin))), true, SourceId(lower.Segments[i].Provenance.StableId), $"variable:{interval.StableId}:{i}", interval.LowerStation, interval.UpperStation, lower.Segments[i].Provenance.ComposeOrigin));
            }
            foreach (var inner in interval.InnerLoops)
                foreach (var segment in inner.LowerLoop.Loops[0].Segments)
                foreach (var curve in Split(segment.Geometry, splitPoints, planarTolerance))
                {
                    var source = SourceId(segment.Provenance.StableId);
                    var curveEnds = Ends(curve);
                    if (continuedInner.Contains((interval, CurveKey(curve, 0d, curveEnds[0], curveEnds[1], planarTolerance)))) continue;
                    var lowerCurve = AtStation(curve, interval.LowerStation, source); var upperCurve = AtStation(curve, interval.UpperStation, source);
                    var lowerEnds = Ends(lowerCurve); var upperEnds = Ends(upperCurve);
                    var bottom = Edge(lowerCurve, interval.LowerStation); var top = Edge(upperCurve, interval.UpperStation);
                    Use[] up0, down1;
                    if (CountersinkFor(source) is null)
                    {
                        up0 = Up(lowerEnds[0], interval.LowerStation, interval.UpperStation).ToArray();
                        down1 = Up(lowerEnds[1], interval.LowerStation, interval.UpperStation).Reverse().Select(u => new Use(u.Edge, !u.Reverse)).ToArray();
                    }
                    else
                    {
                        var v0 = Transition(lowerEnds[0], upperEnds[0], interval.LowerStation, interval.UpperStation);
                        var v1 = Transition(lowerEnds[1], upperEnds[1], interval.LowerStation, interval.UpperStation);
                        up0 = [new(v0.Edge, v0.Reverse)]; down1 = [new(v1.Edge, !v1.Reverse)];
                    }
                    var loop = AddLoop(builder, [new(bottom.Edge, !bottom.Reverse), .. up0, new(top.Edge, top.Reverse), .. down1]);
                    sideFaces.Add((loop, WallSurface(curve, interval.LowerStation, interval.UpperStation, true, source), false, source, $"variable:{interval.StableId}:inner:{inner.FeatureId}", interval.LowerStation, interval.UpperStation, segment.Provenance.ComposeOrigin));
                }
        }
        foreach (var transition in stack.Transitions)
        {
            var levelPoints = LevelPoints(transition.Level);
            if (roof is not null && transition.Level == roof.CapStation)
            {
                foreach (var patch in roofPatches!)
                {
                    var face = AddCap(builder, patch.Region, transition.Level, Edge, levelPoints, AtStation, capLoopRoles, planarTolerance);
                    capFaces.Add((face, transition.Level, true, patch.Region));
                    roofSurfaces.Add(face, patch.Surface);
                }
                continue;
            }
            foreach (var region in transition.UpwardRegions) capFaces.Add((AddCap(builder, region, transition.Level, Edge, levelPoints, AtStation, capLoopRoles, planarTolerance), transition.Level, true, region));
            foreach (var region in transition.DownwardRegions) capFaces.Add((AddCap(builder, region, transition.Level, Edge, levelPoints, AtStation, capLoopRoles, planarTolerance), transition.Level, false, region));
        }
        if (d.Any(item => item.StartsWith("compose-roof-trim-unsupported", StringComparison.Ordinal))) return new(null, d.Distinct().ToArray());
        var faces = new List<FaceId>();
        foreach (var cap in capFaces) faces.Add(cap.Face);
        foreach (var side in sideFaces) faces.Add(builder.AddFace([side.Loop]));
        var shell = builder.AddShell(faces); builder.AddBody([shell]);
        var geometry = new BrepGeometryStore(); var bindings = new BrepBindingModel(); var curveId = 1;
        foreach (var edge in builder.Model.Edges.OrderBy(e => e.Id.Value))
        {
            var curve = curves[edge.Id];
            geometry.AddCurve(new CurveGeometryId(curveId), Transform(curve, frame));
            var (trim, oriented) = liftedTrims.TryGetValue(edge.Id, out var liftedTrim) ? liftedTrim
                : profileCurves.TryGetValue(edge.Id, out var sourceCurve) ? CurveTrim(sourceCurve) : (new ParameterInterval(0d, (points[edge.EndVertexId] - points[edge.StartVertexId]).Length), true);
            bindings.AddEdgeBinding(new EdgeGeometryBinding(edge.Id, new CurveGeometryId(curveId), trim, OrientedEdgeSense: oriented));
            curveId++;
        }
        var surfaceId = 1;
        foreach (var role in capLoopRoles) bindings.AddFaceBoundaryRoleBinding(role);
        foreach (var cap in capFaces)
        {
            var normal = cap.Up ? frame.AxisZ : Direction3D.Create(-frame.AxisZ.ToVector());
            var surface = roofSurfaces.TryGetValue(cap.Face, out var roofSurface) ? roofSurface
                : SurfaceGeometry.FromPlane(new PlaneSurface(frame.ToWorld((0d, 0d), cap.Z), normal, frame.AxisX));
            var id = new SurfaceGeometryId(surfaceId++);
            geometry.AddSurface(id, surface);
            bindings.AddFaceBinding(new FaceGeometryBinding(cap.Face, id));
        }
        for (var i = 0; i < sideFaces.Count; i++)
        {
            var side = sideFaces[i];
            var id = new SurfaceGeometryId(surfaceId++);
            geometry.AddSurface(id, Transform(side.Surface, frame));
            bindings.AddFaceBinding(new FaceGeometryBinding(faces[capFaces.Count + i], id, side.SameSense));
        }
        if (roof is not null && !BindRoofTrims(builder.Model, geometry, bindings, liftedTrims.Keys, d))
            return new(null, d.Distinct().ToArray());
        foreach (var incidence in builder.Model.Coedges.GroupBy(x => x.EdgeId).Where(x => x.Count() != 2))
        {
            var edge = builder.Model.GetEdge(incidence.Key);
            var a = points[edge.StartVertexId]; var b = points[edge.EndVertexId];
            if (drafted) d.Add("compose-draft-coincident-walls: a drafted wall's edge is not shared by exactly two faces; two operations' walls or a feature and a cap coincide where they do not at their other end. Move the features apart.");
            d.Add($"compose-rejected:non-manifold-edge-use:edge={incidence.Key.Value}:uses={incidence.Count()}:curve={curves[incidence.Key].Kind}:from=({a.X:R},{a.Y:R},{a.Z:R}):to=({b.X:R},{b.Y:R},{b.Z:R})");
        }
        // Sections may have many material islands; only the completed shell must
        // be connected. Shared topological edges link faces through slab floors.
        var edgeFaces = builder.Model.Faces.SelectMany(face => face.LoopIds.SelectMany(loopId =>
            builder.Model.GetLoop(loopId).CoedgeIds.Select(coedgeId =>
                (Edge: builder.Model.GetCoedge(coedgeId).EdgeId, Face: face.Id))))
            .GroupBy(x => x.Edge).ToDictionary(x => x.Key, x => x.Select(y => y.Face).Distinct().ToArray());
        var neighbours = faces.ToDictionary(face => face, _ => new HashSet<FaceId>());
        foreach (var incident in edgeFaces.Values)
            foreach (var first in incident)
                foreach (var second in incident)
                    if (first != second) neighbours[first].Add(second);
        var unseen = faces.ToHashSet();
        var components = 0;
        while (unseen.Count > 0)
        {
            components++;
            var queue = new Queue<FaceId>(); var seed = unseen.First(); unseen.Remove(seed); queue.Enqueue(seed);
            while (queue.TryDequeue(out var face))
                foreach (var next in neighbours[face])
                    if (unseen.Remove(next)) queue.Enqueue(next);
        }
        if (components != 1)
        {
            d.Add($"compose-rejected:disconnected-3d-solid:components={components}");
            return new(null, d.Distinct().ToArray());
        }
        // A matching loop must use the boundary's first edge. Index incidences once, preserving
        // exact set matching and the ambiguity check for loops with the same boundary.
        ILookup<EdgeId, (LoopId Loop, HashSet<EdgeId> Edges)>? loopsByEdge = null;
        LoopId? LoopFor(IReadOnlyList<EdgeId> boundary)
        {
            loopsByEdge ??= builder.Model.Loops
                .Select(loop => (Loop: loop.Id, Edges: loop.CoedgeIds.Select(id => builder.Model.GetCoedge(id).EdgeId).ToHashSet()))
                .SelectMany(loop => loop.Edges.Select(edge => (Edge: edge, Loop: loop)))
                .ToLookup(item => item.Edge, item => item.Loop);
            return loopsByEdge[boundary[0]].Where(loop => loop.Edges.SetEquals(boundary))
                .Select(loop => (LoopId?)loop.Loop).SingleOrDefault();
        }
        var descendants = new List<SemanticTopologyDescendant>();
        // The plan's own descendants by face and by edge, indexed as they are added.
        var planPrefix = $"plan:{stack.Feature.Name}:";
        var planByFace = new Dictionary<FaceId, List<int>>();
        var planByEdge = new Dictionary<EdgeId, List<int>>();
        var indexed = 0;
        void AddFeatureDescendant(SemanticTopologyDescendant descendant)
        {
            // Keep the exact profile/construction evidence as an alias. A pocket,
            // hole or slot is the primary authored owner of its materialized wall.
            // Distinct feature owners still conflict; never choose one by list order.
            for (; indexed < descendants.Count; indexed++)
            {
                var origin = descendants[indexed];
                if (!origin.StableId.StartsWith(planPrefix, StringComparison.Ordinal)) continue;
                if (origin.Face is { } originFace) { if (!planByFace.TryGetValue(originFace, out var list)) planByFace[originFace] = list = []; list.Add(indexed); }
                if (origin.Edge is { } originEdge) { if (!planByEdge.TryGetValue(originEdge, out var list)) planByEdge[originEdge] = list = []; list.Add(indexed); }
            }
            if (descendant.Face is { } face && planByFace.TryGetValue(face, out var byFace))
                foreach (var index in byFace) descendants[index] = descendants[index] with { IsTopologyAlias = true };
            if (descendant.Edge is { } edge && planByEdge.TryGetValue(edge, out var byEdge))
                foreach (var index in byEdge) descendants[index] = descendants[index] with { IsTopologyAlias = true };
            descendants.Add(descendant);
        }
        // Where a boss follows the edge of the section below it, one edge is the top of one and the bottom of the other.
        var ownedEdges = new HashSet<EdgeId>();
        var sidesBySource = sideFaces.ToLookup(side => side.Source, StringComparer.Ordinal);
        var topLevels = stack.Feature.Operations.GroupBy(x => x.ProfileReference, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Max(y => y.To), StringComparer.Ordinal);
        var bottomLevels = stack.Feature.Operations.GroupBy(x => x.ProfileReference, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Min(y => y.From), StringComparer.Ordinal);
        for (var i = 0; i < sideFaces.Count; i++)
        {
            var side = sideFaces[i]; var face = faces[capFaces.Count + i]; var loop = builder.Model.GetLoop(side.Loop);
            foreach (var coedgeId in loop.CoedgeIds)
            {
                var coedge = builder.Model.GetCoedge(coedgeId);
                var edge = builder.Model.GetEdge(coedge.EdgeId);
                // Horizontal uses are cap/boundary descendants; vertical uses are side descendants.
                var horizontal = points[edge.StartVertexId].Z == points[edge.EndVertexId].Z;
                if (!horizontal) continue;
                var z = points[edge.StartVertexId].Z;
                var profile = side.Source.StartsWith("profile:", StringComparison.Ordinal) ? side.Source["profile:".Length..].Split('.')[0] : string.Empty;
                if (Math.Abs(z - side.To) <= Tol && topLevels.TryGetValue(profile, out var topLevel) && Math.Abs(z - topLevel) <= Tol) descendants.Add(new($"plan:{stack.Feature.Name}:{side.Construction}:edge:{edge.Id.Value}:top", "Edge", SemanticTopologyRole.TopBoundary, side.Source, Edge: edge.Id, ParentStableId: side.Construction, IsTopologyAlias: !ownedEdges.Add(edge.Id)));
                if (Math.Abs(z - side.From) <= Tol && bottomLevels.TryGetValue(profile, out var bottomLevel) && Math.Abs(z - bottomLevel) <= Tol) descendants.Add(new($"plan:{stack.Feature.Name}:{side.Construction}:edge:{edge.Id.Value}:bottom", "Edge", SemanticTopologyRole.BottomBoundary, side.Source, Edge: edge.Id, ParentStableId: side.Construction, IsTopologyAlias: !ownedEdges.Add(edge.Id)));
            }
            var selector = sidesBySource[side.Source].Count() == 1 && geometry.GetSurface(bindings.GetFaceBinding(face).SurfaceGeometryId).Plane is not null
                ? $"face({stack.Feature.Name}.Side({System.Text.Json.JsonSerializer.Serialize(side.Source, FirmamentJsonContext.Default.String)}))" : null;
            descendants.Add(new($"plan:{stack.Feature.Name}:{side.Construction}:face:{face.Value}", "Face", SemanticTopologyRole.ExtrusionSideFace, side.Source, Face: face, ParentStableId: side.Construction,
                FirmamentSelector: selector, Addressability: selector is null ? SemanticTopologyAddressability.RuntimeOnly : SemanticTopologyAddressability.DerivedStable));
        }
        foreach (var fragment in stack.Slabs.Where(s => s.Arrangement is not null).SelectMany(s => s.Arrangement!.AtomicFragments))
        {
            var source = fragment.Source.Provenance.StableId;
            descendants.Add(new($"construction:{stack.Feature.Name}:{fragment.StableId}", "ArrangementFragment", SemanticTopologyRole.Unknown, source, ParentStableId: fragment.Source.StableId));
        }
        foreach (var feature in (stack.Feature.Bosses ?? []).Select(item => (item.StableId, item.ProfileReference, Kind: "Boss"))
                     .Concat((stack.Feature.Pockets ?? []).Select(item => (item.StableId, item.ProfileReference, Kind: "Pocket")))
                     .Concat((stack.Feature.MaterialOffsets ?? []).Select(item => (item.StableId, item.ProfileReference, Kind: $"{item.OperationKind}Offset<{item.ToolFamily}>"))))
        {
            var prefix = $"profile:{feature.ProfileReference}.Outer.";
            foreach (var item in sideFaces.Select((side, index) => (Side: side, Face: faces[capFaces.Count + index]))
                         .Where(item => item.Side.Source.StartsWith(prefix, StringComparison.Ordinal)))
                AddFeatureDescendant(new($"material:{feature.StableId}:wall:{item.Face.Value}", "Face", SemanticTopologyRole.ExtrusionSideFace, feature.StableId, Face: item.Face, ParentStableId: feature.StableId, GeometryPreview: feature.Kind));
        }
        var countersinkIds = countersinks.Select(h => h.StableId).ToHashSet(StringComparer.Ordinal);
        foreach (var hole in (stack.Feature.ShaftHoles ?? []).Concat(countersinks.Select(h => new PrismaticShaftHoleFeature(
            h.Name, h.StableId, h.ShaftProfileReference, h.CenterX, h.CenterY, h.Diameter, h.From, h.To, h.SemanticRole, h.SourceSpan))))
        {
            var profilePrefix = $"profile:{hole.ProfileReference}.Outer.";
            // ThroughAll is declared over the composition interval, but a removal can only exist where
            // its host has material.  Derive entry and exit from the retained wall boundary rather than
            // from the declaration's nominal levels (for CTC-01 the host stops at Z=0 although the
            // composition continues to Z=50 elsewhere).
            var holeSides = sideFaces.Select((side, index) => (Side: side, Face: faces[capFaces.Count + index]))
                .Where(x => x.Side.Source.StartsWith(profilePrefix, StringComparison.Ordinal)).ToArray();
            if (holeSides.Length == 0) return new(null, d.Append($"ComposeHoleSemanticSourceMissing:{hole.Name}:requested-shaft-has-no-materialized-wall: "
                + $"the shaft at [{hole.CenterX:R}, {hole.CenterY:R}] mm in the profile's plane crosses no material. A +Z hole runs along the extrusion's own direction; "
                + "to drill through a face of the part, put the hole On one of its Side faces.").ToArray());
            var horizontalEdges = holeSides.SelectMany(x => builder.Model.GetLoop(x.Side.Loop).CoedgeIds)
                .Select(id => builder.Model.GetCoedge(id).EdgeId).Distinct()
                .Select(id => (Edge: id, Topology: builder.Model.GetEdge(id)))
                .Where(x => Math.Abs(points[x.Topology.StartVertexId].Z - points[x.Topology.EndVertexId].Z) <= Tol)
                .Select(x => (x.Edge, Z: points[x.Topology.StartVertexId].Z)).ToArray();
            var entryZ = hole.BottomFlatBlind ? horizontalEdges.Min(x => x.Z) : horizontalEdges.Max(x => x.Z);
            var exitZ = horizontalEdges.Min(x => x.Z);
            var entryEdges = horizontalEdges.Where(x => Math.Abs(x.Z - entryZ) <= Tol).Select(x => x.Edge).Distinct().OrderBy(x => x.Value).ToArray();
            var exitEdges = hole.BottomFlatBlind ? [] : horizontalEdges.Where(x => Math.Abs(x.Z - exitZ) <= Tol).Select(x => x.Edge).Distinct().OrderBy(x => x.Value).ToArray();
            foreach (var edge in entryEdges) AddFeatureDescendant(new($"material:{hole.StableId}:entry-edge:{edge.Value}", "Edge", hole.BottomFlatBlind ? SemanticTopologyRole.BottomBoundary : SemanticTopologyRole.TopBoundary, hole.StableId, Edge: edge, ParentStableId: hole.StableId, GeometryPreview: $"diameter={hole.Diameter:R}"));
            foreach (var edge in exitEdges) AddFeatureDescendant(new($"material:{hole.StableId}:exit-edge:{edge.Value}", "Edge", SemanticTopologyRole.BottomBoundary, hole.StableId, Edge: edge, ParentStableId: hole.StableId, GeometryPreview: $"diameter={hole.Diameter:R}"));
            foreach (var side in holeSides)
            {
                // A countersink's entry is a cone; a drafted shaft's whole wall is one, and is still its wall.
                var cone = side.Side.Surface.Kind == SurfaceGeometryKind.Cone && countersinkIds.Contains(hole.StableId);
                AddFeatureDescendant(new($"material:{hole.StableId}:wall:{side.Face.Value}", "Face", cone ? SemanticTopologyRole.HoleCountersinkWallFace : SemanticTopologyRole.HoleWallFace,
                    hole.StableId, Face: side.Face, ParentStableId: hole.StableId, GeometryPreview: cone ? "conical-entry" : $"diameter={hole.Diameter:R}"));
            }
            if (entryEdges.Length > 0 && LoopFor(entryEdges) is { } entryLoop) AddFeatureDescendant(new($"material:{hole.StableId}:entry-loop", "Loop", SemanticTopologyRole.HoleEntryLoop, hole.StableId, Loop: entryLoop, ParentStableId: hole.StableId, GeometryPreview: $"diameter={hole.Diameter:R}"));
            if (exitEdges.Length > 0 && LoopFor(exitEdges) is { } exitLoop) AddFeatureDescendant(new($"material:{hole.StableId}:exit-loop", "Loop", SemanticTopologyRole.HoleExitLoop, hole.StableId, Loop: exitLoop, ParentStableId: hole.StableId, GeometryPreview: $"diameter={hole.Diameter:R}"));
        }
        foreach (var hole in stack.Feature.CounterboreHoles ?? [])
        {
            var borePrefix = $"profile:{hole.CounterboreProfileReference}.Outer.";
            var shaftPrefix = $"profile:{hole.ShaftProfileReference}.Outer.";
            var boreSides = sideFaces.Select((side, index) => (Side: side, Face: faces[capFaces.Count + index]))
                .Where(item => item.Side.Source.StartsWith(borePrefix, StringComparison.Ordinal)).ToArray();
            var shaftSides = sideFaces.Select((side, index) => (Side: side, Face: faces[capFaces.Count + index]))
                .Where(item => item.Side.Source.StartsWith(shaftPrefix, StringComparison.Ordinal)).ToArray();
            if (boreSides.Length == 0 || shaftSides.Length == 0)
                return new(null, d.Append($"ComposeCounterboreSemanticSourceMissing:{hole.Name}:both-recess-and-shaft-walls-are-required").ToArray());
            var boreEdges = boreSides.SelectMany(item => builder.Model.GetLoop(item.Side.Loop).CoedgeIds)
                .Select(id => builder.Model.GetCoedge(id).EdgeId).Distinct()
                .Select(id => (Edge: id, Topology: builder.Model.GetEdge(id)))
                .Where(item => Math.Abs(points[item.Topology.StartVertexId].Z - points[item.Topology.EndVertexId].Z) <= Tol)
                .Select(item => (item.Edge, points[item.Topology.StartVertexId].Z)).ToArray();
            var shaftEdges = shaftSides.SelectMany(item => builder.Model.GetLoop(item.Side.Loop).CoedgeIds)
                .Select(id => builder.Model.GetCoedge(id).EdgeId).Distinct()
                .Select(id => (Edge: id, Topology: builder.Model.GetEdge(id)))
                .Where(item => Math.Abs(points[item.Topology.StartVertexId].Z - points[item.Topology.EndVertexId].Z) <= Tol)
                .Select(item => (item.Edge, points[item.Topology.StartVertexId].Z)).ToArray();
            var mouthZ = boreEdges.Max(item => item.Z); var shoulderZ = boreEdges.Min(item => item.Z); var exitZ = shaftEdges.Min(item => item.Z);
            var mouthEdges = boreEdges.Where(item => Math.Abs(item.Z - mouthZ) <= Tol).Select(item => item.Edge).Distinct().OrderBy(id => id.Value).ToArray();
            var shoulderEdges = boreEdges.Where(item => Math.Abs(item.Z - shoulderZ) <= Tol).Select(item => item.Edge).Distinct().OrderBy(id => id.Value).ToArray();
            var exitEdges = shaftEdges.Where(item => Math.Abs(item.Z - exitZ) <= Tol).Select(item => item.Edge).Distinct().OrderBy(id => id.Value).ToArray();
            foreach (var face in boreSides.Select(item => item.Face).Distinct().OrderBy(id => id.Value)) AddFeatureDescendant(new($"material:{hole.StableId}:counterbore-wall:{face.Value}", "Face", SemanticTopologyRole.HoleCounterboreWallFace, hole.StableId, Face: face, ParentStableId: hole.StableId, GeometryPreview: $"diameter={hole.CounterboreDiameter:R}"));
            foreach (var face in shaftSides.Select(item => item.Face).Distinct().OrderBy(id => id.Value)) AddFeatureDescendant(new($"material:{hole.StableId}:shaft-wall:{face.Value}", "Face", SemanticTopologyRole.HoleCounterboreShaftWallFace, hole.StableId, Face: face, ParentStableId: hole.StableId, GeometryPreview: $"diameter={hole.Diameter:R}"));
            if (mouthEdges.Length > 0 && LoopFor(mouthEdges) is { } mouthLoop) AddFeatureDescendant(new($"material:{hole.StableId}:mouth", "Loop", SemanticTopologyRole.HoleCounterboreMouthLoop, hole.StableId, Loop: mouthLoop, ParentStableId: hole.StableId));
            if (shoulderEdges.Length > 0 && LoopFor(shoulderEdges) is { } shoulderLoop) AddFeatureDescendant(new($"material:{hole.StableId}:shoulder", "Loop", SemanticTopologyRole.HoleCounterboreShoulderLoop, hole.StableId, Loop: shoulderLoop, ParentStableId: hole.StableId));
            if (exitEdges.Length > 0 && LoopFor(exitEdges) is { } exitLoop) AddFeatureDescendant(new($"material:{hole.StableId}:exit", "Loop", SemanticTopologyRole.HoleExitLoop, hole.StableId, Loop: exitLoop, ParentStableId: hole.StableId));
        }
        foreach (var slot in stack.Feature.AllSlotProfiles)
        {
            var prefix = $"profile:{slot.ProfileReference}.Outer.";
            var slotSides = sideFaces.Select((side, index) => (Side: side, Face: faces[capFaces.Count + index]))
                .Where(x => x.Side.Source.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            if (slotSides.Length == 0) return new(null, d.Append($"SlotCorrespondenceMissing:{slot.Name}:requested-slot-has-no-materialized-wall").ToArray());
            var horizontalEdges = slotSides.SelectMany(x => builder.Model.GetLoop(x.Side.Loop).CoedgeIds)
                .Select(id => builder.Model.GetCoedge(id).EdgeId).Distinct()
                .Select(id => (Edge: id, Topology: builder.Model.GetEdge(id)))
                .Where(x => Math.Abs(points[x.Topology.StartVertexId].Z - points[x.Topology.EndVertexId].Z) <= Tol)
                .Select(x => (x.Edge, Z: points[x.Topology.StartVertexId].Z)).ToArray();
            var entryZ=horizontalEdges.Max(x=>x.Z); var exitZ=horizontalEdges.Min(x=>x.Z);
            var entryEdges=horizontalEdges.Where(x=>Math.Abs(x.Z-entryZ)<=Tol).Select(x=>x.Edge).Distinct().OrderBy(x=>x.Value).ToArray();
            var exitEdges=horizontalEdges.Where(x=>Math.Abs(x.Z-exitZ)<=Tol).Select(x=>x.Edge).Distinct().OrderBy(x=>x.Value).ToArray();
            foreach(var edge in entryEdges) AddFeatureDescendant(new($"material:{slot.StableId}:entry-edge:{edge.Value}","Edge",SemanticTopologyRole.TopBoundary,slot.StableId,Edge:edge,ParentStableId:slot.StableId,GeometryPreview:"capsule-entry"));
            foreach(var edge in exitEdges) AddFeatureDescendant(new($"material:{slot.StableId}:exit-edge:{edge.Value}","Edge",SemanticTopologyRole.BottomBoundary,slot.StableId,Edge:edge,ParentStableId:slot.StableId,GeometryPreview:"capsule-exit"));
            foreach(var side in slotSides)
            {
                var role = side.Side.Source.EndsWith(".PositiveSide",StringComparison.Ordinal) || side.Side.Source.EndsWith(".NegativeSide",StringComparison.Ordinal) || side.Side.Source.EndsWith(".StartSide",StringComparison.Ordinal) || side.Side.Source.EndsWith(".EndSide",StringComparison.Ordinal) ? SemanticTopologyRole.SlotStraightWallFace : SemanticTopologyRole.SlotEndWallFace;
                AddFeatureDescendant(new($"material:{slot.StableId}:wall:{side.Face.Value}","Face",SemanticTopologyRole.SlotWallFace,slot.StableId,Face:side.Face,ParentStableId:slot.StableId,IsTopologyAlias:true));
                AddFeatureDescendant(new($"material:{slot.StableId}:{role}:{side.Face.Value}","Face",role,slot.StableId,Face:side.Face,ParentStableId:slot.StableId));
            }
            if (entryEdges.Length > 0 && LoopFor(entryEdges) is { } entryLoop) AddFeatureDescendant(new($"material:{slot.StableId}:entry-loop","Loop",SemanticTopologyRole.SlotEntryLoop,slot.StableId,Loop:entryLoop,ParentStableId:slot.StableId));
            if (exitEdges.Length > 0 && LoopFor(exitEdges) is { } exitLoop) AddFeatureDescendant(new($"material:{slot.StableId}:exit-loop","Loop",SemanticTopologyRole.SlotExitLoop,slot.StableId,Loop:exitLoop,ParentStableId:slot.StableId));
        }
        var provenance = new List<string> { "ProfileArrangement2D", "PrismaticSectionStackConstruction", "PrismaticSectionStackBrepPlan", "AuthoritativeBRepPlan" };
        if ((stack.Feature.ShaftHoles?.Count ?? 0) > 0) provenance.Insert(0, "SemanticHoleComposeLowering");
        if ((stack.Feature.CounterboreHoles?.Count ?? 0) > 0) provenance.Insert(0, "SemanticCounterboreComposeLowering");
        if (countersinks.Count > 0) provenance.Insert(0, "SemanticCountersinkComposeLowering");
        if (stack.Feature.AllSlotProfiles.Any()) provenance.Insert(0, "SemanticSlotComposeLowering");
        var correspondence = new SemanticTopologyCorrespondence(stack.Feature.Name, descendants.DistinctBy(x => x.StableId).ToArray(), provenance);
        var faceMappings = new List<PrismaticSectionStackFacePlanMapping>();
        var operations = stack.Feature.Operations.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var baseOperations = operations.Values.Where(o => o.Intent == PrismaticProfileIntent.Base).ToArray();
        foreach (var cap in capFaces)
        {
            if (roofSurfaces.TryGetValue(cap.Face, out var roofSurface))
            {
                var planar = roofSurface.Plane is not null;
                faceMappings.Add(new(cap.Face, planar ? "TransitionCap" : "CylindricalRoof", roof!.Owner, $"roof:{roof.Owner}", null, null, ["PrismaticCylindricalRoof"])
                {
                    ComposeOrigin = new(roof.Owner, ComposeFaceRole.Cap),
                    UpwardRegion = planar ? cap.Region : null,
                });
            }
            else
            {
                faceMappings.Add(new(cap.Face, "TransitionCap", $"transition:{cap.Z:R}", $"transition:{cap.Z:R}", null, null,
                    ["PrismaticSectionTransition", cap.Up ? "UpwardRegion" : "DownwardRegion"])
                {
                    ComposeOrigin = ComposeCapOrigin(cap.Region, cap.Z, cap.Up, operations, baseOperations),
                    UpwardRegion = cap.Up ? cap.Region : null,
                });
            }
        }
        for (var i = 0; i < sideFaces.Count; i++)
        {
            var side = sideFaces[i]; var face = faces[capFaces.Count + i];
            faceMappings.Add(new(face, "PrismaticSide", side.Source, side.Construction, side.From, side.To,
                ["PrismaticSectionStackConstruction", "ProfileArrangement2D", side.Source, side.Construction])
            {
                ComposeOrigin = side.Origin is { } origin ? new(origin.Operation,
                    !origin.IsOuter && operations.GetValueOrDefault(origin.Operation)?.SemanticFeatureKind == "Standoff"
                        ? ComposeFaceRole.Bore : ComposeFaceRole.Side) : null,
            });
        }
        var topologyPlan = new PrismaticSectionStackTopologyPlan($"compose-plan:{stack.Feature.Name}", builder.Model, geometry, bindings,
            points.ToDictionary(x => x.Key, x => frame.ToWorld((x.Value.X, x.Value.Y), x.Value.Z)), faceMappings, correspondence, provenance);
        var plan = new PrismaticSectionStackBrepPlan($"compose:{stack.Feature.Name}:slabs={stack.Slabs.Count}:transitions={stack.Transitions.Count}", points.Count, builder.Model.Edges.Count(), faces.Count, "deterministic-slab-partitions", true, correspondence, topologyPlan);
        d.Add("compose-authoritative-section-stack-brep-plan"); d.Add("compose-no-3d-boolean-used");
        d.Add("compose-plan-first-materialization-boundary");
        return new(plan, d.Distinct().ToArray(), correspondence);
    }

    private static bool BindRoofTrims(TopologyModel topology, BrepGeometryStore geometry, BrepBindingModel bindings,
        IEnumerable<EdgeId> liftedEdges, List<string> diagnostics)
    {
        var trims = liftedEdges.Select(bindings.GetEdgeBinding)
            .Where(edge => geometry.GetCurve(edge.CurveGeometryId).BSpline3 is not null)
            .ToDictionary(edge => edge.EdgeId);
        foreach (var face in topology.Faces)
        {
            var surfaceId = bindings.GetFaceBinding(face.Id).SurfaceGeometryId;
            var surface = geometry.GetSurface(surfaceId);
            foreach (var use in face.LoopIds.Select(topology.GetLoop).SelectMany(loop => loop.CoedgeIds.Select(topology.GetCoedge)))
            {
                if (!trims.TryGetValue(use.EdgeId, out var edge)) continue;
                var curve = geometry.GetCurve(edge.CurveGeometryId);
                if (BrepPcurveRecovery.TryBuildAtEdgeParameter(surface, curve, edge.TrimInterval!.Value, 1e-7) is not { } pcurve)
                {
                    diagnostics.Add($"compose-roof-trim-unsupported: The lifted edge {edge.EdgeId.Value} could not be qualified on face {face.Id.Value}.");
                    return false;
                }
                bindings.AddPcurveBinding(new(use.Id, face.Id, surfaceId, pcurve));
            }
        }
        return true;
    }

    private static ComposeFaceOrigin? ComposeCapOrigin(PrismaticSectionRegion region, double level, bool up,
        IReadOnlyDictionary<string, PrismaticProfileOperation> operations, IReadOnlyList<PrismaticProfileOperation> bases)
    {
        static IEnumerable<string> Owners(ResolvedProfile2D profile) => profile.Loops.SelectMany(l => l.Segments)
            .Select(s => s.Provenance.ComposeOrigin?.Operation).OfType<string>();
        var outsideSources = Owners(region.Outer).Distinct(StringComparer.Ordinal).ToArray();
        var boundary = outsideSources.Concat(region.Holes.SelectMany(Owners)).Distinct(StringComparer.Ordinal)
            .Select(operations.GetValueOrDefault).OfType<PrismaticProfileOperation>().ToArray();
        var inside = boundary.Where(HollowInterior.IsInterior).ToArray();
        bool At(double station) => Math.Abs(level - station) <= Tol;

        // A tip comes from the material operation ending at this transition, in the direction it grows.
        // A shared cap can still have a single different owner, or be ambiguous; never choose from multiple tips.
        var tips = inside.Where(o => outsideSources.Contains(o.Name, StringComparer.Ordinal)
            && (up ? o.DraftNarrowsUpward != false && At(o.To) : o.DraftNarrowsUpward == false && At(o.From))).ToArray();
        bool MaterialEndsHere(PrismaticProfileOperation o) =>
            At(up == (o.Intent == PrismaticProfileIntent.Remove) ? o.From : o.To);
        if (tips is [var tip] && !boundary.Any(o => !HollowInterior.IsInterior(o) && MaterialEndsHere(o)))
            return new(tip.Name, ComposeFaceRole.Tip,
                inside.Where(o => o.Name != tip.Name).Select(o => o.Name).Order(StringComparer.Ordinal).ToArray());

        // Opening a cavity exposes the base's floor (or ceiling). Interior operations at their roots
        // cut holes in it or split it, including enclosed patches bounded only by those operations.
        bool AtInteriorRoot(PrismaticProfileOperation op) => up ? op.DraftNarrowsUpward != false && At(op.From)
            : op.DraftNarrowsUpward == false && At(op.To);
        if (bases is [var stock] && operations.Values.Any(o => o.SemanticFeatureKind == "Hollow"
                && (up ? At(o.From) && level > stock.From + Tol : At(o.To) && level < stock.To - Tol))
            && (boundary.Any(o => o.SemanticFeatureKind == "Hollow" && (up ? At(o.From) : At(o.To)))
                || inside.Length > 0 && boundary.All(o => HollowInterior.IsInterior(o) && AtInteriorRoot(o))))
            return new(stock.Name, up ? ComposeFaceRole.Floor : ComposeFaceRole.Ceiling,
                inside.Where(AtInteriorRoot).Select(o => o.Name).Order(StringComparer.Ordinal).ToArray());

        return outsideSources is [var owner] && operations.GetValueOrDefault(owner) is { } operation && !HollowInterior.IsInterior(operation)
            ? new(owner, ComposeFaceRole.Cap)
            // Where an addition stands out from a wall, the wall bounds its underside too. The one addition that starts at
            // this level made the face; the others only trim it.
            : !up && boundary.Where(o => !HollowInterior.IsInterior(o) && outsideSources.Contains(o.Name, StringComparer.Ordinal) && o.Intent != PrismaticProfileIntent.Remove && MaterialEndsHere(o)).ToArray() is [var maker]
                ? new(maker.Name, ComposeFaceRole.Cap, outsideSources.Where(o => o != maker.Name).Order(StringComparer.Ordinal).ToArray()) : null;
    }

    private static FaceId AddCap(TopologyBuilder builder, PrismaticSectionRegion region, double z, Func<LineArcProfileCurve2D, double, (EdgeId Edge, bool Reverse)> edge, IReadOnlyList<(double X, double Y)> splitPoints,
        Func<LineArcProfileCurve2D, double, string, LineArcProfileCurve2D> atStation, List<FaceBoundaryRoleBinding> roles, double tolerance)
    {
        var loops = new List<LoopId>();
        var kinds = new List<FaceBoundaryRole>();
        foreach (var item in Loops(region))
        {
            var segments = item.IsHole ? item.Profile.Loops[0].Segments.Reverse() : item.Profile.Loops[0].Segments;
            var curves = segments.SelectMany(s => Split(s.Geometry, splitPoints, tolerance).Select(curve => atStation(curve, z, s.Provenance.StableId))).ToArray();
            loops.Add(AddLoop(builder, curves.Select(curve => { var e = edge(curve, z); return new Use(e.Edge, item.IsHole ? !e.Reverse : e.Reverse); }).ToArray()));
            kinds.Add(item.IsHole ? FaceBoundaryRole.Inner : FaceBoundaryRole.Outer);
        }
        var face = builder.AddFace(loops);
        for (var i = 0; i < loops.Count; i++) roles.Add(new(face, loops[i], kinds[i]));
        return face;
    }
    private static IEnumerable<(ResolvedProfile2D Profile, bool IsHole)> Loops(PrismaticSectionRegion region) { yield return (region.Outer, false); foreach (var h in region.Holes) yield return (h, true); }
    private static (double X, double Y)[] Ends(LineArcProfileCurve2D curve) => curve switch { LineArcLineSegment2D l => [l.Start, l.End], LineArcCircularArc2D a => [(a.Center.X + a.Radius * Math.Cos(a.StartAngleRadians), a.Center.Y + a.Radius * Math.Sin(a.StartAngleRadians)), (a.Center.X + a.Radius * Math.Cos(a.StartAngleRadians + a.SweepAngleRadians), a.Center.Y + a.Radius * Math.Sin(a.StartAngleRadians + a.SweepAngleRadians))], LineArcCubicBezier2D c => [c.Start, c.End], _ => throw new NotSupportedException($"Unsupported section boundary: {curve.GetType().Name}") };
    private static IEnumerable<LineArcProfileCurve2D> Split(LineArcProfileCurve2D curve, IReadOnlyList<(double X, double Y)> points, double tolerance)
    {
        var parameters = points.Select(p => Parameter(curve, p, tolerance)).Where(x => x is not null).Select(x => x!.Value).Append(0d).Append(1d).Order().Aggregate(new List<double>(), (list, value) => { if (list.Count == 0 || Math.Abs(list[^1] - value) > tolerance) list.Add(value); return list; });
        for (var i = 0; i < parameters.Count - 1; i++) if (parameters[i + 1] - parameters[i] > tolerance) yield return Trim(curve, parameters[i], parameters[i + 1]);
    }
    private static double? Parameter(LineArcProfileCurve2D curve, (double X, double Y) p, double tolerance)
    {
        if (curve is LineArcLineSegment2D line) { var dx = line.End.X - line.Start.X; var dy = line.End.Y - line.Start.Y; var length2 = dx * dx + dy * dy; var t = ((p.X - line.Start.X) * dx + (p.Y - line.Start.Y) * dy) / length2; return t >= -tolerance && t <= 1d + tolerance && Math.Abs((line.Start.X + t * dx - p.X)) <= tolerance && Math.Abs((line.Start.Y + t * dy - p.Y)) <= tolerance ? Math.Clamp(t, 0d, 1d) : null; }
        if (curve is LineArcCircularArc2D arc) { if (Math.Abs(Math.Sqrt((p.X - arc.Center.X) * (p.X - arc.Center.X) + (p.Y - arc.Center.Y) * (p.Y - arc.Center.Y)) - arc.Radius) > tolerance) return null; var delta = Math.Atan2(p.Y - arc.Center.Y, p.X - arc.Center.X) - arc.StartAngleRadians; if (arc.SweepAngleRadians >= 0d) while (delta < 0d) delta += 2d * Math.PI; else while (delta > 0d) delta -= 2d * Math.PI; var t = delta / arc.SweepAngleRadians; return t >= -tolerance && t <= 1d + tolerance ? Math.Clamp(t, 0d, 1d) : null; }
        if (curve is LineArcCubicBezier2D cubic && BezierSectionCurve2D.OnCurve(cubic, p, tolerance, out var parameter)) return parameter;
        return null;
    }
    private static LineArcProfileCurve2D Trim(LineArcProfileCurve2D curve, double from, double to) => curve switch { LineArcLineSegment2D line => new LineArcLineSegment2D((line.Start.X + (line.End.X - line.Start.X) * from, line.Start.Y + (line.End.Y - line.Start.Y) * from), (line.Start.X + (line.End.X - line.Start.X) * to, line.Start.Y + (line.End.Y - line.Start.Y) * to)), LineArcCircularArc2D arc => new LineArcCircularArc2D(arc.Center, arc.Radius, arc.StartAngleRadians + arc.SweepAngleRadians * from, arc.SweepAngleRadians * (to - from)), LineArcCubicBezier2D c => BezierSectionCurve2D.Trim(c, from, to), _ => throw new NotSupportedException() };
    private static LineArcProfileCurve2D Reverse(LineArcProfileCurve2D curve) => curve switch { LineArcLineSegment2D line => new LineArcLineSegment2D(line.End, line.Start), LineArcCircularArc2D arc => new LineArcCircularArc2D(arc.Center, arc.Radius, arc.StartAngleRadians + arc.SweepAngleRadians, -arc.SweepAngleRadians), LineArcCubicBezier2D c => new LineArcCubicBezier2D(c.End, c.Control2, c.Control1, c.Start), _ => throw new NotSupportedException() };
    private static string CurveKey(LineArcProfileCurve2D curve, double z, (double X, double Y) a, (double X, double Y) b, double tolerance)
    {
        string P((double X, double Y) point) => $"{Quantize(point.X, tolerance)},{Quantize(point.Y, tolerance)}";
        return curve switch
        {
            LineArcLineSegment2D => $"L:{P(a)}:{P(b)}:{z:R}",
            // Complementary arcs can share endpoints. Include the domain midpoint.
            LineArcCircularArc2D arc => $"A:{P(arc.Center)}:{Quantize(arc.Radius, tolerance)}:{P(a)}:{P(b)}:{P(Midpoint(arc))}:{z:R}",
            LineArcCubicBezier2D c => $"B:{P(a)}:{P(c.Control1)}:{P(c.Control2)}:{P(b)}:{z:R}",
            _ => throw new NotSupportedException()
        };

        static (double X, double Y) Midpoint(LineArcCircularArc2D arc)
        {
            var angle = arc.StartAngleRadians + arc.SweepAngleRadians * 0.5d;
            return (arc.Center.X + arc.Radius * Math.Cos(angle), arc.Center.Y + arc.Radius * Math.Sin(angle));
        }
    }
    private static long Quantize(double value, double tolerance) => (long)Math.Round(value / tolerance);
    private static string SourceId(string stableId)
    {
        const string marker = ".arrangement.";
        var index = stableId.IndexOf(marker, StringComparison.Ordinal);
        return index >= 0 ? stableId[..index] : stableId;
    }
    private static (ParameterInterval Trim, bool Oriented) CurveTrim(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => (new ParameterInterval(0d, Math.Sqrt((line.End.X - line.Start.X) * (line.End.X - line.Start.X) + (line.End.Y - line.Start.Y) * (line.End.Y - line.Start.Y))), true),
        LineArcCircularArc2D arc when arc.SweepAngleRadians >= 0d => (new ParameterInterval(arc.StartAngleRadians, arc.StartAngleRadians + arc.SweepAngleRadians), true),
        LineArcCircularArc2D arc => (new ParameterInterval(arc.StartAngleRadians + arc.SweepAngleRadians, arc.StartAngleRadians), false),
        LineArcCubicBezier2D => (new ParameterInterval(0d, 1d), true),
        _ => throw new NotSupportedException()
    };
    private static CurveGeometry Curve(LineArcProfileCurve2D curve, double z) => curve switch { LineArcLineSegment2D l => CurveGeometry.FromLine(new Line3Curve(new Point3D(l.Start.X, l.Start.Y, z), Direction3D.FromNonzeroDisplacement(new Vector3D(l.End.X - l.Start.X, l.End.Y - l.Start.Y, 0)))), LineArcCircularArc2D a => CurveGeometry.FromCircle(new Circle3Curve(new Point3D(a.Center.X, a.Center.Y, z), Direction3D.Create(new Vector3D(0, 0, 1)), a.Radius, Direction3D.Create(new Vector3D(1, 0, 0)))), LineArcCubicBezier2D c => CurveGeometry.FromBSpline(new BSpline3Curve(3, [new(c.Start.X,c.Start.Y,z),new(c.Control1.X,c.Control1.Y,z),new(c.Control2.X,c.Control2.Y,z),new(c.End.X,c.End.Y,z)], [4,4], [0d,1d], "UNSPECIFIED", false, false, "PIECEWISE_BEZIER_KNOTS")), _ => throw new NotSupportedException() };
    /// <summary>
    /// The wall between a drafted slab's two sections, oriented as the vertical wall of the same curve would be:
    /// a line gives the plane through both lines, an arc the right cone through both circles (the cylinder when
    /// the operation is not drafted).
    /// </summary>
    private static SurfaceGeometry DraftedWall(LineArcProfileCurve2D lower, LineArcProfileCurve2D upper, double from, double to, bool hole)
    {
        switch (lower, upper)
        {
            case (LineArcLineSegment2D l, LineArcLineSegment2D u):
            {
                var vertical = SideSurface(l, from, hole).Plane!.Value.Normal.ToVector();
                var p0 = new Point3D(l.Start.X, l.Start.Y, from); var p1 = new Point3D(l.End.X, l.End.Y, from); var q0 = new Point3D(u.Start.X, u.Start.Y, to);
                var normal = (p1 - p0).Cross(q0 - p0);
                if (normal.Dot(vertical) < 0d) normal = -normal;
                return SurfaceGeometry.FromPlane(new PlaneSurface(p0, Direction3D.Create(normal), Direction3D.Create(p1 - p0)));
            }
            case (LineArcCircularArc2D a, LineArcCircularArc2D b) when Math.Abs(a.Radius - b.Radius) <= 1e-12:
                return SideSurface(a, from, hole);
            case (LineArcCircularArc2D a, LineArcCircularArc2D b):
                return SurfaceGeometry.FromCone(new ConeSurface(new Point3D(a.Center.X, a.Center.Y, from),
                    Direction3D.Create(new Vector3D(0, 0, b.Radius > a.Radius ? 1 : -1)), a.Radius, Math.Atan(Math.Abs(b.Radius - a.Radius) / (to - from)), Direction3D.Create(new Vector3D(1, 0, 0))));
            default:
                throw new NotSupportedException($"A drafted wall needs lines and circular arcs, not {lower.GetType().Name}.");
        }
    }
    private static SurfaceGeometry SideSurface(LineArcProfileCurve2D curve, double z, bool hole) => curve switch { LineArcLineSegment2D l => SurfaceGeometry.FromPlane(new PlaneSurface(new Point3D(l.Start.X, l.Start.Y, z), Direction3D.FromNonzeroDisplacement(new Vector3D(hole ? l.Start.Y - l.End.Y : l.End.Y - l.Start.Y, hole ? l.End.X - l.Start.X : l.Start.X - l.End.X, 0)), Direction3D.Create(new Vector3D(0, 0, 1)))), LineArcCircularArc2D a => SurfaceGeometry.FromCylinder(new CylinderSurface(new Point3D(a.Center.X, a.Center.Y, z), Direction3D.Create(new Vector3D(0, 0, 1)), a.Radius, Direction3D.Create(new Vector3D(1, 0, 0)))), LineArcCubicBezier2D => SurfaceGeometry.FromLinearExtrusion(new LinearExtrusionSurface(Curve(curve,z),new Vector3D(0,0,1))), _ => throw new NotSupportedException() };
    private static CurveGeometry Transform(CurveGeometry curve, ConstructionPlane frame) => curve.Kind switch
    {
        CurveGeometryKind.Line3 => CurveGeometry.FromLine(new Line3Curve(frame.ToWorld((curve.Line3!.Value.Origin.X, curve.Line3.Value.Origin.Y), curve.Line3.Value.Origin.Z), Direction3D.Create(frame.ToWorldDirection(curve.Line3.Value.Direction.ToVector())))),
        CurveGeometryKind.Circle3 => CurveGeometry.FromCircle(new Circle3Curve(frame.ToWorld((curve.Circle3!.Value.Center.X, curve.Circle3.Value.Center.Y), curve.Circle3.Value.Center.Z), Direction3D.Create(frame.ToWorldDirection(curve.Circle3.Value.Normal.ToVector())), curve.Circle3.Value.Radius, Direction3D.Create(frame.ToWorldDirection(curve.Circle3.Value.XAxis.ToVector())))),
        CurveGeometryKind.Ellipse3 => CurveGeometry.FromEllipse(new Ellipse3Curve(frame.ToWorld((curve.Ellipse3!.Value.Center.X, curve.Ellipse3.Value.Center.Y), curve.Ellipse3.Value.Center.Z), Direction3D.Create(frame.ToWorldDirection(curve.Ellipse3.Value.Normal.ToVector())), curve.Ellipse3.Value.MajorRadius, curve.Ellipse3.Value.MinorRadius, Direction3D.Create(frame.ToWorldDirection(curve.Ellipse3.Value.XAxis.ToVector())))),
        CurveGeometryKind.BSpline3 => CurveGeometry.FromBSpline(new BSpline3Curve(curve.BSpline3!.Value.Degree, curve.BSpline3.Value.ControlPoints.Select(p => frame.ToWorld((p.X,p.Y),p.Z)).ToArray(), curve.BSpline3.Value.KnotMultiplicities, curve.BSpline3.Value.KnotValues, curve.BSpline3.Value.CurveForm, curve.BSpline3.Value.ClosedCurve, curve.BSpline3.Value.SelfIntersect, curve.BSpline3.Value.KnotSpec)),
        _ => throw new NotSupportedException($"Section-stack frame transform does not support curve {curve.Kind}.")
    };
    private static SurfaceGeometry Transform(SurfaceGeometry surface, ConstructionPlane frame) => surface.Kind switch
    {
        SurfaceGeometryKind.Plane => SurfaceGeometry.FromPlane(new PlaneSurface(frame.ToWorld((surface.Plane!.Value.Origin.X, surface.Plane.Value.Origin.Y), surface.Plane.Value.Origin.Z), Direction3D.Create(frame.ToWorldDirection(surface.Plane.Value.Normal.ToVector())), Direction3D.Create(frame.ToWorldDirection(surface.Plane.Value.UAxis.ToVector())))),
        SurfaceGeometryKind.Cylinder => SurfaceGeometry.FromCylinder(new CylinderSurface(frame.ToWorld((surface.Cylinder!.Value.Origin.X, surface.Cylinder.Value.Origin.Y), surface.Cylinder.Value.Origin.Z), Direction3D.Create(frame.ToWorldDirection(surface.Cylinder.Value.Axis.ToVector())), surface.Cylinder.Value.Radius, Direction3D.Create(frame.ToWorldDirection(surface.Cylinder.Value.XAxis.ToVector())))),
        SurfaceGeometryKind.Cone => SurfaceGeometry.FromCone(new ConeSurface(frame.ToWorld((surface.Cone!.Value.PlacementOrigin.X, surface.Cone.Value.PlacementOrigin.Y), surface.Cone.Value.PlacementOrigin.Z), Direction3D.Create(frame.ToWorldDirection(surface.Cone.Value.Axis.ToVector())), surface.Cone.Value.PlacementRadius, surface.Cone.Value.SemiAngleRadians, Direction3D.Create(frame.ToWorldDirection(surface.Cone.Value.ReferenceAxis.ToVector())))),
        SurfaceGeometryKind.LinearExtrusion => SurfaceGeometry.FromLinearExtrusion(new LinearExtrusionSurface(Transform(surface.LinearExtrusion!.Value.Directrix, frame),frame.ToWorldDirection(surface.LinearExtrusion.Value.ExtrusionVector))),
        _ => throw new NotSupportedException($"Section-stack frame transform does not support surface {surface.Kind}.")
    };
    private static LoopId AddLoop(TopologyBuilder builder, IReadOnlyList<Use> uses) { var id = builder.AllocateLoopId(); var coedges = uses.Select(_ => builder.AllocateCoedgeId()).ToArray(); for (var i = 0; i < uses.Count; i++) builder.AddCoedge(new Coedge(coedges[i], uses[i].Edge, id, coedges[(i + 1) % coedges.Length], coedges[(i + coedges.Length - 1) % coedges.Length], uses[i].Reverse)); builder.AddLoop(new Loop(id, coedges)); return id; }
    private readonly record struct Use(EdgeId Edge, bool Reverse);
}
