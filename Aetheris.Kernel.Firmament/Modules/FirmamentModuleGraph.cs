using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Modules;

public sealed record FirmamentInventoryBinding(string Name, string Kind, string SourceFile, string Export,
    string DefinitionIdentity, SemanticSourceSpan SourceSpan)
{
    public string? MetadataType { get; init; }
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
    public bool GeometryOnly { get; init; }
}

/// <summary>Per-compilation dependency and export authority. Inventories bind module
/// references, never inject imported declarations into the caller. Legacy includes
/// retain their existing declaration composition through an explicitly mapped projection.</summary>
[FirmamentConstruct("Inventory", "Inventory", Context = "Document", Entry = "Inventory Record Components { }",
    Description = "Compile-time catalog of typed Part, Subassembly, Assembly and Scene module references.")]
internal sealed partial class FirmamentModuleGraph
{
    internal sealed class Module(string path, string text, DocumentSyntax syntax)
    {
        internal string Path { get; } = path;
        internal bool Generated { get; set; }
        internal string Text { get; } = text;
        internal DocumentSyntax Syntax { get; } = syntax;
        internal List<Module> Includes { get; } = [];
        internal List<Edit> Edits { get; } = [];
        /// <summary>Structs that a unit of this module made from its own, by name: a member with its ends cut.</summary>
        /// <summary>The text of the file, without what its libraries add.</summary>
        internal string Authored { get; init; } = text;
        internal SortedDictionary<string, string> Added { get; } = new(StringComparer.Ordinal);
    }
    internal sealed record Reference(string Identity, string Kind, string Path, Module? Module,
        DeclarationSyntax? Export, string Definition, SemanticSourceSpan Origin)
    {
        internal BrepBody? ImportedBody { get; init; }
        internal bool GeometryOnly { get; init; }
        internal IReadOnlyList<SemanticValue> DeclaredPorts { get; init; } = [];
        internal StatedLayout? Layout { get; init; }
        internal SemanticSourceSpan DeclarationOrigin { get; init; } = Export is null ? Origin : new(Path,Export.Span.Start,Export.Span.Length);
    }
    internal sealed record Edit(FirmamentV2SourceSpan Span, string Text);
    internal sealed record Segment(int Start, int Length, SemanticSourceSpan Origin, bool Exact);
    internal sealed record Projection(string Text, IReadOnlyList<Segment> Segments, string SourceIdentity)
    {
        /// <summary>The text as authored, when lengths in it had to be written in mm. The segments are places in it.</summary>
        internal string? AuthoredText { get; init; }
        /// <summary>The same projection with its lengths in mm.</summary>
        internal Projection InMillimetres() => FirmamentSourceLowering.Canonical(Text) is var text && ReferenceEquals(text, Text)
            ? this : this with { Text = text, AuthoredText = Text };
        /// <summary>One document as its own projection, or null when it is already in mm.</summary>
        internal static Projection? OfDocument(string text, string identity) =>
            new Projection(text, [new(0, text.Length, new(identity, 0, text.Length), true)], identity).InMillimetres() is { AuthoredText: not null } projection ? projection : null;
        internal SemanticSourceSpan? Original(FirmamentV2SourceSpan span) => Place(AuthoredText is null ? span : FirmamentSourceLowering.Authored(AuthoredText, span));
        private SemanticSourceSpan? Place(FirmamentV2SourceSpan span) => Segments
            .Where(s => span.Start >= s.Start && span.Start + span.Length <= s.Start + s.Length)
            .OrderBy(s => s.Length).Select(s => s.Exact
                ? new SemanticSourceSpan(s.Origin.Source, s.Origin.Start + span.Start - s.Start, span.Length) : s.Origin).FirstOrDefault();
        // A unit's own errors already name authored text. Where the unit lies in the same file, they must not be mapped again.
        private const string Final = "\0authored";
        internal static AssemblyDiagnostic Authored(AssemblyDiagnostic diagnostic) => diagnostic.SourceSpan is not { } span ? diagnostic
            : diagnostic with { SourceSpan = span with { Source = span.Source + Final } };
        internal AssemblyDiagnostic Map(AssemblyDiagnostic diagnostic) => diagnostic.SourceSpan is { } known && known.Source.EndsWith(Final, StringComparison.Ordinal)
            ? diagnostic with { SourceSpan = known with { Source = known.Source[..^Final.Length] } } : diagnostic.SourceSpan is { Length: > 0 } span && span.Source == SourceIdentity
            && Original(new(span.Start, span.Length)) is { } original ? diagnostic with { SourceSpan = original } : diagnostic;
    }
    private sealed class Scope(Scope? parent)
    {
        internal readonly Dictionary<string, Dictionary<string, Reference>> Inventories = new(StringComparer.Ordinal);
        internal readonly HashSet<string> Values = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, Reference> Direct = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, PartFamily> Families = new(StringComparer.Ordinal);
        internal readonly HashSet<string> TemplateParameters = new(StringComparer.Ordinal);
        internal bool IsTemplateParameter(string name) => TemplateParameters.Contains(name) || !Values.Contains(name) && parent?.IsTemplateParameter(name) == true;
        internal PartFamily? ResolveFamily(string name) => Families.GetValueOrDefault(name) ?? (Values.Contains(name) ? null : parent?.ResolveFamily(name));
        internal Reference? ResolveDirect(string name) => Direct.GetValueOrDefault(name) ?? (Values.Contains(name) ? null : parent?.ResolveDirect(name));
        internal Dictionary<string, Reference>? Resolve(string name) => Inventories.GetValueOrDefault(name)
            ?? (Values.Contains(name) ? null : parent?.Resolve(name));
    }
    private readonly Dictionary<string, Module> modules;
    private readonly Dictionary<string, Reference> references = new(StringComparer.Ordinal);
    private readonly List<string> active = [];
    private readonly Dictionary<string, string> assets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> assetHashes = new(StringComparer.Ordinal);
    internal string Asset(string path)
    {
        if (assets.TryGetValue(path, out var text)) return text;
        if (Project is not null)
        {
            if (!Project.TryResolve(path, out text!)) throw new FileNotFoundException("Missing snapshot asset: " + path);
        }
        else
        {
            var bytes = File.ReadAllBytes(path);
            assetHashes[path] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
            text = reader.ReadToEnd();
        }
        assetHashes.TryAdd(path, FirmamentDependencyLock.HashText(text));
        return assets[path] = text;
    }
    private readonly string allowedRoot;
    private readonly string identityRoot;
    internal FirmamentProjectSnapshot? Project { get; }
    internal List<AssemblyDiagnostic> Diagnostics { get; } = [];
    internal Module Root { get; private set; } = null!;
    internal bool HasModuleBindings => references.Count > 0;
    internal List<FirmamentInventoryBinding> InventoryBindings { get; } = [];
    internal IReadOnlyList<AssemblySourceDependencyIr> Dependencies => modules.Values.Where(m => !m.Generated).Select(m =>
        new AssemblySourceDependencyIr(m.Path, Hash(m.Authored), ReferenceEquals(m, Root))).Concat(references.Values
            .Where(r => r.Module is null).Select(r => new AssemblySourceDependencyIr(r.Path, AssetHash(r.Path), false)))
        .Concat(assets.Select(a => new AssemblySourceDependencyIr(a.Key, assetHashes[a.Key], false))).DistinctBy(d => d.Path).ToArray();

