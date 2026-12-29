using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>How two surfaces meet. This is a fact about the product, never a joint and never an analysis assumption.</summary>
public enum AssemblyContactKind { Seated, Pressed, Journal, Guide, Fused, Threaded, Welded }

/// <summary>Open: a moving joint relates the two parts and they do not touch at the compiled configuration.</summary>
public enum AssemblyContactStatus { Touching, Clearance, Interference, Open }

/// <summary>One contact between two occurrences, measured on their placed bodies at the compiled configuration.</summary>
/// <param name="GapMm">Distance between the surfaces, negative where they overlap. Null when the contact is open.</param>
/// <param name="AreaMm2">Area where the two trimmed faces lie over each other, to display tessellation accuracy.</param>
public sealed record AssemblyContactIr(string StableId, string Name, string Declaration, AssemblyContactKind Kind,
    string AOccurrenceId, string APort, string BOccurrenceId, string BPort,
    AssemblyContactStatus Status, double? GapMm, double AreaMm2, IReadOnlyList<AssemblyContactFacePair> Faces, SemanticSourceSpan? SourceSpan)
{
    public string? Mate { get; init; }
    /// <summary>Why an open contact does not touch here.</summary>
    public string? Note { get; init; }
    /// <summary>What the declared fit allows and what the parts give, when the contact has one.</summary>
    public AssemblyFitEvidence? Fit { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AssemblyWeldEvidence? Weld { get; init; }
    /// <summary>Set for Fused between whole parts.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AssemblyFusedEvidence? Fused { get; init; }
}

/// <summary>What a Welded contact came to on the finished parts.</summary>
/// <param name="AroundMm">The all-round length of the end that meets the other part, or null when neither side is a member's end.</param>
public sealed record AssemblyWeldEvidence(AssemblyEndCutKind? Cut, AssemblyWeldKind? Kind, double? SizeMm, double? AroundMm, double? LeastWallMm);

public sealed record AssemblyContactFacePair(int AFace, int BFace, double GapMm, double AreaMm2);

/// <summary>An authored contact, in the scope of the Assembly or Subassembly that declares it.</summary>
internal sealed record AssemblyContactSource(string Name, AssemblyContactKind Kind, IReadOnlyList<string> A, IReadOnlyList<string> B,
    int? Count, double? ClearanceMm, string? Mate, SemanticSourceSpan? SourceSpan)
{
    internal bool IsSet => Count is not null;
    internal bool Listed { get; init; }
    /// <summary>Made by the compiler between parts of a run, whose ports it sees wherever they are.</summary>
    internal bool IsInner { get; init; }
    internal AssemblyFitLimits? Limits { get; init; }
    /// <summary>The Interface whose Fit made this contact, or null when the author wrote it as a contact.</summary>
    internal string? Contract { get; init; }
    internal AssemblyWeldSource? Weld { get; init; }
    /// <summary>The Interface whose Requires the two ports have to meet.</summary>
    internal string? By { get; init; }
    /// <summary>That Interface, once its numbers agree. How the ports are turned is known when the parts are placed.</summary>
    internal InterfaceDefinition? Agreed { get; init; }
    /// <summary>Start, End, or empty for all of it, for a side that names a part along a line or a path, not a Region.</summary>
    internal string? AEnd { get; init; }
    internal string? BEnd { get; init; }
    /// <summary>Fused: both sides name parts, not surfaces of them.</summary>
    internal bool WholeParts { get; init; }
    /// <summary>Fused: the part whose material fills what the parts share.</summary>
    internal string? Primary { get; init; }
}

/// <summary>
/// Binds <c>Interface&lt;Contact&gt; Name { a: ...; b: ...; kind: Seated }</c> and the <c>contact:</c> field of a typed joint or
/// Mate. A contact places nothing, so it never becomes a Mate: the declaration is taken out before Interfaces are read. Its
/// ports are checked when the Assembly is bound and its surfaces are measured once the parts have bodies.
/// </summary>
internal static class AssemblyContactAuthoring
{
    internal const double TouchToleranceMm = 1e-6;
    private const string Prefix = "assembly-contact-";

    internal static IReadOnlyDictionary<string, IReadOnlyList<AssemblyContactSource>> Extract(DocumentSyntax document, ref string source,
        string file, IReadOnlyDictionary<string, string> patternNames, AssemblyMembers members, Func<FirmamentV2SourceSpan, SemanticSourceSpan?> map, List<AssemblyDiagnostic> diagnostics)
    {
        var none = new Dictionary<string, IReadOnlyList<AssemblyContactSource>>(StringComparer.Ordinal);
        if (!source.Contains("ontact", StringComparison.Ordinal)) return none;
        var found = new List<(string Owner, AssemblyContactSource Contact)>();
        var chars = source.ToCharArray();
        void Error(string code, string message, FirmamentV2SourceSpan span) => diagnostics.Add(map(span) is { } authored
            ? new(Prefix + code, message) { SourceSpan = authored } : AssemblyInterfaceSyntax.Diagnostic(Prefix + code, message, file, span));
        void Blank(FirmamentV2SourceSpan span)
        {
            for (var i = span.Start; i < span.Start + span.Length; i++) if (chars[i] is not ('\r' or '\n')) chars[i] = ' ';
        }

        void Visit(IEnumerable<StatementSyntax> statements, string? owner)
        {
            foreach (var declaration in statements.OfType<DeclarationSyntax>())
            {
                var type = declaration.Type.Name.Text;
                if (type == "Interface" && declaration.Type.Arguments is [{ Name: null, Default: null, Value: ReferenceSyntax { Name.Text: "Contact" } }])
                {
                    Blank(declaration.Span);
                    if (Declared(declaration, owner) is { } contact) found.Add((owner!, contact));
                    continue;
                }
                if (type is "Interface" or "Mate" && declaration.Body is { } body)
                {
                    var fields = body.Statements.OfType<FieldSyntax>().Where(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Contact")).ToArray();
                    foreach (var field in fields)
                    {
                        Blank(field.Span);
                        var after = field.Span.Start + field.Span.Length;
                        while (after < chars.Length && char.IsWhiteSpace(chars[after])) after++;
                        if (after < chars.Length && chars[after] == ';') chars[after] = ' ';
                    }
                    if (fields.Length > 1) Error("field-duplicate", $"'{declaration.Name?.Text}' declares contact more than once.", fields[1].Span);
                    else if (fields.Length == 1 && OnJoint(declaration, fields[0], owner) is { } contact) found.Add((owner!, contact));
                    continue;
                }
                // An occurrence is also a declaration (<Assembly C1>); only a definition owns what is written in it.
                if (declaration.Body is not null)
                    Visit(declaration.Body.Statements, !declaration.Occurrence && type is "Assembly" or "Subassembly" ? declaration.Name?.Text ?? owner : owner);
            }
        }

        AssemblyContactSource? Declared(DeclarationSyntax declaration, string? owner)
        {
            var name = declaration.Name?.Text;
            if (name is null || declaration.Body is null || !AssemblyInterfaceSyntax.HasContractHeader(declaration))
            { Error("malformed", "Write Interface<Contact> Name { a: Part.Region; b: Other.Region; kind: Seated }.", declaration.Span); return null; }
            if (owner is null)
            { Error("scope-invalid", $"Contact '{name}' belongs inside the Assembly or Subassembly that holds its parts.", declaration.Span); return null; }
            var fields = Fields(name, declaration.Body, ["A", "B", "Kind", "Count", "Clearance", "Interference", "Pitch", "Engagement", "Cut", "Primary", "Weld", "By"]);
            if (fields is null) return null;
            var kind = Kind(name, fields.GetValueOrDefault("Kind")?.Value, fields.GetValueOrDefault("Kind")?.Span ?? declaration.Span);
            var a = Ports(name, "a", fields.GetValueOrDefault("A"), declaration.Span, out var listA);
            var b = Ports(name, "b", fields.GetValueOrDefault("B"), declaration.Span, out var listB);
            if (kind is null || a is null || b is null) return null;
            if (kind != AssemblyContactKind.Welded && new[] { "Cut", "Primary", "Weld" }.FirstOrDefault(k => fields.ContainsKey(k) && !(k == "Primary" && kind == AssemblyContactKind.Fused)) is { } extra)
            { Error(extra.ToLowerInvariant() + "-invalid", $"Contact '{name}' is {kind}; only {(extra == "Primary" ? "Welded and Fused take" : "Welded takes")} {extra.ToLowerInvariant()}.", fields[extra].Span); return null; }
            AssemblyWeldSource? weld = null;
            if (kind == AssemblyContactKind.Welded)
            {
                if (listA || listB || fields.ContainsKey("Count")) { Error("malformed", $"Contact '{name}' is Welded, and a weld joins one pair. Write one contact for each.", declaration.Span); return null; }
                if (AssemblyWeld.Read(declaration, members.Root(owner), Error) is not { } reading) return null;
                weld = reading.Source;
            }
            string? endOfA = null, endOfB = null;
            if (kind is AssemblyContactKind.Welded or AssemblyContactKind.Seated && !listA && !listB)
            {
                if (End(a[0]) is { } endA) (a, endOfA) = ([endA.Occurrence], endA.End);
                if (End(b[0]) is { } endB) (b, endOfB) = ([endB.Occurrence], endB.End);
                if (new[] { (a[0], endOfA), (b[0], endOfB) }.FirstOrDefault(p => p.Item2 == "" && members.IsRun(owner, p.Item1)) is { Item1: { } run })
                { Error("run-end-required", $"Contact '{name}' names the pipe run '{run}' as a whole. Name one end of it, as {run}.Start.", declaration.Span); return null; }
            }
            (string Occurrence, string End)? End(string path) => members.End(owner, members.Root(owner) is { } top && path.StartsWith(top + ".", StringComparison.Ordinal) ? path[(top.Length + 1)..] : path);
            int? count = null;
            if (fields.TryGetValue("Count", out var authored))
            {
                if (FirmamentNumericEvaluation.TryEvaluate(authored.Value, out var value) && value.Unit.Length == 0 && value.Number is >= 1 and <= 100000 && value.Number == Math.Floor(value.Number))
                    count = (int)value.Number;
                else { Error("count-invalid", $"Contact '{name}' needs a whole count of 1 or more.", authored.Span); return null; }
            }
            string? primary = null;
            if (kind == AssemblyContactKind.Fused && fields.TryGetValue("Primary", out var first) && ((primary = Path(first.Value)) is null || !a.Concat(b).Contains(primary, StringComparer.Ordinal)))
            { Error("primary-invalid", $"Contact '{name}': primary is one of the parts that it names, and its material fills what they share.", first.Span); return null; }
            string? by = null;
            if (fields.TryGetValue("By", out var contract) && ((by = Path(contract.Value)) is null || listA || listB))
            { Error("by-invalid", $"Contact '{name}': by names an Interface whose Requires the two ports have to meet, for a contact of one pair.", contract.Span); return null; }
            // Whether Fused names parts or Regions shows when its paths are looked up.
            if ((listA || listB) && count is null && kind != AssemblyContactKind.Fused)
            { Error("count-required", $"Contact '{name}' lists several Regions, so it must state how many pairs touch, as count: N.", declaration.Span); return null; }
            // The two ends of one run are two ports. Joined, they make a ring.
            if (a.Select(p => (p, endOfA)).Concat(b.Select(p => (p, endOfB))).GroupBy(p => p).FirstOrDefault(g => g.Count() > 1) is { Key.p: var repeated })
            { Error("port-repeated", $"Contact '{name}' names '{repeated}' twice.", declaration.Span); return null; }
            return Clearance(name, kind.Value, fields, declaration.Span, out var clearance, out var limits)
                ? new(patternNames.GetValueOrDefault(name, name), kind.Value, a, b, count, clearance, null, map(declaration.Span)) { Limits = limits, Weld = weld, AEnd = endOfA, BEnd = endOfB, Primary = primary, Listed = listA || listB, By = by } : null;
        }

        // contact: Journal { a: Pin.Shank; b: Arm.Bore }
        AssemblyContactSource? OnJoint(DeclarationSyntax joint, FieldSyntax field, string? owner)
        {
            var name = joint.Name?.Text ?? "<unnamed>";
            if (field.Value is not ObjectSyntax { Type: ReferenceSyntax kindName } value)
            { Error("malformed", $"'{name}' needs contact: Kind {{ a: Part.Region; b: Other.Region }}.", field.Span); return null; }
            var endpoints = joint.Type.Name.Text == "Mate" || joint.Body!.Statements.OfType<FieldSyntax>().Any(f => f.Name.Text is "A" or "B" or "a" or "b");
            if (owner is null || !endpoints)
            { Error("scope-invalid", $"contact on '{name}' belongs on a joint or Mate that names its two endpoints, inside an Assembly.", field.Span); return null; }
            var fields = Fields(name, value.Body, ["A", "B", "Clearance", "Interference", "Pitch", "Engagement"]);
            var kind = Kind(name, kindName, kindName.Span);
            if (fields is null || kind is null) return null;
            var a = Ports(name, "a", fields.GetValueOrDefault("A"), field.Span, out var listA);
            var b = Ports(name, "b", fields.GetValueOrDefault("B"), field.Span, out var listB);
            if (a is null || b is null) return null;
            if (listA || listB) { Error("malformed", $"contact on '{name}' names one Region on each side; use Interface<Contact> for several.", field.Span); return null; }
            return Clearance(name, kind.Value, fields, field.Span, out var clearance, out var limits)
                ? new(patternNames.GetValueOrDefault(name, name), kind.Value, a, b, null, clearance, name, map(field.Span) ?? map(joint.Span)) { Limits = limits } : null;
        }

        Dictionary<string, FieldSyntax>? Fields(string name, BlockSyntax body, string[] admitted)
        {
            var result = new Dictionary<string, FieldSyntax>(StringComparer.Ordinal);
            foreach (var statement in body.Statements)
            {
                var key = statement is FieldSyntax f ? admitted.FirstOrDefault(n => FirmamentSyntaxFields.SameField(f.Name.Text, n)) : null;
                if (key is null)
                { Error("field-unknown", $"Contact '{name}' takes {string.Join(", ", admitted.Select(n => n.ToLowerInvariant()))}.", statement.Span); return null; }
                if (!result.TryAdd(key, (FieldSyntax)statement)) { Error("field-duplicate", $"Contact '{name}' repeats {key.ToLowerInvariant()}.", statement.Span); return null; }
            }
            return result;
        }

        AssemblyContactKind? Kind(string name, ExpressionSyntax? value, FirmamentV2SourceSpan span)
        {
            var text = (value as ReferenceSyntax)?.Name.Text;
            if (text is not null && Enum.GetNames<AssemblyContactKind>().Contains(text)) return Enum.Parse<AssemblyContactKind>(text);
            Error("kind-invalid", $"Contact '{name}' needs a kind: {string.Join(", ", Enum.GetNames<AssemblyContactKind>())}.", span);
            return null;
        }

        IReadOnlyList<string>? Ports(string name, string side, FieldSyntax? field, FirmamentV2SourceSpan span, out bool list)
        {
            list = field?.Value is SequenceSyntax { Kind: SequenceKind.List };
            var values = field?.Value is SequenceSyntax { Kind: SequenceKind.List } sequence
                ? sequence.Items.Select(i => i.Name is null && i.Default is null ? Path(i.Value) : null).ToArray() : [Path(field?.Value)];
            if (values.Length > 0 && values.All(v => v is not null)) return values!;
            Error("port-invalid", $"Contact '{name}' needs {side}: the path of an exposed Region" + (field is null ? "." : ", or a list of them."), field?.Span ?? span);
            return null;
        }

        bool Clearance(string name, AssemblyContactKind kind, Dictionary<string, FieldSyntax> fields, FirmamentV2SourceSpan at, out double? clearance, out AssemblyFitLimits? limits)
        {
            clearance = null; limits = null;
            // Overlapping solids are an error unless a contact says how much, so these two kinds must.
            foreach (var (key, owner, word) in new[] { ("Interference", AssemblyContactKind.Pressed, "interference"), ("Pitch", AssemblyContactKind.Threaded, "thread") })
            {
                if (!fields.TryGetValue(key, out var stated))
                {
                    // The parts may say what thread it is.
                    if (kind != owner || kind == AssemblyContactKind.Threaded) continue;
                    Error("interference-required", $"Contact '{name}' is Pressed, so it must state the allowed interference on diameter, as interference: 0.005mm..0.035mm.", at);
                    return false;
                }
                if (kind != owner) { Error(key.ToLowerInvariant() + "-invalid", $"Contact '{name}' is {kind}; only {owner} has {(key == "Pitch" ? "a pitch" : "an interference")}.", stated.Span); return false; }
                limits = AssemblyInterfaceSyntax.Limits(word, stated.Value);
                if (limits is null) { Error(key.ToLowerInvariant() + "-invalid", $"Contact '{name}': " + (key == "Pitch" ? "pitch is a length above zero." : AssemblyInterfaceSyntax.LimitForm(word)), stated.Span); return false; }
            }
            if (fields.TryGetValue("Engagement", out var engagement))
            {
                if (limits is null && kind != AssemblyContactKind.Threaded || !FirmamentSyntaxValues.TryMeasure(engagement.Value, "mm", out var least) || !double.IsFinite(least) || least <= 0)
                { Error("engagement-invalid", $"Contact '{name}': engagement is the least length, above zero, of a Pressed or Threaded contact.", engagement.Span); return false; }
                limits = (limits ?? new(AssemblyFitRule.Thread, 0, 0)) with { EngagementMm = least };
            }
            if (!fields.TryGetValue("Clearance", out var field)) return true;
            if (kind is not (AssemblyContactKind.Journal or AssemblyContactKind.Guide))
            { Error("clearance-invalid", $"Contact '{name}' is {kind}; only Journal and Guide have a clearance.", field.Span); return false; }
            if (!FirmamentSyntaxValues.TryMeasure(field.Value, "mm", out var value) || !double.IsFinite(value) || value < 0)
            { Error("clearance-invalid", $"Contact '{name}' needs a clearance of 0mm or more.", field.Span); return false; }
            clearance = value; return true;
        }

        Visit(document.Statements, null);
        source = new(chars);
        return found.GroupBy(f => f.Owner, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (IReadOnlyList<AssemblyContactSource>)g.Select(f => f.Contact).ToArray(), StringComparer.Ordinal);
    }

    private static string? Path(ExpressionSyntax? expression) => expression switch
    {
        ReferenceSyntax reference => reference.Name.Text,
        MemberSyntax member when Path(member.Target) is { } path => path + "." + member.Member.Text,
        _ => null
    };

    /// <summary>
    /// Checks a scope's own contacts against its ports and Mates, and takes a Journal or Guide's clearance from its Mate's Fit
    /// when none is stated. Runs once per definition, so a mistake in a reused Subassembly is reported once.
    /// </summary>
    internal static IReadOnlyList<AssemblyContactSource> Check(AssemblySource source, IReadOnlyList<AssemblyInstanceIr> instances, IReadOnlyList<MateIr> mates,
        IReadOnlyDictionary<string, InterfaceDefinition> interfaces, IReadOnlyList<InterfaceFitResultIr> fits, List<AssemblyDiagnostic> diagnostics)
    {
        var result = new List<AssemblyContactSource>();
        foreach (var mate in mates.Where(m => m.ValidationStatus == "valid"))
        {
            var definition = interfaces.Values.Single(i => i.StableId == mate.InterfaceStableId);
            if (definition.Fit is not { Limits: { } limits } fit) continue;
            var at = source.Mates.FirstOrDefault(m => m.Name == mate.Name)?.SourceSpan;
            if (Surface(fit.ShaftRole, fit.ShaftDimension) is not { } pin || Surface(fit.BoreRole, fit.BoreDimension) is not { } bore) continue;
            // One declaration: the Mate places the part, and its Fit is the contact.
            result.Add(new(mate.Name, limits.Rule switch { AssemblyFitRule.Interference => AssemblyContactKind.Pressed, AssemblyFitRule.Thread => AssemblyContactKind.Threaded, _ => AssemblyContactKind.Journal },
                [pin], [bore], null, null, mate.Name, at) { Limits = limits, Contract = definition.Name });

            string? Surface(string role, string member)
            {
                var path = mate.Roles.Single(r => r.Role == role).ParticipantPath.ToString();
                if (!AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(path), instances, out var port)) return null;
                var value = port!.Value;
                var regions = value.ExposedMembers.Values.Where(v => v.Capabilities.Supports<BoundaryRegionCapability>()).Select(v => v.ExposedName!).ToArray();
                if (member.Length > 0) { if (regions.Contains(member, StringComparer.Ordinal)) return path + "." + member; }
                else if (value.Capabilities.Supports<BoundaryRegionCapability>()) return path;
                else if (regions is [var only]) return path + "." + only;
                diagnostics.Add(new("assembly-fit-region-missing", $"Interface '{definition.Name}' fits Role '{role}', and '{path}' " + (regions.Length == 0 ? "publishes no Region. Write one beside its frame: Semantic Name { DatumFrame Frame = ...; Region Shank; }."
                    : $"publishes {string.Join(", ", regions)}. Name the one to fit, as {role}.{regions[0]}.")) { SourceSpan = at });
                return null;
            }
        }
        foreach (var duplicate in source.Contacts.Concat(result).ToArray().GroupBy(c => c.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
            Error("name-duplicate", $"Contact '{duplicate.Key}' is declared more than once.", duplicate.Last());
        var root = instances.Single(i => i.ParentStableId is null);
        foreach (var authored in source.Contacts)
        {
            // A path may leave out the assembly's own name.
            string Rooted(string path) => path.StartsWith(root.Path + ".", StringComparison.Ordinal) ? path : root.Path + "." + path;
            var valid = true;
            var contact = authored with { A = authored.A.SelectMany(p => Each(Rooted(p))).ToArray(), B = authored.B.SelectMany(p => Each(Rooted(p))).ToArray(), Primary = authored.Primary is { } p ? Rooted(p) : null };
            if (contact.Kind != AssemblyContactKind.Fused && !contact.Listed)
            {
                var several = contact.A.Count > 1 || contact.B.Count > 1;
                if (several && !contact.IsSet) { Error("count-required", $"Contact '{contact.Name}' names the Regions of a Pattern, so it must state how many pairs touch, as count: N.", contact); continue; }
                if (!several && contact.IsSet) { Error("count-invalid", $"Contact '{contact.Name}' names one pair; count belongs to the form that lists several Regions.", contact); continue; }
            }
            // A Pattern's part, or a Region published for a whole Pattern, stands for the one at every site.
            IReadOnlyList<string> Each(string path)
            {
                var segments = path.Split('.');
                if (segments.Length > 3 && instances.SingleOrDefault(i => i.ParentStableId == root.StableId && i.Path.Segments[^1] == segments[1] && !i.IsEncapsulatedDefinition) is { } pattern
                    && instances.Where(i => i.ParentStableId == pattern.StableId).ToArray() is { Length: > 0 } sites
                    && sites.All(s => s.Path.Segments[^1] != segments[2] && instances.Any(i => i.ParentStableId == s.StableId && i.Path.Segments[^1] == segments[2])))
                    return sites.Select(s => string.Join('.', [segments[0], segments[1], s.Path.Segments[^1], .. segments[2..]])).ToArray();
                if (instances.SingleOrDefault(i => i.Path.ToString() == string.Join('.', segments[..^1])) is { } owner
                    && owner.SemanticRoot.ExposedMembers.Values.Where(v => v.Provenance.Any(p => p.Stage == AssemblyM0Parser.ExposedGroup && p.Identity == segments[^1])).ToArray() is { Length: > 0 } group)
                    return group.Select(v => owner.Path + "." + v.ExposedName).ToArray();
                return [path];
            }
            if (contact.Kind == AssemblyContactKind.Fused)
            {
                var sides = contact.A.Concat(contact.B).ToArray(); var whole = sides.Where(p => AssemblyFusion.PartAt(instances, root, p) is not null).ToArray();
                if (instances.FirstOrDefault(i => i.Kind == AssemblyInstanceKind.Assembly && sides.Contains(i.Path.ToString(), StringComparer.Ordinal)) is { } group)
                { Error("part-required", $"Contact '{contact.Name}' fuses parts, and '{group.Path}' is an assembly of them. Name one of its parts, or have it expose one: expose {{ Part Blank = ItsPart; }}.", contact); continue; }
                if (whole.Length > 0 && whole.Length < sides.Length && sides.Except(whole).FirstOrDefault(p => AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(p), instances, out _)) is { } surface)
                { Error("sides-differ", $"Contact '{contact.Name}' names the part '{whole[0]}' and the surface '{surface}'. Name parts on both sides, or Regions on both.", contact); continue; }
                if (whole.Length == sides.Length)
                {
                    if (contact.IsSet) { Error("count-invalid", $"Contact '{contact.Name}' fuses whole parts, and each must meet the other side; it takes no count.", contact); continue; }
                    result.Add(contact with { WholeParts = true }); continue;
                }
                if (contact.Primary is not null && whole.Length == 0) { Error("primary-invalid", $"Contact '{contact.Name}' names surfaces, which share no space, so it has no primary. Name the parts themselves if they run into each other.", contact); continue; }
                if (contact is { Listed: true, IsSet: false }) { Error("count-required", $"Contact '{contact.Name}' lists several Regions, so it must state how many pairs touch, as count: N.", contact); continue; }
            }
            foreach (var path in contact.A.Concat(contact.B))
            {
                // A member's end is found on its finished body.
                if (path == contact.A[0] ? contact.AEnd is not null : contact.BEnd is not null) continue;
                if (!AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(path), contact.IsInner ? AssemblyPathPorts.Open(instances) : instances, out var port))
                { Error("port-unresolved", $"Contact '{contact.Name}' cannot reach '{path}'. A part's Region must be exposed, and a Subassembly must expose it again.", contact); valid = false; }
                else if (!port!.Value.Capabilities.Supports<BoundaryRegionCapability>())
                { Error("port-not-region", $"Contact '{contact.Name}' needs surfaces; '{path}' is a {port.Value.Type}. Expose a Region of the part.", contact); valid = false; }
            }
            if (!valid) continue;
            var checkedContact = contact;
            if (contact.By is { } by) { if (Agrees(contact, by) is not { } agreed) continue; checkedContact = contact with { Agreed = agreed }; }
            if (contact.Mate is { } mateName)
            {
                // Missing: the Mate itself already failed to bind, and says so.
                if (mates.FirstOrDefault(m => m.Name == mateName) is not { } mate) continue;
                var definition = interfaces.Values.Single(i => i.StableId == mate.InterfaceStableId);
                AssemblyContactKind[] admitted = definition.Family switch
                {
                    MechanicalInterfaceFamily.Fixed => [AssemblyContactKind.Seated, AssemblyContactKind.Pressed, AssemblyContactKind.Fused, AssemblyContactKind.Threaded, AssemblyContactKind.Welded],
                    MechanicalInterfaceFamily.Revolute => [AssemblyContactKind.Journal],
                    MechanicalInterfaceFamily.Prismatic => [AssemblyContactKind.Guide],
                    MechanicalInterfaceFamily.Axial => [AssemblyContactKind.Journal, AssemblyContactKind.Guide],
                    MechanicalInterfaceFamily.Custom => Enum.GetValues<AssemblyContactKind>(),
                    _ => [],
                };
                if (!admitted.Contains(contact.Kind))
                {
                    Error("family-mismatch", $"'{contact.Name}' is an Interface<{definition.Family}>, which cannot carry a {contact.Kind} contact"
                        + (admitted.Length == 0 ? "." : $"; it takes {string.Join(" or ", admitted)}.") + " Declare another surface pair with Interface<Contact>.", contact);
                    continue;
                }
                if (contact.ClearanceMm is null && contact.Kind is AssemblyContactKind.Journal or AssemblyContactKind.Guide
                    && definition.Fit is { Limits: null } fit && fits.FirstOrDefault(f => f.MateStableId == mate.StableId) is { Unit: "mm" } fitted)
                    // A Fit's clearance is between diameters unless it is stated per side.
                    checkedContact = checkedContact with { ClearanceMm = fit.ClearanceScale == 1 ? fitted.NominalClearance / 2 : fitted.NominalClearance };
            }
            result.Add(checkedContact);
        }
        return result;

        // The numbers of the two ports against the Requires of the Interface. Its first Role is a, the second b.
        InterfaceDefinition? Agrees(AssemblyContactSource contact, string by)
        {
            if (interfaces.Values.FirstOrDefault(i => i.Name == by) is not { } definition || definition.Roles.Count != 2)
            { Error("by-invalid", $"Contact '{contact.Name}': there is no Interface '{by}' with two Roles.", contact); return null; }
            var rules = (definition.PredicateRequirements ?? []).Where(r => r.Between is not null).ToArray();
            if (rules.Length == 0) { Error("by-invalid", $"Contact '{contact.Name}': Interface '{by}' compares nothing. Write Require SameBore => {definition.Roles[0].Name}.Bore == {definition.Roles[1].Name}.Bore; into it.", contact); return null; }
            var agrees = true;
            foreach (var rule in rules)
            {
                var (holds, found, wrong) = AssemblyInterfaceNumbers.Check(rule.Between!, role => Port(role == definition.Roles[0].Name ? contact.A[0] : contact.B[0]), (_, _) => null);
                if (holds || found.Length == 0 && wrong is null) continue;
                agrees = false; Error("by-failed", $"Contact '{contact.Name}' does not meet Interface '{by}', Require '{rule.Name}': {wrong ?? found}.", contact);
            }
            return agrees ? definition : null;

            // A Region is part of a port, whose numbers stand beside it.
            (string, SemanticValue)? Port(string region)
            {
                var path = region[..region.LastIndexOf('.')];
                return AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(path), instances, out var port) ? (path, port!.Value) : null;
            }
        }

        void Error(string code, string message, AssemblyContactSource at) => diagnostics.Add(new(Prefix + code, message) { SourceSpan = at.SourceSpan });
    }

    private sealed record Port(string Path, AssemblyInstanceIr Owner, IReadOnlyList<int> Faces) { internal AssemblyRegionPorts.ThreadBinding? Thread { get; init; } }

    /// <summary>Every contact of the root and of each reused definition's occurrences, measured on the placed bodies.</summary>
    /// <param name="posed">The parts stand where a Motion puts them. A list of seats counts those that touch as compiled, so here some may be open.</param>
    internal static IReadOnlyList<AssemblyContactIr> Measure(AssemblyIr ir, AssemblyExecutedGeometry geometry, AssemblyContactGeometry surfaces, List<AssemblyDiagnostic> diagnostics, bool posed = false)
    {
        var definitions = (ir.AssemblyDefinitions ?? []).Where(d => d.LocalContacts.Count > 0).ToDictionary(d => d.SpecializationIdentity, StringComparer.Ordinal);
        if (ir.ContactSources.Count == 0 && definitions.Count == 0) return [];
        var tolerances = new AssemblyFaceTolerances(geometry);
        var rigid = RigidGroups(ir);
        var result = new List<AssemblyContactIr>();
        var root = ir.Instances.Single(i => i.ParentStableId is null);
        Scope(root, ir.ContactSources.Where(c => !c.WholeParts).ToArray(), root.Path.Segments[0]);
        foreach (var instance in ir.Instances.Where(i => i.IsEncapsulatedDefinition && i.ParentStableId is not null))
            if (definitions.TryGetValue(instance.DefinitionIdentity, out var definition))
                Scope(instance, definition.LocalContacts.Where(c => !c.WholeParts).ToArray(), definition.LocalInstances.Single(i => i.ParentStableId is null).Path.Segments[0]);
        foreach (var pair in result.SelectMany(c => c.Faces.Select(f => (Contact: c, Key: Key(c, f)))).GroupBy(p => p.Key).Where(g => g.Select(p => p.Contact.Name).Distinct().Count() > 1))
            Error("duplicate", $"{string.Join(" and ", pair.Select(p => "'" + p.Contact.Name + "'").Distinct())} declare the same pair of faces.", pair.Last().Contact.SourceSpan);
        return result;

        static (string, int, string, int) Key(AssemblyContactIr c, AssemblyContactFacePair f) => string.CompareOrdinal(c.AOccurrenceId, c.BOccurrenceId) < 0
            ? (c.AOccurrenceId, f.AFace, c.BOccurrenceId, f.BFace) : (c.BOccurrenceId, f.BFace, c.AOccurrenceId, f.AFace);

        void Error(string code, string message, SemanticSourceSpan? at) => diagnostics.Add(new(Prefix + code, message) { SourceSpan = at });

        void Scope(AssemblyInstanceIr scope, IReadOnlyList<AssemblyContactSource> contacts, string localRoot)
        {
            if (contacts.Count == 0) return;
            // Inside its own definition, a contact sees the parts that a parent cannot.
            var visible = ir.Instances.Select(i => i.IsEncapsulatedDefinition && scope.Path.Segments.Take(i.Path.Segments.Count).SequenceEqual(i.Path.Segments)
                ? i with { IsEncapsulatedDefinition = false } : i).ToArray();
            foreach (var contact in contacts)
            {
                var name = scope.ParentStableId is null ? contact.Name : scope.Path + "." + contact.Name;
                var a = contact.A.Select(p => contact.AEnd is { } end ? End(p, end) : Resolve(p, contact.IsInner)).ToArray(); var b = contact.B.Select(p => contact.BEnd is { } end ? End(p, end) : Resolve(p, contact.IsInner)).ToArray();
                // Unbound: the part already reported why its Region has no faces.
                if (a.Concat(b).Any(p => p is null))
                {
                    if (diagnostics.All(d => d.Severity != AssemblyDiagnosticSeverity.Error))
                        Error("port-unbound", $"Contact '{name}': '{contact.A.Concat(contact.B).Zip(a.Concat(b)).First(p => p.Second is null).First}' has no faces on a body.", contact.SourceSpan);
                    continue;
                }
                if (contact.Agreed is { } agreed && !Turned(contact, name, agreed)) continue;
                if (contact.IsSet) Set(contact, name, a!, b!); else Single(contact, name, a[0]!, b[0]!);
            }

            // The Requires of its Interface that ask how the two ports are turned.
            bool Turned(AssemblyContactSource contact, string name, InterfaceDefinition agreed)
            {
                foreach (var rule in (agreed.PredicateRequirements ?? []).Where(r => r.Between is { } between && AssemblyInterfaceNumbers.Turns(between)))
                {
                    string At(string role) { var region = role == agreed.Roles[0].Name ? contact.A[0] : contact.B[0]; return region[..region.LastIndexOf('.')]; }
                    var (holds, found, wrong) = AssemblyInterfaceNumbers.Check(rule.Between!, role => Target(At(role)) is { } port ? (At(role), port.Value) : null, (one, other) => Angle(At(one), At(other)));
                    if (holds) continue;
                    Error("by-failed", $"Contact '{name}' does not meet Interface '{agreed.Name}', Require '{rule.Name}': {wrong ?? found}.", contact.SourceSpan); return false;
                }
                return true;
            }

            // The angle between the X of two ports about the Z that they share, either way round.
            (double Angle, string? Wrong)? Angle(string one, string other)
            {
                if (Axes(one) is not { } a) return (0, $"'{one}' has no DatumFrame"); if (Axes(other) is not { } b) return (0, $"'{other}' has no DatumFrame");
                if (a.Z.Cross(b.Z).Length > 1e-9) return (0, $"'{one}' and '{other}' do not look along one axis");
                return (Math.Atan2(a.X.Cross(b.X).Dot(a.Z), a.X.Dot(b.X)) * 180 / Math.PI, null);
            }

            (Vector3D X, Vector3D Z)? Axes(string path)
            {
                if (Target(path) is not { Owner.ResolvedTransform: { } placed } port) return null;
                foreach (var member in port.Value.ExposedMembers.Values)
                    if (member.TryBinding<ExactDatumFrameBinding>(out var frame))
                    {
                        var world = Transform3D.FromRowMajor(placed.Matrix);
                        return (world.Apply(new Vector3D(frame!.XAxisX, frame.XAxisY, frame.XAxisZ)), world.Apply(new Vector3D(frame.ZAxisX, frame.ZAxisY, frame.ZAxisZ)));
                    }
                return null;
            }

            // A port and the part that has it, through whatever exposes it.
            (AssemblyInstanceIr Owner, SemanticValue Value)? Target(string path)
            {
                var segments = path.Split('.');
                var world = new AssemblyPath([.. scope.Path.Segments, .. segments[0] == localRoot ? segments[1..] : segments]);
                if (!AssemblyM0Compiler.TryResolve(world, visible, out var reference)) return null;
                var owner = visible.Where(i => world.Segments.Take(i.Path.Segments.Count).SequenceEqual(i.Path.Segments)).MaxBy(i => i.Path.Segments.Count)!;
                var value = reference!.Value; var aliases = new HashSet<string>(StringComparer.Ordinal);
                while (value.TryBinding<AssemblyExposedSemanticBinding>(out var alias) && aliases.Add(value.StableIdentity))
                    (owner, value) = AssemblyWorldQuery.ExposedTarget(ir.Instances, owner, alias!);
                return (owner, value);
            }

            // The faces across a member at one end of it, or all of its faces when the contact names none.
            Port? End(string path, string end)
            {
                var world = new AssemblyPath([.. scope.Path.Segments, .. path.Split('.')[1..]]).ToString();
                if (visible.FirstOrDefault(i => i.Path.ToString() == world) is { Run: { } run }) return end.Length == 0 ? null : End(path + "." + (end == "Start" ? run.First : run.Last), end) is { } piece ? piece with { Path = world + "." + end } : null;
                if (visible.FirstOrDefault(i => i.Path.ToString() == world) is { Member: null } bent) return TubeEnd(bent, world, end);
                if (visible.FirstOrDefault(i => i.Path.ToString() == world) is not { Member: { } member, ResolvedTransform: { } placed } owner || !geometry.InstanceBodies.TryGetValue(owner.StableId, out var body)) return null;
                var frame = Aetheris.Kernel.Core.Math.Transform3D.FromRowMajor(placed.Matrix);
                var origin = frame.Apply(new Aetheris.Kernel.Core.Math.Point3D(0, 0, 0)); var along = frame.Apply(new Aetheris.Kernel.Core.Math.Point3D(0, 0, 1)) - origin;
                var faces = body.Topology.Faces.Where(f => end.Length == 0 || surfaces.Place(owner, f.Id.Value) is { } face
                    && ((end == "Start" ? member.Start : member.End).RoundMm is { } round ? face.IsCylinder && face.IsBore && Math.Abs(2 * face.Surface.Cylinder!.Value.Radius - round) < 1e-6
                        : face.IsPlane && Math.Abs(face.Outward.Dot(along)) > 1e-6 * face.Outward.Length)
                    && (face.Triangles.Average(t => (t.A - origin).Dot(along)) < member.FinishedLengthMm / 2) == (end == "Start")).Select(f => f.Id.Value).ToArray();
                return new(end.Length == 0 ? world : world + "." + end, owner, faces);
            }

            // A bent part starts at its own origin. Its two flat faces are its ends.
            Port? TubeEnd(AssemblyInstanceIr owner, string world, string end)
            {
                if (owner is not { ResolvedTransform: { } placed } || (owner.Bent is null && owner.Fitting is null) || !geometry.InstanceBodies.TryGetValue(owner.StableId, out var body)) return null;
                if (end.Length == 0) return new(world, owner, body.Topology.Faces.Select(f => f.Id.Value).ToArray());
                var origin = Aetheris.Kernel.Core.Math.Transform3D.FromRowMajor(placed.Matrix).Apply(new Aetheris.Kernel.Core.Math.Point3D(0, 0, 0));
                var flat = body.Topology.Faces.Select(f => surfaces.Place(owner, f.Id.Value)).Where(f => f is { IsPlane: true })
                    .OrderBy(f => f!.Triangles.Average(t => (t.A - origin).Length)).Select(f => f!.Id).ToArray();
                return flat.Length == 2 ? new(world + "." + end, owner, [end == "Start" ? flat[0] : flat[1]]) : null;
            }

            Port? Resolve(string path, bool inner)
            {
                var segments = path.Split('.');
                var world = new AssemblyPath([.. scope.Path.Segments, .. segments[0] == localRoot ? segments[1..] : segments]);
                if (!AssemblyM0Compiler.TryResolve(world, inner ? AssemblyPathPorts.Open(visible) : visible, out var reference)) return null;
                var owner = visible.Where(i => world.Segments.Take(i.Path.Segments.Count).SequenceEqual(i.Path.Segments)).MaxBy(i => i.Path.Segments.Count)!;
                var value = reference!.Value;
                var aliases = new HashSet<string>(StringComparer.Ordinal);
                while (value.TryBinding<AssemblyExposedSemanticBinding>(out var alias) && aliases.Add(value.StableIdentity))
                    (owner, value) = AssemblyWorldQuery.ExposedTarget(ir.Instances, owner, alias!);
                return value.TryBinding<ExactBrepRegionBinding>(out var region) && geometry.InstanceBodies.ContainsKey(owner.StableId)
                    ? new(world.ToString(), owner, region!.Faces.Select(f => f.Value).ToArray()) { Thread = value.TryBinding<AssemblyRegionPorts.ThreadBinding>(out var thread) ? thread : null } : null;
            }
        }

        void Single(AssemblyContactSource contact, string name, Port a, Port b)
        {
            if (a.Owner.StableId == b.Owner.StableId) { Error("same-part", $"Contact '{name}' names two Regions of the same part '{a.Owner.Path}'.", contact.SourceSpan); return; }
            var moving = Moving(contact, name, a, b); if (moving is null) return;
            if (Threads(contact, name, a, b) is not { } known) return; contact = known;
            var measured = surfaces.Measure(contact.Kind, contact.ClearanceMm, a.Owner, a.Faces, b.Owner, b.Faces, contact.Limits is not null);
            if (measured.Pairs.Count > 0)
            {
                if (contact is { IsInner: true, Kind: AssemblyContactKind.Welded }) Bores(contact, name, a, b);
                var met = Contact(contact, name, a, b, measured.Pairs, null);
                result.Add(contact.Weld is { } weld ? met with { Weld = Weld(contact, weld, name, a, b, measured.Pairs) } : met);
                return;
            }
            // A seat can open with the mechanism. That is a fact about this configuration, not a mistake.
            if (moving.Value && contact.Kind == AssemblyContactKind.Seated && measured.Movable)
            { result.Add(Contact(contact, name, a, b, [], measured.Reason)); return; }
            Error(measured.Code!, $"Contact '{name}' is {contact.Kind}: '{a.Path}' and '{b.Path}' {measured.Reason}" + (contact.Weld switch
            {
                { Cut: AssemblyEndCutKind.Miter } => " A miter needs the same section on both sides, turned alike with up.",
                { Cut: null } when contact is { AEnd: not null, BEnd: not null } && a.Owner.Member is not null && b.Owner.Member is not null => " Give the contact a cut: Miter, or a cut: Butt or Cope with the member that runs through as primary.",
                _ => "",
            }), contact.SourceSpan);
        }

        // What the two parts say of their thread has to be one thread. Then it also says how much they overlap.
        AssemblyContactSource? Threads(AssemblyContactSource contact, string name, Port a, Port b)
        {
            if (contact.Kind != AssemblyContactKind.Threaded) return contact;
            var stated = contact.Limits?.PitchMm;
            if (contact.Limits?.EngagementMm is { } needed && new[] { a, b }.FirstOrDefault(p => p.Thread?.LengthMm < needed - 1e-6) is { } brief)
            { Error("thread-short", FormattableString.Invariant($"Contact '{name}' needs {needed:0.###} mm of engagement, and '{brief.Path}' is {brief.Thread!.Text}, a thread of {brief.Thread.LengthMm:0.###} mm."), contact.SourceSpan); return null; }
            if (a.Thread is { } x && b.Thread is { } y && (Math.Abs(x.DiameterMm - y.DiameterMm) > 1e-6 || Math.Abs(x.PitchMm - y.PitchMm) > 1e-6))
            { Error("thread-mismatch", $"Contact '{name}': '{a.Path}' is {x.Text} and '{b.Path}' is {y.Text}. They do not screw together.", contact.SourceSpan); return null; }
            if (stated is { } pitch)
            {
                if (new[] { a, b }.FirstOrDefault(p => p.Thread is { } t && Math.Abs(t.PitchMm - pitch) > 1e-6) is not { } other) return contact;
                Error("thread-mismatch", FormattableString.Invariant($"Contact '{name}' has a pitch of {pitch:0.####} mm, and '{other.Path}' is {other.Thread!.Text}."), contact.SourceSpan); return null;
            }
            if (new[] { a, b }.FirstOrDefault(p => p.Thread is null) is { } plain)
            {
                Error("thread-unknown", $"Contact '{name}' is Threaded, and '{plain.Path}' does not say what thread it has. In that part's Pmi, write Thread Name {{ target: ItsRegion; diameter: 8mm; pitch: 1.25mm }}, or give the contact a pitch.", contact.SourceSpan);
                return null;
            }
            return contact with { Limits = AssemblyFitLimits.Thread(a.Thread!.PitchMm) with { EngagementMm = contact.Limits?.EngagementMm } };
        }

        // What a pipe is welded to on its path has to be open where the pipe is, and as wide.
        void Bores(AssemblyContactSource contact, string name, Port a, Port b)
        {
            if (new[] { (Pipe: a, Other: b), (Pipe: b, Other: a) }.Where(s => Wall(s.Pipe.Owner) is > 0).FirstOrDefault(s => Wall(s.Other.Owner) is null) is not { Pipe: { } pipe, Other: { } other }) return;
            if (Openings(pipe).MaxBy(o => o.Radius) is not { Radius: > 0 } inside) return;
            var there = Openings(other).Where(o => (o.Center - inside.Center).Length < 1e-3).Select(o => o.Radius).ToArray(); var wall = Wall(pipe.Owner)!.Value;
            if (there.Length == 0)
                Error("bore-closed", FormattableString.Invariant($"'{other.Path}' has no opening where '{pipe.Path}' is welded to it, so nothing can flow from one to the other. The pipe has a bore of {2 * inside.Radius:0.##} mm."), contact.SourceSpan);
            else if (there.MinBy(r => Math.Abs(r - inside.Radius)) is var near && Math.Abs(near - inside.Radius) > wall / 2)
                Error("bore-step", FormattableString.Invariant($"'{other.Path}' opens with {2 * near:0.##} mm where '{pipe.Path}' has a bore of {2 * inside.Radius:0.##} mm. That is a step of {Math.Abs(near - inside.Radius):0.##} mm, more than half of the pipe's {wall:0.##} mm wall. Give it the bore of the pipe there, or put a reducer between."), contact.SourceSpan);

            static double? Wall(AssemblyInstanceIr o) => o.Member?.WallMm ?? o.Fitting?.WallMm ?? (o.Bent is { WallMm: > 0 } tube ? tube.WallMm : null);
            // Whole circles that bound the flat faces of a port from inside.
            IEnumerable<(Aetheris.Kernel.Core.Math.Point3D Center, double Radius)> Openings(Port port)
            {
                var body = geometry.InstanceBodies[port.Owner.StableId];
                foreach (var id in port.Faces)
                {
                    var loops = body.Topology.GetFace(new(id)).LoopIds.Select(l => body.Topology.GetLoop(l).CoedgeIds.Select(c => body.GetEdgeCurve(body.Topology.GetCoedge(c).EdgeId).Circle3).ToArray()).Where(l => l.Length > 0 && l.All(c => c is not null)).Select(l => l[0]!.Value).ToArray();
                    if (loops.Length == 0) continue;
                    var outer = loops.Length == body.Topology.GetFace(new(id)).LoopIds.Count ? loops.Max(c => c.Radius) : double.PositiveInfinity;
                    foreach (var circle in loops.Where(c => c.Radius < outer)) yield return (circle.Center, circle.Radius);
                }
            }
        }

        void Set(AssemblyContactSource contact, string name, IReadOnlyList<Port> a, IReadOnlyList<Port> b)
        {
            var found = new List<AssemblyContactIr>(); var used = new HashSet<string>(StringComparer.Ordinal);
            var nearest = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var x in a)
                foreach (var y in b)
                {
                    if (x.Owner.StableId == y.Owner.StableId) continue;
                    var measured = surfaces.Measure(contact.Kind, contact.ClearanceMm, x.Owner, x.Faces, y.Owner, y.Faces, contact.Limits is not null || contact.Kind == AssemblyContactKind.Threaded);
                    if (measured.Pairs.Count == 0)
                    {
                        // A wrong clearance or surface says more than the many pairs that are simply apart.
                        if (measured.Code != "not-touching") foreach (var p in new[] { x.Path, y.Path }) nearest.TryAdd(p, $"with '{(p == x.Path ? y : x).Path}': {measured.Reason}");
                        continue;
                    }
                    if (Moving(contact, name, x, y) is null) return;
                    if (Threads(contact, name, x, y) is not { } known) return;
                    used.Add(x.Path); used.Add(y.Path);
                    found.Add(Contact(known, $"{name}[{Short(x)}, {Short(y)}]", x, y, measured.Pairs, null));
                }
            if (posed && contact.Kind == AssemblyContactKind.Seated) { result.AddRange(found); return; }
            var unused = a.Concat(b).Where(p => !used.Contains(p.Path)).ToArray();
            var pairs = found.Count == 0 ? "" : " Touching pairs: " + string.Join("; ", found.Select(c => $"{c.APort} on {c.BPort}")) + ".";
            var alone = unused.Length == 0 ? "" : " In no pair: " + string.Join("; ", unused.Select(p => p.Path + (nearest.TryGetValue(p.Path, out var why) ? $" ({why.TrimEnd('.')})" : ""))) + ".";
            if (found.Count != contact.Count) Error("count-mismatch", $"Contact '{name}' states {contact.Count} pairs; {found.Count} touch.{pairs}{alone}", contact.SourceSpan);
            else if (unused.Length > 0) Error("member-unused", $"Contact '{name}' lists Regions that touch nothing on the other side.{alone}", contact.SourceSpan);
            else result.AddRange(found);
        }

        // Whether a moving joint lies between the parts; null after rejecting a contact that would stop it.
        bool? Moving(AssemblyContactSource contact, string name, Port a, Port b)
        {
            var moving = rigid[a.Owner.StableId] != rigid[b.Owner.StableId];
            if (!moving || contact.Kind is not (AssemblyContactKind.Fused or AssemblyContactKind.Pressed or AssemblyContactKind.Threaded or AssemblyContactKind.Welded)) return moving;
            Error("moving", $"Contact '{name}' is {contact.Kind}, which holds its parts together, but a joint lets '{a.Path}' and '{b.Path}' move against each other.", contact.SourceSpan);
            return null;
        }

        AssemblyWeldEvidence Weld(AssemblyContactSource contact, AssemblyWeldSource weld, string name, Port a, Port b, IReadOnlyList<AssemblyContactFacePair> pairs)
        {
            double Area(Port port, IEnumerable<int> faces) => faces.Distinct().Sum(f => surfaces.Place(port.Owner, f)!.Triangles.Sum(t => (t.B - t.A).Cross(t.C - t.A).Length / 2));
            if (weld.Cut == AssemblyEndCutKind.Miter)
            {
                // The cuts lie in one plane by construction; the outlines agree only if the sections do, turned alike.
                double met = pairs.Sum(p => p.AreaMm2), least = met / Math.Max(Area(a, pairs.Select(p => p.AFace)), Area(b, pairs.Select(p => p.BFace)));
                var round = new[] { a, b }.Any(p => geometry.InstanceBodies[p.Owner.StableId].Topology.Faces.Any(f => surfaces.Place(p.Owner, f.Id.Value) is not { IsPlane: true }));
                if (least < (round ? 0.99 : 1 - 1e-6))
                    Error("miter-mismatch", FormattableString.Invariant($"Contact '{name}' is a miter, and only {100 * least:0.#}% of the larger cut face of '{a.Path}' and '{b.Path}' meets the other. Give both the same section and turn them alike: an up square to both lines does that."), contact.SourceSpan);
            }
            double? Wall(AssemblyInstanceIr o) => o.Member?.WallMm ?? o.Fitting?.WallMm ?? (o.Bent is { WallMm: > 0 } tube ? tube.WallMm : null);
            double? Round(AssemblyInstanceIr o) => (o.Fitting?.DiameterMm ?? o.Bent?.DiameterMm) * Math.PI;
            double? wall = new[] { Wall(a.Owner), Wall(b.Owner) }.Min();
            if (weld.SizeMm is { } leg && wall is { } thin && leg > thin + 1e-9)
                Error("weld-size", FormattableString.Invariant($"Contact '{name}' has a {leg:0.###} mm fillet on a wall {thin:0.###} mm thick. A fillet is no larger than the thinnest wall that it joins."), contact.SourceSpan);
            // A butt or a cope is welded round the end that was trimmed, a miter round either.
            double? around = contact.AEnd is "Start" or "End" && a.Owner.Member is { } first && weld.Cut is not (AssemblyEndCutKind.Butt or AssemblyEndCutKind.Cope) | (contact.AEnd == "Start" ? first.Start : first.End) is { Cut: AssemblyEndCutKind.Butt or AssemblyEndCutKind.Cope }
                ? contact.AEnd == "Start" ? first.AroundStartMm : first.AroundEndMm
                : contact.BEnd is "Start" or "End" && b.Owner.Member is { } second ? contact.BEnd == "Start" ? second.AroundStartMm : second.AroundEndMm : null;
            around ??= contact.AEnd is "Start" or "End" ? Round(a.Owner) : null; around ??= contact.BEnd is "Start" or "End" ? Round(b.Owner) : null;
            return new(weld.Cut, weld.Kind, weld.SizeMm, around, wall);
        }

        string Short(Port port) => string.Join(".", port.Path.Split('.').Skip(1));

        AssemblyContactIr Contact(AssemblyContactSource source, string name, Port a, Port b, IReadOnlyList<AssemblyContactFacePair> pairs, string? note)
        {
            double? gap = pairs.Count == 0 ? null : pairs.MaxBy(p => Math.Abs(p.GapMm))!.GapMm;
            return new("contact:" + name, name, source.Name, source.Kind, a.Owner.StableId, a.Path, b.Owner.StableId, b.Path,
                gap is null ? AssemblyContactStatus.Open : AssemblyContactGeometry.Status(gap.Value), gap, pairs.Sum(p => p.AreaMm2), pairs, source.SourceSpan)
            { Mate = source.Mate is null ? null : name, Note = note, Fit = source.Limits is { } limits && pairs.Count > 0 ? Fit(source, name, limits, a, b, pairs) : null };
        }

        AssemblyFitEvidence? Fit(AssemblyContactSource source, string name, AssemblyFitLimits limits, Port a, Port b, IReadOnlyList<AssemblyContactFacePair> pairs)
        {
            var contract = source.Contract is null ? $"Contact '{name}'" : $"Mate '{name}': Interface '{source.Contract}'";
            AssemblyFitEvidence? evidence = null;
            foreach (var pair in pairs)
            {
                var (pin, bore, pinFace, boreFace) = surfaces.Place(a.Owner, pair.AFace)!.IsBore ? (b, a, pair.BFace, pair.AFace) : (a, b, pair.AFace, pair.BFace);
                var shaft = 2 * surfaces.Place(pin.Owner, pinFace)!.Surface.Cylinder!.Value.Radius; var hole = 2 * surfaces.Place(bore.Owner, boreFace)!.Surface.Cylinder!.Value.Radius;
                // The length of a full ring with the same area, so a cross hole or a slot shortens it.
                var engaged = pairs.Sum(p => p.AreaMm2) / (Math.PI * Math.Min(shaft, hole));
                var sign = limits.Rule == AssemblyFitRule.Clearance ? -1 : 1; var word = limits.Rule == AssemblyFitRule.Clearance ? "clearance" : limits.Rule == AssemblyFitRule.Thread ? "thread overlap" : "interference";
                double nominal = Clean(sign * (shaft - hole)), low = nominal, high = nominal; string? sizes = null;
                if (limits.Rule != AssemblyFitRule.Thread)
                {
                    var onPin = tolerances.Diameter(pin.Owner.DefinitionIdentity, pinFace); var onBore = tolerances.Diameter(bore.Owner.DefinitionIdentity, boreFace);
                    if (onPin is null || onBore is null)
                    {
                        var missing = onPin is null ? pin : bore;
                        Error("tolerance-missing", $"{contract} needs both diameters toleranced, and '{missing.Path}' (Ø{N(onPin is null ? shaft : hole)}) has no tolerance. A nominal size alone does not say whether the parts will fit. "
                            + "In that part's Pmi, write Dimension Name { target: ItsRegion; tolerance: PlusMinus(0.004mm, 0.004mm) }.", source.SourceSpan);
                        return null;
                    }
                    var loose = shaft - onPin.Value.Minus - hole - onBore.Value.Plus; var tight = shaft + onPin.Value.Plus - hole + onBore.Value.Minus;
                    (low, high) = sign > 0 ? (Clean(loose), Clean(tight)) : (Clean(-tight), Clean(-loose));
                    sizes = $"pin Ø{N(shaft)} +{N(onPin.Value.Plus)} −{N(onPin.Value.Minus)}, bore Ø{N(hole)} +{N(onBore.Value.Plus)} −{N(onBore.Value.Minus)}";
                }
                evidence = new(limits, nominal, low, high, engaged, shaft, hole);
                const double noise = 1e-9;
                if (low < limits.MinimumMm - noise || high > limits.MaximumMm + noise)
                {
                    Error("fit-out-of-range", limits.Rule == AssemblyFitRule.Thread
                        ? $"{contract} is a thread of {N(limits.PitchMm!.Value)} mm pitch, whose tap drill leaves an overlap of {N(limits.MinimumMm)} to {N(limits.MaximumMm)} mm on diameter; '{pin.Path}' (Ø{N(shaft)}) in '{bore.Path}' (Ø{N(hole)}) has {N(nominal)}. "
                            + $"Drill Ø{N(shaft - limits.MaximumMm)} to Ø{N(shaft - limits.MinimumMm)}."
                        : $"{contract} allows {N(limits.MinimumMm)} to {N(limits.MaximumMm)} mm of {word} on diameter; at the tolerance limits '{pin.Path}' in '{bore.Path}' has {N(low)} to {N(high)} ({sizes}).", source.SourceSpan);
                    return evidence with { Failure = "fit-out-of-range" };
                }
                if (limits.EngagementMm is { } least && engaged < least - 1e-3)
                { Error("engagement-short", $"{contract} needs {N(least)} mm of engagement; '{pin.Path}' is {N(engaged)} mm in '{bore.Path}'.", source.SourceSpan); return evidence with { Failure = "engagement-short" }; }
            }
            return evidence;

            static double Clean(double value) => Math.Round(value, 9) + 0.0;
            static string N(double value) => value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Occurrences with no moving joint between them share a group.</summary>
    internal static IReadOnlyDictionary<string, string> RigidGroups(AssemblyIr ir)
    {
        var parents = ir.Instances.ToDictionary(i => i.StableId, i => i.ParentStableId, StringComparer.Ordinal);
        var drivers = (ir.Joints ?? []).Concat(ir.FrameDependencies).GroupBy(j => j.ChildOccurrenceId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string Group(string id)
        {
            if (result.TryGetValue(id, out var known)) return known;
            return result[id] = drivers.TryGetValue(id, out var joint) ? joint.DegreesOfFreedom > 0 ? id : Group(joint.ParentOccurrenceId)
                : parents[id] is { } parent ? Group(parent) : id;
        }
        foreach (var id in parents.Keys) Group(id);
        return result;
    }
}
