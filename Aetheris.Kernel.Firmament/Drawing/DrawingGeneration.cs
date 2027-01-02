using System.Globalization;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Visualization;

namespace Aetheris.Kernel.Firmament.Drawing;

public static partial class FirmamentDrawingCompiler
{
    /// <summary>Generate sheets from an admitted part or the supported AP242 semantic PMI subset.
    /// No manufacturing tolerances, datum schemes or missing dimensions are inferred.</summary>
    public static DrawingCompileResult Generate(string sourcePath, string outputDirectory, DrawingSignoffIr? signoff = null)
        => Generate(sourcePath, outputDirectory, signoff, new());

    /// <summary>Project an already compiled product, retaining its authored PMI admission checks.
    /// The browser has no source file to reopen; STEP bytes remain the geometry authority.</summary>
    public static DrawingCompileResult GenerateFromStep(string step, string name, string sourceDocument,
        IReadOnlyList<string> expectedPmi, string outputDirectory)
        => GenerateFromStep(step, name, sourceDocument, expectedPmi, outputDirectory, new());

    public static DrawingCompileResult GenerateFromStep(string step, string name, string sourceDocument,
        IReadOnlyList<string> expectedPmi, string outputDirectory, DrawingGenerationOptions options)
    {
        try { return GeneratePart(sourceDocument, step, name, "AP242", step, expectedPmi, outputDirectory, null, options); }
        catch (InvalidOperationException e) when (e.Message.StartsWith("drawing-", StringComparison.Ordinal)) { return Failure(e.Message); }
    }

    /// <summary>A part's drawing for a download: dimensioned when its geometry is a family the planner completes, else
    /// the reference-only engineering views, marked REFERENCE ONLY and stating that the definition is incomplete.</summary>
    public static DrawingCompileResult GenerateFromStepOrReference(string step, string name, string sourceDocument,
        IReadOnlyList<string> expectedPmi, string outputDirectory, IReadOnlyList<DrawingPmiBundle>? bundles = null)
    {
        var options = new DrawingGenerationOptions { Bundles = bundles ?? [] };
        var defined = GenerateFromStep(step, name, sourceDocument, expectedPmi, outputDirectory, options);
        // Only where the planner can't define the part (its geometry or PMI is outside the families it completes); a
        // layout or requirement conflict is a real failure, not a reason to fall back.
        if (defined.IsSuccess || Shortfall(defined) is not { } reason) return defined;
        var model = GenerateFromStep(step, name, sourceDocument, expectedPmi, outputDirectory, options with { ModelDimensions = true, ReferenceReason = reason });
        if (model.IsSuccess) return model;
        return GenerateFromStep(step, name, sourceDocument, expectedPmi, outputDirectory, options with
        {
            ReferenceOnly = true,
            ReferenceReason = reason
        });
    }

    /// <summary>The most a STEP part or Firmament part supports: a complete definition when the planner proves one; else
    /// sheets dimensioned from the model, with the file's own tolerances beside the features they name; else reference
    /// views. Requirements that contradict each other or the geometry stop all three.</summary>
    public static DrawingCompileResult GenerateBest(string sourcePath, string outputDirectory, DrawingSignoffIr? signoff, DrawingGenerationOptions options)
    {
        var complete = Generate(sourcePath, outputDirectory, signoff, options);
        if (complete.IsSuccess || Shortfall(complete) is not { } reason) return complete;
        // Authored bundles say which sheet carries which requirement; the reference sheets honour that.
        var model = Generate(sourcePath, outputDirectory, signoff, options with { ModelDimensions = true, ReferenceReason = reason });
        if (model.IsSuccess || options.LinearToleranceMillimetres is not null || options.AngularToleranceDegrees is not null || options.Material is not null) return model;
        return Generate(sourcePath, outputDirectory, signoff, options with { ReferenceOnly = true, ReferenceReason = model.Diagnostics.FirstOrDefault() ?? reason });
    }

    // What the complete-definition planner cannot cover. Anything else it reports is a real conflict.
    private static string? Shortfall(DrawingCompileResult result) => result.Diagnostics.FirstOrDefault(d => ShortfallCodes.Any(code => d.StartsWith(code, StringComparison.Ordinal)));
    private static readonly string[] ShortfallCodes = ["drawing-definition-incomplete", "drawing-definition-pmi-unsupported", "drawing-pmi-family-unsupported",
        "drawing-pmi-units-unsupported", "drawing-pmi-target-unlocated", "drawing-pmi-value-unavailable", "drawing-layout-impossible"];

    public static IReadOnlyList<DrawingPmiBundle> AuthoredPmiBundles(FirmamentStepExportResult product)
        => product.RuntimeAdmissionDocument?.BoundPmi?.Bundles ?? [];

    public static IReadOnlyList<string> AuthoredPmiNames(FirmamentStepExportResult product)
    {
        var bound = product.RuntimeAdmissionDocument?.BoundPmi;
        return (bound?.Datums ?? []).Concat(bound?.Dimensions ?? []).Concat(bound?.Controls ?? []).Select(p => p.Name).ToArray();
    }

    public static DrawingCompileResult Generate(string sourcePath, string outputDirectory, DrawingSignoffIr? signoff, DrawingGenerationOptions options)
    {
        if (DrawingTitleBlockLayout.ValidateSignoff(signoff) is { } error) return Failure(error);
        if (options.LinearToleranceMillimetres is { } tolerance && (!double.IsFinite(tolerance) || tolerance <= 0))
            return Failure("drawing-linear-tolerance-invalid: Supply a finite positive tolerance in millimetres.");
        if (options.AngularToleranceDegrees is { } angle && (!double.IsFinite(angle) || angle <= 0 || angle >= 45))
            return Failure("drawing-angular-tolerance-invalid: Supply a finite positive angle below 45 degrees.");
        if (options.ReferenceOnly && (options.LinearToleranceMillimetres.HasValue || options.AngularToleranceDegrees.HasValue || options.Material is not null))
            return Failure("drawing-reference-options-unsupported: Reference-only visualization cannot consume manufacturing requirements. Omit --reference-only to plan dimensions.");
        try { return GenerateCore(sourcePath, outputDirectory, signoff, options); }
        catch (InvalidOperationException e) when (e.Message.StartsWith("drawing-", StringComparison.Ordinal)) { return Failure(e.Message); }
    }

    private static DrawingCompileResult GenerateCore(string sourcePath, string outputDirectory, DrawingSignoffIr? signoff, DrawingGenerationOptions options)
    {
        var path = Path.GetFullPath(sourcePath);
        if (!File.Exists(path)) return Failure($"drawing-source-file-missing: {path}");
        var source = File.ReadAllText(path);
        var name = Path.GetFileNameWithoutExtension(path);
        var step = source;
        var sourceKind = "AP242";
        IReadOnlyList<string> expectedPmi = [];
        if (Path.GetExtension(path).Equals(".firmament", StringComparison.OrdinalIgnoreCase))
        {
            if (IsPartDrawing(source))
                return options != new DrawingGenerationOptions() ? Failure("drawing-authored-options-unsupported: A PartDrawing states its own requirements. Put them in its source.") : PartSheets(path, source, outputDirectory, signoff);
            if (IsDrawingSource(source))
            {
                if (options != new DrawingGenerationOptions()) return Failure("drawing-authored-options-unsupported: Generation options apply to automatic part/STEP drawings; keep authored drawing requirements in its metadata.");
                return Compile(path, outputDirectory, signoff);
            }
            var compiled = FirmamentBuildAndExport.CompileSource(source, Path.GetDirectoryName(path));
            if (!compiled.IsSuccess) return new(false, null, compiled.Diagnostics.Select(d => $"{d.Source}: {d.Message}").ToArray());
            expectedPmi = AuthoredPmiNames(compiled.Value);
            step = compiled.Value.StepText;
            options = options with { Bundles = AuthoredPmiBundles(compiled.Value) };
            name = compiled.Value.DocumentName ?? name;
            sourceKind = "FirmamentPart";
        }
        else if (Path.GetExtension(path).ToLowerInvariant() is not (".step" or ".stp"))
            return Failure("drawing-input-unsupported: Generate expects a Firmament part or STEP BRep; use drawing compile for authored Assembly drawings.");

        return GeneratePart(path, source, name, sourceKind, step, expectedPmi, outputDirectory, signoff, options);
    }