    internal string AssetHash(string path) { Asset(path); return assetHashes[path]; }
    private FirmamentModuleGraph(string root, FirmamentProjectSnapshot? project)
    {
        Project = project;
        allowedRoot = project is null ? (!root.StartsWith('<') ? AssemblyM0Parser.FindAllowedSourceRoot(Path.GetFullPath(root)) : "") : "";
        identityRoot = project is null ? (!root.StartsWith('<') ? Path.GetDirectoryName(Path.GetFullPath(root))! : "")
            : (root.Contains('/') ? root[..root.LastIndexOf('/')] : "");
        modules = new(project is null ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }
    internal static FirmamentModuleGraph Load(string text, string identity, FirmamentProjectSnapshot? project = null, bool validateLock = true, bool hasRootIdentity = true,
        IReadOnlyList<FirmamentCadAsset>? exchanges = null)
    {
        var graph = new FirmamentModuleGraph(identity, project) { exchanges = exchanges ?? [] };
        graph.ReadLock();
        graph.Root = graph.Read(identity, text, null)!;
        if (validateLock && graph.Diagnostics.Count == 0) { graph.checkedLock = true; graph.rootIsKnown = hasRootIdentity; graph.CheckLock(hasRootIdentity); }
        return graph;
    }
    internal static bool HasImports(string source) => FirmamentLanguageAnalysisService.Lex(source)
        .Any(t => t.Shape == "identifier" && (t.Text.Equals("Inventory", StringComparison.OrdinalIgnoreCase) || t.Text is "Include" or "include" or "Declare"))
        // A Template Subassembly is expanded by the graph, wherever it is declared.
        || source.Contains("Subassembly", StringComparison.Ordinal) && source.Contains("Template", StringComparison.Ordinal)
        // What a part says it is laid out like is checked by the graph.
        || StatesLayout(source) || StandardSectionLibrary.HasUnits(source);
    internal bool TryReference(string identity, out Reference reference) => references.TryGetValue(Base(identity), out reference!) || TryMember(identity, out reference!);
    private static string Base(string identity) => identity.Contains('<') ? identity[..identity.IndexOf('<')].Trim() : identity.Trim();
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private Module? Read(string path, string? supplied, SemanticSourceSpan? use, bool include = false)
    {
        var cycleAt=active.FindIndex(p => modules.Comparer.Equals(p,path));
        if (cycleAt >= 0)
        {
            var chain=active.Skip(cycleAt).Append(path);
            if (include && Project is null) chain=chain.Select(p => Path.GetFileName(p));
            Error(include ? "assembly-include-cycle" : "firmament-module-cycle", "Module dependency cycle: " + string.Join(" -> ",chain),use);
            return null;
        }
        if (modules.TryGetValue(path, out var existing)) return existing;
        if (active.Count >= 64 || modules.Count >= 1024)
        { Error("firmament-module-limit", "A project supports at most 64 dependency levels and 1024 source modules.", use); return null; }
        string text;
        if (supplied is not null) text = supplied;
        else if (Project is not null && Project.TryResolve(path, out var document)) text = document;
        else if (Project is null && File.Exists(path)) text = File.ReadAllText(path);
        else { Error("assembly-include-file-not-found", $"Module '{path}' was not found.", use); return null; }
        // What a library declares is declared in the module that uses it. An included file is read together with the one that includes it.
        var authored = text; if (!include) text = StandardSectionLibrary.Resolve(text);
        var folder = path.LastIndexOfAny(['/', '\\']) is >= 0 and var cut ? path[..(cut + 1)] : "";
        if (FirmamentV2.DxfProfiles.Expand(text, file => Project is not null ? Project.TryResolve(folder + file, out var beside) ? beside : null : FirmamentV2.DxfProfiles.FromDisk(folder + file)) is { } drawn)
        {
            foreach (var problem in drawn.Problems) Diagnostics.Add(new AssemblyDiagnostic(FirmamentV2.DxfProfiles.Code, problem.Message) { SourceSpan = new(path, problem.At.Start, problem.At.Length) });
            text = drawn.Source;
        }
        var parsed = FirmamentSyntaxParser.Parse(text, path);
        // A Mold reads the part beside it and adds nothing to it. Whoever uses the part has no use for its tool.
        if (active.Count > 0 && parsed.Document.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Mold").ToArray() is { Length: > 0 } tools)
        {
            var kept = text.ToCharArray();
            foreach (var tool in tools)
                for (var i = tool.Span.Start; i < tool.Span.Start + tool.Span.Length; i++) if (kept[i] is not ('\r' or '\n')) kept[i] = ' ';
            parsed = FirmamentSyntaxParser.Parse(text = new(kept), path);
        }
        var module = new Module(path, text, parsed.Document) { Authored = authored }; modules.Add(path, module);
        if (!parsed.IsSuccess)
        {
            Diagnostics.AddRange(parsed.Diagnostics.Select(d => new AssemblyDiagnostic(d.Code, d.Message)
                { SourceSpan = d.SourceSpan is { } span ? new(path, span.Start, span.Length) : use }));
            return module;
        }
        active.Add(path);
        TakeLayouts(module);
        Bind(module, module.Syntax.Statements, new(null));
        active.RemoveAt(active.Count - 1);
        return module;
    }

    private void Bind(Module module, IReadOnlyList<StatementSyntax> statements, Scope scope)
    {
        foreach (var declaration in statements.OfType<DeclarationSyntax>().Where(d => !IsInventory(d) && d.Name is not null))
            scope.Values.Add(declaration.Name!.Text);
        foreach (var malformed in statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Inventory"
            || d.Modifiers.Any(m => m.Name.Text == "Inventory") && !IsInventory(d)))
            Error("firmament-inventory-header-invalid", "Inventory must qualify a Record: Inventory Record Name { ... }.", At(module, malformed.Span));
        foreach (var directive in statements.OfType<DirectiveSyntax>().Where(d => d.Kind == DirectiveKind.Include))
        {
            if (directive.Name is not null) continue;
            if (directive.Value is not LiteralSyntax { Kind: LiteralKind.String })
            { Error("firmament-module-include-invalid", "include requires a quoted Firmament locator.", At(module, directive.Span)); continue; }
            var locator = Locator(module,(LiteralSyntax)directive.Value);
            if (locator is null) continue;
            var childPath = Resolve(module, locator, "Firmament", At(module, directive.Span), include: true);
            if (childPath is not null && Read(childPath, null, At(module, directive.Span), include: true) is { } child) module.Includes.Add(child);
            module.Edits.Add(new(directive.Span, Blank(module.Text, directive.Span)));
        }
        var directIncludes = statements.OfType<DirectiveSyntax>().Where(d => d.Kind == DirectiveKind.Include && d.Name is not null).ToArray();
        var shortInventories = directIncludes.Select(d => new DeclarationSyntax(
            new(new("Record", d.Span), [], d.Span), new("__Include_" + d.Span.Start, d.Span),
            [new(new("Inventory", d.Span), [], d.Span)], [], null, null, [], null,
            new BlockSyntax([new FieldSyntax(d.Name!, d.Value, d.Span)], d.Span), false, d.Span));
        foreach (var inventory in statements.OfType<DeclarationSyntax>().Where(IsInventory).Concat(shortInventories))
        {
            if (inventory.Name is null || inventory.Body is null || inventory.HasParameterList || inventory.Occurrence
                || inventory.Annotation is not null || inventory.Initializer is not null || inventory.ResultType is not null
                || inventory.Clauses.Count > 0 || inventory.Modifiers.Count != 1 || inventory.Type.Span.Length != inventory.Type.Name.Span.Length
                || inventory.Modifiers[0].Span.Length != inventory.Modifiers[0].Name.Span.Length)
            { Error("firmament-inventory-header-invalid", "Use Inventory Record Name { member: Kind = Adapter(\"locator\").Export }.", At(module, inventory.Span)); continue; }
            var fields = new Dictionary<string, Reference>(StringComparer.Ordinal);
            if (!scope.Inventories.TryAdd(inventory.Name.Text, fields)
                || statements.OfType<DeclarationSyntax>().Any(d => !IsInventory(d) && d.Name?.Text == inventory.Name.Text))
                Error("firmament-inventory-duplicate-name", $"Inventory '{inventory.Name.Text}' conflicts with another declaration in this scope.", At(module, inventory.Name.Span));
            foreach (var statement in inventory.Body.Statements)
            {
                if (statement is not FieldSyntax { Value: TypedValueSyntax typed } field
                    || typed.Type is not ReferenceSyntax kind || kind.Name.Text is not ("Part" or "Subassembly" or "Assembly" or "Scene"))
                { Error("firmament-inventory-field-invalid", "Inventory members require an explicit Part, Subassembly, Assembly or Scene type and one resource binding.", At(module, statement.Span)); continue; }
                var origin = At(module, field.Span);
                var export = typed.Value is MemberSyntax member ? member.Member.Text : null;
                var value = typed.Value is MemberSyntax selected ? selected.Target : typed.Value;
                if (value is not CallSyntax { Target: ReferenceSyntax adapter } call || adapter.Name.Text is not ("Firmament" or "Step" or "Parasolid" or "Acis" or "ShapeManager")
                    || call.Arguments.Count is < 1 or > 3 || call.Arguments[0].Name is not null || call.Arguments.Any(a => a.Default is not null)
                    || call.Arguments.Skip(1).Any(a => a.Name?.Text is not ("metadata" or "geometryOnly"))
                    || call.Arguments.Skip(1).Select(a => a.Name!.Text).Distinct().Count() != call.Arguments.Count - 1
                    || call.Arguments[0].Value is not LiteralSyntax { Kind: LiteralKind.String })
                { Error("firmament-inventory-resource-invalid", "Use Firmament(\"locator\").Export or a Step, Parasolid, Acis or ShapeManager locator.", origin); continue; }
                if (adapter.Name.Text == "Firmament" && export is null || adapter.Name.Text == "Step" && (export is not null || kind.Name.Text is not ("Part" or "Assembly")))
                { Error("firmament-inventory-kind-mismatch", "Firmament requires a named export. Step supplies a Part or explicit product-structure Assembly, with no member selector.", origin); continue; }
                var native = adapter.Name.Text is "Parasolid" or "Acis" or "ShapeManager";
                if (native && (kind.Name.Text != "Part" || export is not null))
                { Error("firmament-inventory-kind-mismatch", "Native CAD exchange supplies one Part without a member selector.", origin); continue; }
                FirmamentBoundMetadata? metadata = null;
                var metadataArgument = call.Arguments.SingleOrDefault(a => a.Name?.Text == "metadata");
                var geometryArgument = call.Arguments.SingleOrDefault(a => a.Name?.Text == "geometryOnly");
                var geometryOnly = native || geometryArgument is not null && FirmamentSyntaxWriter.Expression(geometryArgument.Value) == "true";
                if (geometryArgument is not null && (adapter.Name.Text != "Step" || FirmamentSyntaxWriter.Expression(geometryArgument.Value) is not ("true" or "false")))
                { Error("firmament-inventory-resource-invalid", "geometryOnly requires a Boolean on a Step resource.", origin); continue; }
                if (metadataArgument is not null)
                {
                    var errors = new List<string>();
                    metadata = FirmamentMetadata.Bind(module.Text, metadataArgument.Value, errors);
                    foreach (var error in errors) Error("firmament-inventory-metadata-invalid", error, origin);
                    if (metadata is null || errors.Count > 0) continue;
                }
                var locator = Locator(module,(LiteralSyntax)call.Arguments[0].Value);
                if (locator is null) continue;
                var path = native ? ResolveNative(module, locator, adapter.Name.Text, origin)
                    : Resolve(module, locator, adapter.Name.Text, origin);
                if (path is null) continue;
                if (adapter.Name.Text == "Step" && kind.Name.Text == "Assembly" && !geometryOnly && ImportedStepSemantics.HasAnnotations(Asset(path)))
                { Error("firmament-step-source-pmi-unsupported", "Single-part PMI transfer is supported; imported assembly-wide PMI transfer requires explicit geometryOnly: true until product/occurrence associations are qualified.", origin); continue; }
                Module? child = null; DeclarationSyntax? declaration = null;
                if (adapter.Name.Text == "Firmament")
                {
                    child = Read(path, null, origin);
                    if (child is null) continue;
                    var candidates = Exports(child).Where(d => d.Name?.Text == export).ToArray();
                    if (candidates.Length != 1)
                    { Error("firmament-inventory-export-unresolved", $"Module '{locator}' must export exactly one declaration named '{export}'; found {candidates.Length}.", origin); continue; }
                    declaration = candidates[0];
                    var actual = declaration.Type.Name.Text;
                    if (!(kind.Name.Text == "Part" ? actual is "Model" or "Struct" or "Part" : actual == kind.Name.Text))
                    { Error("firmament-inventory-kind-mismatch", $"'{locator}.{export}' is {actual}, but '{field.Name.Text}' requires {kind.Name.Text}.", origin); continue; }
                    if (declaration.Modifiers.Any(m => m.Name.Text == "Template") && actual is not ("Subassembly" or "Struct" or "Model" or "Part"))
                    { Error("firmament-inventory-specialization-required", "Specialize this Template in its defining module and export its concrete Part, Subassembly, Assembly or Scene result.", origin); continue; }
                }
                if (adapter.Name.Text == "Step" && kind.Name.Text == "Assembly")
                {
                    child = ImportStepAssembly(path, origin);
                    if (child is null) continue;
                    declaration = child.Syntax.Statements.OfType<DeclarationSyntax>().Single(d => d.Type.Name.Text == "Assembly");
                    export = declaration.Name!.Text;
                }
                var identity = "__Module_" + Hash(IdentityPath(path) + "\0" + kind.Name.Text + "\0" + export + (geometryOnly ? "\0geometryOnly" : ""))[..20];
                var reference = new Reference(identity, kind.Name.Text, path, child, declaration, export ?? "", origin)
                    { DeclarationOrigin = declaration is null ? origin : DeclarationOrigin(declaration), GeometryOnly = geometryOnly };
                references.TryAdd(identity, reference);
                InventoryBindings.Add(new(inventory.Name.Text+"."+field.Name.Text,kind.Name.Text,path,export ?? "",identity,origin)
                    { MetadataType = metadata?.Type, Metadata = metadata?.Fields ?? new Dictionary<string,string>(), GeometryOnly = geometryOnly });
                if (!fields.TryAdd(field.Name.Text, reference)) Error("firmament-inventory-duplicate-field", $"Inventory member '{field.Name.Text}' is repeated.", origin);
                if (directIncludes.Any(d => d.Span == inventory.Span))
                {
                    InventoryBindings[^1] = InventoryBindings[^1] with { Name = field.Name.Text };
                    if (scope.Values.Contains(field.Name.Text) || !scope.Direct.TryAdd(field.Name.Text, reference))
                        Error("firmament-inventory-duplicate-name", $"Include '{field.Name.Text}' conflicts with another declaration.", origin);
                }
            }
            module.Edits.Add(new(inventory.Span, Blank(module.Text, inventory.Span)));
        }
        foreach (var declaration in statements.OfType<DeclarationSyntax>().Where(FirmamentPartDeclaration.IsDeclaration))
            if (FirmamentPartDeclaration.IsGeneric(declaration)) DeclareFamily(module, declaration, statements, scope);
            else BindDeclaredPart(module, declaration, statements, scope);
        BindInlineSteps(module, statements, scope);
        foreach (var declaration in statements.OfType<DeclarationSyntax>().Where(d => !IsInventory(d) && !FirmamentPartDeclaration.IsDeclaration(d)))
        {
            if (declaration.Initializer is { } initializer)
            {
                if (initializer is SpecializationSyntax { Target: ReferenceSyntax { Name.Text: "ExternalStep" }, Arguments: [{ Name: null, Value: LiteralSyntax { Kind: LiteralKind.String } legacyPath }] })
                {
                    var locator = Locator(module, legacyPath);
                    var path = locator is null ? null : Resolve(module, locator, "Step", At(module, initializer.Span));
                    if (path is not null) Asset(path);
                }
                // Concise includes also expose concrete Parts under their authored
                // names. Existing Template applications keep their established owner.
                if (module.Includes.Count > 0 && declaration.Occurrence && declaration.Type.Name.Text == "Part" && initializer is ReferenceSyntax bare)
                {
                    var candidates = Exports(module).Where(d => d.Name?.Text == bare.Name.Text && d.Type.Name.Text is "Model" or "Struct" or "Part"
                        && !d.Modifiers.Any(m => m.Name.Text is "Template" or "Concept")).ToArray();
                    if (candidates.Length > 1)
                        Error("firmament-module-export-ambiguous", $"Included Part '{bare.Name.Text}' is ambiguous. Use an Inventory Record to qualify its source.", At(module,bare.Span));
                    else if (candidates.Length == 1)
                    {
                        var identity = "__Module_" + Hash(IdentityPath(module.Path)+"\0included-part\0"+bare.Name.Text)[..20];
                        references.TryAdd(identity,new Reference(identity,"Part",module.Path,module,candidates[0],bare.Name.Text,At(module,bare.Span))
                            { DeclarationOrigin = DeclarationOrigin(candidates[0]) });
                        module.Edits.Add(new(bare.Span,identity));
                    }
                }
                var target = initializer is SpecializationSyntax specialization ? specialization.Target : initializer;
                if (target is ReferenceSyntax { Name.Text: var familyName } && scope.ResolveFamily(familyName) is { } family)
                {
                    if (!declaration.Occurrence || declaration.Type.Name.Text != "Part")
                        Error("firmament-inventory-use-unsupported", $"Use {familyName} as a Part occurrence: <Part Name = {familyName}<…>>.", At(module, target.Span));
                    else if (UsesTemplateParameter(initializer, scope)) module.Edits.Add(new(target.Span, Defer(family, At(module, initializer.Span))));
                    else if (Specialize(module, family, initializer, At(module, initializer.Span)) is { } built) module.Edits.Add(new(initializer.Span, built.Identity));
                }
                // A Template Subassembly of this document is expanded like one from an Inventory.
                if (declaration.Occurrence && declaration.Type.Name.Text == "Assembly" && target is ReferenceSyntax { Name.Text: var unitName }
                    && LocalTemplate(module, unitName) is { } unit)
                {
                    module.Edits.Add(new(target.Span, unit.Identity));
                    BindPartArguments(module, scope, statements, initializer, unit.Export);
                }
                Reference? reference = target is ReferenceSyntax direct ? scope.ResolveDirect(direct.Name.Text) : null;
                if (target is MemberSyntax { Target: ReferenceSyntax owner } member)
                {
                    var fields = scope.Resolve(owner.Name.Text);
                    if (fields is null)
                    {
                        if (FirmamentSyntaxTraversal.Declarations(module.Syntax).Any(d => IsInventory(d) && d.Name?.Text == owner.Name.Text))
                            Error("firmament-inventory-not-visible", $"Inventory '{owner.Name.Text}' is shadowed or not visible in this scope.", At(module, target.Span));
                        continue;
                    }
                    if (!fields.TryGetValue(member.Member.Text, out reference))
                    { Error("firmament-inventory-member-unresolved", $"Inventory '{owner.Name.Text}' has no member '{member.Member.Text}'.", At(module, member.Span)); continue; }
                }
                if (reference is not null)
                {
                    if (!declaration.Occurrence)
                        Error("firmament-inventory-use-unsupported", "Use an Inventory module reference as a Part, Assembly or Scene occurrence definition.", At(module, target.Span));
                    else if (!(declaration.Type.Name.Text == "Assembly" ? reference.Kind is "Assembly" or "Subassembly" : declaration.Type.Name.Text == reference.Kind))
                        Error("firmament-inventory-kind-mismatch", $"A {declaration.Type.Name.Text} occurrence cannot use {reference.Kind} '{FirmamentSyntaxWriter.Expression(target)}'.", At(module, target.Span));
                    else if (initializer is SpecializationSyntax && reference.Kind != "Subassembly" && reference.Export?.Modifiers.Where(m => m.Name.Text == "Template")
                        .SelectMany(m => m.Arguments).Any(a => a.Value is TypeParameterSyntax) == true)
                        Error("firmament-inventory-type-argument-unsupported", "Imported Templates currently accept compile-time values, not caller-defined types. Specialize type parameters in the defining module and export a concrete product.", At(module, initializer.Span));
                    else if (initializer is SpecializationSyntax && reference.Kind == "Part" && reference.Export is { } partExport
                        && partExport.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments).Any(a =>
                            a.Value is ReferenceSyntax parameterType && Exports(reference.Module!)
                                .Any(d => d.Type.Name.Text == "Record" && d.Name?.Text == parameterType.Name.Text)))
                        Error("firmament-inventory-part-record-argument-unsupported", "Imported Part Templates currently admit scalar/enum parameters. Bind Record/type parameters inside their defining module or a typed Subassembly; caller Records are never resolved against private module values.", At(module, initializer.Span));
                    else if (initializer is SpecializationSyntax && reference.Export?.Type.Name.Text is not ("Subassembly" or "Struct" or "Model" or "Part"))
                        Error("firmament-inventory-specialization-required", "This module kind does not yet admit imported Template specialization.", At(module, initializer.Span));
                    else if (initializer is not SpecializationSyntax && reference.Export?.Modifiers.Any(m => m.Name.Text == "Template") == true)
                        Error("firmament-inventory-specialization-required", "This Template export requires named typed arguments at its occurrence.", At(module, initializer.Span));
                    else
                    {
                        module.Edits.Add(new(target.Span, reference.Identity));
                        BindPartArguments(module, scope, statements, initializer, reference.Export);
                    }
                }
            }
            if (declaration.Body is not null)
            {
                var bodyScope=new Scope(scope);
                foreach (var parameter in declaration.Parameters.Concat(declaration.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments)))
                    if (parameter.Name is not null) { bodyScope.Values.Add(parameter.Name.Text); bodyScope.TemplateParameters.Add(parameter.Name.Text); }
                Bind(module,declaration.Body.Statements,bodyScope);
            }
        }
        foreach (var mapping in statements.OfType<MappingSyntax>())
        {
            var bodyScope=new Scope(scope); bodyScope.Values.Add(mapping.Key.Text);
            Bind(module,mapping.Value is StatementBlockSyntax block ? block.Body.Statements : [mapping.Value],bodyScope);
        }
    }
    private void BindDeclaredPart(Module module, DeclarationSyntax declaration, IReadOnlyList<StatementSyntax> statements, Scope scope)
    {
        var name = declaration.Name!.Text;
        var origin = At(module, declaration.Name.Span);
        module.Edits.Add(new(declaration.Span, Blank(module.Text, declaration.Span)));
        if (BindDeclaredPart(module, declaration, statements, origin, null, NoValues) is { } reference && !scope.Direct.TryAdd(name, reference))
            Error("firmament-inventory-duplicate-name", $"'{name}' is declared twice.", origin);
    }
    /// <summary>Binds one built part. With <paramref name="variant"/> it is a member of a family, whose STEP file lies in the
    /// family's own folder and is named by its parameters.</summary>
    private Reference? BindDeclaredPart(Module module, DeclarationSyntax declaration, IReadOnlyList<StatementSyntax> statements,
        SemanticSourceSpan origin, string? variant, IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> arguments)
    {
        var name = declaration.Name!.Text;
        if (FirmamentPartDeclaration.Source(declaration, out var geometryOnly) is not { } source)
        { Error("firmament-declare-source-invalid", $"Declare {name} needs one from: Step(\"locator\").", origin); return null; }
        if (Locator(module, source) is not { } locator) return null;
        // A requirement of a family is written once and fails at the occurrence that asked for the member.
        void Report(string code, string message, FirmamentV2SourceSpan span) =>
            Error(code, variant is null || !message.StartsWith(name, StringComparison.Ordinal) ? message : variant + message[name.Length..], variant is null ? At(module, span) : origin);
        if (FirmamentPartDeclaration.Parameters(declaration, arguments, Report) is not { } parameters) return null;
        DeclaredPartVariant? request = null;
        if (variant is not null)
        {
            var known = new Dictionary<string, FirmamentNumericEvaluation.Value>(arguments, StringComparer.Ordinal);
            foreach (var (key, value) in parameters) known[key] = value;
            if (!FirmamentPartDeclaration.AdmitsParameters(declaration, known, Report)) return null;
            if (parameters.Count == 0)
            { Error("firmament-declare-template-invalid", $"{name} is a family, so it needs a Param that uses its arguments.", origin); return null; }
            if (System.IO.Path.HasExtension(locator)) { Error("firmament-declare-template-invalid", $"Name the family without an extension: Step(\"{locator[..locator.LastIndexOf('.')]}\").", origin); return null; }
            var file = string.Join(",", parameters.Select(p => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p.Key}={p.Value.Number:R}")));
            var member = locator + VariantFolder + file + ".step";
            request = new(name, variant, locator, member, parameters.ToDictionary(p => p.Key, p => p.Value.Number, StringComparer.Ordinal), FirmamentPartDeclaration.FaceNames(declaration));
            if (ResolvePath(module, member, origin) is not { } expected) return null;
            if (Project is null ? !File.Exists(expected) : !Project.TryResolve(expected, out _))
            {
                RequestedVariants.Add(request);
                Error("firmament-declare-variant-missing", $"{variant} is not built yet. Export '{IdentityPath(expected)}' from its source, for example with aetheris-partdown build.", origin);
                return null;
            }
            locator = member;
        }
        void Stale(string code, string message) { if (request is not null) RequestedVariants.Add(request); Error(code, message, origin); }
        if (Resolve(module, locator, "Step", origin) is not { } path) return null;
        var step = Asset(path);
        StepFaceNames? names = null;
        var namesPath = path[..path.LastIndexOf('.')] + StepFaceNames.Extension;
        string? Beside(string file) => Project is not null ? Project.TryResolve(file, out var found) ? found : null : File.Exists(file) ? File.ReadAllText(file) : null;
        var namesText = Beside(namesPath);
        if (namesText is not null)
        {
            try { names = StepFaceNames.Parse(namesText); }
            catch (FormatException error) { Error("firmament-declare-names-invalid", $"'{IdentityPath(namesPath)}' is not a face-names file: {error.Message}.", origin); return null; }
            // Entity numbers mean nothing in any other file, so a stale names file is never read.
            if (!names.StepSha256.Equals(FirmamentDependencyLock.HashText(step.Replace("\r", "", StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase))
            { Stale("firmament-declare-names-stale", $"'{IdentityPath(namesPath)}' was written for another version of '{IdentityPath(path)}'. Export both again."); return null; }
            // The part's own source may travel with the project. When it does, the STEP file has to be built from it.
            // A family's source lies beside its folder of variants.
            var folder = path[..(path.LastIndexOfAny(['/', '\\']) + 1)];
            if (request is not null) folder = folder[..(folder.LastIndexOfAny(['/', '\\'], folder.Length - 2) + 1)];
            var sourcePath = names.SourceFile is null ? null : folder + names.SourceFile;
            if (sourcePath is not null && names.SourceSha256 is not null && Beside(sourcePath) is { } sourceText
                && !names.SourceSha256.Equals(FirmamentDependencyLock.HashText(sourceText.Replace("\r", "", StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase))
            { Stale("firmament-declare-source-changed", $"'{IdentityPath(sourcePath)}' has changed since '{IdentityPath(path)}' was exported from it. Export it again."); return null; }
        }
        var body = Step242Importer.ImportBody(step);
        if (!body.IsSuccess)
        { Diagnostics.AddRange(body.Diagnostics.Select(d => new AssemblyDiagnostic("assembly-definition-reimport-failed", d.Message) { SourceSpan = origin })); return null; }
        var identity = "__Module_" + Hash(IdentityPath(path) + "\0declared-part\0" + (variant ?? name) + (geometryOnly ? "\0geometryOnly" : ""))[..20];
        FirmamentPartDeclaration.Claim? claim = null;
        if (declaration.Annotation is { } annotation)
        {
            var claimed = Claimed(declaration);
            var layoutClaimed = LayoutNamed(module, claimed);
            var concept = layoutClaimed is null ? annotation is ReferenceSyntax ? claimed : null : layoutClaimed.Annotation is ReferenceSyntax r ? r.Name.Text : null;
            if (concept is null || RequiredMembers(module, concept, out _) is not { } required)
            {
                RequiredMembers(module, concept ?? "", out var reason);
                Error("firmament-declare-contract-unknown", $"{variant ?? name}: " + (reason ?? (layoutClaimed is not null && concept is null ? $"{claimed} must name the Concept whose members it places."
                    : $"Concept '{concept ?? FirmamentSyntaxWriter.Expression(annotation)}' is not declared beside it.")), variant is null ? At(module, annotation.Span) : origin);
                return null;
            }
            claim = new(concept, required);
        }
        var contract = FirmamentPartDeclaration.Bind(declaration, claim, identity, step, body.Value, names, IdentityPath(path), arguments, parameters, Report);
        if (contract is null) return null;
        StatedLayout? layout = null;
        if (LayoutNamed(module, Claimed(declaration)) is not null)
        {
            var known = new Dictionary<string, FirmamentNumericEvaluation.Value>(arguments, StringComparer.Ordinal);
            foreach (var (key, value) in parameters) known[key] = value;
            layout = StateLayout(module, declaration, known, variant is null ? null : origin, Error);
            if (layout is null) return null;
            var differences = FirmamentPartLayout.Differences(layout.Items, body.Value, contract.Ports);
            if (differences.Count > 0)
            { Error("firmament-layout-mismatch", Mismatch(variant ?? name, layout, differences), variant is null ? At(module, declaration.Annotation!.Span) : origin); return null; }
        }
        var reference = new Reference(identity, "Part", path, null, null, variant ?? name, origin) { GeometryOnly = geometryOnly, DeclaredPorts = contract.Ports, Layout = layout };
        references.TryAdd(identity, reference);
        InventoryBindings.Add(new(variant ?? name, "Part", path, "", identity, origin) { GeometryOnly = geometryOnly });
        return reference;
    }
    private SemanticSourceSpan DeclarationOrigin(DeclarationSyntax declaration)
    {
        var owner=modules.Values.First(m => m.Syntax.Statements.Any(d => ReferenceEquals(d,declaration)));
        return At(owner,declaration.Span);
    }
    internal string ModuleText(string path) => modules[path].Text;
    internal string IdentityPath(string path) => Project is null ? Path.GetRelativePath(identityRoot,path).Replace('\\','/')
        : identityRoot.Length == 0 ? path : Path.GetRelativePath(identityRoot,path).Replace('\\','/');
    private string? Locator(Module module,LiteralSyntax literal)
    {
        try { return FirmamentSyntaxValues.Reference(literal); }
        catch (System.Text.Json.JsonException)
        { Error("firmament-module-locator-invalid", "Invalid quoted locator. Use / between path segments and valid string escapes.",At(module,literal.Span)); return null; }
    }
    private static bool IsInventory(DeclarationSyntax d) => d.Type.Name.Text == "Record" && d.Modifiers.Any(m => m.Name.Text == "Inventory");
    private static SemanticSourceSpan At(Module module, FirmamentV2SourceSpan span) => new(module.Path, span.Start, span.Length);
    private static string Blank(string text, FirmamentV2SourceSpan span) => new(text.Substring(span.Start, span.Length).Select(c => c is '\r' or '\n' ? c : ' ').ToArray());
    private static IEnumerable<DeclarationSyntax> Exports(Module module) => module.Includes.SelectMany(Exports)
        .Concat(module.Syntax.Statements.OfType<DeclarationSyntax>().Where(d => !IsInventory(d))).Distinct<DeclarationSyntax>(ReferenceEqualityComparer.Instance);
    // Two parts may share one mistake, such as a layout both of them state. It is one mistake.
    private void Error(string code, string message, SemanticSourceSpan? span)
    {
        if (!Diagnostics.Any(d => d.Code == code && d.Message == message && d.SourceSpan == span)) Diagnostics.Add(new(code, message) { SourceSpan = span });
    }

    private string? ResolvePath(Module owner, string locator, SemanticSourceSpan origin, bool include = false)
    {
        if (Project is null && owner.Path.StartsWith('<'))
        { Error("firmament-module-context-required", "Resource binding requires a source file identity or a project snapshot.", origin); return null; }
        string path;
        try
        {
            if (string.IsNullOrWhiteSpace(locator) || (!include || Project is not null) && (Path.IsPathRooted(locator) || locator.Contains(':')) || locator.Contains('#') || locator.Contains('?')) throw new ArgumentException();
            path = Project is null ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(owner.Path)!, locator.Replace('/', Path.DirectorySeparatorChar)))
                : FirmamentProjectSnapshot.NormalizePath((owner.Path.Contains('/') ? owner.Path[..(owner.Path.LastIndexOf('/') + 1)] : "") + locator);
            if (Project is null && !path.StartsWith(Path.TrimEndingDirectorySeparator(allowedRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException();
        }
        catch (ArgumentException) { Error("assembly-include-outside-root", $"Resource '{locator}' escapes the project root or has an invalid path.", origin); return null; }
        return path;
    }
    private string? Resolve(Module owner, string locator, string adapter, SemanticSourceSpan origin, bool include = false)
    {
        if (ResolvePath(owner, locator, origin, include) is not { } path) return null;
        var extensions = adapter == "Step" ? new[] { ".step", ".stp" } : new[] { ".firmament", ".firmasm" };
        var extension = Path.GetExtension(path);
        // Preserve the historical snapshot Include spelling when its document-relative target is absent.
        if (include && Project is not null && !Project.TryResolve(path, out _))
        {
            try { var legacy = FirmamentProjectSnapshot.NormalizePath(locator); if (Project.TryResolve(legacy, out _)) path = legacy; }
            catch (ArgumentException) { /* The enclosing path check owns rejection. */ }
        }
        if (extension.Length > 0 && !extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        { Error(include ? "assembly-include-extension-invalid" : "firmament-inventory-extension-invalid", $"{adapter} resource '{locator}' requires {string.Join(" or ", extensions)}.", origin); return null; }
        bool Exists(string candidate) => Project is null ? File.Exists(candidate) : Project.TryResolve(candidate, out _);
        var matches = extension.Length == 0 ? extensions.Select(e => path + e).Where(Exists).ToArray() : Exists(path) ? [path] : Array.Empty<string>();
        if (matches.Length != 1)
        { Error(matches.Length == 0 ? "assembly-include-file-not-found" : "firmament-module-locator-ambiguous", $"Resource '{locator}' matched {matches.Length} files. " + (matches.Length == 0 ? "Check its path." : "Specify its extension to select one."), origin); return null; }
        return matches[0];
    }

    internal Projection ProjectSource(Module module, DeclarationSyntax? selected = null, bool assemblyRoot = false, bool partContext = false)
    {
        var text = new StringBuilder(); var segments = new List<Segment>(); var emitted = new HashSet<Module>();
        void Append(Module node)
        {
            if (!emitted.Add(node)) return;
            foreach (var include in node.Includes) Append(include);
            var edits = node.Edits.ToList();
            // Interfaces and looks are the business of the Assembly.
            if (partContext)
                foreach (var d in node.Syntax.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text is "Assembly" or "Subassembly" or "Scene" or "Interface" or "Appearance" || d is { Type.Name.Text: "Material", Body: not null }))
                    edits.Add(new(d.Span, Blank(node.Text, d.Span)));
            else if (selected is null) edits.AddRange(node.Syntax.Statements.OfType<DeclarationSyntax>().Where(IsTemplateUnit).Select(d => new Edit(d.Span, Blank(node.Text, d.Span))));
            if (selected is not null)
            {
                foreach (var d in node.Syntax.Statements.OfType<DeclarationSyntax>().Where(d => d != selected && !IsInventory(d)
                    && !d.Modifiers.Any(m => m.Name.Text is "Template" or "Concept") && d.Type.Name.Text is "Model" or "Struct" or "Part" or "Assembly" or "Subassembly" or "Scene"))
                    edits.Add(new(d.Span, Blank(node.Text, d.Span)));
                if (node.Syntax.Statements.Contains(selected) && assemblyRoot && selected.Type.Name.Text == "Subassembly" && !selected.Modifiers.Any(m => m.Name.Text == "Template")) edits.Add(new(selected.Type.Name.Span, "Assembly"));
                if (node.Syntax.Statements.Contains(selected) && selected.Type.Name.Text == "Part") edits.Add(new(selected.Type.Name.Span, "Struct"));
            }
            var cursor = 0;
            foreach (var edit in edits.OrderBy(e => e.Span.Start).ThenByDescending(e => e.Span.Length))
            {
                if (edit.Span.Start < cursor) continue; // an erased enclosing Inventory/root owns its entire span
                Copy(cursor, edit.Span.Start - cursor);
                segments.Add(new(text.Length, edit.Text.Length, At(node, edit.Span), edit.Text.Length == edit.Span.Length)); text.Append(edit.Text);
                cursor = edit.Span.Start + edit.Span.Length;
            }
            Copy(cursor, node.Text.Length - cursor); text.AppendLine();
            void Copy(int start, int length) { if (length == 0) return; segments.Add(new(text.Length, length, new(node.Path, start, length), true)); text.Append(node.Text, start, length); }
        }
        // Keep the established include transport order and newline spelling for geometry identities.
        var units = selected is null && !partContext && module.Syntax.Statements.OfType<DeclarationSyntax>().Any(IsTemplateUnit);
        if (module.Includes.Count == 0 && module.Edits.Count == 0 && selected is null && !partContext && !units)
            return new Projection(module.Text, [new(0, module.Text.Length, new(module.Path, 0, module.Text.Length), true)], module.Path).InMillimetres();
        Append(module);
        // A part is built from its module's text, which must then hold everything the part can be.
        if (partContext) return new Projection(StandardSectionLibrary.Resolve(text.ToString()) + string.Concat(module.Added.Values.Select(a => "\n" + a)), segments, module.Path).InMillimetres();
        return new Projection(text.ToString(), segments, module.Path).InMillimetres();
    }

    private Module? ImportStepAssembly(string path, SemanticSourceSpan origin)
    {
        var virtualPath = path + ".firmament";
        if (modules.TryGetValue(virtualPath, out var existing)) return existing;
        var imported = Step242AssemblyImporter.Import(Asset(path));
        if (!imported.IsSuccess || imported.Diagnostics.Any(d => d.Source == "Importer.Assembly.MultiplicityNormalization"))
        {
            Error("firmament-step-assembly-import-rejected", "An explicit, qualified STEP product hierarchy is required. " + string.Join(" | ", imported.Diagnostics.Select(d => d.Message)), origin);
            return null;
        }
        var components = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var definition in imported.Value.Definitions.Where(d => d.Geometry is not null))
        {
            var identity = "__Module_" + Hash(IdentityPath(path) + "\0step-definition\0" + definition.StableId)[..20];
            references.TryAdd(identity, new(identity, "Part", path, null, null, definition.Name, origin) { ImportedBody = definition.Geometry });
            components[definition.StableId] = identity;
        }
        // Reuse the importer-owned hierarchy transport, retaining original BReps
        // in typed leaf references instead of exporting temporary child STEP files.
        var text = Step242FirmasmPackageImporter.GenerateSource(imported.Value, components, Path.GetFileName(path), componentReferences: true);
        var module = Read(virtualPath, text, origin);
        if (module is not null) module.Generated = true;
        return module;
    }

    internal Reference LocalPart(Module module, string definition)
    {
        if (TryReference(definition, out var existing)) return existing;
        // The reference identifies the declaration; QualifyParts/PartIdentity
        // carry invocation arguments exactly once on each occurrence.
        definition = Base(definition);
        var identity = "__Module_" + Hash(IdentityPath(module.Path) + "\0local-part\0" + definition)[..20];
        var reference = new Reference(identity, "Part", module.Path, module, null, definition, new(module.Path, 0, 0));
        references.TryAdd(identity, reference); return reference;
    }

    internal AssemblyM0Parser.ParseResult ParseAssembly(Reference reference, string? use = null, string? callerSource = null)
    {
        var before = Diagnostics.Count;
        // Each use expands the unit's text again, so a unit that places itself would never end.
        if (expanding.Contains(reference.Identity))
        {
            Error(Recursion, $"Subassembly '{reference.Definition}' places itself.", reference.Origin);
            return new(null, [Diagnostics[^1]], 0);
        }
        expanding.Push(reference.Identity);
        try
        {
            var result = ExpandAssembly(reference, use, callerSource);
            // Without a part's ports everything that connects to it fails too. Only the part itself is worth reporting.
            return Diagnostics.Count == before ? result : result with { Source = null, Diagnostics = Diagnostics.Skip(before).ToArray() };
        }
        finally { expanding.Pop(); }
    }
    internal const string Recursion = "firmament-template-recursion";
    private readonly Stack<string> expanding = [];
    private AssemblyM0Parser.ParseResult ExpandAssembly(Reference reference, string? use, string? callerSource)
    {
        var projection = ProjectSource(reference.Module!, reference.Export, assemblyRoot: true);
        if (reference.Export!.Modifiers.Any(m => m.Name.Text == "Template"))
        {
            var codes = new List<string>();
            var application = FirmamentSyntaxParser.ParseExpression(use ?? reference.Identity).Expression as SpecializationSyntax;
            if (application is null)
                return new(null, [new("firmament-template-missing-required-argument", $"Subassembly '{reference.Definition}' requires its typed Template arguments.") { SourceSpan = reference.Origin }], 0);
            if (TypeParameters(reference.Export).Select(p => p.Name.Text).ToHashSet(StringComparer.Ordinal) is { Count: > 0 } parts)
            {
                var refused = new List<AssemblyDiagnostic>();
                if (BindTypeParameters(reference, projection.Text, application, refused) is not { } bound) return new(null, refused, 0);
                projection = projection with { Text = bound };
                application = application with { Arguments = application.Arguments.Where(a => a.Name is null || !parts.Contains(a.Name.Text)).ToArray() };
            }
            var arguments = new Dictionary<string, FirmamentV2TemplateExpansion.HostArgument>(StringComparer.Ordinal); var whole = new List<(string Parameter, string Static)>();
            var signature = FirmamentV2TemplateExpansion.Inspect(projection.Text, codes).SingleOrDefault(t => t.Name == reference.Definition);
            foreach (var argument in application.Arguments)
            {
                var name = argument.Name?.Text ?? "";
                if (arguments.ContainsKey(name)) { codes.Add(FirmamentV2TemplateExpansion.DuplicateArgument + ":" + name); continue; }
                var expression = FirmamentSyntaxWriter.Expression(argument.Value);
                var parameter = signature?.Parameters.SingleOrDefault(p => p.Name == name);
                var records = FirmamentV2TemplateExpansion.InspectRecords(projection.Text, codes);
                var isRecord = records.Any(r => r.Name == parameter?.TypeName);
                var fields = isRecord ? FirmamentV2TemplateExpansion.BindRecordExpression(callerSource ?? "", parameter!.TypeName,
                    expression, "__ModuleArgument_" + name, codes, hostView: true) : null;
                // A Static that this module has too, with the same values, goes on to the parts under its own name.
                if (fields is not null && argument.Value is ReferenceSyntax && FirmamentV2TemplateExpansion.BindRecordExpression(projection.Text, parameter!.TypeName, expression, "__ModuleArgument_" + name, [], hostView: true) is { } here
                    && here.Count == fields.Count && fields.All(f => here.TryGetValue(f.Key, out var value) && value == f.Value)) whole.Add((name, expression));
                arguments[name] = new(expression, isRecord ? parameter!.TypeName : null, fields);
            }
            var specialized = codes.Count == 0 ? FirmamentV2TemplateExpansion.ExpandHostInvocation(projection.Text,
                reference.Definition, reference.Definition, arguments, codes) : null;
            if (specialized is null || codes.Count > 0)
                return new(null, codes.Select(code => new AssemblyDiagnostic(code.Split(':')[0], code) { SourceSpan = reference.Origin }).ToArray(), 0);
            var concrete = specialized.Source;
            foreach (var (parameter, record) in whole) concrete = Regex.Replace(concrete, $@"\b__forge_{Regex.Escape(reference.Definition)}_{Regex.Escape(parameter)}\b", record, RegexOptions.CultureInvariant);
            var declaration = FirmamentSyntaxParser.Parse(concrete).Document.Statements.OfType<DeclarationSyntax>()
                .Single(d => d.Name?.Text == reference.Definition && d.Type.Name.Text == "Subassembly");
            concrete = concrete.Remove(declaration.Type.Name.Span.Start, declaration.Type.Name.Span.Length).Insert(declaration.Type.Name.Span.Start, "Assembly");
            // Expanded offsets cannot be mapped exactly. Preserve the declaration's
            // honest enclosing origin rather than pretending generated spans are authored.
            projection = new(concrete, [new(0, concrete.Length, reference.DeclarationOrigin, false)], reference.Path);
        }
        var result = new AssemblyM0Parser().ParseBound(projection.Text, reference.Path, this, reference.Module!, projection, reference.Export);
        return reference.Module!.Generated ? result with { Diagnostics = result.Diagnostics.Select(d => d with {
            SourceSpan = reference.Origin, LocationNote = "Enclosing STEP import; hierarchy transport is generated from the imported product structure, without an authored Firmament span." }).ToArray() } : result;
    }
    internal AssemblyMemberSource QualifyParts(Module module, AssemblyMemberSource root) => root with
    {
        DefinitionIdentity = root.Kind == AssemblyInstanceKind.Part ? LocalPart(module, root.DefinitionIdentity).Identity + (root.DefinitionIdentity.Contains('<') ? root.DefinitionIdentity[root.DefinitionIdentity.IndexOf('<')..] : "") : root.DefinitionIdentity,
        Children = root.Children.Select(child => QualifyParts(module, child)).ToArray()
    };
    internal IReadOnlyList<SemanticValue> Ports(Reference reference, string use, List<AssemblyDiagnostic> diagnostics,
        DerivedValueCache<PublishedPortBinding>? cache = null)
    {
        if (reference.Module is null) return reference.DeclaredPorts;
        if (reference.Kind != "Part") return [];
        var projection = ProjectSource(reference.Module, reference.Export, partContext: true);
        var identity = PartIdentity(reference, use);
        return reference.Export is null || reference.Export.Modifiers.Any(m => m.Name.Text == "Template")
            ? AssemblyPublishedPorts.BindAuthored(identity, AssemblyPlainParts.For(identity, projection.Text), reference.Path, diagnostics, Project, [], cache)
            : AssemblyPublishedPorts.Read(FirmamentSourceSpelling.Normalize(projection.Text), reference.Definition, use, reference.Path, diagnostics, includeWinding: true);
    }
    internal string PartIdentity(Reference reference, string use)
    {
        var suffix = use.Contains('<') ? use[use.IndexOf('<')..] : "";
        return reference.Definition + (suffix.Length > 0 ? suffix : reference.Export?.Modifiers.Any(m => m.Name.Text == "Template") == true ? "<>" : "");
    }
}
