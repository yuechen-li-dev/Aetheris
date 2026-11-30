using System.Globalization;
using System.Text;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.PlasticShell;

/// <summary>
/// <c>AutoRib name { supports: [...]; gate: g }</c> in a Mold: a rib network between round standoffs of the part,
/// chosen by the Judgment Engine and emitted as ordinary <c>Rib</c> declarations. The Mold never adds geometry to the
/// part; the ribs it selects are written out for the part, and the report says, rib by rib, whether the part declares
/// them yet.
/// <para>
/// Three networks are tried: the perimeter ring around the supports, a fan from the support nearest the gate, and the
/// shortest tree joining them. Every rib runs from one standoff's wall to the other's, as wide as the policy's rib share
/// of the nominal wall, at most its rib height, and at its supports' draft unless the request names one (a rib meets a
/// standoff along a straight line only when both are vertical, or the kernel refuses the junction). A network is eligible when each of its ribs fits
/// the boss walls it ends in, clears the other standoffs, is at least two walls long between them, is not kept out, and
/// hangs from the closed end inside the cavity along its whole length (cast from its tip toward the closed end, the
/// first surface met is the closed end, a rib height away), and the part builds with its ribs declared: the network is
/// spliced into the part's source and compiled, so what AutoRib emits always builds. Among eligible networks the highest utility wins: support
/// (the supports joined into one, and redundancy), flow (ribs near the gate fill early), sink (fewer ribs meeting at one
/// boss), total length and simplicity. Ties go to declaration order of the candidates, then their names.
/// </para>
/// </summary>
internal static class MoldAutoRib
{
    public const string Declared = "Declared";
    public const string Proposed = "Proposed";
    public const string Differs = "Differs";
    private static readonly string[] CandidateIds = ["perimeter-ring", "gate-fan", "shortest-tree"];

    private sealed record Support(string Name, FirmamentInteriorFeatureReport Report, double X, double Y, double Outer, double? Core);

    public static IReadOnlyList<MoldAutoRibEvidence> Judge(MoldIntent intent, MoldMeshRays mesh, double nominal, double tolerance,
        List<MoldDiagnostic> diagnostics)
    {
        var result = new List<MoldAutoRibEvidence>();
        var interior = intent.Interior ?? [];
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
            if (supports.Count < 2) { Invalid("needs at least two supports."); continue; }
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
            var width = policy.RibThicknessRatio * nominal;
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

            var candidates = new List<MoldAutoRibCandidate>();
            foreach (var (id, edges) in new[] { (CandidateIds[0], ring), (CandidateIds[1], fan), (CandidateIds[2], tree) })
            {
                var rejections = new List<string>();
                var ribs = new List<MoldAutoRibRib>();
                foreach (var (a, b) in edges)
                {
                    var (from, to) = string.CompareOrdinal(a.Name, b.Name) <= 0 ? (a, b) : (b, a);
                    var rib = Rib(request.Name, from, to, width, height, draft);
                    ribs.Add(rib);
                    rejections.AddRange(Check(rib, from, to, supports, interior, frame, tip, downward, height, nominal, mesh, tolerance));
                }
                if (request.KeepOut.Contains(id, StringComparer.Ordinal)) rejections.Add("kept out");
                // The part must build with them: splice the ribs it does not declare yet and compile.
                if (rejections.Count == 0 && intent.Source is { } source && ribs.Where(r => Status(r, interior) == Proposed).ToArray() is { Length: > 0 } missingRibs)
                {
                    var (p, r) = Emit(missingRibs);
                    var spliced = Splice(source, intent.PartName, first.Host, p, r);
                    if (spliced is null) rejections.Add($"Compose {first.Host} of part {intent.PartName} was not found to declare the ribs in");
                    else if (BuildFailure(spliced, intent.SourceDirectory) is { } failure) rejections.Add($"the part does not build with these ribs: {failure}");
                }
                var degree = supports.ToDictionary(s => s.Name, s => edges.Count(e => e.Item1 == s || e.Item2 == s));
                var connected = Connected(supports, edges) / (double)supports.Count;
                var support = Utility.Weighted((connected, .7), (double.Min(1, edges.Length / (double)supports.Count), .3));
                var flow = gateAt is { } at ? 1 - double.Min(1, edges.Average(e => double.Hypot((e.Item1.X + e.Item2.X) / 2 - at.X, (e.Item1.Y + e.Item2.Y) / 2 - at.Y)) / ringLength * 2) : double.NaN;
                var sink = Utility.Clamp01(1 - degree.Values.Max() / (double)supports.Count);
                var length = edges.Sum(e => Distance(e.Item1, e.Item2));
                var complexity = double.Min(1, edges.Length / (2d * supports.Count));
                var utility = Utility.Weighted((support, .30), (flow, .25), (sink, .15), (1 - double.Min(1, length / (2 * ringLength)), .20), (1 - complexity, .10));
                candidates.Add(new(id, rejections.Count == 0, support, double.IsNaN(flow) ? null : flow, sink, length, complexity, utility, ribs, rejections.Distinct().ToArray()));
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
            // The selected ribs, against what the part declares.
            var ribsWithStatus = selected.Ribs.Select(r => r with { Status = Status(r, interior) }).ToArray();
            var (profiles, declarations) = Emit(ribsWithStatus);
            var pending = ribsWithStatus.Where(r => r.Status == Proposed).ToArray();
            string? partSource = null;
            if (pending.Length > 0 && intent.Source is { } original) { var (pp, rr) = Emit(pending); partSource = Splice(original, intent.PartName, first.Host, pp, rr); }
            var missing = ribsWithStatus.Where(r => r.Status != Declared).ToArray();
            if (missing.Length > 0)
                diagnostics.Add(new(MoldDiagnosticCodes.AutoRibProposed, Severity(intent.Stage),
                    $"AutoRib {request.Name} selects the {selected.Id} network (utility {selected.Utility:0.###}); part {intent.PartName} "
                    + string.Join(", ", missing.Select(r => r.Status == Differs ? $"declares {r.Name} differently" : $"does not declare {r.Name}"))
                    + $". Add the report's declarations to {first.Host}: the profiles at the Model's top level, the Ribs in the Compose.", $"autorib:{request.Name}"));
            result.Add(new(request.Name, first.Host, candidates, selected.Id, rejected, Basis, ribsWithStatus, profiles, declarations) { PartSource = partSource });
        }
        return result;
    }

