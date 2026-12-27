using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

/// <summary>Program-level selection of an existing Firmament frontend.  This is deliberately
/// not a second parser or semantic IR: it only makes the current parser boundary explicit.</summary>
public enum FirmamentFrontendSchema { Mechanical, WireForm, Sweep, SectionChain, Garment, Sculpting, Analysis, CNC }

public sealed record FirmamentFrontendSelection(FirmamentFrontendSchema? Schema, string Source, IReadOnlyList<string> Diagnostics)
{
    public IReadOnlyList<FirmamentV2ValidationDiagnostic> LocatedDiagnostics { get; init; } = [];
    public FirmamentV2SourceSpan? DirectiveSpan { get; init; }
    public bool IsExplicit => Schema is not null;
    public bool IsSuccess => Diagnostics.Count == 0;
    public FirmamentV2ParseResult Failure(string originalSource) => FirmamentV2ParseResult.Failure(Diagnostics) with
    {
        OriginalSource = originalSource, SyntaxDiagnostics = LocatedDiagnostics, ParserRoute = "UnifiedDirectives", OwnsUnifiedAdmission = true
    };
}

public static class FirmamentFrontendSchemas
{
    public static readonly IReadOnlyList<string> Names = ["Mechanical", "WireForm", "Sweep", "SectionChain", "Garment", "Sculpting", "Analysis", "CNC"];

    private const string RetiredPlasticShellMessage = "PlasticShell has been retired. Define the part with Compose<Hollow> and review it with a Mold block.";

    /// <summary>
    /// The source a frontend compiles, in the core language (<see cref="FirmamentSourceLowering"/>). Like any expansion it
    /// can be longer than what was authored; the located diagnostics are in the authored source.
    /// </summary>
    public static FirmamentFrontendSelection Select(string source)
    {
        var selected = SelectAuthored(source);
        return selected.IsSuccess ? selected with { Source = FirmamentSourceLowering.Canonical(selected.Source) } : selected;
    }

