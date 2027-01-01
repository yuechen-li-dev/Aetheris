using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Drawing;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.PlasticShell;
using Aetheris.SheetMetal;

namespace Aetheris.Modules.BuiltIn.Manufacturing;

public enum CheckProcess { Machining, SheetMetal, Molding, Additive }

public enum CheckStatus
{
    Pass,
    /// <summary>Outside the limit: makeable with care, cost or another tool.</summary>
    Warning,
    /// <summary>Outside a limit the process cannot get round.</summary>
    Fail,
    /// <summary>The model does not say, or this check could not read it. Never counted as a pass.</summary>
    NotMeasured
}

/// <summary>One place a rule was measured at its worst.</summary>
public sealed record CheckPlace(string Feature, double Measured, string At, IReadOnlyList<int> Faces);

/// <summary>One rule against the whole part: how many places it looked at, how many fall outside, and the worst of them.</summary>
public sealed record CheckResult(string Rule, CheckProcess Process, CheckStatus Status, string Requirement, double? Limit, string Unit,
    double? Worst, int Checked, int Outside, IReadOnlyList<CheckPlace> Places, string Finding, string? Change, string LimitSource);

public sealed record ProcessVerdict(CheckProcess Process, bool Applies, string Basis, int Passed, int Warnings, int Failures, int NotMeasured)
{
    public string Verdict => !Applies ? "does not apply" : Failures > 0 ? "not as drawn" : Warnings > 0 ? "with changes or care" : NotMeasured > 0 ? "no problem found, some rules not measured" : "no problem found";
}

public sealed record ManufacturingCheckReport(string Part, IReadOnlyList<ProcessVerdict> Processes, IReadOnlyList<CheckResult> Results, IReadOnlyList<string> Notes);

public sealed record ManufacturingCheckOptions
{
    public IReadOnlyList<CheckProcess> Processes { get; init; } = Enum.GetValues<CheckProcess>();
    /// <summary>A Firmament source that publishes the shop's policies. Limits it does not state keep their defaults.</summary>
    public string? ShopSource { get; init; }
    /// <summary>The direction a mold opens. Chosen for the least undercut when absent, and said so.</summary>
    public Vector3D? Pull { get; init; }
    /// <summary>Up, for printing. Chosen for the least overhang when absent, and said so.</summary>
    public Vector3D? Build { get; init; }
    public string Material { get; init; } = "ABS";
}

/// <summary>
/// One manufacturing check for any solid, whoever drew it. It measures the part once and holds the measurements to
/// each process's limits: a shop's own, from the same policy Concepts a Firmament model is built against, else the
/// defaults listed here. Mold and sheet-metal rules are those of the Mold and SheetMetal modules, not copies of them.
/// It names features as the drawings do and never calls a part manufacturable: it says what it found, and what it
/// could not measure.
/// </summary>
public static class ManufacturingCheck
{
    /// <summary>A limit: its policy member, default and meaning. The default is a common starting value, not a claim about any machine.</summary>
    public sealed record Limit(CheckProcess Process, string Member, double Default, string Unit, bool AtLeast, CheckStatus Outside, string Requirement);

    public static IReadOnlyList<Limit> Limits { get; } =
    [
        new(CheckProcess.Machining, "MinimumHoleDiameter", 1, "mm", true, CheckStatus.Warning, "hole diameter"),
        new(CheckProcess.Machining, "MaximumHoleDepthRatio", 10, "× Ø", false, CheckStatus.Warning, "drilled depth over diameter"),
        new(CheckProcess.Machining, "MinimumToolRadius", 1, "mm", true, CheckStatus.Warning, "inside corner radius"),
        new(CheckProcess.Machining, "MaximumCornerDepthRatio", 5, "× Ø", false, CheckStatus.Warning, "inside corner depth over cutter diameter"),
        new(CheckProcess.Machining, "MinimumWallThickness", 0.8, "mm", true, CheckStatus.Warning, "wall thickness"),
        new(CheckProcess.Machining, "MinimumToleranceBand", 0.025, "mm", true, CheckStatus.Warning, "total width of a tolerance stated in the file"),
        new(CheckProcess.Machining, "MinimumRoughness", 0.8, "µm Ra", true, CheckStatus.Warning, "surface finish stated in the file"),
        new(CheckProcess.SheetMetal, "MinimumInsideRadiusRatio", 1, "× t", true, CheckStatus.Warning, "inside bend radius over thickness"),
        new(CheckProcess.SheetMetal, "MinimumHoleToBendDistanceFactor", 2, "× t", true, CheckStatus.Warning, "hole edge to bend"),
        new(CheckProcess.SheetMetal, "MinimumEdgeDistanceFactor", 1.5, "× t", true, CheckStatus.Warning, "hole edge to sheet edge"),
        new(CheckProcess.SheetMetal, "MinimumFlangeBeyondTangentFactor", 1, "× t", true, CheckStatus.Warning, "flange beyond the bend"),
        new(CheckProcess.SheetMetal, "MinimumPunchRatio", 1, "× t", true, CheckStatus.Warning, "punched hole diameter over thickness"),
        new(CheckProcess.SheetMetal, "MinimumToleranceBand", 0.2, "mm", true, CheckStatus.Warning, "total width of a tolerance stated in the file"),
        new(CheckProcess.Molding, "MinimumDraft", double.NaN, "°", true, CheckStatus.Warning, "draft"),
        new(CheckProcess.Molding, "MinimumWall", double.NaN, "mm", true, CheckStatus.Warning, "wall thickness"),
        new(CheckProcess.Molding, "MaximumWall", double.NaN, "mm", false, CheckStatus.Warning, "wall thickness"),
        new(CheckProcess.Molding, "MinimumInsideRadius", double.NaN, "mm", true, CheckStatus.Warning, "inside corner radius"),
        new(CheckProcess.Molding, "MinimumToleranceBand", 0.1, "mm", true, CheckStatus.Warning, "total width of a tolerance stated in the file"),
        new(CheckProcess.Additive, "MinimumWallThickness", 0.8, "mm", true, CheckStatus.Warning, "wall thickness"),
        new(CheckProcess.Additive, "MinimumHoleDiameter", 2, "mm", true, CheckStatus.Warning, "hole diameter"),
        new(CheckProcess.Additive, "MaximumOverhang", 45, "°", false, CheckStatus.Warning, "overhang from vertical"),
        new(CheckProcess.Additive, "MinimumToleranceBand", 0.2, "mm", true, CheckStatus.Warning, "total width of a tolerance stated in the file"),
    ];

