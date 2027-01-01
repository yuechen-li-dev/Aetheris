using Aetheris.Kernel.Core.Brep.Queries;
using System.Globalization;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.PlasticShell;

internal static class MoldSuggestions
{
    internal sealed record RimSegment(Point3D[] Points, IReadOnlyList<int> Faces);
    private sealed record EjectionTarget(Point3D At, double Weight, double Radius);

    public static MoldSuggestionEvidence Gate(MoldIntent intent, BrepMeshRays mesh, Vector3D pull,
        IReadOnlyList<MoldFaceEvidence> faces, IReadOnlyList<RimSegment> rim, double nominal, double scale, double chord,
        Func<MoldIntent, MoldLayout.Review> check,
        Func<IReadOnlyList<MoldGateEvidence>, MoldFlowEvidence?> fill)
    {
        const string method = "Uses parting-rim samples and core-face centroids. Eligibility checks layout, cosmetic and protected contact, ejector clearance and a measured face wall at least nominal. Voxel utility weighs fill coverage, flow ratio and length, knit lines and gate balance. With multiple authored gates, the first is movable.";
        var authored = intent.Gates ?? [];
        var primary = authored.FirstOrDefault() ?? new MoldGateIntent("suggestedGate", MoldGateKind.Edge, default);
        var faceById = faces.ToDictionary(f => f.FaceId);
        var excluded = faces.Where(f => f.Cosmetic).Select(f => f.FaceId)
            .Concat((intent.ResolvedProtection ?? []).SelectMany(r => r.FacesBySelector.Values.SelectMany(ids => ids))).ToHashSet();
        var candidates = new List<MoldSuggestionCandidate>();
        var rimPoints = rim.SelectMany(segment =>
        {
            var points = segment.Points;
            if (points.Length <= 1) return points;
            return new[] { int.Max(1, points.Length / 4), points.Length / 2, 3 * points.Length / 4 }.Distinct()
                .Select(i => points[i - 1] + (points[i] - points[i - 1]) * .5);
        }).Distinct().ToArray();
        var declared = authored.Count == 0 ? null : Review("authored", "Authored gate layout", authored);
        if (declared is not null) candidates.Add(declared);
        var edgeSites = Evenly(rimPoints, 12).Select(at => (At: at, Kind: MoldGateKind.Edge));
        var coreSites = faces.Where(f => f.Side == MoldFaceSide.Negative && f.Area >= double.Pi * double.Pow((primary.Size ?? 1) / 2, 2))
            .OrderByDescending(f => f.Area).ThenBy(f => f.FaceId).Take(6)
            .Select(f => (At: f.Representative, Kind: MoldGateKind.Submarine));
        foreach (var (at, kind) in edgeSites.Concat(coreSites).Distinct())
        {
            var gate = primary with { Kind = kind, At = AuthoredPoint(at) };
            candidates.Add(Review($"gate-{candidates.Count + 1}", kind == MoldGateKind.Edge ? "Parting rim" : "Core-face centroid",
                [gate, .. authored.Skip(1)]));
        }
        if (candidates.Count == 0)
            candidates.Add(Candidate("sites", "Gate sites", [], ["No parting rim or sufficiently large core face was found."], ""));
        return Select(MoldSuggestionKind.Gate, method, declared, candidates);

        MoldSuggestionCandidate Review(string id, string description, IReadOnlyList<MoldGateIntent> gates)
        {
            var checkedGates = check(intent with { Gates = gates, Ejectors = null }).Gates;
            var reasons = new List<string>();
            var metrics = new Dictionary<string, double>();
            for (var i = 0; i < checkedGates.Count; i++)
            {
                var gate = checkedGates[i];
                if (gate.Problem is { } problem) reasons.Add($"{gate.Name} {problem}.");
                if (gate.Cosmetic) reasons.Add($"{gate.Name} touches a cosmetic face.");
                if ((intent.Ejectors ?? []).Any(pin => Touches(gate.At, gate.Size, pin, intent.Policy.EjectorClearance)))
                    reasons.Add($"{gate.Name} is too close to an authored ejector pin.");
                if (gate.FaceId is not { } face) continue;
                var contacts = gate.Kind == MoldGateKind.Edge
                    ? rim.Where(segment => MoldLayout.DistanceToPolyline(gates[i].At, segment.Points) <= MoldLayout.PointTolerance + chord)
                        .SelectMany(segment => segment.Faces).Append(face).Distinct().ToArray()
                    : [face];
                if (contacts.Any(excluded.Contains)) reasons.Add($"{gate.Name} touches a cosmetic or protected face.");
                var walls = contacts.Select(f => faceById.GetValueOrDefault(f)?.MinimumWall).OfType<double>().ToArray();
                if (walls.Length > 0) metrics[$"{gate.Name}.minimumWall"] = walls.Min();
                if (nominal <= 0 || walls.Length == 0)
                    reasons.Add($"{gate.Name} has no measured wall or positive nominal wall.");
                else if (walls.Min() + 2 * chord < nominal)
                    reasons.Add($"{gate.Name} sits on a wall thinner than nominal.");
                if (gate.Kind == MoldGateKind.Submarine)
                {
                    if (faceById[face].UndercutFraction > 0)
                        reasons.Add($"{gate.Name} lands on a core face with a sampled undercut.");
                    if (rimPoints.Length == 0) reasons.Add($"{gate.Name} has no parting rim from which to reach the core.");
                    else if (mesh.Nearest(gate.At - pull * (3 * chord), -pull, chord) is { } obstruction
                        && obstruction.Distance < rimPoints.Min(p => (p - gate.At).Length))
                        reasons.Add($"{gate.Name} is obstructed along the core approach.");
                }
            }
            double? utility = null;
            if (reasons.Count == 0)
            {
                var flow = fill(checkedGates);
                if (flow is null || flow.UnfilledFraction >= 1 || flow.CellsByGate.Any(count => count == 0))
                    reasons.Add("The sampled fill could not seed every gate in the part.");
                else
                {
                    var coverage = 1 - flow.UnfilledFraction;
                    var balance = (double)flow.CellsByGate.Min() / flow.CellsByGate.Max();
                    var cosmeticKnits = flow.KnitLines.Count(k => k.Cosmetic);
                    metrics["filledFraction"] = coverage;
                    metrics["flowRatio"] = flow.MaximumFlowRatio;
                    metrics["flowLength"] = flow.MaximumFlowLength;
                    metrics["knitLines"] = flow.KnitLines.Count;
                    metrics["cosmeticKnitLines"] = cosmeticKnits;
                    metrics["gateBalance"] = balance;
                    utility = Utility.Weighted((coverage, .25), (1 / (1 + flow.MaximumFlowRatio / intent.Policy.MaximumFlowRatio), .25),
                        (1 / (1 + flow.MaximumFlowLength / scale), .15), (1d / (1 + flow.KnitLines.Count), .10),
                        (1d / (1 + cosmeticKnits), .15), (balance, .10));
                }
            }
            return Candidate(id, description, metrics, reasons, string.Join("\n", gates.Select(GateDeclaration)), utility) with { GateLayout = gates };
        }
    }

