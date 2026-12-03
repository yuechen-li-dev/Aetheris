using System.Diagnostics;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Surfacing;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.SheetMetal;

public sealed record AuthoredSheetBaseSpec(string Name, double Width, double Depth)
{
    /// <summary>Physical lower-skin origin of the rectangular base in authored coordinates.</summary>
    public Point3D Origin { get; init; } = Point3D.Origin;
}
public sealed record AuthoredSheetFlangeSpec(
    string Name, string ParentRegion, string EdgeName, double Length, double AngleRadians,
    double InsideRadius, SheetBendDirection Direction, SheetCornerPolicy CornerPolicy,
    SheetReliefPolicy ReliefPolicy, double? ReliefWidth = null, double? ReliefDepth = null,
    double? SpanLength = null, double SpanOffset = 0d,
    AuthoredSheetTerminationSpec? StartTermination = null, AuthoredSheetTerminationSpec? EndTermination = null);
public sealed record AuthoredSheetTerminationSpec(
    SheetBendTerminationTreatment Treatment,double? Setback=null,double? Depth=null,double? Radius=null);
public sealed record AuthoredSheetCutSpec(
    string Name, string RegionName, SheetFeatureKind Kind, double X, double Y,
    double? Diameter, double? Width, double? Length, bool ExactCapsule = false)
{
    public ResolvedProfile2D? Profile { get; init; }
}
public sealed record SheetMetalConstructionSpec(
    string Name, double Thickness, string? Material, double KFactor, AuthoredSheetBaseSpec Base,
    IReadOnlyList<AuthoredSheetFlangeSpec> Flanges, IReadOnlyList<AuthoredSheetCutSpec> Cuts,
    SheetMetalProvenanceCategory Authority, bool LegacySyntax = false, string? SatisfiesConcept = null)
{
    /// <summary>Compile-time semantic layout erased after it resolves exact authored cuts.</summary>
    public SheetMetalSemanticLayout SemanticLayout { get; init; } = SheetMetalSemanticLayout.Empty;
    /// <summary>Manufacturing-authoritative semantic PMI and engineer annotations.</summary>
    public SheetMetalManufacturingDefinition Manufacturing { get; init; } = SheetMetalManufacturingDefinition.Empty;
}

/// <summary>
/// Bounded high-level authored Sheet Metal compiler. It deliberately consumes only
/// Firmament declarations; imported/recovered geometry is not accepted by this path.
/// </summary>
internal static class AuthoredSheetMetalCompiler
{
    public static SheetMetalAuthoringResult Compile(string source, string sourcePath, string? originalSource=null)
    {
        var parseStarted=Stopwatch.GetTimestamp();
        var diagnostics = new List<SheetMetalDiagnostic>();
        var binding = new FirmamentDomainBinding(source,sourcePath,"SheetMetal",new HashSet<string>(StringComparer.Ordinal) { "Hole","Cut" },
            originalSource, ownsProfileEdit: d => d.Type.Name.Text is "CornerProfile" or "EdgeProfile" or "ProfileDelta");
        if(binding.Diagnostics.Any(d=>d.Severity is "error" or "fatal"))return new(false,null,null,null,SheetMetalSyntaxDiagnostics.Binding(binding));
        source=binding.Source;
        var unresolvedDirective=binding.Document.Statements.OfType<DirectiveSyntax>().FirstOrDefault(d=>d.Kind!=DirectiveKind.Schema);
        if(unresolvedDirective is not null)return new(false,null,null,null,[SheetMetalSyntaxDiagnostics.At(binding,"sheetmetal-module-reference-unresolved",
            "This sheet module contains an unresolved include/Use directive. Resolve supported domain libraries or load external modules through their owning project loader; imports cannot be ignored.",unresolvedDirective.Span)]);
        foreach(var requirement in binding.Document.Statements.OfType<DeclarationSyntax>().Where(d=>d.Type.Name.Text=="Require" && d.Body is null))
            if(!binding.CheckRequirement(requirement))return new(false,null,null,null,SheetMetalSyntaxDiagnostics.Binding(binding));
        foreach(var statement in binding.Document.Statements)
        {
            if(statement is DirectiveSyntax { Kind:DirectiveKind.Schema })continue;
            if(statement is DeclarationSyntax declaration && (declaration.Type.Name.Text is "SheetMetal" or "Concept" or "Manufacturing" or "Pmi" or "Base" or "Flange" or "Hole" or "Cut"
                || declaration.Type.Name.Text=="Struct" && declaration.Modifiers.Any(m=>m.Name.Text=="Concept")
                || SheetMetalSemanticLayoutParser.OwnsDeclaration(declaration.Type.Name.Text) || binding.OwnsProfileData(declaration) || binding.OwnsData(declaration)))continue;
            return new(false,null,null,null,[SheetMetalSyntaxDiagnostics.At(binding,"sheetmetal-statement-unknown",
                $"Unsupported statement '{(statement as DeclarationSyntax)?.Type.Name.Text ?? "expression"}' in the sheet module. Material operations require a sheet owner; shared construction data keeps its profile/data owner.",statement.Span)]);
        }
        var modelStyleHole=FirmamentSyntaxTraversal.Declarations(binding.Document).FirstOrDefault(d=>d.Type.Name.Text=="Hole" && d.Type.Arguments.Count>0);
        if(modelStyleHole is not null)return new(false,null,null,null,[SheetMetalSyntaxDiagnostics.At(binding,"sheetmetal-hole-domain-syntax",
            $"Sheet Metal holes target planar regions: use Hole {modelStyleHole.Name?.Text ?? "Mount"} {{ on: region; center: Point2(x, y); diameter: length }}. Model-domain Hole<Shaft>/face selectors are not sheet operations.",modelStyleHole.Span)]);
        var modelStyleDatum=FirmamentSyntaxTraversal.Declarations(binding.Document).Where(d=>d.Type.Name.Text=="Pmi")
            .SelectMany(d=>d.Body?.Statements.OfType<DeclarationSyntax>()??[]).FirstOrDefault(d=>d.Type.Name.Text=="Datum");
        if(modelStyleDatum is not null)return new(false,null,null,null,[SheetMetalSyntaxDiagnostics.At(binding,"sheetmetal-pmi-domain-syntax",
            $"Sheet Metal PMI uses DatumFeature {modelStyleDatum.Name?.Text ?? "A"} {{ target: namedRegion }}, rather than Model-domain Datum/axis-face selectors.",modelStyleDatum.Span)]);
        var syntaxErrors = new List<string>();
        var owners = binding.Document.Statements.OfType<DeclarationSyntax>()
            .Where(d => d.Type.Name.Text == "SheetMetal" && d.Body is not null && d.Modifiers.Count == 0).ToArray();
        if (owners.Length != 1) return Fail($"Expected one concrete SheetMetal document; found {owners.Length}.");
        var owner = owners[0];
        if (owner.Body is null || owner.Name is null) return Fail("Expected one named SheetMetal document.");
        var documentName = owner.Name.Text;
        var root = new FirmamentSyntaxFields(owner with { Annotation = null,
            Body = owner.Body with { Statements = owner.Body.Statements.OfType<FieldSyntax>().Cast<StatementSyntax>().ToArray() } }, syntaxErrors,bind:binding.Nominal);
        if (!root.Measure("Thickness", "mm", out var thickness) || thickness <= 0)
            return Fail("Thickness must be a positive millimetre value.");
        var material = root.Reference("Material");
        var k = root.Number("KFactor", "", SheetMetalFlattenPolicy.Default.KFactor);
        if (!double.IsFinite(k) || k is < 0 or > 1) return Fail("KFactor must be between zero and one.");
        var legacyBaseValue = root.Take("Base");
        var intent = root.Reference("Intent");
        var selectedRelease=root.Reference("Manufacturing");
        if(owner.Clauses.Count>0)return Fail("SheetMetal does not admit header placements; its geometry owns named planar regions.","firmament-v2-placement-unsupported");
        if (intent is not (null or "Authored" or "Reconstructed" or "Manufacturing")
            && !binding.Document.Statements.OfType<DeclarationSyntax>().Any(d => d.Type.Name.Text == "Struct"
                && d.Modifiers.Any(m => m.Name.Text == "Concept") && d.Name?.Text == intent))
            return Fail("Intent requires Authored, Reconstructed, Manufacturing or a declared Concept Struct layout.");
        root.Complete();
        var sheetScopes=binding.Document.Statements.OfType<DeclarationSyntax>().Where(d=>d.Type.Name.Text=="SheetMetal" && d.Body is not null).ToArray();
        foreach(var scope in sheetScopes.Where(s=>s!=owner))
            new FirmamentSyntaxFields(scope with { Body=scope.Body! with { Statements=scope.Body.Statements.OfType<FieldSyntax>().Cast<StatementSyntax>().ToArray() } },syntaxErrors).Complete();
        foreach (var statement in sheetScopes.SelectMany(scope=>scope.Body!.Statements).Where(s => s is not FieldSyntax))
            if (statement is not DeclarationSyntax declaration || !(declaration.Type.Name.Text is "Base" or "Flange" or "Hole" or "Cut" or "Manufacturing" or "Pmi"
                || SheetMetalSemanticLayoutParser.OwnsDeclaration(declaration.Type.Name.Text) || binding.OwnsProfileData(declaration) || binding.OwnsData(declaration)))
                syntaxErrors.Add($"sheetmetal-statement-unknown: Unknown statement in SheetMetal '{owner.Name?.Text}': {(statement as DeclarationSyntax)?.Type.Name.Text ?? "expression"}.");
        var legacyBase = legacyBaseValue is not null;
        AuthoredSheetBaseSpec? baseSpec;
        var bases = Blocks(binding, "Base", syntaxErrors);
        if (bases.Count > 1 || legacyBase && bases.Count > 0)
            return Fail("Declare exactly one Base; do not combine the legacy Base field with a named Base.", "sheetmetal-base-duplicate");
        if (legacyBaseValue is CallSyntax { Target: ReferenceSyntax { Name.Text: "Rectangle" }, Arguments.Count: 2 } rectangle
            && rectangle.Arguments.All(a => a.Name is null && a.Default is null)
            && FirmamentSyntaxValues.TryMeasure(rectangle.Arguments[0].Value, "mm", out var w)
            && FirmamentSyntaxValues.TryMeasure(rectangle.Arguments[1].Value, "mm", out var d))
            baseSpec = new("Base", w, d);
        else if (legacyBaseValue is not null)
            baseSpec = SheetMetalProfileBinding.Base(source, "Base", legacyBaseValue, Point3D.Origin, syntaxErrors, binding);
        else
        {
            var named = bases.SingleOrDefault();
            baseSpec = named is null ? null : SheetMetalProfileBinding.Base(source, named.Name, named.Fields, syntaxErrors,binding);
        }
        if (baseSpec is null || baseSpec.Width <= 0 || baseSpec.Depth <= 0)
            return Fail(syntaxErrors.Count > 0 ? string.Join("\n", syntaxErrors) : "A positive rectangular base Profile is required.", "sheetmetal-base-profile-invalid");

        // Attachment paths are resolved fully by the semantic-layout pass after
        // all region dimensions are known.  This small pre-scan exists only so
        // Flange.From capability checking can admit their public member names.
        var declaredAttachmentPaths=Blocks(binding,"AttachmentPath")
            .Select(b=>(Block:b,On:b.Fields.Reference("On")?.Split('.')))
            .Where(x=>x.On is { Length:2 }).Select(x=>$"{x.On![0]}.{x.Block.Name}").ToHashSet(StringComparer.Ordinal);
        var deltaDeclarations=SemanticProfileDeltaParser.ParseDeclarations(DeltaDeclarations(binding.Document),binding.Nominal);
        var traceErrors = new List<string>();
        var traces = SheetMetalEdgeTraceParser.Parse(binding, traceErrors);
        if (traceErrors.Count > 0)
            return Fail(string.Join("\n", traceErrors), "sheetmetal-edge-trace-invalid");
        foreach (var trace in traces)
            foreach (var exposure in trace.Exposures)
                declaredAttachmentPaths.Add($"{trace.Region}.{exposure.Path}");
        foreach(var delta in deltaDeclarations.Deltas)
        {
            var region=delta.OwnerPath.Split('.')[0];
            foreach(var exposure in delta.Exposures.Where(exposure=>exposure.Capabilities.Contains("FlangeAttachable",StringComparer.OrdinalIgnoreCase)))
                declaredAttachmentPaths.Add($"{region}.{exposure.Path.Split('.').Last()}");
        }

        var flanges = new List<AuthoredSheetFlangeSpec>();
        foreach (var block in Blocks(binding, "Flange", syntaxErrors))
        {
            var from = Token(block, "From")?.Split('.');
            var hasLength = Scalar(block, "Length", "mm", out var length) || Scalar(block, "Height", "mm", out length);
            var hasRadius = Scalar(block, "InsideRadius", "mm", out var radius) || Scalar(block, "Radius", "mm", out radius);
            if (from is not { Length: 2 } || !hasLength || !Scalar(block, "Angle", "deg", out var degrees) || !hasRadius)
                return Fail($"Flange '{block.Name}' requires From, Length/Height, Angle, and InsideRadius/Radius.");
            var parentName=from[0];var authoredMember=from[1];
            if(parentName.Equals(baseSpec.Name,StringComparison.OrdinalIgnoreCase)&&authoredMember.Equals("Center",StringComparison.OrdinalIgnoreCase))
                return Fail($"`{parentName}.Center` has capability PointCapable; `Flange.From` requires FlangeAttachable SheetEdge. Available public edge members: Front, Right, Rear, Left.","sheetmetal-incompatible-edge-capability");
            var available=parentName.Equals(baseSpec.Name,StringComparison.OrdinalIgnoreCase)?SheetMetalConceptPaths.AvailableMembers("SheetRegion.Rectangle"):SheetMetalConceptPaths.AvailableMembers("SheetFlange");
            var isAttachmentPath=declaredAttachmentPaths.Contains($"{parentName}.{authoredMember}");
            var allowed=isAttachmentPath||parentName.Equals(baseSpec.Name,StringComparison.OrdinalIgnoreCase)
                ? new[]{"Front","Right","Rear","Left"}.Contains(authoredMember,StringComparer.OrdinalIgnoreCase)
                : new[]{"Outer","Top"}.Contains(authoredMember,StringComparer.OrdinalIgnoreCase);
            if(isAttachmentPath)allowed=true;
            if(!allowed)return Fail($"`{parentName}.{authoredMember}` is not a FlangeAttachable public member. Available public members: {string.Join(", ",available)}.","sheetmetal-concept-member-not-exposed");
            var directionToken = Token(block, "Direction")?.ToLowerInvariant();
            if (directionToken is not (null or "up" or "down")) return Fail($"Flange '{block.Name}' Direction requires Up or Down.", "sheetmetal-flange-direction-invalid");
            var direction = directionToken == "down" ? SheetBendDirection.Down : SheetBendDirection.Up;
            var cornerToken = Token(block, "Corner")?.ToLowerInvariant();
            if (cornerToken is not (null or "open" or "miter" or "mitered" or "relief")) return Fail($"Flange '{block.Name}' Corner requires Open, Miter or Relief.", "sheetmetal-flange-corner-invalid");
            var corner = cornerToken switch
            {
                "miter" or "mitered" => SheetCornerPolicy.Mitered,
                "relief" => SheetCornerPolicy.Relief,
                _ => SheetCornerPolicy.Open
            };
            var reliefToken = Token(block, "Relief")?.ToLowerInvariant();
            if (reliefToken is not (null or "none" or "auto" or "rectangular" or "rectangle" or "round")) return Fail($"Flange '{block.Name}' Relief requires None, Auto, Rectangular or Round.", "sheetmetal-flange-relief-invalid");
            var relief = reliefToken switch { "auto" => SheetReliefPolicy.Auto, "rectangular" or "rectangle" => SheetReliefPolicy.Rectangular, "round" => SheetReliefPolicy.Round, _ => SheetReliefPolicy.None };
            Scalar(block, "ReliefWidth", "mm", out var reliefWidth);
            Scalar(block, "ReliefDepth", "mm", out var reliefDepth);
            var hasSpan=Scalar(block, "Span", "mm", out var spanLength);
            var hasSpanOffset=Scalar(block, "SpanOffset", "mm", out var spanOffset);
            AuthoredSheetTerminationSpec? Termination(string end)
            {
                var token=Token(block,$"{end}Termination");if(token is null)return null;
                var treatment=token.ToLowerInvariant() switch
                {
                    "natural" or "none"=>SheetBendTerminationTreatment.Natural,
                    "trimmed" or "trim"=>SheetBendTerminationTreatment.Trimmed,
                    "rounded" or "round"=>SheetBendTerminationTreatment.Rounded,
                    "auto"=>SheetBendTerminationTreatment.Auto,
                    _=>throw new FormatException($"Flange '{block.Name}' has unsupported {end}Termination '{token}'. Supported: Natural, Trimmed, Rounded, Auto.")
                };
                Scalar(block,$"{end}TerminationSetback","mm",out var setback);
                Scalar(block,$"{end}TerminationDepth","mm",out var depth);
                Scalar(block,$"{end}TerminationRadius","mm",out var terminationRadius);
                return new(treatment,setback>0?setback:null,depth>0?depth:null,terminationRadius>0?terminationRadius:null);
            }
            AuthoredSheetTerminationSpec? startTermination;AuthoredSheetTerminationSpec? endTermination;
            try{startTermination=Termination("Start");endTermination=Termination("End");}
            catch(FormatException ex){return Fail(ex.Message,"sheetmetal-bend-termination-treatment-invalid");}
            if(radius<0||degrees is <=0 or >=180)return Fail($"Flange '{block.Name}' has an invalid radius or bend angle.");
            if(length<=radius+thickness)return Fail($"Flange '{block.Name}' length {length:G6} mm is not greater than inside radius + thickness ({radius+thickness:G6} mm). Increase `{block.Name}` Height/Length above {radius+thickness:G6} mm.",legacyBase?"sheetmetal-firmament-invalid":SheetMetalDiagnosticCodes.FlangeBelowMinimum);
            if(hasSpan&&spanLength<=0)return Fail($"Flange '{block.Name}' Span must be positive when supplied.","sheetmetal-flange-span-invalid");
            if(hasSpanOffset&&!hasSpan)return Fail($"Flange '{block.Name}' SpanOffset requires Span.","sheetmetal-flange-span-invalid");
            if(isAttachmentPath&&(hasSpan||hasSpanOffset))return Fail($"Flange '{block.Name}' consumes bounded path '{parentName}.{authoredMember}'; put Span and SpanOffset on the AttachmentPath, not the flange.","sheetmetal-attachment-path-span-conflict");
            block.Fields.Complete();
            flanges.Add(new(block.Name, parentName, NormalizeEdge(authoredMember), length,
                degrees * Math.PI / 180d, radius, direction, corner, relief,
                reliefWidth > 0 ? reliefWidth : null, reliefDepth > 0 ? reliefDepth : null,
                spanLength > 0 ? spanLength : null, spanOffset,startTermination,endTermination));
        }
        // A flat blank is still a complete native SheetMetal part. Keeping it in
        // the same AIR is important for manufacturing and analysis parity; bends
        // are capabilities of a sheet-metal part, not a validity requirement.
        var duplicate = flanges.GroupBy(f => (f.ParentRegion.ToLowerInvariant(), f.EdgeName.ToLowerInvariant())).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            return Fail($"Multiple flanges target {duplicate.First().ParentRegion}.{duplicate.First().EdgeName}.", SheetMetalDiagnosticCodes.DuplicateFlange);
        if (flanges.Select(f => f.Name).Append(baseSpec.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != flanges.Count + 1)
            return Fail("Base and flange names must be unique.", SheetMetalDiagnosticCodes.ImpossibleTopology);
        foreach (var extension in binding.Document.Statements.OfType<DeclarationSyntax>()
            .Where(d => d.Type.Name.Text == "SheetMetal" && d.Modifiers.Any(m => m.Name.Text == "Extend")))
            if (extension.Name?.Text != documentName)
                return Fail($"Sheet Metal extension targets '{extension.Name?.Text}', but the specialized part is '{documentName}'.", "sheetmetal-extension-target-mismatch");

        var cuts = new List<AuthoredSheetCutSpec>();
        foreach (var block in Blocks(binding, "Hole", syntaxErrors))
        {
            var on = Token(block, "On");
            var at = Point(block, "Center");
            if (on is null || at is null || !Scalar(block, "Diameter", "mm", out var diameter) || diameter <= 0)
                return Fail($"Hole '{block.Name}' requires On, Center, and positive Diameter.");
            block.Fields.Complete();
            cuts.Add(new(block.Name, on, SheetFeatureKind.CircularHole, at.Value.X, at.Value.Y, diameter, null, null));
        }
        foreach (var block in Blocks(binding, "Cut", syntaxErrors))
        {
            var cut = SheetMetalProfileBinding.Cut(source, block.Name, block.Fields, syntaxErrors,binding);
            if (cut is not null) cuts.Add(cut);
        }
        if (syntaxErrors.Count > 0) return new(false,null,null,null,SheetMetalSyntaxDiagnostics.Codes(syntaxErrors,binding));

        var semanticStarted=Stopwatch.GetTimestamp();
        var semanticLayout=SheetMetalSemanticLayoutParser.Parse(baseSpec,flanges,cuts,binding,traces);
        var semanticMs=Stopwatch.GetElapsedTime(semanticStarted).TotalMilliseconds;
        if(!semanticLayout.IsSuccess)return new(false,null,null,null,semanticLayout.Diagnostics);
        var manufacturing = SheetMetalManufacturingParser.Parse(binding, documentName, baseSpec, flanges, semanticLayout.Layout, cuts.Concat(semanticLayout.GeneratedCuts).ToArray(), selectedRelease);
        if(!manufacturing.IsSuccess)return new(false,null,null,null,manufacturing.Diagnostics);
        cuts.AddRange(semanticLayout.GeneratedCuts);
        var duplicateCut=cuts.GroupBy(x=>x.Name,StringComparer.Ordinal).FirstOrDefault(x=>x.Count()>1);
        if(duplicateCut is not null)return Fail($"Semantic feature path '{duplicateCut.Key}' is declared more than once.","sheetmetal-semantic-duplicate-feature");

        var authority = intent == "Reconstructed" ? SheetMetalProvenanceCategory.Reconstructed : SheetMetalProvenanceCategory.Authored;
        var concept = FirmamentSyntaxValues.Reference(owner.Annotation);
        if (owner.Annotation is not null && concept is null) return Fail("SheetMetal requires a named Concept contract after ':'.");
        var spec = new SheetMetalConstructionSpec(documentName, thickness, material, k, baseSpec, flanges, cuts, authority, legacyBase,concept)
        { SemanticLayout=semanticLayout.Layout, Manufacturing=manufacturing.Definition };
        if(concept is not null)
        {
            var members=new Dictionary<string,string>(StringComparer.Ordinal) { [baseSpec.Name]="SheetRegion",["Flat"]="FlatPattern" };
            foreach(var flange in flanges){ members[flange.Name]="SheetFlange";members[flange.Name+"Bend"]="SheetBend"; }
            foreach(var cut in cuts)members[cut.Name]="SheetCut";
            foreach(var pattern in semanticLayout.Layout.Patterns)members[pattern.Name]="SheetPattern";
            if(!binding.CheckContract(concept,members,documentName,owner.Span))return new(false,null,null,null,SheetMetalSyntaxDiagnostics.Binding(binding));
        }
        var parseMs=Stopwatch.GetElapsedTime(parseStarted).TotalMilliseconds;var formedStarted=Stopwatch.GetTimestamp();var lowered = AuthoredSheetMetalLowering.Lower(spec, sourcePath);var formedMs=Stopwatch.GetElapsedTime(formedStarted).TotalMilliseconds;
        if (!lowered.IsSuccess || lowered.Part is null) return new(false, spec, null, null, lowered.Diagnostics);
        var flatStarted=Stopwatch.GetTimestamp();var flat = SheetMetalFlattener.Flatten(lowered.Part);var flatMs=Stopwatch.GetElapsedTime(flatStarted).TotalMilliseconds;
        diagnostics.AddRange(lowered.Diagnostics); diagnostics.AddRange(flat.Diagnostics);
        return new(flat.Status is not FlatPatternStatus.Unsupported and not FlatPatternStatus.Overlapping, spec, lowered.Part, flat, diagnostics,new(parseMs,formedMs,flatMs,semanticMs)) { TemplateInstantiations=binding.Instantiations };

        SheetMetalAuthoringResult Fail(string message, string code = "sheetmetal-firmament-invalid") =>
            new(false, null, null, null, [SheetMetalSyntaxDiagnostics.At(binding,code,message,binding.Document.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d=>d.Type.Name.Text=="SheetMetal")?.Span)]);
    }

