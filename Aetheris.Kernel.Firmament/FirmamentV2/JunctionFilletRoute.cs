using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Blends;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>
/// <c>EdgeFinish&lt;Fillet&gt; { where: A meets B; radius: r }</c> on a Compose body: the edges where the faces of
/// operation A meet the faces of operation B, rounded by a ball of radius r. Operands are Compose operations by name
/// (Base, Add, Boss, Pocket) or every operation with a role (<c>role Pad</c>). The body is built without these
/// finishes through the ordinary pipeline; each face of the result is then attributed to the operations whose prism
/// it lies on (a cap inside the profile, or a side on its outline within its heights), and an edge is selected when
/// one face belongs to A and not B and the other to B and not A. Faces both operations share, such as a pad's wall
/// flush with the plate's, select nothing. A named cap with <c>target: Boundary</c> selects its outer
/// loop instead, for a fillet or a chamfer; <c>target: ring.Outer; on: Top</c> means the same when ring is a circle.
/// The selected edges are finished with <see cref="UniformRounding.RoundSelectedEdges"/>.
/// A named pocket mouth selects its own inner loop for a chamfer on the same Compose body.
/// </summary>
internal static class JunctionFilletRoute
{
    internal const string Code = "firmament-junction-fillet";
    internal const string RimChamferCode = "firmament-rim-chamfer";
    internal const string MouthCode = "firmament-pocket-mouth-chamfer";

    internal sealed record Operand(string Name, bool Role);

    internal abstract record Finish(string Name, double Radius, FirmamentV2SourceSpan Span)
    {
        /// <summary>On an outside round of a hollow body, the radius its cavity gets there instead of the concentric one.</summary>
        public double? Inside { get; init; }

        /// <summary>Which corners a derived inside round takes: those it fills (true) or those it cuts (false).</summary>
        public bool? OnlyFills { get; init; }

        /// <summary>One of two concentric rounds on the two sides of one wall, and whether it is the cavity's.</summary>
        public (bool Inner, bool Concentric)? Side { get; init; }

        /// <summary>Faces the author accepts losing to this finish, as <c>Rib.Top</c>.</summary>
        public IReadOnlyList<string> MayConsume { get; init; } = [];

        internal sealed record Convex(string Name, double Radius, FirmamentV2SourceSpan Span, double? SourceRound = null)
            : Finish(Name, Radius, Span);
        internal sealed record Between(string Name, double Radius, FirmamentV2SourceSpan Span, Operand Left, Operand Right)
            : Finish(Name, Radius, Span);
        internal sealed record Boundary(string Name, double Radius, FirmamentV2SourceSpan Span, string Face, string? WallProfile,
            bool Chamfer = false) : Finish(Name, Radius, Span);
        /// <summary>The rim where a pocket opens, chamfered.</summary>
        internal sealed record Mouth(string Name, double Distance, FirmamentV2SourceSpan Span, string Pocket) : Finish(Name, Distance, Span);
    }

    internal sealed record Request(string Stripped, IReadOnlyList<Finish> Finishes,
        IReadOnlyList<(string Message, FirmamentV2SourceSpan Span)> Errors, string? Host)
    {
        /// <summary>Where the source names a face of a Compose operation outside the Compose itself.</summary>
        public IReadOnlyList<FaceUse> FaceUses { get; init; } = [];
    }

    /// <summary>A declaration that refers to a face (<c>Rib.Top</c>), such as a datum, a dimension or another finish.</summary>
    internal sealed record FaceUse(string Face, string Kind, string Name, FirmamentV2SourceSpan Span);

    private static readonly string[] FaceMembers = ["Top", "Bottom", "Floor", "Wall"];

