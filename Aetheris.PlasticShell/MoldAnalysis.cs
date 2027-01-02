using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.PlasticShell;

/// <summary>
/// Single-direction moldability of a built part against its declared pull.
/// <list type="bullet">
/// <item>Side and draft come from each face's outward normals against the pull: exact for planes, and for cylinders
/// and cones whose axis is the pull; otherwise the extremes over the face's display mesh.</item>
/// <item>A face is an undercut where steel cannot leave it along its side's pull: rays from its mesh samples along
/// +pull (or −pull) that hit the part. Faces parallel to the pull take whichever direction is free, and the parting
/// plane's side when both are.</item>
/// <item>The parting line is every edge between a face of the +pull half and one of the −pull half.</item>
/// </list>
/// </summary>
public static class MoldAnalysis
{
    private const double ParallelTolerance = 1.75e-4; // sin(0.01°): a face this close to the pull is vertical
    private const int MaximumSamplesPerFace = 64;

    public static MoldReport? Analyze(BrepBody body, MoldIntent intent, List<MoldDiagnostic> diagnostics) => Analyze(body, intent, diagnostics, out _);

    /// <param name="formedBy">Faces whose half is fixed (the pieces of faces cut at the parting plane): +1 the +pull half,
    /// −1 the other. Each is released along its half's pull.</param>
    internal static MoldReport? Analyze(BrepBody body, MoldIntent intent, List<MoldDiagnostic> diagnostics, out MoldInserts.Result? inserts,
        IReadOnlyDictionary<int, int>? formedBy = null)
    {
        inserts = null;
        // Rays start a few chord tolerances off the surface: neighbouring faces' meshes may sample a shared curved edge
        // differently, and their chords overhang each other by up to that much. A step smaller than this offset is
        // below what the check can see.
        var scale = BodyDiagonal(body);
        var chord = double.Clamp(scale / 4000d, 0.002d, 0.05d);
        var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.Default with { ChordTolerance = chord, AngularToleranceRadians = double.Pi / 36d, MaximumSegments = 1024 });
        if (!mesh.IsSuccess)
        {
            diagnostics.Add(new(MoldDiagnosticCodes.PartBuildFailed, PlasticDiagnosticSeverity.Error, "The part could not be meshed for the pull analysis.", intent.PartName));
            return null;
        }
        var patches = mesh.Value.FacePatches.Where(p => p.TriangleIndices.Count > 0).ToArray();
        var pull = intent.Pull.ToVector();
        var (min, max) = Bounds(patches);
        var size = (max - min).Length;
        var eps = 3d * chord;

        // Display normals point out of the material; a mesh whose enclosed volume comes out negative is flipped.
        var orientation = SignedVolume(patches) < 0 ? -1d : 1d;
        var rays = new RayGrid(patches, pull);

        var cosmetic = new HashSet<int>();
        foreach (var selector in intent.Cosmetic.Where(IsAxisSelector))
        {
            var faces = AxisFaces(body, selector);
            if (faces.Count == 0) diagnostics.Add(new(MoldDiagnosticCodes.SelectorUnresolved, PlasticDiagnosticSeverity.Error, $"{selector} resolves to no planar face of the part: the part's extreme in that direction is not planar.", intent.MoldName));
            cosmetic.UnionWith(faces.Select(f => f.Value));
        }
        var textured = new HashSet<int>();
        foreach (var selector in (intent.Texture?.Selectors ?? []).Where(IsAxisSelector))
        {
            var faces = AxisFaces(body, selector);
            if (faces.Count == 0) diagnostics.Add(new(MoldDiagnosticCodes.SelectorUnresolved, PlasticDiagnosticSeverity.Error, $"texture {selector} resolves to no planar face of the part.", intent.MoldName));
            textured.UnionWith(faces.Select(f => f.Value));
        }

        double? partingHeight = null;
        if (intent.Parting is { } parting)
        {
            if (double.IsNaN(parting.Origin.X))
            {
                var faces = AxisFaces(body, parting.Source);
                var planes = faces.Select(f => body.TryGetFaceSurfaceGeometry(f, out var s) ? s?.Plane : null).OfType<Aetheris.Kernel.Core.Geometry.Surfaces.PlaneSurface>().ToArray();
                if (planes.Length == 0) diagnostics.Add(new(MoldDiagnosticCodes.SelectorUnresolved, PlasticDiagnosticSeverity.Error, $"parting at {parting.Source} resolves to no planar face of the part.", intent.MoldName));
                else if (double.Abs(double.Abs(planes[0].Normal.ToVector().Dot(pull)) - 1d) > 1e-9)
                    diagnostics.Add(new(MoldDiagnosticCodes.PartingInvalid, PlasticDiagnosticSeverity.Error, $"parting at {parting.Source}: that face is not perpendicular to the pull, so a plane through it cannot be the parting plane.", intent.MoldName));
                else partingHeight = (planes[0].Origin - Point3D.Origin).Dot(pull);
            }
            else partingHeight = (parting.Origin - Point3D.Origin).Dot(pull);
        }
        if (diagnostics.Any(d => d.Severity == PlasticDiagnosticSeverity.Error)) return null;

        var evidence = new List<MoldFaceEvidence>();
        var sideOf = new Dictionary<int, MoldFaceSide>();
        var ambiguousWalls = new HashSet<int>();
        var samplesOf = new Dictionary<int, (Point3D Start, Vector3D Normal)[]>();
        var trianglesOf = new Dictionary<int, (Point3D Centroid, Vector3D Normal, double Area)[]>();
        var surfaceOf = new Dictionary<int, (SurfaceGeometry? Surface, bool Aligned)>();
        foreach (var patch in patches)
        {
            var face = patch.FaceId.Value;
            body.TryGetFaceSurfaceGeometry(patch.FaceId, out var surface);
            var aligned = body.Bindings.TryGetFaceBinding(patch.FaceId, out var binding) && binding.Orientation.IsAlignedWithSurface;
            surfaceOf[face] = (surface, aligned);
            var normals = patch.Normals.Select(n => n * orientation).ToArray();
            var (dMin, dMax, strength) = Against(surface, aligned, normals, pull);
            var fixedHalf = formedBy is not null && formedBy.TryGetValue(face, out var half) ? half : 0;
            var side = fixedHalf > 0 ? MoldFaceSide.Positive : fixedHalf < 0 ? MoldFaceSide.Negative
                : dMin >= -ParallelTolerance && dMax <= ParallelTolerance ? MoldFaceSide.Vertical
                : dMin >= -ParallelTolerance ? MoldFaceSide.Positive
                : dMax <= ParallelTolerance ? MoldFaceSide.Negative
                : MoldFaceSide.Straddling;
            var draft = side switch
            {
                MoldFaceSide.Positive => double.Asin(double.Clamp(dMin, 0d, 1d)),
                MoldFaceSide.Negative => double.Asin(double.Clamp(-dMax, 0d, 1d)),
                _ => 0d,
            } * 180d / double.Pi;
            var required = intent.Policy.MinimumDraftDegrees + (textured.Contains(face) ? intent.Policy.TextureDraftDegreesPerMillimetre * intent.Texture!.Depth : 0d);

            // Release: rays from the face's mesh samples along its half's pull must leave the part.
            var triangles = Triangles(patch, orientation);
            var stride = int.Max(1, triangles.Length / MaximumSamplesPerFace);
            var samples = new List<(Point3D, Vector3D)>();
            var blocked = 0; var freePositive = 0; var freeNegative = 0;
            for (var t = 0; t < triangles.Length; t += stride)
            {
                var (centroid, normal, _) = triangles[t];
                var start = centroid + normal * eps;
                samples.Add((start, normal));
                var d = normal.Dot(pull);
                if (fixedHalf != 0)
                {
                    // Formed by a fixed half: the steel leaves along that half's pull, and cannot if it faces against it.
                    if (d * fixedHalf < -ParallelTolerance || rays.Hits(start, pull * fixedHalf, eps)) blocked++;
                }
                else if (double.Abs(d) <= ParallelTolerance)
                {
                    var up = !rays.Hits(start, pull, eps); var down = !rays.Hits(start, -pull, eps);
                    if (up) freePositive++;
                    if (down) freeNegative++;
                    if (!up && !down) blocked++;
                }
                else if (rays.Hits(start, pull * double.Sign(d), eps)) blocked++;
            }
            samplesOf[face] = samples.ToArray();
            trianglesOf[face] = triangles;
            var area = triangles.Sum(x => x.Area);
            var representative = triangles.Length == 0 ? Point3D.Origin : Weighted(triangles);
            if (side == MoldFaceSide.Vertical)
            {
                // A wall parallel to the pull goes with the half it can leave towards; when both are open, with the
                // half on its side of the parting plane.
                var height = (representative - Point3D.Origin).Dot(pull);
                sideOf[face] = freePositive > 0 && freeNegative == 0 ? MoldFaceSide.Positive
                    : freeNegative > 0 && freePositive == 0 ? MoldFaceSide.Negative
                    : partingHeight is { } h ? (height > h ? MoldFaceSide.Positive : MoldFaceSide.Negative)
                    : MoldFaceSide.Vertical;
                if (freePositive > 0 && freeNegative > 0) ambiguousWalls.Add(face);
            }
            else sideOf[face] = side;

            evidence.Add(new(face, surface?.Kind.ToString() ?? "Unknown", side, draft, required, draft + 1e-9 >= required,
                samples.Count == 0 ? 0d : (double)blocked / samples.Count, samples.Count, cosmetic.Contains(face), representative, area, strength,
                SilhouetteHeight: side == MoldFaceSide.Straddling ? Silhouette(surface, samplesOf[face], pull) : null));
        }

