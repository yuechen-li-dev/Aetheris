using System.Globalization;
using Aetheris.Continuum.Boundaries;
using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Geometry;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.StandardLibrary.Materials;
using Aetheris.SheetMetal;
using Scope = Aetheris.Kernel.Firmament.FirmamentV2.Syntax.FirmamentSyntaxScope;

namespace Aetheris.FEA.Firmament;

/// <summary>One solid of an assembly analysis: a part, or several fused parts of one material.</summary>
public sealed record AssemblyAnalysisBody(string Name, IReadOnlyList<string> Parts, LinearElasticAnalysisIr Analysis);

/// <summary>How the analysis treats one declared contact.</summary>
/// <param name="Idealization">Bonded, Sliding, Pin, Separate, OnePiece or Open.</param>
/// <param name="Rigid">The part on the other side when it is not analysed and stands still.</param>
public sealed record ContactIdealization(string Contact, string Kind, string A, string B, string Idealization, string? Rigid = null);

/// <summary>One moment of a Motion.</summary>
public sealed record AssemblyAnalysisPose(string Motion, double Seconds);

/// <summary>A joint that an Analysis keeps from moving, as its drive would.</summary>
/// <param name="Origin">A point of the joint's axis, in metres.</param>
/// <param name="Contacts">The contacts that hold it, and whether each one's first body is on the side that the joint moves.</param>
public sealed record JointHold(string Name, string Joint, string Family, string Moved, Point3D Origin, Vector3D Axis, IReadOnlyList<(string Contact, bool FirstMoves)> Contacts);

/// <summary>What the drive of a held joint has to put on the part that the joint moves.</summary>
/// <param name="ForceNewton">Along the axis. Null when the joint does not slide.</param>
/// <param name="MomentNewtonMeters">About the axis. Null when the joint does not turn.</param>
public sealed record HoldingLoad(string Name, string Joint, string Moved, Vector3D Axis, double? ForceNewton, double? MomentNewtonMeters);

public sealed record AssemblyAnalysisIr(string Id, IReadOnlyList<AssemblyAnalysisBody> Bodies, IReadOnlyList<ContactCoupling> Couplings,
    IReadOnlyList<ContactIdealization> Contacts, IReadOnlySet<AnalysisResultField> RequestedFields, AnalysisProvenance Provenance)
{
    public IReadOnlyList<JointHold> Holds { get; init; } = [];
    /// <summary>Null when the parts stand as compiled.</summary>
    public AssemblyAnalysisPose? Pose { get; init; }
    internal IReadOnlyList<LinearElasticAnalysisIr> Analyses => Bodies.Select(b => b.Analysis).ToArray();
}

public sealed record AssemblyAnalysisCompilation(AssemblyAnalysisIr? Analysis, IReadOnlyList<AnalysisDiagnostic> Diagnostics)
{
    public bool IsSuccess => Analysis is not null && Diagnostics.All(d => d.Severity != AnalysisDiagnosticSeverity.Error);
}

/// <summary>
/// An <c>Analysis</c> written inside an Assembly. The product says what touches what; the analysis says what each kind of
/// contact is taken to do. Nothing is bonded unless the source says so.
/// </summary>
public static class AssemblyAnalysisCompiler
{
    private static readonly string[] Idealizations = ["Bonded", "Sliding", "Pin", "Separate"];

    public static bool IsAssemblyAnalysis(string source) => FirmamentAnalysisSyntax.Mentions(source) && AssemblyAnalyses.Of(FirmamentSyntaxParser.Parse(source).Document).Count > 0;

    public static AssemblyAnalysisCompilation CompileFile(string path)
    {
        var source = File.ReadAllText(path);
        return Compile(source, path, () => source.Contains("Use SheetMetal.ProductFamilies", StringComparison.Ordinal) ? EnclosureProductFamilies.CompileAssemblyFile(path)
            : Path.GetExtension(path).Equals(".firmasm", StringComparison.OrdinalIgnoreCase) ? new FirmamentAssemblyDocumentCompiler().CompileFile(path).Compilation : new AssemblyM1Pipeline().CompileFile(path));
    }

    public static AssemblyAnalysisCompilation Compile(string source, string identity = "<memory>") => Compile(source, identity, () => new AssemblyM1Pipeline().Compile(source, identity));