    private static DrawingCompileResult GeneratePart(string path, string source, string name, string sourceKind, string step,
        IReadOnlyList<string> expectedPmi, string outputDirectory, DrawingSignoffIr? signoff, DrawingGenerationOptions options)
    {
        var imported = Step242Importer.ImportBody(step);
        if (!imported.IsSuccess) return new(false, null, imported.Diagnostics.Select(d => $"{d.Source}: {d.Message}").ToArray());
        var inspected = Step242SemanticPmiInspector.Inspect(step);
        if (!inspected.Success) return new(false, null, inspected.Diagnostics);
        // The inspector's bounded emitted subset uses file-unit measure values. Do not
        // silently label foreign unit measures as mm before per-measure unit binding exists.
        var missingPmi = expectedPmi.Where(name => !inspected.Items.Any(item => (item.AuthoredName ?? item.Name) == name)).ToArray();
        if (missingPmi.Length > 0) return Failure($"drawing-pmi-not-exported: Authored PMI has no supported AP242 projection: {string.Join(", ", missingPmi)}. Use an authored Drawing or qualify the missing PMI export family before automatic generation.");
        var parsed = Step242SubsetParser.Parse(step);
        var unsupportedPmi = parsed.Value.Entities.Where(entity =>
            (Step242SubsetDecoder.TryGetConstructor(entity.Instance, "DIMENSIONAL_SIZE") is not null
             || Step242SubsetDecoder.TryGetConstructor(entity.Instance, "DIMENSIONAL_LOCATION") is not null
             || Step242SubsetDecoder.TryGetConstructor(entity.Instance, "GEOMETRIC_TOLERANCE") is not null
             || Step242SubsetDecoder.TryGetConstructor(entity.Instance, "DATUM_FEATURE") is not null)
            && !inspected.Items.Any(item => item.EntityId == entity.Id) && !inspected.StandardMirrors.Contains(entity.Id)).Select(entity => $"#{entity.Id}:{entity.Name}").ToArray();
        if (unsupportedPmi.Length > 0) return Failure($"drawing-pmi-family-unsupported: These AP242 semantic entities require a qualified readback adapter: {string.Join(", ", unsupportedPmi)}. They were not omitted from a successful drawing.");
        // A manufacturing drawing states requirements; reference dimensions are for reference sheets.
        if (!options.ReferenceOnly && !options.ModelDimensions) inspected = inspected with { Items = inspected.Items.Where(i => !i.Reference).ToArray() };
        // Records read through the AP242 schema (foreign producers) carry every measure converted to millimetres and
        // radians from its own unit; Aetheris' native subset is read in file units and needs a millimetre file.
        var schemaRead = inspected.Items.All(i => i.Target.StartsWith("shape-aspect:", StringComparison.Ordinal));
        if (inspected.Items.Count > 0 && Math.Abs(parsed.Value.SourceMillimetresPerUnit - 1) > 1e-12 && !((options.ReferenceOnly || options.ModelDimensions) && schemaRead))
            return Failure("drawing-pmi-units-unsupported: Semantic PMI generation currently requires millimetre AP242 measures. Geometry-only reference views can use normalized imported units.");

        var body = imported.Value;
        var faceMap = body.FaceOrientationReport?.Faces.Where(f => f.SourceEvidence.SourceEntityId.HasValue)
            .ToDictionary(f => f.SourceEvidence.SourceEntityId!.Value, f => f.FaceId) ?? [];
        if (!options.ReferenceOnly && inspected.Items.Any(i => i.DimensionKind == "counterbore depth") &&
            inspected.Items.Any(i => i.DimensionKind == "height") && inspected.Items.Any(i => i.DimensionKind == "radius"))
        {
            var plate = MountDefinition.Read(body, inspected.Items, faceMap);
            return MountSheets(path, source, name, sourceKind, body, inspected.Items, plate, signoff, options, outputDirectory);
        }
        if (options.ModelDimensions)
            return options.Bundles.Count > 0 ? Failure("drawing-definition-incomplete: The source assigns its requirements to named bundles, which the reference sheets follow.")
                : GenerateModelSheets(path, source, name, sourceKind, outputDirectory, signoff, options, body, faceMap, inspected, parsed.Value);
        if ((options.ReferenceOnly ? ValidateReferencePmi(inspected.Items, faceMap) : ValidateDrawingPmi(inspected.Items, faceMap)) is { } pmiError) return Failure(pmiError);
        var membership = DrawingPmiBundle.Resolve(options.Bundles, inspected.Items);
        DrawingCompileResult Finish(DrawingIr? nominal) => nominal is not null && membership.Count == 0
            ? WriteArtifacts(nominal, Path.GetFullPath(outputDirectory), 1, 0)
            : GeneratePmiSheets(path, source, name, sourceKind, outputDirectory, signoff, options, body, faceMap, inspected, parsed.Value, membership, nominal);
        return options.ReferenceOnly ? Finish(null)
            : GenerateDefinedPart(path, source, name, sourceKind, body, inspected.Items, faceMap, signoff, options, Finish);
    }