    private sealed record Measured(FaceId[] Faces, string Name, double Value, Point3D At);

    private sealed class Ledger(PartFeatureNames names, IReadOnlyDictionary<(CheckProcess, string), (double Value, string Source)> shop)
    {
        public List<CheckResult> Results { get; } = [];

        public (double Value, string Source) Of(CheckProcess process, string member, double? fallback = null) =>
            shop.TryGetValue((process, member), out var stated) ? stated
                : (fallback ?? Limits.Single(l => l.Process == process && l.Member == member).Default, fallback is null ? "default" : "material");

        public void Hold(CheckProcess process, string member, IReadOnlyCollection<Measured> places, string? change, string empty, double? fallback = null, bool measured = true)
        {
            var limit = Limits.Single(l => l.Process == process && l.Member == member); var (value, source) = Of(process, member, fallback);
            var requirement = $"{limit.Requirement} {(limit.AtLeast ? "at least" : "at most")} {N(value)}{(limit.Unit == "°" ? "°" : " " + limit.Unit)}";
            if (!measured || places.Count == 0)
            {
                Results.Add(new(member, process, measured ? CheckStatus.Pass : CheckStatus.NotMeasured, requirement, value, limit.Unit, null, 0, 0, [], empty, null, source));
                return;
            }
            // A hair of slack: a 1 mm hole read back as 0.9999999 mm is a 1 mm hole.
            bool Outside(double v) => limit.AtLeast ? v < value - 1e-6 * double.Max(1, value) : v > value + 1e-6 * double.Max(1, value);
            var ordered = (limit.AtLeast ? places.OrderBy(p => p.Value) : places.OrderByDescending(p => p.Value)).ToArray();
            var outside = ordered.Count(p => Outside(p.Value));
            Results.Add(new(member, process, outside == 0 ? CheckStatus.Pass : limit.Outside, requirement, value, limit.Unit, Round(ordered[0].Value), places.Count, outside,
                (outside == 0 ? ordered.Take(1) : ordered.Take(int.Min(outside, 12))).Select(Place).ToArray(),
                outside == 0 ? $"{places.Count} checked; the nearest to the limit is {N(ordered[0].Value)} at {ordered[0].Name}."
                    : $"{outside} of {places.Count} outside; the worst is {N(ordered[0].Value)} at {ordered[0].Name}.", outside == 0 ? null : change, source));
        }

        public void Say(CheckProcess process, string rule, CheckStatus status, string requirement, int count, int outside, IEnumerable<Measured> places, string finding, string? change = null) =>
            Results.Add(new(rule, process, status, requirement, null, "", null, count, outside, places.Take(12).Select(Place).ToArray(), finding, change, "rule"));

        private CheckPlace Place(Measured m) => new(m.Name, Round(m.Value), names.Place(m.At), m.Faces.Select(f => f.Value).ToArray());
    }

