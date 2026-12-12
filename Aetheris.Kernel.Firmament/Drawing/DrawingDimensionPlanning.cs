using System.Globalization;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Drawing;

public static partial class FirmamentDrawingCompiler
{
    private sealed record HoleGroup(string Identity, double Diameter, double? Plus, double? Minus, int Axis, HoleSection? Section)
    {
        public bool Matches(RectangularPlateHole hole) => Axis == hole.Axis && Diameter == hole.Diameter
            && Section?.Kind == hole.Section?.Kind && Section?.FromHigh == hole.Section?.FromHigh
            && Section?.Depth == hole.Section?.Depth && Section?.MouthDiameter == hole.Section?.MouthDiameter
            && Section?.RecessDepth == hole.Section?.RecessDepth && Section?.IncludedAngle == hole.Section?.IncludedAngle;
    }

    private static DrawingCompileResult GenerateDefinedPart(string path, string source, string name, string sourceKind,
        BrepBody body, IReadOnlyList<Step242SemanticPmiInspectionItem> pmi, IReadOnlyDictionary<int, FaceId> faceMap,
        DrawingSignoffIr? signoff, DrawingGenerationOptions options, Func<DrawingIr, DrawingCompileResult> finish)
    {
        // A general note named Material states the material: it fills the title block unless one was given.
        if (MaterialNote(pmi) is { } material)
        {
            if (!string.IsNullOrWhiteSpace(options.Material) && !string.Equals(options.Material.Trim(), material, StringComparison.OrdinalIgnoreCase))
                return Failure("drawing-pmi-conflicting-requirements: The drawing material conflicts with the authored material note.");
            options = options with { Material = material };
        }
        if (!BrepRectangularPlateQuery.TryDefineDrawing(body, out var plate, out var reason))
            return Failure($"drawing-definition-incomplete: {reason} Use an authored drawing with complete dimensions, or --reference-only for explicitly incomplete visualization.");
        var angle = plate!.Angle;
        var detailed = plate.Holes.Any(h => h.Section is not null);
        var family = angle is not null ? "AngleStock" : detailed ? "MachinedPlate" : "RectangularPlateWithZThroughHoles";
        var groups = new List<HoleGroup>();
        var holes = new List<DrawingDefinedHoleIr>();
        var consumed = new HashSet<int>();
        foreach (var hole in plate.Holes)
        {
            var section = hole.Section;
            var blind = section?.Kind is "Drill" or "FlatBlind";
            var length = section?.Depth ?? (angle is null ? plate.Thickness : hole.Axis == 0 ? angle.UprightThickness : angle.FootThickness);
            var sizePmi = pmi.Where(item => (item.Kind == "Diameter" || item.DimensionKind?.ToLowerInvariant() is "diameter" or "holediameter")
                && item.GeometricFaceEntityIds.Any(id => hole.Walls.Contains(faceMap.GetValueOrDefault(id)))).ToArray();
            if (sizePmi.Any(item => item.Value is not { } value || Math.Abs(value - hole.Diameter) > 1e-7))
                return Failure($"drawing-pmi-geometry-mismatch: Diameter PMI on face {hole.Wall.Value} disagrees with its exact cylinder. A conflicting dimension was not emitted.");
            if (sizePmi.Any(item => item.Depth is { } depth && Math.Abs(depth - length) > 1e-7))
                return Failure($"drawing-pmi-geometry-mismatch: Hole depth PMI on face {hole.Wall.Value} disagrees with the shaft depth.");
            if (sizePmi.Any(item => item.Quantity is { } quantity && quantity != plate.Holes.Count(h => item.GeometricFaceEntityIds.Any(id => h.Walls.Contains(faceMap.GetValueOrDefault(id))))))
                return Failure($"drawing-pmi-geometry-mismatch: Hole quantity PMI on face {hole.Wall.Value} disagrees with its associated physical holes.");
            if (sizePmi.Select(i => (i.TolerancePlus, i.ToleranceMinus)).Distinct().Count() > 1)
                return Failure($"drawing-pmi-conflicting-requirements: Face {hole.Wall.Value} has conflicting diameter limits.");
            var plus = sizePmi.FirstOrDefault()?.TolerancePlus; var minus = sizePmi.FirstOrDefault()?.ToleranceMinus;
            if (new[] { plus, minus }.Any(v => v is { } n && (!double.IsFinite(n) || n < 0)))
                return Failure("drawing-pmi-value-unavailable: Diameter tolerance must be finite and nonnegative.");
            if (minus is { } m && hole.Diameter - m <= 0) return Failure("drawing-pmi-value-unavailable: Diameter limits must be positive.");
            if (plus is { } p && minus is { } lower && p + lower <= 0) return Failure("drawing-tolerance-zero-width: A zero-width diameter acceptance interval is not an admitted manufacturing requirement.");
            var group = groups.FirstOrDefault(g => g.Matches(hole) && g.Plus == plus && g.Minus == minus);
            if (group is null) { group = new("D" + (groups.Count + 1), hole.Diameter, plus, minus, hole.Axis, section); groups.Add(group); }
            var authoredIdentities = sizePmi.Select(i => i.Target.Split('.').Last()).Distinct(StringComparer.Ordinal).ToArray();
            var authoredIdentity = authoredIdentities.Length == 1 ? authoredIdentities[0] : null;
            var identity = authoredIdentity is { Length: > 0 } && authoredIdentity.All(c => char.IsLetterOrDigit(c) || c == '_')
                && holes.All(h => h.Identity != authoredIdentity) ? authoredIdentity : "H" + (holes.Count + 1);
            if (holes.Any(h => h.Identity == identity)) identity = "Face" + hole.Wall.Value;
            if (angle is not null) identity = (hole.Axis == 0 ? "R" : "T") + (holes.Count + 1);
            var refs = sizePmi.Select(i => $"STEP #{i.EntityId}: {i.AuthoredName ?? i.Name}; {i.Target}").ToList();
            if (refs.Count == 0) refs.Add("Shaft faces " + string.Join(",", hole.Walls.Select(f => f.Value)));
            if (section is not null) refs.Add("Section faces " + string.Join(",", section.DetailFaces.Select(f => f.Value)));
            holes.Add(new(identity, hole.X - (hole.Axis == 0 ? plate.Origin.Y : plate.Origin.X),
                hole.Y - (hole.Axis == 0 ? plate.Origin.Z : plate.Origin.Y), hole.Diameter,
                blind ? "BLIND" : "THRU", group.Identity, refs)
            {
                View = hole.Axis == 0 ? "RIGHT" : "TOP", EntryFace = section is null ? null : EntryName(hole.Axis, section.FromHigh),
                MouthDiameter = section?.MouthDiameter, RecessDepth = section?.RecessDepth, IncludedAngleDegrees = section?.IncludedAngle,
                FullDiameterDepth = length, PointDepth = section?.PointDepth
            });
            foreach (var item in sizePmi) consumed.Add(item.EntityId);
        }
        var datums = pmi.Where(i => i.Kind == "Datum").ToArray();
        foreach (var datum in datums) consumed.Add(datum.EntityId);
        // General notes (a material, a finish) are lines of the sheet's notes.
        foreach (var note in pmi.Where(IsGeneralNote)) consumed.Add(note.EntityId);
        var unconsumed = pmi.Where(i => !consumed.Contains(i.EntityId)).ToArray();
        if (unconsumed.Length > 0) return Failure($"drawing-definition-pmi-unsupported: Complete plate planning cannot yet place these requirements without losing their meaning: {string.Join(", ", unconsumed.Select(i => i.AuthoredName ?? i.Name))}. They were not omitted; use an authored drawing or --reference-only.");
        if (groups.Count > 4) return Failure("drawing-layout-impossible: More than four distinct hole specifications require an authored hole-schedule sheet.");

        var missing = new List<string>();
        if (options.LinearToleranceMillimetres is null) missing.Add("Stock-size and X/Y coordinate tolerances are unspecified.");
        if (options.AngularToleranceDegrees is null) missing.Add("General angular tolerance is unspecified.");
        if (groups.Any(g => g.Plus is null || g.Minus is null)) missing.Add("One or more hole diameter tolerances are unspecified.");
        if (string.IsNullOrWhiteSpace(options.Material)) missing.Add("Material is unspecified.");
        if (detailed) missing.Add("Hole section size, depth or angle limits are unspecified.");
        if (angle is not null && options.LinearToleranceMillimetres is { } t &&
            2 * t >= new[] { angle.FootThickness, angle.UprightThickness, plate.Width - angle.UprightThickness, plate.Thickness - angle.FootThickness }.Min())
            return Failure("drawing-tolerance-envelope-invalid: Stock limits could collapse an angle leg.");
        var web = angle is null && !detailed ? MinimumHoleWeb(plate, holes, groups, options) : null;
        if (web is null && holes.Count > 0 && (angle is not null || detailed)) missing.Add("Hole interference at dimensional limits has not been qualified.");
        if (web is <= 0 || options.LinearToleranceMillimetres is { } stockTolerance && stockTolerance >= Math.Min(plate.Width, Math.Min(plate.Height, plate.Thickness)))
            return Failure("drawing-tolerance-envelope-invalid: Declared limits permit zero stock thickness, intersecting holes or an edge breakout. Revise the requirements; a nominal picture does not establish admissible limits.");
        var evidence = new DrawingDefinitionEvidenceIr(true, !detailed && (angle is null || holes.Count == 0) && options.LinearToleranceMillimetres.HasValue && options.AngularToleranceDegrees.HasValue && groups.All(g => g.Plus.HasValue && g.Minus.HasValue),
            !string.IsNullOrWhiteSpace(options.Material), false, family, plate.CoveredFaces.Select(f => f.Value).ToArray(), missing,
            angle is null ? new Dictionary<string, double> { ["Width"] = plate.Width, ["Height"] = plate.Height, ["Thickness"] = plate.Thickness }
                : new Dictionary<string, double> { ["FootLength"] = plate.Width, ["Width"] = plate.Height, ["Height"] = plate.Thickness,
                    ["UprightThickness"] = angle.UprightThickness, ["FootThickness"] = angle.FootThickness }, holes, options.LinearToleranceMillimetres)
        { AngularToleranceDegrees = options.AngularToleranceDegrees, MinimumHoleWebAtDeclaredLimitsMillimetres = web };
        var plan = angle is null ? "CompletePlateDimensions" : "CompleteAngleDimensions";
        var metadata = new DrawingMetadataIr(name + (angle is null ? " - dimensioned plate" : " - angle bracket"), name, null, null, options.Material,
            name + "Drawing", plan, Author: signoff?.Drawn.Name, Date: signoff?.Drawn.Date,
            Description: "Exact nominal dimensions; manufacturing release and process capability require engineering review") { Signoff = signoff };
        if (angle is not null && datums.Length > 0)
            return Failure("drawing-definition-pmi-unsupported: Angle stock datum placement requires an authored view.");
        var notes = new List<string> { "DIMENSIONS IN mm. DO NOT SCALE DRAWING." };
        if (angle is null)
        {
            notes.Add("X0: LEFT FINISHED EDGE; Y0: BOTTOM FINISHED EDGE.");
            notes.Add("TABLE X/Y FROM X0/Y0; (0,0) AT THEIR INTERSECTION.");
        }
        else if (holes.Count > 0)
        {
            notes.Add("T = TOP (X,Y). R = RIGHT (Y,Z).");
            notes.Add("U,V FROM LEFT AND BOTTOM EDGES OF NAMED VIEW.");
        }
        if (options.LinearToleranceMillimetres is null && options.AngularToleranceDegrees is null)
            notes.Add("LINEAR / ANGLE LIMITS OPEN - NOT FOR MANUFACTURE.");
        else
        {
            notes.Add(options.LinearToleranceMillimetres.HasValue
                ? angle is null ? "TABLE X/Y LIMITS APPLY INDEPENDENTLY TO EACH AXIS." : "TABLE LIMITS APPLY INDEPENDENTLY TO EACH AXIS."
                : "LINEAR LIMITS UNSPECIFIED - NOT FOR MANUFACTURE.");
            notes.Add(options.AngularToleranceDegrees is { } a ? $"UNLESS SPECIFIED: ANGLES ±{Number(a)}°." : "ANGLE LIMITS UNSPECIFIED - NOT FOR MANUFACTURE.");
        }
        if (holes.Count > 0) notes.Add(detailed ? "AXES NORMAL. SECTION LIMITS UNSPECIFIED."
            : angle is null ? "X/Y AT TOP FACE; HOLE AXES NOMINALLY NORMAL; THRU." : "HOLE AXES NORMAL TO THE VIEW PLANE. THRU.");
        notes.Add("NOMINAL GEOMETRY COMPLETE; PROCESS CAPABILITY UNVERIFIED.");
        notes.AddRange(GeneralNoteLines(pmi));
        var noMaterial = string.IsNullOrWhiteSpace(options.Material);
        var noHoleLimits = groups.Any(g => g.Plus is null || g.Minus is null);
        if (noMaterial && noHoleLimits) notes.Add("MATERIAL AND HOLE SIZE LIMITS UNSPECIFIED.");
        else if (noMaterial) notes.Add("MATERIAL UNSPECIFIED - NOT FOR MANUFACTURE.");
        else if (noHoleLimits) notes.Add("HOLE SIZE LIMITS UNSPECIFIED - NOT FOR MANUFACTURE.");
        var groupLines = SpecificationLines(groups, holes);
        int rows = Math.Min(12, (110 - 7 * groupLines.Count) / 7);
        var chunks = holes.Count == 0 ? new[] { Array.Empty<DrawingDefinedHoleIr>() } : holes.Chunk(rows).ToArray();
        var pages = new List<DrawingPageIr>();
        var scale = angle is null
            ? StandardScale(Math.Min(Math.Min(116 / plate.Width, 75 / plate.Height), 15 / plate.Thickness))
            : StandardScale(Math.Min(Math.Min(58 / plate.Width, 30 / plate.Height), 54 / plate.Thickness));
        var top = PlaceDefinitionView(body, name, "TOP", [0, 0, 1],
            angle is null ? new(35, 40, 110, 75) : new(25, 30, 58, 30), scale, new(12, 18, 273, 135));
        var front = angle is null
            ? PlaceDefinitionView(body, name, "FRONT", [0, -1, 0], new(35, 136, 110, 12), scale, new(12, 123, 160, 30))
            : PlaceDefinitionView(body, name, "FRONT", [0, -1, 0], new(25, 83, 58, 54), scale, new(12, 65, 100, 88));
        front = FrontSections(front, plate, name);
        var views = new List<DrawingViewIr>();
        var annotations = new List<DrawingAnnotationIr>();
        DrawingPoint2 Project(DrawingViewIr view, Point3D point) => new(view.Camera!.OriginX + view.Scale * (point.X * view.Camera.Right[0] + point.Y * view.Camera.Right[1] + point.Z * view.Camera.Right[2]),
            view.Camera.OriginY - view.Scale * (point.X * view.Camera.Up[0] + point.Y * view.Camera.Up[1] + point.Z * view.Camera.Up[2]));
        string Linear(double value) => Number(value) + (options.LinearToleranceMillimetres is { } t ? " ±" + Number(t) : "");
        var b = top.GeometryBounds; var f = front.GeometryBounds;
        if (angle is null)
        {
            annotations.Add(Measure("Width", "TOP", Linear(plate.Width), new(b.X, b.Y), new(b.Right, b.Y), b.Y - 9, true));
            annotations.Add(Measure("Height", "TOP", Linear(plate.Height), new(b.Right, b.Y), new(b.Right, b.Bottom), b.Right + 8, false));
            annotations.Add(Measure("Thickness", "FRONT", Linear(plate.Thickness), new(f.Right, f.Y), new(f.Right, f.Bottom), f.Right + 8, false));
            // Drawing coordinate references, not additional source/GD&T datums. The exact
            // stock planes establish zero; the source's datum PMI remains unchanged.
            var xZero = Project(top, new(plate.Origin.X, plate.Origin.Y + plate.Height * .45, plate.Origin.Z + plate.Thickness));
            var yZero = Project(top, new(plate.Origin.X + plate.Width * .6, plate.Origin.Y, plate.Origin.Z + plate.Thickness));
            var origin = Project(top, new(plate.Origin.X, plate.Origin.Y, plate.Origin.Z + plate.Thickness));
            annotations.Add(DefinedLabel("coordinate:X0", "TOP", "X0", new(b.X - 19, xZero.Y - 3),
                [xZero, new(b.X - 9, xZero.Y)], xZero, $"Drawing X=0 reference: finished stock plane X={plate.Origin.X:R}; not additional AP242 PMI."));
            annotations.Add(DefinedLabel("coordinate:Y0", "TOP", "Y0", new(yZero.X - 3, b.Bottom + 3),
                [yZero, new(yZero.X, b.Bottom + 3)], yZero, $"Drawing Y=0 reference: finished stock plane Y={plate.Origin.Y:R}; not additional AP242 PMI."));
            annotations.Add(DefinedLabel("coordinate:origin", "TOP", "(0,0)", new(b.X - 19, b.Bottom + 3),
                [origin, new(b.X - 4, b.Bottom + 6)], origin, $"Top-face coordinate origin: ({plate.Origin.X:R}, {plate.Origin.Y:R}, {plate.Origin.Z + plate.Thickness:R}) mm."));
        }
        else
        {
            var right = PlaceDefinitionView(body, name, "RIGHT", [1, 0, 0], new(123, 83, 30, 54), scale, new(114, 65, 66, 88));
            annotations.Add(Measure("Width", "TOP", Linear(plate.Height), new(b.Right, b.Y), new(b.Right, b.Bottom), b.Right + 8, false));
            annotations.Add(Measure("Height", "FRONT", Linear(plate.Thickness), new(f.X, f.Y), new(f.X, f.Bottom), f.X - 22, false));
            annotations.Add(Measure("FootLength", "FRONT", Linear(plate.Width), new(f.X, f.Bottom), new(f.Right, f.Bottom), f.Bottom + 9, true));
            annotations.Add(Measure("FootThickness", "FRONT", Linear(angle.FootThickness),
                new(f.Right, f.Bottom - scale * angle.FootThickness), new(f.Right, f.Bottom), f.Right + 8, false));
            annotations.Add(Measure("UprightThickness", "FRONT", Linear(angle.UprightThickness),
                new(f.X, f.Y), new(f.X + scale * angle.UprightThickness, f.Y), f.Y - 9, true));
            views.Add(HoleView(right, plate, name, holes, annotations));
        }
        views.Insert(0, HoleView(top, plate, name, holes, annotations));
        views.Insert(1, front);
        foreach (var datum in datums)
        {
            var faceIds = datum.GeometricFaceEntityIds.Where(faceMap.ContainsKey).Select(id => faceMap[id]).Distinct().ToArray();
            if (faceIds.Length != 1 || plate.Holes.Any(h => h.Section?.DetailFaces.Contains(faceIds[0]) == true) || !body.TryGetFaceSurfaceGeometry(faceIds[0], out var support) || support?.Plane is not { } plane)
                return Failure($"drawing-pmi-target-unlocated: Datum '{datum.Name}' does not identify a unique plate plane.");
            var n = plane.Normal.ToVector();
            var view = Math.Abs(n.Z) > .9 ? front : top;
            var location = Math.Abs(n.Z) > .9 ? new Point3D(plate.Origin.X + plate.Width * .75, plate.Origin.Y, plane.Origin.Z)
                : Math.Abs(n.X) > .9 ? new(plane.Origin.X, plate.Origin.Y + plate.Height * .75, plate.Origin.Z + plate.Thickness)
                : new(plate.Origin.X + plate.Width * .75, plane.Origin.Y, plate.Origin.Z + plate.Thickness);
            var anchor = Project(view, location);
            var label = DefinedLabel("datum:" + datum.Name, view.Identity, datum.Name, new(anchor.X - 3, anchor.Y - 12), [anchor, new(anchor.X, anchor.Y - 6)], anchor,
                $"STEP #{datum.EntityId}; face {faceIds[0].Value}; plane {plane.Origin}") with { Kind = DrawingAnnotationKind.Datum };
            annotations.Add(label);
        }
        // Use the free area under the hole specifications for orientation. Never displace a dimension.
        var freeTop = 45 + 7 * (chunks[0].Length + groupLines.Count);
        if (freeTop <= 111)
        {
            var area = new DrawingRect(185, freeTop, 100, 154 - freeTop);
            var iso = DrawingProjectionEngine.Project([new(name, name, body)], "ISOMETRIC", DrawingProjectionKind.Isometric,
                DrawingHiddenLinePolicy.VisibleOnly, [1, 1, 1], [], area, new(1, "C5"));
            var fit = Math.Min(94 / iso.GeometryBounds.Width, (area.Height - 14) / iso.GeometryBounds.Height) * iso.Scale;
            // An orientation view may use an intermediate reduction if the next preferred
            // scale would leave most of the space empty.
            var isoScale = new[] { 1d / 3, 1d / 4, StandardScale(fit) }.Where(s => s <= fit * (1 + 1e-12)).Max();
            views.Add(AtScale(iso, isoScale) with { Viewport = area });
        }
        for (int i = 0; i < groupLines.Count; i++)
        {
            var line = groupLines[i];
            var label = DefinedLabel(line.Id, "TOP", line.Text, new(185, 43 + 7 * (chunks[0].Length + i)), [],
                default, line.Provenance) with { Kind = DrawingAnnotationKind.DiameterDimension };
            if (label.SelectedCandidate.Body.Right > 285) return Failure("drawing-layout-impossible: Hole specification exceeds the available width.");
            annotations.Add(label);
        }
        foreach (var (chunk, index) in chunks.Select((c, i) => (c, i)))
        {
            var number = index + 1;
            var zones = Zones(297, 210);
            var coordinateLimit = options.LinearToleranceMillimetres is { } tolerance ? " ±" + Number(tolerance) : " (NOM)";
            IReadOnlyList<DrawingTableIr> tables = chunk.Length == 0 ? [] : [new("HOLE COORDINATES (mm)", ["HOLE", (angle is null ? "X" : "U") + coordinateLimit, (angle is null ? "Y" : "V") + coordinateLimit, "TYPE"],
                chunk.Select(h => (IReadOnlyList<string>)new[] { h.Identity, Number(h.X), Number(h.Y), h.Group }).ToArray(), name,
                "Exact cylinder axes relative to finished stock planes; no sampled or chained dimensions.", DrawingTableKind.HoleCoordinates,
                new(185, 30, 100, 7 * (chunk.Length + 1)), new(number, "B5"))];
            if (tables.SelectMany(t => t.Rows.Prepend(t.Columns)).SelectMany(r => r).Any(value => DrawingInterFont.Load().MeasureMillimetres(value, 2.8) > 100d / 4 - 2))
                return Failure("drawing-layout-impossible: A hole-schedule value exceeds its measured cell width. Use an authored wider schedule; values were not truncated.");
            var fields = new Dictionary<string, string> { ["Units"] = "mm", ["Scale"] = views.Any(v => v.Scale != scale) ? "SEE VIEWS" : DrawingScaleText.Ratio(scale), ["Sheet"] = $"{number}/{chunks.Length}",
                ["Status"] = missing.Count == 0 ? "DIMENSIONED - REVIEW" : "INCOMPLETE REQUIREMENTS" };
            pages.Add(new(number, DrawingPageOrientation.Landscape, 297, 210, new(12, 18, 273, 135),
                index == 0 ? views : [], index == 0 ? annotations : [], tables, notes, zones,
                DrawingTitleBlockLayout.Create(metadata, fields, 297, 210, new(number, "D5")),
                LocateNotes(notes, number, zones, DrawingTitleBlockLayout.NotesArea(297, 210))));
        }
        var layout = DrawingAnnotationLayout.Layout(pages, new Dictionary<string, PmiPresentation>());
        if (layout.Diagnostics.Count > 0) return new(false, null, layout.Diagnostics);
        var result = new DrawingIr(name + "Drawing", metadata, new(name, null, plan,
            new Dictionary<string, string> { ["Source"] = path, ["SHA256"] = StableHash(source), ["Requirements"] = $"linear={options.LinearToleranceMillimetres?.ToString("R", CultureInfo.InvariantCulture) ?? "unspecified"}; angular={options.AngularToleranceDegrees?.ToString("R", CultureInfo.InvariantCulture) ?? "unspecified"}; material={options.Material ?? "unspecified"}" },
            StableHash(source)[..16], [], sourceKind), LocateAnnotations(layout.Pages), layout.Evidence, new(0, 0, 0, 0, 0), [],
            "Exact stock boundaries and axial sections; coordinate dimensions from finished left/bottom edges.") { DefinitionEvidence = evidence };
        return finish(result);
    }