        // side(+pull) and side(-pull) name the faces a half forms, known only now.
        HashSet<int> Side(IEnumerable<string> selectors) => selectors.Where(x => !IsAxisSelector(x))
            .SelectMany(x => sideOf.Where(p => p.Value == (x.Contains('+') ? MoldFaceSide.Positive : MoldFaceSide.Negative)).Select(p => p.Key)).ToHashSet();
        cosmetic.UnionWith(Side(intent.Cosmetic));
        textured.UnionWith(Side(intent.Texture?.Selectors ?? []));
        // Ribs and standoffs: their faces take the rib draft and their own section rules, not the wall's.
        var sampledInterior = InteriorFaces(intent.Interior ?? [], trianglesOf, eps);
        var interiorOf = intent.ComposeFaceOrigins is { } origins
            ? MoldFaceProvenance.Interior(origins, intent.Interior ?? []) : sampledInterior;
        var provenance = MoldFaceProvenance.Report(intent.ComposeFaceOrigins, interiorOf, sampledInterior, intent.Interior is { Count: > 0 });
        if (formedBy is null && provenance is { SampledDisagreements.Count: > 0 })
            diagnostics.Add(new(MoldDiagnosticCodes.InteriorProvenanceDisagreement, PlasticDiagnosticSeverity.Warning,
                $"Compose ownership differs from the footprint sample on {provenance.SampledDisagreements.Count} face(s). The report lists both owners.", intent.PartName));
        evidence = evidence.Select(f =>
        {
            var required = interiorOf.ContainsKey(f.FaceId) ? intent.Policy.MinimumRibDraftDegrees
                : intent.Policy.MinimumDraftDegrees + (textured.Contains(f.FaceId) ? intent.Policy.TextureDraftDegreesPerMillimetre * intent.Texture!.Depth : 0d);
            return f with { RequiredDraftDegrees = required, DraftSatisfied = f.MinimumDraftDegrees + 1e-9 >= required, Cosmetic = cosmetic.Contains(f.FaceId) };
        }).ToList();

        var faceOfLoop = body.Topology.Faces.SelectMany(f => f.LoopIds.Select(l => (Loop: l, Face: f.Id.Value))).ToDictionary(x => x.Loop, x => x.Face);
        var edgeFaces = body.Topology.Coedges.GroupBy(c => c.EdgeId).ToDictionary(g => g.Key, g => g.Select(c => faceOfLoop[c.LoopId]).Distinct().ToArray());

        // Undercuts, grouped where they touch; each group is formed by a declared action that can withdraw from it, or
        // reported with the directions across the pull that would release it.
        var grids = new Dictionary<string, RayGrid> { [Key(pull)] = rays };
        RayGrid Grid(Vector3D direction) => grids.TryGetValue(Key(direction), out var grid) ? grid : grids[Key(direction)] = new RayGrid(patches, direction);
        bool Releases(IEnumerable<int> faces, Vector3D direction) => faces.All(face => samplesOf[face].All(sample =>
            sample.Normal.Dot(direction) >= -ParallelTolerance && !Grid(direction).Hits(sample.Start, direction, eps)));
        var undercutFaces = evidence.Where(f => f.UndercutFraction > 0).Select(f => f.FaceId).ToHashSet();
        var neighbours = undercutFaces.ToDictionary(f => f, _ => new HashSet<int>());
        foreach (var faces in edgeFaces.Values.Where(v => v.Length == 2 && undercutFaces.Contains(v[0]) && undercutFaces.Contains(v[1])))
        { neighbours[faces[0]].Add(faces[1]); neighbours[faces[1]].Add(faces[0]); }
        var helper = double.Abs(pull.X) < 0.9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
        var across = pull.Cross(helper); across /= across.Length;
        var across2 = pull.Cross(across); across2 /= across2.Length;
        Vector3D[] candidates = [across, -across, across2, -across2];
        var actions = intent.Actions ?? [];
        var groups = new List<MoldUndercutGroup>();
        var actionOf = new Dictionary<int, string>();
        var unseen = undercutFaces.Order().ToList();
        while (unseen.Count > 0)
        {
            var group = new List<int>(); var queue = new Queue<int>([unseen[0]]); unseen.RemoveAt(0);
            while (queue.TryDequeue(out var face)) { group.Add(face); foreach (var next in neighbours[face]) if (unseen.Remove(next)) queue.Enqueue(next); }
            group.Sort();
            var members = evidence.Where(f => group.Contains(f.FaceId)).ToArray();
            var total = members.Sum(f => f.Area);
            var centre = Point3D.Origin + members.Aggregate(Vector3D.Zero, (acc, f) => acc + (f.Representative - Point3D.Origin) * f.Area) / double.Max(total, 1e-300);
            var releasing = actions.Where(a => Releases(group, a.Pull.ToVector())).OrderBy(a => a.Near is { } near ? (near - centre).Length : double.PositiveInfinity).ToArray();
            var action = releasing.FirstOrDefault()?.Name;
            if (action is not null) foreach (var face in group) actionOf[face] = action;
            groups.Add(new(group, centre, action, candidates.Where(c => Releases(group, c)).Select(Name).ToArray()));
        }
        var actionEvidence = new List<MoldActionEvidence>();
        foreach (var action in actions)
        {
            var faces = actionOf.Where(p => p.Value == action.Name).Select(p => p.Key).Order().ToArray();
            if (faces.Length == 0)
            {
                diagnostics.Add(new(MoldDiagnosticCodes.ActionReleasesNothing, PlasticDiagnosticSeverity.Error,
                    $"Action {action.Name} along {Name(action.Pull.ToVector())} releases none of the part's undercuts"
                    + (groups.Count == 0 ? ": the part has none." : ": " + string.Join("; ", groups.Select(g => $"faces {string.Join(", ", g.FaceIds)} near {Format(g.Representative)} release along {(g.ReleasingDirections.Count == 0 ? "no direction across the pull" : string.Join(" or ", g.ReleasingDirections))}")) + "."),
                    intent.MoldName));
                continue;
            }
            // An action's faces are drafted against its own pull.
            var direction = action.Pull.ToVector();
            var minimum = faces.Min(face => Against(surfaceOf[face].Surface, surfaceOf[face].Aligned, samplesOf[face].Select(x => x.Normal).ToArray(), direction).Min);
            var draft = double.Asin(double.Clamp(minimum, 0d, 1d)) * 180d / double.Pi;
            actionEvidence.Add(new(action.Name, action.Pull, faces, draft, intent.Policy.MinimumDraftDegrees, draft + 1e-9 >= intent.Policy.MinimumDraftDegrees));
        }
        evidence = evidence.Select(f => actionOf.TryGetValue(f.FaceId, out var name) ? f with { Action = name } : f).ToList();
        foreach (var face in actionOf.Keys) sideOf.Remove(face);

        // A straddling face that releases splits along its silhouette, where the parting line crosses it.
        var splits = evidence.Where(f => f.Side == MoldFaceSide.Straddling && f.Action is null && f.UndercutFraction == 0 && f.SilhouetteHeight is not null).ToArray();
        bool OnPlane(double h) => partingHeight is not { } ph || double.Abs(h - ph) <= 1e-6 * size + 1e-6;

        // Parting line: edges between the two halves, in closed loops.
        var polylines = mesh.Value.EdgePolylines.ToDictionary(e => e.EdgeId);
        EdgeId[] FindPartingEdges(Func<int, MoldFaceSide> halfOf) =>
            edgeFaces.Where(e => e.Value.Length == 2
                && halfOf(e.Value[0]) is var a && halfOf(e.Value[1]) is var b
                && ((a == MoldFaceSide.Positive && b == MoldFaceSide.Negative) || (a == MoldFaceSide.Negative && b == MoldFaceSide.Positive)))
            .Select(e => e.Key).OrderBy(e => e.Value).ToArray();

        double Height(Point3D p) => (p - Point3D.Origin).Dot(pull);
        var planeTolerance = 1e-6 * size + 1e-6;
        List<MoldPartingLoop> FindLoops(EdgeId[] edges, bool useDeclaredPlane)
        {
            var result = new List<MoldPartingLoop>();
            foreach (var chain in Chains(body, edges))
            {
                var points = useDeclaredPlane
                    ? chain.SelectMany(e => polylines.TryGetValue(e, out var line) ? line.Points : []).ToArray()
                    : WalkLoop(chain).ToArray();
                if (points.Length == 0) continue;
                var (lo, hi) = (points.Min(Height), points.Max(Height));
                var flat = hi - lo <= planeTolerance;
                var kind = !flat ? MoldPartingLoopKind.Stepped
                    : useDeclaredPlane && partingHeight is not null && OnPlane(lo) ? MoldPartingLoopKind.Parting
                    : (useDeclaredPlane ? EnclosesOpening(points, pull, across, across2, rays, eps) : IsThroughOpening(points, lo))
                        ? MoldPartingLoopKind.ShutOff
                    : !useDeclaredPlane || partingHeight is null ? MoldPartingLoopKind.Parting
                    : MoldPartingLoopKind.Stepped;
                result.Add(new(chain.Select(e => e.Value).ToArray(), lo, hi, kind));
            }
            return result;
        }

        IEnumerable<Point3D> WalkLoop(IReadOnlyList<EdgeId> chain)
        {
            var current = body.Topology.GetEdge(chain[0]).StartVertexId;
            foreach (var id in chain)
            {
                var edge = body.Topology.GetEdge(id);
                var forward = edge.StartVertexId == current;
                current = forward ? edge.EndVertexId : edge.StartVertexId;
                if (!polylines.TryGetValue(id, out var line)) continue;
                foreach (var p in forward ? line.Points : line.Points.Reverse()) yield return p;
            }
        }

        // A blind cavity may look open at its rim, but its outer silhouette still needs a parting plane.
        // Sample the projected interior away from the centroid so a central bore does not mask the outline.
        bool IsThroughOpening(IReadOnlyList<Point3D> points, double height)
        {
            var plane = points.Select(p => ((p - Point3D.Origin).Dot(across), (p - Point3D.Origin).Dot(across2))).ToArray();
            var (x, y) = (plane.Average(p => p.Item1), plane.Average(p => p.Item2));
            var probes = MoldSuggestions.Evenly(plane, 12).Select(p => (.75 * p.Item1 + .25 * x, .75 * p.Item2 + .25 * y))
                .Prepend((x, y)).Where(p => Inside(plane, p)).ToArray();
            return probes.Length > 0 && probes.All(p =>
            {
                var at = Point3D.Origin + across * p.Item1 + across2 * p.Item2 + pull * height;
                return !rays.Hits(at, pull, eps) && !rays.Hits(at, -pull, eps);
            });
        }