    private static DrawingCompileResult GeneratePmiSheets(string path, string source, string name, string sourceKind,
        string outputDirectory, DrawingSignoffIr? signoff, DrawingGenerationOptions options, BrepBody body,
        IReadOnlyDictionary<int, Aetheris.Kernel.Core.Topology.FaceId> faceMap, Step242SemanticPmiInspectionResult inspected,
        Step242ParsedDocument parsed, IReadOnlyDictionary<int, DrawingPmiBundle> membership, DrawingIr? nominal)
    {
        BrepWireframeGeometry samples;
        try { samples = BrepWireframeSvgRenderer.SampleGeometry(body, new(CurveSamples: 64, Density: 5)); }
        catch (InvalidOperationException e) { return Failure("drawing-projection-unsupported: " + e.Message); }
        if (samples.Evidence.UnsupportedCurveFamilies.Count > 0)
            return Failure($"drawing-edge-projection-unsupported: {string.Join(", ", samples.Evidence.UnsupportedCurveFamilies)}");
        var definitions = new[]
        {
            (Name: "TOP", Direction: new double[] { 0, 0, 1 }),
            (Name: "FRONT", Direction: new double[] { 0, -1, 0 }),
            (Name: "RIGHT", Direction: new double[] { 1, 0, 0 })
        };
        var pmi = new Dictionary<string, PmiPresentation>(StringComparer.Ordinal);
        var targets = new Dictionary<string, IReadOnlyList<Point3D>>(StringComparer.Ordinal);
        var interiors = new Dictionary<string, (Vector3D Normal, IReadOnlyList<Point3D> Points)[]>(StringComparer.Ordinal);
        var patches = new Dictionary<int, Aetheris.Kernel.Core.Brep.Tessellation.DisplayFaceMeshPatch>();
        if (Aetheris.Kernel.Core.Brep.Tessellation.BrepDisplayTessellator.Tessellate(body,
                Aetheris.Kernel.Core.Brep.Tessellation.DisplayTessellationOptions.ForViewport(body) with { FlatFaces = Aetheris.Kernel.Core.Brep.Tessellation.FlatFaceMeshing.Outline }) is { IsSuccess: true } tessellated)
            foreach (var patch in tessellated.Value.FacePatches) patches[patch.FaceId.Value] = patch;
        static Point3D[] Centres(Aetheris.Kernel.Core.Brep.Tessellation.DisplayFaceMeshPatch patch) => Enumerable.Range(0, patch.TriangleIndices.Count / 3)
            .Select(t => { var a = patch.Positions[patch.TriangleIndices[3 * t]]; var b = patch.Positions[patch.TriangleIndices[3 * t + 1]]; var c = patch.Positions[patch.TriangleIndices[3 * t + 2]];
                return new Point3D((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3); }).ToArray();
        var cylinders = new Dictionary<string, CylinderSurface>(StringComparer.Ordinal);
        var assigned = definitions.ToDictionary(v => v.Name, _ => new List<string>());
        // Views carry a balloon per requirement; the requirement itself is one row of the PMI schedule, read in one
        // place instead of along crossing leaders. Datums keep their letter.
        var schedule = new List<IReadOnlyList<string>>();
        var dimensionKinds = new Dictionary<string, string>();
        var groupedRows = new Dictionary<string, (DrawingPmiBundle Bundle, IReadOnlyList<string> Row)>();
        var positionIds = new Dictionary<int, string>();
        var balloon = 0;
        // Authored balloon placement (Label records in the source's Pmi block), keyed by each PMI reference.
        var labelDiagnostics = new List<string>();
        var directives = sourceKind == "AP242" ? [] : DrawingLabelDirectives.Read(source, labelDiagnostics);
        if (labelDiagnostics.Count > 0) return Failure(string.Join("; ", labelDiagnostics));
        var labels = new Dictionary<string, (string? View, DrawingLabelPlacement Placement)>(StringComparer.Ordinal);
        // "#N" names an entity of an imported STEP file; the exported part renumbers entities, so the record is
        // found again by its kind and name.
        var importedItems = directives.Any(d => d.Record.StartsWith('#'))
            ? FirmamentV2.FirmamentV2Parser.Parse(source, Path.GetDirectoryName(path)).Document?.Solids.Select(s => s.InlineStep?.SourceText).OfType<string>()
                .SelectMany(text => Step242SemanticPmiInspector.Inspect(text).Items).ToArray() ?? []
            : [];
        foreach (var directive in directives)
        {
            var origin = directive.Record.StartsWith('#') ? importedItems.Where(i => $"#{i.EntityId}" == directive.Record).ToArray() : [];
            var matches = inspected.Items.Where(i => directive.Record.StartsWith('#')
                ? origin.Length == 1 && i.Kind == origin[0].Kind && i.Name == origin[0].Name
                : (i.AuthoredName ?? i.Name) == directive.Record).ToArray();
            if (matches.Length == 0 && origin.Length == 1)
            {
                // A record the producer left unnamed carries a name made from its entity number, which the export
                // renumbers; such records keep their order among records of their kind.
                bool Same(Step242SemanticPmiInspectionItem i) => i.Kind == origin[0].Kind && i.DimensionKind == origin[0].DimensionKind;
                var ordinal = importedItems.Where(Same).ToList().IndexOf(origin[0]);
                var candidates = inspected.Items.Where(Same).ToArray();
                if (ordinal >= 0 && candidates.Length == importedItems.Count(Same) && candidates[ordinal].Value == origin[0].Value) matches = [candidates[ordinal]];
            }
            if (matches.Length != 1) return Failure($"drawing-label-record-unresolved: Label '{directive.Name}' names '{directive.Record}', which {(matches.Length == 0 ? "is not a" : "is more than one")} PMI record of the exported part.");
            var item = matches[0];
            labels[$"step:{item.EntityId}:{item.AuthoredName ?? item.Name}"] = (directive.View is { } v ? DrawingLabelDirectives.Views[v] : null,
                new(directive.Side is { } side ? Enum.Parse<DrawingBalloonSide>(side, true) : null, directive.At is { } at ? new DrawingPoint2(at.X, at.Y) : null));
        }
        foreach (var inspectedItem in inspected.Items.Where(i => membership.ContainsKey(i.EntityId) || !(IsGeneralNote(i) && MaterialNote([i]) is not null)))
        {
            var item = inspectedItem with { Name = inspectedItem.AuthoredName ?? inspectedItem.Name };
            var dimensionKind = item.DimensionKind?.ToLowerInvariant();
            var reference = $"step:{item.EntityId}:{item.Name}";
            var bundle = membership.GetValueOrDefault(item.EntityId);
            if (nominal is not null && bundle is null) continue;
            if (bundle is not null && dimensionKind is not null) dimensionKinds[reference] = dimensionKind;
            void AddRow(IReadOnlyList<string> row)
            {
                if (item.Kind == "Position") positionIds.Add(item.EntityId, row[0]);
                if (bundle is null) schedule.Add(row);
                else
                {
                    // Use readable authored names in the sheet. The semantic reference retains the exact STEP id.
                    var feature = bundle.Records.Contains(item.Name) ? item.Name : item.Name.Split('.')[0];
                    var characteristic = row[1];
                    if (characteristic.StartsWith("SIZE (", StringComparison.Ordinal))
                        characteristic = characteristic[6..^1].Replace("COUNTERBORE", "C'BORE", StringComparison.Ordinal);
                    if (characteristic.StartsWith("LOCATION ", StringComparison.Ordinal))
                        characteristic = "FROM " + characteristic[9..] + " FACE";
                    groupedRows.Add(reference, (bundle, [row[0], feature, characteristic, row[2], row[3]]));
                }
            }
            var faces = item.GeometricFaceEntityIds.Where(faceMap.ContainsKey).Select(id => body.Topology.GetFace(faceMap[id])).ToArray();
            var edges = faces.SelectMany(f => f.LoopIds).Select(body.Topology.GetLoop).SelectMany(l => l.CoedgeIds)
                .Select(body.Topology.GetCoedge).Select(c => c.EdgeId.Value).ToHashSet();
            var points = samples.Boundaries.Where(line => line.EdgeId is { } id && edges.Contains(id)).SelectMany(line => line.Points).ToArray();
            // A record attached to auxiliary geometry (datum target points, isolated centre lines) is located by it.
            // Auxiliary geometry carried in its own representation can sit in another frame; points that fall outside
            // the part's envelope do not locate anything on it and are treated as no location.
            var auxiliary = faces.Length == 0 && options.ReferenceOnly
                ? item.GeometricItemEntityIds.SelectMany(g => Step242AuxiliaryGeometry.Points(parsed, g)).ToArray() : [];
            if (auxiliary.Length > 0)
            {
                var all = samples.Boundaries.SelectMany(l => l.Points).ToArray();
                var margin = .1 * Math.Max(all.Max(p => p.X) - all.Min(p => p.X), Math.Max(all.Max(p => p.Y) - all.Min(p => p.Y), all.Max(p => p.Z) - all.Min(p => p.Z)));
                if (auxiliary.Any(p => p.X < all.Min(q => q.X) - margin || p.X > all.Max(q => q.X) + margin || p.Y < all.Min(q => q.Y) - margin
                        || p.Y > all.Max(q => q.Y) + margin || p.Z < all.Min(q => q.Z) - margin || p.Z > all.Max(q => q.Z) + margin))
                    auxiliary = [];
            }
            if (faces.Length == 0)
            {
                var id0 = item.Kind == "Datum" ? item.Name : (++balloon).ToString(CultureInfo.InvariantCulture);
                if (auxiliary.Length == 0)
                {
                    // Nothing in the file says where it applies: listed, not ballooned. A guessed leader would mislead.
                    // A general note (a finish, a process) applies to the whole part by meaning, and says so.
                    AddRow([.. ScheduleRow(id0, item, null).Take(4), IsGeneralNote(item) ? "GENERAL NOTE" : $"#{item.EntityId} NOT LOCATED"]);
                    if (bundle is not null) assigned[bundle.View ?? "TOP"].Add(reference);
                    continue;
                }
                AddRow(ScheduleRow(id0, item, null));
                var auxReference = $"step:{item.EntityId}:{item.Name}";
                pmi.Add(auxReference, new(auxReference, item.Kind == "Datum" ? DrawingAnnotationKind.Datum : DrawingAnnotationKind.Note, id0, item.Value, item.Target,
                    $"{path}; STEP #{item.EntityId}; auxiliary geometry {string.Join(",", item.GeometricItemEntityIds)}; source SHA256 {StableHash(source)}"));
                targets.Add(auxReference, auxiliary);
                assigned[labels.TryGetValue(auxReference, out var auxLabel) && auxLabel.View is { } auxView ? auxView : bundle?.View ?? definitions[0].Name].Add(auxReference);
                continue;
            }
            if (points.Length == 0) return Failure($"drawing-pmi-target-unprojectable: '{item.Name}' has no supported bound edge samples.");
            var kind = dimensionKind is "holediameter" or "diameter" ? DrawingAnnotationKind.DiameterDimension : item.Kind switch
            {
                "Diameter" => DrawingAnnotationKind.DiameterDimension,
                "Datum" => DrawingAnnotationKind.Datum,
                "Position" => DrawingAnnotationKind.FeatureControlFrame,
                "Annotation" => DrawingAnnotationKind.Note,
                _ => DrawingAnnotationKind.LinearDimension
            };
            var nominalFromModel = item.Kind == "Dimension" && item.Value is null
                ? Visualization.PmiDisplayProjection.ModelNominal(item, faces.Select(f => body.TryGetFaceSurfaceGeometry(f.Id, out var g) ? g : null).OfType<SurfaceGeometry>().ToArray()) : null;
            var id = item.Kind == "Datum" ? item.Name : (++balloon).ToString(CultureInfo.InvariantCulture);
            AddRow(ScheduleRow(id, item, nominalFromModel));
            var display = item.Kind == "Datum" ? item.Name : id;
            pmi.Add(reference, new(reference, kind, display, item.Value ?? nominalFromModel, item.Target, $"{path}; STEP #{item.EntityId}; faces {string.Join(",", item.GeometricFaceEntityIds)}; source SHA256 {StableHash(source)}"));
            targets.Add(reference, points);
            // Points inside each planar target face (its tessellation's triangle centres): a leader to a surface seen
            // face-on ends on the surface with a dot, not on an edge of it.
            interiors[reference] = faces.Select(f => (Face: f, Surface: body.TryGetFaceSurfaceGeometry(f.Id, out var g) ? g : null))
                .Where(f => f.Surface?.Plane is not null && patches.ContainsKey(f.Face.Id.Value))
                .Select(f => (Normal: f.Surface!.Plane!.Value.Normal.ToVector(), Points: (IReadOnlyList<Point3D>)Centres(patches[f.Face.Id.Value]))).ToArray();
            var first = faces[0];
            body.TryGetFaceSurfaceGeometry(first.Id, out var surface);
            var axis = surface?.Cylinder?.Axis.ToVector() ?? surface?.Plane?.Normal.ToVector();
            if (kind == DrawingAnnotationKind.DiameterDimension && surface?.Cylinder is { } cylinder
                && item.Value is { } diameter && Math.Abs(diameter - 2 * cylinder.Radius) < 1e-6)
                cylinders[reference] = cylinder;
            var candidates = definitions.Select((view, i) => new JudgmentCandidate<int>(view.Name, _ => true,
                _ => axis is { } a ? Math.Abs(a.X * view.Direction[0] + a.Y * view.Direction[1] + a.Z * view.Direction[2]) : 0,
                TieBreakerPriority: i)).ToArray();
            var selected = labels.TryGetValue(reference, out var authored) && authored.View is { } authoredView
                ? authoredView : bundle?.View ?? new JudgmentEngine<int>().Evaluate(0, candidates).Selection!.Value.Candidate.Name;
            assigned[selected].Add(reference);
        }

        var width = 297d; var height = 210d;
        var metadata = nominal?.Metadata ?? new DrawingMetadataIr(name + " - engineering views", name, null, null, MaterialNote(inspected.Items),
            name + "Drawing", "AutomaticPmiSheets", Author: signoff?.Drawn.Name, Date: signoff?.Drawn.Date,
            Description: "Semantic PMI projection; manufacturing release requires engineering review") { Signoff = signoff };
        var envelope = samples.Boundaries.SelectMany(line => line.Points).ToArray();
        string[] notes = [ "DIMENSIONS: mm. SOURCE PMI GOVERNS.",
            "INCOMPLETE GEOMETRY DEFINITION - NOT FOR MANUFACTURE.",
            FormattableString.Invariant($"REFERENCE ENVELOPE (mm): X ~{envelope.Max(p => p.X) - envelope.Min(p => p.X):0.###} / Y ~{envelope.Max(p => p.Y) - envelope.Min(p => p.Y):0.###} / Z ~{envelope.Max(p => p.Z) - envelope.Min(p => p.Z):0.###}. SAMPLED; NO TOLERANCE."),
            inspected.Items.Count == 0 ? "NO SUPPORTED SEMANTIC PMI FOUND. GEOMETRY VIEWS ONLY." : "MATCH BALLOONS TO PMI TABLE IDS.",
            "VALUES IN PARENTHESES ARE MODEL NOMINALS FOR SIZES THE FILE STATES WITHOUT A VALUE (REFERENCE)." ];
        var requested = new List<(string Name, double[] Direction, string? Bundle, string[] Pmi, IReadOnlyList<string>[] Rows)>();
        foreach (var view in definitions)
        foreach (var group in assigned[view.Name].GroupBy(r => groupedRows.GetValueOrDefault(r).Bundle?.Name))
        foreach (var chunk in group.Chunk(group.Key is null ? 18 : 5))
            requested.Add((view.Name, view.Direction, group.Key, chunk.Where(pmi.ContainsKey).ToArray(),
                group.Key is null ? [] : chunk.Select(r => groupedRows[r].Row).ToArray()));

        var pages = nominal?.Pages.ToList() ?? [];
        var basics = PlanBasicLocations(body, inspected.Items, faceMap, positionIds);
        if (basics.Select(x => x.Control).Distinct().Count() != positionIds.Count)
            notes = [.. notes, "INCOMPLETE BASIC DIMENSIONS. CHECK AXIS LOCATIONS IN MODEL."];
        if (nominal is null)
        {
            var overview = OverviewViews(name, body);
            var overviewScheme = Zones(width, height);
            pages.Add(new(1, DrawingPageOrientation.Landscape, width, height, new(12, 20, 273, 145), overview, [], [], notes, overviewScheme,
                DrawingTitleBlockLayout.Create(metadata, new Dictionary<string, string> { ["Product"] = name, ["Units"] = "mm", ["Scale"] = "SEE VIEWS",
                    ["View"] = "OVERVIEW", ["Sheet"] = $"1/{requested.Count + 1}", ["Status"] = "REFERENCE ONLY" }, width, height, new(1, "D5")),
                LocateNotes(notes, 1, overviewScheme, DrawingTitleBlockLayout.NotesArea(width, height))));
        }
        var status = nominal?.Pages[0].InformationBlock!.Fields["Status"] ?? "REFERENCE ONLY";
        var projections = new Dictionary<(string, DrawingHiddenLinePolicy), DrawingViewIr>();
        if (basics.Count > 0)
        {
            var policy = DrawingHiddenLinePolicy.VisibleAndHidden;
            var top = DrawingProjectionEngine.Project([new(name, name, body)], "TOP", DrawingProjectionKind.Orthographic,
                policy, [0, 0, 1], [], new(0, 0, 124, 124), new(2, "B2"));
            projections.Add(("TOP", policy), top);
            foreach (var group in basics.GroupBy(b => b.Frame))
            foreach (var chunk in group.Chunk(14))
                pages.Add(BasicLocationSheet(name, metadata, status, pages.Count + 1, top, chunk));
        }
        foreach (var request in requested)
        {
            var page = pages.Count + 1;
            var scheme = Zones(width, height);
            var tableHeight = request.Bundle is null ? 0 : 7 * (request.Rows.Length + 1);
            string[] columns = ["ID", "FEATURE", "CONTROL", "VALUE (mm)", "DATUMS"];
            var widths = request.Bundle is null ? [] : MinimumColumnWidths(columns, request.Rows);
            var caption = $"PMI / {request.Bundle} / {request.Name}";
            var captionWidth = request.Bundle is null ? 0 : DrawingInterFont.Load().MeasureMillimetres(caption, 3.4);
            if (captionWidth > 273) return Failure("drawing-layout-impossible: Shorten the bundle name so its heading fits the sheet.");
            var sideWidth = Math.Max(110, Math.Ceiling(Math.Max(widths.Sum(), captionWidth)));
            var reserve = tableHeight == 0 ? 0 : tableHeight + 10;
            var viewport = new DrawingRect(12, 20, 273, 134 - reserve);
            // Balloons ring the geometry, so the view takes the sheet's middle with one balloon ring of margin on every
            // side (26..271 x 41..140 mm); the projection keeps 12 mm of its own inside the rectangle it is given.
            var geometryViewport = new DrawingRect(14, 29, 269, 123 - reserve);
            // Project each orientation once, including the outlines of curved faces on profile views.
            // Page layout only translates and scales that geometry, never recomputes visibility.
            var policy = request.Bundle is null ? DrawingHiddenLinePolicy.Wireframe : DrawingHiddenLinePolicy.VisibleAndHidden;
            if (!projections.TryGetValue((request.Name, policy), out var template))
            {
                template = DrawingProjectionEngine.Project([new(name, name, body)], request.Name, DrawingProjectionKind.Orthographic,
                    policy, request.Direction, [], new(0, 0, 124, 124), new(page, "B2"));
                projections.Add((request.Name, policy), template);
            }
            double Fit(DrawingRect area) => StandardScale(Math.Min((area.Width - 24) / template.GeometryBounds.Width,
                (area.Height - 24) / template.GeometryBounds.Height) * template.Scale);
            var tableBounds = new DrawingRect(12, 154 - tableHeight, 273, tableHeight);
            var side = new DrawingRect(14, 29, 265 - sideWidth, 123);
            if (request.Bundle is not null && sideWidth < 165 && !request.Pmi.Any(r => labels.GetValueOrDefault(r).Placement?.At is not null)
                && Fit(side) > Fit(geometryViewport))
            {
                geometryViewport = side;
                viewport = new(12, 20, 269 - sideWidth, 134);
                tableBounds = new(285 - sideWidth, 35, sideWidth, tableHeight);
            }
            var scaled = AtScale(template, Fit(geometryViewport));
            var view = Translate(scaled, geometryViewport.Center.X - scaled.GeometryBounds.Center.X,
                geometryViewport.Center.Y - scaled.GeometryBounds.Center.Y) with { Location = new(page, "B2"), AssignedPmi = request.Pmi };
            view = view with { Viewport = viewport, PmiBundle = request.Bundle };
            var fields = new Dictionary<string, string> { ["Product"] = name, ["Units"] = "mm", ["Scale"] = DrawingScaleText.Ratio(view.Scale),
                ["View"] = request.Name, ["Sheet"] = $"{page}/{requested.Count + 1}", ["Status"] = status };
            IReadOnlyList<DrawingTableIr> tables = request.Bundle is null ? [] : [new(caption,
                columns, request.Rows, name, "Named PMI bundle. Values from AP242 readback.", DrawingTableKind.Design,
                tableBounds, new(page, tableBounds.X > 12 ? "B5" : "C2")) { ColumnWidths = FitColumns(widths, tableBounds.Width) }];
            string[] pageNotes = request.Bundle is null ? notes :
                [ "DIMENSIONS IN mm. BALLOONS REFER TO THIS SHEET.",
                  nominal is null ? "INCOMPLETE GEOMETRY DEFINITION - NOT FOR MANUFACTURE." : "REFERENCE COPY. SHEET 1 GOVERNS DIMENSIONS AND NOTES." ];
            var info = DrawingTitleBlockLayout.Create(metadata, fields, width, height, new(page, "D5"));
            pages.Add(new(page, DrawingPageOrientation.Landscape, width, height, new(12, 20, 273, 145), [view], [], tables, pageNotes,
                scheme, info, LocateNotes(pageNotes, page, scheme, DrawingTitleBlockLayout.NotesArea(width, height))));
        }
        // The PMI schedule: one row per requirement, as many sheets as it needs.
        const int rowsPerSheet = 15;
        var scheduleSheets = schedule.Chunk(rowsPerSheet).ToArray();
        var total = pages.Count + scheduleSheets.Length;
        pages = pages.Select(p => p with { InformationBlock = p.InformationBlock is { } block
            ? DrawingTitleBlockLayout.Create(metadata, new Dictionary<string, string>(block.Fields) { ["Sheet"] = $"{p.PageNumber}/{total}" }, width, height, new(p.PageNumber, "D5")) : null }).ToList();
        foreach (var (rows, index) in scheduleSheets.Select((r, i) => (r, i)))
        {
            var page = pages.Count + 1; var scheme = Zones(width, height);
            var table = new DrawingTableIr(scheduleSheets.Length > 1 ? $"PMI SCHEDULE ({index + 1}/{scheduleSheets.Length})" : "PMI SCHEDULE",
                ["ID", "CHARACTERISTIC", "REQUIREMENT (mm)", "DATUMS", "STEP"], rows, name,
                "AP242 semantic PMI read through the schema; values converted to millimetres and degrees from each measure's unit.",
                DrawingTableKind.Design, new(12, 30, 273, 7 * (rows.Length + 1)), new(page, "B2"));
            if (membership.Count > 0 || rows.Any(row => row.Any(cell => DrawingInterFont.Load().MeasureMillimetres(cell, 2.8) > 51)))
                table = table with { ColumnWidths = FitColumns(MinimumColumnWidths(table.Columns, table.Rows), table.Bounds.Width, valueColumn: 2) };
            var fields = new Dictionary<string, string> { ["Product"] = name, ["Units"] = "mm", ["Scale"] = "-", ["View"] = "PMI SCHEDULE",
                ["Sheet"] = $"{page}/{total}", ["Status"] = "REFERENCE ONLY" };
            pages.Add(new(page, DrawingPageOrientation.Landscape, width, height, new(12, 20, 273, 145), [], [], [table], notes, scheme,
                DrawingTitleBlockLayout.Create(metadata, fields, width, height, new(page, "D5")), LocateNotes(notes, page, scheme, DrawingTitleBlockLayout.NotesArea(width, height))));
        }
        var compact = nominal is null && labels.Count == 0 && basics.Count > 0
            && basics.Select(x => x.Control).Distinct().Count() == positionIds.Count
            ? CompactReferenceSheets(pages, metadata, name, basics) : null;
        // A dense layout must pass the same measured balloon and collision checks as separate sheets.
        var layout = compact is null ? null : Arrange(compact);
        if (layout is null || layout.Diagnostics.Count > 0) layout = Arrange(pages);
        if (layout.Diagnostics.Count > 0) return new(false, null, layout.Diagnostics);

        DrawingAnnotationLayout.Result Arrange(IReadOnlyList<DrawingPageIr> plan)
        {
            var balloonDiagnostics = new List<string>();
            var assignedByView = new Dictionary<(int, string), IReadOnlyList<string>>();
            var placed = new List<DrawingPageIr>();
            foreach (var page in plan)
            {
                var annotations = page.Annotations.ToList();
                var views = new List<DrawingViewIr>();
                foreach (var view in page.Views)
                {
                    if (view.AssignedPmi.Count == 0) { views.Add(view); continue; }
                    assignedByView[(page.PageNumber, view.Identity)] = view.AssignedPmi;
                    views.Add(PlaceBalloons(page, view, annotations, balloonDiagnostics) with { AssignedPmi = [] });
                }
                placed.Add(page with { Views = views, Annotations = annotations });
            }
            var result = DrawingAnnotationLayout.Layout(placed, pmi);
            return result with
            {
                Diagnostics = [.. balloonDiagnostics, .. result.Diagnostics],
                Pages = result.Pages.Select(page => page with { Views = page.Views.Select(v =>
                    assignedByView.TryGetValue((page.PageNumber, v.Identity), out var assigned) ? v with { AssignedPmi = assigned } : v).ToArray() }).ToArray()
            };
        }

        DrawingViewIr PlaceBalloons(DrawingPageIr page, DrawingViewIr view, List<DrawingAnnotationIr> annotations,
            List<string> balloonDiagnostics)
        {
            var bundled = view.PmiBundle is not null || view.PmiBundles.Count > 0;
            var surfaceAnchors = new HashSet<string>();
            DrawingPoint2 Project(Point3D p)
            {
                var c = view.Camera!;
                return new(c.OriginX + view.Scale * (p.X * c.Right[0] + p.Y * c.Right[1] + p.Z * c.Right[2]),
                    c.OriginY - view.Scale * (p.X * c.Up[0] + p.Y * c.Up[1] + p.Z * c.Up[2]));
            }
            // A leader ends on the feature where it reads best: the sample of its outline nearest the outline's middle
            // (a hole's rim, the middle of an edge-on face), not an arbitrary extreme point.
            var occupiedAnchors = new List<DrawingPoint2>();
            var anchors = view.AssignedPmi.ToDictionary(reference => reference, reference =>
            {
                var d = view.Direction3;
                var facing = interiors.GetValueOrDefault(reference)?.Where(f => Math.Abs(f.Normal.X * d[0] + f.Normal.Y * d[1] + f.Normal.Z * d[2]) > .9)
                    .SelectMany(f => f.Points).Select(Project).ToArray() ?? [];
                if (facing.Length > 0)
                {
                    // Inside the face, near its middle.
                    var centre = new DrawingPoint2(facing.Average(p => p.X), facing.Average(p => p.Y));
                    surfaceAnchors.Add(reference);
                    var point = facing.MinBy(p => Math.Pow(p.X - centre.X, 2) + Math.Pow(p.Y - centre.Y, 2)
                        + occupiedAnchors.Count(a => Math.Pow(p.X - a.X, 2) + Math.Pow(p.Y - a.Y, 2) < 36) * 64);
                    if (bundled) occupiedAnchors.Add(point);
                    return point;
                }
                var projected = targets[reference].Select(Project).ToArray();
                var mid = new DrawingPoint2(projected.Average(p => p.X), projected.Average(p => p.Y));
                double Distance(DrawingPoint2 a, DrawingPoint2 b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
                // For an elevation, pick the high rim of a raised feature or the low rim of
                // a recess. At the interface between them the same point could label either.
                var kind = dimensionKinds.GetValueOrDefault(reference);
                if (view.Identity != "TOP" && kind is "height" or "depth" or "counterbore depth" or "thickness")
                {
                    var y = kind == "height" ? projected.Min(p => p.Y) : projected.Max(p => p.Y);
                    mid = new(kind == "thickness" ? projected.Max(p => p.X) : mid.X, y);
                }
                if (kind == "chamfer") mid = new(projected.Max(p => p.X), projected.Min(p => p.Y));
                var preferred = projected.MinBy(p => Distance(p, mid));
                if (!bundled) return preferred;
                // Separate arrows for related controls, always landing on a sample of the actual feature.
                var anchor = projected.MinBy(p => Distance(p, preferred) + occupiedAnchors.Sum(a => 3 * Math.Max(0, 6 - Distance(a, p))));
                occupiedAnchors.Add(anchor);
                return anchor;
            }, StringComparer.Ordinal);
            view = view with { SemanticAnchors = anchors };
            var keepouts = new List<DrawingRect> { new(view.Viewport.X, view.Viewport.Y, view.Viewport.Width, 6) };
            keepouts.AddRange((page.LocatedNotes ?? []).Select(n => n.Bounds));
            if (page.InformationBlock is { } info) keepouts.Add(info.Bounds);
            keepouts.AddRange(annotations.Select(a => a.SelectedCandidate.Body));
            var strokes = annotations.SelectMany(a => a.Strokes).ToArray();
            var requests = view.AssignedPmi.Select(reference =>
            {
                var semantic = pmi[reference];
                var placement = labels.TryGetValue(reference, out var label) && (label.Placement.Side is not null || label.Placement.At is not null) ? label.Placement : null;
                return new DrawingBalloonLayout.Request(reference, semantic.Display, semantic.Kind, semantic.Provenance, semantic.Kind == DrawingAnnotationKind.Datum, placement)
                    { SurfaceAnchor = surfaceAnchors.Contains(reference) };
            }).ToArray();
            var (balloons, problems) = DrawingBalloonLayout.Place(view, requests, keepouts, strokes);
            balloonDiagnostics.AddRange(problems);
            annotations.AddRange(balloons);
            return view;
        }

        var dimensioned = layout.Pages.Select(page => page with
        {
            Annotations = page.Annotations.Select(annotation =>
            {
                if (!cylinders.TryGetValue(annotation.SemanticReference, out var cylinder)) return annotation;
                var view = page.Views.Single(v => v.Identity == annotation.AssignedView);
                // The register carries the diameter. An extra arrow through a concentric bore could
                // look like a dimension of its boss or the adjacent recess.
                if (view.PmiBundle is not null || view.PmiBundles.Count > 0) return annotation;
                var axis = cylinder.Axis.ToVector(); var direction = view.Direction3;
                if (Math.Abs(axis.X * direction[0] + axis.Y * direction[1] + axis.Z * direction[2]) < 1 - 1e-8) return annotation;
                var points = targets[annotation.SemanticReference];
                var v = points.Max(p => (p - cylinder.Origin).Dot(axis) * (axis.X * direction[0] + axis.Y * direction[1] + axis.Z * direction[2]));
                v *= axis.X * direction[0] + axis.Y * direction[1] + axis.Z * direction[2];
                var center = cylinder.Origin + axis * v;
                var camera = view.Camera!;
                var projected = new DrawingPoint2(camera.OriginX + view.Scale * (center.X * camera.Right[0] + center.Y * camera.Right[1] + center.Z * camera.Right[2]),
                    camera.OriginY - view.Scale * (center.X * camera.Up[0] + center.Y * camera.Up[1] + center.Z * camera.Up[2]));
                var r = cylinder.Radius * view.Scale;
                // Small holes use the rim leader alone; three arrowheads inside a tiny circle are unreadable.
                if (2 * r < 8) return annotation;
                return annotation with { DimensionLines = [new(new(projected.X - r, projected.Y), new(projected.X + r, projected.Y), true, true)] };
            }).ToArray()
        }).ToArray();
        if (nominal is not null)
            return WriteArtifacts(nominal with { Pages = LocateAnnotations(dimensioned), LayoutEvidence = layout.Evidence }, Path.GetFullPath(outputDirectory), 1, 0);
        var drawing = new DrawingIr(name + "Drawing", metadata,
            new(name, null, "AutomaticPmiSheets", new Dictionary<string, string> { ["Source"] = path, ["SHA256"] = StableHash(source) }, StableHash(source)[..16], [], sourceKind),
            LocateAnnotations(dimensioned), layout.Evidence, new(0, 0, 0, 0, 0), [],
            membership.Count > 0 ? "Bundle sheets classify visible and hidden edges against tessellated faces. Unassigned PMI views retain wireframe edges." :
            "Shared BRepWireframe sampler: trimmed exact edge curves and optional surface isolines. Wireframe intentionally displays rear edges; no HLR completeness claim.",
            new("Inter", "Embedded TrueType / Type0 Identity-H", "Embedded Inter advance widths", new Dictionary<string, double> { ["body"] = 2.8, ["label"] = 3.2, ["title"] = 4.0 }))
        { DefinitionEvidence = new(false, false, false, false, "ReferenceOnly", [], [options.ReferenceReason ?? "Complete nominal dimensions and manufacturing requirements were not planned."], new Dictionary<string, double>(), []) };
        return WriteArtifacts(drawing, Path.GetFullPath(outputDirectory), 1, 0);
    }

    private static double[] MinimumColumnWidths(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var font = DrawingInterFont.Load();
        return headers.Select((header, i) => 4 + Math.Max(font.MeasureMillimetres(header, 3.2),
            rows.Select(row => font.MeasureMillimetres(row[i], 2.8)).DefaultIfEmpty().Max())).ToArray();
    }

    private static double[] FitColumns(double[] widths, double available, int valueColumn = 3)
    {
        var spare = available - widths.Sum();
        if (spare < 0) throw new InvalidOperationException("drawing-layout-impossible: PMI table text exceeds the available width. Shorten long notes or separate their bundles.");
        return widths.Select((w, i) => w + spare * (i == valueColumn ? .4 : .15)).ToArray();
    }

    private static double StandardScale(double fit)
    {
        var decade = Math.Pow(10, Math.Floor(Math.Log10(fit)));
        return new[] { 1d, 2d, 5d }.Where(m => m * decade <= fit * (1 + 1e-12)).Max() * decade;
    }

    /// <summary>A note that names no geometry (a material, a finish, a process) is a general note of the sheet: it goes in
    /// the notes, not on a leader. A note that does name geometry is located by it like any other record.</summary>
    internal static bool IsGeneralNote(Step242SemanticPmiInspectionItem item) =>
        item.Kind == "Annotation" && item.GeometricFaceEntityIds.Count == 0 && item.GeometricItemEntityIds.Count == 0 && !string.IsNullOrWhiteSpace(item.Text);

    internal static string? MaterialNote(IReadOnlyList<Step242SemanticPmiInspectionItem> items) =>
        items.Where(IsGeneralNote).FirstOrDefault(i => string.Equals(i.AuthoredName ?? i.Name, "Material", StringComparison.OrdinalIgnoreCase))?.Text?.Trim();

    /// <summary>The general notes other than the material, which the title block states.</summary>
    internal static string[] GeneralNoteLines(IReadOnlyList<Step242SemanticPmiInspectionItem> items) =>
        items.Where(IsGeneralNote).Where(i => !string.Equals(i.AuthoredName ?? i.Name, "Material", StringComparison.OrdinalIgnoreCase)).Select(GeneralNoteLine).ToArray();

    internal static string GeneralNoteLine(Step242SemanticPmiInspectionItem item) =>
        $"{(item.AuthoredName ?? item.Name).ToUpperInvariant()}: {item.Text!.Trim().ToUpperInvariant()}";

    private static string? ValidateDrawingPmi(IReadOnlyList<Step242SemanticPmiInspectionItem> items,
        IReadOnlyDictionary<int, Aetheris.Kernel.Core.Topology.FaceId> faceMap)
    {
        foreach (var item in items)
        {
            var name = item.AuthoredName ?? item.Name;
            var kind = item.DimensionKind?.ToLowerInvariant();
            if (item.Kind == "Dimension" && kind is not ("distance" or "lineardistancetodatum" or "diameter" or "holediameter"))
                return $"drawing-pmi-family-unsupported: Dimension '{name}' has unqualified kind '{item.DimensionKind ?? "unknown"}'. A millimetre label was not guessed.";
            if (IsGeneralNote(item)) continue;
            if (!item.GeometricFaceEntityIds.Any(faceMap.ContainsKey))
                return $"drawing-pmi-target-unlocated: '{name}' (STEP #{item.EntityId}, target '{item.Target}') has no imported geometric face association. A model-center leader would be misleading.";
            if (item.Kind is "Dimension" or "Diameter" or "Position" && (item.Value is not { } value || !double.IsFinite(value)
                || (item.Kind == "Diameter" || kind is "diameter" or "holediameter") && value <= 0))
                return $"drawing-pmi-value-unavailable: '{name}' (STEP #{item.EntityId}) has no admitted finite nominal value. The drawing did not substitute zero.";
            if (item.Depth is { } depth && (!double.IsFinite(depth) || depth <= 0)) return $"drawing-pmi-value-unavailable: '{name}' has an invalid hole depth.";
        }
        return null;
    }

    /// <summary>
    /// The first sheet: TOP over FRONT, RIGHT beside FRONT (third-angle, aligned), at one standard scale fitted to the
    /// part's real extents in the area above the title block; the isometric takes the free top-right quadrant at its own
    /// standard scale. Ortho views draw hidden edges thin, grey and dashed so the visible outline dominates, and drop them
    /// when they outweigh the visible edges; the isometric
    /// shows visible edges and curved-face contours only, so it reads as a solid rather than a tangle of rear edges.
    /// </summary>
    private static DrawingViewIr[] OverviewViews(string name, BrepBody body)
    {
        // Area for views: inside the border, above the title block and notes (y 157), with room for each view's label.
        const double left = 14, top = 22, right = 283, bottom = 154, gap = 14, label = 6;
        DrawingViewIr Raw(string view, double[] direction, DrawingProjectionKind projection, DrawingHiddenLinePolicy policy) =>
            DrawingProjectionEngine.Project([new(name, name, body)], view, projection, policy, direction, [], new(0, 0, 124, 124), new(1, "B2"));
        var topView = Raw("TOP", [0, 0, 1], DrawingProjectionKind.Orthographic, DrawingHiddenLinePolicy.VisibleAndHidden);
        var front = Raw("FRONT", [0, -1, 0], DrawingProjectionKind.Orthographic, DrawingHiddenLinePolicy.VisibleAndHidden);
        var side = Raw("RIGHT", [1, 0, 0], DrawingProjectionKind.Orthographic, DrawingHiddenLinePolicy.VisibleAndHidden);
        var iso = Raw("ISOMETRIC", [1, 1, 1], DrawingProjectionKind.Isometric, DrawingHiddenLinePolicy.VisibleOnly);
        // Hidden edges help a simple part and bury a dense one: a view whose hidden linework outweighs its visible
        // linework shows visible edges only.
        static double Length(IEnumerable<DrawingProjectedPrimitiveIr> ps) =>
            ps.Sum(p => p.Points.Zip(p.Points.Skip(1), (u, v) => Math.Sqrt(Math.Pow(u.X - v.X, 2) + Math.Pow(u.Y - v.Y, 2))).Sum());
        DrawingViewIr Declutter(DrawingViewIr v) =>
            Length(v.Primitives.Where(p => p.Kind == DrawingPrimitiveKind.Hidden)) > Length(v.Primitives.Where(p => p.Kind != DrawingPrimitiveKind.Hidden))
                ? v with { Primitives = v.Primitives.Where(p => p.Kind != DrawingPrimitiveKind.Hidden).ToArray(), HiddenLinePolicy = DrawingHiddenLinePolicy.VisibleOnly } : v;
        topView = Declutter(topView); front = Declutter(front); side = Declutter(side);
        (double W, double H) Model(DrawingViewIr v) => (v.GeometryBounds.Width / v.Scale, v.GeometryBounds.Height / v.Scale);
        var (topW, topH) = Model(topView); var (frontW, frontH) = Model(front); var (sideW, sideH) = Model(side);
        // Columns: max(TOP, FRONT) width | RIGHT width. Rows: TOP height | max(FRONT, RIGHT) height. Each row carries a label.
        var fit = Math.Min((right - left - gap) / (Math.Max(topW, frontW) + sideW),
            (bottom - top - gap - 2 * label) / (topH + Math.Max(frontH, sideH)));
        var scale = StandardScale(fit);
        var column = Math.Max(topW, frontW) * scale; var row = topH * scale; var lower = Math.Max(frontH, sideH) * scale;
        var x0 = left; var x1 = x0 + column + gap; var sideRight = x1 + sideW * scale;
        var y0 = top + label; var y1 = y0 + row + gap + label;
        DrawingViewIr Put(DrawingViewIr view, double s, double centreX, double centreY)
        {
            var scaled = AtScale(view, s); var c = scaled.GeometryBounds.Center;
            return Translate(scaled, centreX - c.X, centreY - c.Y);
        }
        var placed = new List<DrawingViewIr> { Put(topView, scale, x0 + column / 2, y0 + row / 2) };
        // The isometric takes whichever free region shows it largest: beside TOP above RIGHT, or right of RIGHT at full
        // height (tall or narrow parts leave the second one wider).
        var (isoW, isoH) = Model(iso);
        var regions = new[]
        {
            (Name: "beside-top", Area: new DrawingRect(x1, top + label, right - x1, y1 - label - gap / 2 - (top + label))),
            (Name: "right-of-right", Area: new DrawingRect(sideRight + gap, top + label, right - sideRight - gap, bottom - top - label))
        };
        double Fit(DrawingRect area) => Math.Min(area.Width / isoW, area.Height / isoH);
        var chosen = new JudgmentEngine<int>().Evaluate(0, regions.Select((r, i) => new JudgmentCandidate<int>(r.Name,
            _ => r.Area.Width > 20 && r.Area.Height > 20,
            // A larger standard scale wins; at equal scale the conventional top-right place does.
            _ => StandardScale(Math.Max(1e-9, Fit(r.Area))), TieBreakerPriority: i)).ToArray()).Selection?.Candidate.Name;
        var isoArea = regions.FirstOrDefault(r => r.Name == chosen).Area;
        if (chosen is not null)
            placed.Add(Put(iso, StandardScale(Fit(isoArea)), isoArea.X + isoArea.Width / 2, isoArea.Y + isoArea.Height / 2));
        placed.Add(Put(front, scale, x0 + column / 2, y1 + lower / 2));
        placed.Add(Put(side, scale, x1 + sideW * scale / 2, y1 + lower / 2));
        // Centre the whole composition in the area; each label sits just above its geometry.
        var minX = placed.Min(v => v.GeometryBounds.X); var maxX = placed.Max(v => v.GeometryBounds.Right);
        var minY = placed.Min(v => v.GeometryBounds.Y) - label; var maxY = placed.Max(v => v.GeometryBounds.Bottom);
        var dx = (left + right - minX - maxX) / 2; var dy = (top + bottom - minY - maxY) / 2;
        return placed.Select(v =>
        {
            var moved = Translate(v, dx, dy); var g = moved.GeometryBounds;
            return moved with { Viewport = new(g.X, g.Y - label, Math.Max(g.Width, 40), g.Height + label) };
        }).ToArray();
    }

    private static DrawingViewIr Translate(DrawingViewIr view, double dx, double dy)
    {
        DrawingPoint2 Move(DrawingPoint2 p) => new(p.X + dx, p.Y + dy);
        var camera = view.Camera!;
        return view with
        {
            Primitives = view.Primitives.Select(p => p with { Points = p.Points.Select(Move).ToArray() }).ToArray(),
            GeometryBounds = new(view.GeometryBounds.X + dx, view.GeometryBounds.Y + dy, view.GeometryBounds.Width, view.GeometryBounds.Height),
            SemanticAnchors = view.SemanticAnchors.ToDictionary(a => a.Key, a => Move(a.Value), StringComparer.Ordinal),
            Camera = camera with { OriginX = camera.OriginX + dx, OriginY = camera.OriginY + dy }
        };
    }

    private static DrawingViewIr AtScale(DrawingViewIr view, double scale)
    {
        var ratio = scale / view.Scale; var center = view.GeometryBounds.Center;
        DrawingPoint2 Map(DrawingPoint2 p) => new(center.X + (p.X - center.X) * ratio, center.Y + (p.Y - center.Y) * ratio);
        var topLeft = Map(new(view.GeometryBounds.X, view.GeometryBounds.Y)); var camera = view.Camera!;
        var origin = Map(new(camera.OriginX, camera.OriginY));
        return view with { Scale = scale,
            Primitives = view.Primitives.Select(p => p with { Points = p.Points.Select(Map).ToArray() }).ToArray(),
            GeometryBounds = new(topLeft.X, topLeft.Y, view.GeometryBounds.Width * ratio, view.GeometryBounds.Height * ratio),
            Camera = camera with { OriginX = origin.X, OriginY = origin.Y } };
    }

    /// <summary>Reference sheets list every record; location and values may be absent and are shown as such.</summary>
    private static string? ValidateReferencePmi(IReadOnlyList<Step242SemanticPmiInspectionItem> items,
        IReadOnlyDictionary<int, Aetheris.Kernel.Core.Topology.FaceId> faceMap)
    {
        // Records without faces are located by auxiliary geometry, or listed as not located; none is dropped.
        _ = items; _ = faceMap;
        return null;
    }

    // The schedule already names the depth in its control column. Keep the
    // standalone marker's depth arrow out of tables (missing in common PDF fonts).
    private static string SizePrefix(Step242SemanticPmiInspectionItem item) =>
        string.Equals(item.DimensionKind, "counterbore depth", StringComparison.OrdinalIgnoreCase)
            ? "" : Visualization.PmiDrafting.SizePrefix(item);

    /// <summary>One PMI schedule row: ID, characteristic, requirement in millimetres (angles in degrees), datums, source.</summary>
    internal static IReadOnlyList<string> ScheduleRow(string id, Step242SemanticPmiInspectionItem item, double? nominalFromModel)
    {
        var angle = item.ValueUnit == "rad";
        string N(double v) => (angle ? (v * 180 / Math.PI).ToString("0.####", CultureInfo.InvariantCulture) + "°" : v.ToString("0.####", CultureInfo.InvariantCulture));
        var kind = item.DimensionKind?.ToLowerInvariant();
        var diameter = item.Kind == "Diameter" || kind is "diameter" or "holediameter";
        var characteristic = item.Kind switch
        {
            "Datum" => "DATUM FEATURE",
            "Annotation" => item.Role switch { Step242NoteRoles.Finish => "SURFACE FINISH", Step242NoteRoles.Weld => "WELD", _ => "NOTE" },
            "Dimension" or "Diameter" => diameter ? "SIZE (DIAMETER)" : angle ? "ANGLE" : kind is "linear distance" or "distance" ? "DISTANCE" : "SIZE (" + (item.DimensionKind ?? "LINEAR").ToUpperInvariant() + ")",
            var other => string.Concat(other.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + c : c.ToString())).ToUpperInvariant()
        };
        var quantity = item.Quantity is > 1 ? $"{item.Quantity}X " : "";
        string requirement;
        if (item.Kind == "Datum") requirement = "-";
        else if (item.Kind == "Annotation") requirement = item.Text ?? "";
        else if (item.Value is { } value)
        {
            var prefix = kind == "counterbore diameter" || kind == "countersink diameter" ||
                item.ZoneForms.Any(f => f.Contains("cylind", StringComparison.OrdinalIgnoreCase)) ? "Ø" : SizePrefix(item);
            requirement = quantity + prefix + N(value);
            if (item.Reference) requirement = $"({requirement}) REFERENCE";
            if (item.TolerancePlus is { } plus && item.ToleranceMinus is { } minus)
                requirement += Math.Abs(plus - minus) < 1e-12 ? " ±" + N(plus)
                    : $" {(Math.Abs(plus) < 1e-12 ? "0" : "+" + N(plus))}/{(Math.Abs(minus) < 1e-12 ? "0" : "-" + N(minus))}";
            if (item.Kind is not ("Dimension" or "Diameter"))
                requirement += string.Concat(item.Modifiers.Select(m => m switch { "MAXIMUM_MATERIAL_REQUIREMENT" => " (M)", "LEAST_MATERIAL_REQUIREMENT" => " (L)",
                        "FREE_STATE" => " (F)", "STATISTICAL_TOLERANCE" => " (ST)", "COMMON_ZONE" => " CZ", "TANGENT_PLANE" => " (T)", _ => " " + m }))
                    + string.Concat(item.ToleranceParameters.Select(p => " " + p));
            requirement += string.Concat(item.ValueQualifiers.Select(q => " " + q));
            if (item.Depth is { } depth) requirement += " DEPTH " + N(depth);
        }
        else requirement = nominalFromModel is { } model ? $"({quantity}{SizePrefix(item)}{N(model)}) NO VALUE IN FILE" : "NO VALUE IN FILE";
        var datums = item.DatumReferenceFrames.Count > 0 ? string.Join(" | ", item.DatumReferenceFrames.Select(f => string.Join("-", f.Labels)))
            : item.DatumReferences.Count > 0 ? string.Join(" | ", item.DatumReferences) : "-";
        return [id, characteristic, requirement, datums, "#" + item.EntityId];
    }

    private static string FormatStepPmi(Step242SemanticPmiInspectionItem item)
    {
        var quantity = item.Quantity is > 1 ? $"{item.Quantity}x " : "";
        if (item.Kind == "Datum") return $"DATUM {item.Name}";
        if (item.Kind == "Annotation") return $"{item.Name}: {item.Text}";
        if (item.Kind == "Position") return FormattableString.Invariant($"POSITION | {item.Value:0.###} | {string.Join(" | ", item.DatumReferences)}");
        var dimension = FormattableString.Invariant($"{item.Value:0.###} mm");
        if (item.TolerancePlus is not null || item.ToleranceMinus is not null)
        {
            var p = Math.Abs(item.TolerancePlus ?? 0); var m = Math.Abs(item.ToleranceMinus ?? 0);
            dimension += Math.Abs(p - m) < 1e-12 ? FormattableString.Invariant($" ±{p:0.###}") : FormattableString.Invariant($" +{p:0.###}/-{m:0.###}");
        }
        if (item.Depth is { } depth) dimension += FormattableString.Invariant($" DEPTH {depth:0.###} mm");
        return quantity + item.Name + ": " + (item.Kind == "Diameter" || item.DimensionKind?.ToLowerInvariant() is "holediameter" or "diameter" ? "Ø" : "") + dimension;
    }
}