    private static DrawingViewIr PlaceDefinitionView(BrepBody body, string name, string identity, double[] direction, DrawingRect slot, double scale, DrawingRect allocation)
    {
        var view = DrawingProjectionEngine.Project([new(name, name, body)], identity, DrawingProjectionKind.Orthographic, DrawingHiddenLinePolicy.Wireframe,
            direction, [], new(slot.X, slot.Y, Math.Max(slot.Width, 25), Math.Max(slot.Height, 25)), new(1, "B2"));
        view = AtScale(view, scale);
        var dx = slot.Center.X - view.GeometryBounds.Center.X; var dy = slot.Center.Y - view.GeometryBounds.Center.Y;
        DrawingPoint2 Move(DrawingPoint2 p) => new(p.X + dx, p.Y + dy);
        return view with { Viewport = allocation, GeometryBounds = view.GeometryBounds with { X = view.GeometryBounds.X + dx, Y = view.GeometryBounds.Y + dy },
            Primitives = view.Primitives.Select(p => p with { Points = p.Points.Select(Move).ToArray() }).ToArray(),
            Camera = view.Camera! with { OriginX = view.Camera.OriginX + dx, OriginY = view.Camera.OriginY + dy } };
    }

    private static DrawingAnnotationIr Measure(string identity, string view, string text, DrawingPoint2 a, DrawingPoint2 b, double offset, bool horizontal)
    {
        var start = horizontal ? new DrawingPoint2(a.X, offset) : new(offset, a.Y);
        var end = horizontal ? new DrawingPoint2(b.X, offset) : new(offset, b.Y);
        var width = DrawingInterFont.Load().MeasureMillimetres(text, 3.2) + 3;
        var body = horizontal ? new DrawingRect((a.X + b.X - width) / 2, offset - 3, width, 6)
            : new DrawingRect(offset + 2, (a.Y + b.Y) / 2 - 3, width, 6);
        // A text knockout must never erase both arrowheads on a thin wall.
        IReadOnlyList<DrawingDimensionLineIr> lines = [new(start, end, true, true), new(a, start), new(b, end)];
        if (horizontal && end.X - start.X < width + 6)
        {
            body = body with { X = end.X + 6 };
            lines = [new(new(start.X - 5, offset), start, false, true),
                new(new(end.X + 5, offset), end, false, true), new(a, start), new(b, end)];
        }
        else if (!horizontal && end.Y - start.Y < 6)
            lines = [new(new(offset, start.Y - 5), start, false, true),
                new(new(offset, end.Y + 5), end, false, true), new(a, start), new(b, end)];
        return DefinedLabel("dimension:" + identity, view, text, new(body.X, body.Y), [], a, "Exact distance between stock planes; no display-envelope measurement.") with
        { Kind = DrawingAnnotationKind.LinearDimension, DimensionLines = lines };
    }