    private static AssemblyAnalysisCompilation Compile(string source, string identity, Func<AssemblyM1CompilationResult> build, IMaterialResolver? resolver = null)
    {
        var diagnostics = new List<AnalysisDiagnostic>();
        AssemblyAnalysisCompilation Done(AssemblyAnalysisIr? ir = null) => new(ir, diagnostics);
        bool Failed() => diagnostics.Any(d => d.Severity == AnalysisDiagnosticSeverity.Error);
        var declared = AssemblyAnalyses.Of(FirmamentSyntaxParser.Parse(source, identity).Document);
        AnalysisProvenance At(DeclarationSyntax statement, string what) => new(identity, statement.Span.Start, statement.Span.Length, what);
        if (declared is not [var declaration] || declaration.Type.Name.Text != "LinearElastic" || declaration.Name is null)
        {
            var second = declared.Count > 1 ? declared[1] : declared.Count == 1 ? declared[0] : null;
            diagnostics.Add(new("firmament-analysis-cardinality", AnalysisDiagnosticSeverity.Error, declared.Any(d => d.Type.Name.Text == FirmamentAnalysisSyntax.Vibration) ? "Analysis Vibration takes one part. Put it beside the Model." : "An Assembly to analyse has one 'Analysis LinearElastic Name { … }'.", second is null ? null : At(second, "Analysis")));
            return Done();
        }
        var whole = At(declaration, "Analysis LinearElastic " + declaration.Name.Text);
        void Error(string code, string message, AnalysisProvenance? at = null) => diagnostics.Add(new(code, AnalysisDiagnosticSeverity.Error, message, at ?? whole));
        var compiled = build();
        diagnostics.AddRange(compiled.Diagnostics.Select(d => new AnalysisDiagnostic(d.Code, d.Severity == AssemblyDiagnosticSeverity.Error ? AnalysisDiagnosticSeverity.Error : AnalysisDiagnosticSeverity.Warning, d.Message,
            d.SourceSpan is { } span ? new(span.Source, span.Start, span.Length, "assembly") : null)));
        if (Failed() || compiled.Ir is null || compiled.Geometry is null) return Done();
        var block = new Scope(declaration, source, identity).AllowModifier("Analysis").AllowModifier("analysis");

        // Where the parts stand: as compiled, or at one moment of a Motion.
        var stands = block.Take("Pose"); AssemblyAnalysisPose? pose = null; IReadOnlyList<string> deformed = [];
        if (block.Take("Configuration") is { } configuration && (stands is not null || FirmamentSyntaxValues.Reference(configuration) != "Compiled"))
            Error("fea-pose-invalid", "An assembly is analysed as compiled, or at a pose. Write pose: { motion: Cycle; at: 0.5s }, or neither.");
        if (stands is not null && !Failed())
        {
            if ((pose = Pose(stands, compiled.Ir.Motions, message => Error("fea-pose-invalid", message))) is null) return Done();
            compiled = AssemblyM1Pipeline.At(compiled, pose.Motion, pose.Seconds, out deformed);
            diagnostics.AddRange(compiled.Diagnostics.Where(d => d.Severity == AssemblyDiagnosticSeverity.Error).Select(d => new AnalysisDiagnostic(d.Code, AnalysisDiagnosticSeverity.Error, FormattableString.Invariant($"At {pose.Seconds:0.######} s of '{pose.Motion}': ") + d.Message, whole)));
        }
        if (Failed()) return Done();
        var ir = compiled.Ir!; var geometry = compiled.Geometry!;

        // Which parts. A Subassembly stands for all of its parts.
        var root = ir.Instances.Single(i => i.ParentStableId is null).Path.ToString();
        string Short(string path) => path.StartsWith(root + ".", StringComparison.Ordinal) ? path[(root.Length + 1)..] : path;
        IReadOnlyList<AssemblyInstanceIr> Parts(string field, IEnumerable<string> paths)
        {
            var found = new List<AssemblyInstanceIr>();
            foreach (var path in paths)
            {
                var parts = AssemblyAnalyses.Parts(compiled, path);
                if (parts.Count == 0 && deformed.Any(d => Short(d) == Short(path)))
                {
                    if (field == "bodies") Error("fea-assembly-deformed-body", $"Spring '{Short(path)}' is deformed at this pose, and only its drawing is. Leave it out, and put its force on the parts that it presses on.");
                    continue;
                }
                if (parts.Count == 0) Error("fea-body-unknown", $"{field} names '{path}', which is not a part or Subassembly of '{root}'.");
                found.AddRange(parts.Where(p => found.All(known => known.StableId != p.StableId)));
            }
            return found;
        }
        var bodiesField = block.Take("Bodies");
        var parts = bodiesField is null ? AssemblyAnalyses.Parts(compiled, root) : Parts("bodies", Names(bodiesField) ?? Bad("bodies", "[Hinge.Arm, Hinge.Pin]"));
        string[] Bad(string field, string form) { Error("fea-assembly-field-invalid", $"Write {field}: {form}."); return []; }
        if (Failed()) return Done();
        if (deformed.Count > 0) diagnostics.Add(new("fea-pose-spring", AnalysisDiagnosticSeverity.Warning, $"{Some(deformed.Select(Short))} {(deformed.Count == 1 ? "is" : "are")} deformed at this pose and left out. A spring's force is not known here: put it on the parts that it presses on, as a Force.", whole));
        var analysed = parts.Select(p => p.StableId).ToHashSet(StringComparer.Ordinal);

        // Materials: the analysis's own, else what the part's Material says.
        var materials = new Dictionary<string, LinearElasticMaterialIr>(StringComparer.Ordinal);
        foreach (var child in block.Children("Material", legacyCase: true))
        {
            var at = At(child.Declaration, "Material " + child.Name); var named = child.Take("Bodies"); var use = child.Raw("Material");
            var young = child.Raw("YoungsModulus"); var poisson = child.Raw("PoissonRatio"); var density = child.Raw("Density");
            var targets = named is null ? [] : Parts($"Material '{child.Name}'", Names(named) ?? Bad("bodies", "[Hinge.Pin]"));
            if (named is null) Error("fea-body-material-invalid", $"Material '{child.Name}' needs bodies: [Hinge.Pin], the parts that it is for.", at);
            if ((use is null) == (young is null)) { Error("fea-body-material-invalid", $"Material '{child.Name}' takes material: a catalog name, or youngsModulus and poissonRatio.", at); continue; }
            var material = use is not null ? FirmamentAnalysisCompiler.CatalogMaterial(use.Trim(), use.Trim(), child.Name, at, resolver, diagnostics) : FirmamentAnalysisCompiler.AuthoredMaterial(child.Name, young, poisson, density, at);
            foreach (var part in material is null ? [] : targets)
                if (!materials.TryAdd(part.StableId, material!)) Error("fea-body-material-invalid", $"'{Short(part.Path.ToString())}' is given a material twice.", at);
        }
        foreach (var part in parts.Where(p => !materials.ContainsKey(p.StableId)))
        {
            var says = AssemblyAnalyses.Material(part); var quiet = new List<AnalysisDiagnostic>();
            if (says is not null && FirmamentAnalysisCompiler.CatalogMaterial(says, says, says, whole, resolver, quiet) is { } material) materials[part.StableId] = material;
            else Error("fea-body-material-missing", $"'{Short(part.Path.ToString())}' has no material that the solver knows" + (says is null ? "" : $" ('{says}' is not in the catalog)")
                + $". Give its Material structural: Standard.Materials.Steel.ASTM_A36, or write Material Name {{ bodies: [{Short(part.Path.ToString())}]; material: … }} in the Analysis.");
        }

        // Contacts: what each one is taken to do.
        var kinds = Kinds(block, diagnostics, whole); var exceptions = Listed(block, "Override", Idealizations, diagnostics, whole); var boundary = Listed(block, "Boundary", ["Rigid", "Separate"], diagnostics, whole);
        foreach (var name in exceptions.Keys.Where(name => !ir.Contacts.Any(c => c.Name == name || c.Declaration == name)))
            Error("fea-contact-unknown", $"override names '{name}', which is not a contact of '{root}'" + (ir.Contacts.Count == 0 ? "." : $". It has {Some(ir.Contacts.Select(c => c.Declaration).Distinct())}."));
        var outside = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in boundary) foreach (var part in Parts("boundary", [name]))
            if (analysed.Contains(part.StableId)) Error("fea-contact-boundary-invalid", $"boundary names '{name}', which is analysed. It is for parts that are left out.");
            else outside[part.StableId] = value;
        if (Failed()) return Done();
        var used = new List<(AssemblyContactIr Contact, string Idealization)>(); var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var contact in ir.Contacts)
        {
            bool a = analysed.Contains(contact.AOccurrenceId), b = analysed.Contains(contact.BOccurrenceId);
            if (!a && !b) continue;
            if (contact.Status == AssemblyContactStatus.Open) { used.Add((contact, "Open")); continue; }
            // A rigid part is one more side of the contact, and the contact still says how the two hold on to each other.
            if (a && b || outside.GetValueOrDefault(a ? contact.BOccurrenceId : contact.AOccurrenceId) == "Rigid")
            {
                if ((exceptions.GetValueOrDefault(contact.Name) ?? exceptions.GetValueOrDefault(contact.Declaration) ?? kinds.GetValueOrDefault(contact.Kind.ToString())) is { } chosen) { used.Add((contact, chosen)); Fits(contact, chosen); }
                else missing.Add(contact.Kind.ToString());
                continue;
            }
            var (left, path) = a ? (contact.BOccurrenceId, PartPath(contact.BOccurrenceId)) : (contact.AOccurrenceId, PartPath(contact.AOccurrenceId));
            if (outside.TryGetValue(left, out var held)) used.Add((contact, held));
            else Error("fea-contact-boundary-undeclared", $"Contact '{contact.Name}' reaches '{path}', which is not analysed. Say what it does there: boundary: {{ Rigid: [{path}] }} makes it a body that stands still, and Separate leaves it out.");
        }
        void Fits(AssemblyContactIr contact, string how)
        {
            AssemblyContactKind[] kindsOf = how == "Sliding" ? [AssemblyContactKind.Seated, AssemblyContactKind.Guide, AssemblyContactKind.Journal] : how == "Pin" ? [AssemblyContactKind.Journal] : [contact.Kind];
            if (!kindsOf.Contains(contact.Kind)) Error("fea-contact-idealization-invalid", $"Contact '{contact.Name}' is {contact.Kind}, which cannot be {how}. {how} is for {string.Join(", ", kindsOf)}.");
        }
        string PartPath(string id) => Short(ir.Instances.Single(i => i.StableId == id).Path.ToString());
        if (missing.Count > 0) Error("fea-contact-idealization-missing", $"The analysed parts have {string.Join(", ", missing)} contacts. Say what each kind does: idealize: {{ {string.Join("; ", missing.Select(k => k + ": Bonded"))} }}. Bonded passes every force, Sliding only what is square to the surface, Pin all but the turn about its axis, and Separate none.");
        // A pair that touches and is not declared would silently pass nothing.
        var survey = AssemblyContactFinder.Find(compiled, 1e-6);
        var loose = survey.Undeclared.Where(c => c.Status != AssemblyContactStatus.Clearance && analysed.Contains(c.AOccurrenceId) && analysed.Contains(c.BOccurrenceId)).ToArray();
        if (loose.Length > 0) Error("fea-contact-undeclared", $"{Count(loose.Length, "pair")} of analysed parts {(loose.Length == 1 ? "touches" : "touch")} without a declared contact: {Some(loose.Select(c => $"{Short(c.APath)} | {Short(c.BPath)}"))}. 'aetheris asm check --contacts --emit' writes the declarations.");
        if (survey.NotAnalysedPartPairs > 0) diagnostics.Add(new("fea-contact-not-checked", AnalysisDiagnosticSeverity.Warning, $"{Count(survey.NotAnalysedPartPairs, "part pair")} may touch on surfaces that are neither flat nor round, and pass no force unless a contact says so.", whole));
        if (Failed()) return Done();

        // Fused parts of one material are one solid. Any other joint is made between two.
        var piece = parts.ToDictionary(p => p.StableId, p => p.StableId, StringComparer.Ordinal);
        string Piece(string id) { while (piece[id] != id) id = piece[id]; return id; }
        bool Alike(AssemblyContactIr c) => materials[c.AOccurrenceId] is var x && materials[c.BOccurrenceId] is var y && (x.YoungsModulusPascal, x.PoissonRatio, x.YieldStrengthPascal) == (y.YoungsModulusPascal, y.PoissonRatio, y.YieldStrengthPascal);
        foreach (var (contact, how) in used.Where(u => u.Contact.Kind == AssemblyContactKind.Fused && u.Idealization == "Bonded" && Alike(u.Contact))) piece[Piece(contact.BOccurrenceId)] = Piece(contact.AOccurrenceId);
        foreach (var (contact, _) in used.Where(u => u.Contact.Fused?.DepthMm is not null && (!analysed.Contains(u.Contact.AOccurrenceId) || !analysed.Contains(u.Contact.BOccurrenceId) || Piece(u.Contact.AOccurrenceId) != Piece(u.Contact.BOccurrenceId))))
            Error("fea-fused-overlap", $"Contact '{contact.Name}': '{PartPath(contact.AOccurrenceId)}' and '{PartPath(contact.BOccurrenceId)}' share space and are not one solid in this Analysis. Parts that overlap are analysed together, bonded and of one material.");
        if (Failed()) return Done();
        // A joint that is held passes on what its drive would.
        var holds = new List<JointHold>(); var driven = new Dictionary<string, (Vector3D Axis, bool Turn)>(StringComparer.Ordinal);
        foreach (var child in block.Children("Hold", legacyCase: true))
        {
            var at = At(child.Declaration, "Hold " + child.Name); var said = child.Take("Joint") is { } value ? FirmamentSyntaxValues.Reference(value) : null;
            if (said is null) { Error("fea-hold-invalid", $"Write Hold {child.Name} {{ joint: Swing }}, with the name of a joint.", at); continue; }
            if (AssemblyAnalyses.Joint(compiled, said) is not { } found || found.Joint.Family is not (MechanicalInterfaceFamily.Revolute or MechanicalInterfaceFamily.Prismatic))
            {
                var moving = (ir.Joints ?? []).Where(j => j.Family is MechanicalInterfaceFamily.Revolute or MechanicalInterfaceFamily.Prismatic).Select(j => j.Name).Distinct().ToArray();
                Error("fea-hold-invalid", $"Hold '{child.Name}' names '{said}', which is not a joint that moves." + (moving.Length == 0 ? "" : $" '{root}' has {Some(moving)}."), at); continue;
            }
            var (joint, origin, axis) = found; var turns = joint.Family == MechanicalInterfaceFamily.Revolute;
            bool Moves(string part) => AssemblyAnalyses.Within(ir, part, joint.ChildOccurrenceId);
            // The parent can be the whole assembly that the moved part is in. Its side is then everything else.
            bool Stays(string part) => AssemblyAnalyses.Within(ir, part, joint.ParentOccurrenceId) && !Moves(part);
            var between = used.Where(u => Moves(u.Contact.AOccurrenceId) && Stays(u.Contact.BOccurrenceId) || Moves(u.Contact.BOccurrenceId) && Stays(u.Contact.AOccurrenceId)).ToArray();
            var carries = between.Where(u => u.Idealization is "Pin" or "Sliding" && Guides(u.Contact)).ToArray();
            var by = turns ? "Pin" : "Sliding";
            if (carries.Length == 0)
            {
                Error("fea-hold-no-contact", $"Hold '{child.Name}': no {by} contact joins the two sides of '{said}'" + (turns ? " around its axis" : " along its axis") + (between.Length == 0 ? "." : $"; it has {Some(between.Select(u => $"{u.Contact.Name} ({u.Idealization})"))}.") + " The drive acts through that contact.", at);
                continue;
            }
            foreach (var (contact, _) in carries) driven[contact.Name] = (axis, turns);
            holds.Add(new(child.Name, said, joint.Family.ToString(), Short(ir.Instances.Single(i => i.StableId == joint.ChildOccurrenceId).Path.ToString()), new(origin.X * .001, origin.Y * .001, origin.Z * .001), axis,
                carries.Select(u => (u.Contact.Name, Moves(analysed.Contains(u.Contact.AOccurrenceId) ? u.Contact.AOccurrenceId : u.Contact.BOccurrenceId))).ToArray()));

            bool Guides(AssemblyContactIr contact)
            {
                var patches = AssemblyAnalyses.Patches(compiled, contact); if (patches.Count == 0) return false;
                if (patches[0].Axis is not { } round) return !turns && patches.All(p => p.Polygons.All(g => Math.Abs(p.At(g[0].U, g[0].V).Normal.Dot(axis)) < 1e-6));
                var (point, normal) = patches[0].At(patches[0].Polygons[0][0].U, patches[0].Polygons[0][0].V);
                var middle = point - normal * (patches[0].RadiusMm!.Value * (InwardOf(patches[0]) ? -1 : 1)); var off = middle - origin; var gap = off - axis * off.Dot(axis);
                return round.Cross(axis).Length < 1e-6 * round.Length && (!turns || gap.Length < 1e-3);
            }
            // The normal points out of the first part, which is the shaft or the bore.
            static bool InwardOf(AssemblyContactPatch patch)
            {
                var g = patch.Polygons[0]; var (p, n) = patch.At(g[0].U, g[0].V); var (q, m) = patch.At(g[1].U, g[1].V); var chord = q - p; var t = m - n;
                if (t.Length < 1e-12) { (q, m) = patch.At(g[2].U, g[2].V); (chord, t) = (q - p, m - n); }
                return chord.Dot(t) < 0;
            }
        }
        if (Failed()) return Done();
        var requested = Requested(block, diagnostics, whole);
        double? spacing = block.Raw("Spacing") is { } text ? FirmamentAnalysisCompiler.LengthMeters(text) : null;
        if (spacing is { } step && !(step > 0)) Error("fea-assembly-field-invalid", "Write spacing: 2mm, a length above zero.");
        var groups = parts.GroupBy(p => Piece(p.StableId)).ToArray(); var regions = new Dictionary<string, (int Body, IContinuumRegion Region)>(StringComparer.Ordinal);
        var solids = new List<(string Name, string[] Parts, IContinuumRegion Region, LinearElasticMaterialIr Material)>();
        foreach (var group in groups)
        {
            var solid = new List<(string Name, ImportedBrepAnalysisRegion Region)>();
            foreach (var part in group)
            {
                var name = part.Path.ToString();
                try
                {
                    var region = new ImportedBrepAnalysisRegion(new RegionId(name + ":cir"), geometry.InstanceBodies[part.StableId], .001);
                    if (!region.TryValidateOccupancySupport(out var evidence)) Error("firmament-analysis-containment-unsupported", $"The solver cannot tell inside from outside for '{Short(name)}'. {evidence}");
                    solid.Add((name, region));
                }
                catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException or ArgumentException) { Error("firmament-analysis-solid-unsupported", $"'{Short(name)}' cannot be analysed: {exception.Message}"); }
            }
            if (solid.Count != group.Count()) continue;
            IContinuumRegion whole1 = solid is [var only] ? only.Region : new FusedRegion(new RegionId(solid[0].Name + ":fused"), solid);
            foreach (var part in group) regions[part.StableId] = (solids.Count, whole1);
            solids.Add((Short(solid[0].Name), solid.Select(s => Short(s.Name)).ToArray(), whole1, materials[group.First().StableId]));
        }
        if (Failed()) return Done();

        // Loads and restraints name a published Region of one part.
        IReadOnlyList<(SemanticRegionBinding Region, string Id, string? Condition)> Faces(string condition, string path, AnalysisProvenance at)
        {
            if (AssemblyAnalyses.Region(compiled, path) is not { } found)
            { Error("fea-boundary-region-unresolved", $"'{path}' is not a Region that a part of '{root}' publishes. Declare it in the part and expose it: expose {{ Region Tip; }}.", at); return []; }
            var part = found.Part.Path.ToString();
            if (!regions.TryGetValue(found.Part.StableId, out var body)) { Error("fea-region-body-mismatch", $"'{path}' is on '{Short(part)}', which is not analysed.", at); return []; }
            var result = new List<(SemanticRegionBinding, string, string?)>();
            foreach (var face in found.Faces)
            {
                var id = face.ToString(CultureInfo.InvariantCulture); var name = part + "." + path[(path.LastIndexOf('.') + 1)..];
                if (body.Region is FusedRegion fused && fused.CoveredBy(name, id) is { } cover) { Error("fea-region-covered", $"Part of '{path}' lies inside '{Short(cover)}', which is fused to it. Choose a face that is all on the outside of the piece.", at); return []; }
                result.Add((new(solids[body.Body].Name, name, id, Provenance: at, SemanticStableId: $"analysis-region:Assembly:{name}:{id}", ExactBindingKind: "AssemblyRegion") { RegionName = path },
                    found.Faces.Count == 1 ? condition : $"{condition}[{id}]", found.Faces.Count == 1 ? null : condition));
            }
            return result;
        }
        IReadOnlyList<double>? Shares(IReadOnlyList<SemanticRegionBinding> faces)
        {
            var areas = faces.Select(f => solids[solids.FindIndex(s => s.Name == f.Body)].Region is var region && region is IPlanarBoundaryDomainCapability flat && flat.TryResolvePlanarBoundary(f.Path, f.ExactBrepFaceId, out var domain) ? domain.ExactArea
                : region is ICurvedBoundaryCapability round && round.TryResolveCurvedBoundary(f.Path, f.ExactBrepFaceId, out var wall) ? wall.Area : 0).ToArray();
            return areas.All(area => area > 0) ? areas.Select(area => area / areas.Sum()).ToArray() : null;
        }
        var restraints = FirmamentAnalysisCompiler.ReadRestraints(block, 0, identity, Faces, diagnostics); var loads = FirmamentAnalysisCompiler.ReadLoads(block, 0, identity, Faces, Shares, diagnostics);
        diagnostics.AddRange(block.CompleteTree().Select(d => new AnalysisDiagnostic(d.Code, AnalysisDiagnosticSeverity.Error, d.Message, new(identity, d.SourceSpan?.Start ?? 0, d.SourceSpan?.Length ?? 0, d.Target ?? "analysis"))));
        if (Failed()) return Done();

        var cells = Math.Max(60, 500 / solids.Count);
        var bodies = solids.Select(s => new AssemblyAnalysisBody(s.Name, s.Parts, new(declaration.Name.Text + ":" + s.Name, AnalysisKind.LinearStaticElasticity,
            new(s.Name, nameof(AnalysisGeometrySourceKind.FirmamentNative), s.Region, null, null, whole), [s.Material with { RegionPath = s.Name }], restraints.Where(c => c.Region.Body == s.Name).ToArray(), loads.Where(l => l.Region.Body == s.Name).ToArray(), requested,
            spacing is { } edge ? Lattice(s.Region.Bounds, edge) : AdaptiveRefinement.StartingLattice(s.Region, Math.Min(250, cells)), whole))).ToArray();
        var couplings = new List<ContactCoupling>(); var record = new List<ContactIdealization>();
        foreach (var (contact, how) in used)
        {
            bool a = regions.TryGetValue(contact.AOccurrenceId, out var one), b = regions.TryGetValue(contact.BOccurrenceId, out var two);
            var same = a && b && one.Body == two.Body;
            var rigid = a && b || how is "Open" or "Separate" ? null : PartPath(a ? contact.BOccurrenceId : contact.AOccurrenceId);
            record.Add(new(contact.Name, contact.Kind.ToString(), Short(contact.APort), Short(contact.BPort), same && how == "Bonded" ? "OnePiece" : how, rigid));
            if (same || how is "Open" or "Separate") continue;
            var patches = AssemblyAnalyses.Patches(compiled, contact);
            if (patches.Count == 0) { Error("fea-contact-surface-unsupported", $"Contact '{contact.Name}' has no flat or round faces that lie on each other, so it cannot carry a force. Fuse parts of one material, or make it Separate."); continue; }
            // The first body is always an analysed one. Seen from the other side, the normal turns round.
            const double metre = .001; var turn = a ? 1d : -1d;
            var laid = patches.Select(p => new ContactPatch(p.RadiusMm * metre, p.Polygons.Select(g => (IReadOnlyList<(double, double)>)g.Select(q => (q.U * metre, q.V * metre)).ToArray()).ToArray(),
                (u, v) => p.At(u / metre, v / metre) is var (point, normal) ? (new Point3D(point.X * metre, point.Y * metre, point.Z * metre), normal * turn) : default, p.Stretch)).ToArray();
            couplings.Add(new(contact.Name, contact.Kind.ToString(), a ? one.Body : two.Body, a && b ? two.Body : null, laid, patches[0].Axis)
            {
                Idealization = how,
                Passes = Passing(patches[0].Axis, driven.TryGetValue(contact.Name, out var drive) ? drive : null),
            });
            Func<Vector3D, Vector3D[]>? Passing(Vector3D? round, (Vector3D Axis, bool Turn)? held) => (how, round) switch
            {
                ("Pin", { } axis) => held is { Turn: true } ? null : ContactCoupling.Pin(axis),
                ("Sliding", { } axis) => held switch { null => ContactCoupling.Sliding(), { Turn: true } => ContactCoupling.Keyed(axis), _ => ContactCoupling.Pin(axis) },
                ("Sliding", null) => ContactCoupling.Sliding(held?.Axis),
                _ => null,
            };
        }
        if (Failed()) return Done();

        // Name a part that nothing holds; the solver could only give its coordinates.
        var held1 = Enumerable.Range(0, bodies.Length).Select(i => bodies[i].Analysis.Constraints.Count > 0 || couplings.Any(c => c.A == i && c.B is null)).ToArray();
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var c in couplings) if (c.B is { } other && held1[c.A] != held1[other]) held1[c.A] = held1[other] = changed = true;
        }
        if (Enumerable.Range(0, bodies.Length).Where(i => !held1[i]).Select(i => bodies[i].Name).ToArray() is { Length: > 0 } adrift)
            Error("fea-rigid-body-mode", $"Nothing holds {Some(adrift)}. {(adrift.Length == 1 ? "It has" : "They have")} no restraint and no contact that leads to one.");
        var result = new AssemblyAnalysisIr(declaration.Name.Text, bodies, couplings, record, requested, whole) { Holds = holds, Pose = pose };
        diagnostics.AddRange(AnalysisIrValidator.ValidateBodies(result.Analyses));
        return Done(result);
    }

    private static AssemblyAnalysisPose? Pose(ExpressionSyntax value, IReadOnlyList<AssemblyMotionIr> motions, Action<string> error)
    {
        var fields = (value as ObjectSyntax)?.Body.Statements.OfType<FieldSyntax>().ToArray() ?? [];
        var name = FirmamentSyntaxValues.Reference(fields.FirstOrDefault(f => f.Name.Text == "motion")?.Value); var at = AssemblyAnalyses.Seconds(fields.FirstOrDefault(f => f.Name.Text == "at")?.Value);
        if (fields.Length != 2 || name is null || at is null) { error("Write pose: { motion: Cycle; at: 0.5s }, with a Motion of the assembly and a time in it."); return null; }
        if (motions.FirstOrDefault(m => m.Name == name) is not { } clip)
        { error($"pose names the Motion '{name}'. " + (motions.Count == 0 ? "The assembly has none." : $"The assembly has {Some(motions.Select(m => m.Name))}.")); return null; }
        if (at < 0 || at > clip.DurationSeconds) { error(FormattableString.Invariant($"pose is at {at:0.######} s, and '{name}' runs from 0 to {clip.DurationSeconds:0.######} s.")); return null; }
        return new(name, at.Value);
    }

    private static LatticeSpec Lattice(BoundingBox3D box, double edge)
    {
        int Count(double length) => Math.Max(1, (int)Math.Ceiling(length / edge - 1e-9));
        return new(box, Count(box.Max.X - box.Min.X), Count(box.Max.Y - box.Min.Y), Count(box.Max.Z - box.Min.Z));
    }

    private static string Count(int n, string noun) => n == 1 ? "1 " + noun : $"{n} {noun}s";
    private static string Some(IEnumerable<string> names) { var all = names.ToArray(); return string.Join(", ", all.Take(6)) + (all.Length > 6 ? $" and {all.Length - 6} more" : ""); }

    /// <summary>[A.B, A.C], or null when it is not a list of paths.</summary>
    private static string[]? Names(ExpressionSyntax value) => value is SequenceSyntax { Kind: SequenceKind.List } list
        && list.Items.Select(i => i.Name is null && i.Default is null ? FirmamentSyntaxValues.Reference(i.Value) : null).ToArray() is { Length: > 0 } names && names.All(n => n is not null) ? names! : null;

    private static Dictionary<string, string> Kinds(Scope block, List<AnalysisDiagnostic> diagnostics, AnalysisProvenance at)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (block.Take("Idealize") is not { } value) return result;
        foreach (var field in (value as ObjectSyntax)?.Body.Statements ?? [])
        {
            var kind = Enum.GetNames<AssemblyContactKind>().FirstOrDefault(k => k == (field as FieldSyntax)?.Name.Text); var how = FirmamentSyntaxValues.Reference((field as FieldSyntax)?.Value);
            if (kind is null || !Idealizations.Contains(how) || !result.TryAdd(kind, how!))
                diagnostics.Add(new("fea-contact-idealization-invalid", AnalysisDiagnosticSeverity.Error, $"idealize gives each contact kind one idealization, as {{ Seated: Sliding; Journal: Pin }}. The answers are {string.Join(", ", Idealizations)}. The kinds are {string.Join(", ", Enum.GetNames<AssemblyContactKind>())}.", at));
        }
        if (value is not ObjectSyntax) diagnostics.Add(new("fea-contact-idealization-invalid", AnalysisDiagnosticSeverity.Error, "Write idealize: { Seated: Bonded; Pressed: Bonded }.", at));
        return result;
    }

    // { Separate: [Seat, Swing] }: names can have dots, so they are the values.
    private static Dictionary<string, string> Listed(Scope block, string field, string[] values, List<AnalysisDiagnostic> diagnostics, AnalysisProvenance at)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (block.Take(field) is not { } value) return result;
        var lists = (value as ObjectSyntax)?.Body.Statements.Select(s => s is FieldSyntax f && values.Contains(f.Name.Text) && Names(f.Value) is { } names ? (How: f.Name.Text, Names: names) : default).ToArray();
        if (lists is null || lists.Any(l => l.Names is null) || lists.SelectMany(l => l.Names).GroupBy(n => n).Any(g => g.Count() > 1))
        { diagnostics.Add(new("fea-assembly-field-invalid", AnalysisDiagnosticSeverity.Error, $"Write {char.ToLowerInvariant(field[0]) + field[1..]}: {{ {values[0]}: [Name]; {values[1]}: [Other.Name] }}, with each name once.", at)); return result; }
        foreach (var (how, names) in lists) foreach (var name in names) result[name] = how;
        return result;
    }

    private static HashSet<AnalysisResultField> Requested(Scope block, List<AnalysisDiagnostic> diagnostics, AnalysisProvenance at)
    {
        var result = new HashSet<AnalysisResultField>();
        var names = block.Take("Results") is { } value ? Names(value) : ["Displacement", "Stress", "ReactionForce"];
        foreach (var name in names ?? [""])
            if (Enum.TryParse<AnalysisResultField>(name, true, out var field) && Enum.IsDefined(field)) result.Add(field);
            else if (name is not ("ContactForce" or "HoldingLoad")) // always reported
                diagnostics.Add(new("fea-invalid-result-request", AnalysisDiagnosticSeverity.Error, $"Analysis result '{name}' is unsupported. Choose from {string.Join(", ", Enum.GetNames<AnalysisResultField>())} ContactForce and HoldingLoad.", at));
        if (result.Count == 0) result.Add(AnalysisResultField.Displacement);
        return result;
    }
}