    public static MoldSuggestionEvidence Ejector(MoldIntent intent, BrepMeshRays mesh, Vector3D pull, double scale,
        IReadOnlyList<MoldFaceEvidence> faces, IReadOnlyDictionary<int, (Point3D Centroid, Vector3D Normal, double Area)[]> triangles,
        Point3D projectedCentroid, MoldSuggestionEvidence? gateSuggestion,
        Func<MoldIntent, MoldLayout.Review> check)
    {
        const string method = "Samples flat core faces and neighborhoods of rib roots, trimmed junctions and standoff bases. Uses the Mold footprint and clearance check, including separation from authored and selected gates. Utility weighs deep-feature coverage, centroid balance, pin count and spacing. Candidate layouts use at least two pins.";
        var authored = intent.Ejectors ?? [];
        var authoredGates = intent.Gates ?? [];
        var gateKeepOut = authoredGates.Concat(gateSuggestion?.Selected?.GateLayout ?? []).Distinct().ToArray();
        var count = int.Max(2, authored.Count);
        var diameter = authored.Count == 0 ? 4 : authored.Max(p => p.Diameter);
        var (u, v) = MoldLayout.Across(pull);
        var features = (intent.Interior ?? []).ToLookup(f => f.Name, StringComparer.Ordinal);
        var roots = features.SelectMany(named => named).Where(f => f.Footprint.Any(l => l.IsOuter && l.Points.Length > 0))
            .SelectMany(f =>
            {
                var p = f.Footprint.First(l => l.IsOuter && l.Points.Length > 0).Points;
                var origin = new Point3D(f.Origin[0], f.Origin[1], f.Origin[2]);
                var x = new Vector3D(f.AxisX[0], f.AxisX[1], f.AxisX[2]);
                var y = new Vector3D(f.AxisY[0], f.AxisY[1], f.AxisY[2]);
                var z = new Vector3D(f.AxisZ[0], f.AxisZ[1], f.AxisZ[2]);
                var middle = new[] { p.Average(q => q[0]), p.Average(q => q[1]) };
                var seeds = f.Kind == "Rib" ? Evenly(p, 6).Append(middle) : [middle];
                return seeds.Select(q => new EjectionTarget(origin + x * q[0] + y * q[1] + z * f.Root, f.Height, f.RootThickness));
            }).ToArray();
        var junctions = new List<EjectionTarget>();
        foreach (var face in faces)
        {
            var origin = intent.ComposeFaceOrigins?.GetValueOrDefault(face.FaceId);
            if (origin is not { Role: ComposeFaceRole.Side, TrimmedBy: { Count: > 0 } neighbors }
                || features[origin.Operation].ToArray() is not [{ Kind: "Rib" } feature]
                || !neighbors.Any(features.Contains)) continue;
            var axis = new Vector3D(feature.AxisZ[0], feature.AxisZ[1], feature.AxisZ[2]);
            var root = new Point3D(feature.Origin[0], feature.Origin[1], feature.Origin[2]) + axis * feature.Root;
            var at = face.Representative + axis * (root - face.Representative).Dot(axis);
            junctions.Add(new(at, feature.Height, feature.RootThickness));
        }
        var targets = roots.Concat(junctions).ToArray();
        var candidates = new List<MoldSuggestionCandidate>();
        var declared = authored.Count == 0 ? null : Review("authored", "Authored pins", authored);
        if (declared is not null) candidates.Add(declared);

        var seats = new List<Point3D>();
        var rejected = new List<MoldSuggestionCandidate>();
        var flat = faces.Where(f => f.Side == MoldFaceSide.Negative && f.Surface == "Plane" && f.MinimumDraftDegrees >= 89)
            .OrderByDescending(f => f.Area).ThenBy(f => f.FaceId).Take(16);
        var flatSites = flat.SelectMany(f =>
        {
            var centre = f.Representative;
            var spread = double.Sqrt(f.Area) / 4;
            var alongU = u * spread;
            var alongV = v * spread;
            var nearby = new[] { centre + alongU + alongV, centre + alongU - alongV, centre - alongU + alongV, centre - alongU - alongV };
            return nearby.Select(SeatAt).Concat(Evenly(triangles[f.FaceId], 8).Select(t => t.Centroid)).Prepend(centre);
        });
        var rootSites = Evenly(roots.OrderByDescending(f => f.Weight).ToArray(), 12)
            .Concat(Evenly(junctions, 6)).SelectMany(f =>
        {
            var offset = diameter / 2 + intent.Policy.EjectorClearance + f.Radius;
            return new[] { f.At, f.At + u * offset, f.At - u * offset, f.At + v * offset, f.At - v * offset }
                .Select(SeatAt);
        });
        foreach (var at in Evenly(flatSites.Distinct().ToArray(), 48).Concat(rootSites).Select(AuthoredPoint).Distinct())
        {
            var pin = new MoldEjectorIntent("seat", at, diameter);
            var tested = check(intent with { Gates = null, Ejectors = [pin] }).Ejectors[0];
            var problem = tested.Problem ?? (tested.Cosmetic ? "The pin touches a cosmetic face." : null);
            if (problem is null && gateKeepOut.Any(g => Touches(g.At, g.Size, pin, intent.Policy.EjectorClearance)))
                problem = "The pin is too close to a gate.";
            if (problem is null) seats.Add(at);
            else rejected.Add(Candidate($"seat-{rejected.Count + 1}", $"Seat at {Format(at)}", [], [problem], EjectorDeclaration(pin)));
        }

        // Farthest-point layouts from several starts keep the search bounded and give JudgmentEngine distinct layouts.
        foreach (var start in Evenly(seats, 12))
        {
            var points = new List<Point3D> { start };
            while (points.Count < count)
            {
                var next = seats.Select(p => (At: p, Distance: points.Min(q => AcrossDistance(p, q))))
                    .OrderByDescending(p => p.Distance).First();
                if (next.Distance < diameter + intent.Policy.EjectorClearance) break;
                points.Add(next.At);
            }
            var pins = points.Select((p, i) => i < authored.Count
                ? authored[i] with { At = p, Diameter = diameter }
                : new MoldEjectorIntent(NewPinName(i + 1), p, diameter)).ToArray();
            candidates.Add(Review($"layout-{candidates.Count + 1}", "Sampled pin layout", pins));
        }
        candidates.AddRange(rejected);
        if (seats.Count == 0)
            candidates.Add(Candidate("sites", "Ejector seats", [], ["No eligible flat core seat was found."], ""));
        return Select(MoldSuggestionKind.Ejector, method, declared, candidates);

        // A generated name must not collide with any retained authored name.
        string NewPinName(int start)
        {
            var name = $"suggestedPin{start}";
            while (authored.Any(p => p.Name == name)) name += "_";
            return name;
        }

        double AcrossDistance(Point3D a, Point3D b)
        {
            var d = a - b;
            return (d - pull * d.Dot(pull)).Length;
        }

        Point3D SeatAt(Point3D at)
        {
            var start = at - pull * scale * 2;
            return mesh.Nearest(start, pull, 0) is { } hit ? start + pull * hit.Distance : at;
        }

        MoldSuggestionCandidate Review(string id, string description, IReadOnlyList<MoldEjectorIntent> pins)
        {
            var evidence = check(intent with { Gates = null, Ejectors = pins }).Ejectors;
            var reasons = new List<string>();
            if (pins.Count < count) reasons.Add($"Only {pins.Count} separated pins fit. The layout needs {count}.");
            reasons.AddRange(evidence.Where(p => p.Problem is not null || p.Cosmetic)
                .Select(p => $"{p.Name} {p.Problem ?? "touches a cosmetic face"}."));
            var keepOut = id == "authored" ? authoredGates : gateKeepOut;
            reasons.AddRange(pins.Where(pin => keepOut.Any(g => Touches(g.At, g.Size, pin, intent.Policy.EjectorClearance)))
                .Select(pin => $"{pin.Name} is too close to a gate."));
            var minimumSpacing = scale;
            for (var i = 0; i < pins.Count; i++)
                for (var j = i + 1; j < pins.Count; j++)
                {
                    var spacing = AcrossDistance(pins[i].At, pins[j].At);
                    minimumSpacing = double.Min(minimumSpacing, spacing);
                    if (spacing + 1e-9 < (pins[i].Diameter + pins[j].Diameter) / 2 + intent.Policy.EjectorClearance)
                        reasons.Add($"{pins[i].Name} and {pins[j].Name} overlap or leave too little clearance.");
                }
            var centroid = new Point3D(pins.Average(p => p.At.X), pins.Average(p => p.At.Y), pins.Average(p => p.At.Z));
            var offset = AcrossDistance(centroid, projectedCentroid);
            var coverage = targets.Length == 0 ? 1 : targets.Sum(f =>
                f.Weight * (1 - Utility.Clamp01(pins.Min(p => AcrossDistance(p.At, f.At)) / (scale / 2)))) / targets.Sum(f => f.Weight);
            var metrics = new Dictionary<string, double>
            {
                ["featureCoverage"] = coverage, ["centroidOffset"] = offset, ["minimumSpacing"] = minimumSpacing, ["count"] = pins.Count,
            };
            var utility = Utility.Weighted((coverage, .40), (1 - Utility.Clamp01(offset / (scale / 2)), .30),
                (Utility.Clamp01(pins.Count / 2d), .10), (Utility.Clamp01(minimumSpacing / (scale / 2)), .20));
            return Candidate(id, description, metrics, reasons, string.Join("\n", pins.Select(EjectorDeclaration)), utility);
        }
    }

