using System.Diagnostics;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// A bounded analytic arrangement of resolved line and circular-arc profile curves.
/// It is construction IR: source curves retain their profile/operation provenance and
/// result loops contain only boundary fragments that separate material from void.
/// </summary>
public sealed record ArrangementSourceCurve2D(
    string StableId, string Operation, PrismaticProfileIntent Intent, string Profile, string Loop, string Segment,
    LineArcProfileCurve2D Geometry, ProfileSegmentProvenance Provenance);
public sealed record ArrangementVertex2D(string StableId, (double X, double Y) Position);
public sealed record ArrangementFragment2D(
    string StableId, ArrangementSourceCurve2D Source, double FromParameter, double ToParameter,
    LineArcProfileCurve2D Geometry, bool MaterialOnLeft, bool Retained);
public sealed record ArrangementLoop2D(string StableId, bool IsOuter, IReadOnlyList<ArrangementFragment2D> Fragments, double SignedArea, double Perimeter);
public sealed record ProfileArrangement2D(
    string Frame, IReadOnlyList<ArrangementSourceCurve2D> SourceCurves,
    IReadOnlyList<ArrangementVertex2D> IntersectionVertices, IReadOnlyList<ArrangementFragment2D> AtomicFragments,
    IReadOnlyList<ArrangementLoop2D> ResultLoops, int CoincidentFragmentCount,
    IReadOnlyList<string> Diagnostics, TimeSpan IntersectionTime, TimeSpan SplitTime,
    TimeSpan ClassificationTime, TimeSpan ReconstructionTime)
{
    public int RetainedBoundaryFragmentCount => AtomicFragments.Count(x => x.Retained);
}

public sealed record ProfileArrangementResult(
    ProfileArrangement2D Arrangement, PrismaticSectionRegion? Region,
    IReadOnlyList<PrismaticSectionRegion>? RegionSet = null)
{
    public IReadOnlyList<PrismaticSectionRegion> MaterialRegions =>
        RegionSet ?? (Region is null ? [] : [Region]);
}

/// <summary>A bounded analytic intersection result. Parameters are normalized to each source curve.</summary>
public sealed record PlanarCurveIntersection2(
    (double X, double Y) Point,
    double FirstParameter,
    double SecondParameter,
    bool IsTangent);

public sealed record PlanarCurveIntersectionResult(
    IReadOnlyList<PlanarCurveIntersection2> Intersections,
    bool IsCoincident,
    bool HasBoundedOverlap,
    IReadOnlyList<string> Diagnostics);

public static class ProfileArrangementBuilder
{
    private const double Tol = 1e-7;
    // Imported STEP trimming commonly carries a few microns of endpoint residual;
    // support geometry remains unmodified while graph vertices use this explicit
    // topology bucket. Profile intersections still use the stricter analytic Tol.
    private const double VertexTol = 1e-5;
    internal const double SideSample = 1e-5;

    /// <summary>
    /// Shared bounded intersection entry point for Profile, Drawing, and
    /// Sheet Metal construction. It never extends a source curve implicitly.
    /// </summary>
    public static PlanarCurveIntersectionResult IntersectBounded(LineArcProfileCurve2D first, LineArcProfileCurve2D second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        var points = Intersections(first, second, out var coincident, out var tangent);
        var hits = new List<PlanarCurveIntersection2>();
        foreach (var point in points)
            if (OnCurve(first, point, out var a) && OnCurve(second, point, out var b))
                hits.Add(new(point, Math.Clamp(a, 0d, 1d), Math.Clamp(b, 0d, 1d), tangent));
        var diagnostics = coincident ? new[] { "planar-curve-coincident-support" } : [];
        return new(hits.OrderBy(x => x.FirstParameter).ThenBy(x => x.SecondParameter).ToArray(), coincident, coincident&&HasPositiveCoincidentOverlap(first,second), diagnostics);
    }