/// <summary>A solved assembly.</summary>
public sealed record AssemblyAnalysisResult(AssemblyAnalysisIr Analysis, IReadOnlyList<LinearElasticAnalysisResult> Bodies, IReadOnlyList<ContactResult> Contacts, AssemblyStudyEvidence? Study)
{
    public bool IsSuccess => Bodies.All(b => b.IsSuccess);
    public IReadOnlyList<AnalysisDiagnostic> Diagnostics => [.. Bodies[0].Diagnostics, .. IsSuccess ? Contacts.Where(c => c.Idealization == "Sliding" && c.PullNewton > .05 * c.PushNewton)
        .Select(c => new AnalysisDiagnostic("fea-contact-pulls", AnalysisDiagnosticSeverity.Warning, FormattableString.Invariant($"Contact '{c.Name}' slides, and pulls with {c.PullNewton:0.##} N where it presses with {c.PushNewton:0.##} N. The real one would open there, so forces and stresses near it are wrong unless something clamps it."), Analysis.Provenance)) : []];

    /// <summary>What each held joint's drive has to supply.</summary>
    public IReadOnlyList<HoldingLoad> Holds => Analysis.Holds.Select(hold =>
    {
        double force = 0, moment = 0;
        foreach (var (name, firstMoves) in hold.Contacts)
        {
            // A contact's force is on its first body.
            var contact = Contacts.Single(c => c.Name == name); var on = firstMoves ? 1 : -1;
            force += on * contact.ForceNewton.Dot(hold.Axis); moment += on * (contact.MomentNewtonMeters + (contact.CentreMeters - hold.Origin).Cross(contact.ForceNewton)).Dot(hold.Axis);
        }
        return new HoldingLoad(hold.Name, hold.Joint, hold.Moved, hold.Axis, hold.Family == "Revolute" ? null : force, hold.Family == "Prismatic" ? null : moment);
    }).ToArray();
}

/// <param name="PeakErrorEstimate">As for a single part: an estimate, not a bound.</param>
public sealed record AssemblyStudyEvidence(IReadOnlyList<AdaptiveCycle> Cycles, string Status, string StopReason, double? PeakErrorEstimate);

public static class AssemblyAnalysisSolver
{
    /// <summary>Solves on the starting grids once, or with a study that refines them where the stress is least resolved.</summary>
    public static AssemblyAnalysisResult Solve(AssemblyAnalysisIr analysis, bool adapt = true, MechanicsSolveOptions? options = null, AdaptiveRefinementOptions? limits = null)
    {
        options ??= new MechanicsSolveOptions(CellOrder: SolidCellOrder.Quadratic);
        if (adapt)
        {
            var study = AdaptiveRefinement.RunBodies(analysis.Analyses, analysis.Couplings, options, limits);
            return new(analysis, study.Final.Bodies, study.Final.Contacts, new(study.Cycles, study.Status, study.StopReason, study.PeakErrorEstimate));
        }
        var solved = LinearElasticSolver.SolveBodies(analysis.Analyses, analysis.Bodies.Select(_ => options).ToArray(), analysis.Couplings);
        return new(analysis, solved.Bodies, solved.Contacts, null);
    }
}