    public static MoldSuggestionEvidence Parting(Vector3D pull, IReadOnlyList<MoldPartingLoop> loops, IEnumerable<double> silhouetteHeights,
        double? authoredHeight, double tolerance, Func<double, string?> checkSplit)
    {
        const string method = "Uses opposite-pull edge loops and straddling silhouettes. All extents must fit one plane perpendicular to the pull. Crossing faces use the Mold insert splitter.";
        var extents = loops.Where(l => l.Kind != MoldPartingLoopKind.ShutOff)
            .SelectMany(l => new[] { l.MinimumHeight, l.MaximumHeight })
            .Concat(silhouetteHeights).ToArray();
        var checkedSplits = new Dictionary<double, string?>();
        var candidates = new List<MoldSuggestionCandidate>();
        var declared = authoredHeight is { } h ? Review("authored", "Authored parting plane", h) : null;
        if (declared is not null) candidates.Add(declared);
        if (extents.Length > 0)
            candidates.Add(Review("silhouette", "Silhouette plane", (extents.Min() + extents.Max()) / 2));
        if (candidates.Count == 0)
            candidates.Add(Candidate("silhouette", "Silhouette plane", [], ["No unique silhouette height was found."], ""));
        return Select(MoldSuggestionKind.Parting, method, declared, candidates);

        MoldSuggestionCandidate Review(string id, string description, double height)
        {
            var reasons = new List<string>();
            double? error = extents.Length == 0 ? null : extents.Max(z => double.Abs(z - height));
            if (error is null) reasons.Add("No unique silhouette height was found.");
            else if (extents.Max() - extents.Min() > tolerance)
                reasons.Add("The silhouette leaves a single plane. Stepped or contoured parting is unsupported.");
            else if (error > tolerance)
                reasons.Add("This plane misses the silhouette.");
            else
            {
                if (!checkedSplits.TryGetValue(height, out var refusal))
                    checkedSplits.Add(height, refusal = checkSplit(height));
                if (refusal is not null) reasons.Add(refusal);
            }
            var metrics = new Dictionary<string, double> { ["height"] = height };
            if (error is { } offset)
            {
                metrics["minimumSilhouetteHeight"] = extents.Min();
                metrics["maximumSilhouetteHeight"] = extents.Max();
                metrics["maximumSilhouetteOffset"] = offset;
            }
            return Candidate(id, description, metrics, reasons,
                $"parting: Plane {{ origin: {Format(Point3D.Origin + pull * height)} }}", 1);
        }
    }