    private static DrawingAnnotationIr DefinedLabel(string identity, string view, string text, DrawingPoint2 at, IReadOnlyList<DrawingPoint2> leader,
        DrawingPoint2 anchor, string provenance)
    {
        var width = DrawingInterFont.Load().MeasureMillimetres(text, 3.2) + 3;
        var candidate = new DrawingAnnotationCandidateIr("definition:" + identity, new(at.X, at.Y, width, 6), leader, "definition", 0, 0, []);
        return new(identity, identity, view, DrawingAnnotationKind.Note, text, anchor, candidate, [candidate], provenance);
    }

    // Suppress representation noise from STEP subtraction and angle conversion only.
    private static string Number(double number) => number != 0 && Math.Abs(number) < 1e-9
        ? number.ToString("R", CultureInfo.InvariantCulture)
        : Math.Round(number, 10).ToString("0.##########", CultureInfo.InvariantCulture);

    private static double? MinimumHoleWeb(RectangularPlateDefinition plate, IReadOnlyList<DrawingDefinedHoleIr> holes, IReadOnlyList<HoleGroup> groups, DrawingGenerationOptions options)
    {
        if (holes.Count == 0 || options.LinearToleranceMillimetres is not { } t || options.AngularToleranceDegrees is not { } angle
            || groups.Any(g => g.Plus is null)) return null;
        // Independent Cartesian entry-center limits plus maximum cylinder-axis lean.
        // The screen assumes orthogonal planar stock; it does not qualify stock form,
        // surface finish, general angular stacks, inspection uncertainty or a process.
        var lean = (plate.Thickness + t) * Math.Tan(angle * Math.PI / 180);
        double Radius(DrawingDefinedHoleIr h) => (h.Diameter + groups.Single(g => g.Identity == h.Group).Plus!.Value) / (2 * Math.Cos(angle * Math.PI / 180));
        var minimum = double.PositiveInfinity;
        for (var i = 0; i < holes.Count; i++)
        {
            var h = holes[i]; var r = Radius(h);
            minimum = Math.Min(minimum, new[] { h.X - t - lean - r, h.Y - t - lean - r,
                plate.Width - t - h.X - t - lean - r, plate.Height - t - h.Y - t - lean - r }.Min());
            foreach (var other in holes.Skip(i + 1))
            {
                var dx = Math.Max(0, Math.Abs(h.X - other.X) - 2 * t - 2 * lean);
                var dy = Math.Max(0, Math.Abs(h.Y - other.Y) - 2 * t - 2 * lean);
                minimum = Math.Min(minimum, Math.Sqrt(dx * dx + dy * dy) - r - Radius(other));
            }
        }
        return minimum;
    }
}