    /// <summary>Collects junction and cap fillets and pocket mouth chamfers for deferred finishing.</summary>
    internal static Request? Find(string source)
    {
        var document = FirmamentSyntaxParser.Parse(source).Document;
        var declarations = FirmamentSyntaxTraversal.Declarations(document).ToArray();
        if (declarations.Any(FirmamentV2Parser.IsBoundaryComposition)) return null;
        var authoredFinishes = declarations.Where(d => d.Type.Name.Text == "EdgeFinish").ToArray();
        if (authoredFinishes.Length == 0) return null;
        var composeFinishes = declarations.Where(d => d.Type.Name.Text == "Modify"
                && declarations.Any(compose => compose.Type.Name.Text == "Compose" && compose.Name?.Text == d.Name?.Text))
            .SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? [])
            .Where(d => d.Type.Name.Text == "EdgeFinish").ToArray();
        // Operations with a profile: `on: hub.Top` is their cap, as `on: face(hub.Top)` is.
        var profiled = declarations.Where(d => d.Type.Name.Text == "Compose").SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? [])
            .Where(d => d.Name is not null && Field(d, "Profile") is not null).Select(d => d.Name!.Text).ToHashSet(StringComparer.Ordinal);
        var rimCaps = CircularRimCaps(declarations, composeFinishes);
        var capFinishes = composeFinishes.Where(d => rimCaps.ContainsKey(d) || Kind(d) is "Fillet" or "Chamfer" && Cap(d) is not null
            && (FirmamentSyntaxValues.Reference(Field(d, "Target")) == "Boundary" || WallProfile(d) is not null)).ToHashSet();
        var mouthFinishes = composeFinishes.Where(d => Kind(d) == "Chamfer" && FaceMember(d)?.Member.Text == "Mouth").ToHashSet();
        var convexFinishes = composeFinishes.Where(d => Kind(d) == "Fillet"
            && FirmamentSyntaxValues.Reference(Field(d, "Target")) == "ConvexEdges").ToHashSet();
        var finishes = authoredFinishes.Where(d => Field(d, "Where") is not null || capFinishes.Contains(d)
            || mouthFinishes.Contains(d) || convexFinishes.Contains(d)).ToArray();
        if (finishes.Length == 0) return null;
        var found = new List<Finish>();
        var errors = new List<(string, FirmamentV2SourceSpan)>();
        FirmamentCompileTimeValues? values = null;
        foreach (var finish in finishes)
        {
            var name = finish.Name?.Text ?? "EdgeFinish";
            var kind = Kind(finish);
            var where = Field(finish, "Where") as JunctionSyntax;
            var cap = rimCaps.TryGetValue(finish, out var rim) ? rim.Face : capFinishes.Contains(finish) ? Cap(finish) : null;
            var capChamfer = cap is not null && kind == "Chamfer";
            var size = capChamfer ? "Distance" : "Radius";
            var fields = finish.Body?.Statements.OfType<FieldSyntax>().ToArray() ?? [];
            if (mouthFinishes.Contains(finish))
            {
                string[] mouthFields = ["On", "Target", "Distance", "Kind"];
                var owner = FirmamentSyntaxValues.Reference(FaceMember(finish)?.Target);
                if (owner is null || FirmamentSyntaxValues.Reference(Field(finish, "Target")) != "Boundary"
                    || finish.Body?.Statements.Count != fields.Length
                    || fields.Any(f => !mouthFields.Any(allowed => FirmamentSyntaxFields.SameField(f.Name.Text, allowed)))
                    || mouthFields.Any(allowed => fields.Count(f => FirmamentSyntaxFields.SameField(f.Name.Text, allowed)) > 1)
                    || !TryLength(Field(finish, "Distance"), out var distance) || !(distance > 0d))
                    errors.Add(($"{MouthCode}:{name}: Use on: face(Pocket.Mouth), target: Boundary and one positive distance.", finish.Span));
                else if (found.OfType<Finish.Mouth>().Any(item => item.Pocket == owner))
                    errors.Add(($"{MouthCode}:{name}: The mouth of '{owner}' already has a chamfer.", finish.Span));
                else found.Add(new Finish.Mouth(name, distance, finish.Span, owner));
                continue;
            }
            var convex = convexFinishes.Contains(finish);
            string[] allowed = convex ? ["Target", "Radius", "Kind", "Unsafe", "MayConsume"] : cap is null ? ["Where", "Radius", "Inside", "Kind", "MayConsume"] : capChamfer ? ["On", "Face", "Target", size, "Kind", "MayConsume"] : ["On", "Face", "Target", size, "Inside", "Kind", "MayConsume"];
            var extra = fields.Select(f => f.Name.Text).FirstOrDefault(f => !allowed.Any(n => FirmamentSyntaxFields.SameField(f, n)));
            var duplicate = cap is null && !convex ? null : allowed.FirstOrDefault(n => fields.Count(f => FirmamentSyntaxFields.SameField(f.Name.Text, n)) > 1);
            var mayConsume = MayConsume(finish);
            double? inside = null;
            if (Field(finish, "Inside") is { } within)
            {
                if (TryLength(within, out var authored) && authored > 0) inside = authored;
                else { errors.Add(($"{Code}-inside-invalid:{name}: inside is the positive radius of the round on the cavity side.", finish.Span)); continue; }
            }
            if (mayConsume is null)
                errors.Add(($"{Code}-may-consume-invalid:{name}: mayConsume takes a list of faces the finish may use up, such as mayConsume: [Rib.Top, Rib.Wall].", finish.Span));
            else if (kind != "Fillet" && !capChamfer)
                errors.Add(($"{Code}-kind:{name}: 'where' selects edges for EdgeFinish<Fillet> only; '{name}' is {(kind is null ? "missing its kind" : $"a {kind}")}.", finish.Span));
            else if (where is null && cap is null && !convex)
                errors.Add(($"{Code}-where-invalid:{name}: 'where' takes a junction: write where: A meets B, where A and B are Compose operations by name or 'role Name' for every operation with that role.", finish.Span));
            else if (extra is not null)
                errors.Add(($"{Code}-field-unknown:{name}: '{extra}' cannot be used with this fillet selector.", finish.Span));
            else if (duplicate is not null)
                errors.Add(($"{Code}-field-duplicate:{name}: '{duplicate}' must be given once.", finish.Span));
            else if (!TryLength(Field(finish, size), out var radius) || !(radius > 0))
                errors.Add((capChamfer ? $"{RimChamferCode}-distance-invalid:{name}: a rim chamfer needs one positive distance."
                    : $"{Code}-radius-invalid:{name}: a junction fillet needs a positive radius.", finish.Span));
            else if (convex && Field(finish, "Unsafe") is { } mode)
            {
                if (mode is CallSyntax { Target: ReferenceSyntax { Name.Text: "Spindle" },
                        Arguments: [{ Name: null, Default: null, Value: var sourceRound }] }
                    && TryLength(sourceRound, out var r) && r > 0 && r < radius && finishes.Length == 1)
                    found.Add(new Finish.Convex(name, radius, finish.Span, r) { MayConsume = mayConsume });
                else
                    errors.Add(($"{Code}-spindle-invalid:{name}: use unsafe: Spindle(sourceRound) on a single ConvexEdges finish with 0 < sourceRound < radius.", finish.Span));
            }
            else if (convex)
                found.Add(new Finish.Convex(name, radius, finish.Span) { MayConsume = mayConsume });
            else if (cap is not null)
                found.Add(new Finish.Boundary(name, radius, finish.Span, cap, rim.Profile ?? WallProfile(finish), capChamfer) { MayConsume = mayConsume, Inside = inside });
            else
                found.Add(new Finish.Between(name, radius, finish.Span, new(where!.Left.Name.Text, where.Left.Role), new(where.Right.Name.Text, where.Right.Role)) { MayConsume = mayConsume, Inside = inside });
        }
        // Remove the finishes, last first; a Modify left empty goes with them.
        var removals = new List<FirmamentV2SourceSpan>();
        foreach (var owner in declarations.Where(d => d.Type.Name.Text == "Modify" && d.Body is not null))
        {
            var mine = owner.Body!.Statements.Where(s => finishes.Contains(s)).ToArray();
            if (mine.Length == 0) continue;
            if (mine.Length == owner.Body.Statements.Count) removals.Add(owner.Span); else removals.AddRange(mine.Select(m => m.Span));
        }
        foreach (var finish in finishes)
            if (!removals.Any(span => span.Start <= finish.Span.Start && span.Start + span.Length >= finish.Span.Start + finish.Span.Length))
                errors.Add(($"{Code}-host-invalid: a junction fillet belongs inside the Modify block of a Compose body.", finish.Span));
        // Preserve authored offsets for diagnostics and reports while eliding the junction syntax.
        var stripped = source.ToCharArray();
        foreach (var span in removals)
            for (var i = span.Start; i < span.Start + span.Length; i++)
                if (stripped[i] is not ('\r' or '\n')) stripped[i] = ' ';
        var host = declarations.FirstOrDefault(d => d.Type.Name.Text == "Modify" && d.Body?.Statements.Any(s => finishes.Contains(s)) == true)?.Name?.Text;
        return new(new string(stripped), found, errors, host) { FaceUses = Uses() };

        // A face as authored, Rib.Top or face(Rib.Top), as Rib.Top.
        static string? FaceName(ExpressionSyntax? expression) => expression switch
        {
            CallSyntax { Target: ReferenceSyntax { Name.Text: "face" }, Arguments: [{ Name: null, Value: MemberSyntax inner }] } => FaceName(inner),
            MemberSyntax { Target: ReferenceSyntax, Member.Text: var member } named when FaceMembers.Contains(member) => FirmamentSyntaxValues.Reference(named),
            _ => null
        };

        static IReadOnlyList<string>? MayConsume(DeclarationSyntax finish)
        {
            if (Field(finish, "MayConsume") is not { } value) return [];
            if (value is not SequenceSyntax { Items: { Count: > 0 } items }) return null;
            var names = items.Select(item => item.Name is null ? FaceName(item.Value) : null).ToArray();
            return names.Contains(null) ? null : names!;
        }

        FaceUse[] Uses() => [.. FirmamentSyntaxTraversal.Expressions(document).OfType<MemberSyntax>()
            .Select(member => (Face: FaceName(member), member.Span))
            .Where(use => use.Face is not null)
            .Select(use => (use.Face, use.Span, Owners: declarations.Where(d => Holds(d.Span, use.Span)).OrderBy(d => d.Span.Length).ToArray()))
            .Where(use => use.Owners.Length > 0 && !use.Owners.Any(d => d.Type.Name.Text == "Compose")
                && use.Owners[0].Body?.Statements.OfType<FieldSyntax>().Any(f => FirmamentSyntaxFields.SameField(f.Name.Text, "MayConsume") && Holds(f.Span, use.Span)) != true)
            .Select(use => new FaceUse(use.Face!, use.Owners[0].Type.Name.Text, use.Owners[0].Name?.Text ?? use.Owners[0].Type.Name.Text, use.Span))];
        static bool Holds(FirmamentV2SourceSpan outer, FirmamentV2SourceSpan inner) => outer.Start <= inner.Start && outer.Start + outer.Length >= inner.Start + inner.Length;

        bool TryLength(ExpressionSyntax? expression, out double length)
        {
            if (FirmamentSyntaxValues.TryMeasure(expression, "mm", out length)) return true;
            if (expression is null) return false;
            if (values is null)
            {
                values = new(source);
                values.BindExpandedScalars(source, []);
            }
            return FirmamentSyntaxValues.TryMeasure(values.NominalExpression(expression), "mm", out length);
        }

        static MemberSyntax? FaceMember(DeclarationSyntax declaration) => Field(declaration, "On") is CallSyntax
            { Target: ReferenceSyntax { Name.Text: "face" }, Arguments: [{ Name: null, Value: MemberSyntax member }] }
            ? member : null;

        string? Cap(DeclarationSyntax declaration) => (FaceMember(declaration) ?? (Field(declaration, "On") is MemberSyntax
                { Target: ReferenceSyntax { Name.Text: var operation } } direct && profiled.Contains(operation) ? direct : null)) is { Member.Text: "Floor" or "Top" or "Bottom" } member
            && FirmamentSyntaxValues.Reference(member) is { } name ? $"face({name})" : null;
    }

    /// <summary>The finishes that name a circular profile's own rim (<c>target: ring.Outer; on: Top</c>, or a Base's
    /// <c>face: +Z; target: Boundary</c>), with the cap of the one Compose operation that profile bounds.</summary>
    private static Dictionary<DeclarationSyntax, (string Face, string? Profile)> CircularRimCaps(
        IReadOnlyList<DeclarationSyntax> declarations, IReadOnlyList<DeclarationSyntax> finishes)
    {
        var found = new Dictionary<DeclarationSyntax, (string, string?)>();
        var circles = declarations.Where(d => d.Type.Name.Text == "Profile" && d.Name is not null
                && d.Initializer is ObjectSyntax { Type: ReferenceSyntax { Name.Text: "Circle2" } }).Select(d => d.Name!.Text).ToHashSet(StringComparer.Ordinal);
        if (circles.Count == 0) return found;
        var composes = declarations.Where(d => d.Type.Name.Text == "Compose" && d.Body is not null).ToArray();
        foreach (var finish in finishes.Where(d => Kind(d) is "Fillet" or "Chamfer"))
        {
            var fields = finish.Body?.Statements.OfType<FieldSyntax>().Select(f => f.Name.Text).ToArray() ?? [];
            string[] known = ["On", "Face", "Target", "Radius", "Distance", "Kind"];
            if (fields.Any(f => !known.Any(k => FirmamentSyntaxFields.SameField(f, k)))) continue;
            var side = ProfileBoundaryChamferSourceBinder.CapSide(finish);
            var compose = composes.Where(c => declarations.Any(m => m.Type.Name.Text == "Modify" && m.Name?.Text == c.Name?.Text
                && m.Body?.Statements.Contains(finish) == true)).ToArray();
            if (side is null || compose is not [var host]) continue;
            var operations = host.Body!.Statements.OfType<DeclarationSyntax>()
                .Where(d => d.Name is not null && FirmamentSyntaxValues.Reference(Field(d, "Profile")) is not null).ToArray();
            var wall = WallProfile(finish);
            var owners = wall is not null ? operations.Where(d => FirmamentSyntaxValues.Reference(Field(d, "Profile")) == wall).ToArray()
                : FirmamentSyntaxValues.Reference(Field(finish, "Target")) == "Boundary" ? operations.Where(d => d.Type.Name.Text == "Base").ToArray() : [];
            if (owners is not [{ Type.Name.Text: "Base" or "Boss" } owner]) continue;
            var profile = FirmamentSyntaxValues.Reference(Field(owner, "Profile"))!;
            // A boss has no bottom rim of its own: that is where it meets the body below.
            if (!circles.Contains(profile) || owner.Type.Name.Text == "Boss" && side == "Bottom") continue;
            found.Add(finish, ($"face({owner.Name!.Text}.{side})", profile));
        }
        // A boss rounded at its rim and at its root is one construction, whose arcs may meet.
        foreach (var finish in found.Keys.ToArray())
            if (finishes.Any(other => !found.ContainsKey(other) && WallProfile(other) == found[finish].Item2)) found.Remove(finish);
        return found;
    }

    private static string? Kind(DeclarationSyntax declaration)
        => (declaration.Type.Arguments.Count == 1 ? FirmamentSyntaxValues.Reference(declaration.Type.Arguments[0].Value) : null)
            ?? FirmamentSyntaxValues.Reference(Field(declaration, "Kind"));

    private static string? WallProfile(DeclarationSyntax declaration) => Field(declaration, "Target") is MemberSyntax { Member.Text: "Outer" } member
        ? FirmamentSyntaxValues.Reference(member.Target) : null;

    internal sealed record BodyInput(
        BrepBody Body, string FeatureId, BrepBody? NamedBody, SemanticTopologyCorrespondence? Correspondence,
        Func<string, FirmamentStepExportResult> Complete, IReadOnlyDictionary<FaceId, ComposeFaceOrigin>? Origins = null,
        Func<BrepBody, KernelResult<BrepBody>>? AfterFinishes = null);

    internal static KernelResult<FirmamentStepExportResult> Export(Request request,
        Func<string, (KernelResult<FirmamentStepExportResult> Export, FirmamentV2ParseResult Admission, bool Filleted)> build)
    {
        if (request.Errors.Count > 0)
            return KernelResult<FirmamentStepExportResult>.Failure(request.Errors.Select(e => Error(e.Message, e.Span)).ToArray());
        var (unfinished, parsed, filleted) = build(request.Stripped);
        if (!unfinished.IsSuccess || filleted) return unfinished;

        // Older routes can retain topology that predates their last finish. Use their exported body.
        var artifact = unfinished.Value;
        var imported = Step242Importer.ImportBody(artifact.StepText);
        var body = imported.IsSuccess ? imported.Value : artifact.RuntimeBody;
        if (body is null) return Refuse(request, "the body before finishing could not be read back: " + string.Join("; ", imported.Diagnostics.Select(d => d.Message)));
        var result = Apply(request, parsed, new(body, artifact.ExportedFeatureId, artifact.RuntimeBody,
            artifact.RuntimeCorrespondence, step => artifact with { StepText = step }));
        return result.IsSuccess ? KernelResult<FirmamentStepExportResult>.Success(result.Value, unfinished.Diagnostics.Concat(result.Diagnostics)) : result;
    }

    internal static KernelResult<FirmamentStepExportResult> Apply(Request request, FirmamentV2ParseResult parsed, BodyInput input)
    {
        var body = input.Body;
        var warnings = new List<KernelDiagnostic>();
        // The Compose operations as the build bound them (the regex reader is the fallback for sources the V2 parser
        // does not bind).
        var composition = parsed.BoundComposition ?? PrismaticProfileCompositionParser.Parse(parsed.BoundSource ?? request.Stripped);
        if (composition.Feature is not { } feature)
            return Refuse(request, "the edge finish needs an admitted Compose body"
                + (composition.Diagnostics.Count > 0 ? $" ({string.Join("; ", composition.Diagnostics.Take(3))})" : ""));
        var authoredFinishes = request.Finishes;
        if (WithInsides(request, feature, out var misplaced) is { } paired) request = paired;
        else return Refuse(misplaced!.Value.Finish, misplaced.Value.Why);
        var rounds = request.Finishes.Where(finish => input.AfterFinishes is null || finish is not Finish.Between between
            || !feature.PlanarCapAdditions.Any(addition => AtClippedAddition(between, addition))
                && !feature.FaceFeatures.OfType<PrismaticFaceFeature.WallBoss>().Any(boss => boss.IsFoot(between))).ToArray();
        // Sections that change with height have no prism to test a face against: the faces' own origins say whose they are.
        CrownedBridge? crown = null; Dictionary<Finish, HashSet<EdgeId>>? owned = null;
        if (rounds.Length > 0 && DraftedSectionStack.HasVaryingSections(feature))
        {
            if (input.Origins is not { } origins)
                return Refuse(request.Finishes[0], "a varying stack needs Compose face provenance to resolve its junctions.");
            crown = FindCrownedBridge(request.Finishes, feature, composition.Profiles);
            if (crown is not null) rounds = rounds.Except(crown.Finishes).ToArray();
            owned = rounds.OfType<Finish.Between>().ToDictionary(finish => (Finish)finish, finish => SelectOwnedEdges(body, feature, origins, finish).ToHashSet());
            // A tray that only turns out has no corner for the wider of the two derived rounds.
            foreach (var idle in owned.Where(pair => pair.Value.Count == 0 && pair.Key.OnlyFills is not null).Select(pair => pair.Key).ToArray())
            { owned.Remove(idle); rounds = [.. rounds.Where(finish => finish != idle)]; }
            if (owned.FirstOrDefault(pair => pair.Value.Count == 0).Key is { } nowhere)
                return Refuse(nowhere, "no edge of the body lies where these operations meet");
        }
        if (rounds.Length > 0)
        {
            var selectionCorrespondence = input.Correspondence;
            if (rounds.OfType<Finish.Boundary>().Any(finish => finish.WallProfile is not null))
            {
                var merged = BrepSplitFaceMerge.Merge(body, orientLoops: true);
                if (!ReferenceEquals(merged, body) && selectionCorrespondence is not null)
                    selectionCorrespondence = FaceCorrespondenceTransfer.Transfer(body, selectionCorrespondence, merged, 0d);
                body = merged;
            }
            // Every finish's edges are rounded in one construction, each by its own radius: a later finish never has
            // to round a body an earlier one already rounded.
            var sides = new List<(Finish.Between Finish, IReadOnlyList<Prism> Left, IReadOnlyList<Prism> Right)>();
            foreach (var finish in rounds.OfType<Finish.Between>().Where(_ => owned is null))
            {
                var left = Prisms(feature, composition.Profiles, finish.Left, out var leftError);
                var right = Prisms(feature, composition.Profiles, finish.Right, out var rightError);
                if ((leftError ?? rightError) is { } error) return Refuse(finish, error);
                sides.Add((finish, left!, right!));
            }
            var boundaries = rounds.OfType<Finish.Boundary>().ToArray();
            var convexRounds = rounds.OfType<Finish.Convex>().ToArray();
            var capEdges = new Dictionary<Finish.Boundary, HashSet<EdgeId>>();
            if (boundaries.Length > 0)
            {
                var capFaces = FirmamentBuildAndExport.ComposeOperationCapFaces(feature, body, selectionCorrespondence);
                foreach (var finish in boundaries)
                {
                    // An end turned onto a leaning plane is off its level; its provenance still says whose it is.
                    if (capFaces.GetValueOrDefault(finish.Face) is not [var id] && (!finish.Face.EndsWith(".Bottom)", StringComparison.Ordinal)
                        || (id = LeaningEnd(feature, input.Origins, finish.Face[5..^8])) == 0))
                        return Refuse(finish, "the selector must resolve to exactly one exposed planar cap.");
                    var face = body.Topology.GetFace(new FaceId(id));
                    var outerLoops = face.LoopIds.Where(loop => body.Bindings.TryGetFaceBoundaryRoleBinding(loop, out var role)
                        && role.Role == FaceBoundaryRole.Outer).ToArray();
                    if (outerLoops is not [var outer])
                        return Refuse(finish, "the selected cap must have one outer boundary.");
                    var edges = body.Topology.GetLoop(outer).CoedgeIds
                        .Select(coedge => body.Topology.GetCoedge(coedge).EdgeId).ToHashSet();
                    if (finish.WallProfile is { } profile)
                    {
                        if (!composition.Profiles.TryGetValue(profile, out var footprint) || footprint.Loops is not [{ IsOuter: true }])
                            return Refuse(finish, "a named wall profile must have one outer loop.");
                        var walls = FirmamentBuildAndExport.ProfileWalls(selectionCorrespondence, profile);
                        var wallEdges = body.Topology.Faces.Where(wall => walls.Contains(wall.Id.Value) && wall.Id != face.Id)
                            .SelectMany(wall => wall.LoopIds).SelectMany(loop => body.Topology.GetLoop(loop).CoedgeIds)
                            .Select(coedge => body.Topology.GetCoedge(coedge).EdgeId);
                        edges.IntersectWith(wallEdges);
                        if (edges.Count == 0) return Refuse(finish, $"the selected cap has no boundary edges along {profile}.Outer.");
                    }
                    capEdges.Add(finish, edges);
                }
            }
            var named = rounds.Any(finish => finish.MayConsume.Count > 0) ? FirmamentBuildAndExport.ComposeOperationCapFaces(feature, body, selectionCorrespondence) : null;
            foreach (var finish in rounds)
                if (finish.MayConsume.FirstOrDefault(face => !named!.ContainsKey($"face({face})")
                        && !(face.EndsWith(".Wall", StringComparison.Ordinal) && feature.Operations.Any(o => o.Name == face[..^5]))) is { } unknown)
                    return Refuse(finish, $"mayConsume names '{unknown}', which is not a face of Compose {feature.Name}");
            var mouths = new List<(Finish.Mouth Finish, Func<Point3D, bool> Rim)>();
            foreach (var finish in rounds.OfType<Finish.Mouth>())
            {
                if (MouthRim(composition, feature, finish, out var why) is not { } rim) return Refuse(finish, why);
                mouths.Add((finish, rim));
            }
            var claimed = rounds.ToDictionary(finish => finish, _ => 0);
            var finishOf = new Dictionary<EdgeId, Finish>();
            var touching = sides.ToDictionary(s => s.Finish, _ => (Left: 0, Right: 0));
            var offered = 0;
            Finish? conflict = null;
            var chamfered = capEdges.Where(pair => pair.Key.Chamfer).SelectMany(pair => pair.Value).ToHashSet();
            var sharp = body;
            var rounded = UniformRounding.RoundSelectedEdges(body, edge =>
            {
                static bool Upright(SurfaceGeometry s) => s.Plane is not { } plane || double.Abs(plane.Normal.ToVector().Z) < 1e-9;
                static bool In(IReadOnlyList<Prism> side, Point3D p, SurfaceGeometry s) => side.Any(prism => prism.Holds(p, s));
                double? radius = null;
                Finish? first = null;
                offered++;
                void Claim(Finish finish)
                {
                    first ??= finish; finishOf[edge.Edge] = first;
                    if (first.Radius != finish.Radius || IsChamfer(first) != IsChamfer(finish)) conflict = finish;
                    radius ??= finish.Radius;
                    claimed[finish]++;
                }
                if (!edge.Concave)
                    foreach (var finish in convexRounds) Claim(finish);
                foreach (var (finish, left, right) in sides)
                {
                    var (aL, aR, bL, bR) = (In(left, edge.InsideA, edge.SurfaceA), In(right, edge.InsideA, edge.SurfaceA), In(left, edge.InsideB, edge.SurfaceB), In(right, edge.InsideB, edge.SurfaceB));
                    var t = touching[finish]; touching[finish] = (t.Left + (aL || bL ? 1 : 0), t.Right + (aR || bR ? 1 : 0));
                    var corner = finish.Left == finish.Right && aL && bL && Upright(edge.SurfaceA) && Upright(edge.SurfaceB);
                    if (!corner && !(aL && !aR && bR && !bL || aR && !aL && bL && !bR)) continue;
                    Claim(finish);
                }
                foreach (var (finish, edges) in capEdges)
                    if (edges.Contains(edge.Edge)) Claim(finish);
                if (!edge.Concave)
                    foreach (var (finish, rim) in mouths)
                        if (rim(edge.Midpoint)) { Claim(finish); chamfered.Add(edge.Edge); }
                foreach (var (finish, edges) in owned ?? [])
                    if (edges.Contains(edge.Edge)) Claim(finish);
                return radius;
            }, convexRounds.FirstOrDefault()?.SourceRound, chamfered.Contains, consume: true, out var outcome);
            if (conflict is not null) return Refuse(conflict, "an edge it selects is also selected by another finish of a different size or kind");
            // Edges are offered before anything is built, so a finish that claimed none is reported as such even when
            // the construction refuses later; a refusal before any edge was offered is reported as itself.
            if (offered == 0 && !rounded.IsSuccess) return Refuse(rounds[0], string.Join("; ", rounded.Diagnostics.Select(d => d.Message)), all: rounds);
            if (sides.FirstOrDefault(s => claimed[s.Finish] == 0).Finish is { } empty)
                return Refuse(empty, $"no edge of the body lies where these operations meet ({touching[empty].Left} edges touch {Describe(empty.Left)}'s faces, {touching[empty].Right} touch {Describe(empty.Right)}'s)");
            if (mouths.FirstOrDefault(m => claimed[m.Finish] == 0).Finish is { } closed)
                return Refuse(closed, "the pocket opens on no flat face with a sharp rim.");
            if (capEdges.Keys.FirstOrDefault(finish => claimed[finish] == 0) is { } emptyCap)
                return Refuse(emptyCap, "the selected cap has no sharp boundary edges.");
            if (convexRounds.FirstOrDefault(finish => claimed[finish] == 0) is { } emptyRound)
                return Refuse(emptyRound, "the body has no sharp convex edges.");
            if (rounded.IsSuccess && owned?.FirstOrDefault(pair => claimed[pair.Key] < pair.Value.Count).Key is { } partly)
                return Refuse(partly, "an edge it selects borders a freeform or toroidal face, which the ball cannot follow yet.");
            var inRuns = false;
            if (!rounded.IsSuccess && owned is not null && capEdges.Keys.All(finish => !finish.Chamfer) && rounds.All(finish => finish is Finish.Between or Finish.Boundary)
                && InRuns(sharp, feature, input.Origins!, rounds, capEdges, out var unfinished) is var staged)
            {
                if (staged is not null) { rounded = KernelResult<BrepBody>.Success(staged); inRuns = true; }
                else if (unfinished is { } left && outcome.Refusal?.Code.EndsWith("unsupported", StringComparison.Ordinal) == true) return Refuse(left.Finish, left.Why);
            }
            if (!rounded.IsSuccess)
            {
                // The finishes whose edges did not fit, or all of them when the construction cannot say.
                var stuck = (outcome.Refusal?.Edges ?? []).Select(finishOf.GetValueOrDefault).OfType<Finish>().Distinct().ToArray();
                if (stuck.Length == 0) stuck = rounds;
                return Refuse(stuck[0], string.Join("; ", rounded.Diagnostics.Select(d => d.Message)), all: stuck);
            }
            if (!inRuns && (outcome.Consumed.Count > 0 || outcome.Slivers.Count > 0))
            {
                var lost = Losses(request, body, feature, composition.Profiles, owned is null ? null : input.Origins, outcome, finishOf,
                    FirmamentBuildAndExport.ComposeOperationCapFaces(feature, body, selectionCorrespondence));
                if (lost.Any(d => d.Severity == KernelDiagnosticSeverity.Error)) return KernelResult<FirmamentStepExportResult>.Failure(lost);
                warnings.AddRange(lost);
            }
            // Faces the construction left split on one surface go back together before export.
            body = BrepSplitFaceMerge.Merge(rounded.Value);
        }
        if (crown is { } junction)
        {
            var result = BrepCrownedBridgeFillet.Apply(body, junction.Supports);
            if (result.Body is null) return Refuse(junction.Finishes[0], result.Error!, junction.Finishes);
            body = result.Body;
        }
        if (input.AfterFinishes is { } after)
        {
            var revised = after(body);
            if (!revised.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(revised.Diagnostics);
            body = revised.Value;
        }
        var receipts = authoredFinishes.Select(f => f.Name)
            .Select(name => new FirmamentFeatureReceipt(request.Host ?? input.FeatureId, "EdgeFinish", name));
        // Faces the fillet kept are the faces they were; a rounding face belongs to the finish whose radius it has.
        var correspondence = input.Correspondence is { } before && input.NamedBody is { } built
            ? FaceCorrespondenceTransfer.Transfer(built, before, body, request.Finishes.Max(f => f.Radius), surface =>
                FaceCorrespondenceTransfer.RoundingRadius(surface) is { } r && request.Finishes.Where(f => Math.Abs(f.Radius - r) < 1e-7).ToArray() is [var only]
                    ? ($"face({only.Name}.Fillet)", $"edgefinish:{only.Name}") : null)
            : null;
        // PMI is written against the filleted body, through the names its faces kept.
        var pmi = Array.Empty<Step242SemanticPmi>();
        if (parsed.Document is { Pmi.Count: > 0 } document && correspondence is not null)
        {
            var holes = (feature.ShaftHoles ?? []).Select(h => (h.Name, h.StableId)).Concat((feature.CounterboreHoles ?? []).Select(h => (h.Name, h.StableId)))
                .Concat((feature.CountersinkHoles ?? []).Select(h => (h.Name, h.StableId))).ToDictionary(h => h.Name, h => h.StableId, StringComparer.Ordinal);
            pmi = FirmamentBuildAndExport.BuildV2SemanticPmi(document, [], feature.Name, holes, correspondence, body,
                FirmamentBuildAndExport.ComposeOperationCapFaces(feature, body, correspondence), feature).ToArray();
        }
        var step = Step242Exporter.ExportBody(body, pmi, new Step242ExportOptions { ProductName = input.FeatureId });
        if (!step.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure([.. step.Diagnostics, .. warnings]);
        var export = input.Complete(step.Value);
        return KernelResult<FirmamentStepExportResult>.Success(export with
        {
            RuntimeStepPmi = pmi,
            RuntimeBody = body,
            RuntimeCorrespondence = correspondence,
            RuntimeAdmissionDocument = export.RuntimeAdmissionDocument ?? parsed.Document,
            // Retained CIR described the body before filleting; it no longer holds.
            Cir = null,
            MaterializedFeatures = [.. export.MaterializedFeatures, .. receipts],
        }, warnings);
    }

    /// <summary>
    /// Says which faces the finishes used up or left only a sliver of. A face nothing refers to is a warning, silenced by
    /// <c>mayConsume</c>; one that a datum, a dimension, an interface or another finish still names is an error.
    /// </summary>
    private static KernelDiagnostic[] Losses(Request request, BrepBody body, PrismaticProfileCompositionFeature feature, IReadOnlyDictionary<string, ResolvedProfile2D> profiles,
        IReadOnlyDictionary<FaceId, ComposeFaceOrigin>? origins, LocalRounding.Outcome outcome, IReadOnlyDictionary<EdgeId, Finish> finishOf, IReadOnlyDictionary<string, int[]> caps)
    {
        static string N(double value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        static string At(Point3D p) => $"a face at ({N(p.X)}, {N(p.Y)}, {N(p.Z)})";
        static string Size(Finish finish) => IsChamfer(finish) ? $"{N(finish.Radius)} mm" : $"R{N(finish.Radius)}";
        string? Name(FaceId id, SurfaceGeometry surface, Point3D on)
        {
            if (caps.FirstOrDefault(cap => cap.Value.Contains(id.Value)).Key is { } cap) return cap["face(".Length..^1];
            if (origins is not null) return origins.TryGetValue(id, out var origin) && origin.Role == ComposeFaceRole.Side ? origin.Operation + ".Wall" : null;
            var owners = feature.Axis != "+Z" || surface.Plane is { } plane && double.Abs(plane.Normal.ToVector().Z) > 1e-9 ? []
                : feature.Operations.Where(o => profiles.TryGetValue(o.ProfileReference, out var p) && (p.ConstructionPlane is not { } at || WorldXy(at))
                    && new Prism(p, double.Min(o.From, o.To), double.Max(o.From, o.To)).Holds(on, surface)).ToArray();
            return owners is [var owner] ? owner.Name + ".Wall" : null;
        }
        // An operation's wall is several faces: whether one of them is still there.
        var used = outcome.Consumed.Select(x => x.Face).ToHashSet();
        bool Remains(string name) => name.EndsWith(".Wall", StringComparison.Ordinal) && body.Topology.Faces.Any(face =>
        {
            if (used.Contains(face.Id) || !body.TryGetFaceSurfaceGeometry(face.Id, out var surface) || surface is null) return false;
            var points = face.LoopIds.SelectMany(loop => body.Topology.GetLoop(loop).CoedgeIds).Select(id => body.Topology.GetEdge(body.Topology.GetCoedge(id).EdgeId))
                .SelectMany(edge => new[] { edge.StartVertexId, edge.EndVertexId }).Select(v => body.TryGetVertexPoint(v, out var p) ? p : (Point3D?)null).OfType<Point3D>().ToArray();
            if (points.Length == 0) return false;
            var on = points[0] + points.Aggregate(Vector3D.Zero, (v, p) => v + (p - points[0])) * (1d / points.Length);
            if (surface.Cylinder is { } cylinder)
            {
                var axis = cylinder.Axis.ToVector(); var radial = (on - cylinder.Origin) - axis * (on - cylinder.Origin).Dot(axis);
                if (radial.Length < 1e-9) radial = (points[0] - cylinder.Origin) - axis * (points[0] - cylinder.Origin).Dot(axis);
                on = cylinder.Origin + axis * (on - cylinder.Origin).Dot(axis) + radial * (cylinder.Radius / radial.Length);
            }
            return Name(face.Id, surface, on) == name;
        });
        var found = new List<KernelDiagnostic>();
        foreach (var group in outcome.Consumed.Select(used => (used.SurvivesBelow, Finish: finishOf[used.Edge], Name: Name(used.Face, used.Surface, used.On), Place: At(used.On)))
                     .GroupBy(x => x.Finish))
        {
            var finish = group.Key; var size = Size(finish);
            var faces = group.GroupBy(x => x.Name ?? x.Place).Select(x => (Face: x.Key, Named: x.First().Name is not null, Below: x.Min(y => y.SurvivesBelow), Part: Remains(x.Key))).ToArray();
            FaceUse? User(string face) => request.FaceUses.FirstOrDefault(use => use.Face == face && !(use.Kind == "EdgeFinish" && use.Name == finish.Name));
            foreach (var (face, _, below, part) in faces)
                if (!part && User(face) is { } user)
                    found.Add(Error($"firmament-finish-consumes-used-face:{finish.Name}: {finish.Name} ({size}) uses up {face}, which {user.Kind} {user.Name} refers to. The face survives below {N(below)} mm; use a smaller size, or refer to a face that remains.", finish.Span));
            var unstated = faces.Where(x => !finish.MayConsume.Contains(x.Face) && (x.Part || User(x.Face) is null)).ToArray();
            if (unstated.Length == 0) continue;
            var accepted = finish.MayConsume.Concat(unstated.Where(x => x.Named).Select(x => x.Face)).ToArray();
            found.Add(Warning($"firmament-finish-consumes-face:{finish.Name}: {finish.Name} ({size}) uses up {string.Join(" and ", unstated.Select(x => $"{(x.Part ? "part of " : "")}{x.Face}, which survives below {N(x.Below)} mm"))}."
                + (unstated.All(x => x.Named) ? $" To accept this, add mayConsume: [{string.Join(", ", accepted)}]." : ""), finish.Span));
        }
        foreach (var sliver in outcome.Slivers)
        {
            var finish = finishOf[sliver.Edge]; var name = Name(sliver.Face, sliver.Surface, sliver.On) ?? At(sliver.On);
            var message = $"{finish.Name} leaves only a sliver of {name}, {(sliver.Width < 1e-3 ? "under 0.001" : N(sliver.Width))} mm wide. Use a smaller size to keep the face, or the size that uses it up exactly.";
            found.Add(sliver.Width < 1e-5 ? Error($"firmament-finish-sliver:{finish.Name}: {message}", finish.Span) : Warning($"firmament-finish-sliver:{finish.Name}: {message}", finish.Span));
        }
        return [.. found];
    }

    private static KernelDiagnostic Warning(string message, FirmamentV2SourceSpan span) => Error(message, span) with { Severity = KernelDiagnosticSeverity.Warning };

    internal static bool AtClippedAddition(Finish.Between finish, PrismaticPlanarCapAddition addition)
    {
        var seat = addition.Seat[..^7];
        return !finish.Left.Role && !finish.Right.Role
            && (finish.Left.Name == addition.Name && finish.Right.Name == seat
                || finish.Right.Name == addition.Name && finish.Left.Name == seat);
    }

    /// <summary>Whether a point lies on the pocket's outline in the plane it opens from; null when it has no such rim.</summary>
    private static Func<Point3D, bool>? MouthRim(PrismaticProfileCompositionParseResult composition, PrismaticProfileCompositionFeature feature,
        Finish.Mouth finish, out string error)
    {
        var pocket = (feature.Pockets ?? []).SingleOrDefault(item => item.Name == finish.Pocket);
        (error, var frame) = ("the selector needs a finite pocket with one closed profile loop.", (ConstructionPlane?)null);
        if (pocket is null || !feature.Placement.TryResolveConstructionPlane(out frame, out _) || frame is null
            || composition.Profiles[pocket.ProfileReference].Loops is not [{ IsOuter: true, Segments: var segments }]) return null;
        error = "the chamfer distance must be smaller than the pocket depth.";
        if (finish.Distance >= pocket.Depth) return null;
        var level = pocket.Mouth;
        return p => { var q = p - frame.Origin; return double.Abs(q.Dot(frame.AxisZ.ToVector()) - level) < 1e-6
            && segments.Min(s => Prism.Distance(s.Geometry, q.Dot(frame.AxisX.ToVector()), q.Dot(frame.AxisY.ToVector()))) < 1e-6; };
    }

    private sealed record CrownedBridge(Finish[] Finishes, BrepCrownedBridgeFillet.Supports Supports);

    private static CrownedBridge? FindCrownedBridge(IReadOnlyList<Finish> finishes, PrismaticProfileCompositionFeature feature,
        IReadOnlyDictionary<string, ResolvedProfile2D> profiles)
    {
        static bool Near(double a, double b) => double.Abs(a - b) < 1e-6;
        if (feature.Roof is not { } roof || feature.Axis != "+Z"
            || !Near(roof.Center.Y, 0) || !Near(roof.MinY, -roof.MaxY) || !Near(roof.FlatMinY, -roof.FlatMaxY)
            || feature.Placement.AnchorX != 0 || feature.Placement.AnchorY != 0 || feature.Placement.AnchorZ != 0
            || roof.Footprint.Loops is not [{ IsOuter: true, Segments: { Count: 4 } outline }]
            || outline.Any(segment => segment.Geometry is not LineArcLineSegment2D))
            return null;

        var ends = outline.Select(segment => ((LineArcLineSegment2D)segment.Geometry).Start.X).ToArray();
        var end = ends.Max();
        if (end <= 0 || ends.Any(x => !Near(double.Abs(x), end))) return null;
        var bridge = feature.Operations.Single(operation => operation.Name == roof.Owner);
        var stock = feature.Operations.Single(operation => operation.Intent == PrismaticProfileIntent.Base);
        if (!Near(stock.To, bridge.From)) return null;
        foreach (var hub in feature.Operations.Where(operation => operation.Intent == PrismaticProfileIntent.Add
                     && operation.Name != bridge.Name && Near(operation.From, stock.To) && operation.DraftRadians == 0))
        {
            if (!profiles.TryGetValue(hub.ProfileReference, out var profile) || !WorldXy(profile.EffectiveConstructionPlane)
                || profile.Loops is not [{ IsOuter: true, Segments: [{ Geometry: LineArcFullCircle2D circle }] }]
                || !Near(circle.Center.X, 0) || !Near(circle.Center.Y, 0)) continue;
            if (Between(stock, bridge) is not [var foot] || Between(stock, hub) is not [var ring]
                || Between(bridge, hub) is not [var crown] || !Near(foot.Radius, ring.Radius) || !Near(foot.Radius, crown.Radius))
                continue;
            return new([foot, ring, crown], new(foot.Radius, roof.MaxY, circle.Radius, roof.Radius, roof.Center.Z,
                stock.To, roof.Top, end, hub.To));
        }
        return null;

        Finish[] Between(PrismaticProfileOperation a, PrismaticProfileOperation b) => finishes.OfType<Finish.Between>().Where(f => !f.Left.Role && !f.Right.Role
            && (f.Left.Name == a.Name && f.Right.Name == b.Name || f.Left.Name == b.Name && f.Right.Name == a.Name)).ToArray();
    }

    private static string InsideOf(PrismaticProfileCompositionFeature feature) => feature.Name + ".Inside";

    /// <summary>
    /// A hollow body's outside rounds with the rounds its cavity gets for them. The wall is one thickness, so the cavity's
    /// round shares the outside one's centre line: less the wall where the wall turns out (sharp, for a round no larger
    /// than the wall), and more by the wall where it turns in. <c>inside</c> states another radius, as a casting often has. A round authored on the
    /// cavity's own floor stands instead of the derived one.
    /// </summary>
    private static Request? WithInsides(Request request, PrismaticProfileCompositionFeature feature, out (Finish Finish, string Why)? misplaced)
    {
        misplaced = null;
        var stock = feature.Operations.FirstOrDefault(o => o.Intent == PrismaticProfileIntent.Base);
        var floor = $"face({feature.Name}.Floor)";
        var finishes = new List<Finish>();
        foreach (var finish in request.Finishes)
        {
            var at = feature.Hollow is not { } hollow || stock is null || IsChamfer(finish) ? null : finish switch
            {
                Finish.Between { Left: { Role: false } left, Right: var right } when left == right && left.Name == stock.Name && DraftedSectionStack.IsDrafted(feature) => "corners",
                Finish.Boundary { WallProfile: null } rim when rim.Face == $"face({stock.Name}.Bottom)" && FirmamentBuildAndExport.HollowFloor(feature) is not null => "floor",
                _ => null,
            };
            if (at is null)
            {
                finishes.Add(finish);
                if (finish.Inside is null) continue;
                misplaced = (finish, "inside belongs to an outside round of a hollow body: the corners of a drafted Base (where: Stock meets Stock) or the rim of its closed end. Round the corners of an undrafted one in its Profile; the cavity follows.");
                return null;
            }
            var wall = feature.Hollow!.WallThickness; var concentric = finish.Inside is null;
            if (at == "floor" && request.Finishes.OfType<Finish.Boundary>().Any(other => other.Face == floor)) { finishes.Add(finish); continue; }
            finishes.Add(finish with { Side = (false, concentric) });
            // Where the wall turns out, the cavity's corner is the tighter one; where it turns in, the wider.
            void Partner(double radius, bool? fills)
            {
                if (!(radius > 1e-6)) return;
                finishes.Add(at == "floor" ? new Finish.Boundary(finish.Name + "Inside", radius, finish.Span, floor, null) { Side = (true, concentric) }
                    : new Finish.Between(finish.Name + "Inside", radius, finish.Span, new(InsideOf(feature), false), new(InsideOf(feature), false)) { OnlyFills = fills, Side = (true, concentric) });
            }
            if (!concentric || at == "floor") Partner(finish.Inside ?? finish.Radius - wall, null);
            else { Partner(finish.Radius - wall, true); Partner(finish.Radius + wall, false); }
        }
        return request with { Finishes = finishes };
    }

    private static int LeaningEnd(PrismaticProfileCompositionFeature feature, IReadOnlyDictionary<FaceId, ComposeFaceOrigin>? origins, string operation) =>
        feature.Operations.Any(o => o.Name == operation && o.StartPlane is not null)
            ? origins?.Where(pair => pair.Value.Operation == operation && pair.Value.Role == ComposeFaceRole.Cap).Select(pair => pair.Key.Value).SingleOrDefault() ?? 0 : 0;

    /// <summary>
    /// The finishes one run of edges at a time, for bodies whose edges meet in ways one construction has no corner for:
    /// where a wall turns both in and out, or a fill meets a cut. An operation's own upright corners go first, since a
    /// run follows a flat face only while the walls beside it run into each other; after that, whichever run can be
    /// rounded next is, until none is left. Each pass reads the body the last one left, so the order the finishes are
    /// written in does not matter.
    /// </summary>
    private static BrepBody? InRuns(BrepBody source, PrismaticProfileCompositionFeature feature, IReadOnlyDictionary<FaceId, ComposeFaceOrigin> provenance,
        IReadOnlyList<Finish> rounds, IReadOnlyDictionary<Finish.Boundary, HashSet<EdgeId>> capEdges, out (Finish Finish, string Why)? unfinished)
    {
        unfinished = null;
        // A round's own faces take ids no face here has had, so a face stays whose it is from pass to pass.
        var body = BrepSplitFaceMerge.Merge(source, orientLoops: true, out var became);
        var origins = provenance.Where(pair => became.ContainsKey(pair.Key)).GroupBy(pair => became[pair.Key], pair => pair.Value)
            .Where(group => group.Select(origin => (origin.Operation, origin.Role)).Distinct().Count() == 1).ToDictionary(group => group.Key, group => group.First());
        IReadOnlyDictionary<EdgeId, FaceId[]> Uses(BrepBody at) => at.Topology.Faces.SelectMany(face => face.LoopIds.SelectMany(loop => at.Topology.GetLoop(loop).CoedgeIds)
            .Select(id => (at.Topology.GetCoedge(id).EdgeId, face.Id))).GroupBy(use => use.EdgeId, use => use.Id).ToDictionary(group => group.Key, group => group.Distinct().ToArray());
        // A cap's finish keeps the pairs of faces its edges lay between: edge ids do not last.
        var before = Uses(source);
        var pairs = capEdges.ToDictionary(pair => (Finish)pair.Key, pair => pair.Value.Where(edge => before.GetValueOrDefault(edge)?.Length == 2)
            .Select(edge => (A: became[before[edge][0]], B: became[before[edge][1]])).SelectMany(p => new[] { p, (p.B, p.A) }).ToHashSet());
        HashSet<EdgeId> Edges(Finish finish)
        {
            if (finish is Finish.Between between) return [.. SelectOwnedEdges(body, feature, origins, between)];
            return [.. Uses(body).Where(use => use.Value is [var a, var b] && pairs[finish].Contains((a, b))).Select(use => use.Key)];
        }
        // The two sides of one wall: a face is on the cavity's side by what it was built as, or by the finish that made it.
        var made = new Dictionary<FaceId, bool>();
        bool IsInner(FaceId face) => made.TryGetValue(face, out var inner) ? inner
            : origins.TryGetValue(face, out var origin) && feature.Hollow is not null && (origin.Operation.StartsWith(feature.Name + "Cavity", StringComparison.Ordinal)
                || origin.Role is ComposeFaceRole.Floor or ComposeFaceRole.Ceiling);
        void Claim(BrepBody now, Finish finish)
        {
            var had = body.Topology.Faces.Select(face => face.Id).ToHashSet();
            foreach (var face in now.Topology.Faces) if (!had.Contains(face.Id)) made[face.Id] = finish.Side?.Inner == true;
            body = now;
        }
        static bool Uprights(Finish finish) => finish is Finish.Between { Left: var left, Right: var right } && left == right;
        // The cavity's side first: its rounds fill, so an outside one never has to pass a corner that is still sharp behind it.
        var pending = rounds.OrderBy(finish => !Uprights(finish)).ThenBy(finish => finish.Side?.Inner != true).ToList();
        if (pending.FirstOrDefault(finish => Edges(finish).Count == 0) is { } lost)
        { unfinished = (lost, "its edges could not be followed once the walls' storeys were joined."); return null; }
        while (pending.Count > 0)
        {
            var moved = false;
            string? why = null; Finish? stuck = null;
            foreach (var finish in pending.ToArray())
            {
                while (Edges(finish) is { Count: > 0 } edges)
                {
                    try
                    {
                        Claim(BrepImportedEdgeFinish.RoundFlatRun(body, edges, finish.Radius,
                            finish.Side is { Concentric: true } side ? face => IsInner(face) != side.Inner : null).Body, finish);
                        moved = true;
                    }
                    catch (ArgumentException error) { if (stuck is null) (stuck, why) = (finish, error.Message); break; }
                }
                if (Edges(finish).Count == 0) pending.Remove(finish);
            }
            if (moved) continue;
            // Corners of three sharp edges are the one construction's own. It takes a finish whole, so it waits until no run
            // can go on: a corner that another finish was about to open up would be closed the wrong way.
            foreach (var finish in pending.ToArray())
            {
                var edges = Edges(finish);
                var whole = UniformRounding.RoundSelectedEdges(body, edge => edges.Contains(edge.Edge) ? finish.Radius : null);
                if (!whole.IsSuccess) continue;
                foreach (var id in origins.Keys.Where(id => !whole.Value.Topology.Faces.Any(face => face.Id == id) || !SameSurface(whole.Value.GetFaceSurface(id), body.GetFaceSurface(id))).ToArray()) origins.Remove(id);
                Claim(whole.Value, finish); moved = true;
                if (Edges(finish).Count == 0) pending.Remove(finish);
                break;
            }
            if (!moved && pending.Count > 0) { unfinished = (stuck ?? pending[0], why ?? "its edges could not be rounded."); return null; }
        }
        return body;

        static bool SameSurface(SurfaceGeometry a, SurfaceGeometry b) => a.Plane is { } p && b.Plane is { } q
            ? double.Abs(p.Normal.ToVector().Dot(q.Normal.ToVector())) > 1 - 1e-12 && double.Abs((q.Origin - p.Origin).Dot(p.Normal.ToVector())) < 1e-7
            : a.Kind == b.Kind && a.Equals(b);
    }

    private static EdgeId[] SelectOwnedEdges(BrepBody body, PrismaticProfileCompositionFeature feature,
        IReadOnlyDictionary<FaceId, ComposeFaceOrigin> origins, Finish.Between finish) => finish.OnlyFills is { } fills
        ? [.. SelectOwnedEdgesAnyWay(body, feature, origins, finish).Where(edge => BrepImportedEdgeFinish.RoundWouldFill(body, edge) == fills)]
        : SelectOwnedEdgesAnyWay(body, feature, origins, finish);

    private static EdgeId[] SelectOwnedEdgesAnyWay(BrepBody body, PrismaticProfileCompositionFeature feature,
        IReadOnlyDictionary<FaceId, ComposeFaceOrigin> origins, Finish.Between finish)
    {
        bool Owns(FaceId face, Operand operand) => origins.TryGetValue(face, out var owner)
            && (operand.Name == InsideOf(feature) ? owner.Operation.StartsWith(feature.Name + "Cavity", StringComparison.Ordinal) && feature.Hollow is not null
                : operand.Role ? feature.Operations.Any(o => o.Name == owner.Operation && o.SemanticRole == operand.Name)
                : owner.Operation == operand.Name);
        // An operation meets itself where its own walls meet: at its upright corners, not at its rims.
        bool Upright(FaceId face) => origins[face].Role == ComposeFaceRole.Side;
        // A wall is built in storeys, and the seam between two of them is no corner.
        bool OneWall(FaceId a, FaceId b) => body.TryGetFaceSurfaceGeometry(a, out var s) && body.TryGetFaceSurfaceGeometry(b, out var t) && s?.Plane is { } p && t?.Plane is { } q
            && p.Normal.ToVector().Cross(q.Normal.ToVector()).Length < 1e-9 && double.Abs((q.Origin - p.Origin).Dot(p.Normal.ToVector())) < 1e-6;
        var incidences = body.Topology.Faces.SelectMany(face => face.LoopIds.SelectMany(loop => body.Topology.GetLoop(loop).CoedgeIds)
            .Select(id => (Edge: body.Topology.GetCoedge(id).EdgeId, Face: face.Id))).ToLookup(item => item.Edge, item => item.Face);
        return incidences.Where(uses => uses.Distinct().ToArray() is [var a, var b] &&
            (Owns(a, finish.Left) && Owns(b, finish.Right) || Owns(b, finish.Left) && Owns(a, finish.Right))
            && (finish.Left != finish.Right || Upright(a) && Upright(b) && !OneWall(a, b)))
            .Select(uses => uses.Key).OrderBy(id => id.Value).ToArray();
    }

    /// <summary>One Compose operation's prism: its profile's region swept between two heights along +Z.</summary>
    private sealed class Prism(ResolvedProfile2D profile, double from, double to)
    {
        private const double Tol = 1e-6;
        private readonly List<List<(double X, double Y)>> loops = profile.Loops.Select(l => l.Segments.SelectMany(s => Sample(s.Geometry)).ToList()).ToList();

        public bool Holds(Point3D p, SurfaceGeometry surface)
        {
            var scale = double.Max(1d, double.Max(double.Abs(from), double.Abs(to)));
            if (surface.Plane is { } plane && double.Abs(double.Abs(plane.Normal.ToVector().Z) - 1d) < 1e-9)
                return (double.Abs(p.Z - from) < Tol * scale || double.Abs(p.Z - to) < Tol * scale) && Inside(p.X, p.Y) && Boundary(p.X, p.Y) > Tol * scale;
            var vertical = surface.Plane is { } wall ? double.Abs(wall.Normal.ToVector().Z) < 1e-9
                : surface.Cylinder is { } cylinder && double.Abs(double.Abs(cylinder.Axis.ToVector().Z) - 1d) < 1e-9;
            return vertical && p.Z > from - Tol * scale && p.Z < to + Tol * scale && Boundary(p.X, p.Y) < 1e-5 * scale;
        }

        private bool Inside(double x, double y)
        {
            // Even-odd over every loop: inner loops are holes.
            var inside = false;
            foreach (var loop in loops)
                for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
                    if (loop[i].Y > y != loop[j].Y > y && x < (loop[j].X - loop[i].X) * (y - loop[i].Y) / (loop[j].Y - loop[i].Y) + loop[i].X) inside = !inside;
            return inside;
        }

        private double Boundary(double x, double y) => profile.Loops.SelectMany(l => l.Segments).Min(s => Distance(s.Geometry, x, y));

        internal static double Distance(LineArcProfileCurve2D curve, double x, double y)
        {
            switch (curve)
            {
                case LineArcLineSegment2D line:
                {
                    var (dx, dy) = (line.End.X - line.Start.X, line.End.Y - line.Start.Y);
                    var t = double.Clamp(((x - line.Start.X) * dx + (y - line.Start.Y) * dy) / (dx * dx + dy * dy), 0, 1);
                    return double.Hypot(x - line.Start.X - t * dx, y - line.Start.Y - t * dy);
                }
                case LineArcCircularArc2D arc:
                {
                    var angle = double.Atan2(y - arc.Center.Y, x - arc.Center.X);
                    var offset = Wrap((angle - arc.StartAngleRadians) * double.Sign(arc.SweepAngleRadians));
                    if (offset <= double.Abs(arc.SweepAngleRadians)) return double.Abs(double.Hypot(x - arc.Center.X, y - arc.Center.Y) - arc.Radius);
                    var ends = new[] { arc.StartAngleRadians, arc.StartAngleRadians + arc.SweepAngleRadians };
                    return ends.Min(t => double.Hypot(x - arc.Center.X - arc.Radius * double.Cos(t), y - arc.Center.Y - arc.Radius * double.Sin(t)));
                }
                case LineArcFullCircle2D circle:
                    return double.Abs(double.Hypot(x - circle.Center.X, y - circle.Center.Y) - circle.Radius);
                default:
                    return Sample(curve).Zip(Sample(curve).Skip(1)).Min(s => Distance(new LineArcLineSegment2D(s.First, s.Second), x, y));
            }
        }

        private static double Wrap(double a) { var t = a % (2 * double.Pi); return t < 0 ? t + 2 * double.Pi : t; }

        private static IEnumerable<(double X, double Y)> Sample(LineArcProfileCurve2D curve) => curve switch
        {
            LineArcLineSegment2D line => [line.Start],
            LineArcCircularArc2D arc => Enumerable.Range(0, 64).Select(i => arc.StartAngleRadians + arc.SweepAngleRadians * i / 64)
                .Select(t => (arc.Center.X + arc.Radius * double.Cos(t), arc.Center.Y + arc.Radius * double.Sin(t))),
            LineArcFullCircle2D circle => Enumerable.Range(0, 128).Select(i => 2 * double.Pi * i / 128)
                .Select(t => (circle.Center.X + circle.Radius * double.Cos(t), circle.Center.Y + circle.Radius * double.Sin(t))),
            _ => throw new NotSupportedException($"profile curve {curve.GetType().Name} is not supported by a junction fillet"),
        };
    }

    private static IReadOnlyList<Prism>? Prisms(PrismaticProfileCompositionFeature feature, IReadOnlyDictionary<string, ResolvedProfile2D> profiles, Operand operand, out string? error)
    {
        error = null;
        var operations = feature.Operations.Where(o => operand.Role
            ? string.Equals(o.SemanticRole, operand.Name, StringComparison.OrdinalIgnoreCase)
            : string.Equals(o.Name, operand.Name, StringComparison.Ordinal)).ToArray();
        if (operations.Length == 0)
        {
            var known = operand.Role ? feature.Operations.Select(o => o.SemanticRole).Distinct() : feature.Operations.Select(o => o.Name);
            error = $"'{(operand.Role ? "role " : "")}{operand.Name}' is not {(operand.Role ? "a role" : "an operation")} of Compose {feature.Name}; it has {string.Join(", ", known)}";
            return null;
        }
        if (feature.Axis != "+Z" || operations.Any(o => !profiles.TryGetValue(o.ProfileReference, out var p) || p.ConstructionPlane is { } plane && !WorldXy(plane)))
        {
            var o = operations.First(); profiles.TryGetValue(o.ProfileReference, out var p0);
            error = $"a junction fillet needs operations whose profiles lie on XY and extrude along +Z; '{operand.Name}' does not (axis {feature.Axis}, profile '{o.ProfileReference}' on {p0?.PlaneFrame ?? "unknown"})";
            return null;
        }
        return operations.Select(o => new Prism(profiles[o.ProfileReference], double.Min(o.From, o.To), double.Max(o.From, o.To))).ToArray();
    }

    private static bool WorldXy(ConstructionPlane plane) =>
        (plane.Origin - Point3D.Origin).Length < 1e-12 && plane.AxisX.ToVector().X > 1 - 1e-12 && plane.AxisZ.ToVector().Z > 1 - 1e-12;

    private static KernelResult<FirmamentStepExportResult> Refuse(Finish finish, string reason, IReadOnlyList<Finish>? all = null) =>
        KernelResult<FirmamentStepExportResult>.Failure([Error(all is { Count: > 1 }
            ? $"{CodeOf(finish)}:{string.Join(",", all.Select(f => f.Name))}: {reason}"
            : $"{CodeOf(finish)}:{finish.Name}: {Selector(finish)}: {(IsChamfer(finish) ? AsChamfer(reason) : reason)}", finish.Span)]);

    private static string CodeOf(Finish finish) => finish is Finish.Mouth ? MouthCode : IsChamfer(finish) ? RimChamferCode : Code;

    private static bool IsChamfer(Finish finish) => finish is Finish.Boundary { Chamfer: true } or Finish.Mouth;

    // The rolling ball proves the chamfer, so its refusals speak of a radius and a rounding.
    private static string AsChamfer(string reason) => reason.Replace("radius ", "distance ", StringComparison.Ordinal)
        .Replace("the rounding ", "the chamfer ", StringComparison.Ordinal).Replace("the ball ", "the chamfer ", StringComparison.Ordinal);

    private static KernelResult<FirmamentStepExportResult> Refuse(Request request, string reason) => Refuse(request.Finishes[0], reason);

    private static string Selector(Finish finish) => finish switch
    {
        Finish.Between junction => $"where {Describe(junction.Left)} meets {Describe(junction.Right)}",
        Finish.Boundary boundary => boundary.Face,
        Finish.Convex => "ConvexEdges",
        Finish.Mouth mouth => $"face({mouth.Pocket}.Mouth)",
        _ => throw new InvalidOperationException("Missing fillet selector.")
    };

    private static string Describe(Operand operand) => (operand.Role ? "role " : "") + operand.Name;

    private static KernelDiagnostic Error(string message, FirmamentV2SourceSpan span) =>
        new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, message,
            message.StartsWith(MouthCode, StringComparison.Ordinal) ? "Firmament.PocketMouthChamfer" : "Firmament.JunctionFillet") { SourceSpan = new(span.Start, span.Length) };

    private static ExpressionSyntax? Field(DeclarationSyntax d, string name) =>
        d.Body?.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, name))?.Value;
}