    private static MoldSuggestionEvidence Select(MoldSuggestionKind kind, string method, MoldSuggestionCandidate? declared,
        IReadOnlyList<MoldSuggestionCandidate> candidates)
    {
        var choices = candidates.Select((candidate, i) => new JudgmentCandidate<IReadOnlyList<MoldSuggestionCandidate>>(candidate.Id,
            sites => sites[i].Eligible, sites => sites[i].Utility!.Value, sites => string.Join("; ", sites[i].Rejections), i)).ToArray();
        var result = new JudgmentEngine<IReadOnlyList<MoldSuggestionCandidate>>().Evaluate(candidates, choices);
        var winner = result.Selection is { } selected ? candidates.Single(c => c.Id == selected.Candidate.Name) : null;
        var status = winner is null ? MoldSuggestionStatus.Unavailable : declared is null ? MoldSuggestionStatus.Proposed
            : winner.Id == declared.Id ? MoldSuggestionStatus.Declared : MoldSuggestionStatus.Differs;
        return new(kind, status, method, winner, declared, candidates);
    }

    private static MoldSuggestionCandidate Candidate(string id, string description, Dictionary<string, double> metrics,
        List<string> reasons, string declarations, double? utility = null) =>
        new(id, description, reasons.Count == 0 && utility.HasValue, reasons.Count == 0 ? utility : null, metrics, reasons, declarations);