    /// <summary>The same selection for a host that shows the source: every position in it is the author's own.</summary>
    public static FirmamentFrontendSelection SelectAuthored(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        source = FirmamentSourceSpelling.Normalize(source);
        if (!source.Contains("schema", StringComparison.Ordinal) && !FirmamentV2Parser.IsV2AdmissionCandidate(source)) return new(null, source, []);
        var syntax = FirmamentSyntaxParser.Parse(source);
        if (syntax.Diagnostics.FirstOrDefault(d => d.Code == "firmament-schema-malformed") is { SourceSpan: { } malformedSpan } malformed)
            return Reject(malformed.Code, malformed.Message, malformedSpan);
        // All recognized V2 documents share structural admission before a domain
        // reader can discard unconsumed source. Serialized V1 keeps its explicit
        // boundary; structural parsing does not perform domain capability checks.
        if (!syntax.IsSuccess && FirmamentV2Parser.IsV2AdmissionCandidate(source))
            return new(null, source, syntax.Diagnostics.Select(d => d.Code).ToArray()) { LocatedDiagnostics = syntax.Diagnostics };
        if (source.Contains("PlasticShell", StringComparison.Ordinal)
            && FirmamentSyntaxTraversal.Declarations(syntax.Document).FirstOrDefault(d => d.Type.Name.Text == "PlasticShell") is { } legacy)
            return Reject("firmament-plastic-shell-retired", RetiredPlasticShellMessage, legacy.Span);
        if (source.Contains("Structur", StringComparison.Ordinal) && RetiredStructure(syntax.Document) is { } structure)
            return Reject("firmament-structure-retired", RetiredStructureMessage, structure);
        if (source.Contains("WireRoute", StringComparison.Ordinal) && FirmamentSyntaxTraversal.Declarations(syntax.Document).FirstOrDefault(d => d.Type.Name.Text == "WireRoute") is { } route)
            return Reject("firmament-wire-route-retired", RetiredWireRouteMessage, route.Type.Name.Span);
        if (source.Contains("Piping", StringComparison.Ordinal) && RetiredPiping(syntax.Document) is { } piping)
            return Reject("firmament-piping-system-retired", RetiredPipingMessage, piping);
        if (ConceptLayoutAdmission.Check(source, syntax.Document) is { Count: > 0 } layout)
            return new(null, source, layout.Select(d => d.Code).ToArray()) { LocatedDiagnostics = layout };
        var declarations = FirmamentSyntaxTraversal.Statements(syntax.Document).OfType<DirectiveSyntax>()
            .Where(d => d.Kind == DirectiveKind.Schema).ToArray();
        if (declarations.Length == 0) return new(null, source, []);
        if (declarations.Length != 1) return Reject("firmament-schema-duplicate", "Declare exactly one frontend schema.", declarations[1].Span);
        var declaration = declarations[0];
        var first = syntax.Document.Tokens.First(t => t.Kind is not (SyntaxTokenKind.Comment or SyntaxTokenKind.Whitespace));
        if (!ReferenceEquals(syntax.Document.Statements.FirstOrDefault(), declaration) || first.Span.Start != declaration.Span.Start)
            return Reject("firmament-schema-late", "Place the schema before all declarations and directives.", declaration.Span);
        if (declaration.Value is not ReferenceSyntax reference)
            return Reject("firmament-schema-malformed", "A schema name must be an unqualified frontend identifier.", declaration.Value.Span);
        var name = reference.Name.Text;
        if (name == "PlasticShell")
            return Reject("firmament-plastic-shell-retired", RetiredPlasticShellMessage, reference.Span);
        if (!Enum.TryParse<FirmamentFrontendSchema>(name, false, out var schema))
            return Reject($"firmament-schema-unknown:{name}:available={string.Join(',', Names)}", $"Unknown schema '{name}'. Available schemas: {string.Join(", ", Names)}.", reference.Span);
        // Erase the selector without moving author-source diagnostic offsets.
        var span = declaration.Span;
        var erased = new string(source.AsSpan(span.Start, span.Length).ToArray().Select(character => character is '\r' or '\n' ? character : ' ').ToArray());
        var normalized = source.Remove(span.Start, span.Length).Insert(span.Start, erased);
        if (DomainMismatch(schema, normalized, syntax.Document) is { } mismatch)
            return Reject(mismatch.Code, mismatch.Message, declaration.Span, schema);
        return new(schema, normalized, []) { DirectiveSpan = declaration.Span };

        FirmamentFrontendSelection Reject(string code, string message, FirmamentV2SourceSpan location, FirmamentFrontendSchema? selectedSchema = null) =>
            new(selectedSchema, source, [code]) { LocatedDiagnostics = [Located(source, code, message, location)] };
    }

    // Specialization cannot introduce a material owner outside the selected frontend.
    internal static FirmamentV2ValidationDiagnostic? DomainMismatch(FirmamentFrontendSchema schema, string source,
        DocumentSyntax? syntax = null, FirmamentFrontendSchema? admittedSchema = null)
    {
        if (admittedSchema is { } bound)
            return bound != schema ? new($"firmament-schema-mismatch:declared={schema}:source={bound}", "fatal", $"Schema {schema} cannot compile a {bound} document.") : null;
        syntax ??= FirmamentSyntaxParser.Parse(source).Document;
        if (schema != FirmamentFrontendSchema.Mechanical && schema != FirmamentFrontendSchema.Garment
            && FirmamentSyntaxTraversal.Declarations(syntax).Any(d => d.Type.Name.Text == "Feature"))
            return new($"firmament-feature-schema-unsupported:{schema}", "fatal", $"Feature recipes are not supported by schema {schema}.");
        var detected = DetectDistinctFrontend(source);
        if (detected is null && FirmamentV2Parser.MechanicalDeclarations(syntax.Statements)
            .Any(d => FirmamentV2Parser.IsPrimitiveDeclaration(d) || d.Type.Name.Text is "Compose" or "Extrude" or "Revolve" or "BodyState" or "SculptState" || Enum.TryParse<GearFamily>(d.Type.Name.Text, out _)))
            detected = FirmamentFrontendSchema.Mechanical;
        return detected is not null && detected != schema
            ? new($"firmament-schema-mismatch:declared={schema}:source={detected}", "fatal", $"Schema {schema} cannot compile a {detected} document.") : null;
    }

