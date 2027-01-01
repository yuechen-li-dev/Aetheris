using Aetheris.Kernel.Core.Brep.Queries;
using System.Globalization;
using System.Text;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.PlasticShell;

/// <summary>Proposes bounded rib networks and qualifies the exact source of each edit through Mold.</summary>
internal static class MoldAutoRib
{
    public const string Declared = "Declared";
    public const string Proposed = "Proposed";
    public const string Differs = "Differs";
    private static readonly string[] CandidateIds = ["perimeter-ring", "gate-fan", "shortest-tree"];

    private sealed record Support(string Name, FirmamentInteriorFeatureReport Report, double X, double Y, double Outer, double? Core);

    public static IReadOnlyList<MoldAutoRibEvidence> Judge(MoldIntent intent, BrepMeshRays mesh, MoldMeasurements baseline, double tolerance,
        IReadOnlyList<MoldLayout.Finding> layout, MoldFlowEvidence? baselineFlow, List<MoldDiagnostic> diagnostics)
    {
        var result = new List<MoldAutoRibEvidence>();
        var interior = intent.Interior ?? [];
        var nominal = baseline.NominalWall;
        var baselineErrors = diagnostics.Where(d => d.Severity == PlasticDiagnosticSeverity.Error).ToList();
        if (intent.Source is { } source && intent.Requirements is { Count: > 0 } requirements)
            MoldFirmament.CheckRequirements(source, requirements, baseline, baselineErrors, intent.MoldName);
        foreach (var request in intent.AutoRibs ?? [])
        {
            void Invalid(string message) => diagnostics.Add(new(MoldDiagnosticCodes.AutoRibInvalid, PlasticDiagnosticSeverity.Error, $"AutoRib {request.Name}: {message}", $"autorib:{request.Name}"));
            var supports = new List<Support>();
            foreach (var name in request.Supports)
            {
                var feature = interior.FirstOrDefault(f => f.Name == name);
                if (feature is null) { Invalid($"{name} is not a Standoff of part {intent.PartName}; supports are its standoffs."); continue; }
                if (feature.Kind != "Standoff") { Invalid($"{name} is a {feature.Kind}; supports are standoffs."); continue; }
                if (Round(feature) is not { } round) { Invalid($"standoff {name} is not round; AutoRib joins round standoffs."); continue; }
                supports.Add(round);
            }
            if (supports.Count != request.Supports.Count) continue;
            if (supports.Count < 2 || supports.Distinct().Count() != supports.Count)
            { Invalid("needs at least two distinct supports, listed once each."); continue; }
            var links = supports.SelectMany((a, i) => supports.Skip(i + 1)
                .Select(b => (Name: RibName(request.Name, a, b), Length: Distance(a, b)))).ToArray();
            if (links.Any(link => link.Length <= 1e-9) || links.Select(link => link.Name).Distinct(StringComparer.Ordinal).Count() != links.Length)
            { Invalid("supports must have distinct centers and produce distinct generated rib names."); continue; }
            var first = supports[0].Report;
            if (supports.Any(s => s.Report.Host != first.Host || double.Abs(s.Report.Root - first.Root) > 1e-9 || !SameFrame(s.Report, first)))
            { Invalid("its supports must grow from the same closed end of one hollow body."); continue; }
            MoldGateIntent? gate = null;
            if (request.Gate is { } gateName && (gate = intent.Gates?.FirstOrDefault(g => g.Name == gateName)) is null)
            { Invalid($"gate {gateName} is not declared in Mold {intent.MoldName}."); continue; }
            foreach (var unknown in request.KeepOut.Except(CandidateIds, StringComparer.Ordinal))
                Invalid($"keepOut {unknown} is not a candidate network; the candidates are {string.Join(", ", CandidateIds)}.");
            if (request.KeepOut.Except(CandidateIds, StringComparer.Ordinal).Any()) continue;

            var policy = intent.Policy;
            var maximumWidth = policy.RibThicknessRatio * nominal;
            var width = request.Width ?? maximumWidth;
            if (width <= 0 || width > maximumWidth + 1e-9)
            { Invalid($"width {width:G9} mm must be positive and at most {maximumWidth:G9} mm under {policy.Name}'s rib rule."); continue; }
            var height = request.Height ?? double.Min(policy.RibHeightRatio * nominal, supports.Min(s => s.Report.Height));
            // The supports' own draft, when they share one: the junction that builds.
            var supportDrafts = supports.Select(v => v.Report.DraftDegrees).Distinct().ToArray();
            var draft = request.DraftDegrees ?? (supportDrafts.Length == 1 ? supportDrafts[0] : policy.MinimumRibDraftDegrees);
            var downward = first.Tip < first.Root;
            var tip = first.Root + (downward ? -height : height);
            var frame = Frame(first);
            (double X, double Y)? gateAt = gate is null ? null : Local(frame, gate.At);

            var ordered = supports.OrderBy(s => double.Atan2(s.Y - supports.Average(v => v.Y), s.X - supports.Average(v => v.X))).ThenBy(s => s.Name, StringComparer.Ordinal).ToArray();
            var ring = ordered.Length == 2 ? [(ordered[0], ordered[1])] : ordered.Select((s, i) => (s, ordered[(i + 1) % ordered.Length])).ToArray();
            var root = gateAt is { } g ? supports.OrderBy(s => double.Hypot(s.X - g.X, s.Y - g.Y)).ThenBy(s => s.Name, StringComparer.Ordinal).First() : ordered[0];
            var fan = supports.Where(s => s != root).OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => (root, s)).ToArray();
            var tree = ShortestTree(supports);
            var ringLength = ring.Sum(e => Distance(e.Item1, e.Item2));

            var owned = (request.ReplaceRibs ?? []).ToHashSet(StringComparer.Ordinal);
            var planned = links.ToDictionary(link => link.Name, link => link.Length, StringComparer.Ordinal);
            var hostFeatures = interior.Where(f => f.Host == first.Host).ToArray();
            var declaredNames = hostFeatures.Where(f => f.Kind == "Rib" && planned.ContainsKey(f.Name)).Select(f => f.Name).ToArray();
            var otherSupports = hostFeatures.Where(f => f.Kind == "Standoff" && SameFrame(f, first)).Select(Round).OfType<Support>().ToArray();
            var badOwnership = owned.Where(name => !planned.ContainsKey(name)
                || interior.Any(f => f.Name == name && (f.Kind != "Rib" || f.Host != first.Host))).ToArray();
            if (badOwnership.Length > 0)
            { Invalid($"replaceRibs only accepts this network's generated rib names in {first.Host}: {string.Join(", ", badOwnership)}."); continue; }

            var sources = new Dictionary<string, (string Source, string Profiles, string Ribs)>(StringComparer.Ordinal);
            var candidates = new List<MoldAutoRibCandidate>();
            foreach (var (id, edges) in new[] { (CandidateIds[0], ring), (CandidateIds[1], fan), (CandidateIds[2], tree) })
            {
                var rejections = new List<string>();
                var ribs = new List<MoldAutoRibRib>();
                foreach (var (a, b) in edges)
                {
                    var (from, to) = string.CompareOrdinal(a.Name, b.Name) <= 0 ? (a, b) : (b, a);
                    var rib = Rib(request.Name, from, to, width, height, draft);
                    rib = rib with { Status = Status(rib, first.Host, interior) };
                    ribs.Add(rib);
                    rejections.AddRange(Check(rib, from, to, otherSupports, hostFeatures, frame, tip, downward, height, nominal, mesh, tolerance));
                    if (rib.Status == Differs && !owned.Contains(rib.Name))
                        rejections.Add($"{rib.Name}: the authored rib differs; add its name to replaceRibs to authorize editing it");
                }
                if (request.KeepOut.Contains(id, StringComparer.Ordinal)) rejections.Add("kept out");

                var pending = ribs.Where(r => r.Status != Declared).ToArray();
                var retained = ribs.Where(r => r.Status == Declared).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
                var remove = declaredNames.Where(name => owned.Contains(name) && !retained.Contains(name)).ToHashSet(StringComparer.Ordinal);
                var active = declaredNames.Where(name => !remove.Contains(name)).Union(ribs.Select(r => r.Name), StringComparer.Ordinal).ToArray();
                MoldAutoRibReview? review = null;
                if (rejections.Count == 0)
                {
                    if (pending.Length == 0 && remove.Count == 0)
                        review = Review(baseline, baselineFlow, diagnostics);
                    else if (intent.Source is not { } original || intent.ReviewAutoRib is not { } compile)
                        rejections.Add("no authored source and Mold compiler are available to qualify this edit");
                    else if (Splice(original, intent.PartName, first.Host, pending, remove) is not { } spliced)
                        rejections.Add($"Compose {first.Host} of part {intent.PartName} was not found to declare the ribs in");
                    else
                    {
                        var built = compile(spliced.Source);
                        if (built.Report?.Measurements is not { } measured)
                            rejections.Add($"the part does not build with these ribs: {built.Diagnostics.FirstOrDefault(d => d.Severity == PlasticDiagnosticSeverity.Error)?.Message ?? "the Mold review failed"}");
                        else
                        {
                            review = Review(measured, built.Report.Flow, built.Diagnostics);
                            rejections.AddRange(NewFailures(built, baselineErrors, layout, first.Host, pending));
                            if (rejections.Count == 0) sources[id] = spliced;
                        }
                    }
                }
                var connected = Connected(supports, edges) / (double)supports.Count;
                var redundancy = double.Min(1, active.Length / (double)supports.Count);
                var flow = review?.Measurements.FlowRatio is { } ratio
                    ? (1 - (review.UnfilledFraction ?? 0)) / (1 + ratio / policy.MaximumFlowRatio) : double.NaN;
                var length = active.Sum(name => planned[name]);
                var complexity = double.Min(1, active.Length / (2d * supports.Count));
                var utility = Utility.Weighted((connected, .30), (redundancy, .15), (flow, .25), (1 - double.Min(1, length / (2 * ringLength)), .20), (1 - complexity, .10));
                candidates.Add(new(id, rejections.Count == 0, connected, double.IsNaN(flow) ? null : flow, length, complexity, utility,
                    ribs, rejections.Distinct().ToArray(), review, active, pending.Select(r => r.Name).ToArray(), remove.Order(StringComparer.Ordinal).ToArray()));
            }

            var engine = candidates.Select((c, i) => new JudgmentCandidate<IReadOnlyList<MoldAutoRibCandidate>>(c.Id, cs => cs[i].Eligible, cs => cs[i].Utility,
                cs => string.Join("; ", cs[i].Rejections), i)).ToArray();
            var judged = new JudgmentEngine<IReadOnlyList<MoldAutoRibCandidate>>().Evaluate(candidates, engine);
            var selected = judged.Selection is { } s ? candidates.Single(c => c.Id == s.Candidate.Name) : null;
            // Every ineligible candidate and why, whether or not another was selected (the engine keeps its
            // rejections only when nothing is).
            var rejected = candidates.Where(c => !c.Eligible).Select(c => $"{c.Id}: {string.Join("; ", c.Rejections)}").ToArray();
            if (selected is null)
            {
                diagnostics.Add(new(MoldDiagnosticCodes.AutoRibNoEligibleNetwork, Severity(intent.Stage),
                    $"AutoRib {request.Name}: no rib network between {string.Join(", ", request.Supports)} is eligible: {string.Join(" | ", rejected)}.", $"autorib:{request.Name}"));
                result.Add(new(request.Name, first.Host, candidates, null, rejected, Basis, [], null, null));
                continue;
            }
            var (profiles, declarations) = Emit(selected.Ribs);
            string? partSource = null;
            if (sources.TryGetValue(selected.Id, out var edit))
                (partSource, profiles, declarations) = (edit.Source, edit.Profiles, edit.Ribs);
            if (partSource is not null)
                diagnostics.Add(new(MoldDiagnosticCodes.AutoRibProposed, Severity(intent.Stage),
                    $"AutoRib {request.Name} selects the {selected.Id} network (utility {selected.Utility:0.###}); review the qualified source edit for {first.Host}.",
                    $"autorib:{request.Name}"));
            result.Add(new(request.Name, first.Host, candidates, selected.Id, rejected, Basis, selected.Ribs, profiles, declarations) { PartSource = partSource });
        }
        return result;
    }

    private const string Basis = "Eligibility uses boss-wall fit, floor clearance, keepOut and the compiled Mold review. Utility: connectivity 0.30, redundancy 0.15, voxel flow 0.25 when measured, length 0.20, simplicity 0.10. Connectivity and redundancy are graph measurements. Ties follow candidate order.";

    private static MoldAutoRibReview Review(MoldMeasurements measurements, MoldFlowEvidence? flow, IEnumerable<MoldDiagnostic> diagnostics) =>
        new(measurements, flow?.UnfilledFraction, flow?.VoxelSize, diagnostics.Select(d => d.Code).Distinct().ToArray());

    private static IEnumerable<string> NewFailures(MoldCompileResult built, IReadOnlyList<MoldDiagnostic> baseline,
        IReadOnlyList<MoldLayout.Finding> layout, string host, IReadOnlyList<MoldAutoRibRib> pending)
    {
        static (string, string?) Key(MoldDiagnostic d) => (d.Code, d.Entity?.StartsWith("face", StringComparison.Ordinal) == true ? null : d.Entity);
        var blockers = baseline.Select(Key).ToHashSet();
        var badSeats = layout.Select(f => (f.Code, f.Entity)).ToHashSet();
        var editedRibs = pending.Select(r => $"rib:{r.Name}").ToHashSet(StringComparer.Ordinal);
        foreach (var finding in built.Diagnostics)
        {
            if ((finding.Code is MoldDiagnosticCodes.GateMisplaced or MoldDiagnosticCodes.EjectorMisplaced
                    && !badSeats.Contains((finding.Code, finding.Entity!)))
                || (finding.Code is MoldDiagnosticCodes.RibTooThick or MoldDiagnosticCodes.RibTooTall
                    && finding.Entity is { } rib && editedRibs.Contains(rib))
                || (finding.Severity == PlasticDiagnosticSeverity.Error && !blockers.Contains(Key(finding))))
                yield return $"{finding.Code}: {finding.Message}";
        }
        foreach (var proposed in pending)
            if (Status(proposed, host, built.Intent?.Interior ?? []) != Declared)
                yield return $"{proposed.Name}: the compiled rib does not match the proposed geometry";
    }

    private static PlasticDiagnosticSeverity Severity(MoldStage stage) => stage == MoldStage.Tooling ? PlasticDiagnosticSeverity.Error : PlasticDiagnosticSeverity.Warning;

    /// <summary>A standoff whose outer loop (and core, if it has one) is a circle.</summary>
    private static Support? Round(FirmamentInteriorFeatureReport feature)
    {
        (double X, double Y, double R)? Circle(double[][] points)
        {
            var (cx, cy) = (points.Average(p => p[0]), points.Average(p => p[1]));
            var radii = points.Select(p => double.Hypot(p[0] - cx, p[1] - cy)).ToArray();
            return radii.Max() - radii.Min() <= 1e-6 * radii.Max() ? (cx, cy, radii.Average()) : null;
        }
        var outer = feature.Footprint.Where(l => l.IsOuter).ToArray();
        var cores = feature.Footprint.Where(l => !l.IsOuter).ToArray();
        if (outer.Length != 1 || cores.Length > 1 || Circle(outer[0].Points) is not { } o) return null;
        if (cores.Length == 0) return new(feature.Name, feature, o.X, o.Y, o.R, null);
        if (Circle(cores[0].Points) is not { } c || double.Hypot(c.X - o.X, c.Y - o.Y) > 1e-6 * o.R) return null;
        return new(feature.Name, feature, o.X, o.Y, o.R, c.R);
    }

    private static bool SameFrame(FirmamentInteriorFeatureReport a, FirmamentInteriorFeatureReport b) =>
        a.Origin.Zip(b.Origin).Concat(a.AxisX.Zip(b.AxisX)).Concat(a.AxisY.Zip(b.AxisY)).Concat(a.AxisZ.Zip(b.AxisZ)).All(p => double.Abs(p.First - p.Second) < 1e-9);

    private static (Point3D Origin, Vector3D X, Vector3D Y, Vector3D Z) Frame(FirmamentInteriorFeatureReport f) =>
        (new Point3D(f.Origin[0], f.Origin[1], f.Origin[2]), new Vector3D(f.AxisX[0], f.AxisX[1], f.AxisX[2]), new Vector3D(f.AxisY[0], f.AxisY[1], f.AxisY[2]), new Vector3D(f.AxisZ[0], f.AxisZ[1], f.AxisZ[2]));

    private static (double X, double Y) Local((Point3D Origin, Vector3D X, Vector3D Y, Vector3D Z) frame, Point3D p) => ((p - frame.Origin).Dot(frame.X), (p - frame.Origin).Dot(frame.Y));

    private static double Distance(Support a, Support b) => double.Hypot(b.X - a.X, b.Y - a.Y);

    /// <summary>A rib ends halfway into each boss wall (at half the radius of a solid standoff), off its core.</summary>
    private static double EndAt(Support s) => s.Core is { } core ? (s.Outer + core) / 2 : s.Outer / 2;

    private static string RibName(string network, Support a, Support b) =>
        string.CompareOrdinal(a.Name, b.Name) <= 0 ? $"{network}_{a.Name}_{b.Name}" : $"{network}_{b.Name}_{a.Name}";

    private static MoldAutoRibRib Rib(string network, Support from, Support to, double width, double height, double draft)
    {
        var length = Distance(from, to);
        var (ux, uy) = ((to.X - from.X) / length, (to.Y - from.Y) / length);
        var (a, b) = (EndAt(from), EndAt(to));
        return new(RibName(network, from, to), from.Name, to.Name, [from.X + ux * a, from.Y + uy * a], [to.X - ux * b, to.Y - uy * b], width, height, draft, Proposed);
    }

    private static IEnumerable<string> Check(MoldAutoRibRib rib, Support from, Support to, IReadOnlyList<Support> supports, IReadOnlyList<FirmamentInteriorFeatureReport> interior,
        (Point3D Origin, Vector3D X, Vector3D Y, Vector3D Z) frame, double tip, bool downward, double height, double nominal, BrepMeshRays mesh, double tolerance)
    {
        var (ux, uy) = ((to.X - from.X) / Distance(from, to), (to.Y - from.Y) / Distance(from, to));
        // Its corners lie in the boss walls: past the core, inside the outside.
        foreach (var s in new[] { from, to })
        {
            var corner = double.Hypot(EndAt(s), rib.Width / 2);
            if (corner > s.Outer + 1e-9 || s.Core is { } core && corner < core + 1e-9)
                yield return $"{rib.Name}: {rib.Width:0.###} mm is too wide to end in {s.Name}'s wall";
        }
        var clear = Distance(from, to) - from.Outer - to.Outer;
        if (clear < 2 * nominal - 1e-9) yield return $"{rib.Name}: {clear:0.###} mm between the standoffs, under two walls ({2 * nominal:0.###} mm)";
        foreach (var other in supports.Where(s => s.Name != from.Name && s.Name != to.Name))
        {
            var t = double.Clamp((other.X - from.X) * ux + (other.Y - from.Y) * uy, 0, Distance(from, to));
            if (double.Hypot(from.X + ux * t - other.X, from.Y + uy * t - other.Y) < other.Outer + rib.Width / 2)
                yield return $"{rib.Name}: runs through standoff {other.Name}";
        }
        // From its tip toward the closed end, between the standoffs, the first surface is the closed end a rib height
        // away. Points inside a declared interior feature (the rib itself, once declared, or one it crosses) are skipped.
        var start = Distance(from, to) > 0 ? from.Outer + 0.5 * nominal : 0;
        var end = Distance(from, to) - to.Outer - 0.5 * nominal;
        if (end <= start) yield break;
        var toward = frame.Z * (downward ? 1 : -1);
        var samples = int.Max(5, (int)double.Ceiling((end - start) / 2));
        for (var i = 0; i <= samples; i++)
        {
            var t = start + (end - start) * i / samples;
            var (x, y) = (from.X + ux * t, from.Y + uy * t);
            if (interior.Any(f => InFootprint(f, x, y))) continue;
            var p = frame.Origin + frame.X * x + frame.Y * y + frame.Z * tip;
            var hit = mesh.Crossings(p, toward, 1e-9).Where(c => c > 1e-9).DefaultIfEmpty(double.PositiveInfinity).Min();
            if (double.Abs(hit - height) > tolerance)
            {
                yield return double.IsPositiveInfinity(hit) ? $"{rib.Name}: leaves the part near ({x:0.##}, {y:0.##})"
                    : $"{rib.Name}: does not hang from the closed end near ({x:0.##}, {y:0.##}); it runs into material {hit:0.###} mm from its tip";
                yield break;
            }
        }
    }

    private static bool InFootprint(FirmamentInteriorFeatureReport feature, double x, double y)
    {
        var inside = false;
        foreach (var loop in feature.Footprint)
        {
            var p = loop.Points;
            for (int i = 0, j = p.Length - 1; i < p.Length; j = i++)
                if ((p[i][1] > y) != (p[j][1] > y) && x < (p[j][0] - p[i][0]) * (y - p[i][1]) / (p[j][1] - p[i][1]) + p[i][0]) inside = !inside;
        }
        return inside;
    }

    private static (Support, Support)[] ShortestTree(IReadOnlyList<Support> supports)
    {
        var joined = new List<Support> { supports.OrderBy(s => s.Name, StringComparer.Ordinal).First() };
        var edges = new List<(Support, Support)>();
        while (joined.Count < supports.Count)
        {
            var next = supports.Where(s => !joined.Contains(s)).SelectMany(s => joined.Select(j => (j, s)))
                .OrderBy(e => Distance(e.j, e.s)).ThenBy(e => e.j.Name, StringComparer.Ordinal).ThenBy(e => e.s.Name, StringComparer.Ordinal).First();
            edges.Add(next); joined.Add(next.s);
        }
        return edges.ToArray();
    }

    private static int Connected(IReadOnlyList<Support> supports, IReadOnlyList<(Support, Support)> edges)
    {
        var reached = new HashSet<Support> { supports[0] };
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (a, b) in edges)
                if (reached.Contains(a) != reached.Contains(b)) { reached.Add(a); reached.Add(b); changed = true; }
        }
        return reached.Count;
    }

    /// <summary>The rib's footprint as the emitted rectangle, rounded as it is written.</summary>
    private static double[][] Corners(MoldAutoRibRib rib)
    {
        var (dx, dy) = (rib.End[0] - rib.Start[0], rib.End[1] - rib.Start[1]);
        var length = double.Hypot(dx, dy);
        var (nx, ny) = (-dy / length * rib.Width / 2, dx / length * rib.Width / 2);
        return [[rib.Start[0] - nx, rib.Start[1] - ny], [rib.End[0] - nx, rib.End[1] - ny],
            [rib.End[0] + nx, rib.End[1] + ny], [rib.Start[0] + nx, rib.Start[1] + ny]];
    }

    /// <summary>Declared: the part has an interior Rib of that name with the emitted footprint, height and draft.</summary>
    private static string Status(MoldAutoRibRib rib, string host, IReadOnlyList<FirmamentInteriorFeatureReport> interior)
    {
        var declared = interior.FirstOrDefault(f => f.Name == rib.Name && f.Kind == "Rib" && f.Host == host);
        if (declared is null) return Proposed;
        var outer = declared.Footprint.Where(l => l.IsOuter).ToArray();
        var corners = Corners(rib);
        var same = outer.Length == 1 && declared.Footprint.Count == 1 && outer[0].Points.Length == 4
            && corners.All(c => outer[0].Points.Any(p => double.Hypot(p[0] - c[0], p[1] - c[1]) < 1e-6))
            && double.Abs(declared.Height - rib.Height) < 1e-6 && double.Abs(declared.DraftDegrees - rib.DraftDegrees) < 1e-6;
        return same ? Declared : Differs;
    }

    private static (string Profiles, string Ribs) Emit(IReadOnlyList<MoldAutoRibRib> ribs, HashSet<string>? names = null)
    {
        static string N(double value)
        {
            var shortValue = double.Round(value, 4);
            if (double.Abs(shortValue - value) <= 1e-12) value = shortValue;
            return value.ToString("0.#################", CultureInfo.InvariantCulture);
        }
        var profiles = new StringBuilder();
        var declarations = new StringBuilder();
        foreach (var rib in ribs)
        {
            var points = string.Join(", ", Corners(rib).Select(c => $"[{N(c[0])}mm, {N(c[1])}mm]"));
            var name = rib.Name;
            for (var suffix = 1; names is not null && (names.Contains(name + "_outline") || names.Contains(name + "_footprint")); suffix++)
                name = $"{rib.Name}_autorib{suffix}";
            names?.Add(name + "_outline");
            names?.Add(name + "_footprint");
            profiles.Append($"  Polygon2 {name}_outline {{ points: [{points}] }}\n");
            profiles.Append($"  Profile {name}_footprint {{ Loop Outer {{ {name}_outline |> TraceLoop }} }}\n");
            declarations.Append($"    Rib {rib.Name} {{ profile: {name}_footprint; height: {N(rib.Height)}mm; draft: {N(rib.DraftDegrees)}deg }}\n");
        }
        return (profiles.ToString(), declarations.ToString());
    }

    private static (string Source, string Profiles, string Ribs)? Splice(string source, string part, string host, IReadOnlyList<MoldAutoRibRib> pending, IReadOnlySet<string> remove)
    {
        var document = FirmamentSyntaxParser.Parse(source).Document;
        var model = document.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Type.Name.Text == "Model" && d.Name?.Text == part);
        if (model?.Body is not { } modelBody) return null;
        var declarations = modelBody.Statements.OfType<DeclarationSyntax>().ToArray();
        var compose = declarations.FirstOrDefault(d => d.Type.Name.Text == "Compose" && d.Name?.Text == host);
        if (compose?.Body is not { } body) return null;
        var names = declarations.Where(d => d.Name is not null).Select(d => d.Name!.Text).ToHashSet(StringComparer.Ordinal);
        var (profiles, ribs) = Emit(pending, names);
        int LineStart(int at)
        {
            var start = source.LastIndexOf('\n', at - 1) + 1;
            return source.AsSpan(start, at - start).Trim().IsEmpty ? start : at;
        }

        var edits = new List<(int Start, int Length, string Text)>();
        if (pending.Count > 0)
        {
            var open = LineStart(compose.Span.Start);
            var brace = body.Span.Start + body.Span.Length - 1;
            var close = LineStart(brace);
            edits.Add((open, 0, open == compose.Span.Start ? "\n" + profiles : profiles));
            edits.Add((close, 0, close == brace ? "\n" + ribs : ribs));
        }
        foreach (var rib in body.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Rib" && d.Name is { } name && remove.Contains(name.Text)))
        {
            var start = LineStart(rib.Span.Start);
            var end = rib.Span.Start + rib.Span.Length;
            if (start != rib.Span.Start)
            {
                var newline = source.IndexOf('\n', end);
                if (newline >= 0 && source.AsSpan(end, newline - end).Trim().IsEmpty) end = newline + 1;
            }
            edits.Add((start, end - start, ""));
        }

        foreach (var (start, length, text) in edits.OrderByDescending(e => e.Start))
            source = source.Remove(start, length).Insert(start, text);
        return (source, profiles, ribs);
    }
}
