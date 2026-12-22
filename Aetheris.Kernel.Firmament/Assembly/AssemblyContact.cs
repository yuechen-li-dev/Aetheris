using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>How two surfaces meet. This is a fact about the product, never a joint and never an analysis assumption.</summary>
public enum AssemblyContactKind { Seated, Pressed, Journal, Guide, Fused }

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
}

public sealed record AssemblyContactFacePair(int AFace, int BFace, double GapMm, double AreaMm2);

/// <summary>An authored contact, in the scope of the Assembly or Subassembly that declares it.</summary>
internal sealed record AssemblyContactSource(string Name, AssemblyContactKind Kind, IReadOnlyList<string> A, IReadOnlyList<string> B,
    int? Count, double? ClearanceMm, string? Mate, SemanticSourceSpan? SourceSpan)
{
    internal bool IsSet => Count is not null;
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
        string file, IReadOnlyDictionary<string, string> patternNames, Func<FirmamentV2SourceSpan, SemanticSourceSpan?> map, List<AssemblyDiagnostic> diagnostics)
    {
        var none = new Dictionary<string, IReadOnlyList<AssemblyContactSource>>(StringComparer.Ordinal);
        if (!source.Contains("ontact", StringComparison.Ordinal)) return none;
        var found = new List<(string Owner, AssemblyContactSource Contact)>();
        var chars = source.ToCharArray();
        void Error(string code, string message, FirmamentV2SourceSpan span) => diagnostics.Add(AssemblyInterfaceSyntax.Diagnostic(Prefix + code, message, file, span));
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
            var fields = Fields(name, declaration.Body, ["A", "B", "Kind", "Count", "Clearance"]);
            if (fields is null) return null;
            var kind = Kind(name, fields.GetValueOrDefault("Kind")?.Value, fields.GetValueOrDefault("Kind")?.Span ?? declaration.Span);
            var a = Ports(name, "a", fields.GetValueOrDefault("A"), declaration.Span, out var listA);
            var b = Ports(name, "b", fields.GetValueOrDefault("B"), declaration.Span, out var listB);
            if (kind is null || a is null || b is null) return null;
            int? count = null;
            if (fields.TryGetValue("Count", out var authored))
            {
                if (FirmamentNumericEvaluation.TryEvaluate(authored.Value, out var value) && value.Unit.Length == 0 && value.Number is >= 1 and <= 100000 && value.Number == Math.Floor(value.Number))
                    count = (int)value.Number;
                else { Error("count-invalid", $"Contact '{name}' needs a whole count of 1 or more.", authored.Span); return null; }
            }
            if ((listA || listB) && count is null)
            { Error("count-required", $"Contact '{name}' lists several Regions, so it must state how many pairs touch, as count: N.", declaration.Span); return null; }
            if (count is not null && !listA && !listB)
            { Error("count-invalid", $"Contact '{name}' names one pair; count belongs to the form that lists several Regions.", authored!.Span); return null; }
            if (a.Concat(b).GroupBy(p => p, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } repeated)
            { Error("port-repeated", $"Contact '{name}' names '{repeated.Key}' twice.", declaration.Span); return null; }
            return Clearance(name, kind.Value, fields, out var clearance)
                ? new(patternNames.GetValueOrDefault(name, name), kind.Value, a, b, count, clearance, null, map(declaration.Span)) : null;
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
            var fields = Fields(name, value.Body, ["A", "B", "Clearance"]);
            var kind = Kind(name, kindName, kindName.Span);
            if (fields is null || kind is null) return null;
            var a = Ports(name, "a", fields.GetValueOrDefault("A"), field.Span, out var listA);
            var b = Ports(name, "b", fields.GetValueOrDefault("B"), field.Span, out var listB);
            if (a is null || b is null) return null;
            if (listA || listB) { Error("malformed", $"contact on '{name}' names one Region on each side; use Interface<Contact> for several.", field.Span); return null; }
            return Clearance(name, kind.Value, fields, out var clearance)
                ? new(patternNames.GetValueOrDefault(name, name), kind.Value, a, b, null, clearance, name, map(field.Span) ?? map(joint.Span)) : null;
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

        bool Clearance(string name, AssemblyContactKind kind, Dictionary<string, FieldSyntax> fields, out double? clearance)
        {
            clearance = null;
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
        if (source.Contacts.Count == 0) return [];
        var result = new List<AssemblyContactSource>();
        foreach (var duplicate in source.Contacts.GroupBy(c => c.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
            Error("name-duplicate", $"Contact '{duplicate.Key}' is declared more than once.", duplicate.Last());
        foreach (var contact in source.Contacts)
        {
            var valid = true;
            foreach (var path in contact.A.Concat(contact.B))
            {
                if (!AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(path), instances, out var port))
                { Error("port-unresolved", $"Contact '{contact.Name}' cannot reach '{path}'. A part's Region must be exposed, and a Subassembly must expose it again.", contact); valid = false; }
                else if (!port!.Value.Capabilities.Supports<BoundaryRegionCapability>())
                { Error("port-not-region", $"Contact '{contact.Name}' needs surfaces; '{path}' is a {port.Value.Type}. Expose a Region of the part.", contact); valid = false; }
            }
            if (!valid) continue;
            var checkedContact = contact;
            if (contact.Mate is { } mateName)
            {
                // Missing: the Mate itself already failed to bind, and says so.
                if (mates.FirstOrDefault(m => m.Name == mateName) is not { } mate) continue;
                var definition = interfaces.Values.Single(i => i.StableId == mate.InterfaceStableId);
                AssemblyContactKind[] admitted = definition.Family switch
                {
                    MechanicalInterfaceFamily.Fixed => [AssemblyContactKind.Seated, AssemblyContactKind.Pressed, AssemblyContactKind.Fused],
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
                    && definition.Fit is { } fit && fits.FirstOrDefault(f => f.MateStableId == mate.StableId) is { Unit: "mm" } fitted)
                    // A Fit's clearance is between diameters unless it is stated per side.
                    checkedContact = contact with { ClearanceMm = fit.ClearanceScale == 1 ? fitted.NominalClearance / 2 : fitted.NominalClearance };
            }
            result.Add(checkedContact);
        }
        return result;
        void Error(string code, string message, AssemblyContactSource at) => diagnostics.Add(new(Prefix + code, message) { SourceSpan = at.SourceSpan });
    }

    private sealed record Port(string Path, AssemblyInstanceIr Owner, IReadOnlyList<int> Faces);

    /// <summary>Every contact of the root and of each reused definition's occurrences, measured on the placed bodies.</summary>
    internal static IReadOnlyList<AssemblyContactIr> Measure(AssemblyIr ir, AssemblyExecutedGeometry geometry, List<AssemblyDiagnostic> diagnostics)
    {
        var definitions = (ir.AssemblyDefinitions ?? []).Where(d => d.LocalContacts.Count > 0).ToDictionary(d => d.SpecializationIdentity, StringComparer.Ordinal);
        if (ir.ContactSources.Count == 0 && definitions.Count == 0) return [];
        var surfaces = new AssemblyContactGeometry(ir, geometry);
        var rigid = RigidGroups(ir);
        var result = new List<AssemblyContactIr>();
        var root = ir.Instances.Single(i => i.ParentStableId is null);
        Scope(root, ir.ContactSources, root.Path.Segments[0]);
        foreach (var instance in ir.Instances.Where(i => i.IsEncapsulatedDefinition && i.ParentStableId is not null))
            if (definitions.TryGetValue(instance.DefinitionIdentity, out var definition))
                Scope(instance, definition.LocalContacts, definition.LocalInstances.Single(i => i.ParentStableId is null).Path.Segments[0]);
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
                var a = contact.A.Select(Resolve).ToArray(); var b = contact.B.Select(Resolve).ToArray();
                // Unbound: the part already reported why its Region has no faces.
                if (a.Concat(b).Any(p => p is null))
                {
                    if (diagnostics.All(d => d.Severity != AssemblyDiagnosticSeverity.Error))
                        Error("port-unbound", $"Contact '{name}': '{contact.A.Concat(contact.B).Zip(a.Concat(b)).First(p => p.Second is null).First}' has no faces on a body.", contact.SourceSpan);
                    continue;
                }
                if (contact.IsSet) Set(contact, name, a!, b!); else Single(contact, name, a[0]!, b[0]!);
            }

            Port? Resolve(string path)
            {
                var segments = path.Split('.');
                var world = new AssemblyPath([.. scope.Path.Segments, .. segments[0] == localRoot ? segments[1..] : segments]);
                if (!AssemblyM0Compiler.TryResolve(world, visible, out var reference)) return null;
                var owner = visible.Where(i => world.Segments.Take(i.Path.Segments.Count).SequenceEqual(i.Path.Segments)).MaxBy(i => i.Path.Segments.Count)!;
                var value = reference!.Value;
                var aliases = new HashSet<string>(StringComparer.Ordinal);
                while (value.TryBinding<AssemblyExposedSemanticBinding>(out var alias) && aliases.Add(value.StableIdentity))
                    (owner, value) = AssemblyWorldQuery.ExposedTarget(ir.Instances, owner, alias!);
                return value.TryBinding<ExactBrepRegionBinding>(out var region) && geometry.InstanceBodies.ContainsKey(owner.StableId)
                    ? new(world.ToString(), owner, region!.Faces.Select(f => f.Value).ToArray()) : null;
            }
        }

        void Single(AssemblyContactSource contact, string name, Port a, Port b)
        {
            if (a.Owner.StableId == b.Owner.StableId) { Error("same-part", $"Contact '{name}' names two Regions of the same part '{a.Owner.Path}'.", contact.SourceSpan); return; }
            var moving = Moving(contact, name, a, b); if (moving is null) return;
            var measured = surfaces.Measure(contact.Kind, contact.ClearanceMm, a.Owner, a.Faces, b.Owner, b.Faces);
            if (measured.Pairs.Count > 0) { result.Add(Contact(contact, name, a, b, measured.Pairs, null)); return; }
            // A seat can open with the mechanism. That is a fact about this configuration, not a mistake.
            if (moving.Value && contact.Kind == AssemblyContactKind.Seated && measured.Movable)
            { result.Add(Contact(contact, name, a, b, [], measured.Reason)); return; }
            Error(measured.Code!, $"Contact '{name}' is {contact.Kind}: '{a.Path}' and '{b.Path}' {measured.Reason}", contact.SourceSpan);
        }

        void Set(AssemblyContactSource contact, string name, IReadOnlyList<Port> a, IReadOnlyList<Port> b)
        {
            var found = new List<AssemblyContactIr>(); var used = new HashSet<string>(StringComparer.Ordinal);
            var nearest = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var x in a)
                foreach (var y in b)
                {
                    if (x.Owner.StableId == y.Owner.StableId) continue;
                    var measured = surfaces.Measure(contact.Kind, contact.ClearanceMm, x.Owner, x.Faces, y.Owner, y.Faces);
                    if (measured.Pairs.Count == 0)
                    {
                        // A wrong clearance or surface says more than the many pairs that are simply apart.
                        if (measured.Code != "not-touching") foreach (var p in new[] { x.Path, y.Path }) nearest.TryAdd(p, $"with '{(p == x.Path ? y : x).Path}': {measured.Reason}");
                        continue;
                    }
                    if (Moving(contact, name, x, y) is null) return;
                    used.Add(x.Path); used.Add(y.Path);
                    found.Add(Contact(contact, $"{name}[{Short(x)}, {Short(y)}]", x, y, measured.Pairs, null));
                }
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
            if (!moving || contact.Kind is not (AssemblyContactKind.Fused or AssemblyContactKind.Pressed)) return moving;
            Error("moving", $"Contact '{name}' is {contact.Kind}, which holds its parts together, but a joint lets '{a.Path}' and '{b.Path}' move against each other.", contact.SourceSpan);
            return null;
        }

        string Short(Port port) => string.Join(".", port.Path.Split('.').Skip(1));

        AssemblyContactIr Contact(AssemblyContactSource source, string name, Port a, Port b, IReadOnlyList<AssemblyContactFacePair> pairs, string? note)
        {
            double? gap = pairs.Count == 0 ? null : pairs.MaxBy(p => Math.Abs(p.GapMm))!.GapMm;
            return new("contact:" + name, name, source.Name, source.Kind, a.Owner.StableId, a.Path, b.Owner.StableId, b.Path,
                gap is null ? AssemblyContactStatus.Open : AssemblyContactGeometry.Status(gap.Value), gap, pairs.Sum(p => p.AreaMm2), pairs, source.SourceSpan)
            { Mate = source.Mate is null ? null : name, Note = note };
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