    private static double Round(double v) => double.Round(v, 4);
    private static string Count(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";
    private static string N(double v) => double.Round(v, 3).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    public static ManufacturingCheckReport? Run(BrepBody body, string part, IReadOnlyList<Step242SemanticPmiInspectionItem>? pmi = null, ManufacturingCheckOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        options ??= new(); pmi ??= [];
        if (PartFeatureNames.Read(body, pmi) is not { } names) return null;
        var notes = new List<string>();
        var shop = Shop(options.ShopSource, notes);
        var ledger = new Ledger(names, shop); var survey = names.Survey;
        var verdicts = new List<ProcessVerdict>();

        // The pull decides what is an undercut; walls do not depend on it. One review serves every process.
        var (pull, pullBasis) = options.Pull is { } asked ? (asked / asked.Length, "stated") : LeastUndercut(survey);
        var defaults = MoldingMaterials.Defaults.TryGetValue(options.Material, out var found) ? found : MoldingMaterials.Defaults["ABS"];
        if (found is null) notes.Add($"Molding material '{options.Material}' is unknown; ABS limits were used. Known: {string.Join(", ", MoldingMaterials.Defaults.Keys)}.");
        var policy = defaults with
        {
            MinimumDraftDegrees = ledger.Of(CheckProcess.Molding, "MinimumDraft", defaults.MinimumDraftDegrees).Value,
            MinimumWall = ledger.Of(CheckProcess.Molding, "MinimumWall", defaults.MinimumWall).Value,
            MaximumWall = ledger.Of(CheckProcess.Molding, "MaximumWall", defaults.MaximumWall).Value,
            MinimumInsideRadius = ledger.Of(CheckProcess.Molding, "MinimumInsideRadius", defaults.MinimumInsideRadius).Value,
        };
        var mold = MoldAnalysis.Analyze(body, new("Check", part, policy, MoldStage.Concept, Direction3D.Create(pull), null, [], null), []);
        var walls = mold?.Faces.Where(f => f.MinimumWall is > 0).Select(f => new Measured([new(f.FaceId)], names.Of(new FaceId(f.FaceId)), f.MinimumWall!.Value, f.Representative)).ToArray();
        var bands = Bands(names, pmi, PartFeatureNames.FaceMap(body));

        foreach (var process in options.Processes.Distinct())
        {
            var applies = true; string basis;
            switch (process)
            {
                case CheckProcess.Machining: basis = Machining(ledger, names, survey, body, walls); break;
                case CheckProcess.SheetMetal: (applies, basis) = SheetMetal(ledger, names, survey, body); break;
                case CheckProcess.Molding: basis = Molding(ledger, names, survey, mold, policy, defaults, pull, pullBasis, options.Material); break;
                default: basis = Additive(ledger, names, survey, walls, options.Build); break;
            }
            if (process == CheckProcess.Machining && Finishes(names, pmi, PartFeatureNames.FaceMap(body)) is { Length: > 0 } finishes)
                ledger.Hold(process, "MinimumRoughness", finishes, "Allow a coarser finish, or plan grinding, honing or polishing.", "");
            if (applies)
                ledger.Hold(process, "MinimumToleranceBand", bands, "Widen the tolerance, or plan a finishing operation and its inspection.",
                    pmi.Count == 0 ? "The file states no tolerances, so none could be too tight." : "No size or position tolerance with a value is stated.", measured: pmi.Count > 0);
            var mine = ledger.Results.Where(r => r.Process == process).ToArray();
            verdicts.Add(new(process, applies, basis, mine.Count(r => r.Status == CheckStatus.Pass), mine.Count(r => r.Status == CheckStatus.Warning),
                mine.Count(r => r.Status == CheckStatus.Fail), mine.Count(r => r.Status == CheckStatus.NotMeasured)));
        }
        if (survey.UnreadFaces.Count > 0) notes.Add($"{survey.UnreadFaces.Count} faces could not be read and were not checked.");
        notes.Add("Places are measured from the part's zero: " + string.Join(", ", names.Zero.Select((z, i) => $"{"XYZ"[i]} from {z.From}")) + ".");
        return new(part, verdicts, ledger.Results, notes);
    }

    // ---- machining ------------------------------------------------------------------------------------------------

    private static string Machining(Ledger ledger, PartFeatureNames names, BrepFeatureSurvey survey, BrepBody body, Measured[]? walls)
    {
        Measured[] Holes(Func<SurveyedHole, double> value) => names.Holes.Where(h => h.Hole.Shaft is not null).Select(h => new Measured(h.Hole.Faces.ToArray(), h.Tag, value(h.Hole), h.Hole.Mouth)).ToArray();
        ledger.Hold(CheckProcess.Machining, "MinimumHoleDiameter", Holes(h => h.Diameter), "Enlarge the hole or plan micro-drilling or EDM.", "The part has no round holes.");
        // A counterbore is open above its shaft: the drill reaches past it but cuts only the shaft.
        ledger.Hold(CheckProcess.Machining, "MaximumHoleDepthRatio", Holes(h => h.Shaft!.Length / h.Diameter), "Shorten the hole, drill from both sides, or plan a deep-hole drill.", "The part has no round holes.");

        var inside = survey.Rounds.Where(r => r.Inside && r.Length > 1e-3).ToArray();
        ledger.Hold(CheckProcess.Machining, "MinimumToolRadius", inside.Select(r => new Measured([r.Face], names.Of(r.Face), r.Radius, r.Center)).ToArray(), "Open the corner radius to a standard cutter's.", "The part has no inside rounds.");
        // Only an upright corner sets a cutter's reach; a round along a floor is swept by it.
        var upright = inside.Where(r => r.SpanDegrees < 175 && Upright(survey, r)).ToArray();
        ledger.Hold(CheckProcess.Machining, "MaximumCornerDepthRatio", upright.Select(r => new Measured([r.Face], names.Of(r.Face), r.Length / (2 * r.Radius), r.Center)).ToArray(),
            "Enlarge the corner radius or make the pocket shallower.", "No inside corner limits the cutter's length.");
        var sharp = SharpCorners(names, survey, body);
        ledger.Say(CheckProcess.Machining, "SharpInsideCorner", sharp.Count == 0 ? CheckStatus.Pass : CheckStatus.Warning, "no inside corner that a turning cutter cannot form", sharp.Count, sharp.Count, sharp,
            sharp.Count == 0 ? "Every sharp inside edge can be formed by the end of a flat cutter." : $"{Count(sharp.Count, "sharp inside edge")} closed on both sides; the first is at {sharp[0].Name}.",
            "Give the corner a radius, add a relief, or plan broaching or EDM.");
        ledger.Hold(CheckProcess.Machining, "MinimumWallThickness", walls ?? [], "Thicken the wall or plan support while cutting it.", walls is null ? "Walls could not be measured." : "No two faces back onto each other.", measured: walls is not null);

        var slanted = names.Holes.Where(h => !h.Hole.FlatMouth).Select(h => new Measured(h.Hole.Faces.ToArray(), h.Tag, 0, h.Hole.Mouth)).ToArray();
        ledger.Say(CheckProcess.Machining, "DrillEntry", slanted.Length == 0 ? CheckStatus.Pass : CheckStatus.Warning, "holes start on a flat square to their axis", names.Holes.Count, slanted.Length, slanted,
            slanted.Length == 0 ? "Every hole starts square to its axis." : $"{Count(slanted.Length, "hole")} on a slope or a curve, where a drill wanders.", "Spot-face the entry or mill the hole's start.");
        var blind = names.Holes.Where(h => !h.Hole.Through && h.Hole.Segments[^1].Shape == SurveyedBoreShape.Cylinder).Select(h => new Measured(h.Hole.Faces.ToArray(), h.Tag, h.Hole.Depth, h.Hole.Mouth)).ToArray();
        ledger.Say(CheckProcess.Machining, "FlatHoleBottom", blind.Length == 0 ? CheckStatus.Pass : CheckStatus.Warning, "blind holes end in a drill point", names.Holes.Count(h => !h.Hole.Through), blind.Length, blind,
            blind.Length == 0 ? "No blind hole needs a flat bottom." : $"{Count(blind.Length, "flat-bottomed blind hole")}, a second tool after the drill.", "Allow a drill point unless the bottom is functional.");
        var directions = names.Holes.Where(h => !h.Hole.Through || h.Hole.Segments.Count > 1).Select(h => h.Hole.Direction).Aggregate(new List<Vector3D>(), (list, d) => { if (list.All(k => k.Dot(d) < .9999)) list.Add(d); return list; }).Count;
        return directions == 0 ? "three-axis milling and drilling; no hole fixes a side" : $"three-axis milling and drilling; holes are entered from {directions} direction{(directions == 1 ? "" : "s")}";
    }

    /// <summary>An upright corner: the cutter can only come along the round's axis. Where the way is open along the normal of
    /// either wall it joins, that wall is a floor to the cutter and the round is swept, not plunged.</summary>
    private static bool Upright(BrepFeatureSurvey survey, SurveyedRound round)
    {
        var patch = survey.Patches.First(p => p.FaceId == round.Face); var step = double.Max(.01, survey.ChordTolerance * 4);
        // The two walls' normals are the round's own at its two ends: the pair that differ most.
        var normals = patch.Normals.Select(n => n * survey.Orientation).ToArray();
        var first = normals.MinBy(n => n.Dot(normals[0])); var last = normals.MinBy(n => n.Dot(first));
        var middle = first + last; if (middle.Length < .1) return false;
        middle /= middle.Length;
        var start = round.Center - middle * (round.Radius - double.Min(step, round.Radius * .2));
        bool Open(Vector3D way) => survey.Rays.Nearest(start, way, step) is null;
        return (Open(round.Axis) || Open(-round.Axis)) && !Open(first) && !Open(last);
    }

    /// <summary>Sharp inside edges a flat cutter's end cannot reach: blocked along both walls' normals.</summary>
    private static IReadOnlyList<Measured> SharpCorners(PartFeatureNames names, BrepFeatureSurvey survey, BrepBody body)
    {
        var planes = survey.Planes.ToDictionary(p => p.Face); var found = new List<Measured>();
        var owner = body.Topology.Faces.SelectMany(f => f.LoopIds.Select(l => (l, f.Id))).ToDictionary(x => x.l, x => x.Id);
        var step = double.Max(.02, survey.ChordTolerance * 4);
        foreach (var uses in body.Topology.Coedges.Where(c => owner.ContainsKey(c.LoopId)).GroupBy(c => c.EdgeId))
        {
            var faces = uses.Select(c => owner[c.LoopId]).Distinct().ToArray();
            if (faces.Length != 2 || !planes.TryGetValue(faces[0], out var a) || !planes.TryGetValue(faces[1], out var b) || double.Abs(a.Normal.Dot(b.Normal)) > .95) continue;
            var edge = body.Topology.GetEdge(uses.Key);
            if (!body.TryGetVertexPoint(edge.StartVertexId, out var start) || !body.TryGetVertexPoint(edge.EndVertexId, out var end) || (end - start).Length < step * 2) continue;
            var middle = start + (end - start) * .5;
            // Concave: stepping off along both normals lands outside the material, stepping along their difference stays by a wall.
            var clear = middle + (a.Normal + b.Normal) * step;
            if (survey.Rays.Contains(clear) || !survey.Rays.Contains(middle + (a.Normal - b.Normal) * step) || !survey.Rays.Contains(middle + (b.Normal - a.Normal) * step)) continue;
            bool Open(Vector3D n) => survey.Rays.Nearest(clear, n, step) is null;
            // The end of the cutter can also come along the edge itself only when the corner turns with it: that is what a radius is for.
            if (!Open(a.Normal) && !Open(b.Normal)) found.Add(new(faces, $"{names.Of(faces[0])} / {names.Of(faces[1])}", 0, middle));
        }
        return found;
    }

    // ---- sheet metal ----------------------------------------------------------------------------------------------

    private static (bool, string) SheetMetal(Ledger ledger, PartFeatureNames names, BrepFeatureSurvey survey, BrepBody body)
    {
        SheetMetalRecognitionResult recognized;
        try { recognized = SheetMetalRecognizer.Recognize(body); }
        catch (InvalidOperationException e) { return (false, "the sheet reader stopped: " + e.Message); }
        if (recognized.Part is not { } sheet) return (false, "no constant thickness: the part is not a formed sheet");
        var covered = sheet.Regions.SelectMany(r => r.Source.FaceIds).Distinct().Sum(Area); var whole = survey.Patches.Sum(p => Area(p.FaceId.Value));
        if (sheet.Bends.Count == 0 && covered < .6 * whole || covered < .4 * whole)
            return (false, $"only {100 * covered / whole:0}% of the surface is paired at one thickness: not a formed sheet");

        var policy = new SheetMetalDfmPolicy(ledger.Of(CheckProcess.SheetMetal, "MinimumInsideRadiusRatio").Value, ledger.Of(CheckProcess.SheetMetal, "MinimumHoleToBendDistanceFactor").Value,
            ledger.Of(CheckProcess.SheetMetal, "MinimumEdgeDistanceFactor").Value, ledger.Of(CheckProcess.SheetMetal, "MinimumFlangeBeyondTangentFactor").Value);
        SheetMetalFlatPatternIr? flat = null; string? trouble = null;
        try { flat = SheetMetalFlattener.Flatten(sheet); } catch (Exception e) when (e is InvalidOperationException or ArgumentException) { trouble = e.Message; }
        var findings = SheetMetalDfm.Evaluate(sheet, flat, policy).Findings;
        var faces = sheet.Bends.ToDictionary(b => b.StableId, b => b.Source.FaceIds, StringComparer.Ordinal);
        var centre = survey.Patches.ToDictionary(p => p.FaceId.Value, p => p.Positions[p.TriangleIndices[0]]);
        Measured[] From(string rule, double scale) => findings.Where(f => f.RuleId == rule && f.Status != SheetMetalDfmStatus.NotEvaluated && f.Measured is { } m && double.IsFinite(m)).Select((f, i) =>
        {
            var ids = f.SubjectId is { } id ? faces.TryGetValue(id, out var own) ? own : Subject(id) : [];
            var at = ids.Count > 0 && centre.TryGetValue(ids[0], out var p) ? p : survey.Minimum;
            return new Measured(ids.Select(x => new FaceId(x)).ToArray(), ids.Count > 0 ? names.Of(new FaceId(ids[0])) : f.SubjectId ?? $"cut {i + 1}", f.Measured!.Value / scale, at);
        }).ToArray();
        // The sheet reader names a cut by its edge and a region by its two faces; give them the part's names.
        IReadOnlyList<int> Subject(string id)
        {
            if (System.Text.RegularExpressions.Regex.Match(id, @"-e0*(\d+)$") is { Success: true } cut)
            {
                var edge = int.Parse(cut.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture); var loops = body.Topology.Coedges.Where(c => c.EdgeId.Value == edge).Select(c => c.LoopId).ToHashSet();
                // Of the faces at the edge, the one that is the cut's own wall: not a skin of the sheet.
                var skins = sheet.Regions.SelectMany(r => r.Source.FaceIds).ToHashSet();
                return body.Topology.Faces.Where(x => x.LoopIds.Any(loops.Contains)).Select(x => x.Id.Value).OrderBy(x => skins.Contains(x)).Take(1).ToArray();
            }
            return System.Text.RegularExpressions.Regex.Match(id, @"p-0*(\d+)-0*(\d+)") is { Success: true } region ? [int.Parse(region.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)] : [];
        }
        var t = sheet.Thickness;
        ledger.Hold(CheckProcess.SheetMetal, "MinimumInsideRadiusRatio", From("sheetmetal-dfm-inside-radius-ratio", 1), "Use a larger inside radius.", "The sheet has no bends.");
        ledger.Hold(CheckProcess.SheetMetal, "MinimumFlangeBeyondTangentFactor", From("sheetmetal-dfm-minimum-flange-length", t), "Lengthen the flange.", "The sheet has no flanges.");
        var flattened = flat is { ExactBlankContour: not null };
        ledger.Hold(CheckProcess.SheetMetal, "MinimumHoleToBendDistanceFactor", flat is null ? [] : From("sheetmetal-dfm-cut-to-bend-distance", t), "Move the hole away from the bend, or cut it after forming.",
            flat is null ? "The sheet could not be unfolded: " + trouble : "No cut lies beside a bend.", measured: flat is not null);
        ledger.Hold(CheckProcess.SheetMetal, "MinimumEdgeDistanceFactor", flat is null ? [] : From("sheetmetal-dfm-cut-to-edge-distance", t), "Move the hole in from the edge.",
            flat is null ? "The sheet could not be unfolded: " + trouble : "The sheet has no cuts.", measured: flat is not null);
        ledger.Hold(CheckProcess.SheetMetal, "MinimumPunchRatio", names.Holes.Select(h => new Measured(h.Hole.Faces.ToArray(), h.Tag, h.Hole.Diameter / t, h.Hole.Mouth)).ToArray(),
            "Enlarge the hole, or drill or laser-cut it.", "The sheet has no round holes.");
        ledger.Say(CheckProcess.SheetMetal, "FlatPattern", flattened && flat!.Status != FlatPatternStatus.Overlapping ? CheckStatus.Pass : flat?.Status == FlatPatternStatus.Overlapping ? CheckStatus.Fail : CheckStatus.NotMeasured,
            "unfolds to one blank without overlap", 1, flat?.Status == FlatPatternStatus.Overlapping ? 1 : 0, [],
            flat?.Status == FlatPatternStatus.Overlapping ? "The flat pattern overlaps itself." : flattened ? "The sheet unfolds to one closed outline." : "The whole sheet could not be unfolded to one outline" + (trouble is null ? "." : ": " + trouble), "Split the part or change the flange order.");
        return (true, $"sheet {N(t)} mm thick, {sheet.Bends.Count} bend{(sheet.Bends.Count == 1 ? "" : "s")} read, {100 * covered / whole:0}% of the surface paired");

        double Area(int face) => survey.Patches.Where(p => p.FaceId.Value == face).Sum(p => Enumerable.Range(0, p.TriangleIndices.Count / 3)
            .Sum(i => (p.Positions[p.TriangleIndices[3 * i + 1]] - p.Positions[p.TriangleIndices[3 * i]]).Cross(p.Positions[p.TriangleIndices[3 * i + 2]] - p.Positions[p.TriangleIndices[3 * i]]).Length / 2));
    }

    // ---- molding --------------------------------------------------------------------------------------------------

    private static string Molding(Ledger ledger, PartFeatureNames names, BrepFeatureSurvey survey, MoldReport? mold, MoldingPolicy policy, MoldingPolicy defaults, Vector3D pull, string basis, string material)
    {
        const CheckProcess process = CheckProcess.Molding;
        Measured Face(MoldFaceEvidence f, double value) => new([new(f.FaceId)], names.Of(new FaceId(f.FaceId)), value, f.Representative);
        var read = mold is not null; var faces = mold?.Faces ?? [];
        // A flat face square to the pull has all the draft there is; what matters is what stands along it.
        ledger.Hold(process, "MinimumDraft", faces.Where(f => f.UndercutFraction == 0 && f.MinimumDraftDegrees < 89).Select(f => Face(f, f.MinimumDraftDegrees)).ToArray(), "Lean the wall so it opens toward its half of the tool.",
            read ? "No wall stands along the pull." : "The part could not be reviewed.", defaults.MinimumDraftDegrees, read);
        var undercuts = mold?.Undercuts ?? [];
        ledger.Say(process, "Undercut", !read ? CheckStatus.NotMeasured : undercuts.Count == 0 ? CheckStatus.Pass : undercuts.Any(u => u.ReleasingDirections.Count == 0) ? CheckStatus.Fail : CheckStatus.Warning, "nothing that holds the part in the tool",
            faces.Count, undercuts.Count, undercuts.Select(u => new Measured(u.FaceIds.Select(f => new FaceId(f)).ToArray(), names.Of(u.FaceIds.Select(f => new FaceId(f)).ToArray()), u.FaceIds.Count, u.Representative)),
            !read ? "The part could not be reviewed." : undercuts.Count == 0 ? "Every sampled point can leave along the pull." : $"{Count(undercuts.Count, "undercut region")}: {undercuts.Count(u => u.ReleasingDirections.Count > 0)} released sideways by a slide, {undercuts.Count(u => u.ReleasingDirections.Count == 0)} not.",
            "Open the feature along the pull, or plan a slide or lifter.");
        var walled = faces.Where(f => f.MinimumWall is > 0).ToArray();
        ledger.Hold(process, "MinimumWall", walled.Select(f => Face(f, f.MinimumWall!.Value)).ToArray(), "Thicken the wall.", "No two faces back onto each other.", defaults.MinimumWall, read);
        ledger.Hold(process, "MaximumWall", walled.Where(f => f.MaximumWall is not null).Select(f => Face(f, f.MaximumWall!.Value)).ToArray(), "Core the section out to an even wall.", "No two faces back onto each other.", defaults.MaximumWall, read);
        var corners = (mold?.InsideCorners ?? []).Select(c => new Measured(c.FaceIds.Select(f => new FaceId(f)).ToArray(), string.Join(" / ", c.FaceIds.Select(f => names.Of(new FaceId(f)))), 0, c.Midpoint))
            .Concat(survey.Rounds.Where(r => r.Inside).Select(r => new Measured([r.Face], names.Of(r.Face), r.Radius, r.Center))).ToArray();
        ledger.Hold(process, "MinimumInsideRadius", corners, "Round the corner; give the outside the same radius plus the wall.", "The part has no inside corners.", defaults.MinimumInsideRadius, read);
        return $"{(MoldingMaterials.Defaults.ContainsKey(material) ? material : "ABS")}, one straight pull along {Name(pull)} ({basis})";
    }

    /// <summary>The axis along which the least surface is trapped. Sampled; the full review then checks the chosen one.</summary>
    private static (Vector3D, string) LeastUndercut(BrepFeatureSurvey survey)
    {
        Vector3D[] axes = [new(0, 0, 1), new(0, 1, 0), new(1, 0, 0)]; var step = survey.ChordTolerance * 3;
        var trapped = axes.Select(axis => Samples(survey, 6).Sum(s =>
        {
            var d = s.Normal.Dot(axis); var start = s.At + s.Normal * step;
            bool Hit(Vector3D way) => survey.Rays.Nearest(start, way, step) is not null;
            return (double.Abs(d) < 2e-4 ? Hit(axis) && Hit(-axis) : Hit(axis * double.Sign(d))) ? s.Area : 0;
        })).ToArray();
        return Least(axes, trapped, survey, "least trapped surface of the three axes");
    }

    private static (Vector3D, string) Least(Vector3D[] axes, double[] cost, BrepFeatureSurvey survey, string why)
    {
        var total = double.Max(1e-9, Samples(survey, 1).Sum(s => s.Area));
        var pick = new JudgmentEngine<int>().Evaluate(0, axes.Select((a, i) => new JudgmentCandidate<int>(i.ToString(System.Globalization.CultureInfo.InvariantCulture), _ => true, _ => -double.Round(cost[i] / total, 3), TieBreakerPriority: i)).ToArray());
        return (axes[int.Parse(pick.Selection!.Value.Candidate.Name, System.Globalization.CultureInfo.InvariantCulture)], "chosen: " + why);
    }

    // ---- additive -------------------------------------------------------------------------------------------------

    private static string Additive(Ledger ledger, PartFeatureNames names, BrepFeatureSurvey survey, Measured[]? walls, Vector3D? stated)
    {
        const CheckProcess process = CheckProcess.Additive;
        var limit = ledger.Of(process, "MaximumOverhang").Value;
        Vector3D[] ways = [new(0, 0, 1), new(0, 0, -1), new(0, 1, 0), new(0, -1, 0), new(1, 0, 0), new(-1, 0, 0)];
        double Overhang(Vector3D n, Vector3D up) => double.Asin(double.Clamp(-n.Dot(up), -1, 1)) * 180 / double.Pi;
        double Bed(Vector3D up) => double.Min((survey.Minimum - Point3D.Origin).Dot(up), (survey.Maximum - Point3D.Origin).Dot(up));
        bool OnBed(Point3D p, Vector3D up) => (p - Point3D.Origin).Dot(up) < Bed(up) + .05;
        var samples = Samples(survey, 12).ToArray();
        var (up, basis) = stated is { } asked ? (asked / asked.Length, "stated")
            : Least(ways, ways.Select(w => samples.Where(s => Overhang(s.Normal, w) > limit + .01 && !OnBed(s.At, w)).Sum(s => s.Area)).ToArray(), survey, "least overhang of the six ways up");
        ledger.Hold(process, "MinimumWallThickness", walls ?? [], "Thicken the wall.", walls is null ? "Walls could not be measured." : "No two faces back onto each other.", measured: walls is not null);
        ledger.Hold(process, "MinimumHoleDiameter", names.Holes.Select(h => new Measured(h.Hole.Faces.ToArray(), h.Tag, h.Hole.Diameter, h.Hole.Mouth)).ToArray(), "Enlarge the hole or drill it afterwards.", "The part has no round holes.");
        var hanging = samples.Where(s => !OnBed(s.At, up)).GroupBy(s => s.Face).Select(g => { var worst = g.MaxBy(s => Overhang(s.Normal, up)); return new Measured([g.Key], names.Of(g.Key), Overhang(worst.Normal, up), worst.At); }).Where(m => m.Value > 0).ToArray();
        ledger.Hold(process, "MaximumOverhang", hanging, "Turn the part, slope the face, or print supports under it.", "Nothing faces down except the bed.");
        // A shell wholly inside another and turned inward is a void nobody can empty.
        var voids = Voids(survey);
        ledger.Say(process, "EnclosedVoid", voids.Count == 0 ? CheckStatus.Pass : CheckStatus.Fail, "no closed cavity that traps powder or resin", 1 + voids.Count, voids.Count,
            voids.Select(v => new Measured(v, names.Of(v), 0, samples.First(s => v.Contains(s.Face)).At)), voids.Count == 0 ? "No cavity is closed on every side." : $"{Count(voids.Count, "cavity", "cavities")} closed on every side.", "Add a drain hole or split the part.");
        return $"built up along {Name(up)} ({basis})";
    }

    private static IReadOnlyList<FaceId[]> Voids(BrepFeatureSurvey survey)
    {
        // Faces that share a mesh position belong to one shell.
        var parent = new Dictionary<FaceId, FaceId>();
        FaceId Root(FaceId f) { while (parent[f] != f) f = parent[f] = parent[parent[f]]; return f; }
        foreach (var p in survey.Patches) parent.TryAdd(p.FaceId, p.FaceId);
        var first = new Dictionary<(long, long, long), FaceId>();
        foreach (var patch in survey.Patches)
            foreach (var p in patch.Positions)
            {
                var key = ((long)double.Round(p.X * 1e4 + .37), (long)double.Round(p.Y * 1e4 + .37), (long)double.Round(p.Z * 1e4 + .37));
                if (first.TryGetValue(key, out var other)) parent[Root(patch.FaceId)] = Root(other); else first[key] = patch.FaceId;
            }
        return survey.Patches.GroupBy(p => Root(p.FaceId)).Where(shell =>
        {
            double volume = 0;
            foreach (var p in shell)
                for (var i = 0; i + 2 < p.TriangleIndices.Count; i += 3)
                    volume += (p.Positions[p.TriangleIndices[i]] - survey.Minimum).Dot((p.Positions[p.TriangleIndices[i + 1]] - survey.Minimum).Cross(p.Positions[p.TriangleIndices[i + 2]] - survey.Minimum));
            return volume * survey.Orientation < -1e-6;
        }).Select(g => g.Select(p => p.FaceId).Distinct().ToArray()).ToArray();
    }

    // ---- shared ---------------------------------------------------------------------------------------------------

    private static string Name(Vector3D v) => v.X > .9999 ? "+X" : v.X < -.9999 ? "-X" : v.Y > .9999 ? "+Y" : v.Y < -.9999 ? "-Y" : v.Z > .9999 ? "+Z" : v.Z < -.9999 ? "-Z" : $"({N(v.X)}, {N(v.Y)}, {N(v.Z)})";

    private readonly record struct Sample(FaceId Face, Point3D At, Vector3D Normal, double Area);

    /// <summary>A few triangles of each face, each standing for its share of the face's area.</summary>
    private static IEnumerable<Sample> Samples(BrepFeatureSurvey survey, int most)
    {
        foreach (var p in survey.Patches)
        {
            var count = p.TriangleIndices.Count / 3; var triangles = new List<(Point3D At, Vector3D N, double Area)>();
            for (var i = 0; i < count; i++)
            {
                var (ia, ib, ic) = (p.TriangleIndices[3 * i], p.TriangleIndices[3 * i + 1], p.TriangleIndices[3 * i + 2]); var (a, b, c) = (p.Positions[ia], p.Positions[ib], p.Positions[ic]);
                var n = (b - a).Cross(c - a); var area = n.Length / 2; if (area < 1e-12) continue;
                var mean = (p.Normals[ia] + p.Normals[ib] + p.Normals[ic]) * survey.Orientation;
                if (n.Dot(mean) < 0) n = -n;
                triangles.Add((new((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3), n / n.Length, area));
            }
            if (triangles.Count == 0) continue;
            var total = triangles.Sum(t => t.Area); var take = int.Min(most, triangles.Count);
            // The largest triangle always, then an even spread.
            var chosen = triangles.OrderByDescending(t => t.Area).Take(1).Concat(Enumerable.Range(1, take - 1).Select(k => triangles[k * triangles.Count / take])).ToArray();
            foreach (var t in chosen) yield return new(p.FaceId, t.At, t.N, total / chosen.Length);
        }
    }

    /// <summary>Each Ra the file requires, in micrometres, on the feature that must have it.</summary>
    private static Measured[] Finishes(PartFeatureNames names, IReadOnlyList<Step242SemanticPmiInspectionItem> pmi, IReadOnlyDictionary<int, FaceId> faceMap) => pmi.Where(i => i.Role == Step242NoteRoles.Finish).Select(i =>
    {
        var match = System.Text.RegularExpressions.Regex.Match(i.Text ?? "", @"^Ra ([\d.]+) µm"); var faces = i.GeometricFaceEntityIds.Where(faceMap.ContainsKey).Select(f => faceMap[f]).Distinct().ToArray();
        return match.Success && faces.Length > 0 ? new Measured(faces, names.Of(faces), double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), names.Survey.Patches.First(p => p.FaceId == faces[0]).Positions[0]) : null;
    }).OfType<Measured>().ToArray();

    /// <summary>The full width of each size and position tolerance the file states.</summary>
    private static Measured[] Bands(PartFeatureNames names, IReadOnlyList<Step242SemanticPmiInspectionItem> pmi, IReadOnlyDictionary<int, FaceId> faceMap)
    {
        var centre = names.Survey.Patches.GroupBy(p => p.FaceId).ToDictionary(g => g.Key, g => g.First().Positions[g.First().TriangleIndices[0]]);
        return pmi.Where(i => !i.Reference && i.ValueUnit == "mm").Select(i => (Item: i, Width: i.Kind is "Dimension" or "Diameter" ? i.TolerancePlus + i.ToleranceMinus
                : i.Kind is "Datum" or "Annotation" ? null : i.Value)).Where(x => x.Width is > 0).Select(x =>
        {
            var faces = x.Item.GeometricFaceEntityIds.Where(faceMap.ContainsKey).Select(f => faceMap[f]).Distinct().ToArray();
            var what = x.Item.Kind is "Dimension" or "Diameter" ? "size" : string.Concat(x.Item.Kind.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
            return new Measured(faces, $"{what} of {(faces.Length == 0 ? "a feature the file does not locate" : names.Of(faces))}", x.Width!.Value, faces.Length > 0 && centre.TryGetValue(faces[0], out var at) ? at : names.Survey.Minimum);
        }).ToArray();
    }

    private static Dictionary<(CheckProcess, string), (double, string)> Shop(string? source, List<string> notes)
    {
        var result = new Dictionary<(CheckProcess, string), (double, string)>();
        if (source is null) { notes.Add("No shop file was given: limits marked 'default' are common starting values, not your shop's."); return result; }
        var any = false;
        foreach (var (process, contract) in new[] { (CheckProcess.Machining, "CNC"), (CheckProcess.SheetMetal, "SheetMetal"), (CheckProcess.Molding, "Molding"), (CheckProcess.Additive, "Additive"), (CheckProcess.Additive, "FDM") })
            foreach (var rules in ShopRules.Read(source, contract))
            {
                any = true;
                foreach (var (member, value) in rules.Limits)
                    if (Limits.Any(l => l.Process == process && l.Member == member)) result[(process, member)] = (value, rules.Name);
                    else notes.Add($"{rules.Name}.{member} is not a limit this check measures.");
                foreach (var member in rules.Unread) notes.Add($"{rules.Name}.{member} is not a length, angle or number.");
            }
        if (!any) notes.Add("The shop file publishes no manufacturing policy this check reads; defaults were used.");
        return result;
    }
}