    internal static IEnumerable<DeclarationSyntax> DeltaDeclarations(DocumentSyntax document) =>
        document.Statements.OfType<DeclarationSyntax>().Where(d=>d.Type.Name.Text=="ProfileDelta")
        .Concat(document.Statements.OfType<DeclarationSyntax>().Where(d=>d.Type.Name.Text=="SheetMetal" || d.Type.Name.Text=="Struct" && d.Modifiers.Any(m=>m.Name.Text=="Concept"))
            .SelectMany(d=>d.Body?.Statements.OfType<DeclarationSyntax>()??[]).Where(d=>d.Type.Name.Text=="ProfileDelta"));

    private sealed record Block(string Name, FirmamentSyntaxFields Fields);
    private static IReadOnlyList<Block> Blocks(FirmamentDomainBinding binding, string keyword, List<string>? diagnostics = null) =>
        binding.Document.Statements.OfType<DeclarationSyntax>().Where(d=>d.Type.Name.Text=="SheetMetal")
            .SelectMany(d=>d.Body?.Statements.OfType<DeclarationSyntax>()??[])
            .Concat(binding.Document.Statements.OfType<DeclarationSyntax>())
            .Concat(binding.Document.Statements.OfType<DeclarationSyntax>().Where(d=>d.Type.Name.Text=="Struct" && d.Modifiers.Any(m=>m.Name.Text=="Concept"))
                .SelectMany(d=>d.Body?.Statements.OfType<DeclarationSyntax>()??[]).Where(d=>d.Type.Name.Text=="AttachmentPath"))
            .Where(d => d.Type.Name.Text == keyword && d.Name is not null && d.Body is not null)
            .Select(d =>
            {
                var fields=new FirmamentSyntaxFields(d,diagnostics ?? [],bind:binding.Nominal);
                var identity=d.Type.Name.Text is "Hole" or "Cut"?fields.Reference("PatternIdentity"):null;
                return new Block(identity ?? d.Name!.Text,fields);
            }).ToArray();
    private static bool Scalar(Block block, string name, string? unit, out double value)
    {
        value = 0;
        var expression = block.Fields.Take(name);
        if (expression is null) return false;
        if (FirmamentSyntaxValues.TryMeasure(expression, unit ?? "", out value)) return true;
        block.Fields.Invalid(name); return false;
    }
    private static string? Token(Block block, string name) => block.Fields.Reference(name);
    private static (double X, double Y)? Point(Block block, string name) => SheetMetalProfileBinding.Point(block.Fields.Take(name));
    private static string NormalizeEdge(string edge) => edge.Equals("Top", StringComparison.OrdinalIgnoreCase) ? "Outer" : edge;
}

internal sealed record AuthoredSheetLoweringResult(bool IsSuccess, SheetMetalPartIr? Part, IReadOnlyList<SheetMetalDiagnostic> Diagnostics);

internal static class AuthoredSheetMetalLowering
{
    private sealed record EdgeFrame(Point3D A, Point3D B, Vector3D Outward);
    private sealed record RegionFrame(string Name, Point3D A, Point3D B, Vector3D Outward, Vector3D Normal, double Length)
    {
        public Point3D OuterA => A + Outward * Length;
        public Point3D OuterB => B + Outward * Length;
    }
    private sealed record Patch(string Id, SheetRegionKind Kind, IReadOnlyList<Point3D> Positive, IReadOnlyList<Point3D> Negative,
        SurfaceGeometry PositiveSurface, SurfaceGeometry NegativeSurface, Point3D? CylinderCenter = null, Vector3D? CylinderAxis = null,
        SheetPlaneReference? Plane = null,PlanarContour2? ExactContour = null,
        string? BendParentId = null, string? BendChildId = null);