    internal const string RetiredWireRouteMessage = "WireRoute has been removed. Draw the route in a Concept Struct (Path3 Lead { from: A; Corner Nut { at: B } to: C }) and sweep along it (Sweep Wire { path: lines.Lead; diameter: 1mm; bend: 4mm }). "
        + "In an Assembly, place a RoundWire or BentTube of Standard.Sections along it (Placement { along: lines.Lead }).";

    private const string RetiredPipingMessage = "PipingSystem has been removed. Pipes are now parts of an ordinary Assembly: draw the route in a Concept Struct between the ports of the parts (Path3 Supply { from: Pump.Out; Corner Rise { at: A } to: Cooler.In }), "
        + "place a run along it (Use Standard.Piping; <Assembly Supply = PipeRun<spec: NPS_1_Sch40>> Placement { along: lines.Supply } </Assembly>), and ask for room round it (Require Clear => Clearance(Supply) >= 30mm).";

    private static FirmamentV2SourceSpan? RetiredPiping(DocumentSyntax document) =>
        FirmamentSyntaxTraversal.Statements(document).OfType<DirectiveSyntax>().FirstOrDefault(d => d.Kind == DirectiveKind.Schema && d.Value is ReferenceSyntax { Name.Text: "Piping" })?.Value.Span
        ?? FirmamentSyntaxTraversal.Declarations(document).FirstOrDefault(d => d.Type.Name.Text == "PipingSystem")?.Type.Name.Span;

    private const string RetiredStructureMessage = "Structure, Node, Path, Member and Joint are now ordinary Firmament. Draw the lines in a Concept Struct (Line3 Rail { from: A; to: B }), "
        + "place parts along them in an Assembly (Placement { along: frame.Rail }), and join them with Interface<Contact> { kind: Welded; cut: Miter }. Use Standard.Sections; has the tubes and angles.";

    private static FirmamentV2SourceSpan? RetiredStructure(DocumentSyntax document) =>
        FirmamentSyntaxTraversal.Statements(document).OfType<DirectiveSyntax>().FirstOrDefault(d => d.Kind == DirectiveKind.Schema && d.Value is ReferenceSyntax { Name.Text: "Structural" })?.Value.Span
        ?? FirmamentSyntaxTraversal.Declarations(document).FirstOrDefault(d => d is { Type.Name.Text: "Structure", Body: not null }
            && d.Body.Statements.OfType<DeclarationSyntax>().Any(n => n.Type.Name.Text is "Node" or "Path"))?.Type.Name.Span;

    internal static FirmamentV2ValidationDiagnostic Located(string source, string code, string message, FirmamentV2SourceSpan span)
    {
        var prefix = source.AsSpan(0, span.Start);
        var line = 1; var column = 1;
        foreach (var character in prefix) { if (character == '\n') { line++; column = 1; } else column++; }
        return new(code, "fatal", message, Target: "document directive") { SourceSpan = span, Line = line, Column = column, Stage = "frontend admission" };
    }

    private static FirmamentFrontendSchema? DetectDistinctFrontend(string source) =>
        FirmamentSyntaxParser.Parse(source).Document is var document && FirmamentSyntaxTraversal.Declarations(document).Any(d=>d.Type.Name.Text=="LinearElastic" && d.Modifiers.Any(m=>m.Name.Text is "Analysis" or "analysis"))
            && Assembly.AssemblyAnalyses.Of(document).Count == 0 ? FirmamentFrontendSchema.Analysis :
        Aetheris.Surfacing.SculptingAuthoring.IsSculptingSource(source) ? FirmamentFrontendSchema.Sculpting :
        Garment.GarmentAuthoring.HasRoot(source) ? FirmamentFrontendSchema.Garment :
        WireFormAuthoring.IsWireFormSource(source) ? FirmamentFrontendSchema.WireForm :
        CircularSweepAuthoring.IsSweepSource(source) ? FirmamentFrontendSchema.Sweep :
        SectionChainAuthoringParser.IsSectionChainSource(source) ? FirmamentFrontendSchema.SectionChain : null;
}