        MoldFaceSide HalfOf(int f) => sideOf.GetValueOrDefault(f, MoldFaceSide.Vertical);
        var partingEdges = FindPartingEdges(HalfOf);
        var loops = FindLoops(partingEdges, useDeclaredPlane: true);
        // Without a declared plane, one flat loop is the parting line and the others must be shut-offs.
        if (partingHeight is null && loops.Count(l => l.Kind == MoldPartingLoopKind.Parting) > 1)
        {
            var heights = loops.Where(l => l.Kind == MoldPartingLoopKind.Parting).Select(l => l.MinimumHeight).ToArray();
            if (heights.Max() - heights.Min() > 1e-6 * size + 1e-6)
                loops = loops.Select(l => l.Kind == MoldPartingLoopKind.Parting && double.Abs(l.MinimumHeight - heights[0]) > 1e-6 * size + 1e-6 ? l with { Kind = MoldPartingLoopKind.Stepped } : l).ToList();
        }
        var lineHeights = loops.Where(l => l.Kind != MoldPartingLoopKind.ShutOff).SelectMany(l => new[] { l.MinimumHeight, l.MaximumHeight })
            .Concat(splits.Select(f => f.SilhouetteHeight!.Value)).ToArray();
        var (hMin, hMax) = lineHeights.Length == 0 ? (double.NaN, double.NaN) : (lineHeights.Min(), lineHeights.Max());
        var onPlane = loops.All(l => l.Kind != MoldPartingLoopKind.Stepped) && splits.All(f => OnPlane(f.SilhouetteHeight!.Value));
        var cosmeticTouched = partingEdges.SelectMany(e => edgeFaces[e]).Where(cosmetic.Contains).Distinct().Order().ToArray();
        var partingLine = new MoldPartingLineEvidence(partingEdges.Select(e => e.Value).ToArray(), hMin, hMax, onPlane, cosmeticTouched, loops);

        // Wall thickness: from each sample straight into the material to the far side.
        // Inside corners: edges where two faces meet at an angle, with the material on the outside of the turn.
        var (corners, smooth) = InsideCorners(body, mesh.Value.EdgePolylines, edgeFaces, trianglesOf,
            patches.ToDictionary(p => p.FaceId.Value), surfaceOf, orientation, rays, pull, chord);
        var walls = WallThickness(body, patches, evidence, samplesOf, surfaceOf, smooth, eps);
        evidence = evidence.Select(f => walls.TryGetValue(f.FaceId, out var w) ? f with { MinimumWall = w.Min, MaximumWall = w.Max, WallStrength = w.Strength } : f).ToList();
        var measurements = Measure(evidence, corners, groups, actionOf.Count, body, surfaceOf, interiorOf.Keys.ToHashSet());
        var (interior, interiorFindings) = Interior(intent, interiorOf, measurements.NominalWall);
        measurements = measurements with
        {
            RibRatio = interior.Where(i => i.Kind == "Rib").Select(i => (double?)i.ThicknessRatio).Max(),
            BossWallRatio = interior.Where(i => i.Kind == "Standoff").Select(i => (double?)i.ThicknessRatio).Max(),
        };

        // Tool layout: gates and ejector pins against the halves, then the fill from the gates.
        var faceMesh = new BrepMeshRays(patches);
        var partingPolylines = partingEdges.Where(polylines.ContainsKey).Select(e => polylines[e].Points.ToArray()).ToArray();
        var silhouetteOf = splits.ToDictionary(f => f.FaceId, f => f.SilhouetteHeight!.Value);
        var (gateEvidence, ejectorEvidence, layoutFindings) = CheckLayout(intent);
        var wallOfFace = evidence.ToDictionary(f => f.FaceId, f => f.MinimumWall);
        var fallbackWall = measurements.NominalWall > 0 ? measurements.NominalWall : size;
        var thinnest = measurements.MinimumWall > 0 ? double.Min(measurements.MinimumWall, fallbackWall) : fallbackWall;
        MoldFlow.Grid? fillGrid = null;
        // The cut part's second review (for the inserts) does not fill again.
        var activeGates = gateEvidence.Where(g => g.Problem is null).ToArray();
        var flow = formedBy is null ? Fill(activeGates) : null;

        MoldLayout.Review CheckLayout(MoldIntent request) =>
            MoldLayout.Check(request, faceMesh, orientation, pull, HalfOf, cosmetic, actionOf, partingPolylines,
                (face, p) => silhouetteOf.TryGetValue(face, out var h) ? double.Abs(Height(p) - h) : null, chord);

        MoldFlowEvidence? Fill(IReadOnlyList<MoldGateEvidence> gates)
        {
            if (gates.Count == 0) return null;
            fillGrid ??= MoldFlow.Sample(faceMesh, min, max, thinnest, f => wallOfFace.GetValueOrDefault(f) ?? fallbackWall);
            return MoldFlow.Fill(faceMesh, fillGrid, gates.Select(g => (g.Name, g.At)).ToArray(), cosmetic);
        }

        List<MoldPartingLoop>? naturalLoops = null;
        IReadOnlyList<MoldPartingLoop> NaturalLoops() => naturalLoops ??= FindLoops(FindPartingEdges(f =>
            ambiguousWalls.Contains(f) || actionOf.ContainsKey(f) ? MoldFaceSide.Vertical : HalfOf(f)), useDeclaredPlane: false);

        IReadOnlyList<MoldSuggestionEvidence>? suggestions = null;
        if (formedBy is null && intent.Suggest is { Count: > 0 } requested)
        {
            var gate = requested.Contains(MoldSuggestionKind.Gate)
                ? MoldSuggestions.Gate(intent, faceMesh, pull, evidence, GateRim(), measurements.NominalWall, size, chord, CheckLayout,
                    gates => gates.SequenceEqual(activeGates) ? flow : Fill(gates))
                : null;
            suggestions = requested.Select(kind => kind switch
            {
                MoldSuggestionKind.Gate => gate!,
                MoldSuggestionKind.Ejector => MoldSuggestions.Ejector(intent, faceMesh, pull, size, evidence, trianglesOf, ProjectedCentroid(), gate, CheckLayout),
                MoldSuggestionKind.Parting => MoldSuggestions.Parting(pull, NaturalLoops(), SilhouetteHeights(), partingHeight, planeTolerance, CheckPartingSplit),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            }).ToArray();
        }