    internal static IEnumerable<T> Evenly<T>(IReadOnlyList<T> items, int limit) =>
        Enumerable.Range(0, int.Min(items.Count, limit)).Select(i => items[(int)((long)i * items.Count / int.Min(items.Count, limit))]);

    private static bool Touches(Point3D gatePoint, double? size, MoldEjectorIntent pin, double clearance) =>
        (gatePoint - pin.At).Length < ((size ?? 1) + pin.Diameter) / 2 + clearance;

    private static string GateDeclaration(MoldGateIntent g) =>
        $"Gate {g.Name} {{ kind: {g.Kind}; at: {Format(g.At)}{(g.Size is { } size ? $"; size: {Mm(size)}" : "")} }}";

    private static string EjectorDeclaration(MoldEjectorIntent p) =>
        $"Ejector {p.Name} {{ at: {Format(p.At)}; diameter: {Mm(p.Diameter)} }}";

    private static Point3D AuthoredPoint(Point3D p) => new(double.Round(p.X, 9), double.Round(p.Y, 9), double.Round(p.Z, 9));

    private static string Format(Point3D p) => $"[{Mm(p.X)}, {Mm(p.Y)}, {Mm(p.Z)}]";

    private static string Mm(double mm) => mm.ToString("0.#########", CultureInfo.InvariantCulture) + "mm";
}