    public static AuthoredSheetLoweringResult Lower(SheetMetalConstructionSpec spec, string sourcePath)
    {
        var diagnostics = new List<SheetMetalDiagnostic>();
        var source = new SheetSourceBinding("Firmament declaration", "sole construction authority", [], [], sourcePath);
        var evidence = new[] { new SheetEvidence(SheetEvidenceKind.Authored, "source-independent-construction", "All dimensions, adjacency, cuts, corners, and bend policy come from this Firmament source.") };
        var regions = new List<SheetRegionIr>(); var bends = new List<SheetBendIr>(); var features = new List<SheetFeatureIr>();
        var attachmentPaths = new List<SheetAttachmentPathIr>();
        var corners = new List<SheetMetalCornerIr>(); var reliefs = new List<SheetMetalReliefIr>(); var correspondence = new List<SheetMetalCorrespondence>();
        var patches = new List<Patch>(); var frames = new Dictionary<string, RegionFrame>(StringComparer.OrdinalIgnoreCase);
        var stableRegions = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) { [spec.Base.Name] = spec.LegacySyntax ? "region-base" : spec.Base.Name };
        foreach (var flange in spec.Flanges) stableRegions[flange.Name] = spec.LegacySyntax ? $"region-{flange.EdgeName.ToLowerInvariant()}-flange" : flange.Name;
        var t = spec.Thickness; var z = new Vector3D(0, 0, 1); var x = new Vector3D(1, 0, 0); var y = new Vector3D(0, 1, 0);
        var w = spec.Base.Width; var d = spec.Base.Depth; var mid = t / 2d;var origin=spec.Base.Origin;
        var baseEdges = new Dictionary<string, EdgeFrame>(StringComparer.OrdinalIgnoreCase)
        {
            ["Front"] = new(origin+new Vector3D(0,0,mid),origin+new Vector3D(w,0,mid),-y), ["Right"] = new(origin+new Vector3D(w,0,mid),origin+new Vector3D(w,d,mid),x),
            ["Rear"] = new(origin+new Vector3D(w,d,mid),origin+new Vector3D(0,d,mid),y), ["Left"] = new(origin+new Vector3D(0,d,mid),origin+new Vector3D(0,0,mid),-x)
        };