    private const string Basis = "Eligibility (boss-wall fit, clearance from other standoffs, two walls of length, keepOut, the rib hanging from the closed end inside the cavity, and the part building with the ribs declared), then utility: support 0.30, flow 0.25, sink 0.15, length 0.20, simplicity 0.10; ties by candidate order.";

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

    private static MoldAutoRibRib Rib(string network, Support from, Support to, double width, double height, double draft)
    {
        var length = Distance(from, to);
        var (ux, uy) = ((to.X - from.X) / length, (to.Y - from.Y) / length);
        var (a, b) = (EndAt(from), EndAt(to));
        return new($"{network}_{from.Name}_{to.Name}", from.Name, to.Name, [from.X + ux * a, from.Y + uy * a], [to.X - ux * b, to.Y - uy * b], width, height, draft, Proposed);
    }

    private static IEnumerable<string> Check(MoldAutoRibRib rib, Support from, Support to, IReadOnlyList<Support> supports, IReadOnlyList<FirmamentInteriorFeatureReport> interior,
        (Point3D Origin, Vector3D X, Vector3D Y, Vector3D Z) frame, double tip, bool downward, double height, double nominal, MoldMeshRays mesh, double tolerance)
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
        foreach (var other in supports.Where(s => s != from && s != to))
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
        double R(double v) => double.Round(v, 4);
        return [[R(rib.Start[0] - nx), R(rib.Start[1] - ny)], [R(rib.End[0] - nx), R(rib.End[1] - ny)], [R(rib.End[0] + nx), R(rib.End[1] + ny)], [R(rib.Start[0] + nx), R(rib.Start[1] + ny)]];
    }

    /// <summary>Declared: the part has an interior Rib of that name with the emitted footprint, height and draft.</summary>
    private static string Status(MoldAutoRibRib rib, IReadOnlyList<FirmamentInteriorFeatureReport> interior)
    {
        var declared = interior.FirstOrDefault(f => f.Name == rib.Name && f.Kind == "Rib");
        if (declared is null) return Proposed;
        var outer = declared.Footprint.Where(l => l.IsOuter).ToArray();
        var corners = Corners(rib);
        var same = outer.Length == 1 && declared.Footprint.Count == 1 && outer[0].Points.Length == 4
            && corners.All(c => outer[0].Points.Any(p => double.Hypot(p[0] - c[0], p[1] - c[1]) < 1e-6))
            && double.Abs(declared.Height - double.Round(rib.Height, 4)) < 1e-6 && double.Abs(declared.DraftDegrees - double.Round(rib.DraftDegrees, 4)) < 1e-6;
        return same ? Declared : Differs;
    }

    private static (string Profiles, string Ribs) Emit(IReadOnlyList<MoldAutoRibRib> ribs)
    {
        static string N(double v) => double.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);
        var profiles = new StringBuilder();
        var declarations = new StringBuilder();
        foreach (var rib in ribs)
        {
            var points = string.Join(", ", Corners(rib).Select(c => $"[{N(c[0])}mm, {N(c[1])}mm]"));
            profiles.Append($"  Polygon2 {rib.Name}_outline {{ points: [{points}] }}\n");
            profiles.Append($"  Profile {rib.Name}_footprint {{ Loop Outer {{ {rib.Name}_outline |> TraceLoop }} }}\n");
            declarations.Append($"    Rib {rib.Name} {{ profile: {rib.Name}_footprint; height: {N(rib.Height)}mm; draft: {N(rib.DraftDegrees)}deg }}\n");
        }
        return (profiles.ToString(), declarations.ToString());
    }

    /// <summary>
    /// The source with the profiles inserted before the Compose and the Ribs at the end of its body, each at the start
    /// of a line. Null when the part's Compose is not found.
    /// </summary>
    internal static string? Splice(string source, string part, string host, string profiles, string ribs)
    {
        var document = FirmamentSyntaxParser.Parse(source).Document;
        var model = document.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Type.Name.Text == "Model" && d.Name?.Text == part);
        var compose = model?.Body?.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Name?.Text == host && d.Body is not null);
        if (compose?.Body is not { } body) return null;
        int LineStart(int at) { while (at > 0 && source[at - 1] != '\n') at--; return at; }
        var close = LineStart(body.Span.Start + body.Span.Length - 1);
        var open = LineStart(compose.Span.Start);
        return source[..open] + profiles + source[open..close] + ribs + source[close..];
    }

    /// <summary>The first error building the part of a Mold source (the Mold block blanked), or null when it builds.</summary>
    private static string? BuildFailure(string source, string? directory)
    {
        var document = FirmamentSyntaxParser.Parse(source).Document;
        var mold = document.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Type.Name.Text == "Mold");
        var part = mold is null ? source : string.Concat(source.AsSpan(0, mold.Span.Start), new string(' ', mold.Span.Length), source.AsSpan(mold.Span.Start + mold.Span.Length));
        var built = FirmamentBuildAndExport.CompileSource(part, directory);
        return built.IsSuccess ? null : built.Diagnostics.FirstOrDefault()?.Message ?? "the build failed";
    }
}
