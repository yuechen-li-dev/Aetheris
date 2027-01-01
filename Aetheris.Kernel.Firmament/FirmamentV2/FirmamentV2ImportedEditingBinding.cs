using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public static partial class FirmamentV2Parser
{
    private static FirmamentV2SolidBinding? BindImportedStep(DeclarationSyntax declaration, List<string> diagnostics,
        string? directory, IReadOnlyDictionary<string, string>? resources)
    {
        var fields = new FirmamentSyntaxFields(declaration, diagnostics);
        var geometryValue = fields.Take("GeometryOnly");
        var geometryOnly = false;
        if (geometryValue is not null && !bool.TryParse(FirmamentSyntaxWriter.Expression(geometryValue), out geometryOnly)) fields.Invalid("GeometryOnly");
        var release = new List<int>();
        if (fields.Take("ReleasePmi") is { } releaseValue)
        {
            if (releaseValue is SequenceSyntax { Kind: SequenceKind.List } list)
                foreach (var item in list.Items)
                    if (item.Name is null && StringValue(item.Value) is ['#', .. var digits] && int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && !release.Contains(id)) release.Add(id);
                    else { fields.Invalid("ReleasePmi"); break; }
            else fields.Invalid("ReleasePmi");
            if (geometryOnly) diagnostics.Add("firmament-source-pmi-release: geometryOnly already drops every source annotation. Remove releasePmi.");
        }
        var path = StringValue(fields.Take("Path"));
        var bytePinExpression = fields.Take("Sha256");
        var textPinExpression = fields.Take("TextSha256");
        if (bytePinExpression is not null && textPinExpression is not null)
            diagnostics.Add("firmament-inline-step-source-pin-conflict: Choose sha256 for exact bytes or textSha256 for UTF-8 text with LF line endings, not both.");
        var pinExpression = bytePinExpression ?? textPinExpression;
        var textPin = bytePinExpression is null && textPinExpression is not null;
        var pin = StringValue(pinExpression);
        if (pinExpression is not null && (pin is null || pin.Length != 64 || pin.Any(c => !char.IsAsciiHexDigit(c)))) fields.Invalid(textPin ? "TextSha256" : "Sha256");
        Modules.FirmamentLockedDependency? locked = null;
        if (path is not null)
        {
            try { locked = Modules.FirmamentDependencyLock.StepPin(directory, resources, path); }
            catch (ArgumentException error) { diagnostics.Add("firmament-lock-invalid: " + error.Message); }
        }
        if (pinExpression is null && locked is not null) { pin = locked.Sha256; textPin = false; }
        var toleranceExpression = fields.Take("ImportTolerance");
        double? tolerance = null;
        if (toleranceExpression is not null)
        {
            if (FirmamentSyntaxValues.TryMeasure(toleranceExpression, "mm", out var value) && value > 0 && value <= .1) tolerance = value;
            else fields.Invalid("ImportTolerance");
            if (pin is null) diagnostics.Add("firmament-inline-step-source-pin-required: Explicit import tolerance requires a pinned source.");
        }
        if (geometryOnly && pin is null) diagnostics.Add("firmament-inline-step-source-pin-required: geometryOnly requires a pinned source.");
        if (release.Count > 0 && pin is null) diagnostics.Add("firmament-inline-step-source-pin-required: releasePmi names entities of one exact file and requires a pinned source.");
        fields.Complete();
        if (path is null || declaration.Name is null) { diagnostics.Add(InlineStepPathMissing); return null; }
        var binding = LoadInlineStep(declaration.Name.Text, path, diagnostics, directory, resources, pin, tolerance, textPin);
        if (binding is null) return null;
        var imported = (FirmamentV2InlineStepRecord)binding.Primitive;
        if (locked is not null && !locked.Sha256.Equals(imported.SourceByteHash, StringComparison.OrdinalIgnoreCase))
        { diagnostics.Add("firmament-lock-dependency-mismatch: The STEP differs from its lock entry; reinspect before updating it."); return null; }
        return binding with { Primitive = imported with { GeometryOnly = geometryOnly, ReleasePmi = release }, SourceSpan = declaration.Span, AuthoredFields = fields.AuthoredFields };
    }

    private static IReadOnlyList<FirmamentV2RecognizedRegion> BindImportedRegions(IEnumerable<DeclarationSyntax> declarations,
        Dictionary<string, FirmamentV2SolidBinding> solids, List<string> diagnostics, Action<DeclarationSyntax, int> capture)
    {
        var result = new List<FirmamentV2RecognizedRegion>();
        foreach (var declaration in declarations.Where(d => d.Type.Name.Text == "Recognize"))
        {
            var diagnosticStart = diagnostics.Count;
            if (declaration.Name is null || !solids.TryGetValue(declaration.Name.Text, out var solid) || solid.InlineStep is null)
            { diagnostics.Add(UnknownRecognitionBody); capture(declaration, diagnosticStart); continue; }
            var regions = declaration.Body?.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Region").ToArray() ?? [];
            new FirmamentSyntaxFields(declaration, diagnostics).Complete(regions.ToHashSet<StatementSyntax>());
            capture(declaration, diagnosticStart);
            var faces = new Lazy<IReadOnlyList<ImportedFaceMeasurement>>(() => ImportedBody(solid.InlineStep) is { } body ? ImportedFaceMeasurement.All(body) : []);
            foreach (var region in regions)
            {
                diagnosticStart = diagnostics.Count;
                var fields = new FirmamentSyntaxFields(region, diagnostics);
                var kind = NormalizeRecognitionKind(fields.Reference("Kind") ?? "");
                var confidence = fields.Reference("Confidence", "medium")!.ToLowerInvariant();
                if (kind is not ("Bore" or "holeShaft" or "datumPlane" or "Planar" or "Cylindrical" or "FaceSet")) diagnostics.Add(InvalidRecognitionKind);
                if (confidence is not ("low" or "medium" or "high" or "certain")) diagnostics.Add(InvalidRecognitionConfidence);
                var raw = fields.Take("StepFaceEntities");
                var friendly = fields.Take("Faces");
                var candidateValue = fields.Take("Candidate");
                var refs = new List<string>();
                if (candidateValue is not null)
                {
                    if (raw is not null || friendly is not null) fields.Invalid("Candidate");
                    if (StringValue(candidateValue) is not { } candidateId || solid.InlineStep.SourceHashPin is null || solid.InlineStep.RuntimeBody is null)
                        diagnostics.Add("firmament-imported-hole-candidate-invalid: candidate requires an exact discovered ID and a pinned InlineStep source.");
                    else
                    {
                        var found = BrepThroughHoleRevision.Discover(solid.InlineStep.RuntimeBody, solid.InlineStep.ImportToleranceMillimetres ?? .001)
                            .Candidates.SingleOrDefault(c => c.Id == candidateId);
                        if (found is null || !found.CanPlan)
                            diagnostics.Add("firmament-imported-hole-candidate-invalid: Candidate is absent or not admitted in this pinned source. " + string.Join(" | ", found?.Diagnostics ?? []));
                        else refs.AddRange(found.StepFaceEntities.Select(id => "#" + id));
                    }
                }
                else if (raw is not null && friendly is not null) diagnostics.Add(UnknownRecognitionFace);
                else if ((raw ?? friendly) is SequenceSyntax { Kind: SequenceKind.List } list)
                {
                    foreach (var argument in list.Items)
                    {
                        string? entity = null;
                        if (raw is not null && StringValue(argument.Value) is { } id && solid.InlineStep.TopologyMap.TryResolveFaceEntity(id, out _)) entity = id;
                        else if (friendly is not null && FirmamentSyntaxValues.TryMeasure(argument.Value, "", out var number)
                            && number == (int)number && solid.InlineStep.TopologyMap.TryResolveSequentialFaceId((int)number, out var ordinal)) entity = ordinal;
                        if (entity is null || argument.Name is not null) diagnostics.Add(UnknownRecognitionFace); else refs.Add(entity);
                    }
                }
                if (refs.Count == 0 || refs.Distinct().Count() != refs.Count) diagnostics.Add(UnknownRecognitionFace);
                FirmamentV2RecognitionEvidence? evidence = null;
                if (fields.Take("Evidence") is { } value)
                {
                    if (value is not ObjectSyntax obj) fields.Invalid("Evidence");
                    else
                    {
                        var e = ImportedObject(obj, "Evidence", diagnostics);
                        var family = e.Reference("SurfaceFamily");
                        if (family is not null && family.ToLowerInvariant() is not ("cylindrical" or "planar")) diagnostics.Add(RecognitionEvidenceSurfaceFamilyUnknown);
                        var radiusValue = e.Take("Radius"); double? radius = null;
                        if (radiusValue is not null)
                        { if (FirmamentSyntaxValues.TryMeasure(radiusValue, "mm", out var r) && r > 0) radius = r; else diagnostics.Add(RecognitionEvidenceRadiusInvalid); }
                        var throughValue = e.Take("Through"); bool? through = null;
                        if (throughValue is not null)
                        { if (bool.TryParse(FirmamentSyntaxWriter.Expression(throughValue), out var b)) through = b; else e.Invalid("Through"); }
                        var axis = e.Reference("Axis");
                        var centerValue = e.Take("Center"); FirmamentV2FaceLocalPoint2D? center = null; Point3D? place = null;
                        if (centerValue is not null)
                        { if (FirmamentSyntaxValues.Vector(centerValue, "mm", out var xy) && xy.Length == 2) center = new(xy[0], xy[1], "world-xy"); else if (xy is { Length: 3 }) place = new(xy[0], xy[1], xy[2]); else e.Invalid("Center"); }
                        var normalValue = e.Take("Normal"); Vector3D? normal = null;
                        if (normalValue is not null)
                        { if (FirmamentSyntaxValues.Vector(normalValue, "", out var n) && n.Length == 3 && new Vector3D(n[0], n[1], n[2]) is { Length: > 0 } way) normal = way; else e.Invalid("Normal"); }
                        var areaValue = e.Take("Area"); double? area = null;
                        if (areaValue is not null) { if (Area(areaValue) is { } a) area = a; else e.Invalid("Area"); }
                        var notes = e.Take("Notes");
                        if (notes is not null && (notes is not SequenceSyntax { Kind: SequenceKind.List } notesList
                            || notesList.Items.Any(item => item.Name is not null || StringValue(item.Value) is null))) e.Invalid("Notes");
                        e.Complete();
                        evidence = new(family is null ? [] : [family.ToLowerInvariant()], radius, axis, center, through) { Measured = new(radius, area, normal, place) };
                    }
                }
                fields.Complete();
                if (diagnostics.Count == diagnosticStart) CheckEvidence(solid, region.Name?.Text ?? "", kind, refs, evidence, faces, diagnostics);
                if (region.Name is null) diagnostics.Add(CanonicalDeclarationUnrecognized);
                else if (result.Any(r => r.BodyName == solid.Name && r.RegionName == region.Name.Text)) diagnostics.Add(DuplicateRegion);
                else result.Add(new(solid.Name, region.Name.Text, kind, refs, confidence, evidence));
                capture(region, diagnosticStart);
            }
        }
        return result;
    }

    // The body as imported. An unpinned source has not been read yet when only its entity numbers were needed.
    private static Aetheris.Kernel.Core.Brep.BrepBody? ImportedBody(FirmamentV2InlineStepRecord step) =>
        step.RuntimeBody ?? (step.SourceText is { } text && Aetheris.Kernel.Core.Step242.Step242Importer.ImportBody(text) is { IsSuccess: true } imported ? imported.Value : null);

    /// <summary>
    /// A region is a claim about faces, and its evidence is what makes the claim checkable: entity numbers change whenever a
    /// file is written again. So the evidence is measured on every import, and the kinds that exist to name faces must state
    /// enough of it to tell their face from every other.
    /// </summary>
    private static void CheckEvidence(FirmamentV2SolidBinding solid, string name, string kind, IReadOnlyList<string> refs, FirmamentV2RecognitionEvidence? evidence,
        Lazy<IReadOnlyList<ImportedFaceMeasurement>> measured, List<string> diagnostics)
    {
        var claim = evidence?.Measured ?? new(); var region = $"{solid.Name}.{name}"; var names = kind is "Planar" or "Cylindrical" or "FaceSet";
        string[] missing = [.. kind == "Cylindrical" && claim.Radius is null ? ["radius"] : Array.Empty<string>(), .. kind == "Planar" && claim.Normal is null ? ["normal"] : Array.Empty<string>(), .. names && claim.Area is null ? ["area"] : Array.Empty<string>()];
        if (!names && evidence is null) return;
        var faces = refs.Select(entity => solid.InlineStep!.TopologyMap.TryResolveFaceEntity(entity, out var id) && int.TryParse(id.AsSpan(id.LastIndexOf('-') + 1), out var number)
            ? measured.Value.FirstOrDefault(f => f.Face.Value == number) is { } face ? face with { StepEntity = entity } : null : null).ToArray();
        if (faces.Contains(null)) { diagnostics.Add($"firmament-recognize-unmeasured: The faces of '{region}' could not be measured, so its evidence cannot be checked."); return; }
        var found = faces.OfType<ImportedFaceMeasurement>().ToArray();
        if (missing.Length > 0)
        {
            var suggestion = found.Length == 1 && found[0].Kind == kind ? " This face is: " + found[0].Declaration(name, measured.Value) : $" These faces have an area of {found.Sum(f => f.Area):G7}mm2.";
            diagnostics.Add($"firmament-recognize-evidence-missing: A {kind} region states its {string.Join(" and ", missing)} as evidence, so that a revised file cannot move '{region}' to another face.{suggestion}");
            return;
        }
        var shape = kind switch { "holeShaft" => "Cylindrical", "datumPlane" => "Planar", _ => kind };
        if (evidence!.SurfaceFamilies is [var family] && found.Any(f => !f.Kind.Equals(family, StringComparison.OrdinalIgnoreCase))) shape = family == "planar" ? "Planar" : "Cylindrical";
        var wrong = claim.Contradictions(shape, found);
        if (wrong.Count > 0)
        {
            // The usual cause is a file written again with new numbers. If exactly one face still fits, say which.
            var now = found.Length == 1 ? claim.Matches(shape, measured.Value) : [];
            diagnostics.Add($"firmament-recognize-evidence-mismatch: '{region}' names {string.Join(", ", refs)}, but {string.Join("; ", wrong)}."
                + (now is [{ StepEntity: { } entity }] ? $" {entity} is the one face that fits the evidence now." : " Inspect the file again before changing the region."));
        }
        else if (names && found.Length == 1 && claim.Matches(shape, measured.Value) is { Count: > 1 } twins)
            diagnostics.Add($"firmament-recognize-evidence-ambiguous: {twins.Count} faces fit the evidence of '{region}' ({string.Join(", ", twins.Take(6).Select(t => t.StepEntity))}), so it would not notice if they changed places. Add the center: {found[0].Declaration(name, measured.Value)}");
    }

    private static double? Area(ExpressionSyntax value)
    {
        if (value is not QuantitySyntax quantity || !FirmamentSyntaxValues.TryMeasure(quantity.Value, "", out var number) || !(number > 0)) return null;
        return quantity.Unit.Text switch { "mm2" => number, "in2" => number * 645.16, _ => null };
    }

    private static IReadOnlyList<FirmamentV2ReplacementDecl> BindImportedReplacements(IEnumerable<DeclarationSyntax> declarations,
        Dictionary<string, FirmamentV2SolidBinding> solids, IReadOnlyList<FirmamentV2RecognizedRegion> regions,
        List<string> diagnostics, string source, Action<DeclarationSyntax, int> capture)
    {
        var result = new List<FirmamentV2ReplacementDecl>();
        foreach (var declaration in declarations.Where(d => d.Type.Name.Text == "Replace"))
        {
            var diagnosticStart = diagnostics.Count;
            try
            {
                var target = declaration.Name?.Text.Split('.') ?? [];
                if (target.Length != 2 || !solids.TryGetValue(target[0], out var solid) || solid.InlineStep is null) { diagnostics.Add(UnknownReplacementBody); continue; }
                var region = regions.SingleOrDefault(r => r.BodyName == target[0] && r.RegionName == target[1]);
                if (region is null) { diagnostics.Add(UnknownReplacementRegion); continue; }
                var kind = declaration.ResultType is null ? "" : NormalizeRecognitionKind(FirmamentSyntaxWriter.Expression(declaration.ResultType));
                if (kind != "holeShaft") diagnostics.Add(ReplacementUnsupportedKind);
                if (kind != region.Kind) diagnostics.Add(ReplacementKindMismatch);
                var name = (declaration.Initializer as ReferenceSyntax)?.Name.Text;
                if (name is null) { diagnostics.Add(CanonicalDeclarationUnrecognized); continue; }
                var measurements = new ImportedHoleMeasurements(solid, region, diagnostics);
                var fields = new FirmamentSyntaxFields(declaration with { ResultType = null, Initializer = null }, diagnostics, bind: measurements.Expression);
                var placement = fields.Take("On");
                string? faceEntity = null;
                if (placement is CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax owner, Member.Text: "Face" or "face" } member, Arguments.Count: 1 } call && owner.Name.Text == solid.Name
                    && call.Arguments[0].Name is null && call.Arguments[0].Default is null)
                {
                    var argument = call.Arguments[0].Value;
                    if (FirmamentSyntaxValues.TryMeasure(argument, "", out var id) && id == (int)id && solid.InlineStep.TopologyMap.TryResolveSequentialFaceId((int)id, out var entity)) faceEntity = entity;
                    else if (StringValue(argument) is { } raw && solid.InlineStep.TopologyMap.TryResolveFaceEntity(raw, out _)) faceEntity = raw;
                }
                if (faceEntity is null) diagnostics.Add(ReplacementFaceUnresolved);
                var centerValue = fields.Take("Center");
                Point3D? world = null; FirmamentV2FaceLocalPoint2D center = new(0, 0, "");
                if (Point(centerValue) is { } p) { world = p; center = new(p.X, p.Y, "world-xy"); }
                else if (FirmamentSyntaxValues.Vector(centerValue, "mm", out var xy) && xy.Length == 2) center = new(xy[0], xy[1], "");
                else diagnostics.Add(HoleCenterMissing);
                var diameter = fields.Number("Diameter", "mm");
                if (!double.IsFinite(diameter) || diameter <= 0) diagnostics.Add(ReplacementRadiusInvalid);
                if (fields.Reference("End") is not ("ThroughAll" or "throughAll")) diagnostics.Add(ReplacementEndUnsupported);
                var hostValue = fields.Take("HostSize");
                var host = FirmamentSyntaxValues.Vector(hostValue, "mm", out var size) && size.Length == 3 && size.All(v => v > 0) ? size : [];
                ThroughHoleEditBounds? within = null;
                ThroughHoleEditBounds? destinationWithin = null;
                if (fields.Take("Within") is { } envelope)
                {
                    ThroughHoleEditBounds? ReadBounds(ExpressionSyntax value)
                    {
                        if (value is not ObjectSyntax obj) { fields.Invalid("Within"); return null; }
                        var bounds = ImportedObject(obj, "EditBounds", diagnostics);
                        var min = Point(bounds.Take("Min")); var max = Point(bounds.Take("Max")); bounds.Complete();
                        if (min is not null && max is not null) return new(min.Value, max.Value);
                        fields.Invalid("Within"); return null;
                    }
                    if (envelope is SequenceSyntax { Kind: SequenceKind.List, Items.Count: 2 } list
                        && list.Items.All(a => a.Name is null && a.Default is null))
                    {
                        within = ReadBounds(list.Items[0].Value);
                        destinationWithin = ReadBounds(list.Items[1].Value);
                    }
                    else within = ReadBounds(envelope);
                    if (world is null) fields.Invalid("Center");
                    if (solid.InlineStep.SourceHashPin is null) diagnostics.Add("firmament-inline-step-source-pin-required: A local revision requires sha256 or textSha256 on InlineStep.");
                    if (hostValue is not null) diagnostics.Add("firmament-imported-hole-host-size-conflict: within edits the retained BRep; HostSize is not admitted in this operation.");
                }
                else if (host.Length != 3) diagnostics.Add(ReplacementVerificationFailed);
                fields.Complete();
                result.Add(new(solid.Name, target[1], kind, name, $"{solid.Name}.face(\"{faceEntity}\")", center, diameter / 2, "throughAll", host,
                    source.Substring(declaration.Span.Start, declaration.Span.Length))
                { WorldCenter = world, Within = within, DestinationWithin = destinationWithin, SourceSpan = declaration.Span });
            }
            finally { capture(declaration, diagnosticStart); }
        }
        return result;
    }

    private static IReadOnlyList<FirmamentV2RemovalDecl> BindImportedRemovals(IEnumerable<DeclarationSyntax> declarations,
        Dictionary<string,FirmamentV2SolidBinding> solids, IReadOnlyList<FirmamentV2RecognizedRegion> regions,
        List<string> diagnostics, Action<DeclarationSyntax,int> capture)
    {
        var result = new List<FirmamentV2RemovalDecl>();
        foreach (var declaration in declarations.Where(d => d.Type.Name.Text == "Remove"))
        {
            var start = diagnostics.Count;
            try
            {
                var target = declaration.Name?.Text.Split('.') ?? [];
                if (target.Length != 2 || !solids.TryGetValue(target[0],out var solid) || solid.InlineStep is null)
                { diagnostics.Add(UnknownReplacementBody); continue; }
                var region = regions.SingleOrDefault(r => r.BodyName == target[0] && r.RegionName == target[1]);
                if (region is null) { diagnostics.Add(UnknownReplacementRegion); continue; }
                if (region.Kind is not ("holeShaft" or "Bore")) diagnostics.Add("firmament-imported-hole-removal-kind-unsupported: Remove requires a proved Bore or HoleShaft region.");
                if (solid.InlineStep.SourceHashPin is null) diagnostics.Add("firmament-inline-step-source-pin-required: Remove requires a pinned STEP source.");
                var fields = new FirmamentSyntaxFields(declaration,diagnostics,bind: new ImportedHoleMeasurements(solid,region,diagnostics).Expression);
                if (fields.Take("Within") is ObjectSyntax obj)
                {
                    var bounds = ImportedObject(obj,"EditBounds",diagnostics);
                    var min = Point(bounds.Take("Min")); var max = Point(bounds.Take("Max")); bounds.Complete();
                    if (min is not null && max is not null) result.Add(new(solid.Name,target[1],new(min.Value,max.Value),declaration.Span));
                    else fields.Invalid("Within");
                }
                else fields.Invalid("Within");
                fields.Complete();
            }
            finally { capture(declaration,start); }
        }
        return result;
    }

    internal static FirmamentSyntaxFields ImportedObject(ObjectSyntax obj, string type, List<string> diagnostics)
    {
        if (obj.Type is not null && FirmamentSyntaxValues.Reference(obj.Type) != type || obj.Name is not null)
            diagnostics.Add($"{CanonicalDeclarationUnknown}:{type}:header");
        return FirmamentSyntaxFields.Object(obj.Type is null ? obj with { Type = new ReferenceSyntax(new(type, obj.Span), obj.Span) } : obj, null, diagnostics);
    }

    private static ImportedFinishEdit? BindImportedFinishEdit(FirmamentSyntaxFields fields, List<string> diagnostics, FirmamentV2SolidBinding solid)
    {
        var d = fields.Declaration;
        var remove = d.Type.Name.Text == "RemoveFinish";
        var kind = d.Type.Arguments is [{ Name: null, Default: null } arg] ? FirmamentSyntaxValues.Reference(arg.Value) : null;
        if (d.Modifiers.Count != 0 || d.Name is null || (remove ? d.Type.Arguments.Count != 0 : kind is not ("Fillet" or "Chamfer")) ||
            fields.Take("On") is not CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax owner, Member.Text: "Face" or "face" or "Edge" or "edge" } member,
                Arguments: [{ Name: null, Default: null } selector] } || owner.Name.Text != solid.Name ||
            StringValue(selector.Value) is not { } face || (member.Member.Text is "Face" or "face" && !solid.InlineStep!.TopologyMap.TryResolveFaceEntity(face, out _)) ||
            face.Length < 2 || face[0] != '#' || !int.TryParse(face.AsSpan(1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var entity) || entity <= 0 || solid.InlineStep!.SourceHashPin is null)
        {
            diagnostics.Add("firmament-imported-finish: Pin the STEP and select the original finish face or the edge used to add a circular rim.");
            return null;
        }
        var edge = member.Member.Text is "Edge" or "edge";
        if (remove) return new(d.Name.Text, entity, null, 0, 0, d.Span, edge);
        var field = kind == "Fillet" ? "Radius" : "Distance";
        var size = fields.Number(field, "mm", 0);
        var clearance = fields.Number("Clearance", "mm", .1);
        if (!double.IsFinite(size) || size <= 0 || !double.IsFinite(clearance) || clearance <= 0)
            diagnostics.Add($"firmament-imported-finish: Specify positive {field} and clearance in millimetres.");
        return new(d.Name.Text, entity, kind, size, clearance, d.Span, edge);
    }

    private static ImportedPatternEdit? BindImportedPattern(FirmamentSyntaxFields fields, List<string> diagnostics, FirmamentV2SolidBinding solid)
    {
        var d = fields.Declaration;
        if (d.Modifiers.Count != 0 || d.Name is null || d.Type.Arguments.Count != 0 ||
            fields.Take("On") is not CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax owner, Member.Text: "Face" or "face" },
                Arguments: [{ Name: null, Default: null } selector] } || owner.Name.Text != solid.Name ||
            StringValue(selector.Value) is not { } face || !solid.InlineStep!.TopologyMap.TryResolveFaceEntity(face, out _) ||
            !int.TryParse(face.TrimStart('#'), out var entity) || solid.InlineStep.SourceHashPin is null)
        {
            diagnostics.Add("firmament-imported-pattern: Pin the STEP and use the pattern face from imported-features inspect.");
            return null;
        }
        double? Value(string field, string unit = "mm")
        {
            if (fields.Take(field) is not { } expression) return null;
            if (FirmamentSyntaxValues.TryMeasure(expression, unit, out var n) && double.IsFinite(n)) return n;
            diagnostics.Add($"firmament-imported-pattern: Specify a finite {field} in {unit}.");
            return null;
        }
        int? Count(string field)
        {
            if (fields.Take(field) is not { } expression) return null;
            if (FirmamentSyntaxValues.TryMeasure(expression, "", out var n) && n is >= 1 and <= int.MaxValue && n == double.Truncate(n))
                return (int)n;
            diagnostics.Add($"firmament-imported-pattern: Specify {field} as a positive integer.");
            return null;
        }
        return new(d.Name.Text, entity, new(Value("CenterU"), Value("CenterV"), Count("Columns"), Count("Rows"),
            Value("PitchU"), Value("PitchV"), Count("Count"), Value("CircleDiameter"), Value("Phase", "deg"),
            Value("Diameter"), Value("MouthDiameter"), Value("CounterboreDepth"), Value("IncludedAngle", "deg"),
            Value("BlindDepth"), Value("Clearance") ?? .1), d.Span);
    }

    private static ImportedPrismEdit? BindImportedPrism(FirmamentSyntaxFields fields, List<string> diagnostics, FirmamentV2SolidBinding solid)
    {
        var d = fields.Declaration;
        var boss = d.Type.Name.Text is "ResizeBoss" or "RemoveBoss";
        if (d.Modifiers.Count != 0 || d.Name is null || d.Type.Arguments.Count != 0 ||
            fields.Take("On") is not CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax owner, Member.Text: "Face" or "face" },
                Arguments: [{ Name: null, Default: null } selector] } || owner.Name.Text != solid.Name ||
            StringValue(selector.Value) is not { } entity || !solid.InlineStep!.TopologyMap.TryResolveFaceEntity(entity, out _) ||
            solid.InlineStep.SourceHashPin is null)
        {
            diagnostics.Add("firmament-imported-profile: Pin the STEP and select the pocket floor or boss top by its original face.");
            return null;
        }
        if (d.Type.Name.Text is "RemovePocket" or "RemoveBoss")
        {
            var bores = boss ? fields.Reference("Bores") : null;
            if (bores is not (null or "Keep" or "Fill"))
                diagnostics.Add("firmament-imported-profile: Choose bores: Keep or bores: Fill.");
            return new(d.Name.Text, entity, boss, null, null, null, null, null, null, null, .1, d.Span)
                { Remove = true, KeepBores = bores is null ? null : bores == "Keep" };
        }
        double? Length(string field)
        {
            if (fields.Take(field) is not { } expression) return null;
            if (FirmamentSyntaxValues.TryMeasure(expression, "mm", out var value) && double.IsFinite(value)) return value;
            diagnostics.Add($"firmament-imported-profile: Specify {field} in millimetres.");
            return null;
        }
        var scope = fields.Reference("Scope");
        if (scope is not (null or "Pattern" or "Single"))
            diagnostics.Add("firmament-imported-profile: Choose scope: Pattern to revise the complete grid, or omit scope to edit one feature.");
        return new(d.Name.Text, entity, boss, Length(boss ? "Height" : "Depth"), Length("CenterX"), Length("CenterY"),
            Length("Width"), Length("Length"), Length("CornerRadius"), Length("Diameter"), fields.Number("Clearance", "mm", .1), d.Span)
        {
            Pattern = scope == "Pattern",
            PitchX = scope == "Pattern" ? Length("PitchX") : null,
            PitchY = scope == "Pattern" ? Length("PitchY") : null
        };
    }

    private static ImportedFaceOffset? BindImportedOffset(FirmamentSyntaxFields fields, List<string> diagnostics, FirmamentV2SolidBinding solid)
    {
        var d = fields.Declaration;
        var on = fields.Take("On");
        var size = fields.Take("Size");
        var offset = fields.Take("Offset");
        var clearance = fields.Number("Clearance", "mm", .1);
        if (!double.IsFinite(clearance) || clearance <= 0)
            diagnostics.Add("firmament-imported-offset: Specify a positive clearance in mm.");
        if (d.Modifiers.Count != 0 || d.Name is null || d.Type.Arguments.Count != 0 ||
            on is not CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax owner, Member.Text: "Face" or "face" },
                Arguments: [{ Name: null, Default: null } selector] } || owner.Name.Text != solid.Name ||
            StringValue(selector.Value) is not { } entity || !solid.InlineStep!.TopologyMap.TryResolveFaceEntity(entity, out _) ||
            solid.InlineStep.SourceHashPin is null || (size is null) == (offset is null) ||
            !FirmamentSyntaxValues.TryMeasure(size ?? offset!, "mm", out var value) || !double.IsFinite(value))
        {
            diagnostics.Add("firmament-imported-offset: Pin the STEP, select a planar face and specify either size (finished span) or offset (positive outward) in mm.");
            return null;
        }
        return new(d.Name.Text, entity, value, size is not null, clearance, d.Span);
    }

    private static ImportedFaceOffset? BindImportedMove(FirmamentSyntaxFields fields, List<string> diagnostics, FirmamentV2SolidBinding solid)
    {
        var d = fields.Declaration;
        var clearance = fields.Number("Clearance", "mm", .1);
        if (!double.IsFinite(clearance) || clearance <= 0) diagnostics.Add("firmament-imported-offset: Specify a positive clearance in mm.");
        string? Face(ArgumentSyntax item) => item is { Name: null, Default: null, Value: CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax owner, Member.Text: "Face" or "face" },
            Arguments: [{ Name: null, Default: null } selector] } } && owner.Name.Text == solid.Name && StringValue(selector.Value) is { } entity
            && solid.InlineStep!.TopologyMap.TryResolveFaceEntity(entity, out _) ? entity : null;
        var faces = fields.Take("Faces") is SequenceSyntax { Kind: SequenceKind.List } list ? list.Items.Select(Face).ToArray() : [];
        if (d.Modifiers.Count != 0 || d.Name is null || d.Type.Arguments.Count != 0 || faces.Length == 0 || faces.Contains(null) || faces.Distinct().Count() != faces.Length
            || !FirmamentSyntaxValues.Vector(fields.Take("By"), "mm", out var by) || by.Length != 3 || solid.InlineStep!.SourceHashPin is null)
        {
            diagnostics.Add("firmament-imported-offset: Pin the STEP, list distinct faces as faces: [Body.Face(\"#12\"), ...] and give by: [x, y, z] in mm.");
            return null;
        }
        return new(d.Name.Text, faces[0]!, 0, false, clearance, d.Span) { Faces = faces.OfType<string>().ToArray(), By = new(by[0], by[1], by[2]) };
    }

    private static ImportedDrill? BindImportedDrill(FirmamentSyntaxFields fields, List<string> diagnostics, FirmamentV2SolidBinding solid)
    {
        var d = fields.Declaration;
        var on = fields.Take("On");
        var center = Point(fields.Take("Center"));
        var diameter = fields.Number("Diameter", "mm");
        var clearance = fields.Number("Clearance", "mm", .1);
        var end = fields.Take("End");
        double? blind = null;
        if (end is CallSyntax { Target: ReferenceSyntax { Name.Text: "Blind" }, Arguments: [{ Name: null, Default: null } depth] }
            && FirmamentSyntaxValues.TryMeasure(depth.Value, "mm", out var mm) && mm > 0)
        {
            blind = mm;
            if (fields.Reference("Termination") != "Flat")
                diagnostics.Add("firmament-imported-drill: Select Termination: Flat. A drill-point floor is not supported on imported parts.");
        }
        else if (end is not ReferenceSyntax { Name.Text: "ThroughAll" or "throughAll" })
            diagnostics.Add("firmament-imported-drill: Use ThroughAll or Blind with a positive depth.");
        var family = d.Type.Arguments is [{ Name: null, Default: null } argument] ? FirmamentSyntaxValues.Reference(argument.Value) : null;
        BoreProfile profile = family switch
        {
            "Counterbore" => new(blind, fields.Number("CounterboreDiameter", "mm"), fields.Number("CounterboreDepth", "mm")),
            "Countersink" => new(blind, fields.Number("CountersinkDiameter", "mm"), IncludedAngle:
                FirmamentSyntaxValues.TryMeasure(fields.Take("CountersinkAngle"), "deg", out var angle) ? angle : double.NaN),
            _ => new(blind)
        };
        if (d.Modifiers.Count != 0 || d.Name is null || family is not ("Shaft" or "Counterbore" or "Countersink") ||
            on is not CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax owner, Member.Text: "Face" or "face" },
                Arguments: [{ Name: null, Default: null } selector] } || owner.Name.Text != solid.Name ||
            StringValue(selector.Value) is not { } entity || !solid.InlineStep!.TopologyMap.TryResolveFaceEntity(entity, out _) ||
            center is null || !double.IsFinite(diameter) || diameter <= 0 || solid.InlineStep.SourceHashPin is null)
        {
            diagnostics.Add("firmament-imported-drill: Pin the STEP and select a face, a Point3 center and a positive hole diameter.");
            return null;
        }
        return new(d.Name.Text, entity, center.Value, diameter, clearance, d.Span, profile);
    }

    private static FirmamentV2EdgeFinishDecl? BindImportedFinish(FirmamentSyntaxFields fields,
        List<string> diagnostics, string solid)
    {
        var kind = MechanicalFinishKind(fields, diagnostics);
        var target = fields.Word("Target");
        var selection = fields.Take("On");
        var radius = fields.Take("Radius");
        var distance = fields.Take("Distance");
        var clearance = fields.Number("Clearance", "mm", .1);
        var sizeExpression = kind == "Fillet" && distance is null ? radius
            : kind == "Chamfer" && radius is null ? distance : null;
        if (fields.Declaration.Name is not { } name || !FirmamentSyntaxValues.TryMeasure(sizeExpression, "mm", out var size))
        {
            diagnostics.Add("firmament-imported-finish-size: Use radius for a fillet or distance for a chamfer.");
            return null;
        }

        var memberName = target == "Boundary" ? "Face" : "Edge";
        if (target is not ("SingleEdge" or "CircularRim" or "Boundary")
            || selection is not CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax owner } member, Arguments.Count: 1 } call
            || owner.Name.Text != solid || !string.Equals(member.Member.Text, memberName, StringComparison.OrdinalIgnoreCase)
            || call.Arguments[0].Name is not null || StringValue(call.Arguments[0].Value) is not { } entity
            || entity.Length < 2 || entity[0] != '#' || !int.TryParse(entity.AsSpan(1),
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number <= 0)
        {
            diagnostics.Add("firmament-imported-finish-selector: Use on: Body.Edge(\"#123\") with target: SingleEdge or CircularRim, or Body.Face(\"#456\") with target: Boundary.");
            return null;
        }
        return new(name.Text, "", target, kind!, size, fields.Declaration.Span)
            { ImportedTarget = new(number, target == "Boundary", clearance) };
    }

    private static string? StringValue(ExpressionSyntax? value) => value is LiteralSyntax { Kind: LiteralKind.String } literal
        ? System.Text.Json.JsonSerializer.Deserialize(literal.Raw, FirmamentJsonContext.Default.String) : null;
    private static Point3D? Point(ExpressionSyntax? value) => value is CallSyntax { Target: ReferenceSyntax { Name.Text: "Point3" } }
        && FirmamentSyntaxValues.Vector(value, "mm", out var xyz) && xyz.Length == 3 ? new(xyz[0], xyz[1], xyz[2]) : null;
}