    /// <summary>Splits a bounded line, circular arc, or cubic Bézier at a known normalized parameter.</summary>
    public static IReadOnlyList<LineArcProfileCurve2D> SplitBounded(LineArcProfileCurve2D curve, double parameter)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (!double.IsFinite(parameter) || parameter <= Tol || parameter >= 1d - Tol)
            throw new ArgumentOutOfRangeException(nameof(parameter), "Split parameter must lie strictly inside (0, 1).");
        if (curve is not LineArcLineSegment2D and not LineArcCircularArc2D and not LineArcCubicBezier2D)
            throw new NotSupportedException($"Unsupported bounded section curve: {curve.GetType().Name}");
        return [Trim(curve, 0d, parameter), Trim(curve, parameter, 1d)];
    }

    /// <summary>Returns the exact bounded fragment on a normalized parameter interval.</summary>
    public static LineArcProfileCurve2D TrimBounded(LineArcProfileCurve2D curve, double fromParameter, double toParameter)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (!double.IsFinite(fromParameter) || !double.IsFinite(toParameter) || fromParameter < -Tol || toParameter > 1d + Tol || toParameter - fromParameter <= Tol)
            throw new ArgumentOutOfRangeException(nameof(fromParameter), "Trim interval must be a positive subset of [0, 1].");
        if (curve is not LineArcLineSegment2D and not LineArcCircularArc2D and not LineArcCubicBezier2D)
            throw new NotSupportedException($"Unsupported bounded section curve: {curve.GetType().Name}");
        return Trim(curve, Math.Clamp(fromParameter, 0d, 1d), Math.Clamp(toParameter, 0d, 1d));
    }

    public static ProfileArrangementResult Compose(
        string frame,
        IReadOnlyList<PrismaticProfileOperation> active,
        IReadOnlyDictionary<string, ResolvedProfile2D> profiles,
        string context) => Compose(frame, active, profiles, context, 1d);

    internal static ProfileArrangementResult Compose(
        string frame,
        IReadOnlyList<PrismaticProfileOperation> active,
        IReadOnlyDictionary<string, ResolvedProfile2D> profiles,
        string context,
        double workspaceScale)
    {
        var sources = active.SelectMany(operation => profiles[operation.ProfileReference].Loops.SelectMany(loop => loop.Segments.Select(segment =>
            new ArrangementSourceCurve2D(
                $"compose:{operation.Name}.{operation.ProfileReference}.{loop.Name}.{segment.Name}", operation.Name,
                operation.Intent, operation.ProfileReference, loop.Name, segment.Name, segment.Geometry,
                segment.Provenance with { ComposeOrigin = new(operation.Name, loop.IsOuter) })))).ToArray();
        // Removals win over additions, except a hollow body's interior features: material grown into its cavity
        // after the cavity is removed (a standoff's core hole, an inner loop of its footprint, stays open).
        var positive = active.Where(x => x.Intent is PrismaticProfileIntent.Base or PrismaticProfileIntent.Add && !HollowInterior.IsInterior(x))
            .Select(x => profiles[x.ProfileReference]).ToArray();
        var negative = active.Where(x => x.Intent == PrismaticProfileIntent.Remove)
            .Select(x => profiles[x.ProfileReference]).ToArray();
        var interior = active.Where(HollowInterior.IsInterior).Select(x => profiles[x.ProfileReference]).ToArray();
        if (positive is [var stock] && negative is [var cutter] && interior.Length == 0
            && WholeCircle(stock) is { } circle && circle == WholeCircle(cutter))
            return Empty(frame, context);
        var distanceBased = workspaceScale != 1d;
        return Build(frame, sources, p => positive.Any(profile => PointInProfile(profile, p, distanceBased) == ArrangementPointLocation.Inside)
            && !negative.Any(profile => PointInProfile(profile, p, distanceBased) == ArrangementPointLocation.Inside)
            || interior.Any(profile => PointInProfile(profile, p, distanceBased) == ArrangementPointLocation.Inside), context,
            rejectAmbiguousTangencies: true, allowMultipleRegions: true, workspaceScale);

        static LineArcFullCircle2D? WholeCircle(ResolvedProfile2D profile) =>
            profile.Loops is [{ IsOuter: true, Segments: [{ Geometry: LineArcFullCircle2D circle }] }] ? circle : null;
    }

    /// <summary>Exact region subtraction used only to derive horizontal section transitions.</summary>
    public static ProfileArrangementResult Difference(string frame, PrismaticSectionRegion? left, PrismaticSectionRegion? right, string context)
        => Difference(frame, left is null ? [] : [left], right is null ? [] : [right], context);

    public static ProfileArrangementResult Difference(string frame, IReadOnlyList<PrismaticSectionRegion> left, IReadOnlyList<PrismaticSectionRegion> right, string context)
        => Difference(frame, left, right, context, 1d);

    internal static ProfileArrangementResult Difference(string frame, IReadOnlyList<PrismaticSectionRegion> left, IReadOnlyList<PrismaticSectionRegion> right, string context, double workspaceScale)
    {
        if (left.Count == 0) return Empty(frame, context);
        var sources = left.SelectMany((region, index) => RegionSources($"left{index}", region))
            .Concat(right.SelectMany((region, index) => RegionSources($"right{index}", region))).ToArray();
        var distanceBased = workspaceScale != 1d;
        return Build(frame, sources, p => left.Any(region => InRegion(region, p, distanceBased)) && !right.Any(region => InRegion(region, p, distanceBased)), context,
            rejectAmbiguousTangencies: false, allowMultipleRegions: true, workspaceScale);
    }

    /// <summary>Exact intersection of region sets: the points inside some region of every set.</summary>
    public static ProfileArrangementResult Intersection(string frame, IReadOnlyList<IReadOnlyList<PrismaticSectionRegion>> sets, string context)
    {
        if (sets.Count == 0 || sets.Any(set => set.Count == 0)) return Empty(frame, context);
        var sources = sets.SelectMany((set, i) => set.SelectMany((region, j) => RegionSources($"set{i}.{j}", region))).ToArray();
        return Build(frame, sources, p => sets.All(set => set.Any(region => InRegion(region, p))), context, rejectAmbiguousTangencies: false, allowMultipleRegions: true);
    }

    public static ArrangementPointLocation PointInProfile(ResolvedProfile2D profile, (double X, double Y) point)
        => PointInProfile(profile, point, distanceBased: false);

    private static ArrangementPointLocation PointInProfile(ResolvedProfile2D profile, (double X, double Y) point, bool distanceBased)
    {
        // A PrismaticSectionRegion stores each hole as a one-loop profile whose
        // loop is intentionally tagged non-outer. In that established contract
        // the profile itself still denotes the bounded region for nesting tests.
        if (profile.Loops.Count == 1) return PointInLoop(LoopIndex.Of(profile.Loops[0]), point, distanceBased);
        ResolvedProfileLoop2D? outer = null;
        foreach (var loop in profile.Loops)
            if (loop.IsOuter) { if (outer is not null) throw new InvalidOperationException("Sequence contains more than one matching element"); outer = loop; }
        if (outer is null) return ArrangementPointLocation.Outside;
        var outerLocation = PointInLoop(LoopIndex.Of(outer), point, distanceBased);
        if (outerLocation is not ArrangementPointLocation.Inside) return outerLocation;
        foreach (var inner in profile.Loops)
        {
            if (inner.IsOuter) continue;
            var innerLocation = PointInLoop(LoopIndex.Of(inner), point, distanceBased);
            if (innerLocation == ArrangementPointLocation.OnBoundary) return innerLocation;
            if (innerLocation == ArrangementPointLocation.Inside) return ArrangementPointLocation.Outside;
        }
        return ArrangementPointLocation.Inside;
    }

    /// <summary>A profile loop prepared once for repeated point classification: its curves, the Y of every curve's
    /// ends and a box that holds the whole loop. Loops are immutable, so the index lives as long as the loop.</summary>
    private sealed class LoopIndex
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ResolvedProfileLoop2D, LoopIndex> Table = new();
        public readonly LineArcProfileCurve2D[] Curves;
        public readonly double[] EndYs;
        public readonly bool HasArc;
        public double MinX { get; private set; }
        public double MinY { get; private set; }
        public double MaxX { get; private set; }
        public double MaxY { get; private set; }

        private LoopIndex(ResolvedProfileLoop2D loop)
        {
            Curves = new LineArcProfileCurve2D[loop.Segments.Count];
            for (var i = 0; i < Curves.Length; i++) Curves[i] = loop.Segments[i].Geometry;
            EndYs = new double[Curves.Length * 2];
            (MinX, MinY, MaxX, MaxY) = (double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
            for (var i = 0; i < Curves.Length; i++)
            {
                var curve = Curves[i];
                if (curve is LineArcCircularArc2D) HasArc = true;
                if (curve is not LineArcFullCircle2D)
                {
                    var (start, end) = Ends(curve);
                    EndYs[2 * i] = start.Y; EndYs[2 * i + 1] = end.Y;
                }
                switch (curve)
                {
                    case LineArcLineSegment2D line: Grow(line.Start); Grow(line.End); break;
                    case LineArcCircularArc2D arc: Grow((arc.Center.X - arc.Radius, arc.Center.Y - arc.Radius)); Grow((arc.Center.X + arc.Radius, arc.Center.Y + arc.Radius)); break;
                    case LineArcFullCircle2D circle: Grow((circle.Center.X - circle.Radius, circle.Center.Y - circle.Radius)); Grow((circle.Center.X + circle.Radius, circle.Center.Y + circle.Radius)); break;
                    case LineArcCubicBezier2D cubic: Grow(cubic.Start); Grow(cubic.Control1); Grow(cubic.Control2); Grow(cubic.End); break;
                    default: (MinX, MinY, MaxX, MaxY) = (double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity); break;
                }
            }
        }

        private void Grow((double X, double Y) p)
        {
            if (p.X < MinX) MinX = p.X; if (p.X > MaxX) MaxX = p.X;
            if (p.Y < MinY) MinY = p.Y; if (p.Y > MaxY) MaxY = p.Y;
        }

        /// <summary>Whether a point lies clear of the loop's box, so it is neither on the loop nor inside it.</summary>
        public bool Excludes((double X, double Y) p)
        {
            const double margin = 16d * Tol;
            return p.X < MinX - margin || p.X > MaxX + margin || p.Y < MinY - margin || p.Y > MaxY + margin;
        }

        public static LoopIndex Of(ResolvedProfileLoop2D loop) => Table.GetValue(loop, static l => new LoopIndex(l));
    }

    /// <summary>
    /// Normalizes an unoriented analytic boundary supplied by an importer. This is the
    /// section counterpart of <see cref="Compose"/>: it reuses the same bounded
    /// line/arc intersection and parameter-splitting rules, but deliberately does
    /// not invent a material side. Callers must classify winding/nesting afterwards.
    /// A rejected graph never returns provisional loops.
    /// </summary>
    public static ProfileArrangement2D NormalizeBoundary(string frame, IReadOnlyList<ArrangementSourceCurve2D> sources, string context)
        => NormalizeBoundary(frame, sources, context, []);

    /// <summary>Section analysis only. Admit isolated contacts witnessed on a shared STEP trim.</summary>
    public static ProfileArrangement2D NormalizeBoundary(string frame, IReadOnlyList<ArrangementSourceCurve2D> sources, string context,
        IReadOnlyList<(double X, double Y)> trimContacts)
    {
        var diagnostics = new List<string>();
        var intersectionClock = Stopwatch.StartNew();
        var parameters = sources.ToDictionary(x => x.StableId, _ => new List<double> { 0d, 1d }, StringComparer.Ordinal);
        var vertices = new List<(double X, double Y)>();
        for (var i = 0; i < sources.Count; i++) for (var j = i + 1; j < sources.Count; j++)
        {
            var hits = Intersections(sources[i].Geometry, sources[j].Geometry, out var coincident, out _);
            if (coincident)
            {
                foreach (var p in new[] { Ends(sources[i].Geometry).Start, Ends(sources[i].Geometry).End }) if (OnCurve(sources[j].Geometry, p, out var t)) { parameters[sources[j].StableId].Add(t); vertices.Add(p); }
                foreach (var p in new[] { Ends(sources[j].Geometry).Start, Ends(sources[j].Geometry).End }) if (OnCurve(sources[i].Geometry, p, out var t)) { parameters[sources[i].StableId].Add(t); vertices.Add(p); }
            }
            foreach (var p in hits)
                if (!IsSharedEnd(sources[i].Geometry, sources[j].Geometry, p) && OnCurve(sources[i].Geometry, p, out var a) && OnCurve(sources[j].Geometry, p, out var b)) { parameters[sources[i].StableId].Add(a); parameters[sources[j].StableId].Add(b); vertices.Add(p); }
        }
        intersectionClock.Stop();
        var splitClock = Stopwatch.StartNew();
        var atomic = new List<ArrangementFragment2D>();
        foreach (var source in sources.OrderBy(x => x.StableId, StringComparer.Ordinal))
        {
            if (source.Geometry is LineArcFullCircle2D)
            {
                diagnostics.Add($"UnsupportedSectionCurve:full-circle-source-must-be-adapted:{source.StableId}:context={context}");
                continue;
            }
            // As in Build, keep the true trim at the end of a cluster. Keeping a
            // nearby intersection instead can leave the two STEP edges apart.
            var ordered = parameters[source.StableId].Order().Aggregate(new List<double>(), (a, x) =>
            {
                if (a.Count == 0 || Math.Abs(a[^1] - x) > Tol) a.Add(Math.Clamp(x, 0d, 1d));
                else if (x >= 1d) a[^1] = 1d;
                return a;
            });
            for (var i = 0; i < ordered.Count - 1; i++)
            {
                if (ordered[i + 1] - ordered[i] <= Tol) { diagnostics.Add($"DegenerateLoop:zero-length-parameter:{source.StableId}:context={context}"); continue; }
                atomic.Add(new($"{source.StableId}.part{i}", source, ordered[i], ordered[i + 1], Trim(source.Geometry, ordered[i], ordered[i + 1]), false, true));
            }
        }
        splitClock.Stop();
        // Coincident source ownership is retained in source provenance but one geometric atom is sufficient for topology.
        var retained = new List<ArrangementFragment2D>();
        foreach (var group in atomic.GroupBy(x => UndirectedGeometryKey(x.Geometry), StringComparer.Ordinal).OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var ordered = group.OrderBy(x => x.StableId, StringComparer.Ordinal).ToArray();
            // Imported section sources are directed material-left. Coincident atoms
            // with opposite direction therefore disagree about material ownership.
            if (ordered.Skip(1).Any(x => !SameDirection(ordered[0].Geometry, x.Geometry)) )
                diagnostics.Add($"DuplicateCoincidentFragmentConflict:fragments={string.Join(',', ordered.Select(x => x.StableId))}:context={context}");
            retained.Add(ordered[0]);
        }
        var collapsed = atomic.Count - retained.Count;
        var graphClock = Stopwatch.StartNew();
        var incident = retained.SelectMany(x => new[] { (Key: VertexKey(Ends(x.Geometry).Start), Fragment: x), (Key: VertexKey(Ends(x.Geometry).End), Fragment: x) })
            .GroupBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Select(y => y.Fragment).DistinctBy(y => y.StableId).OrderBy(y => y.StableId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        // Only STEP section diagnostics may supply witnessed contact points. A
        // profile to be extruded must still reject zero-width ligaments.
        var contacts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var point in trimContacts)
        {
            var key = VertexKey(point);
            if (incident.TryGetValue(key, out var ends) && ends.Length == 4 && IsSimpleTouch(key, ends))
                contacts.Add(key);
        }
        ValidateBoundaryVertexIncidence(retained, diagnostics, context, 1d, contacts);
        graphClock.Stop();
        var walkClock = Stopwatch.StartNew();
        var loops = diagnostics.Any(x => x.StartsWith("DuplicateCoincidentFragmentConflict", StringComparison.Ordinal)) ? [] : Reconstruct(retained, diagnostics, context, contacts).ToList();
        walkClock.Stop();
        return new(frame, sources, vertices.Concat(retained.SelectMany(x => new[] { Ends(x.Geometry).Start, Ends(x.Geometry).End })).DistinctBy(VertexKey).OrderBy(VertexKey).Select((p,i) => new ArrangementVertex2D($"vertex:{i}",p)).ToArray(), atomic, loops, collapsed, diagnostics.Distinct().Order().ToArray(), intersectionClock.Elapsed, splitClock.Elapsed, graphClock.Elapsed, walkClock.Elapsed);
    }

    /// <summary>Whether two curves meet at this point because they are joined there, end to end. Where a line runs into its round the two are
    /// tangent, and rounding gives them a second crossing about 1e-6 mm away: closer than two vertices can be.</summary>
    private static bool IsSharedEnd(LineArcProfileCurve2D a, LineArcProfileCurve2D b, (double X, double Y) hit)
    {
        if (a is LineArcFullCircle2D || b is LineArcFullCircle2D) return false;
        var (first, second) = (Ends(a), Ends(b));
        foreach (var p in new[] { first.Start, first.End })
            if (Distance(p, hit) < VertexTol && (Distance(p, second.Start) <= Tol || Distance(p, second.End) <= Tol)) return true;
        return false;
    }

    private static ProfileArrangementResult Empty(string frame, string context) =>
        new(new(frame, [], [], [], [], 0, [], TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero), null);

    private static IEnumerable<ArrangementSourceCurve2D> RegionSources(string name, PrismaticSectionRegion region)
    {
        foreach (var item in new[] { (region.Outer, "Outer") }.Concat(region.Holes.Select((x, index) => (x, $"Inner{index}"))))
            foreach (var segment in item.Item1.Loops[0].Segments)
                yield return new ArrangementSourceCurve2D($"transition:{name}.{item.Item2}.{segment.Name}", name, PrismaticProfileIntent.Base, item.Item1.Name, item.Item2,
                    segment.Name, segment.Geometry, segment.Provenance);
    }

    private static bool InRegion(PrismaticSectionRegion? region, (double X, double Y) point, bool distanceBased = false)
    {
        if (region is null || PointInProfile(region.Outer, point, distanceBased) != ArrangementPointLocation.Inside) return false;
        return !region.Holes.Any(hole => PointInProfile(hole, point, distanceBased) == ArrangementPointLocation.Inside);
    }

    private static ProfileArrangementResult Build(string frame, IReadOnlyList<ArrangementSourceCurve2D> sources, Func<(double X, double Y), bool> material, string context, bool rejectAmbiguousTangencies, bool allowMultipleRegions, double workspaceScale = 1d)
    {
        var distanceBased = workspaceScale != 1d;
        var minimumParameterGap = distanceBased ? 0d : Tol;
        // Full circles are exact profile boundaries. Adapt them into finite arcs
        // before the existing line/arc intersection and graph machinery runs.
        sources = sources.SelectMany(source => source.Geometry is LineArcFullCircle2D circle
            ? Enumerable.Range(0, 4).Select(i => source with
            {
                StableId = source.StableId + $".quarter{i}",
                Geometry = new LineArcCircularArc2D(circle.Center, circle.Radius, i * Math.PI / 2d, Math.PI / 2d)
            }) : new[] { source }).ToArray();
        var diagnostics = new List<string>();
        var intersectionClock = Stopwatch.StartNew();
        var parameters = sources.ToDictionary(x => x.StableId, _ => new List<double> { 0d, 1d }, StringComparer.Ordinal);
        var vertices = new List<(double X, double Y)>();
        // Curves whose boxes are apart neither cross, touch nor share support: skip the exact test for them.
        var boxes = new (double MinX, double MinY, double MaxX, double MaxY)[sources.Count];
        for (var i = 0; i < sources.Count; i++) boxes[i] = CurveBox(sources[i].Geometry);
        for (var i = 0; i < sources.Count; i++)
        for (var j = i + 1; j < sources.Count; j++)
        {
            const double margin = 16d * Tol;
            if (boxes[i].MinX > boxes[j].MaxX + margin || boxes[j].MinX > boxes[i].MaxX + margin
                || boxes[i].MinY > boxes[j].MaxY + margin || boxes[j].MinY > boxes[i].MaxY + margin) continue;
            // The shared point already exists at both ends of a traced joint.
            // Re-intersecting rounded coordinates can manufacture a second split.
            if (TracedTangent(sources[i], sources[j])) continue;
            var intersections = Intersections(sources[i].Geometry, sources[j].Geometry, out var coincident, out var tangent, distanceBased);
            if (coincident)
            {
                if ((sources[i].Intent == PrismaticProfileIntent.Remove ^ sources[j].Intent == PrismaticProfileIntent.Remove)
                    && HasPositiveCoincidentOverlap(sources[i].Geometry, sources[j].Geometry))
                    diagnostics.Add($"arrangement-rejected:contradictory-coincident-add-remove-boundary:{sources[i].StableId}:{sources[j].StableId}:context={context}");
                // Collinear/co-circular support needs endpoint transfer before side
                // classification; otherwise an internal shared interval can leave a
                // mismatched fragment at a transition boundary.
                foreach (var point in new[] { Ends(sources[i].Geometry).Start, Ends(sources[i].Geometry).End })
                    if (OnCurve(sources[j].Geometry, point, out var parameter, distanceBased)) { parameters[sources[j].StableId].Add(parameter); vertices.Add(point); }
                foreach (var point in new[] { Ends(sources[j].Geometry).Start, Ends(sources[j].Geometry).End })
                    if (OnCurve(sources[i].Geometry, point, out var parameter, distanceBased)) { parameters[sources[i].StableId].Add(parameter); vertices.Add(point); }
                continue;
            }
            if (rejectAmbiguousTangencies && tangent && sources[i].Operation != sources[j].Operation)
                diagnostics.Add($"arrangement-rejected:ambiguous-tangent-crossing:{sources[i].StableId}:{sources[j].StableId}:context={context}");
            foreach (var hit in intersections)
            {
                if (IsSharedEnd(sources[i].Geometry, sources[j].Geometry, hit)) continue;
                if (!OnCurve(sources[i].Geometry, hit, out var a, distanceBased) || !OnCurve(sources[j].Geometry, hit, out var b, distanceBased)) continue;
                parameters[sources[i].StableId].Add(a); parameters[sources[j].StableId].Add(b); vertices.Add(hit);
            }
        }
        intersectionClock.Stop();

        var splitClock = Stopwatch.StartNew();
        var fragments = new List<ArrangementFragment2D>();
        foreach (var source in sources.OrderBy(x => x.StableId, StringComparer.Ordinal))
        {
            var ordered = parameters[source.StableId].OrderBy(x => x).Aggregate(new List<double>(), (list, value) =>
            {
                // In the scaled workspace a tiny fraction of a long edge can
                // still be a real interval. Identify repeated splits by distance.
                if (list.Count == 0 || (value - list[^1] > minimumParameterGap &&
                    (value - list[^1] > 100d * Tol ||
                     Distance(At(source.Geometry, list[^1]), At(source.Geometry, value)) > Tol)))
                    list.Add(Math.Clamp(value, 0d, 1d));
                else if (value >= 1d)
                    list[^1] = 1d;
                return list;
            });
            for (var i = 0; i < ordered.Count - 1; i++)
            {
                if (ordered[i + 1] - ordered[i] <= minimumParameterGap) continue;
                var geometry = Trim(source.Geometry, ordered[i], ordered[i + 1]);
                fragments.Add(new ArrangementFragment2D($"{source.StableId}.part{i}", source, ordered[i], ordered[i + 1], geometry, false, false));
            }
        }
        splitClock.Stop();

        var classificationClock = Stopwatch.StartNew();
        var oriented = new List<ArrangementFragment2D>();
        foreach (var fragment in fragments)
        {
            var midpoint = At(fragment.Geometry, .5d); var tangent = Tangent(fragment.Geometry, .5d);
            var length = Math.Sqrt(tangent.X * tangent.X + tangent.Y * tangent.Y);
            // A trimmed cubic can have a stationary midpoint while its bounded
            // endpoints still span a real edge. Use its chord for the side test.
            if (length <= Tol)
            {
                var ends = Ends(fragment.Geometry);
                tangent = (ends.End.X - ends.Start.X, ends.End.Y - ends.Start.Y);
                length = Math.Sqrt(tangent.X * tangent.X + tangent.Y * tangent.Y);
            }
            if (length <= Tol) { diagnostics.Add($"arrangement-rejected:degenerate-fragment:{fragment.StableId}:length={length / workspaceScale:R}"); continue; }
            var offset = SideSample;
            var left = (midpoint.X - tangent.Y / length * offset, midpoint.Y + tangent.X / length * offset);
            var right = (midpoint.X + tangent.Y / length * offset, midpoint.Y - tangent.X / length * offset);
            var leftMaterial = material(left); var rightMaterial = material(right);
            if (leftMaterial == rightMaterial) continue;
            var curve = leftMaterial ? fragment.Geometry : Reverse(fragment.Geometry);
            oriented.Add(fragment with { Geometry = curve, MaterialOnLeft = true, Retained = true });
        }
        // Multiple source curves can normalize to the same material-oriented support interval.  Keep the lowest semantic id.
        var retained = oriented.GroupBy(x => GeometryKey(x.Geometry), StringComparer.Ordinal).Select(x => x.OrderBy(y => y.StableId, StringComparer.Ordinal).First()).ToArray();
        var coincidentCount = oriented.Count - retained.Length;
        ValidateBoundaryVertexIncidence(retained, diagnostics, context, workspaceScale);
        classificationClock.Stop();

        var reconstructionClock = Stopwatch.StartNew();
        var loops = Reconstruct(retained, diagnostics, context);
        reconstructionClock.Stop();
        var retainedById = new Dictionary<string, ArrangementFragment2D>(StringComparer.Ordinal);
        foreach (var fragment in retained) retainedById.TryAdd(fragment.StableId, fragment);
        var allFragments = fragments.Select(fragment => retainedById.GetValueOrDefault(fragment.StableId) ?? fragment).ToArray();
        var arrangement = new ProfileArrangement2D(frame, sources, vertices.DistinctBy(VertexKey).OrderBy(VertexKey).Select((p, i) => new ArrangementVertex2D($"vertex:{i}", p)).ToArray(),
            allFragments, loops, coincidentCount, diagnostics.Distinct().ToArray(), intersectionClock.Elapsed, splitClock.Elapsed, classificationClock.Elapsed, reconstructionClock.Elapsed);
        if (diagnostics.Any(x => x.StartsWith("arrangement-rejected", StringComparison.Ordinal))) return new(arrangement, null);
        if (allowMultipleRegions)
        {
            var regions = ToRegions(loops, diagnostics, context);
            return new(arrangement with { Diagnostics = diagnostics.Distinct().ToArray() }, regions.Count == 1 ? regions[0] : null, regions);
        }
        var region = ToRegion(loops, diagnostics, context);
        return new(arrangement with { Diagnostics = diagnostics.Distinct().ToArray() }, region);
    }

    // Both faces must continue smoothly through the vertex. The material-left
    // tangents of the two traces oppose one another at a zero-width contact.
    private static bool IsSimpleTouch(string key, ArrangementFragment2D[] edges)
    {
        var faces = edges.GroupBy(e => e.Source.Operation).ToArray();
        if (faces.Length != 2 || faces.Any(g => g.Count() != 2)) return false;
        (double X, double Y)? axis = null;
        foreach (var face in faces)
        {
            int starts = 0;
            foreach (var edge in face)
            {
                bool start = VertexKey(Ends(edge.Geometry).Start) == key;
                if (start) starts++;
                var (x, y) = Tangent(edge.Geometry, start ? 0 : 1);
                var length = Math.Sqrt(x * x + y * y);
                if (!(length > 0)) return false;
                axis ??= (x / length, y / length);
                var dot = (axis.Value.X * x + axis.Value.Y * y) / length;
                if ((face == faces[0] ? dot : -dot) < 1 - 1e-7) return false;
            }
            if (starts != 1) return false;
        }
        return true;
    }

    private static void ValidateBoundaryVertexIncidence(IReadOnlyList<ArrangementFragment2D> fragments, List<string> diagnostics, string context, double workspaceScale, HashSet<string>? contacts = null)
    {
        var incoming = fragments.GroupBy(x => VertexKey(Ends(x.Geometry).End), StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);
        var outgoing = fragments.GroupBy(x => VertexKey(Ends(x.Geometry).Start), StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);
        foreach (var vertex in incoming.Keys.Concat(outgoing.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var inCount = incoming.GetValueOrDefault(vertex);
            var outCount = outgoing.GetValueOrDefault(vertex);
            if (inCount == 1 && outCount == 1) continue;
            if (inCount == 2 && outCount == 2 && contacts?.Contains(vertex) == true) continue;
            if (inCount == 0 || outCount == 0)
                diagnostics.Add($"arrangement-rejected:dangling-arrangement-fragment:vertex={vertex}:incoming={inCount}:outgoing={outCount}:context={context}: "
                    + $"a boundary ends at {VertexMillimetres(vertex, workspaceScale)} without continuing. This is an internal arrangement failure rather than a modelling error; please report it with the source.");
            else
            {
                diagnostics.Add($"arrangement-rejected:point-only-tangent-or-zero-width-ligament:vertex={vertex}:incoming={inCount}:outgoing={outCount}:context={context}: "
                    + $"two boundaries touch only at the point {VertexMillimetres(vertex, workspaceScale)}, which would leave a wall of zero width there. Move one so they either stay apart or overlap by a real width.");
                diagnostics.Add($"arrangement-rejected:unresolved-angular-order:vertex={vertex}:incoming={inCount}:outgoing={outCount}:context={context}");
            }
        }
    }

    private static IReadOnlyList<ArrangementLoop2D> Reconstruct(IReadOnlyList<ArrangementFragment2D> fragments, List<string> diagnostics, string context, HashSet<string>? contacts = null)
    {
        if (fragments.Count == 0) return [];
        var starts = fragments.GroupBy(x => VertexKey(Ends(x.Geometry).Start), StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.OrderBy(y => y.StableId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal); var loops = new List<ArrangementLoop2D>();
        foreach (var seed in fragments.OrderBy(x => x.StableId, StringComparer.Ordinal))
        {
            if (!used.Add(seed.StableId)) continue;
            var current = seed; var chain = new List<ArrangementFragment2D> { seed }; var first = VertexKey(Ends(seed.Geometry).Start);
            for (var guard = 0; guard <= fragments.Count; guard++)
            {
                var at = VertexKey(Ends(current.Geometry).End);
                if (at == first && (contacts?.Contains(at) != true ||
                    current.Source.Operation != seed.Source.Operation)) break;
                if (!starts.TryGetValue(at, out var candidates)) { diagnostics.Add($"arrangement-rejected:dangling-edge:{current.StableId}:context={context}"); break; }
                // Follow the same material sector at contact. Crossing to the
                // other face closes a cusp instead of bridging two islands.
                var next = candidates.Where(x => !used.Contains(x.StableId) &&
                    (contacts?.Contains(at) != true || x.Source.Operation != current.Source.Operation))
                    .OrderBy(x => Turn(current.Geometry, x.Geometry)).ThenBy(x => x.StableId, StringComparer.Ordinal).FirstOrDefault();
                if (next is null) { diagnostics.Add($"arrangement-rejected:unresolved-angular-order:{current.StableId}:context={context}"); break; }
                used.Add(next.StableId); chain.Add(next); current = next;
            }
            if (VertexKey(Ends(current.Geometry).End) != first) continue;
            if (contacts is { Count: > 0 })
            {
                // Two holes touching once can produce a figure eight. Emit
                // simple wires without duplicating either side of the contact.
                foreach (var contact in contacts.Order(StringComparer.Ordinal))
                {
                    int firstVisit = chain.FindIndex(e => VertexKey(Ends(e.Geometry).Start) == contact);
                    if (firstVisit < 0) continue;
                    int lastVisit = chain.FindLastIndex(e => VertexKey(Ends(e.Geometry).Start) == contact);
                    if (lastVisit == firstVisit) continue;
                    Emit(chain.GetRange(firstVisit, lastVisit - firstVisit));
                    chain.RemoveRange(firstVisit, lastVisit - firstVisit);
                }
            }
            Emit(chain);
        }

        void Emit(List<ArrangementFragment2D> chain)
        {
            var area = chain.Sum(x => SignedAreaContribution(x.Geometry)) / 2d;
            if (Math.Abs(area) <= Tol) { diagnostics.Add($"arrangement-rejected:zero-width-loop:{chain[0].StableId}:context={context}"); return; }
            loops.Add(new ArrangementLoop2D($"arrangement-loop:{loops.Count}", area > 0d, chain, area, chain.Sum(x => Length(x.Geometry))));
        }
        if (used.Count != fragments.Count) diagnostics.Add($"arrangement-rejected:unwalked-boundary-fragment:context={context}");
        return loops;
    }

    private static PrismaticSectionRegion? ToRegion(IReadOnlyList<ArrangementLoop2D> loops, List<string> diagnostics, string context)
    {
        if (loops.Count == 0) return null;
        var outers = loops.Where(x => x.IsOuter).OrderByDescending(x => x.SignedArea).ToArray();
        if (outers.Length != 1) { diagnostics.Add($"arrangement-rejected:disconnected-or-invalid-material:outer-loops={outers.Length}:context={context}"); return null; }
        var outer = ToProfile(outers[0], "Outer");
        var holes = loops.Where(x => !x.IsOuter).Select((loop, index) => ToProfile(loop, $"Inner{index}")).ToArray();
        foreach (var hole in holes)
            if (PointInProfile(outer, Ends(hole.Loops[0].Segments[0].Geometry).Start) != ArrangementPointLocation.Inside)
            { diagnostics.Add($"arrangement-rejected:inner-loop-not-nested:context={context}"); return null; }
        return new PrismaticSectionRegion(outer, holes, loops.SelectMany(x => x.Fragments).Select(x => x.Source.StableId).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    private static IReadOnlyList<PrismaticSectionRegion> ToRegions(IReadOnlyList<ArrangementLoop2D> loops, List<string> diagnostics, string context)
    {
        if (loops.Count == 0) return [];
        var result = new List<PrismaticSectionRegion>();
        var inner = loops.Where(x => !x.IsOuter).ToArray();
        var outerLoops = loops.Where(x => x.IsOuter).OrderByDescending(x => x.SignedArea).ThenBy(x => x.Fragments.Min(f => f.Source.StableId), StringComparer.Ordinal).ToArray();
        var outerProfiles = outerLoops.Select(loop => ToProfile(loop, "Outer")).ToArray();
        // An island inside another region's hole is itself an outer loop. Each hole belongs to the smallest outer that
        // contains it, so a hole of the island is not also taken as a hole of the region around it.
        var owner = inner.ToDictionary(loop => loop, loop =>
        {
            var start = Ends(loop.Fragments[0].Geometry).Start;
            var containing = Enumerable.Range(0, outerLoops.Length).Where(i => PointInProfile(outerProfiles[i], start) == ArrangementPointLocation.Inside).ToArray();
            return containing.Length == 0 ? -1 : containing.MinBy(i => double.Abs(outerLoops[i].SignedArea));
        });
        for (var index = 0; index < outerLoops.Length; index++)
        {
            var outerLoop = outerLoops[index];
            var outer = outerProfiles[index];
            var nested = inner.Where(loop => owner[loop] == index).ToArray();
            var holes = nested.Select((loop, index) => ToProfile(loop, $"Inner{index}")).ToArray();
            result.Add(new PrismaticSectionRegion(outer, holes, outerLoop.Fragments.Concat(nested.SelectMany(x => x.Fragments))
                .Select(x => x.Source.StableId).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray()));
        }
        if (inner.Any(loop => !result.Any(region => PointInProfile(region.Outer, Ends(loop.Fragments[0].Geometry).Start) == ArrangementPointLocation.Inside)))
            diagnostics.Add($"arrangement-rejected:inner-loop-not-nested:context={context}:points={string.Join(";", inner.Select(loop => Ends(loop.Fragments[0].Geometry).Start))}");
        return result;
    }

    private static ResolvedProfile2D ToProfile(ArrangementLoop2D loop, string role)
    {
        // The section-stack emitter's explicit inner-loop contract stores source loops CCW
        // and applies the material-facing reversal while lowering FACE_BOUND.  Arrangement
        // traversal itself is material-left (thus clockwise for a void), so reverse here.
        var fragments = role == "Outer" ? loop.Fragments : loop.Fragments.Reverse().Select(x => x with { Geometry = Reverse(x.Geometry) }).ToArray();
        return new(
        $"{loop.StableId}.{role}", "XY", [new ResolvedProfileLoop2D(role, role == "Outer", fragments.Select((x, i) =>
            new ResolvedProfileSegment2D($"{x.Source.Segment}.part{i}", x.Geometry,
                x.Source.Provenance with { StableId = $"{x.Source.Provenance.StableId}.arrangement.part{i}", Derivation = $"arrangement:{x.Source.StableId}:{x.FromParameter:R}..{x.ToParameter:R}" })).ToArray())]);
    }

    private static double Turn(LineArcProfileCurve2D incoming, LineArcProfileCurve2D outgoing)
    {
        var a = Tangent(incoming, 1d); var b = Tangent(outgoing, 0d);
        var reverse = Math.Atan2(-a.Y, -a.X); var candidate = Math.Atan2(b.Y, b.X);
        var delta = reverse - candidate; while (delta < 0d) delta += 2d * Math.PI; while (delta >= 2d * Math.PI) delta -= 2d * Math.PI;
        return delta;
    }

    private static IReadOnlyList<(double X, double Y)> Intersections(LineArcProfileCurve2D a, LineArcProfileCurve2D b, out bool coincident, out bool tangent, bool distanceBased = false)
    {
        coincident = false;
        tangent = false;
        if (a is LineArcCubicBezier2D || b is LineArcCubicBezier2D)
        {
            if (a is LineArcCubicBezier2D ca && b is LineArcCubicBezier2D cb &&
                (ca == cb || ca == new LineArcCubicBezier2D(cb.End, cb.Control2, cb.Control1, cb.Start)))
            { coincident = true; return []; }
            var hits = BezierSectionCurve2D.Intersections(a, b, Tol);
            tangent = hits.Any(h => h.Tangent);
            return hits.Select(h => h.Point).ToArray();
        }
        return (a, b) switch
        {
            (LineArcLineSegment2D x, LineArcLineSegment2D y) => LineLine(x, y, ref coincident, distanceBased),
            (LineArcLineSegment2D x, LineArcCircularArc2D y) => LineCircle(x, y, ref tangent),
            (LineArcCircularArc2D x, LineArcLineSegment2D y) => LineCircle(y, x, ref tangent),
            (LineArcCircularArc2D x, LineArcCircularArc2D y) => CircleCircle(x, y, ref coincident, ref tangent),
            _ => []
        };
    }

    private static bool HasPositiveCoincidentOverlap(LineArcProfileCurve2D a, LineArcProfileCurve2D b)
    {
        // Coincidence above describes the infinite line or full circle support.
        // A contradictory material boundary exists only when the bounded source
        // domains overlap by positive length; a shared endpoint is not enough.
        if (a is LineArcLineSegment2D aLine && b is LineArcLineSegment2D bLine)
        {
            var dx = aLine.End.X - aLine.Start.X;
            var dy = aLine.End.Y - aLine.Start.Y;
            var lengthSquared = dx * dx + dy * dy;
            var t0 = ((bLine.Start.X - aLine.Start.X) * dx + (bLine.Start.Y - aLine.Start.Y) * dy) / lengthSquared;
            var t1 = ((bLine.End.X - aLine.Start.X) * dx + (bLine.End.Y - aLine.Start.Y) * dy) / lengthSquared;
            var overlap = Math.Min(1d, Math.Max(t0, t1)) - Math.Max(0d, Math.Min(t0, t1));
            return overlap * Math.Sqrt(lengthSquared) > Tol;
        }

        if (a is LineArcCircularArc2D aArc && b is LineArcCircularArc2D bArc)
        {
            var aIntervals = AngularIntervals(aArc);
            var bIntervals = AngularIntervals(bArc);
            return aIntervals.Any(ai => bIntervals.Any(bi =>
                (Math.Min(ai.End, bi.End) - Math.Max(ai.Start, bi.Start)) * aArc.Radius > Tol));
        }

        return false;
    }

    private static IReadOnlyList<(double Start, double End)> AngularIntervals(LineArcCircularArc2D arc)
    {
        const double turn = 2d * Math.PI;
        var start = arc.SweepAngleRadians >= 0d ? arc.StartAngleRadians : arc.StartAngleRadians + arc.SweepAngleRadians;
        var length = Math.Min(turn, Math.Abs(arc.SweepAngleRadians));
        start = ((start % turn) + turn) % turn;
        if (length >= turn - Tol) return [(0d, turn)];
        var end = start + length;
        return end <= turn ? [(start, end)] : [(start, turn), (0d, end - turn)];
    }

    private static IReadOnlyList<(double X, double Y)> LineLine(LineArcLineSegment2D a, LineArcLineSegment2D b, ref bool coincident, bool distanceBased)
    {
        var r = (X: a.End.X - a.Start.X, Y: a.End.Y - a.Start.Y); var s = (X: b.End.X - b.Start.X, Y: b.End.Y - b.Start.Y);
        var cross = Cross(r, s); var delta = (X: b.Start.X - a.Start.X, Y: b.Start.Y - a.Start.Y);
        if (Math.Abs(cross) <= Tol) { coincident = Math.Abs(Cross(delta, r)) <= Tol; return []; }
        var t = Cross(delta, s) / cross; var u = Cross(delta, r) / cross;
        return InLineDomain(t, r.X, r.Y, distanceBased) && InLineDomain(u, s.X, s.Y, distanceBased)
            ? [(a.Start.X + t * r.X, a.Start.Y + t * r.Y)] : [];
    }

    private static bool InLineDomain(double parameter, double dx, double dy, bool distanceBased)
    {
        var allowance = distanceBased ? Tol / double.Hypot(dx, dy) : Tol;
        return parameter >= -allowance && parameter <= 1d + allowance;
    }

    private static bool TracedTangent(ArrangementSourceCurve2D a, ArrangementSourceCurve2D b)
    {
        // Imported edges have no common authored construction. Keep all their
        // intersections for stitching and disclosure of recovered junctions.
        if (a.Operation != b.Operation || a.Profile != b.Profile || a.Loop != b.Loop ||
            a.Provenance.TracedFrom is null || b.Provenance.TracedFrom is null) return false;
        if (a.Geometry is LineArcCircularArc2D) (a, b) = (b, a);
        if (a.Geometry is not LineArcLineSegment2D line || b.Geometry is not LineArcCircularArc2D arc) return false;
        var ends = Ends(arc);
        return Joint(line.Start, line.End, ends.End) || Joint(line.End, line.Start, ends.Start);

        bool Joint((double X, double Y) p, (double X, double Y) q, (double X, double Y) endpoint)
        {
            const double join = 1e-10;
            if (Distance(p, endpoint) > join) return false;
            var length = Distance(p, q);
            var dot = (p.X - arc.Center.X) * (q.X - p.X) + (p.Y - arc.Center.Y) * (q.Y - p.Y);
            return length > Tol && Math.Abs(dot) <= join * length;
        }
    }

    private static IReadOnlyList<(double X, double Y)> LineCircle(LineArcLineSegment2D line, LineArcCircularArc2D arc, ref bool tangent)
    {
        var dx = line.End.X - line.Start.X;
        var dy = line.End.Y - line.Start.Y;
        var length = double.Hypot(dx, dy);
        if (length == 0) return [];
        var ux = dx / length;
        var uy = dy / length;
        var fx = arc.Center.X - line.Start.X;
        var fy = arc.Center.Y - line.Start.Y;
        var along = fx * ux + fy * uy;
        var distance = Math.Abs(fx * uy - fy * ux);
        var gap = arc.Radius - distance;
        // A quadratic discriminant subtracts terms proportional to the square of
        // the line length. At a rounded endpoint this can split a true tangent
        // into two intersections. Compare the perpendicular gap at roundoff scale.
        const double machineEpsilon = 2.220446049250313e-16;
        var roundoff = 16 * machineEpsilon * (Math.Abs(fx) + Math.Abs(fy) + arc.Radius);
        if (gap < -roundoff) return [];
        var isTangent = gap <= roundoff;
        var halfChord = isTangent ? 0d : Math.Sqrt(gap * (arc.Radius + distance));
        double[] values = isTangent ? [along / length] : [(along - halfChord) / length, (along + halfChord) / length];
        var result = values.Where(t => t >= -Tol && t <= 1d + Tol).Select(t => (line.Start.X + dx * t, line.Start.Y + dy * t)).Where(p => OnCurve(arc, p, out _)).ToArray();
        tangent = isTangent && result.Length > 0;
        return result;
    }

    private static IReadOnlyList<(double X, double Y)> CircleCircle(LineArcCircularArc2D a, LineArcCircularArc2D b, ref bool coincident, ref bool tangent)
    {
        var dx = b.Center.X - a.Center.X; var dy = b.Center.Y - a.Center.Y; var d = Math.Sqrt(dx * dx + dy * dy);
        if (d <= Tol) { coincident = Math.Abs(a.Radius - b.Radius) <= Tol; return []; }
        if (d > a.Radius + b.Radius + Tol || d < Math.Abs(a.Radius - b.Radius) - Tol) return [];
        var x = (a.Radius * a.Radius - b.Radius * b.Radius + d * d) / (2d * d); var h2 = a.Radius * a.Radius - x * x;
        if (h2 < -Tol) return []; var isTangent = Math.Abs(h2) <= Tol; var h = Math.Sqrt(Math.Max(0d, h2)); var px = a.Center.X + x * dx / d; var py = a.Center.Y + x * dy / d;
        (double X, double Y)[] candidates = h <= Tol ? [(px, py)] : [(px + -dy * h / d, py + dx * h / d), (px - -dy * h / d, py - dx * h / d)];
        var result = candidates.Where(p => OnCurve(a, p, out _) && OnCurve(b, p, out _)).ToArray();
        tangent = isTangent && result.Length > 0;
        return result;
    }

    private static bool OnCurve(LineArcProfileCurve2D curve, (double X, double Y) p, out double parameter, bool distanceBased = false)
    {
        switch (curve)
        {
            case LineArcLineSegment2D line:
                var dx = line.End.X - line.Start.X; var dy = line.End.Y - line.Start.Y; var length2 = dx * dx + dy * dy;
                parameter = ((p.X - line.Start.X) * dx + (p.Y - line.Start.Y) * dy) / length2;
                var projection = (line.Start.X + parameter * dx, line.Start.Y + parameter * dy);
                return InLineDomain(parameter, dx, dy, distanceBased) && Distance(projection, p) <= Tol;
            case LineArcCircularArc2D arc:
                if (Math.Abs(Distance(arc.Center, p) - arc.Radius) > Tol) { parameter = 0; return false; }
                var angle = Math.Atan2(p.Y - arc.Center.Y, p.X - arc.Center.X); parameter = ArcParameter(arc, angle);
                return parameter >= -Tol && parameter <= 1d + Tol;
            case LineArcCubicBezier2D cubic:
                return BezierSectionCurve2D.OnCurve(cubic, p, Tol, out parameter);
            default: parameter = 0; return false;
        }
    }

    /// <summary>
    /// Normalized position of <paramref name="angle"/> along the arc: 0 at its start, 1 at its end, outside [0,1]
    /// when the angle is not on the swept interval.
    /// <para>
    /// The angle comes from <c>atan2</c>, in (-pi, pi], while arc start angles are unbounded because trimming
    /// accumulates them. The difference therefore has to be wrapped in <em>both</em> directions. This used to wrap
    /// only one way per sweep sign - positive deltas were never reduced for a clockwise arc - so a clockwise arc
    /// starting at or beyond pi reported points on its own lower half as t = 4.5 and the like. Region classification
    /// then saw both sides of those fragments as the same material and dropped them, which is how a circular hole
    /// breaking out through a straight boundary produced dangling-fragment rejections. A hole wholly inside the
    /// boundary never tripped it because its circle stays a separate, counter-clockwise loop.
    /// </para>
    /// </summary>
    private static double ArcParameter(LineArcCircularArc2D arc, double angle)
    {
        const double turn = 2d * Math.PI;
        var sweep = arc.SweepAngleRadians;
        var delta = Math.IEEERemainder(angle - arc.StartAngleRadians, turn);
        // Pick the 2pi-representative nearest the swept interval: on-arc points land in [0, 1] whichever way the arc
        // runs, and off-arc points stay outside it, so callers' [0, 1] range tests keep their meaning.
        var best = delta / sweep;
        var bestDistance = double.PositiveInfinity;
        for (var k = -2; k <= 2; k++)
        {
            var candidate = (delta + k * turn) / sweep;
            var distance = candidate < 0d ? -candidate : candidate > 1d ? candidate - 1d : 0d;
            if (distance < bestDistance) { bestDistance = distance; best = candidate; }
        }
        return best;
    }
    private static LineArcProfileCurve2D Trim(LineArcProfileCurve2D curve, double from, double to) => curve switch
    {
        LineArcLineSegment2D line => new LineArcLineSegment2D(At(line, from), At(line, to)),
        LineArcCircularArc2D arc => new LineArcCircularArc2D(arc.Center, arc.Radius, arc.StartAngleRadians + arc.SweepAngleRadians * from, arc.SweepAngleRadians * (to - from)),
        LineArcCubicBezier2D cubic => BezierSectionCurve2D.Trim(cubic, from, to),
        _ => throw new NotSupportedException("Profile arrangements require bounded line or circular-arc source curves.")
    };
    private static LineArcProfileCurve2D Reverse(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => new LineArcLineSegment2D(line.End, line.Start),
        LineArcCircularArc2D arc => new LineArcCircularArc2D(arc.Center, arc.Radius, arc.StartAngleRadians + arc.SweepAngleRadians, -arc.SweepAngleRadians),
        LineArcCubicBezier2D cubic => new LineArcCubicBezier2D(cubic.End, cubic.Control2, cubic.Control1, cubic.Start),
        _ => throw new NotSupportedException()
    };
    private static (double X, double Y) At(LineArcProfileCurve2D curve, double parameter) => curve switch
    {
        LineArcLineSegment2D line => (line.Start.X + (line.End.X - line.Start.X) * parameter, line.Start.Y + (line.End.Y - line.Start.Y) * parameter),
        LineArcCircularArc2D arc => (arc.Center.X + arc.Radius * Math.Cos(arc.StartAngleRadians + arc.SweepAngleRadians * parameter), arc.Center.Y + arc.Radius * Math.Sin(arc.StartAngleRadians + arc.SweepAngleRadians * parameter)),
        LineArcCubicBezier2D cubic => BezierSectionCurve2D.At(cubic, parameter),
        _ => throw new NotSupportedException()
    };
    private static (double X, double Y) Tangent(LineArcProfileCurve2D curve, double parameter) => curve switch
    {
        LineArcLineSegment2D line => (line.End.X - line.Start.X, line.End.Y - line.Start.Y),
        LineArcCircularArc2D arc => (-arc.Radius * Math.Sin(arc.StartAngleRadians + arc.SweepAngleRadians * parameter) * Math.Sign(arc.SweepAngleRadians), arc.Radius * Math.Cos(arc.StartAngleRadians + arc.SweepAngleRadians * parameter) * Math.Sign(arc.SweepAngleRadians)),
        LineArcCubicBezier2D cubic => BezierSectionCurve2D.Tangent(cubic, parameter),
        _ => throw new NotSupportedException()
    };
    private static ((double X, double Y) Start, (double X, double Y) End) Ends(LineArcProfileCurve2D curve) => (At(curve, 0d), At(curve, 1d));
    private static double SignedAreaContribution(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => line.Start.X * line.End.Y - line.End.X * line.Start.Y,
        LineArcCircularArc2D arc => ArcArea(arc),
        LineArcCubicBezier2D cubic => BezierSectionCurve2D.SignedDoubleArea(cubic),
        _ => 0d
    };
    private static double ArcArea(LineArcCircularArc2D arc) { var a = arc.StartAngleRadians; var b = a + arc.SweepAngleRadians; return arc.Center.X * arc.Radius * (Math.Sin(b) - Math.Sin(a)) - arc.Center.Y * arc.Radius * (Math.Cos(b) - Math.Cos(a)) + arc.Radius * arc.Radius * (b - a); }
    private static double Length(LineArcProfileCurve2D curve) => curve switch { LineArcLineSegment2D line => Distance(line.Start, line.End), LineArcCircularArc2D arc => Math.Abs(arc.Radius * arc.SweepAngleRadians), LineArcCubicBezier2D cubic => Enumerable.Range(0, 32).Sum(i => { var t=(i+.5d)/32d;var d=BezierSectionCurve2D.Tangent(cubic,t);return Math.Sqrt(d.X*d.X+d.Y*d.Y)/32d; }), _ => 0d };
    /// <summary>A box holding the whole curve: an arc's is its circle's.</summary>
    private static (double MinX, double MinY, double MaxX, double MaxY) CurveBox(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => (Math.Min(line.Start.X, line.End.X), Math.Min(line.Start.Y, line.End.Y), Math.Max(line.Start.X, line.End.X), Math.Max(line.Start.Y, line.End.Y)),
        LineArcCircularArc2D arc => (arc.Center.X - arc.Radius, arc.Center.Y - arc.Radius, arc.Center.X + arc.Radius, arc.Center.Y + arc.Radius),
        LineArcFullCircle2D circle => (circle.Center.X - circle.Radius, circle.Center.Y - circle.Radius, circle.Center.X + circle.Radius, circle.Center.Y + circle.Radius),
        LineArcCubicBezier2D cubic => (Math.Min(Math.Min(cubic.Start.X, cubic.End.X), Math.Min(cubic.Control1.X, cubic.Control2.X)),
            Math.Min(Math.Min(cubic.Start.Y, cubic.End.Y), Math.Min(cubic.Control1.Y, cubic.Control2.Y)),
            Math.Max(Math.Max(cubic.Start.X, cubic.End.X), Math.Max(cubic.Control1.X, cubic.Control2.X)),
            Math.Max(Math.Max(cubic.Start.Y, cubic.End.Y), Math.Max(cubic.Control1.Y, cubic.Control2.Y))),
        _ => (double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity),
    };

    private static ArrangementPointLocation PointInLoop(LoopIndex index, (double X, double Y) point, bool distanceBased)
    {
        var curves = index.Curves;
        if (curves.Length == 1 && curves[0] is LineArcFullCircle2D circle)
        {
            var radialDistance = Distance(circle.Center, point) - circle.Radius;
            return Math.Abs(radialDistance) <= Tol ? ArrangementPointLocation.OnBoundary
                : radialDistance < 0 ? ArrangementPointLocation.Inside : ArrangementPointLocation.Outside;
        }
        if (index.Excludes(point)) return ArrangementPointLocation.Outside;
        foreach (var curve in curves)
            if (OnCurve(curve, point, out _, distanceBased)) return ArrangementPointLocation.OnBoundary;
        // Shared arc/line endpoints can differ by roundoff. Choose a nearby ray
        // away from endpoint Y values only for mixed analytic loops, after the
        // boundary test. The shift stays below the classification tolerance.
        if (index.HasArc)
            foreach (var y in index.EndYs)
                if (Math.Abs(y - point.Y) <= Tol) { point = (point.X, point.Y + Tol / 4); break; }
        // A horizontal ray to +X; half-open endpoint ownership avoids ray-through-vertex double counting.
        var crossings = 0;
        foreach (var curve in curves)
        {
            if (curve is LineArcLineSegment2D line) crossings += RayLine(point, line);
            else if (curve is LineArcCircularArc2D arc) crossings += RayArc(point, arc);
            else if (curve is LineArcCubicBezier2D cubic) crossings += BezierSectionCurve2D.RayCrossings(cubic, point, Tol);
        }
        return crossings % 2 == 1 ? ArrangementPointLocation.Inside : ArrangementPointLocation.Outside;
    }
    private static int RayLine((double X, double Y) p, LineArcLineSegment2D line)
    {
        var a = line.Start; var b = line.End;
        if ((a.Y > p.Y) == (b.Y > p.Y)) return 0;
        var x = a.X + (p.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
        return x > p.X + Tol ? 1 : 0;
    }
    private static int RayArc((double X, double Y) p, LineArcCircularArc2D arc)
    {
        // The endpoint nudge above is smaller than Tol. A near-tangent ray
        // can still cross just one branch of a trimmed arc.
        var ordinate = Math.Abs(p.Y - arc.Center.Y);
        if (ordinate >= arc.Radius) return 0;
        var dx = Math.Sqrt((arc.Radius - ordinate) * (arc.Radius + ordinate));
        var count = 0;
        for (var side = -1; side <= 1; side += 2)
        {
            var x = arc.Center.X + side * dx;
            if (x <= p.X + Tol || !OnCurve(arc, (x, p.Y), out var t)) continue;
            // Match RayLine's half-open Y ownership. Always excluding the start
            // and including the end miscounts a ray through an arc/line junction.
            var rising = arc.SweepAngleRadians * (x - arc.Center.X);
            if (t <= 1e-12 ? rising > 0 : t >= 1d - 1e-12 ? rising < 0 : true) count++;
        }
        return count;
    }
    private static string GeometryKey(LineArcProfileCurve2D curve)
    {
        var (a, b) = Ends(curve); return curve switch
        {
            LineArcLineSegment2D => $"L:{VertexKey(a)}:{VertexKey(b)}",
            LineArcCircularArc2D arc => $"A:{VertexKey(arc.Center)}:{arc.Radius:R}:{a.X:R}:{a.Y:R}:{b.X:R}:{b.Y:R}:{Math.Sign(arc.SweepAngleRadians)}",
            LineArcCubicBezier2D cubic => $"B:{VertexKey(cubic.Start)}:{VertexKey(cubic.Control1)}:{VertexKey(cubic.Control2)}:{VertexKey(cubic.End)}",
            _ => throw new NotSupportedException()
        };
    }
    private static string UndirectedGeometryKey(LineArcProfileCurve2D curve)
    {
        var (a, b) = Ends(curve); var ka = VertexKey(a); var kb = VertexKey(b);
        var reversed=string.CompareOrdinal(ka,kb)>0;
        if (reversed) (ka, kb) = (kb, ka);
        return curve switch
        {
            LineArcLineSegment2D => $"L:{ka}:{kb}",
            // Two complementary spans can share both endpoints and the support
            // circle. Preserve the side of the chord under traversal reversal.
            LineArcCircularArc2D arc => $"A:{VertexKey(arc.Center)}:{Math.Round(arc.Radius / Tol):F0}:{ka}:{kb}:{(reversed?-1:1)*Math.Sign(arc.SweepAngleRadians)}",
            LineArcCubicBezier2D cubic => $"B:{ka}:{kb}:{(string.CompareOrdinal(VertexKey(cubic.Start),VertexKey(cubic.End))<=0 ? VertexKey(cubic.Control1)+":"+VertexKey(cubic.Control2) : VertexKey(cubic.Control2)+":"+VertexKey(cubic.Control1))}",
            _ => throw new NotSupportedException()
        };
    }
    private static bool SameDirection(LineArcProfileCurve2D a, LineArcProfileCurve2D b)
    {
        var (as_, ae) = Ends(a); var (bs, be) = Ends(b);
        return VertexKey(as_) == VertexKey(bs) && VertexKey(ae) == VertexKey(be)
            && (a, b) switch
            {
                (LineArcLineSegment2D, LineArcLineSegment2D) => true,
                (LineArcCircularArc2D aa, LineArcCircularArc2D bb) => Math.Sign(aa.SweepAngleRadians) == Math.Sign(bb.SweepAngleRadians),
                (LineArcCubicBezier2D aa, LineArcCubicBezier2D bb) => VertexKey(aa.Control1)==VertexKey(bb.Control1) && VertexKey(aa.Control2)==VertexKey(bb.Control2),
                _ => false
            };
    }
    /// <summary>Renders a <see cref="VertexKey"/> back into model coordinates for people reading a diagnostic.</summary>
    private static string VertexMillimetres(string key, double workspaceScale)
    {
        var parts = key.Split(',');
        return parts.Length == 2 && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
            && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y)
            ? $"({x * VertexTol / workspaceScale:0.###########}, {y * VertexTol / workspaceScale:0.###########})" : key;
    }

    private static string VertexKey((double X, double Y) p)
    {
        // IEEE-754 preserves the sign of zero and the fixed-point formatter renders
        // it as "-0".  That is a numeric no-op but a different graph key from "0",
        // which used to split one exact vertex into two nodes when symmetric Sheet
        // Metal relief operations approached an axis from opposite sides.
        static double Bucket(double value)
        {
            var rounded = Math.Round(value / VertexTol);
            return rounded == 0d ? 0d : rounded;
        }
        return $"{Bucket(p.X):F0},{Bucket(p.Y):F0}";
    }
    private static double Cross((double X, double Y) a, (double X, double Y) b) => a.X * b.Y - a.Y * b.X;
    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}

public enum ArrangementPointLocation { Outside, Inside, OnBoundary, AmbiguousWithinTolerance }