        IReadOnlyList<MoldSuggestions.RimSegment> GateRim()
        {
            var rim = new List<MoldSuggestions.RimSegment>();
            var rimLoops = partingHeight is null ? NaturalLoops() : loops;
            foreach (var id in rimLoops.Where(l => l.Kind == MoldPartingLoopKind.Parting).SelectMany(l => l.EdgeIds))
            {
                var edge = new EdgeId(id);
                if (polylines.TryGetValue(edge, out var line) && line.Points.Count > 0)
                    rim.Add(new(line.Points.ToArray(), edgeFaces[edge]));
            }
            foreach (var patch in patches)
            {
                if (!silhouetteOf.TryGetValue(patch.FaceId.Value, out var height) || !OnPlane(height)) continue;
                var points = MeshSection(patch, i => Height(patch.Positions[i]) - height, planeTolerance);
                rim.AddRange(MoldSuggestions.Evenly(points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z).ToArray(), 8)
                    .Select(at => new MoldSuggestions.RimSegment([at], [patch.FaceId.Value])));
            }
            return rim;
        }

        IEnumerable<double> SilhouetteHeights()
        {
            foreach (var patch in patches)
            {
                if (!silhouetteOf.TryGetValue(patch.FaceId.Value, out var analyticHeight)) continue;
                var surface = surfaceOf[patch.FaceId.Value].Surface;
                if (surface?.Sphere is not null || surface?.Cylinder is { } cylinder && double.Abs(cylinder.Axis.ToVector().Dot(pull)) < 1e-12)
                {
                    yield return analyticHeight;
                    continue;
                }
                foreach (var point in MeshSection(patch, i => patch.Normals[i].Dot(pull), 1e-10))
                    yield return Height(point);
            }
        }

        Point3D ProjectedCentroid()
        {
            var visible = trianglesOf.Values.SelectMany(ts => ts).Select(t => (t.Centroid, t.Normal, Area: t.Area * t.Normal.Dot(pull)))
                .Where(t => t.Area > 0 && !rays.Hits(t.Centroid + pull * eps, pull, eps)).ToArray();
            return visible.Length > 0 ? Weighted(visible) : min + (max - min) * .5;
        }

        string? CheckPartingSplit(double h)
        {
            if (evidence.Any(f => f.Action is null && f.Side == MoldFaceSide.Straddling
                && (f.UndercutFraction > 0 || f.SilhouetteHeight is null)))
                return "A straddling face has no qualified silhouette or cannot release along the pull.";
            if (groups.Any(g => g.Action is null)) return "The part has an undercut with no releasing action.";
            var cut = MoldSplit.AtPlane(body, pull, h, planeTolerance,
                (face, p) => faceMesh.Closest(p, f => f != face)?.Distance ?? double.PositiveInfinity, eps, out var reason);
            if (cut is null) return reason ?? "The part cannot be split at this plane.";
            if (cut.SplitFaces.Count == 0) return null;
            var findings = new List<MoldDiagnostic>();
            Analyze(cut.Body, intent with { InsertMargin = null, Suggest = null, AutoRibs = null, Gates = null, Ejectors = null,
                Parting = new(Point3D.Origin + pull * h, intent.Pull, "suggestion"), ResolvedProtection = null,
                ComposeFaceOrigins = MoldFaceProvenance.AfterPartingSplit(intent.ComposeFaceOrigins, cut) },
                findings, out _, cut.Pieces);
            return findings.FirstOrDefault(d => d.Code is MoldDiagnosticCodes.Undercut or MoldDiagnosticCodes.UndercutOnCosmetic
                or MoldDiagnosticCodes.PartBuildFailed or MoldDiagnosticCodes.StraddlingFace)?.Message;
        }

        measurements = measurements with
        {
            Gates = gateEvidence.Count, Ejectors = ejectorEvidence.Count, EjectorArea = ejectorEvidence.Sum(e => double.Pi * e.Diameter * e.Diameter / 4),
            FlowRatio = flow is { Cells: > 0 } ? flow.MaximumFlowRatio : null, FlowLength = flow is { Cells: > 0 } ? flow.MaximumFlowLength : null,
            KnitLines = flow?.KnitLines.Count ?? 0, KnitLinesOnCosmetic = flow?.KnitLines.Count(k => k.Cosmetic) ?? 0,
        };

        // Findings, scaled by stage.
        foreach (var finding in layoutFindings)
            diagnostics.Add(new(finding.Code, finding.Declaration ? PlasticDiagnosticSeverity.Error : Severity(intent.Stage, finding.Hard), finding.Message, finding.Entity));
        if (flow is { } fill)
        {
            if (fill.MaximumFlowRatio > intent.Policy.MaximumFlowRatio)
                diagnostics.Add(new(MoldDiagnosticCodes.FlowTooLong, Severity(intent.Stage, hard: false),
                    $"The melt reaches a flow ratio (path over wall) of {fill.MaximumFlowRatio:0.#}, over {intent.Policy.Name}'s {intent.Policy.MaximumFlowRatio:0.#}: it may not fill. "
                    + $"The last point to fill is near {Format(fill.LastToFill)}" + (fill.LastToFillFace is { } last ? $" (face {last})" : "") + $", {fill.MaximumFlowLength:0.#} mm from its gate. Add a gate nearer it, or thicken the wall.", intent.MoldName));
            if (fill.UnfilledFraction > 0.01)
                diagnostics.Add(new(MoldDiagnosticCodes.FlowUnfilled, Severity(intent.Stage, hard: false),
                    $"{fill.UnfilledFraction:P0} of the part's sampled interior is not reached from the gates: a region the gates do not connect to, or a wall thinner than the {fill.VoxelSize:0.###} mm sampling.", intent.MoldName));
            foreach (var line in fill.KnitLines.Where(k => k.Cosmetic))
                diagnostics.Add(new(MoldDiagnosticCodes.KnitLineOnCosmetic, Severity(intent.Stage, hard: false),
                    $"A knit line {line.Length:0.#} mm long, where " + (line.Gates.Count > 1 ? $"the fronts from gates {string.Join(" and ", line.Gates)} meet" : $"the front from gate {line.Gates[0]} closes around an obstacle")
                    + $", runs near {Format(line.Centroid)} across cosmetic face(s) {string.Join(", ", line.Faces.Where(cosmetic.Contains))}. It shows there, and is weaker than the wall around it.", intent.MoldName));
        }
        foreach (var f in evidence.Where(f => f.Side == MoldFaceSide.Straddling && f.Action is null && !(splits.Contains(f) && OnPlane(f.SilhouetteHeight!.Value))))
            diagnostics.Add(new(MoldDiagnosticCodes.StraddlingFace, Severity(intent.Stage, hard: true),
                $"Face {f.FaceId} ({f.Surface} near {Format(f.Representative)}) faces both ways along the pull; the parting line has to split it"
                + (f.SilhouetteHeight is { } h && partingHeight is { } p ? $" along its silhouette at {h:0.###} mm, off the parting plane at {p:0.###} mm. Put the parting plane through it, or form it with an action." : ", and it cannot release whole from either half."), $"face:{f.FaceId}"));
        foreach (var g in groups.Where(g => g.Action is null))
        {
            var members = evidence.Where(f => g.FaceIds.Contains(f.FaceId)).ToArray();
            diagnostics.Add(new(members.Any(f => f.Cosmetic) ? MoldDiagnosticCodes.UndercutOnCosmetic : MoldDiagnosticCodes.Undercut, Severity(intent.Stage, hard: true),
                $"Face(s) {string.Join(", ", members.Select(f => $"{f.FaceId} ({f.Surface}, {f.UndercutFraction:P0} blocked)"))} near {Format(g.Representative)} cannot release along the pull. "
                + (g.ReleasingDirections.Count > 0 ? $"They release along {string.Join(" or ", g.ReleasingDirections)}: declare an Action with that pull." : "No direction across the pull releases them either; they need a lifter, a collapsing core or a different pull."),
                "faces:" + string.Join(",", g.FaceIds)));
        }
        // Draft findings come as one line per required angle: a part at its first review typically has every wall
        // vertical, and the report lists the faces individually.
        foreach (var group in evidence.Where(f => !f.DraftSatisfied && f.Side != MoldFaceSide.Straddling && f.Action is null).GroupBy(f => f.RequiredDraftDegrees))
        {
            var faces = group.ToArray();
            diagnostics.Add(new(MoldDiagnosticCodes.DraftInsufficient, Severity(intent.Stage, hard: false),
                $"{faces.Length} face(s) have less than the {group.Key:0.##}° of draft {intent.Policy.Name} needs: "
                + string.Join("; ", faces.Select(f => $"{f.FaceId} ({f.Surface} near {Format(f.Representative)}, {f.MinimumDraftDegrees:0.##}°)")) + ".",
                "faces:" + string.Join(",", faces.Select(f => f.FaceId))));
        }
        foreach (var action in actionEvidence.Where(a => !a.DraftSatisfied))
            diagnostics.Add(new(MoldDiagnosticCodes.DraftInsufficient, Severity(intent.Stage, hard: false),
                $"Action {action.Name}'s faces {string.Join(", ", action.FaceIds)} have {action.MinimumDraftDegrees:0.##}° of draft along its pull {Name(action.Pull.ToVector())}; {intent.Policy.Name} needs {action.RequiredDraftDegrees:0.##}°.",
                $"action:{action.Name}"));
        if (!onPlane)
        {
            var stepped = loops.Where(l => l.Kind == MoldPartingLoopKind.Stepped).Select(l => $"{l.MinimumHeight:0.###}–{l.MaximumHeight:0.###} mm")
                .Concat(splits.Where(f => !OnPlane(f.SilhouetteHeight!.Value)).Select(f => $"face {f.FaceId}'s silhouette at {f.SilhouetteHeight:0.###} mm")).ToArray();
            diagnostics.Add(new(MoldDiagnosticCodes.PartingLineOffPlane, Severity(intent.Stage, hard: false),
                $"The parting line leaves the declared parting plane at {partingHeight:0.###} mm ({string.Join("; ", stepped)}); the part needs a stepped parting surface or a different plane.", intent.MoldName));
        }
        foreach (var (code, message, entity) in interiorFindings)
            diagnostics.Add(new(code, Severity(intent.Stage, hard: false), message, entity));
        var thin = evidence.Where(f => f.MinimumWall is { } w && w < intent.Policy.MinimumWall - 1e-9 && !interiorOf.ContainsKey(f.FaceId)).ToArray();
        if (thin.Length > 0)
            diagnostics.Add(new(MoldDiagnosticCodes.WallTooThin, Severity(intent.Stage, hard: false),
                $"{thin.Length} face(s) are thinner than the {intent.Policy.MinimumWall:0.###} mm wall {intent.Policy.Name} fills: "
                + string.Join("; ", thin.Select(f => $"{f.FaceId} ({f.Surface} near {Format(f.Representative)}, {f.MinimumWall:0.###} mm{(f.WallStrength == MoldEvidenceStrength.ExactAnalytic ? "" : " sampled")})")) + ".",
                "faces:" + string.Join(",", thin.Select(f => f.FaceId))));
        var thick = evidence.Where(f => f.MaximumWall is { } w && w > intent.Policy.MaximumWall + 1e-9 && !interiorOf.ContainsKey(f.FaceId)).ToArray();
        if (thick.Length > 0)
            diagnostics.Add(new(MoldDiagnosticCodes.WallTooThick, Severity(intent.Stage, hard: false),
                $"{thick.Length} face(s) back onto sections thicker than {intent.Policy.MaximumWall:0.###} mm, which sink and void in {intent.Policy.Name}; core them out to an even wall: "
                + string.Join("; ", thick.Take(12).Select(f => $"{f.FaceId} ({f.Surface} near {Format(f.Representative)}, up to {f.MaximumWall:0.###} mm)")) + (thick.Length > 12 ? "; …" : "") + ".",
                "faces:" + string.Join(",", thick.Select(f => f.FaceId))));
        // Sharp inside corners are a guideline (stress and flow), reported at every stage; a Require makes them binding.
        if (corners.Count > 0 && intent.Policy.MinimumInsideRadius > 0)
            diagnostics.Add(new(MoldDiagnosticCodes.SharpInsideCorner, PlasticDiagnosticSeverity.Warning,
                $"{corners.Count} inside edge(s) are sharp; round them to at least {intent.Policy.MinimumInsideRadius:0.###} mm (about half the wall), with the outside radius the inside plus the wall: "
                + string.Join("; ", corners.Take(8).Select(c => $"edge {c.EdgeId} between faces {c.FaceIds[0]} and {c.FaceIds[1]} near {Format(c.Midpoint)} ({c.AngleDegrees:0.#}°)")) + (corners.Count > 8 ? "; …" : "") + ".",
                "edges:" + string.Join(",", corners.Select(c => c.EdgeId))));
        if (cosmeticTouched.Length > 0)
            diagnostics.Add(new(MoldDiagnosticCodes.PartingLineOnCosmetic, Severity(intent.Stage, hard: false),
                $"The parting line runs along cosmetic face(s) {string.Join(", ", cosmeticTouched)}; it leaves a witness line there.", intent.MoldName));

        var autoRibs = formedBy is null && intent.ReviewAutoRib is not null && intent.AutoRibs is { Count: > 0 }
            ? MoldAutoRib.Judge(intent, faceMesh, measurements, eps, layoutFindings, flow, diagnostics) : null;

        // Projected along the pull: the +pull half's faces, and the upward part of each face split at its silhouette.
        var splitIds = splits.Select(f => f.FaceId).ToHashSet();
        var projected = patches.Where(p => sideOf.GetValueOrDefault(p.FaceId.Value, MoldFaceSide.Vertical) == MoldFaceSide.Positive || splitIds.Contains(p.FaceId.Value))
            .SelectMany(p => Triangles(p, orientation)).Sum(t => t.Area * double.Max(0d, t.Normal.Dot(pull)));
        var mass = BrepMassProperties.EvaluatePreferredVolume(body);
        var volume = mass.AbsoluteVolume;
        var summary = new MoldSummary(evidence.Count,
            evidence.Count(f => f.Side == MoldFaceSide.Positive && f.Action is null), evidence.Count(f => f.Side == MoldFaceSide.Negative && f.Action is null),
            evidence.Count(f => f.Side == MoldFaceSide.Vertical && f.Action is null), evidence.Count(f => f.Side == MoldFaceSide.Straddling && f.Action is null),
            evidence.Count(f => !f.DraftSatisfied && f.Action is null && f.Side != MoldFaceSide.Straddling), groups.Where(g => g.Action is null).Sum(g => g.FaceIds.Count),
            projected, volume, volume * intent.Policy.Density / 1000d, actionOf.Count, MoldVolumeEvidence.From(mass));
        // The core and cavity inserts, when asked for.
        if (intent.InsertMargin is { } margin)
        {
            var plane = partingHeight ?? loops.FirstOrDefault(l => l.Kind == MoldPartingLoopKind.Parting)?.MinimumHeight;
            string? reason = plane is null ? "the part has no parting line" : null;
            // Faces that cross the parting plane are cut there first; the cut part is reviewed again, so that each of
            // its faces is formed by one half, and the inserts are cut from it.
            var cut = reason is null ? MoldSplit.AtPlane(body, pull, plane!.Value, 1e-6 * size + 1e-6,
                (face, p) => faceMesh.Closest(p, f => f != face)?.Distance ?? double.PositiveInfinity, eps, out reason) : null;
            if (cut is { SplitFaces.Count: > 0 })
            {
                var inner = new List<MoldDiagnostic>();
                Analyze(cut.Body, intent with
                {
                    Requirements = null,
                    ResolvedProtection = null,
                    ComposeFaceOrigins = MoldFaceProvenance.AfterPartingSplit(intent.ComposeFaceOrigins, cut),
                }, inner, out inserts, cut.Pieces);
                var undercut = inner.FirstOrDefault(d => d.Code is MoldDiagnosticCodes.Undercut or MoldDiagnosticCodes.UndercutOnCosmetic);
                var refused = inner.FirstOrDefault(d => d.Code == MoldDiagnosticCodes.InsertsUnavailable);
                if (undercut is not null) { inserts = null; reason = $"cut at the parting plane (faces {string.Join(", ", cut.SplitFaces)}), a piece cannot leave the half on its side of the plane (face ids of the cut part follow): {undercut.Message}"; }
                else if (refused is not null) reason = $"cut at the parting plane (faces {string.Join(", ", cut.SplitFaces)}), {refused.Message.Replace("The core and cavity inserts cannot be cut: ", "", StringComparison.Ordinal).TrimEnd('.')}";
                else if (inserts is not null) inserts = inserts with { Evidence = inserts.Evidence with { SplitFaces = cut.SplitFaces } };
            }
            else if (reason is null)
            {
                var slides = actionEvidence.Select(a => new MoldInserts.Slide(a.Name, a.Pull.ToVector(), a.FaceIds)).ToArray();
                inserts = MoldInserts.Build(body, sideOf, loops, pull, plane!.Value, margin, (min, max), slides, out reason);
            }
            if (inserts is null)
                diagnostics.Add(new(MoldDiagnosticCodes.InsertsUnavailable, PlasticDiagnosticSeverity.Error, $"The core and cavity inserts cannot be cut: {reason}.", intent.MoldName));
        }
        return new(intent, evidence, partingLine, summary,
            "Face normals against the pull (exact on planes, and on cylinders and cones about the pull; mesh extremes otherwise); release by casting the display mesh's samples along the pull, and along each action's pull, against the part; parting line from face adjacency, in loops. Undercuts between samples are not proven absent.",
            groups, actionEvidence, inserts?.Evidence, corners, measurements, null, gateEvidence, ejectorEvidence, flow, interior.Count == 0 ? null : interior, autoRibs, intent.ResolvedProtection, provenance, suggestions);
    }

    private static IEnumerable<Point3D> MeshSection(DisplayFaceMeshPatch patch, Func<int, double> ordinate, double zeroTolerance)
    {
        for (var i = 0; i < patch.TriangleIndices.Count; i += 3)
            for (var j = 0; j < 3; j++)
            {
                var a = patch.TriangleIndices[i + j];
                var b = patch.TriangleIndices[i + (j + 1) % 3];
                var da = ordinate(a);
                var db = ordinate(b);
                if (double.Abs(da) <= zeroTolerance) yield return patch.Positions[a];
                else if (da * db < 0)
                    yield return patch.Positions[a] + (patch.Positions[b] - patch.Positions[a]) * (da / (da - db));
            }
    }

    /// <summary>
    /// The faces each rib or standoff forms: every mesh triangle of the face lies between the feature's root and tip
    /// and on or inside its footprint (in the Compose's frame, to within a few chords). A drafted feature narrows
    /// inside its footprint, so its faces stay there; a core hole of the footprint is outside it.
    /// </summary>
    private static Dictionary<int, FirmamentInteriorFeatureReport> InteriorFaces(IReadOnlyList<FirmamentInteriorFeatureReport> features,
        IReadOnlyDictionary<int, (Point3D Centroid, Vector3D Normal, double Area)[]> trianglesOf, double tolerance)
    {
        var result = new Dictionary<int, FirmamentInteriorFeatureReport>();
        foreach (var feature in features)
        {
            var origin = new Point3D(feature.Origin[0], feature.Origin[1], feature.Origin[2]);
            var (ax, ay, az) = (new Vector3D(feature.AxisX[0], feature.AxisX[1], feature.AxisX[2]), new Vector3D(feature.AxisY[0], feature.AxisY[1], feature.AxisY[2]),
                new Vector3D(feature.AxisZ[0], feature.AxisZ[1], feature.AxisZ[2]));
            var (low, high) = (double.Min(feature.Root, feature.Tip) - tolerance, double.Max(feature.Root, feature.Tip) + tolerance);
            bool Within(Point3D p)
            {
                var d = p - origin;
                var (x, y, z) = (d.Dot(ax), d.Dot(ay), d.Dot(az));
                return z >= low && z <= high && (InFootprint(feature.Footprint, x, y) || ToFootprint(feature.Footprint, x, y) <= tolerance);
            }
            foreach (var (face, triangles) in trianglesOf)
                if (triangles.Length > 0 && !result.ContainsKey(face) && triangles.All(t => Within(t.Centroid))) result[face] = feature;
        }
        return result;
    }

    private static bool InFootprint(IReadOnlyList<FirmamentInteriorLoop> loops, double x, double y)
    {
        var inside = false;
        foreach (var loop in loops)
        {
            var p = loop.Points;
            for (int i = 0, j = p.Length - 1; i < p.Length; j = i++)
                if ((p[i][1] > y) != (p[j][1] > y) && x < (p[j][0] - p[i][0]) * (y - p[i][1]) / (p[j][1] - p[i][1]) + p[i][0]) inside = !inside;
        }
        return inside;
    }

    private static double ToFootprint(IReadOnlyList<FirmamentInteriorLoop> loops, double x, double y)
    {
        var best = double.PositiveInfinity;
        foreach (var loop in loops)
        {
            var p = loop.Points;
            for (int i = 0, j = p.Length - 1; i < p.Length; j = i++)
            {
                var (dx, dy) = (p[i][0] - p[j][0], p[i][1] - p[j][1]);
                var length = dx * dx + dy * dy;
                var t = length == 0 ? 0 : double.Clamp(((x - p[j][0]) * dx + (y - p[j][1]) * dy) / length, 0, 1);
                best = double.Min(best, double.Hypot(p[j][0] + t * dx - x, p[j][1] + t * dy - y));
            }
        }
        return best;
    }

    /// <summary>
    /// Each rib and standoff against the nominal wall. A rib thicker at its root than the policy's share of the wall
    /// sinks the face behind it; one taller than its multiple of the wall is hard to fill and to eject. A standoff's wall
    /// (its section between core and outside) is held to the boss share; a standoff with no core is a solid section.
    /// </summary>
    private static (IReadOnlyList<MoldInteriorEvidence> Evidence, IReadOnlyList<(string Code, string Message, string Entity)> Findings) Interior(
        MoldIntent intent, IReadOnlyDictionary<int, FirmamentInteriorFeatureReport> faces, double nominal)
    {
        var result = new List<MoldInteriorEvidence>();
        var findings = new List<(string, string, string)>();
        var policy = intent.Policy;
        foreach (var feature in intent.Interior ?? [])
        {
            var ids = faces.Where(p => ReferenceEquals(p.Value, feature)).Select(p => p.Key).Order().ToArray();
            var ratio = nominal > 0 ? feature.RootThickness / nominal : double.PositiveInfinity;
            var heightRatio = nominal > 0 ? feature.Height / nominal : double.PositiveInfinity;
            var problems = new List<string>();
            var entity = $"{feature.Kind.ToLowerInvariant()}:{feature.Name}";
            void Problem(string code, string message) { problems.Add(message); findings.Add((code, message, entity)); }
            if (feature.Kind == "Rib")
            {
                if (ratio > policy.RibThicknessRatio + 1e-9)
                    Problem(MoldDiagnosticCodes.RibTooThick, $"Rib {feature.Name} is {feature.RootThickness:0.###} mm at its root, {ratio:0.##} of the {nominal:0.###} mm wall; {policy.Name} keeps a rib to {policy.RibThicknessRatio:0.##} of the wall ({policy.RibThicknessRatio * nominal:0.###} mm), or the face behind it sinks.");
                if (heightRatio > policy.RibHeightRatio + 1e-9)
                    Problem(MoldDiagnosticCodes.RibTooTall, $"Rib {feature.Name} is {feature.Height:0.###} mm tall, {heightRatio:0.##} walls; {policy.Name} keeps a rib to {policy.RibHeightRatio:0.##} walls ({policy.RibHeightRatio * nominal:0.###} mm): taller, it fills short and sticks in the core. Use two shorter ribs.");
            }
            else if (ratio > policy.BossWallRatio + 1e-9)
                Problem(MoldDiagnosticCodes.BossWallTooThick, feature.Footprint.Count(l => !l.IsOuter) == 0
                    ? $"Standoff {feature.Name} is solid, {feature.RootThickness:0.###} mm across at its root against the {nominal:0.###} mm wall; core it out so its wall is at most {policy.BossWallRatio:0.##} of the wall ({policy.BossWallRatio * nominal:0.###} mm), or the face behind it sinks."
                    : $"Standoff {feature.Name}'s wall is {feature.RootThickness:0.###} mm at its root, {ratio:0.##} of the {nominal:0.###} mm wall; {policy.Name} keeps a boss wall to {policy.BossWallRatio:0.##} of the wall ({policy.BossWallRatio * nominal:0.###} mm), or the face behind it sinks.");
            result.Add(new(feature.Name, feature.Kind, feature.RootThickness, feature.TipThickness, feature.Height, feature.DraftDegrees, ratio, heightRatio, ids,
                problems.Count == 0 ? null : string.Join(" ", problems)));
        }
        return (result, findings);
    }

    /// <summary>
    /// Wall thickness behind each face, as the diameter of the largest ball inside the material that touches the face at
    /// a sample (the rolling-ball measure: a rim or a rib is as thick as it is wide, not as long). A ball wedged against
    /// a single neighbouring face across the face's own edge measures the corner, not a wall, and is set aside. Exact
    /// where the ball rests on a parallel plane, or on a coaxial cone (cylinder) of the same angle.
    /// </summary>
    private static Dictionary<int, (double Min, double Max, MoldEvidenceStrength Strength)> WallThickness(BrepBody body, IReadOnlyList<DisplayFaceMeshPatch> patches,
        IReadOnlyList<MoldFaceEvidence> evidence, IReadOnlyDictionary<int, (Point3D Start, Vector3D Normal)[]> samplesOf,
        IReadOnlyDictionary<int, (SurfaceGeometry? Surface, bool Aligned)> surfaceOf, IReadOnlySet<(int, int)> smooth, double eps)
    {
        var rays = new BrepMeshRays(patches);
        var faceOfLoop = body.Topology.Faces.SelectMany(f => f.LoopIds.Select(l => (Loop: l, Face: f.Id.Value))).ToDictionary(x => x.Loop, x => x.Face);
        var adjacent = body.Topology.Coedges.GroupBy(c => c.EdgeId).Select(g => g.Select(c => faceOfLoop[c.LoopId]).Distinct().ToArray()).Where(f => f.Length == 2)
            .SelectMany(f => new[] { (f[0], f[1]), (f[1], f[0]) }).ToHashSet();
        var blends = smooth.ToLookup(pair => pair.Item1, pair => pair.Item2);
        var around = adjacent.ToLookup(pair => pair.Item1, pair => pair.Item2);
        var result = new Dictionary<int, (double, double, MoldEvidenceStrength)>();
        foreach (var f in evidence)
        {
            double min = double.PositiveInfinity, max = 0; var exact = true; var any = false;
            foreach (var (start, normal) in samplesOf[f.FaceId])
            {
                var surfacePoint = start - normal * eps;
                if (rays.Nearest(surfacePoint - normal * eps, -normal, 0) is not { } through) continue;
                // The ball's radius: the largest r whose centre p − r n is at least r from every other face.
                double lo = 0, hi = (through.Distance + eps) / 2;
                // The face's own surface goes on smoothly into its tangent neighbours; neither stops the ball.
                bool Own(int face) => face == f.FaceId || smooth.Contains((f.FaceId, face));
                bool Fits(double r) => rays.Closest(surfacePoint - normal * r, Own, r) is null;
                if (Fits(hi)) lo = hi;
                else for (var k = 0; k < 24 && hi - lo > 1e-4 * hi; k++) { var mid = (lo + hi) / 2; if (Fits(mid)) lo = mid; else hi = mid; }
                var radius = lo;
                var centre = surfacePoint - normal * radius;
                var contact = rays.Closest(centre, Own);
                if (contact is null) continue;
                // A single contact on a neighbour across this face's own edge: the ball is in a corner.
                var second = rays.Closest(centre, face => Own(face) || face == contact.Value.Face || smooth.Contains((contact.Value.Face, face)), radius * 1.05 + eps);
                if (second is null && adjacent.Contains((f.FaceId, contact.Value.Face))) continue;
                // So is a ball that nothing stops from behind: every face it rests on lies around the same corner as this one,
                // on the other side of a round, say. Faces that close on each other like a wedge do measure a wall.
                if (!Behind(contact.Value) && (second is null || !Behind(second.Value))) continue;
                bool Behind((double Distance, int Face, Point3D Point) hit) => (hit.Point - centre).Dot(normal) <= -0.5 * hit.Distance
                    || !adjacent.Contains((f.FaceId, hit.Face)) && !around[f.FaceId].Any(between => adjacent.Contains((between, hit.Face)));
                // A ball the size of an outside round measures the round. The walls beside it are measured from their own faces.
                if (surfaceOf[f.FaceId] is { Aligned: true } round && blends[f.FaceId].Any()
                    && (round.Surface?.Cylinder?.Radius ?? round.Surface?.Torus?.MinorRadius
                        ?? (round.Surface?.Cone is { } cone ? (surfacePoint - cone.Apex).Cross(cone.Axis.ToVector()).Length : null)) is { } turn && radius > 0.8 * turn && radius < 1.25 * turn) continue;
                any = true;
                var thickness = 2 * radius;
                if (Exact(surfaceOf[f.FaceId], surfaceOf.GetValueOrDefault(contact.Value.Face)) is { } exactThickness && double.Abs(exactThickness - thickness) < 0.05 * exactThickness + 2 * eps)
                    thickness = exactThickness;
                else exact = false;
                min = double.Min(min, thickness); max = double.Max(max, thickness);
            }
            if (any) result[f.FaceId] = (min, max, exact ? MoldEvidenceStrength.ExactAnalytic : MoldEvidenceStrength.SampledConservative);
        }
        return result;

        static double? Exact((SurfaceGeometry? Surface, bool Aligned) a, (SurfaceGeometry? Surface, bool Aligned) b)
        {
            switch (a.Surface, b.Surface)
            {
                case ({ Plane: { } p }, { Plane: { } q }):
                    var n = p.Normal.ToVector() * (a.Aligned ? 1 : -1); var m = q.Normal.ToVector() * (b.Aligned ? 1 : -1);
                    return n.Dot(m) < -1 + 1e-12 ? double.Abs((q.Origin - p.Origin).Dot(n)) : null;
                case ({ Cylinder: { } c }, { Cylinder: { } d }) when Coaxial(c.Origin, c.Axis.ToVector(), d.Origin, d.Axis.ToVector()):
                    return double.Abs(c.Radius - d.Radius);
                case ({ Cone: { } c }, { Cone: { } d }) when double.Abs(c.SemiAngleRadians - d.SemiAngleRadians) < 1e-12 && Coaxial(c.PlacementOrigin, c.Axis.ToVector(), d.PlacementOrigin, d.Axis.ToVector()):
                    // Radii compared at one station along the shared axis.
                    var axis = c.Axis.ToVector();
                    var rc = c.PlacementRadius; var rd = d.PlacementRadius + (c.PlacementOrigin - d.PlacementOrigin).Dot(d.Axis.ToVector()) * double.Tan(d.SemiAngleRadians);
                    return double.Abs(rc - rd) * double.Cos(c.SemiAngleRadians);
            }
            return null;
        }
        static bool Coaxial(Point3D o1, Vector3D a1, Point3D o2, Vector3D a2)
        {
            if (double.Abs(double.Abs(a1.Dot(a2)) - 1) > 1e-12) return false;
            var d = o2 - o1; var off = d - a1 * d.Dot(a1);
            return off.Length < 1e-9;
        }
    }

    /// <summary>Edges between two faces whose material meets on the outside of the turn, at more than 5°: no radius.</summary>
    private static (IReadOnlyList<MoldCornerEvidence> Corners, IReadOnlySet<(int, int)> Smooth) InsideCorners(BrepBody body, IReadOnlyList<DisplayEdgePolyline> polylines,
        IReadOnlyDictionary<EdgeId, int[]> edgeFaces, IReadOnlyDictionary<int, (Point3D Centroid, Vector3D Normal, double Area)[]> trianglesOf,
        IReadOnlyDictionary<int, DisplayFaceMeshPatch> patchOf, IReadOnlyDictionary<int, (SurfaceGeometry? Surface, bool Aligned)> surfaceOf,
        double orientation, RayGrid rays, Vector3D pull, double chord)
    {
        // The surface's own normal at the edge. The mesh's nearest normal may sit a facet up a round, where it has already turned.
        Vector3D NormalAt(int face, Point3D p)
        {
            var (surface, aligned) = surfaceOf[face];
            var side = aligned ? 1d : -1d;
            Vector3D Radial(Point3D origin, Vector3D axis) { var q = p - origin; var r = q - axis * q.Dot(axis); return r / double.Max(r.Length, 1e-300); }
            switch (surface)
            {
                case { Plane: { } plane }: return plane.Normal.ToVector() * side;
                case { Cylinder: { } cylinder }: return Radial(cylinder.Origin, cylinder.Axis.ToVector()) * side;
                case { Cone: { } cone }:
                    return (Radial(cone.Apex, cone.Axis.ToVector()) * double.Cos(cone.SemiAngleRadians) - cone.Axis.ToVector() * double.Sin(cone.SemiAngleRadians)) * side;
                case { Sphere: { } sphere }: return (p - sphere.Center) / double.Max((p - sphere.Center).Length, 1e-300) * side;
                case { Torus: { } torus }:
                    var tube = p - (torus.Center + Radial(torus.Center, torus.Axis.ToVector()) * torus.MajorRadius);
                    return tube / double.Max(tube.Length, 1e-300) * side;
            }
            var patch = patchOf[face];
            var n = patch.Normals[Enumerable.Range(0, patch.Positions.Count).MinBy(i => (patch.Positions[i] - p).Length)] * orientation;
            return n.Length > 0 ? n / n.Length : n;
        }
        var corners = new List<MoldCornerEvidence>();
        var smooth = new HashSet<(int, int)>();
        foreach (var line in polylines)
        {
            if (!edgeFaces.TryGetValue(line.EdgeId, out var faces) || faces.Length != 2 || line.Points.Count < 2) continue;
            if (!trianglesOf.TryGetValue(faces[0], out var t1) || !trianglesOf.TryGetValue(faces[1], out var t2) || t1.Length == 0 || t2.Length == 0) continue;
            var k = line.Points.Count / 2;
            var m = line.Points.Count % 2 == 1 ? line.Points[k] : Point3D.Origin + ((line.Points[k - 1] - Point3D.Origin) + (line.Points[k] - Point3D.Origin)) * 0.5;
            var tangent = line.Points[^1] - line.Points[0];
            if (line.Points.Count > 2) tangent = line.Points[int.Min(k + 1, line.Points.Count - 1)] - line.Points[int.Max(k - 1, 0)];
            if (tangent.Length < 1e-12) continue;
            tangent /= tangent.Length;
            var (normalA, normalB) = (NormalAt(faces[0], m), NormalAt(faces[1], m));
            var cos = normalA.Dot(normalB);
            if (cos > double.Cos(5 * double.Pi / 180)) { smooth.Add((faces[0], faces[1])); smooth.Add((faces[1], faces[0])); continue; }
            // Step off face A and back through face B: that is inside the part where the material lies outside the turn, and
            // outside it at an ordinary outer edge.
            var away = normalA - normalB;
            var step = double.Min(4 * chord / (away.Length / 2), 20 * chord);
            // Three rays, off the edge's own middle: one may run along a seam of the mesh.
            if (new[] { -0.37, 0.23, 0.61 }.Count(at => rays.Count(m + tangent * (at * step) + away / away.Length * step, pull, 0) % 2 == 1) < 2) continue;
            corners.Add(new(line.EdgeId.Value, faces.Order().ToArray(), 180 - double.Acos(double.Clamp(cos, -1, 1)) * 180 / double.Pi, m));
        }
        return (corners.OrderBy(c => c.EdgeId).ToArray(), smooth);
    }

    /// <summary>The scalar measurements a Mold Require can name.</summary>
    private static MoldMeasurements Measure(IReadOnlyList<MoldFaceEvidence> evidence, IReadOnlyList<MoldCornerEvidence> corners,
        IReadOnlyList<MoldUndercutGroup> groups, int actionFaces, BrepBody body, IReadOnlyDictionary<int, (SurfaceGeometry? Surface, bool Aligned)> surfaceOf,
        IReadOnlySet<int> interior)
    {
        var halves = evidence.Where(f => f.Action is null && f.Side != MoldFaceSide.Straddling).ToArray();
        var draft = halves.Length == 0 ? 90d : halves.Min(f => f.MinimumDraftDegrees);
        // A rib or standoff is held to its own section rules; the wall is everything else.
        var walls = evidence.Where(f => f.MinimumWall is not null && !interior.Contains(f.FaceId)).ToArray();
        // The nominal wall is the area-weighted median of each face's thinnest wall.
        var ordered = walls.OrderBy(f => f.MinimumWall!.Value).ToArray();
        var half = ordered.Sum(f => f.Area) / 2; var running = 0d; var nominal = 0d;
        foreach (var f in ordered) { running += f.Area; if (running >= half) { nominal = f.MinimumWall!.Value; break; } }
        // Inside radius: none at a sharp corner; otherwise the smallest concave round.
        var radius = corners.Count > 0 ? 0d : MinimumConcaveRadius(evidence, surfaceOf) ?? 1e6;
        return new(draft, walls.Length == 0 ? 0 : walls.Min(f => f.MinimumWall!.Value), walls.Length == 0 ? 0 : walls.Max(f => f.MaximumWall!.Value), nominal,
            corners.Count, radius, groups.Count(g => g.Action is null), groups.Count(g => g.Action is not null));
    }

    private static double? MinimumConcaveRadius(IReadOnlyList<MoldFaceEvidence> evidence, IReadOnlyDictionary<int, (SurfaceGeometry? Surface, bool Aligned)> surfaceOf)
    {
        double? min = null;
        foreach (var f in evidence)
        {
            var (surface, aligned) = surfaceOf[f.FaceId];
            // A round is concave when its outward normal points toward its axis: the surface's own normal reversed.
            if (aligned) continue;
            var r = surface switch { { Torus: { } t } => (double?)t.MinorRadius, _ => null };
            if (r is { } value) min = min is null ? value : double.Min(min.Value, value);
        }
        return min;
    }

    /// <summary>The extremes of n·direction over a face: exact on planes, and on cylinders and cones about the direction.</summary>
    private static (double Min, double Max, MoldEvidenceStrength Strength) Against(SurfaceGeometry? surface, bool aligned, IReadOnlyList<Vector3D> normals, Vector3D direction)
    {
        var dots = normals.Select(n => n.Dot(direction) / double.Max(n.Length, 1e-300)).ToArray();
        var (min, max) = dots.Length == 0 ? (0d, 0d) : (dots.Min(), dots.Max());
        switch (surface)
        {
            case { Plane: { } plane }:
                var d = plane.Normal.ToVector().Dot(direction) * (aligned ? 1d : -1d);
                return (d, d, MoldEvidenceStrength.ExactAnalytic);
            case { Cylinder: { } cylinder } when double.Abs(double.Abs(cylinder.Axis.ToVector().Dot(direction)) - 1d) < 1e-12:
                return (0d, 0d, MoldEvidenceStrength.ExactAnalytic);
            case { Cone: { } cone } when double.Abs(double.Abs(cone.Axis.ToVector().Dot(direction)) - 1d) < 1e-12:
                var c = double.Sign(dots.Average()) * double.Sin(cone.SemiAngleRadians);
                return (c, c, MoldEvidenceStrength.ExactAnalytic);
        }
        return (min, max, MoldEvidenceStrength.SampledConservative);
    }

    /// <summary>
    /// Where a straddling face turns from one half to the other, along the pull: exact for a cylinder across the pull
    /// (its axis) and a sphere (its centre); otherwise the mean height of the samples nearest to parallel.
    /// </summary>
    private static double? Silhouette(SurfaceGeometry? surface, IReadOnlyList<(Point3D Start, Vector3D Normal)> samples, Vector3D pull)
    {
        switch (surface)
        {
            case { Cylinder: { } cylinder } when double.Abs(cylinder.Axis.ToVector().Dot(pull)) < 1e-12:
                return (cylinder.Origin - Point3D.Origin).Dot(pull);
            case { Sphere: { } sphere }:
                return (sphere.Center - Point3D.Origin).Dot(pull);
        }
        if (samples.Count == 0) return null;
        var nearest = samples.Min(x => double.Abs(x.Normal.Dot(pull)));
        var band = samples.Where(x => double.Abs(x.Normal.Dot(pull)) <= nearest + 0.05).ToArray();
        return band.Average(x => (x.Start - Point3D.Origin).Dot(pull));
    }

    /// <summary>The parting edges in closed chains, each followed through shared vertices.</summary>
    private static IReadOnlyList<IReadOnlyList<EdgeId>> Chains(BrepBody body, IReadOnlyList<EdgeId> edges)
    {
        var ends = edges.ToDictionary(e => e, e => body.Topology.GetEdge(e));
        var at = new Dictionary<VertexId, List<EdgeId>>();
        foreach (var (id, edge) in ends)
        {
            (at.TryGetValue(edge.StartVertexId, out var a) ? a : at[edge.StartVertexId] = []).Add(id);
            (at.TryGetValue(edge.EndVertexId, out var b) ? b : at[edge.EndVertexId] = []).Add(id);
        }
        var left = edges.ToHashSet();
        var chains = new List<IReadOnlyList<EdgeId>>();
        foreach (var first in edges)
        {
            if (!left.Remove(first)) continue;
            var chain = new List<EdgeId> { first };
            var vertex = ends[first].EndVertexId;
            while (at[vertex].FirstOrDefault(left.Contains) is { Value: > 0 } next)
            {
                left.Remove(next); chain.Add(next);
                vertex = ends[next].StartVertexId == vertex ? ends[next].EndVertexId : ends[next].StartVertexId;
            }
            chains.Add(chain);
        }
        return chains;
    }

    /// <summary>
    /// Whether a flat loop across the pull rings an opening: a point inside it, in its plane, lies outside the part
    /// (an even number of crossings along the pull).
    /// </summary>
    private static bool EnclosesOpening(IReadOnlyList<Point3D> points, Vector3D pull, Vector3D u, Vector3D v, RayGrid rays, double eps)
    {
        var plane = points.Select(p => ((p - Point3D.Origin).Dot(u), (p - Point3D.Origin).Dot(v))).ToArray();
        var height = points.Average(p => (p - Point3D.Origin).Dot(pull));
        var centre = (plane.Average(p => p.Item1), plane.Average(p => p.Item2));
        if (!Inside(plane, centre)) return false;
        var origin = Point3D.Origin + u * centre.Item1 + v * centre.Item2 + pull * height;
        return rays.Count(origin, pull, eps) % 2 == 0;
    }

    private static bool Inside(IReadOnlyList<(double X, double Y)> polygon, (double X, double Y) p)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            if ((polygon[i].Y > p.Y) != (polygon[j].Y > p.Y)
                && p.X < (polygon[j].X - polygon[i].X) * (p.Y - polygon[i].Y) / (polygon[j].Y - polygon[i].Y) + polygon[i].X) inside = !inside;
        return inside;
    }

    private static string Key(Vector3D v) => $"{v.X:F9},{v.Y:F9},{v.Z:F9}";

    /// <summary>An axis name for an axis-aligned direction, a vector otherwise.</summary>
    internal static string Name(Vector3D v)
    {
        foreach (var (axis, label) in new[] { (new Vector3D(1, 0, 0), "X"), (new Vector3D(0, 1, 0), "Y"), (new Vector3D(0, 0, 1), "Z") })
        {
            var d = v.Dot(axis) / v.Length;
            if (double.Abs(double.Abs(d) - 1) < 1e-9) return (d > 0 ? "+" : "-") + label;
        }
        return $"[{v.X:0.###}, {v.Y:0.###}, {v.Z:0.###}]";
    }

    private static PlasticDiagnosticSeverity Severity(MoldStage stage, bool hard) => stage switch
    {
        MoldStage.Tooling => PlasticDiagnosticSeverity.Error,
        MoldStage.Prototype when hard => PlasticDiagnosticSeverity.Error,
        _ => PlasticDiagnosticSeverity.Warning,
    };

    private static string Format(Point3D p) => $"({p.X:0.##}, {p.Y:0.##}, {p.Z:0.##})";

    private static bool IsAxisSelector(string selector) => selector.StartsWith("face(", StringComparison.Ordinal);

    /// <summary>The faces <c>face(±X|Y|Z)</c> names: planar faces lying in the part's extreme plane in that direction.</summary>
    internal static IReadOnlyList<FaceId> AxisFaces(BrepBody body, string selector)
    {
        var token = selector.Replace(" ", "")[5..^1];
        var s = token[0] == '-' ? -1d : 1d;
        var axis = token[1] switch { 'X' => new Vector3D(s, 0, 0), 'Y' => new Vector3D(0, s, 0), _ => new Vector3D(0, 0, s) };
        var planes = body.Topology.Faces
            .Select(face => (face.Id, Plane: body.TryGetFaceSurfaceGeometry(face.Id, out var surface) ? surface?.Plane : null,
                Aligned: body.Bindings.TryGetFaceBinding(face.Id, out var binding) && binding.Orientation.IsAlignedWithSurface))
            .Where(f => f.Plane is { } plane && plane.Normal.ToVector().Dot(axis) * (f.Aligned ? 1d : -1d) > 1 - 1e-8)
            .Select(f => (f.Id, Offset: (f.Plane!.Value.Origin - Point3D.Origin).Dot(axis))).ToArray();
        if (planes.Length == 0) return [];
        var extreme = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var p) ? (p - Point3D.Origin).Dot(axis) : double.NegativeInfinity).Max();
        var support = planes.Max(p => p.Offset);
        return support < extreme - 1e-7 ? [] : planes.Where(p => double.Abs(p.Offset - support) < 1e-7).Select(p => p.Id).ToArray();
    }

    private static (Point3D Centroid, Vector3D Normal, double Area)[] Triangles(DisplayFaceMeshPatch patch, double orientation)
    {
        var result = new (Point3D, Vector3D, double)[patch.TriangleIndices.Count / 3];
        for (var i = 0; i < result.Length; i++)
        {
            int a = patch.TriangleIndices[3 * i], b = patch.TriangleIndices[3 * i + 1], c = patch.TriangleIndices[3 * i + 2];
            var (pa, pb, pc) = (patch.Positions[a], patch.Positions[b], patch.Positions[c]);
            var cross = (pb - pa).Cross(pc - pa);
            var n = (patch.Normals[a] + patch.Normals[b] + patch.Normals[c]) * orientation;
            var length = n.Length;
            result[i] = (new Point3D((pa.X + pb.X + pc.X) / 3, (pa.Y + pb.Y + pc.Y) / 3, (pa.Z + pb.Z + pc.Z) / 3), length > 0 ? n / length : n, cross.Length / 2);
        }
        return result;
    }

    /// <summary>A point on the face near its area centroid: the mesh sample closest to it, so a ring's point is on the ring.</summary>
    private static Point3D Weighted((Point3D Centroid, Vector3D Normal, double Area)[] triangles)
    {
        var total = triangles.Sum(t => t.Area);
        if (total <= 0) return triangles[0].Centroid;
        var centre = Point3D.Origin + triangles.Aggregate(Vector3D.Zero, (acc, t) => acc + (t.Centroid - Point3D.Origin) * t.Area) / total;
        return triangles.MinBy(t => (t.Centroid - centre).Length).Centroid;
    }

    private static double BodyDiagonal(BrepBody body)
    {
        var points = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var p) ? (Point3D?)p : null).OfType<Point3D>().ToArray();
        return points.Length < 2 ? 100d : new Vector3D(points.Max(p => p.X) - points.Min(p => p.X), points.Max(p => p.Y) - points.Min(p => p.Y), points.Max(p => p.Z) - points.Min(p => p.Z)).Length;
    }

    private static (Point3D Min, Point3D Max) Bounds(IEnumerable<DisplayFaceMeshPatch> patches)
    {
        var points = patches.SelectMany(p => p.Positions).ToArray();
        return (new Point3D(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)),
                new Point3D(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
    }

    private static double SignedVolume(IEnumerable<DisplayFaceMeshPatch> patches)
    {
        var volume = 0d;
        foreach (var patch in patches)
            for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
            {
                var (a, b, c) = (patch.Positions[patch.TriangleIndices[i]], patch.Positions[patch.TriangleIndices[i + 1]], patch.Positions[patch.TriangleIndices[i + 2]]);
                var cross = (b - a).Cross(c - a);
                var n = patch.Normals[patch.TriangleIndices[i]] + patch.Normals[patch.TriangleIndices[i + 1]] + patch.Normals[patch.TriangleIndices[i + 2]];
                // Orient each triangle by its display normals, then sum the divergence volume.
                var s = cross.Dot(n) < 0 ? -1d : 1d;
                volume += s * (a - Point3D.Origin).Dot((b - Point3D.Origin).Cross(c - Point3D.Origin)) / 6d;
            }
        return volume;
    }

    /// <summary>Triangles bucketed on the plane perpendicular to the pull, so a ray along ±pull tests only its cell.</summary>
    private sealed class RayGrid
    {
        private readonly (Point3D A, Point3D B, Point3D C)[] triangles;
        private readonly List<int>[] cells;
        private readonly Vector3D u, v;
        private readonly double u0, v0, cell;
        private readonly int n;

        public RayGrid(IReadOnlyList<DisplayFaceMeshPatch> patches, Vector3D pull)
        {
            triangles = patches.SelectMany(p => Enumerable.Range(0, p.TriangleIndices.Count / 3)
                .Select(i => (p.Positions[p.TriangleIndices[3 * i]], p.Positions[p.TriangleIndices[3 * i + 1]], p.Positions[p.TriangleIndices[3 * i + 2]]))).ToArray();
            var helper = double.Abs(pull.X) < 0.9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
            u = pull.Cross(helper); u /= u.Length;
            v = pull.Cross(u); v /= v.Length;
            var projected = triangles.Select(t => new[] { t.A, t.B, t.C }.Select(P).ToArray()).ToArray();
            var all = projected.SelectMany(x => x).ToArray();
            u0 = all.Min(p => p.U); v0 = all.Min(p => p.V);
            var extent = double.Max(all.Max(p => p.U) - u0, all.Max(p => p.V) - v0);
            n = int.Clamp((int)double.Sqrt(triangles.Length), 8, 256);
            cell = extent / n + 1e-12;
            cells = new List<int>[n * n];
            for (var i = 0; i < projected.Length; i++)
            {
                var p = projected[i];
                var (i0, i1) = (Index(p.Min(x => x.U) - u0), Index(p.Max(x => x.U) - u0));
                var (j0, j1) = (Index(p.Min(x => x.V) - v0), Index(p.Max(x => x.V) - v0));
                for (var a = i0; a <= i1; a++)
                    for (var b = j0; b <= j1; b++) (cells[a * n + b] ??= []).Add(i);
            }
        }

        private (double U, double V) P(Point3D p) => ((p - Point3D.Origin).Dot(u), (p - Point3D.Origin).Dot(v));
        private int Index(double offset) => int.Clamp((int)(offset / cell), 0, n - 1);

        public bool Hits(Point3D origin, Vector3D direction, double eps) => Count(origin, direction, eps, stopAtFirst: true) > 0;

        /// <summary>How many triangles the ray crosses beyond <paramref name="eps"/>.</summary>
        public int Count(Point3D origin, Vector3D direction, double eps, bool stopAtFirst = false)
        {
            var count = 0;
            var (pu, pv) = P(origin);
            var list = cells[Index(pu - u0) * n + Index(pv - v0)];
            if (list is null) return 0;
            foreach (var i in list)
            {
                var (a, b, c) = triangles[i];
                var e1 = b - a; var e2 = c - a;
                var h = direction.Cross(e2);
                var det = e1.Dot(h);
                if (double.Abs(det) < 1e-14 * e1.Length * e2.Length) continue;
                var s = origin - a;
                var f = 1d / det;
                var bu = f * s.Dot(h);
                if (bu < -1e-9 || bu > 1 + 1e-9) continue;
                var q = s.Cross(e1);
                var bv = f * direction.Dot(q);
                if (bv < -1e-9 || bu + bv > 1 + 1e-9) continue;
                if (f * e2.Dot(q) > eps) { count++; if (stopAtFirst) return count; }
            }
            return count;
        }
    }
}