        var baseBoundary = new List<Point3D>();
        var edgeOrder = new[] { "Front", "Right", "Rear", "Left" };
        var baseCornerOrder = new[] { "FrontLeft", "FrontRight", "RearRight", "RearLeft" };
        var baseNotches = baseCornerOrder.Select(name => (spec.SemanticLayout.Corners ?? []).SingleOrDefault(c =>
            c.Region.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) && c.Corner.Equals(name, StringComparison.OrdinalIgnoreCase))).ToArray();
        var baseLandings = new Dictionary<string, EdgeFrame>(StringComparer.OrdinalIgnoreCase);
        double baseArea = w * d;
        // A notch consumes the incoming edge by A and the outgoing edge by B.
        // Opposite notches can overlap even when the four remaining edges fit.
        if ((baseNotches[0] is { } frontLeft && baseNotches[2] is { } rearRight &&
             frontLeft.SetbackB + rearRight.SetbackB >= w - 1e-8 && frontLeft.SetbackA + rearRight.SetbackA >= d - 1e-8)
            || (baseNotches[1] is { } frontRight && baseNotches[3] is { } rearLeft &&
                frontRight.SetbackA + rearLeft.SetbackA >= w - 1e-8 && frontRight.SetbackB + rearLeft.SetbackB >= d - 1e-8))
            return Failure("Opposite base corner notches overlap.", "sheetmetal-base-corner-overlap");
        for (var i = 0; i < edgeOrder.Length; i++)
        {
            var edgeName = edgeOrder[i];
            var edge = baseEdges[edgeName]; var flange = spec.Flanges.FirstOrDefault(f => f.ParentRegion.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) && f.EdgeName.Equals(edgeName, StringComparison.OrdinalIgnoreCase));
            var previous = Previous(edgeName); var next = Next(edgeName);
            var atStart = spec.Flanges.Any(f => f.ParentRegion.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) && f.EdgeName.Equals(previous, StringComparison.OrdinalIgnoreCase));
            var atEnd = spec.Flanges.Any(f => f.ParentRegion.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) && f.EdgeName.Equals(next, StringComparison.OrdinalIgnoreCase));
            var edgeLength = (edge.B - edge.A).Length;
            var gapStart = flange is null || !atStart ? 0 : CornerGap(flange, spec.Flanges.First(f => f.ParentRegion.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) && f.EdgeName.Equals(previous, StringComparison.OrdinalIgnoreCase)), t);
            var gapEnd = flange is null || !atEnd ? 0 : CornerGap(flange, spec.Flanges.First(f => f.ParentRegion.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) && f.EdgeName.Equals(next, StringComparison.OrdinalIgnoreCase)), t);
            if(flange is not null)
            {
                // A child-region Profile corner owns its end outline explicitly.  The
                // generic manufacturing relief policy remains available at the shared
                // base corner, but must not silently shorten this authored flange edge.
                if((spec.SemanticLayout.Corners??[]).Any(c=>c.Region.Equals(flange.Name,StringComparison.OrdinalIgnoreCase)&&(c.Corner.Equals("OuterEnd",StringComparison.OrdinalIgnoreCase)||c.Corner.Equals("RootStart",StringComparison.OrdinalIgnoreCase))))gapStart=0;
                if((spec.SemanticLayout.Corners??[]).Any(c=>c.Region.Equals(flange.Name,StringComparison.OrdinalIgnoreCase)&&(c.Corner.Equals("OuterStart",StringComparison.OrdinalIgnoreCase)||c.Corner.Equals("RootEnd",StringComparison.OrdinalIgnoreCase))))gapEnd=0;
            }
            if (gapStart + gapEnd >= edgeLength - 1e-8) return Failure($"Corner trims consume base edge {spec.Base.Name}.{edgeName}.", SheetMetalDiagnosticCodes.ImpossibleTopology);
            var axis = Unit(edge.B - edge.A); var a = edge.A + axis * gapStart; var b = edge.B - axis * gapEnd;
            var startNotch = baseNotches[i];
            var endNotch = baseNotches[(i + 1) % edgeOrder.Length];
            var start = startNotch?.SetbackB ?? 0d;
            var end = endNotch?.SetbackA ?? 0d;
            if (start + end >= edgeLength - 1e-8)
                return Failure($"Corner notches consume base edge '{spec.Base.Name}.{edgeName}'.", "sheetmetal-base-corner-overlap");
            var landStart = edge.A + axis * start;
            var landEnd = edge.B - axis * end;
            if (startNotch is not null)
            {
                baseArea -= startNotch.SetbackA * startNotch.SetbackB;
                baseBoundary.Add(landStart - edge.Outward * startNotch.SetbackA);
                correspondence.Add(new(startNotch.CornerPath, "ProfileCorner", startNotch.CornerPath, $"flat-{startNotch.CornerPath}"));
            }
            if (baseBoundary.Count == 0 || !Same(baseBoundary[^1], landStart)) baseBoundary.Add(landStart);
            if (gapStart > start + 1e-8 && gapStart < edgeLength - end - 1e-8) baseBoundary.Add(a);
            if (gapEnd > end + 1e-8 && gapEnd < edgeLength - start - 1e-8 && !Same(baseBoundary[^1], b)) baseBoundary.Add(b);
            if (!Same(baseBoundary[^1], landEnd)) baseBoundary.Add(landEnd);
            if (startNotch is not null || endNotch is not null)
                baseLandings.Add(edgeName, new(landStart, landEnd, edge.Outward));
            if (flange is not null) baseEdges[edgeName] = new(a, b, edge.Outward);
        }
        baseBoundary = CleanLoop(baseBoundary);
        var basePlane = new SheetPlaneReference(origin+new Vector3D(0,0,mid), z, x, y, true);
        var baseId=stableRegions[spec.Base.Name];
        var notchedBaseProfile = baseLandings.Count == 0 ? null : PlanarContourKernel.ToResolvedProfile(
            PlanarContourKernel.FromPolygon(baseId, $"{baseId}[u,v]",
                baseBoundary.Select(point => (point.X - origin.X, point.Y - origin.Y)).ToArray(),
                "Authored base corner notches."));
        regions.Add(new(baseId, SheetRegionKind.Planar, Developable("Authored planar base."), basePlane, null, baseBoundary, baseArea, source, evidence));
        patches.Add(PlanePatch(baseId, SheetRegionKind.Planar, baseBoundary, z, t,basePlane));
        correspondence.Add(new(spec.Base.Name, "Region", baseId, $"flat-{baseId}"));

        var pending = new List<AuthoredSheetFlangeSpec>(spec.Flanges); var guard = 0;
        while (pending.Count > 0 && guard++ <= spec.Flanges.Count)
        {
            var progressed = false;
            foreach (var flange in pending.ToArray())
            {
                EdgeFrame? parentEdge = null; Vector3D parentNormal;
                var attachment=spec.SemanticLayout.AttachmentPaths?.SingleOrDefault(x=>x.Path.Equals($"{flange.ParentRegion}.{flange.EdgeName}",StringComparison.OrdinalIgnoreCase));
                if(attachment is not null)
                {
                    EdgeFrame? carrier=null;
                    if(attachment.Region.Equals(spec.Base.Name,StringComparison.OrdinalIgnoreCase)&&baseEdges.TryGetValue(attachment.CarrierEdge,out var baseCarrier)){carrier=baseCarrier;parentNormal=z;}
                    else if(frames.TryGetValue(attachment.Region,out var ownerFrame)&&attachment.CarrierEdge.Equals("Outer",StringComparison.OrdinalIgnoreCase)){carrier=new(ownerFrame.OuterA,ownerFrame.OuterB,ownerFrame.Outward);parentNormal=ownerFrame.Normal;}
                    else continue;
                    var carrierAxis=Unit(carrier.B-carrier.A);var pathCenter=Mid(carrier.A,carrier.B)+carrierAxis*attachment.SpanOffset-carrier.Outward*attachment.Inset;
                    parentEdge=new(pathCenter-carrierAxis*(attachment.Span/2d),pathCenter+carrierAxis*(attachment.Span/2d),carrier.Outward);
                    var ownerId=stableRegions.GetValueOrDefault(attachment.Region,attachment.Region);
                    if(attachment.ReleaseToCarrier&&attachment.Inset>1e-8)
                    {
                        var ownerIndex=regions.FindIndex(x=>x.StableId.Equals(ownerId,StringComparison.Ordinal));
                        var patchIndex=patches.FindIndex(x=>x.Id.Equals(ownerId,StringComparison.Ordinal));
                        if(ownerIndex<0||patchIndex<0)return Failure($"Attachment path '{attachment.Path}' could not locate owning planar region '{attachment.Region}'.","sheetmetal-attachment-path-owner");
                        var released=ReleaseToCarrier(regions[ownerIndex].Boundary3D,carrier,parentEdge);
                        if(released is null)return Failure($"Attachment path '{attachment.Path}' carrier is not an exact physical boundary segment of '{attachment.Region}'.","sheetmetal-attachment-path-release");
                        var ownerRegion=regions[ownerIndex];var releasedContour=ownerRegion.ExactContour is null?null:ReleaseContourToCarrier(ownerRegion.ExactContour,ownerRegion.Plane!,carrier,parentEdge,attachment.Path);
                        regions[ownerIndex]=ownerRegion with { Boundary3D=released,ApproximateArea=ownerRegion.ApproximateArea-attachment.Span*attachment.Inset,ExactContour=releasedContour };
                        patches[patchIndex]=PlanePatch(ownerId,SheetRegionKind.Planar,released,parentNormal,t,ownerRegion.Plane!,releasedContour);
                    }
                    attachmentPaths.Add(new(attachment.Path,ownerId,$"{attachment.Region}.{attachment.CarrierEdge}",parentEdge.A,parentEdge.B,carrierAxis,carrier.Outward,parentNormal,attachment.Inset,attachment.SpanOffset,
                        [SheetPathCapability.FlangeAttachable,SheetPathCapability.BendAttachable,SheetPathCapability.FeatureAttachable],source,
                        [new(SheetEvidenceKind.Authored,"bounded-attachment-path","Path geometry derives from its physical carrier, inset, span, and span offset without changing carrier identity.",attachment.Span)]));
                    correspondence.Add(new(attachment.Path,"AttachmentPath",attachment.Path,$"flat-{attachment.Path}"));
                }
                else if (flange.ParentRegion.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) && baseEdges.TryGetValue(flange.EdgeName, out var be)) { parentEdge = be; parentNormal = z; }
                else if (frames.TryGetValue(flange.ParentRegion, out var pf) && flange.EdgeName.Equals("Outer", StringComparison.OrdinalIgnoreCase)) { parentEdge = new(pf.OuterA, pf.OuterB, pf.Outward); parentNormal = pf.Normal; }
                else continue;
                progressed = true; pending.Remove(flange);
                var edge = parentEdge; var axis = Unit(edge.B - edge.A);
                if(flange.SpanLength is { } span)
                {
                    var available=(edge.B-edge.A).Length;if(span>available+1e-8||Math.Abs(flange.SpanOffset)>(available-span)/2d+1e-8)
                        return Failure($"Flange '{flange.Name}' Span {span:G9} mm with offset {flange.SpanOffset:G9} mm does not fit parent edge length {available:G9} mm.","sheetmetal-flange-span-invalid");
                    var spanCenter=Mid(edge.A,edge.B)+axis*flange.SpanOffset;edge=new(spanCenter-axis*(span/2d),spanCenter+axis*(span/2d),edge.Outward);
                }
                var sign = flange.Direction == SheetBendDirection.Down ? -1d : 1d;
                var rMid = flange.InsideRadius + t / 2d; var angle = flange.AngleRadians;
                var tangentA = edge.A + edge.Outward * (rMid * Math.Sin(angle)) + parentNormal * (sign * rMid * (1 - Math.Cos(angle)));
                var tangentB = edge.B + edge.Outward * (rMid * Math.Sin(angle)) + parentNormal * (sign * rMid * (1 - Math.Cos(angle)));
                var direction = Unit(edge.Outward * Math.Cos(angle) + parentNormal * (sign * Math.Sin(angle)));
                var normal = Unit(parentNormal * Math.Cos(angle) - edge.Outward * (sign * Math.Sin(angle)));
                var frame = new RegionFrame(flange.Name, tangentA, tangentB, direction, normal, flange.Length); frames[flange.Name] = frame;
                var tabs=spec.SemanticLayout.Tabs.Where(x=>x.Region.Equals(flange.Name,StringComparison.OrdinalIgnoreCase)&&x.Edge.Equals("Outer",StringComparison.OrdinalIgnoreCase)).ToArray();
                var steppedNotches=(spec.SemanticLayout.SteppedNotches??[]).Where(x=>x.Region.Equals(flange.Name,StringComparison.OrdinalIgnoreCase)&&x.Edge.Equals("Outer",StringComparison.OrdinalIgnoreCase)).ToArray();
                var profileDeltas=(spec.SemanticLayout.ProfileDeltas??[]).Where(x=>x.Region.Equals(flange.Name,StringComparison.OrdinalIgnoreCase)&&x.Edge.Equals("Outer",StringComparison.OrdinalIgnoreCase)).ToArray();
                var cornerPrograms=(spec.SemanticLayout.Corners??[]).Where(x=>x.Region.Equals(flange.Name,StringComparison.OrdinalIgnoreCase)).ToArray();
                var rootStartProgram=cornerPrograms.SingleOrDefault(x=>x.Corner.Equals("RootStart",StringComparison.OrdinalIgnoreCase));
                var rootEndProgram=cornerPrograms.SingleOrDefault(x=>x.Corner.Equals("RootEnd",StringComparison.OrdinalIgnoreCase));
                var outerStartProgram=cornerPrograms.SingleOrDefault(x=>x.Corner.Equals("OuterStart",StringComparison.OrdinalIgnoreCase));
                var outerEndProgram=cornerPrograms.SingleOrDefault(x=>x.Corner.Equals("OuterEnd",StringComparison.OrdinalIgnoreCase));
                var bendSemanticId=spec.LegacySyntax?$"bend-{flange.EdgeName.ToLowerInvariant()}":$"{flange.Name}Bend";
                (AuthoredSheetTerminationSpec Authored,SheetBendTerminationTreatment Resolved,double Setback,double Depth,double? Radius,SemanticProfileDeltaIr? Delta,SheetMetalSemanticCornerProfile? Corner) ResolveTermination(AuthoredSheetTerminationSpec authored,SheetBendEnd bendEnd)
                {
                    var resolved=authored.Treatment==SheetBendTerminationTreatment.Auto?SheetBendTerminationTreatment.Rounded:authored.Treatment;
                    double? radius=resolved==SheetBendTerminationTreatment.Rounded?(authored.Radius??Math.Min(flange.InsideRadius,Math.Min(flange.Length/4d,(edge.B-edge.A).Length/4d))):null;
                    var setback=authored.Setback??radius??t;var depth=authored.Depth??radius??t;
                    if(!double.IsFinite(setback)||!double.IsFinite(depth)||setback<=0||depth<=0||setback>=flange.Length-1e-8||depth>=(edge.B-edge.A).Length-1e-8||radius is <=0)
                        throw new InvalidOperationException($"{bendSemanticId}.{bendEnd}Termination has no safe bounded {resolved} treatment: setback={setback:G9}, depth={depth:G9}, radius={radius:G9}; the treatment must remain inside the finite root and adjacent flange profile.");
                    if(authored.Treatment==SheetBendTerminationTreatment.Auto&&radius<t/2d)
                        throw new InvalidOperationException($"{bendSemanticId}.{bendEnd}Termination Auto refused: no rounded candidate with radius at least {t/2d:G9} mm fits the bounded root neighborhood.");
                    if(resolved==SheetBendTerminationTreatment.Natural)return(authored,resolved,0,0,null,null,null);
                    var path=$"{bendSemanticId}.{bendEnd}Termination";var finish=$"{path}.Finish";
                    var levels=new[]{new SemanticProfileDeltaLevelIr("Carrier",$"{path}.Carrier",0,"Sheet Metal bend termination"),new SemanticProfileDeltaLevelIr("Trimmed",$"{path}.Trimmed",depth,"Sheet Metal bend termination")};
                    SemanticProfileDeltaMemberIr[] members=resolved==SheetBendTerminationTreatment.Rounded
                        ?[new("EnterRound",$"{path}.EnterRound",SemanticProfileDeltaMemberKind.Round,setback,"Trimmed",null,[],"Sheet Metal bend termination",radius),new("Return",$"{path}.Return",SemanticProfileDeltaMemberKind.Step,0,"Carrier",null,[],"Sheet Metal bend termination")]
                        :[new("Enter",$"{path}.Enter",SemanticProfileDeltaMemberKind.Diagonal,setback,"Trimmed",null,[],"Sheet Metal bend termination"),new("Return",$"{path}.Return",SemanticProfileDeltaMemberKind.Step,0,"Carrier",null,[],"Sheet Metal bend termination")];
                    var anchor=new SemanticEdgeAnchorIr(bendEnd==SheetBendEnd.Start?SemanticEdgeAnchorKind.FromStart:SemanticEdgeAnchorKind.FromEnd,0);
                    var delta=new SemanticProfileDeltaIr($"{bendEnd}Termination",path,anchor,-1,levels,members,"Sheet Metal bend/root termination treatment");
                    var operation=resolved==SheetBendTerminationTreatment.Rounded?"Round":"NotchCorner";
                    var corner=resolved==SheetBendTerminationTreatment.Rounded
                        ?new SheetMetalSemanticCornerProfile(path,finish,flange.Name,bendEnd==SheetBendEnd.Start?"RootStart":"RootEnd",operation,radius!.Value,radius.GetValueOrDefault())
                        :new SheetMetalSemanticCornerProfile(path,finish,flange.Name,bendEnd==SheetBendEnd.Start?"RootStart":"RootEnd",operation,bendEnd==SheetBendEnd.Start?depth:setback,bendEnd==SheetBendEnd.Start?setback:depth);
                    return(authored,resolved,setback,depth,radius,delta,corner);
                }
                (AuthoredSheetTerminationSpec Authored,SheetBendTerminationTreatment Resolved,double Setback,double Depth,double? Radius,SemanticProfileDeltaIr? Delta,SheetMetalSemanticCornerProfile? Corner)? startTermination=null,endTermination=null;
                try
                {
                    if(flange.StartTermination is not null)startTermination=ResolveTermination(flange.StartTermination,SheetBendEnd.Start);
                    if(flange.EndTermination is not null)endTermination=ResolveTermination(flange.EndTermination,SheetBendEnd.End);
                }
                catch(InvalidOperationException ex){return Failure(ex.Message,"sheetmetal-bend-termination-auto-refused");}
                if(startTermination is { Resolved: SheetBendTerminationTreatment.Rounded,Corner:not null }&&rootStartProgram is not null)return Failure($"Bend termination '{bendSemanticId}.StartTermination' conflicts with CornerProfile '{rootStartProgram.CornerPath}'; explicit overlapping semantic profile operations are not composed silently.","sheetmetal-bend-termination-conflict");
                if(endTermination is { Resolved: SheetBendTerminationTreatment.Rounded,Corner:not null }&&rootEndProgram is not null)return Failure($"Bend termination '{bendSemanticId}.EndTermination' conflicts with CornerProfile '{rootEndProgram.CornerPath}'; explicit overlapping semantic profile operations are not composed silently.","sheetmetal-bend-termination-conflict");
                rootStartProgram??=startTermination?.Corner;rootEndProgram??=endTermination?.Corner;
                ResolvedSemanticCornerProfileIr? ResolveCorner(SheetMetalSemanticCornerProfile? program)
                {
                    if(program is null)return null;
                    var length=(edge.B-edge.A).Length;var height=flange.Length;
                    SemanticCornerOperationIr operation=program.Operation.ToUpperInvariant() switch
                    {
                        "CHAMFER"=>new SemanticCornerChamferIr(program.OperationPath.Split('.').Last(),program.OperationPath,program.SetbackA,program.SetbackB,"SheetMetalSemanticLayout"),
                        "CUTBACK"=>new SemanticCornerCutbackIr(program.OperationPath.Split('.').Last(),program.OperationPath,program.SetbackA,program.SetbackB,"SheetMetalSemanticLayout"),
                        "TAPER"=>new SemanticCornerTaperIr(program.OperationPath.Split('.').Last(),program.OperationPath,program.SetbackA,program.SetbackB,"SheetMetalSemanticLayout"),
                        "NOTCHCORNER"=>new SemanticCornerNotchIr(program.OperationPath.Split('.').Last(),program.OperationPath,program.SetbackA,program.SetbackB,"SheetMetalSemanticLayout"),
                        "ROUND"=>new SemanticCornerRoundIr(program.OperationPath.Split('.').Last(),program.OperationPath,program.SetbackA,"SheetMetalSemanticLayout"),
                        _=>throw new InvalidOperationException()
                    };
                    var request=program.Corner.ToUpperInvariant() switch
                    {
                        "ROOTEND"=>new SemanticCornerProfileIr(program.CornerPath,program.CornerPath,$"{flange.Name}.Root",$"{flange.Name}.EndB",new(0,0),new(length,0),new(length,height),operation,$"{program.CornerPath}[u,v]","Sheet Metal Profile corner"),
                        "OUTERSTART"=>new SemanticCornerProfileIr(program.CornerPath,program.CornerPath,$"{flange.Name}.EndB",$"{flange.Name}.Outer",new(length,0),new(length,height),new(0,height),operation,$"{program.CornerPath}[u,v]","Sheet Metal Profile corner"),
                        "OUTEREND"=>new SemanticCornerProfileIr(program.CornerPath,program.CornerPath,$"{flange.Name}.Outer",$"{flange.Name}.EndA",new(length,height),new(0,height),new(0,0),operation,$"{program.CornerPath}[u,v]","Sheet Metal Profile corner"),
                        "ROOTSTART"=>new SemanticCornerProfileIr(program.CornerPath,program.CornerPath,$"{flange.Name}.EndA",$"{flange.Name}.Root",new(0,height),new(0,0),new(length,0),operation,$"{program.CornerPath}[u,v]","Sheet Metal Profile corner"),
                        _=>throw new InvalidOperationException()
                    };
                    var resolved=SemanticCornerProfileResolver.Resolve(request);
                    if(!resolved.IsSuccess)throw new InvalidOperationException($"CornerProfile '{program.CornerPath}' failed: {string.Join("; ",resolved.Diagnostics)}");
                    return resolved.Corner;
                }
                ResolvedSemanticCornerProfileIr? rootStartCorner;ResolvedSemanticCornerProfileIr? rootEndCorner;ResolvedSemanticCornerProfileIr? outerStartCorner;ResolvedSemanticCornerProfileIr? outerEndCorner;
                try{rootStartCorner=ResolveCorner(rootStartProgram);rootEndCorner=ResolveCorner(rootEndProgram);outerStartCorner=ResolveCorner(outerStartProgram);outerEndCorner=ResolveCorner(outerEndProgram);}
                catch(InvalidOperationException ex){return Failure(ex.Message,"sheetmetal-corner-profile-invalid");}
                var ownerLength=(edge.B-edge.A).Length;
                var outerAttachment=new SemanticEdgeProfileIr($"{flange.Name}.Outer",$"{flange.Name}.Outer",new(ownerLength,flange.Length),new(0,flange.Length),
                    tabs.Select(tab=>(SemanticEdgeFragmentIr)new SemanticEdgeTabIr(tab.Path.Split('.').Last(),tab.Path,
                        new(SemanticEdgeAnchorKind.CenteredAt,ownerLength-tab.Center),tab.Width,tab.Extension,-1,"SheetMetalSemanticLayout"))
                    .Concat(steppedNotches.Select(notch=>(SemanticEdgeFragmentIr)new SemanticEdgeSteppedNotchIr(notch.Path.Split('.').Last(),notch.Path,
                        new(SemanticEdgeAnchorKind.CenteredAt,ownerLength-notch.Center),notch.Width,notch.Depth,notch.ShoulderDepth,notch.OuterChamfer,notch.InnerChamfer,-notch.Side,"SheetMetalSemanticLayout")))
                    .Concat(profileDeltas.Select(delta=>(SemanticEdgeFragmentIr)ReverseDelta(delta.Program,ownerLength)))
                    .Concat((spec.SemanticLayout.TracedEdges ?? []).Where(trace => trace.Region.Equals(flange.Name, StringComparison.OrdinalIgnoreCase))
                        .Select(trace => trace.ForOuterTraversal(ownerLength))).ToArray(),
                    "SheetRegionLocal[u=OuterB->OuterA,v=material-left]","Sheet Metal semantic edge attachment");
                SemanticEdgeProfileResolution Edge(string edgeName,SemanticProfilePoint start,SemanticProfilePoint end,IReadOnlyList<SemanticEdgeFragmentIr> fragments,ResolvedSemanticCornerProfileIr? startCorner,ResolvedSemanticCornerProfileIr? endCorner)
                    =>SemanticEdgeProfileResolver.Resolve(new($"{flange.Name}.{edgeName}",$"{flange.Name}.{edgeName}",start,end,fragments,$"{flange.Name}.{edgeName}[u,v]","Sheet Metal profile edge"),
                        new(startCorner?.EdgeBConsumption??0,endCorner?.EdgeAConsumption??0,startCorner?.Source.CornerPath,endCorner?.Source.CornerPath));
                var rootEdge=Edge("Root",new(0,0),new(ownerLength,0),[],rootStartCorner,rootEndCorner);
                var endBEdge=Edge("EndB",new(ownerLength,0),new(ownerLength,flange.Length),[],rootEndCorner,outerStartCorner);
                var composed=SemanticEdgeProfileResolver.Resolve(outerAttachment,new(outerStartCorner?.EdgeBConsumption??0,outerEndCorner?.EdgeAConsumption??0,outerStartCorner?.Source.CornerPath,outerEndCorner?.Source.CornerPath));
                var endAEdge=Edge("EndA",new(0,flange.Length),new(0,0),[],outerEndCorner,rootStartCorner);
                var edgeFailures=new[]{rootEdge,endBEdge,composed,endAEdge}.Where(x=>!x.IsSuccess).SelectMany(x=>x.Diagnostics).ToArray();
                if(edgeFailures.Length>0)return Failure($"Profile edge composition for '{flange.Name}' failed: {string.Join("; ",edgeFailures)}","sheetmetal-edge-profile-invalid");
                Point3D Map((double X,double Y) point)=>tangentA+axis*point.X+direction*point.Y;
                var points=new List<Point3D>();
                var localCurves=new List<(string Id,LineArcProfileCurve2D Geometry,string Provenance)>();
                void Add(Point3D point){if(points.Count==0||(point-points[^1]).Length>1e-8)points.Add(point);}
                void AddEdge(SemanticEdgeProfileResolution profile)
                {
                    var descendants=profile.Profile!.OrderedMembers.SelectMany(member=>member.CurveDescendants).ToArray();
                    if(descendants.Length==0)return;
                    Add(Map(Start(descendants[0].Geometry)));
                    foreach(var descendant in descendants){localCurves.Add((descendant.StableId,descendant.Geometry,descendant.Provenance));Add(Map(End(descendant.Geometry)));}
                }
                void AddCorner(ResolvedSemanticCornerProfileIr? corner)
                {
                    if(corner is null)return;
                    Add(Map((corner.EdgeAEndpoint.X,corner.EdgeAEndpoint.Y)));
                    foreach(var descendant in corner.CurveDescendants){localCurves.Add((descendant.StableId,descendant.Geometry,descendant.Provenance));Add(Map(End(descendant.Geometry)));}
                }
                AddEdge(rootEdge);AddCorner(rootEndCorner);AddEdge(endBEdge);AddCorner(outerStartCorner);AddEdge(composed);AddCorner(outerEndCorner);AddEdge(endAEdge);AddCorner(rootStartCorner);
                if(points.Count>1&&(points[^1]-points[0]).Length<=1e-8)points.RemoveAt(points.Count-1);
                IReadOnlyList<Point3D> boundary=points;
                var exactContour=new PlanarContour2($"{flange.Name}.Profile",$"{flange.Name}[u,v]",new($"{flange.Name}.OuterLoop",true,localCurves.Select(x=>new PlanarContourSegment2(x.Id,x.Geometry,new(x.Id,flange.Name,x.Id,x.Provenance,$"{flange.Name}[u,v]"))).ToArray()),[],$"semantic Sheet Metal profile:{flange.Name}");
                foreach(var fragment in composed.Profile!.OrderedMembers.Where(member=>!member.IsGeneratedCarrier))
                    correspondence.Add(new(fragment.StableId,"EdgeFragment",fragment.StableId,$"flat-{fragment.StableId}"));
                foreach(var corner in new[]{rootStartCorner,rootEndCorner,outerStartCorner,outerEndCorner}.OfType<ResolvedSemanticCornerProfileIr>())
                    correspondence.Add(new(corner.Source.CornerPath,"ProfileCorner",corner.Source.CornerPath,$"flat-{corner.Source.CornerPath}"));
                var plane = new SheetPlaneReference(tangentA, normal, axis, direction, true);
                var flangeId=stableRegions[flange.Name];
                // The resolved exact contour is the material-region authority. It
                // already contains tabs, notches, ProfileDelta overlap/clipping, and
                // corner programs; reconstructing a signed feature-area ledger here
                // previously treated every ProfileDelta as a removal.
                var materialArea=PlanarContourKernel.Area(exactContour);
                regions.Add(new(flangeId, SheetRegionKind.Planar, Developable("Authored planar flange."), plane, null, boundary, materialArea, source, evidence,exactContour));
                patches.Add(PlanePatch(flangeId, SheetRegionKind.Planar, boundary, normal, t,plane,exactContour));

                // Bend termination is finite bend-strip authority.  It must not
                // shorten the adjacent planar flange (or descendants attached to
                // that flange), which has its own semantic corner/profile program.
                var bendEdge=edge;
                if(startTermination is { Resolved: not SheetBendTerminationTreatment.Natural } startResolved)bendEdge=bendEdge with { A=bendEdge.A+axis*startResolved.Setback };
                if(endTermination is { Resolved: not SheetBendTerminationTreatment.Natural } endResolved)bendEdge=bendEdge with { B=bendEdge.B-axis*endResolved.Setback };
                if((bendEdge.B-bendEdge.A).Dot(axis)<=1e-8)return Failure($"Bend terminations consume bend span '{bendSemanticId}'.",SheetMetalDiagnosticCodes.ImpossibleTopology);
                if (flange.ParentRegion.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) &&
                    baseLandings.TryGetValue(flange.EdgeName, out var landing) &&
                    ((bendEdge.A - landing.A).Dot(axis) < -1e-8 || (landing.B - bendEdge.B).Dot(axis) < -1e-8))
                    return Failure($"Bend '{bendSemanticId}' overlaps a base corner notch. Bound the bend with flange Span or bend termination setbacks.",
                        "sheetmetal-bend-crosses-base-corner");
                Point3D BendTangent(Point3D point)=>point+edge.Outward*(rMid*Math.Sin(angle))+parentNormal*(sign*rMid*(1-Math.Cos(angle)));
                var bendTangentA=BendTangent(bendEdge.A);var bendTangentB=BendTangent(bendEdge.B);
                var bendId = bendSemanticId; var bendRegionId = spec.LegacySyntax ? $"region-{flange.EdgeName.ToLowerInvariant()}-bend" : $"{flange.Name}BendRegion"; var centerA = bendEdge.A + parentNormal * (sign * rMid); var center = Mid(centerA, bendEdge.B + parentNormal * (sign * rMid));
                var cylinder = new SheetCylinderReference(center, axis, rMid, flange.InsideRadius, angle, (bendEdge.B-bendEdge.A).Length, sign > 0);
                var bendBoundary = new[] { bendEdge.A, bendEdge.B, bendTangentB, bendTangentA };
                regions.Add(new(bendRegionId, SheetRegionKind.CylindricalBend, Developable("Authored analytic cylindrical bend."), null, cylinder, bendBoundary, angle * rMid * cylinder.AxisLength, source, evidence));
                SheetBendTerminationIr? Termination((AuthoredSheetTerminationSpec Authored,SheetBendTerminationTreatment Resolved,double Setback,double Depth,double? Radius,SemanticProfileDeltaIr? Delta,SheetMetalSemanticCornerProfile? Corner)? value,SheetBendEnd bendEnd,Point3D point)
                {
                    if(value is null)return null;var v=value.Value;var path=$"{bendId}.{bendEnd}Termination";
                    var neighbor=flange.ParentRegion.Equals(spec.Base.Name,StringComparison.OrdinalIgnoreCase)?$"{spec.Base.Name}.{(bendEnd==SheetBendEnd.Start?Previous(flange.EdgeName):Next(flange.EdgeName))}":$"{flange.ParentRegion}.{flange.EdgeName}.{bendEnd}";
                    return new(path,bendId,bendEnd,point,stableRegions[flange.ParentRegion],neighbor,v.Authored.Treatment,v.Resolved,v.Setback,v.Depth,v.Radius,v.Authored.Treatment==SheetBendTerminationTreatment.Auto,v.Delta,source,
                        [new(v.Authored.Treatment==SheetBendTerminationTreatment.Auto?SheetEvidenceKind.Derived:SheetEvidenceKind.Authored,"bend-end-termination",v.Authored.Treatment==SheetBendTerminationTreatment.Auto?$"Bounded Auto selected {v.Resolved}; invalid candidates are rejected before selection.":$"Explicit {v.Resolved} bend-end treatment.",v.Radius??v.Setback)]);
                }
                var startTerminationIr=Termination(startTermination,SheetBendEnd.Start,bendEdge.A);var endTerminationIr=Termination(endTermination,SheetBendEnd.End,bendEdge.B);
                bends.Add(new(bendId, center, axis, angle, flange.InsideRadius, t, flange.Direction, stableRegions[flange.ParentRegion], flangeId, SheetNeutralAxisPolicy.KFactorPolicy(spec.KFactor), source,
                    [new(SheetEvidenceKind.Authored, "bend-intent", "Axis, angle, inside radius, direction, and adjacency derive from the high-level flange declaration.")],startTerminationIr,endTerminationIr));
                patches.Add(BendPatch(bendRegionId, bendEdge, parentNormal, flange, t) with
                { BendParentId = stableRegions[flange.ParentRegion], BendChildId = flangeId });
                correspondence.Add(new(flange.Name, "Region", flangeId, $"flat-{flangeId}"));
                correspondence.Add(new(bendId, "Bend", bendRegionId, $"flat-{bendId}"));
                foreach(var termination in new[]{startTerminationIr,endTerminationIr}.OfType<SheetBendTerminationIr>())
                {
                    correspondence.Add(new(termination.StableId,"BendTermination",termination.StableId,$"flat-{termination.StableId}"));
                    if(termination.LoweredProfileDelta is not null)foreach(var member in termination.LoweredProfileDelta.Members)correspondence.Add(new(member.StableId,"BendTerminationProfileDeltaMember",member.StableId,$"flat-{member.StableId}"));
                }
            }
            if (!progressed) break;
        }
        if (pending.Count > 0) return Failure($"Flange graph is disconnected or references unsupported edges: {string.Join(", ", pending.Select(f => $"{f.Name}->{f.ParentRegion}.{f.EdgeName}"))}.", SheetMetalDiagnosticCodes.DisconnectedGraph);

        AddCorners();
        foreach (var cut in spec.Cuts)
        {
            SheetPlaneReference? plane; IReadOnlyList<Point3D> boundary;
            var onBase = cut.RegionName.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase);
            if (onBase) { plane = basePlane; boundary = baseBoundary; }
            else { var region = regions.FirstOrDefault(r => r.StableId.Equals(stableRegions.GetValueOrDefault(cut.RegionName,cut.RegionName), StringComparison.OrdinalIgnoreCase)); plane = region?.Plane; boundary = region?.Boundary3D ?? []; }
            if (plane is null) return Failure($"Cut '{cut.Name}' references unknown planar region '{cut.RegionName}'.", SheetMetalDiagnosticCodes.FeatureMappingFailure);
            var local=boundary.Select(p=>(U:(p-plane.Origin).Dot(plane.UAxis),V:(p-plane.Origin).Dot(plane.VAxis))).ToArray();
            var hu=cut.ExactCapsule&&cut.Length!.Value>=cut.Width!.Value?(cut.Length.Value+cut.Width.Value)/2:(cut.Diameter??cut.Length)!.Value/2;
            var hv=cut.ExactCapsule&&cut.Width!.Value>cut.Length!.Value?(cut.Width.Value+cut.Length.Value)/2:(cut.Diameter??cut.Width)!.Value/2;
            if(local.Length<3||cut.X-hu<=local.Min(p=>p.U)+1e-8||cut.X+hu>=local.Max(p=>p.U)-1e-8||cut.Y-hv<=local.Min(p=>p.V)+1e-8||cut.Y+hv>=local.Max(p=>p.V)-1e-8)
                return Failure($"Cut '{cut.Name}' reaches or crosses the boundary/bend zone of region '{cut.RegionName}'.",SheetMetalDiagnosticCodes.CutCrossesBend);
            var center = plane.Origin + plane.UAxis * cut.X + plane.VAxis * cut.Y;
            IReadOnlyList<Point3D> loop;PlanarContour2? exactFeature=null;
            if (cut.Profile is { } profile)
            {
                exactFeature = PlanarContourKernel.FromResolvedProfile(profile, $"SheetMetal cut {cut.Name} from Profile {profile.Name}");
                exactFeature = exactFeature with { StableId = cut.Name, OuterLoop = exactFeature.OuterLoop with
                {
                    StableId = cut.Name + ".Outer",
                    Segments = exactFeature.OuterLoop.Segments.Select((segment, index) => segment with
                    {
                        StableId = $"{cut.Name}.Boundary{index}",
                        Provenance = segment.Provenance with { StableId = $"{cut.Name}.Boundary{index}", TracedFrom = segment.StableId }
                    }).ToArray()
                } };
                loop = profile.Loops[0].Segments.Select(segment => segment.Geometry switch
                {
                    LineArcLineSegment2D line => line.Start,
                    LineArcCircularArc2D arc => (X: arc.Center.X + arc.Radius * Math.Cos(arc.StartAngleRadians), Y: arc.Center.Y + arc.Radius * Math.Sin(arc.StartAngleRadians)),
                    _ => throw new InvalidOperationException("Unadmitted sheet cut profile.")
                }).Select(p => plane.Origin + plane.UAxis * p.X + plane.VAxis * p.Y).ToArray();
            }
            else if(cut.Kind==SheetFeatureKind.CircularHole)loop=[];
            else if(cut.Kind==SheetFeatureKind.Slot&&cut.ExactCapsule)
            {
                var capsule=Capsule(cut.Name,cut.X,cut.Y,cut.Length!.Value,cut.Width!.Value,plane);
                loop=capsule.Boundary;exactFeature=capsule.Contour;
            }
            else loop=RectangleLoop(center, plane.UAxis, plane.VAxis, cut.Length!.Value, cut.Width!.Value);
            if (onBase && notchedBaseProfile is not null)
            {
                var localLoop = loop.Select(point => (point.X - origin.X, point.Y - origin.Y)).ToArray();
                var probe = localLoop.Length > 0 ? localLoop[0] : (cut.X, cut.Y);
                var holeCurves = cut.Diameter is { } diameter
                    ? new LineArcProfileCurve2D[] { new LineArcFullCircle2D((cut.X, cut.Y), diameter / 2) }
                    : (exactFeature ?? PlanarContourKernel.FromPolygon(cut.Name, $"{baseId}[u,v]", localLoop, "Authored cut."))
                        .OuterLoop.Segments.Select(segment => segment.Geometry).ToArray();
                if (ProfileArrangementBuilder.PointInProfile(notchedBaseProfile, probe) != ArrangementPointLocation.Inside ||
                    notchedBaseProfile.Loops[0].Segments.Any(edge => holeCurves.Any(curve =>
                    {
                        var hit = ProfileArrangementBuilder.IntersectBounded(edge.Geometry, curve);
                        return hit.HasBoundedOverlap || hit.Intersections.Count > 0;
                    })))
                    return Failure($"Cut '{cut.Name}' reaches or crosses a corner notch on base '{baseId}'.", SheetMetalDiagnosticCodes.CutCrossesBend);
            }
            features.Add(new(cut.Name, cut.Kind, stableRegions.GetValueOrDefault(cut.RegionName,cut.RegionName), center, cut.Diameter, loop, source, evidence,exactFeature));
            correspondence.Add(new(cut.Name, "Cut", cut.Name, cut.Name));
        }

        var bodyResult = AuthoredSheetBrepEmitter.Emit(patches, spec, regions, features);
        if (!bodyResult.IsSuccess || bodyResult.Value is null)
            return Failure("Formed BRep stitching failed: " + string.Join("; ", bodyResult.Diagnostics.Select(d => d.Message)), SheetMetalDiagnosticCodes.FormedBodyInvalid);
        var preflight = BrepExportPreflight.Validate(bodyResult.Value);
        if (!preflight.IsValid) return Failure("Formed BRep failed validation: " + string.Join("; ", preflight.Diagnostics.Select(d => d.Message)), SheetMetalDiagnosticCodes.FormedBodyInvalid);
        var status = SheetMetalRecognitionStatus.Complete;
        var authorityText = spec.Authority == SheetMetalProvenanceCategory.Reconstructed ? "Reconstructed Firmament engineering intent" : "Authored Firmament engineering intent";
        var part = new SheetMetalPartIr($"sheetmetal-{spec.Name}", t, spec.Material, baseId, regions, bends, features, new(spec.KFactor), status,
            $"{authorityText}; source-independent exact formed lowering.", [new(SheetEvidenceKind.Authored, "construction-authority", authorityText)], diagnostics, bodyResult.Value,
            corners, reliefs, correspondence, SheetFlangeLengthMode.TangentToEdge,attachmentPaths);
        return new(true, part, diagnostics);

        void AddCorners()
        {
            var edgeOrder = new[] { "Front", "Right", "Rear", "Left" };
            for (var i = 0; i < edgeOrder.Length; i++)
            {
                var a = spec.Flanges.FirstOrDefault(f => f.ParentRegion.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) && f.EdgeName.Equals(edgeOrder[i], StringComparison.OrdinalIgnoreCase));
                var b = spec.Flanges.FirstOrDefault(f => f.ParentRegion.Equals(spec.Base.Name, StringComparison.OrdinalIgnoreCase) && f.EdgeName.Equals(edgeOrder[(i+1)%4], StringComparison.OrdinalIgnoreCase));
                if (a is null || b is null) continue;
                var reliefOwner=a.ReliefPolicy!=SheetReliefPolicy.None?a:b.ReliefPolicy!=SheetReliefPolicy.None?b:null;
                var policy = a.CornerPolicy == SheetCornerPolicy.Mitered && b.CornerPolicy == SheetCornerPolicy.Mitered ? SheetCornerPolicy.Mitered :
                    reliefOwner?.ReliefPolicy==SheetReliefPolicy.Round?SheetCornerPolicy.RoundRelief:
                    reliefOwner is not null?SheetCornerPolicy.RectangularRelief:SheetCornerPolicy.Open;
                var id = $"corner-{a.Name}-{b.Name}"; string? reliefId = null;
                if (policy is SheetCornerPolicy.RectangularRelief or SheetCornerPolicy.RoundRelief)
                {
                    reliefId = $"relief-{a.Name}-{b.Name}"; var owner = reliefOwner!;
                    var width = owner.ReliefWidth ?? Math.Max(t, 0.5 * t); var depth = owner.ReliefDepth ?? owner.InsideRadius + t;
                    var kind = owner.ReliefPolicy == SheetReliefPolicy.Round ? SheetReliefKind.Round : SheetReliefKind.Rectangular;
                    reliefs.Add(new(reliefId, kind, spec.Base.Name, id, width, depth, kind == SheetReliefKind.Round ? width/2 : null, owner.ReliefWidth is null || owner.ReliefDepth is null, source,
                        [new(SheetEvidenceKind.Derived, "automatic-relief", "Auto relief width=max(thickness, 0.5*thickness); depth=inside radius+thickness.", width)]));
                    correspondence.Add(new(reliefId, "Relief", reliefId, reliefId));
                }
                corners.Add(new(id, a.Name, b.Name, spec.Base.Name, $"{edgeOrder[i]}-{edgeOrder[(i+1)%4]}", policy, reliefId, source, evidence));
                correspondence.Add(new(id, "Corner", id, reliefId ?? id));
            }
        }
        AuthoredSheetLoweringResult Failure(string message, string code) => new(false, null, [new(code, SheetMetalDiagnosticSeverity.Error, message)]);
    }

    private static Patch PlanePatch(string id, SheetRegionKind kind, IReadOnlyList<Point3D> mid, Vector3D normal, double thickness,SheetPlaneReference plane,PlanarContour2? exactContour=null)
    {
        var n = Unit(normal); var positive = mid.Select(p => p + n * (thickness/2)).ToArray(); var negative = mid.Select(p => p - n * (thickness/2)).ToArray();
        var u = Unit(mid[1]-mid[0]);
        return new(id, kind, positive, negative, SurfaceGeometry.FromPlane(new PlaneSurface(positive[0], Direction3D.Create(n), Direction3D.Create(u))), SurfaceGeometry.FromPlane(new PlaneSurface(negative[0], Direction3D.Create(-n), Direction3D.Create(u))),Plane:plane,ExactContour:exactContour);
    }
    private static Patch BendPatch(string id, EdgeFrame edge, Vector3D parentNormal, AuthoredSheetFlangeSpec flange, double thickness)
    {
        var axis = Unit(edge.B-edge.A); var sign = flange.Direction == SheetBendDirection.Down ? -1d : 1d; var rMid = flange.InsideRadius + thickness/2; var a = flange.AngleRadians;
        Point3D Ref(Point3D q, double theta) => q + edge.Outward*(rMid*Math.Sin(theta)) + parentNormal*(sign*rMid*(1-Math.Cos(theta)));
        Vector3D Normal(double theta) => Unit(parentNormal*Math.Cos(theta)-edge.Outward*(sign*Math.Sin(theta)));
        var p0a=Ref(edge.A,0);var p0b=Ref(edge.B,0);var p1a=Ref(edge.A,a);var p1b=Ref(edge.B,a);var n0=Normal(0);var n1=Normal(a);
        var positive=new[]{p0a+n0*thickness/2,p0b+n0*thickness/2,p1b+n1*thickness/2,p1a+n1*thickness/2};
        var negative=new[]{p0a-n0*thickness/2,p0b-n0*thickness/2,p1b-n1*thickness/2,p1a-n1*thickness/2};
        var center=edge.A+parentNormal*(sign*rMid);var positiveRadius=(positive[0]-center).Length;var negativeRadius=(negative[0]-center).Length;
        var refPos=Direction3D.Create(positive[0]-center);var refNeg=Direction3D.Create(negative[0]-center);
        return new(id,SheetRegionKind.CylindricalBend,positive,negative,
            SurfaceGeometry.FromCylinder(new CylinderSurface(center,Direction3D.Create(axis),positiveRadius,refPos)),
            SurfaceGeometry.FromCylinder(new CylinderSurface(center,Direction3D.Create(axis),negativeRadius,refNeg)),center,axis);
    }
    private static DevelopabilityEvidence Developable(string note)=>new(DevelopabilityKind.Developable,"authored analytic construction",0,0,note);
    private static IReadOnlyList<Point3D> RectangleLoop(Point3D c,Vector3D u,Vector3D v,double length,double width)=>[c-u*(length/2)-v*(width/2),c+u*(length/2)-v*(width/2),c+u*(length/2)+v*(width/2),c-u*(length/2)+v*(width/2)];
    private static (IReadOnlyList<Point3D> Boundary,PlanarContour2 Contour) Capsule(string id,double cx,double cy,double length,double width,SheetPlaneReference plane)
    {
        var alongU=length>=width;var diameter=Math.Min(length,width);var run=Math.Max(length,width);var radius=diameter/2d;var straight=run/2d;
        var local=alongU
            ?new[]{(cx-straight,cy-radius),(cx+straight,cy-radius),(cx+straight,cy+radius),(cx-straight,cy+radius)}
            :new[]{(cx-radius,cy-straight),(cx+radius,cy-straight),(cx+radius,cy+straight),(cx-radius,cy+straight)};
        var boundary=local.Select(p=>plane.Origin+plane.UAxis*p.Item1+plane.VAxis*p.Item2).ToArray();
        var provenance=new ProfileSegmentProvenance($"{id}.capsule",id,id,"SheetMetal authored analytic capsule","SheetRegionLocal[u,v]");
        PlanarContourSegment2[] segments=alongU
            ?[new($"{id}.Bottom",new LineArcLineSegment2D(local[0],local[1]),provenance with { StableId=$"{id}.Bottom" }),
              new($"{id}.RightArc",new LineArcCircularArc2D((cx+straight,cy),radius,-Math.PI/2,Math.PI),provenance with { StableId=$"{id}.RightArc" }),
              new($"{id}.Top",new LineArcLineSegment2D(local[2],local[3]),provenance with { StableId=$"{id}.Top" }),
              new($"{id}.LeftArc",new LineArcCircularArc2D((cx-straight,cy),radius,Math.PI/2,Math.PI),provenance with { StableId=$"{id}.LeftArc" })]
            :[new($"{id}.BottomArc",new LineArcCircularArc2D((cx,cy-straight),radius,Math.PI,Math.PI),provenance with { StableId=$"{id}.BottomArc" }),
              new($"{id}.Right",new LineArcLineSegment2D(local[1],local[2]),provenance with { StableId=$"{id}.Right" }),
              new($"{id}.TopArc",new LineArcCircularArc2D((cx,cy+straight),radius,0,Math.PI),provenance with { StableId=$"{id}.TopArc" }),
              new($"{id}.Left",new LineArcLineSegment2D(local[3],local[0]),provenance with { StableId=$"{id}.Left" })];
        return(boundary,new(id,"SheetRegionLocal[u,v]",new($"{id}.Outer",true,segments),[],$"analytic capsule diameter={diameter:R} straight-run={run:R}"));
    }
    private static SemanticProfileDeltaIr ReverseDelta(SemanticProfileDeltaIr delta,double ownerLength)
    {
        var states=new List<string>{delta.Levels.FirstOrDefault(level=>Math.Abs(level.Offset)<1e-9)?.Name??"Carrier"};
        states.AddRange(delta.Members.Select(member=>member.ToLevel));
        var reversed=delta.Members.Select((member,index)=>(member,index)).Reverse().Select(pair=>pair.member with { ToLevel=states[pair.index] }).ToArray();
        var anchor=delta.Anchor.Kind switch
        {
            SemanticEdgeAnchorKind.FromStart=>new SemanticEdgeAnchorIr(SemanticEdgeAnchorKind.FromEnd,delta.Anchor.Offset),
            SemanticEdgeAnchorKind.FromEnd=>new SemanticEdgeAnchorIr(SemanticEdgeAnchorKind.FromStart,delta.Anchor.Offset),
            SemanticEdgeAnchorKind.CenteredAt=>new SemanticEdgeAnchorIr(SemanticEdgeAnchorKind.CenteredAt,ownerLength-delta.Anchor.Offset),
            _=>delta.Anchor
        };
        return delta with { Anchor=anchor,Side=-delta.Side,Members=reversed };
    }
    private static (double X,double Y) End(LineArcProfileCurve2D curve)=>curve switch
    {
        LineArcLineSegment2D line=>line.End,
        LineArcCircularArc2D arc=>(arc.Center.X+arc.Radius*Math.Cos(arc.StartAngleRadians+arc.SweepAngleRadians),arc.Center.Y+arc.Radius*Math.Sin(arc.StartAngleRadians+arc.SweepAngleRadians)),
        _=>throw new InvalidOperationException($"Unsupported profile curve '{curve.GetType().Name}'.")
    };
    private static (double X,double Y) Start(LineArcProfileCurve2D curve)=>curve switch
    {
        LineArcLineSegment2D line=>line.Start,
        LineArcCircularArc2D arc=>(arc.Center.X+arc.Radius*Math.Cos(arc.StartAngleRadians),arc.Center.Y+arc.Radius*Math.Sin(arc.StartAngleRadians)),
        _=>throw new InvalidOperationException($"Unsupported profile curve '{curve.GetType().Name}'.")
    };
    private static IReadOnlyList<Point3D>? ReleaseToCarrier(IReadOnlyList<Point3D> boundary,EdgeFrame carrier,EdgeFrame path)
    {
        var axis=Unit(carrier.B-carrier.A);
        var outerStart=carrier.A+axis*((path.A-carrier.A).Dot(axis));
        var outerEnd=carrier.A+axis*((path.B-carrier.A).Dot(axis));
        for(var i=0;i<boundary.Count;i++)
        {
            var j=(i+1)%boundary.Count;var a=boundary[i];var b=boundary[j];
            var ta=(a-carrier.A).Dot(axis);var tb=(b-carrier.A).Dot(axis);var ts=(outerStart-carrier.A).Dot(axis);var te=(outerEnd-carrier.A).Dot(axis);
            var onCarrier=((a-carrier.A)-axis*ta).Length<1e-7&&((b-carrier.A)-axis*tb).Length<1e-7;
            if(!onCarrier||Math.Min(ta,tb)>ts+1e-8||Math.Max(ta,tb)<te-1e-8)continue;
            if(tb>ta)return CleanLoop(boundary.Take(i+1).Concat(new[]{outerStart,path.A,path.B,outerEnd}).Concat(boundary.Skip(i+1)).ToList());
            return CleanLoop(boundary.Take(i+1).Concat(new[]{outerEnd,path.B,path.A,outerStart}).Concat(boundary.Skip(i+1)).ToList());
        }
        return null;
    }
    private static PlanarContour2? ReleaseContourToCarrier(PlanarContour2 contour,SheetPlaneReference plane,EdgeFrame carrier,EdgeFrame path,string pathId)
    {
        (double X,double Y) Local(Point3D p){var d=p-plane.Origin;return(d.Dot(plane.UAxis),d.Dot(plane.VAxis));}
        var ca=Local(carrier.A);var cb=Local(carrier.B);var pa=Local(path.A);var pb=Local(path.B);var dx=cb.X-ca.X;var dy=cb.Y-ca.Y;var length=Math.Sqrt(dx*dx+dy*dy);if(length<1e-8)return null;dx/=length;dy/=length;
        var oa=(ca.X+dx*((pa.X-ca.X)*dx+(pa.Y-ca.Y)*dy),ca.Y+dy*((pa.X-ca.X)*dx+(pa.Y-ca.Y)*dy));
        var ob=(ca.X+dx*((pb.X-ca.X)*dx+(pb.Y-ca.Y)*dy),ca.Y+dy*((pb.X-ca.X)*dx+(pb.Y-ca.Y)*dy));
        var segments=new List<PlanarContourSegment2>();var replaced=false;
        foreach(var segment in contour.OuterLoop.Segments)
        {
            if(!replaced&&segment.Geometry is LineArcLineSegment2D line&&Contains(line,oa,ob))
            {
                var forward=Projection(line.End)>Projection(line.Start);var chain=forward?new[]{line.Start,oa,pa,pb,ob,line.End}:new[]{line.Start,ob,pb,pa,oa,line.End};
                for(var i=0;i<chain.Length-1;i++)if(Distance(chain[i],chain[i+1])>1e-8)segments.Add(new($"{pathId}.release{i:D2}",new LineArcLineSegment2D(chain[i],chain[i+1]),segment.Provenance with { StableId=$"{pathId}.release{i:D2}",ConceptStableId=pathId,SourceSpan="AttachmentPath Release: ToCarrier" }));
                replaced=true;
            }
            else segments.Add(segment);
        }
        return replaced?contour with { OuterLoop=contour.OuterLoop with { Segments=segments } }:null;
        double Projection((double X,double Y) p)=>(p.X-ca.X)*dx+(p.Y-ca.Y)*dy;
        bool Contains(LineArcLineSegment2D line,(double X,double Y) a,(double X,double Y) b){var crossA=Math.Abs((a.X-line.Start.X)*(line.End.Y-line.Start.Y)-(a.Y-line.Start.Y)*(line.End.X-line.Start.X));var crossB=Math.Abs((b.X-line.Start.X)*(line.End.Y-line.Start.Y)-(b.Y-line.Start.Y)*(line.End.X-line.Start.X));var min=Math.Min(Projection(line.Start),Projection(line.End))-1e-7;var max=Math.Max(Projection(line.Start),Projection(line.End))+1e-7;return crossA<1e-6&&crossB<1e-6&&Projection(a)>=min&&Projection(b)<=max;}
        static double Distance((double X,double Y) a,(double X,double Y)b)=>Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
    }
    private static string Previous(string edge)=>edge switch{"Front"=>"Left","Right"=>"Front","Rear"=>"Right",_=>"Rear"};
    private static string Next(string edge)=>edge switch{"Front"=>"Right","Right"=>"Rear","Rear"=>"Left",_=>"Front"};
    private static double CornerGap(AuthoredSheetFlangeSpec a,AuthoredSheetFlangeSpec b,double t)=>a.CornerPolicy==SheetCornerPolicy.Mitered&&b.CornerPolicy==SheetCornerPolicy.Mitered?Math.Max(a.InsideRadius,b.InsideRadius)+t/2:Math.Max(Math.Max(a.InsideRadius,b.InsideRadius)+t, a.ReliefWidth??0);
    private static List<Point3D> CleanLoop(IEnumerable<Point3D> p){var r=new List<Point3D>();foreach(var q in p)if(r.Count==0||!Same(r[^1],q))r.Add(q);if(r.Count>1&&Same(r[0],r[^1]))r.RemoveAt(r.Count-1);return r;}
    private static bool Same(Point3D a,Point3D b)=>(a-b).Length<1e-8;
    private static Vector3D Unit(Vector3D v)=>v.TryNormalize(out var n)?n:throw new InvalidOperationException("Zero-length authored direction.");
    private static Point3D Mid(Point3D a,Point3D b)=>new((a.X+b.X)/2,(a.Y+b.Y)/2,(a.Z+b.Z)/2);

    private static class AuthoredSheetBrepEmitter
    {
        private readonly record struct Use(EdgeId Edge,bool Reverse);
        private readonly record struct SkinEdge(int Index, Point3D PA, Point3D PB, Point3D NA, Point3D NB);
        private sealed record EdgeGeometry(CurveGeometry Curve,ParameterInterval Interval);
        private sealed record CutBoundary(SheetFeatureIr Feature,SheetPlaneReference Plane,IReadOnlyList<Point3D> Positive,IReadOnlyList<Point3D> Negative,IReadOnlyList<EdgeId> PositiveEdges,IReadOnlyList<EdgeId> NegativeEdges,bool Circle);
        private readonly record struct Key(long X,long Y,long Z){public static Key Of(Point3D p)=>new(Q(p.X),Q(p.Y),Q(p.Z));private static long Q(double v)=>(long)Math.Round(v*1e8);}
        private readonly record struct EdgeKey(Key A,Key B){public static EdgeKey Of(Point3D a,Point3D b){var ka=Key.Of(a);var kb=Key.Of(b);return Compare(ka,kb)<=0?new(ka,kb):new(kb,ka);}private static int Compare(Key a,Key b){var x=a.X.CompareTo(b.X);if(x!=0)return x;var y=a.Y.CompareTo(b.Y);return y!=0?y:a.Z.CompareTo(b.Z);}}

        public static KernelResult<BrepBody> Emit(IReadOnlyList<Patch> patches,SheetMetalConstructionSpec spec,IReadOnlyList<SheetRegionIr> regions,IReadOnlyList<SheetFeatureIr> features)
        {
            var b=new TopologyBuilder();var g=new BrepGeometryStore();var bindings=new BrepBindingModel();var points=new Dictionary<VertexId,Point3D>();
            var vertices=new Dictionary<Key,VertexId>();var edges=new Dictionary<EdgeKey,EdgeId>();var edgeGeometry=new Dictionary<EdgeId,EdgeGeometry>();var useCount=new Dictionary<EdgeId,int>();var faces=new List<FaceId>();
            var boundaryCandidates=new List<(EdgeId Positive,EdgeId Negative,Point3D PA,Point3D PB,Point3D NA,Point3D NB,bool ProfileArc,Vector3D Outward)>();
            var cutsByRegion=new Dictionary<string,List<CutBoundary>>(StringComparer.Ordinal);
            var tangentSplits = PlanBendTangentSplits(patches);
            VertexId Vertex(Point3D p){var key=Key.Of(p);if(vertices.TryGetValue(key,out var id))return id;id=b.AddVertex();vertices[key]=id;points[id]=p;return id;}
            EdgeId Edge(Point3D a,Point3D q,EdgeGeometry? geometry=null){var key=EdgeKey.Of(a,q);if(edges.TryGetValue(key,out var id))return id;id=b.AddEdge(Vertex(a),Vertex(q));edges[key]=id;edgeGeometry[id]=geometry??Line(a,q);return id;}
            Use DirectedEdge(Point3D a,Point3D q,EdgeGeometry? geometry=null){var id=Edge(a,q,geometry);useCount[id]=useCount.GetValueOrDefault(id)+1;var topology=b.Model.GetEdge(id);return new(id,topology.StartVertexId==Vertex(a));}
            Use ExistingEdge(EdgeId id,Point3D start){useCount[id]=useCount.GetValueOrDefault(id)+1;return new(id,b.Model.GetEdge(id).StartVertexId==Vertex(start));}
            FaceId Face(IReadOnlyList<IReadOnlyList<Use>> loops,SurfaceGeometry surface,bool same=true){var ids=new List<LoopId>();foreach(var uses in loops){var lid=b.AllocateLoopId();var co=uses.Select(_=>b.AllocateCoedgeId()).ToArray();for(var i=0;i<co.Length;i++)b.AddCoedge(new(co[i],uses[i].Edge,lid,co[(i+1)%co.Length],co[(i+co.Length-1)%co.Length],!uses[i].Reverse));b.AddLoop(new Loop(lid,co));ids.Add(lid);}var face=b.AddFace(ids);var sid=new SurfaceGeometryId(g.Surfaces.Count()+1);g.AddSurface(sid,surface);bindings.AddFaceBinding(new(face,sid,same));faces.Add(face);return face;}

            BuildCutBoundaries();
            foreach(var patch in patches)
            {
                var spans = BoundarySpans(patch).ToArray();
                AddSkin(patch, true, spans, patch.PositiveSurface);
                var closing = patch.Negative.Count - 1;
                AddSkin(patch, false, spans.Where(span => span.Index != closing).Reverse()
                    .Concat(spans.Where(span => span.Index == closing).Reverse()), patch.NegativeSurface);
                foreach (var span in spans)
                {
                    var pg = CurveFor(patch, true, span.Index, span.PA, span.PB);
                    var ng = CurveFor(patch, false, span.Index, span.NA, span.NB);
                    var pe = Edge(span.PA, span.PB, pg);
                    var ne = Edge(span.NA, span.NB, ng);
                    boundaryCandidates.Add((pe, ne, span.PA, span.PB, span.NA, span.NB,
                        patch.Kind == SheetRegionKind.Planar && pg.Curve.Kind == CurveGeometryKind.Circle3,
                        WallOutward(patch.Positive, patch.Negative, span.Index)));
                }
            }
            foreach(var candidate in boundaryCandidates)
            {
                if(useCount.GetValueOrDefault(candidate.Positive)!=1||useCount.GetValueOrDefault(candidate.Negative)!=1)continue;
                var loop=new[]{DirectedEdge(candidate.PA,candidate.PB),DirectedEdge(candidate.PB,candidate.NB),DirectedEdge(candidate.NB,candidate.NA),DirectedEdge(candidate.NA,candidate.PA)};
                if(candidate.ProfileArc&&edgeGeometry[candidate.Positive].Curve is { Kind:CurveGeometryKind.Circle3,Circle3:{ } arcCircle })
                {
                    var axis=Unit(candidate.PA-candidate.NA);var wall=SurfaceGeometry.FromCylinder(new CylinderSurface(arcCircle.Center,Direction3D.Create(axis),arcCircle.Radius,Direction3D.Create(candidate.PA-arcCircle.Center)));Face([loop],wall,Aligned(wall,Mid(candidate.PA,candidate.PB),candidate.Outward));
                }
                else{var u=candidate.PB-candidate.PA;var v=candidate.NA-candidate.PA;var normal=Unit(u.Cross(v));var wall=SurfaceGeometry.FromPlane(new PlaneSurface(candidate.PA,Direction3D.Create(normal),Direction3D.Create(Unit(u))));Face([loop],wall,Aligned(wall,Mid(candidate.PA,candidate.PB),candidate.Outward));}
            }
            AddCutWalls();
            if (!HasConnectedFaces(b.Model, faces))
                return KernelResult<BrepBody>.Failure([new(Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticCode.ValidationFailed,
                    Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticSeverity.Error,
                    "The formed sheet has disconnected faces. Check the shared tangent span at each bend.", "sheetmetal-formed-disconnected")]);
            foreach(var (edge,geometry) in edgeGeometry.OrderBy(x=>x.Key.Value)){var cid=new CurveGeometryId(g.Curves.Count()+1);g.AddCurve(cid,geometry.Curve);bindings.AddEdgeBinding(new(edge,cid,geometry.Interval));}
            var shell=b.AddShell(faces);b.AddBody([shell]);var body=new BrepBody(b.Model,g,bindings,points);var validation=BrepExportPreflight.Validate(body);
            if(!validation.IsValid)return KernelResult<BrepBody>.Failure(validation.Diagnostics.Where(x=>x.Severity==BrepExportPreflightSeverity.Error).Select(x=>new Aetheris.Kernel.Core.Diagnostics.KernelDiagnostic(Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticCode.ValidationFailed,Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticSeverity.Error,$"{x.Code}: {x.Message}",x.Context)).ToArray());
            return KernelResult<BrepBody>.Success(body);

            IEnumerable<SkinEdge> BoundarySpans(Patch patch)
            {
                for (var i = 0; i < patch.Positive.Count; i++)
                {
                    var edge = BoundaryEdge(patch, i);
                    if (!tangentSplits.TryGetValue((patch.Id, i), out var splits))
                    {
                        yield return edge;
                        continue;
                    }
                    var (pa, na) = (edge.PA, edge.NA);
                    foreach (var split in splits.OrderBy(s => s.Parameter))
                    {
                        if (Same(pa, split.Positive)) continue;
                        yield return new(i, pa, split.Positive, na, split.Negative);
                        (pa, na) = (split.Positive, split.Negative);
                    }
                    yield return new(i, pa, edge.PB, na, edge.NB);
                }
            }

            void AddSkin(Patch patch,bool positive,IEnumerable<SkinEdge> spans,SurfaceGeometry surface)
            {
                var uses = spans.Select(span =>
                {
                    var (start, end) = positive ? (span.PA, span.PB) : (span.NB, span.NA);
                    return DirectedEdge(start, end, CurveFor(patch, positive, span.Index, start, end));
                }).ToArray();
                var loops=new List<IReadOnlyList<Use>>{uses};
                if(cutsByRegion.TryGetValue(patch.Id,out var patchCuts))foreach(var cut in patchCuts)
                {
                    var points=positive?cut.Positive.Reverse().ToArray():cut.Negative;var cutEdges=positive?cut.PositiveEdges:cut.NegativeEdges;
                    if(cut.Circle)loops.Add([ExistingEdge(cutEdges[0],points[0])]);
                    else{var cutUses=new List<Use>();for(var i=0;i<points.Count;i++){var original=positive?(points.Count-2-i+points.Count)%points.Count:i;cutUses.Add(ExistingEdge(cutEdges[original],points[i]));}loops.Add(cutUses);}
                }
                // A skin faces away from the sheet: the positive skin along the thickness direction, the negative against it.
                var across=patch.Positive[0]-patch.Negative[0];
                Face(loops,surface,positive?Aligned(surface,patch.Positive[0],across):Aligned(surface,patch.Negative[0],-across));
            }
            EdgeGeometry CurveFor(Patch patch,bool positive,int index,Point3D a,Point3D q)
            {
                if(patch.Kind==SheetRegionKind.Planar&&patch.ExactContour is not null&&patch.Plane is not null&&index<patch.ExactContour.OuterLoop.Segments.Count&&patch.ExactContour.OuterLoop.Segments[index].Geometry is LineArcCircularArc2D planarArc)
                {
                    var plane=patch.Plane;var n=Unit(plane.Normal);var planarCenter=plane.Origin+plane.UAxis*planarArc.Center.X+plane.VAxis*planarArc.Center.Y+n*(positive?spec.Thickness/2:-spec.Thickness/2);
                    var planarVa=Unit(a-planarCenter);var planarVq=Unit(q-planarCenter);var planarSigned=Math.Atan2(n.Dot(planarVa.Cross(planarVq)),planarVa.Dot(planarVq));if(planarSigned<0){n=-n;planarSigned=-planarSigned;}
                    var planarCircle=new Circle3Curve(planarCenter,Direction3D.Create(n),planarArc.Radius,Direction3D.Create(a-planarCenter));
                    return new(CurveGeometry.FromCircle(planarCircle),new(0,Math.Max(planarSigned,1e-12)));
                }
                if(patch.Kind!=SheetRegionKind.CylindricalBend||index is 0 or 2)return Line(a,q);
                var center=patch.CylinderCenter!.Value;var axis=Unit(patch.CylinderAxis!.Value);var endpointCenter=ProjectToAxis(a,center,axis);var radius=(a-endpointCenter).Length;var va=a-endpointCenter;var vq=q-ProjectToAxis(q,center,axis);var signed=Math.Atan2(axis.Dot(Unit(va).Cross(Unit(vq))),Unit(va).Dot(Unit(vq)));if(signed<0){axis=-axis;signed=-signed;}var circle=new Circle3Curve(endpointCenter,Direction3D.Create(axis),radius,Direction3D.Create(va));return new(CurveGeometry.FromCircle(circle),new(0,Math.Max(signed,1e-12)));
            }
            void BuildCutBoundaries()
            {
                foreach(var feature in features)
                {
                    var region=regions.First(r=>r.StableId==feature.OwningRegionId);var plane=region.Plane!;var n=Unit(plane.Normal);var posCenter=feature.Center+n*spec.Thickness/2;var negCenter=feature.Center-n*spec.Thickness/2;
                    IReadOnlyList<Point3D> positive;IReadOnlyList<Point3D> negative;IReadOnlyList<EdgeId> positiveEdges;IReadOnlyList<EdgeId> negativeEdges;var circle=false;
                    if(feature.Kind==SheetFeatureKind.CircularHole&&feature.Diameter is { } diameter)
                    {
                        circle=true;var radius=diameter/2;var p0=posCenter+plane.UAxis*radius;var n0=negCenter+plane.UAxis*radius;var pv=Vertex(p0);var nv=Vertex(n0);var pe=b.AddEdge(pv,pv);var ne=b.AddEdge(nv,nv);var pc=new Circle3Curve(posCenter,Direction3D.Create(n),radius,Direction3D.Create(plane.UAxis));var nc=new Circle3Curve(negCenter,Direction3D.Create(n),radius,Direction3D.Create(plane.UAxis));edgeGeometry[pe]=new(CurveGeometry.FromCircle(pc),new(0,2*Math.PI));edgeGeometry[ne]=new(CurveGeometry.FromCircle(nc),new(0,2*Math.PI));positive=[p0];negative=[n0];positiveEdges=[pe];negativeEdges=[ne];
                    }
                    else
                    {
                        positive=feature.Boundary3D.Select(p=>p+n*spec.Thickness/2).ToArray();negative=feature.Boundary3D.Select(p=>p-n*spec.Thickness/2).ToArray();
                        positiveEdges=Enumerable.Range(0,positive.Count).Select(i=>Edge(positive[i],positive[(i+1)%positive.Count],CutCurve(feature,plane,true,i,positive[i],positive[(i+1)%positive.Count]))).ToArray();
                        negativeEdges=Enumerable.Range(0,negative.Count).Select(i=>Edge(negative[i],negative[(i+1)%negative.Count],CutCurve(feature,plane,false,i,negative[i],negative[(i+1)%negative.Count]))).ToArray();
                    }
                    var cut=new CutBoundary(feature,plane,positive,negative,positiveEdges,negativeEdges,circle);if(!cutsByRegion.TryGetValue(feature.OwningRegionId,out var list))cutsByRegion[feature.OwningRegionId]=list=[];list.Add(cut);
                }
            }
            void AddCutWalls()
            {
                foreach(var cut in cutsByRegion.Values.SelectMany(x=>x))
                {
                    if(cut.Circle)
                    {
                        var radius=cut.Feature.Diameter!.Value/2;var loops=new IReadOnlyList<Use>[] { [ExistingEdge(cut.PositiveEdges[0],cut.Positive[0])], [ExistingEdge(cut.NegativeEdges[0],cut.Negative[0])] };
                        Face(loops,SurfaceGeometry.FromCylinder(new CylinderSurface(cut.Feature.Center-cut.Plane.Normal*(spec.Thickness/2),Direction3D.Create(Unit(cut.Plane.Normal)),radius,Direction3D.Create(Unit(cut.Plane.UAxis)))),false);
                    }
                    else for(var i=0;i<cut.Positive.Count;i++)
                    {
                        var j=(i+1)%cut.Positive.Count;var outward=-WallOutward(cut.Positive,cut.Negative,i);var loop=new[]{ExistingEdge(cut.PositiveEdges[i],cut.Positive[i]),DirectedEdge(cut.Positive[j],cut.Negative[j]),ExistingEdge(cut.NegativeEdges[i],cut.Negative[j]),DirectedEdge(cut.Negative[i],cut.Positive[i])};
                        if(edgeGeometry[cut.PositiveEdges[i]].Curve is { Kind:CurveGeometryKind.Circle3,Circle3:{ } circle })
                        {
                            var axis=Unit(cut.Positive[i]-cut.Negative[i]);var center=circle.Center-axis*(spec.Thickness/2);
                            var wall=SurfaceGeometry.FromCylinder(new CylinderSurface(center,Direction3D.Create(axis),circle.Radius,Direction3D.Create(cut.Positive[i]-circle.Center)));Face([loop],wall,Aligned(wall,Mid(cut.Positive[i],cut.Positive[j]),outward));
                        }
                        else
                        {
                            var u=cut.Positive[j]-cut.Positive[i];var v=cut.Negative[i]-cut.Positive[i];var normal=Unit(u.Cross(v));var wall=SurfaceGeometry.FromPlane(new PlaneSurface(cut.Positive[i],Direction3D.Create(normal),Direction3D.Create(Unit(u))));Face([loop],wall,Aligned(wall,Mid(cut.Positive[i],cut.Positive[j]),outward));
                        }
                    }
                }
            }
            EdgeGeometry CutCurve(SheetFeatureIr feature,SheetPlaneReference plane,bool positive,int index,Point3D a,Point3D q)
            {
                if(feature.ExactContour is not null&&index<feature.ExactContour.OuterLoop.Segments.Count&&feature.ExactContour.OuterLoop.Segments[index].Geometry is LineArcCircularArc2D arc)
                {
                    var n=Unit(plane.Normal);if(arc.SweepAngleRadians<0)n=-n;
                    var center=plane.Origin+plane.UAxis*arc.Center.X+plane.VAxis*arc.Center.Y+Unit(plane.Normal)*(positive?spec.Thickness/2:-spec.Thickness/2);
                    return new(CurveGeometry.FromCircle(new Circle3Curve(center,Direction3D.Create(n),arc.Radius,Direction3D.Create(a-center))),new(0,Math.Abs(arc.SweepAngleRadians)));
                }
                return Line(a,q);
            }
            // Faces are bound by geometry: a surface is aligned when its normal points out of the material there.
            static bool Aligned(SurfaceGeometry surface,Point3D at,Vector3D outward)
            {
                Vector3D normal=surface.Kind switch
                {
                    SurfaceGeometryKind.Plane=>surface.Plane!.Value.Normal.ToVector(),
                    SurfaceGeometryKind.Cylinder=>Radial(at,surface.Cylinder!.Value.Origin,surface.Cylinder!.Value.Axis.ToVector()),
                    _=>throw new InvalidOperationException($"Sheet faces are planes and cylinders, not {surface.Kind}.")
                };
                return normal.Dot(outward)>0d;
                static Vector3D Radial(Point3D p,Point3D origin,Vector3D axis){var d=p-origin;return d-axis*d.Dot(axis);}
            }
            static Point3D Mid(Point3D a,Point3D q)=>new((a.X+q.X)/2,(a.Y+q.Y)/2,(a.Z+q.Z)/2);
            // The wall on boundary span i of a contour (positive and negative skins as parallel point loops) faces away
            // from the region the contour encloses: right of travel when the contour runs counter-clockwise about the
            // thickness direction.
            static Vector3D WallOutward(IReadOnlyList<Point3D> positive,IReadOnlyList<Point3D> negative,int i)
            {
                var across=Vector3D.Zero;var area=Vector3D.Zero;
                for(var k=0;k<positive.Count;k++){across+=positive[k]-negative[k];var a=positive[k];var q=positive[(k+1)%positive.Count];area+=new Vector3D(a.Y*q.Z-a.Z*q.Y,a.Z*q.X-a.X*q.Z,a.X*q.Y-a.Y*q.X);}
                var n=Unit(positive[i]-negative[i]);var u=positive[(i+1)%positive.Count]-positive[i];var right=u.Cross(n);
                return area.Dot(across)>0d?right:-right;
            }
            EdgeGeometry Line(Point3D a,Point3D q){var d=q-a;return new(CurveGeometry.FromLine(new Line3Curve(a,Direction3D.Create(d))),new(0,d.Length));}
            Point3D ProjectToAxis(Point3D p,Point3D origin,Vector3D axis)=>origin+axis*((p-origin).Dot(axis));
        }

        private readonly record struct TangentSplit(double Parameter, Point3D Positive, Point3D Negative);

        private static bool HasConnectedFaces(TopologyModel topology, IReadOnlyList<FaceId> faces)
        {
            var neighbors = faces.ToDictionary(face => face, _ => new List<FaceId>());
            var firstUse = new Dictionary<EdgeId, FaceId>();
            foreach (var face in faces)
                foreach (var loop in topology.GetFace(face).LoopIds)
                    foreach (var coedge in topology.GetLoop(loop).CoedgeIds)
                    {
                        var edge = topology.GetCoedge(coedge).EdgeId;
                        if (firstUse.TryAdd(edge, face) || firstUse[edge] == face) continue;
                        var other = firstUse[edge];
                        neighbors[face].Add(other);
                        neighbors[other].Add(face);
                    }
            if (faces.Count == 0) return false;
            var seen = new HashSet<FaceId> { faces[0] };
            var pending = new Queue<FaceId>();
            pending.Enqueue(faces[0]);
            while (pending.TryDequeue(out var face))
                foreach (var other in neighbors[face])
                    if (seen.Add(other)) pending.Enqueue(other);
            return seen.Count == faces.Count;
        }

        private static SkinEdge BoundaryEdge(Patch patch, int index)
        {
            var next = (index + 1) % patch.Positive.Count;
            return new(index, patch.Positive[index], patch.Positive[next], patch.Negative[index], patch.Negative[next]);
        }

        // Plan common axial spans on both sheet skins before assigning edge IDs.
        // Bend setbacks and flange corner edits may end at different stations.
        // Only their overlapping tangent interval is shared. The rest is free edge.
        private static Dictionary<(string, int), List<TangentSplit>> PlanBendTangentSplits(IReadOnlyList<Patch> patches)
        {
            const double tolerance = 1e-8;
            var byId = patches.ToDictionary(patch => patch.Id, StringComparer.Ordinal);
            var splits = new Dictionary<(string, int), List<TangentSplit>>();
            foreach (var bend in patches.Where(patch => patch.Kind == SheetRegionKind.CylindricalBend))
            {
                Match(bend, 0, byId[bend.BendParentId!]);
                Match(bend, 2, byId[bend.BendChildId!]);
            }
            return splits;

            void Match(Patch bend, int index, Patch planar)
            {
                var tangent = BoundaryEdge(bend, index);
                var axis = Unit(tangent.PB - tangent.PA);
                var length = (tangent.PB - tangent.PA).Length;
                for (var i = 0; i < planar.Positive.Count; i++)
                {
                    var contour = planar.ExactContour?.OuterLoop.Segments;
                    if (contour is not null && i < contour.Count && contour[i].Geometry is LineArcCircularArc2D) continue;
                    var edge = BoundaryEdge(planar, i);
                    var u = (edge.PA - tangent.PA).Dot(axis);
                    var v = (edge.PB - tangent.PA).Dot(axis);
                    if (Math.Min(length, Math.Max(u, v)) - Math.Max(0d, Math.Min(u, v)) <= tolerance ||
                        !Same(edge.PA, tangent.PA + axis * u) || !Same(edge.PB, tangent.PA + axis * v) ||
                        !Same(edge.NA, tangent.NA + axis * u) || !Same(edge.NB, tangent.NA + axis * v)) continue;

                    Insert(bend.Id, index, u, length, edge.PA, edge.NA);
                    Insert(bend.Id, index, v, length, edge.PB, edge.NB);
                    var direction = Math.Sign(v - u);
                    var planarLength = Math.Abs(v - u);
                    Insert(planar.Id, i, -u * direction, planarLength, tangent.PA, tangent.NA);
                    Insert(planar.Id, i, (length - u) * direction, planarLength, tangent.PB, tangent.NB);
                }
            }

            void Insert(string id, int index, double station, double length, Point3D positive, Point3D negative)
            {
                if (station <= tolerance || station >= length - tolerance) return;
                var key = (id, index);
                if (!splits.TryGetValue(key, out var values)) splits.Add(key, values = []);
                if (!values.Any(value => Same(value.Positive, positive))) values.Add(new(station / length, positive, negative));
            }
        }
    }
}
