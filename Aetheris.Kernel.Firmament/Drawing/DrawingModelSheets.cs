using System.Globalization;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Item = Aetheris.Kernel.Core.Step242.Step242SemanticPmiInspectionItem;

namespace Aetheris.Kernel.Firmament.Drawing;

/// <summary>
/// Shop sheets for a solid nobody drew: dimensions read off the model, every one from a single zero.
/// <list type="bullet">
/// <item>Sheet 1: three aligned views, each with a ruler of the face levels along its edge.</item>
/// <item>One sheet per side that has holes: each hole numbered, a position table, and each hole type drawn in section.</item>
/// <item>Sections through the deepest and most stepped features.</item>
/// <item>Tables of every face level, hole position and tolerance. Each row stands alone: it names its feature in words or by
/// a tag from another table, so a person or a program can read the sheet without following a line across a view.</item>
/// </list>
/// The sheets never claim to define the part. They say how many faces their dimensions locate, and which limits neither
/// the file nor the caller stated.
/// </summary>
public static partial class FirmamentDrawingCompiler
{
    internal const string ModelSheetFamily = "ModelDimensions";

    // A3 landscape. Views keep to the area above the title block.
    private const double SheetWidth = 420, SheetHeight = 297, SheetLeft = 12, SheetRight = 408, SheetTop = 20, SheetBottom = 240;
    private const double OrdinateText = 2.8, OrdinatePitch = 3.9, SpecText = 2.6;

    internal sealed record SheetZero(double Station, int Sign, string From)
    {
        public double Read(double value) => (value - Station) * Sign;
    }

    internal sealed record SheetHole(string Tag, SurveyedHole Hole, SheetHoleType Type);

    internal sealed record SheetHoleType(string Name, Vector3D Towards, SurveyedHole Sample, IReadOnlyList<string> Limits, int Count);

    private static DrawingCompileResult GenerateModelSheets(string path, string source, string name, string sourceKind, string output,
        DrawingSignoffIr? signoff, DrawingGenerationOptions options, BrepBody body, IReadOnlyDictionary<int, FaceId> faceMap,
        Step242SemanticPmiInspectionResult inspected, Step242ParsedDocument parsed)
    {
        if (BrepFeatureSurvey.Read(body) is not { } survey)
            return Failure("drawing-model-unreadable: The solid's faces could not be meshed, so no dimension can be read from it.");
        var material = MaterialNote(inspected.Items);
        if (material is not null && options.Material is { Length: > 0 } asked && !string.Equals(asked.Trim(), material, StringComparison.OrdinalIgnoreCase))
            return Failure("drawing-pmi-conflicting-requirements: The drawing material conflicts with the file's material note.");
        material ??= options.Material;

        var zeros = Zeros(survey, inspected.Items, faceMap);
        var holes = NumberHoles(survey, inspected.Items, faceMap);
        var stations = Enumerable.Range(0, 3).Select(axis => WithZero(Stations(survey, axis), axis, zeros[axis], survey)).ToArray();
        var located = new HashSet<FaceId>(stations.SelectMany(s => s).SelectMany(s => s.Faces));
        located.UnionWith(survey.Holes.SelectMany(h => h.Faces));
        located.UnionWith(survey.Slots.SelectMany(s => s.Faces));
        located.UnionWith(survey.Bosses.Select(b => b.Face));
        located.UnionWith(survey.Rounds.Select(r => r.Face));

        var pages = new List<DrawingPageIr>();
        var projections = new Dictionary<string, DrawingViewIr>();
        // Every view and section draws one solid: mesh it once.
        var solid = new DrawingProjectionBody(name, name, body);
        DrawingViewIr Look(string identity, double[] direction, DrawingHiddenLinePolicy policy = DrawingHiddenLinePolicy.VisibleAndHidden)
        {
            if (projections.TryGetValue(identity, out var done)) return done;
            return projections[identity] = DrawingProjectionEngine.Project([solid], identity,
                identity == "ISOMETRIC" ? DrawingProjectionKind.Isometric : DrawingProjectionKind.Orthographic, policy, direction, [], new(0, 0, 124, 124), new(1, "B2"));
        }

        var sections = PlanSections(survey, holes, inspected.Items);
        var dropped = 0;
        string[] notes;
        try
        {
            notes = ModelNotes(survey, zeros, options, inspected.Items, parsed, located.Count, body.Topology.Faces.Count());
            pages.Add(GeneralSheet(name, Look, survey, stations, zeros, sections, ref dropped));
            pages.AddRange(HoleSheets(name, Look, survey, holes, zeros));
            if (sections.Count > 0) pages.Add(SectionSheet(solid, survey, sections, stations, zeros));
            pages.AddRange(Flow([LevelTable(name, survey, zeros, inspected.Items, faceMap), OtherFeatures(name, survey, zeros),
                ToleranceTable(name, body, survey, holes, zeros, inspected.Items, faceMap)]));
        }
        catch (InvalidOperationException e) when (e.Message.StartsWith("drawing-projection", StringComparison.Ordinal))
        { return Failure("drawing-projection-unsupported: " + e.Message); }

        var missing = new List<string>();
        if (options.LinearToleranceMillimetres is null) missing.Add("No general linear tolerance is stated.");
        if (options.AngularToleranceDegrees is null) missing.Add("No general angular tolerance is stated.");
        if (string.IsNullOrWhiteSpace(material)) missing.Add("No material is stated.");
        var unlocated = body.Topology.Faces.Count() - located.Count;
        if (unlocated > 0) missing.Add($"{unlocated} faces are not located by these dimensions.");
        if (options.ReferenceReason is { } reason) missing.Add("A complete definition was not proved: " + reason);
        var status = options.LinearToleranceMillimetres is null || string.IsNullOrWhiteSpace(material) ? "TOLERANCE OR MATERIAL OPEN" : "MODEL DIMENSIONS";

        var metadata = new DrawingMetadataIr(name, name, null, null, material, name + "Drawing", "ModelDimensions-v1",
            Author: signoff?.Drawn.Name, Date: signoff?.Drawn.Date, Description: "Dimensions read from the STEP model") { Signoff = signoff };
        pages = pages.Select((page, i) =>
        {
            var number = i + 1; var scheme = Zones(SheetWidth, SheetHeight);
            var scales = page.Views.Where(v => v.Projection == DrawingProjectionKind.Orthographic && !v.Identity.StartsWith("TYPE ", StringComparison.Ordinal)).Select(v => v.Scale).Distinct().ToArray();
            var fields = new Dictionary<string, string> { ["Product"] = name, ["Units"] = "mm", ["Scale"] = scales.Length == 1 ? DrawingScaleText.Ratio(scales[0]) : scales.Length == 0 ? "-" : "SEE VIEWS",
                ["Sheet"] = $"{number}/{pages.Count}", ["Status"] = status };
            return page with { PageNumber = number, ZoneScheme = scheme, Notes = notes,
                InformationBlock = DrawingTitleBlockLayout.Create(metadata, fields, SheetWidth, SheetHeight, new(number, "D5")),
                LocatedNotes = LocateNotes(notes, number, scheme, DrawingTitleBlockLayout.NotesArea(SheetWidth, SheetHeight)),
                Views = page.Views.Select(v => v with { Location = new(number, ZoneAt(scheme, v.GeometryBounds.Center)) }).ToArray(),
                Tables = page.Tables.Select(t => t with { Location = new(number, ZoneAt(scheme, t.Bounds.Center)) }).ToArray() };
        }).ToList();

        var size = survey.Size;
        var evidence = new DrawingDefinitionEvidenceIr(false, false, !string.IsNullOrWhiteSpace(material), false, ModelSheetFamily,
            located.Select(f => f.Value).Order().ToArray(), missing,
            new Dictionary<string, double> { ["X"] = Math.Round(size.X, 6), ["Y"] = Math.Round(size.Y, 6), ["Z"] = Math.Round(size.Z, 6) },
            holes.Select(h => new DrawingDefinedHoleIr(h.Tag, zeros[0].Read(h.Hole.Mouth.X), zeros[1].Read(h.Hole.Mouth.Y), h.Hole.Diameter,
                h.Hole.Through ? "THRU" : "BLIND", h.Type.Name, h.Hole.Faces.Select(f => "face " + f.Value).ToArray())
            { Z = zeros[2].Read(h.Hole.Mouth.Z), View = SideName(-h.Hole.Direction), FullDiameterDepth = h.Hole.FullDiameterDepth }).ToArray(), options.LinearToleranceMillimetres)
        { AngularToleranceDegrees = options.AngularToleranceDegrees, ToleranceScreenScope = "Positions and sizes are model nominals. No stack-up, process capability or release is claimed." };
        var nominal = new DrawingIr(name + "Drawing", metadata, new(name, null, "ModelDimensions-v1",
            new Dictionary<string, string> { ["Source"] = path, ["SHA256"] = StableHash(source) }, StableHash(source)[..16], [], sourceKind),
            LocateAnnotations(pages), Audit(pages), new(0, 0, 0, 0, 0), [],
            "Exact edges classified against the part's mesh. Hole sizes, axes and face levels come from the exact surfaces; section outlines from the mesh.")
        { DefinitionEvidence = evidence };
        return WriteArtifacts(nominal, Path.GetFullPath(output), 1, 0);
    }

    // ---- zero, levels and holes ----------------------------------------------------------------------------------

    internal static double Axis(Vector3D v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
    internal static double Axis(Point3D p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
    internal static int Square(Vector3D n) => Math.Abs(n.X) > 1 - 1e-9 ? 0 : Math.Abs(n.Y) > 1 - 1e-9 ? 1 : Math.Abs(n.Z) > 1 - 1e-9 ? 2 : -1;

    /// <summary>One zero for each axis: the file's datums in letter order, each fixing the axes it can, then the part's lowest flat face.</summary>
    internal static SheetZero[] Zeros(BrepFeatureSurvey survey, IReadOnlyList<Item> pmi, IReadOnlyDictionary<int, FaceId> faceMap)
    {
        var zeros = new SheetZero?[3];
        SheetZero At(int axis, double station, string from)
        {
            // Positions run the way the model's axes do, so they agree with a CAM or CMM program of the same file.
            return new(station, 1, from);
        }
        foreach (var datum in pmi.Where(i => i.Kind == "Datum").OrderBy(i => i.Name, StringComparer.Ordinal))
            foreach (var face in datum.GeometricFaceEntityIds.Where(faceMap.ContainsKey).Select(id => faceMap[id]))
            {
                if (survey.Planes.FirstOrDefault(p => p.Face == face) is { } plane && Square(plane.Normal) is var square and >= 0)
                    zeros[square] ??= At(square, plane.Offset * Axis(plane.Normal, square), "DATUM " + datum.Name);
                else if (survey.Holes.FirstOrDefault(h => h.Faces.Contains(face)) is { } hole && Square(hole.Direction) is var along and >= 0)
                    for (var axis = 0; axis < 3; axis++) if (axis != along) zeros[axis] ??= At(axis, Axis(hole.Mouth, axis), "DATUM " + datum.Name);
            }
        for (var axis = 0; axis < 3; axis++)
        {
            var low = Axis(survey.Minimum, axis);
            zeros[axis] ??= survey.Planes.Where(p => Square(p.Normal) == axis).Select(p => p.Offset * Axis(p.Normal, axis)).Any(s => Math.Abs(s - low) < survey.ChordTolerance)
                ? At(axis, low, $"LOWEST {"XYZ"[axis]} FACE") : At(axis, low, $"{"XYZ"[axis]} EXTENT");
        }
        return zeros!;
    }

    private sealed record FaceLevel(double Station, IReadOnlyList<FaceId> Faces, double Area, IReadOnlyList<Point3D> Points);

    private static IReadOnlyList<FaceLevel> Stations(BrepFeatureSurvey survey, int axis)
    {
        var levels = new List<FaceLevel>();
        var patches = survey.Patches.ToLookup(p => p.FaceId);
        foreach (var plane in survey.Planes.Where(p => Square(p.Normal) == axis).OrderBy(p => p.Offset * Axis(p.Normal, axis)))
        {
            var station = plane.Offset * Axis(plane.Normal, axis); var points = patches[plane.Face].SelectMany(p => p.Positions);
            if (levels.Count > 0 && station - levels[^1].Station < 1e-3)
                levels[^1] = levels[^1] with { Faces = [.. levels[^1].Faces, plane.Face], Area = levels[^1].Area + plane.Area, Points = [.. levels[^1].Points, .. points] };
            else levels.Add(new(station, [plane.Face], plane.Area, points.ToArray()));
        }
        return levels;
    }

    // A zero on a hole's axis has no face to carry it: show it at the hole.
    private static IReadOnlyList<FaceLevel> WithZero(IReadOnlyList<FaceLevel> levels, int axis, SheetZero zero, BrepFeatureSurvey survey) =>
        levels.Any(l => Math.Abs(l.Station - zero.Station) < 1e-3) || survey.Holes.FirstOrDefault(h => zero.From.StartsWith("DATUM", StringComparison.Ordinal) && Math.Abs(Axis(h.Mouth, axis) - zero.Station) < 1e-3) is not { } hole
            ? levels : [.. levels.Append(new FaceLevel(zero.Station, [], double.MaxValue, [hole.Mouth])).OrderBy(l => l.Station)];

    internal static IReadOnlyList<SheetHole> NumberHoles(BrepFeatureSurvey survey, IReadOnlyList<Item> pmi, IReadOnlyDictionary<int, FaceId> faceMap)
    {
        // What the file asks of each hole: every size and geometric tolerance that names one of its walls.
        var requirements = pmi.Where(i => i.Kind is not ("Datum" or "Annotation") || i.Role is not null).SelectMany(i => i.GeometricFaceEntityIds.Where(faceMap.ContainsKey).Select(f => (Face: faceMap[f], Item: i))).ToLookup(x => x.Face, x => x.Item);
        string[] Limits(SurveyedHole hole) => hole.Faces.SelectMany(f => requirements[f]).DistinctBy(i => i.EntityId).OrderBy(i => i.Kind is "Diameter" or "Dimension" ? 0 : 1).Select(i =>
        {
            var row = ScheduleRow("", i with { Name = "", Quantity = null }, null);
            // A size without limits repeats what the model already says.
            if (row[2] == "NO VALUE IN FILE" || i.Kind is "Diameter" or "Dimension" && i.TolerancePlus is null && i.ToleranceMinus is null) return "";
            var text = i.Kind is "Diameter" or "Dimension" || i.Role is not null ? row[2] : $"{row[1]} {row[2]}";
            return row[3] == "-" ? text : $"{text} | {row[3].Replace(", ", " | ", StringComparison.Ordinal)}";
        }).Where(t => t.Length > 0).Distinct().ToArray();
        static string Shape(SurveyedHole h) => string.Join(";", h.Segments.Select(s => FormattableString.Invariant(
            $"{s.Shape}:{Math.Round(s.From + .0003, 2):0.##}:{Math.Round(s.To + .0003, 2):0.##}:{Math.Round(s.FromDiameter + .0003, 2):0.##}:{Math.Round(s.ToDiameter + .0003, 2):0.##}"))) + h.Through;

        // A plain through hole can be read from either side: put it on the side that already has more holes.
        var sides = survey.Holes.Where(h => !Reversible(h)).GroupBy(h => Key(h.Direction)).ToDictionary(g => g.Key, g => g.Count());
        static bool Reversible(SurveyedHole h) => h.Through && h.Segments.Count == 1 && h.Segments[0].Shape == SurveyedBoreShape.Cylinder;
        static string Key(Vector3D d) => FormattableString.Invariant($"{Math.Round(d.X, 4) + 0.0},{Math.Round(d.Y, 4) + 0.0},{Math.Round(d.Z, 4) + 0.0}");
        SurveyedHole Face(SurveyedHole h) => Reversible(h) && !sides.ContainsKey(Key(h.Direction)) && sides.ContainsKey(Key(-h.Direction))
            ? h with { Mouth = h.End, Direction = -h.Direction } : h;

        var result = new List<SheetHole>(); var number = 0;
        foreach (var side in survey.Holes.Select(Face).GroupBy(h => Key(h.Direction)).OrderBy(g => SideOrder(-g.First().Direction)).ThenByDescending(g => g.Count()))
            foreach (var type in side.Select(h => (Hole: h, Limits: Limits(h))).GroupBy(x => Shape(x.Hole) + "|" + string.Join("|", x.Limits)).OrderByDescending(g => g.First().Hole.LargestDiameter).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                var spec = new SheetHoleType("H" + ++number, type.First().Hole.Direction, type.First().Hole, type.First().Limits, type.Count());
                var member = 0;
                foreach (var (hole, _) in type.OrderBy(x => Math.Round(x.Hole.Mouth.X, 3)).ThenBy(x => Math.Round(x.Hole.Mouth.Y, 3)).ThenBy(x => Math.Round(x.Hole.Mouth.Z, 3)))
                    result.Add(new(type.Count() == 1 ? spec.Name : $"{spec.Name}.{++member}", hole, spec));
            }
        return result;
    }

    private static int SideOrder(Vector3D view) => Math.Abs(view.Z) > 1 - 1e-6 ? view.Z > 0 ? 0 : 5 : Math.Abs(view.Y) > 1 - 1e-6 ? view.Y < 0 ? 1 : 3 : Math.Abs(view.X) > 1 - 1e-6 ? view.X > 0 ? 2 : 4 : 6;
    private static string SideName(Vector3D view) => SideOrder(view) switch { 0 => "TOP", 1 => "FRONT", 2 => "RIGHT", 3 => "REAR", 4 => "LEFT", 5 => "BOTTOM",
        _ => $"ALONG ({Model(view.X)}, {Model(view.Y)}, {Model(view.Z)})" };

    internal static string Model(double value) { var v = Math.Round(value, 3); return (v == 0 ? 0 : v).ToString("0.###", CultureInfo.InvariantCulture); }

    /// <summary>A hole type in the words a machinist uses, one requirement to a line.</summary>
    private static IReadOnlyList<string> Describe(SheetHoleType type)
    {
        var hole = type.Sample; var shaft = hole.Shaft; var lines = new List<string>();
        var count = type.Count > 1 ? $"{type.Count}X " : "";
        if (shaft is null) return [$"{count}CONE Ø{Model(hole.LargestDiameter)}", .. type.Limits];
        var blind = hole.Through ? "THRU" : $"× {Model(hole.FullDiameterDepth)} DEEP";
        lines.Add($"{count}Ø{Model(shaft.FromDiameter)} {blind}");
        var index = hole.Segments.ToList().IndexOf(shaft);
        foreach (var (segment, i) in hole.Segments.Select((s, i) => (s, i)))
        {
            if (segment.Shape == SurveyedBoreShape.Cylinder)
            {
                if (Math.Abs(segment.FromDiameter - shaft.FromDiameter) < 1e-3) continue;
                lines.Add(i == 0 ? $"C'BORE Ø{Model(segment.FromDiameter)} × {Model(segment.To)} DEEP"
                    : i == hole.Segments.Count - 1 && hole.Through ? $"FAR SIDE C'BORE Ø{Model(segment.FromDiameter)} × {Model(segment.Length)} DEEP"
                    : $"Ø{Model(segment.FromDiameter)} FROM {Model(segment.From)} TO {Model(segment.To)}");
            }
            else if (segment.Shape == SurveyedBoreShape.Cone)
                lines.Add(segment.ToDiameter < 1e-2 ? $"{segment.IncludedAngleDegrees.ToString("0.#", CultureInfo.InvariantCulture)}° POINT"
                    : i < index ? $"C'SINK Ø{Model(segment.FromDiameter)} × {segment.IncludedAngleDegrees.ToString("0.#", CultureInfo.InvariantCulture)}°"
                    : $"CONE Ø{Model(segment.FromDiameter)} TO Ø{Model(segment.ToDiameter)}");
        }
        if (!hole.Through && hole.Segments[^1].Shape == SurveyedBoreShape.Cylinder) lines.Add("FLAT BOTTOM");
        return [.. lines, .. type.Limits];
    }

    private static string[] ModelNotes(BrepFeatureSurvey survey, SheetZero[] zeros, DrawingGenerationOptions options, IReadOnlyList<Item> pmi, Step242ParsedDocument parsed, int located, int faces)
    {
        var unit = Math.Abs(parsed.SourceMillimetresPerUnit - 25.4) < 1e-9 ? " THE FILE IS IN INCHES." : "";
        var notes = new List<string>
        {
            "DIMENSIONS IN mm, READ FROM THE STEP MODEL." + unit,
            $"ALL POSITIONS FROM ONE ZERO: X {zeros[0].From}, Y {zeros[1].From}, Z {zeros[2].From}.",
            options.LinearToleranceMillimetres is { } t ? $"UNLESS SPECIFIED: SIZES AND POSITIONS ±{Number(t)}" + (options.AngularToleranceDegrees is { } a ? $", ANGLES ±{Number(a)}°." : ".")
                : "NO GENERAL TOLERANCE IS STATED. AGREE ONE BEFORE CUTTING.",
        };
        if (pmi.Any(i => i.Kind is not ("Datum" or "Annotation"))) notes.Add("LIMITS SHOWN WITH A HOLE TYPE ARE STATED IN THE FILE. ALL OF THEM ARE IN THE TOLERANCE TABLE.");
        string Rounds(bool inside) => string.Join(", ", survey.Rounds.Where(r => r.Inside == inside).GroupBy(r => Model(r.Radius)).OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Count()}X R{g.Key}"));
        if (Rounds(true) is { Length: > 0 } inner) notes.Add("INSIDE ROUNDS: " + inner + ".");
        if (Rounds(false) is { Length: > 0 } outer) notes.Add("OUTSIDE ROUNDS: " + outer + ".");
        if (survey.Bosses.Count > 0) notes.Add("ROUND BOSSES: " + string.Join(", ", survey.Bosses.GroupBy(b => Model(b.Diameter)).Take(5).Select(g => $"{g.Count()}X Ø{g.Key}")) + ".");
        notes.Add($"THESE DIMENSIONS LOCATE {located} OF {faces} FACES." + (located < faces ? " USE THE STEP MODEL FOR THE REST." : ""));
        notes.AddRange(GeneralNoteLines(pmi).Take(2));
        // The area holds nine lines; the least needed go first.
        while (notes.Count > 9) notes.RemoveAt(4);
        return [.. notes];
    }

    // ---- labels ---------------------------------------------------------------------------------------------------

    private static DrawingAnnotationIr PlainLabel(string identity, string view, string text, DrawingRect body, DrawingPoint2 anchor, double size,
        IReadOnlyList<DrawingDimensionLineIr>? lines = null, bool rotated = false, DrawingAnnotationKind kind = DrawingAnnotationKind.LinearDimension, string provenance = "Model geometry")
    {
        var candidate = new DrawingAnnotationCandidateIr("model:" + identity, body, [], "model", 0, 0, []);
        return new(identity, identity, view, kind, text, anchor, candidate, [candidate], provenance)
        { Plain = true, Rotated = rotated, TextSizeMillimetres = size, DimensionLines = lines ?? [] };
    }

    /// <summary>A ruler of an axis's face levels along one side of a view, all from the same zero. Values that would touch are
    /// spread apart and joined to their tick by a jog, which never crosses another.</summary>
    private static (IReadOnlyList<DrawingAnnotationIr> Labels, int Dropped) Ordinates(DrawingViewIr view, int axis, bool above,
        IReadOnlyList<FaceLevel> levels, SheetZero zero, double low, double high)
    {
        var camera = view.Camera!;
        double At(FaceLevel l) => above ? camera.OriginX + view.Scale * camera.Right[axis] * l.Station : camera.OriginY - view.Scale * camera.Up[axis] * l.Station;
        var capacity = (int)((high - low) / OrdinatePitch);
        // When a side is full, the smallest faces give way; the outermost levels and the zero always stay.
        var keep = levels.OrderByDescending(l => l == levels[0] || l == levels[^1] || Math.Abs(zero.Read(l.Station)) < 1e-3).ThenByDescending(l => l.Area).Take(capacity).ToHashSet();
        var shown = levels.Where(keep.Contains).OrderBy(At).ToArray();
        var places = Spread(shown.Select(At).ToArray(), OrdinatePitch, low, high);
        var g = view.GeometryBounds; var labels = new List<DrawingAnnotationIr>();
        var font = DrawingInterFont.Load();
        for (var i = 0; i < shown.Length; i++)
        {
            var level = shown[i]; var at = At(level); var place = places[i];
            var text = Model(zero.Read(level.Station));
            var length = font.MeasureMillimetres(text, OrdinateText) + .6;
            DrawingRect body; DrawingDimensionLineIr[] lines;
            var anchor = above ? new DrawingPoint2(at, g.Y - 1) : new(g.X - 1, at);
            // The ruler stays outside the view. Which face a value belongs to is in the face level table, not at the end of a line.
            if (above)
            {
                body = new(place - OrdinateText * .6, g.Y - 9 - length, OrdinateText * 1.2, length);
                lines = [new(anchor, new(at, g.Y - 3.5)), new(new(at, g.Y - 3.5), new(place, g.Y - 7.5))];
            }
            else
            {
                body = new(g.X - 9 - length, place - OrdinateText * .6, length, OrdinateText * 1.2);
                lines = [new(anchor, new(g.X - 3.5, at)), new(new(g.X - 3.5, at), new(g.X - 7.5, place))];
            }
            labels.Add(PlainLabel($"level:{view.Identity}:{"XYZ"[axis]}:{i}", view.Identity, text, body, anchor, OrdinateText, lines, above,
                provenance: $"{"XYZ"[axis]} = {level.Station:R}; faces {string.Join(",", level.Faces.Select(f => f.Value))}; zero {zero.From}"));
        }
        return (labels, levels.Count - shown.Length);
    }

    /// <summary>Positions as near as possible to those wanted, in order and at least <paramref name="pitch"/> apart.</summary>
    private static double[] Spread(double[] wanted, double pitch, double low, double high)
    {
        // Groups of touching labels share the offset that moves their members least.
        var groups = new List<(double Start, int Count, double Sum)>();
        for (var i = 0; i < wanted.Length; i++)
        {
            groups.Add((wanted[i], 1, wanted[i]));
            while (groups.Count > 1 && groups[^2].Start + groups[^2].Count * pitch > groups[^1].Start)
            {
                var (a, b) = (groups[^2], groups[^1]); groups.RemoveRange(groups.Count - 2, 2);
                var count = a.Count + b.Count;
                // Sum holds Σ(wanted − k·pitch) so the mean is the best start.
                var sum = a.Sum + b.Sum - b.Count * a.Count * pitch;
                groups.Add((sum / count, count, sum));
            }
        }
        var result = groups.SelectMany(g => Enumerable.Range(0, g.Count).Select(k => g.Start + k * pitch)).ToArray();
        for (var i = 0; i < result.Length; i++) result[i] = Math.Max(result[i], low + i * pitch);
        for (var i = result.Length - 1; i >= 0; i--) result[i] = Math.Min(result[i], high - (result.Length - 1 - i) * pitch);
        return result;
    }

    private static DrawingLayoutEvidenceIr Audit(IReadOnlyList<DrawingPageIr> pages)
    {
        var text = pages.Sum(page => page.Annotations.SelectMany((a, i) => page.Annotations.Skip(i + 1).Where(b => a.SelectedCandidate.Body.Intersects(b.SelectedCandidate.Body))).Count());
        var model = pages.Sum(page => page.Annotations.Count(a => page.Views.Any(v => DrawingAnnotationLayout.CollidesModel(a.SelectedCandidate.Body, v))));
        return new(pages.Sum(p => p.Annotations.Count), 0, model, text, new Dictionary<string, int>(), 0, 0);
    }

    private static DrawingLayoutEvidenceIr Combine(DrawingLayoutEvidenceIr a, DrawingLayoutEvidenceIr b) => b with
    {
        AnnotationCount = a.AnnotationCount + b.AnnotationCount, TextModelCollisionsAfter = a.TextModelCollisionsAfter + b.TextModelCollisionsAfter,
        TextTextCollisionsAfter = a.TextTextCollisionsAfter + b.TextTextCollisionsAfter
    };

    /// <summary>The largest usual drawing scale that fits. Finer steps than 1-2-5, so a part fills its sheet.</summary>
    private static double SheetScale(double fit)
    {
        if (fit >= 1) { var up = Math.Pow(10, Math.Floor(Math.Log10(fit))); return new[] { 1d, 2d, 4d, 5d }.Where(m => m * up <= fit * (1 + 1e-9)).Max() * up; }
        var down = Math.Pow(10, Math.Floor(Math.Log10(1 / fit)));
        return 1 / (new[] { 1d, 1.5, 2d, 2.5, 3d, 4d, 5d, 6d, 8d, 10d }.Where(m => m * down >= 1 / fit * (1 - 1e-9)).Min() * down);
    }

    private static DrawingPageIr Sheet(IReadOnlyList<DrawingViewIr> views, IReadOnlyList<DrawingAnnotationIr> annotations, IReadOnlyList<DrawingTableIr> tables) =>
        new(1, DrawingPageOrientation.Landscape, SheetWidth, SheetHeight, new(SheetLeft, SheetTop, SheetRight - SheetLeft, SheetBottom - SheetTop), views, annotations, tables, []);

    private static DrawingViewIr Centre(DrawingViewIr view, double scale, double x, double y)
    {
        var scaled = AtScale(view, scale); var c = scaled.GeometryBounds.Center;
        return Translate(scaled, x - c.X, y - c.Y);
    }

    private static DrawingViewIr Captioned(DrawingViewIr view, double rise = 6)
    {
        var g = view.GeometryBounds;
        return view with { Viewport = new(g.X, g.Y - rise, Math.Max(g.Width, 40), g.Height + rise) };
    }

    private static DrawingViewIr Quiet(DrawingViewIr view)
    {
        static double Length(IEnumerable<DrawingProjectedPrimitiveIr> ps) => ps.Sum(p => p.Points.Zip(p.Points.Skip(1), (u, v) => Math.Sqrt(Math.Pow(u.X - v.X, 2) + Math.Pow(u.Y - v.Y, 2))).Sum());
        // Hidden edges explain a simple part and bury a dense one.
        return Length(view.Primitives.Where(p => p.Kind == DrawingPrimitiveKind.Hidden)) > .8 * Length(view.Primitives.Where(p => p.Kind != DrawingPrimitiveKind.Hidden))
            ? view with { Primitives = view.Primitives.Where(p => p.Kind != DrawingPrimitiveKind.Hidden).ToArray(), HiddenLinePolicy = DrawingHiddenLinePolicy.VisibleOnly } : view;
    }

    // ---- sheets ---------------------------------------------------------------------------------------------------

    private delegate DrawingViewIr Looker(string identity, double[] direction, DrawingHiddenLinePolicy policy = DrawingHiddenLinePolicy.VisibleAndHidden);

    private static DrawingPageIr GeneralSheet(string name, Looker look, BrepFeatureSurvey survey, IReadOnlyList<FaceLevel>[] levels, SheetZero[] zeros,
        IReadOnlyList<SectionPlan> sections, ref int dropped)
    {
        // Room for ordinates above TOP and left of TOP and FRONT; captions sit under each view's ordinates.
        const double margin = 24, gap = 16, caption = 7;
        var top = Quiet(look("TOP", [0, 0, 1])); var front = Quiet(look("FRONT", [0, -1, 0])); var side = Quiet(look("RIGHT", [1, 0, 0]));
        var iso = look("ISOMETRIC", [1, -1, 1], DrawingHiddenLinePolicy.VisibleOnly);
        var size = survey.Size;
        double left = SheetLeft + margin, head = SheetTop + margin;
        var fit = Math.Min((SheetRight - left - gap) / (size.X + size.Y), (SheetBottom - head - gap - caption) / (size.Y + size.Z));
        var scale = SheetScale(fit);
        var (w, d, h) = (size.X * scale, size.Y * scale, size.Z * scale);
        // Use the sheet: push spare height between the rows and spare width to the isometric.
        var spare = SheetBottom - head - gap - caption - d - h; var drop = Math.Min(spare / 2, 24);
        var y1 = head + d + gap + caption + drop; var x1 = left + w + gap + margin * .4;
        var views = new List<DrawingViewIr>
        {
            Captioned(Centre(top, scale, left + w / 2, head + d / 2)), Captioned(Centre(front, scale, left + w / 2, y1 + h / 2)), Captioned(Centre(side, scale, x1 + d / 2, y1 + h / 2))
        };
        var isoW = iso.GeometryBounds.Width / iso.Scale; var isoH = iso.GeometryBounds.Height / iso.Scale;
        var beside = new DrawingRect(left + w + gap, SheetTop + 6, SheetRight - left - w - gap, y1 - caption - 6 - (SheetTop + 6));
        var far = new DrawingRect(x1 + d + gap, SheetTop + 6, SheetRight - x1 - d - gap, SheetBottom - SheetTop - 6);
        double Fit(DrawingRect r) => Math.Min(r.Width / isoW, r.Height / isoH);
        var area = Fit(beside) >= Fit(far) * .8 ? beside : far;
        if (area.Width > 25 && area.Height > 25) views.Add(Captioned(Centre(iso, SheetScale(Fit(area)), area.Center.X, area.Center.Y)));
        // Captions clear the ordinates: TOP's goes below the view, the others keep theirs above.
        views[0] = views[0] with { Viewport = new(views[0].GeometryBounds.X, views[0].GeometryBounds.Bottom + 2, Math.Max(40, w), 6) };

        var annotations = new List<DrawingAnnotationIr>();
        void Add((IReadOnlyList<DrawingAnnotationIr> Labels, int Dropped) result, ref int lost) { annotations.AddRange(result.Labels); lost += result.Dropped; }
        if (levels[0].Count > 0) Add(Ordinates(views[0], 0, true, levels[0], zeros[0], left - 14, Math.Min(left + w + 14, beside.X - 2)), ref dropped);
        if (levels[1].Count > 0) Add(Ordinates(views[0], 1, false, levels[1], zeros[1], head - 4, head + d + 12), ref dropped);
        if (levels[2].Count > 0) Add(Ordinates(views[1], 2, false, levels[2], zeros[2], y1 - 8, SheetBottom), ref dropped);
        foreach (var section in sections)
        {
            var on = section.Axis == 2 ? 1 : 0;
            views[on] = CuttingLine(views[on], section, annotations);
        }
        return Sheet(views, annotations, []);
    }

    // ---- tables ---------------------------------------------------------------------------------------------------

    private const double TableRow = 4.8;

    private static DrawingTableIr Listing(string title, string owner, string provenance, string[] columns, IReadOnlyList<IReadOnlyList<string>> rows, double most = 120)
    {
        var font = DrawingInterFont.Load();
        var widths = columns.Select((c, i) => Math.Min(most, Math.Ceiling(3.2 + Math.Max(font.MeasureMillimetres(c, 3.05), rows.Select(r => font.MeasureMillimetres(r[i], 2.82)).DefaultIfEmpty().Max())))).ToArray();
        return new(title, columns, rows, owner, provenance, DrawingTableKind.Design, new(0, 0, widths.Sum(), 0)) { ColumnWidths = widths, RowHeightMillimetres = TableRow };
    }

    /// <summary>Lays tables out in columns, top to bottom then left to right, splitting a long one between rows.</summary>
    private static IEnumerable<DrawingPageIr> Flow(IEnumerable<DrawingTableIr> tables)
    {
        const double head = 10, gap = 7; var page = new List<DrawingTableIr>(); double x = SheetLeft, y = SheetTop, column = 0;
        foreach (var table in tables.Where(t => t.Rows.Count > 0))
        {
            var rest = table.Rows.ToList(); var part = 0;
            while (rest.Count > 0)
            {
                var room = (int)((SheetBottom - y - head) / TableRow) - 1;
                // Start a new column rather than leave a heading with two rows under it, or rows wider than the column above.
                if (room < Math.Min(4, rest.Count) || column > 0 && part == 0 && room < rest.Count && rest.Count <= 42 && x + column + gap + table.Bounds.Width <= SheetRight || column > 0 && x + table.Bounds.Width > SheetRight + .5)
                {
                    x += column > 0 ? column + gap : 0; y = SheetTop; column = 0; room = (int)((SheetBottom - y - head) / TableRow) - 1;
                }
                if (x + table.Bounds.Width > SheetRight + .5 && page.Count > 0)
                { yield return Sheet([], [], page.ToArray()); page.Clear(); x = SheetLeft; y = SheetTop; column = 0; room = (int)((SheetBottom - y - head) / TableRow) - 1; }
                var take = Math.Min(room, rest.Count);
                page.Add(table with { Identity = part++ == 0 ? table.Identity : table.Identity + $" ({part})", Rows = rest.Take(take).ToArray(),
                    Bounds = new(x, y + head, table.Bounds.Width, TableRow * (take + 1)) });
                rest.RemoveRange(0, take); column = Math.Max(column, table.Bounds.Width);
                y += head + TableRow * (take + 1) + 2;
            }
        }
        if (page.Count > 0) yield return Sheet([], [], page.ToArray());
    }

    private static string Span(IEnumerable<Point3D> points, int axis, SheetZero zero) =>
        $"{Model(zero.Read(points.Min(p => Axis(p, axis))))} to {Model(zero.Read(points.Max(p => Axis(p, axis))))}";

    private static DrawingTableIr LevelTable(string name, BrepFeatureSurvey survey, SheetZero[] zeros, IReadOnlyList<Item> pmi, IReadOnlyDictionary<int, FaceId> faceMap)
    {
        var patches = survey.Patches.ToLookup(p => p.FaceId); var rows = new List<IReadOnlyList<string>>();
        var datums = pmi.Where(i => i.Kind == "Datum").SelectMany(i => i.GeometricFaceEntityIds.Where(faceMap.ContainsKey).Select(f => (Face: faceMap[f], i.Name))).ToLookup(x => x.Face, x => x.Name);
        for (var axis = 0; axis < 3; axis++)
            foreach (var level in survey.Planes.Where(p => Square(p.Normal) == axis)
                .GroupBy(p => (At: Model(zeros[axis].Read(p.Offset * Axis(p.Normal, axis))), Out: Axis(p.Normal, axis) > 0)).OrderBy(g => g.First().Offset * Axis(g.First().Normal, axis)))
            {
                var points = level.SelectMany(p => patches[p.Face]).SelectMany(p => p.Positions).ToArray();
                string Extent(int other) => other == axis ? "-" : Span(points, other, zeros[other]);
                rows.Add([$"{"XYZ"[axis]} {level.Key.At}", $"{(level.Key.Out ? "+" : "-")}{"XYZ"[axis]}", level.Count().ToString(CultureInfo.InvariantCulture), Extent(0), Extent(1), Extent(2),
                    string.Join(" ", level.SelectMany(p => datums[p.Face]).Distinct().Order(StringComparer.Ordinal)) is { Length: > 0 } d ? d : "-"]);
            }
        return Listing("FLAT FACES (mm)", name, "Exact planes square to the axes. Extents are of all faces at that level facing that way.", ["LEVEL", "FACES", "QTY", "X EXTENT", "Y EXTENT", "Z EXTENT", "DATUM"], rows);
    }

    private static DrawingTableIr OtherFeatures(string name, BrepFeatureSurvey survey, SheetZero[] zeros)
    {
        var rows = new List<IReadOnlyList<string>>();
        string At(Point3D p) => string.Join(", ", Enumerable.Range(0, 3).Select(a => Model(zeros[a].Read(Axis(p, a)))));
        foreach (var (slot, i) in survey.Slots.Select((s, i) => (s, i)))
            rows.Add([$"SLOT{i + 1}", $"{Model(slot.Width)} WIDE × {Model(slot.OverallLength)} LONG × {Model(slot.First.Length)} DEEP", $"{At(slot.First.Center)} and {At(slot.Second.Center)}"]);
        foreach (var (boss, i) in survey.Bosses.Select((b, i) => (b, i)))
            rows.Add([$"BOSS{i + 1}", $"Ø{Model(boss.Diameter)} × {Model(boss.To - boss.From)} LONG", At(boss.Center + boss.Axis * ((boss.From + boss.To) / 2))]);
        foreach (var inside in new[] { true, false })
            foreach (var group in survey.Rounds.Where(r => r.Inside == inside).GroupBy(r => Model(r.Radius)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
                rows.Add([inside ? "INSIDE ROUND" : "OUTSIDE ROUND", $"{group.Count()}X R{group.Key}", group.Count() <= 2 ? string.Join(" and ", group.Select(r => At(r.Center))) : "-"]);
        return Listing("SLOTS, BOSSES AND ROUNDS (mm)", name, "Exact cylinders. Places are the middle of each axis.", ["FEATURE", "SIZE", "AXIS PASSES THROUGH (X, Y, Z)"], rows);
    }

    /// <summary>Every requirement the file states, each naming what it applies to.</summary>
    private static DrawingTableIr ToleranceTable(string name, BrepBody body, BrepFeatureSurvey survey, IReadOnlyList<SheetHole> holes, SheetZero[] zeros, IReadOnlyList<Item> pmi, IReadOnlyDictionary<int, FaceId> faceMap)
    {
        var names = new PartFeatureNames(body, survey, holes, zeros);
        string Applies(Item item)
        {
            if (IsGeneralNote(item)) return "WHOLE PART";
            var faces = item.GeometricFaceEntityIds.Where(faceMap.ContainsKey).Select(id => faceMap[id]).Distinct().ToArray();
            if (faces.Length == 0) return item.GeometricItemEntityIds.Count > 0 ? "CONSTRUCTION GEOMETRY" : "NOT LOCATED IN THE FILE";
            return names.Of(faces);
        }
        var number = 0;
        var rows = pmi.Where(i => !(IsGeneralNote(i) && MaterialNote([i]) is not null)).OrderBy(i => i.Kind == "Datum" ? 0 : i.Kind is "Diameter" or "Dimension" ? 1 : i.Kind == "Annotation" ? 3 : 2).ThenBy(i => i.Kind == "Datum" ? i.Name : "", StringComparer.Ordinal).Select(i =>
        {
            var faces = i.GeometricFaceEntityIds.Where(faceMap.ContainsKey).Select(id => body.TryGetFaceSurfaceGeometry(faceMap[id], out var g) ? g : null).OfType<Aetheris.Kernel.Core.Geometry.SurfaceGeometry>().ToArray();
            var size = i.Kind == "Dimension" && i.Value is null ? Visualization.PmiDisplayProjection.ModelNominal(i, faces) : null;
            var row = ScheduleRow(i.Kind == "Datum" ? i.Name : $"T{++number}", i with { Name = i.AuthoredName ?? i.Name }, size);
            return (IReadOnlyList<string>)[row[0], row[1], row[2], row[3], Applies(i), row[4]];
        }).SelectMany(row =>
        {
            // A long cell takes more rows instead of smaller letters.
            var wrapped = row.Select((cell, i) => DrawingTitleBlockLayout.Wrap(cell, 117, 2.82)).ToArray(); var lines = Math.Max(1, wrapped.Max(w => w.Count));
            return Enumerable.Range(0, lines).Select(k => (IReadOnlyList<string>)wrapped.Select(w => k < w.Count ? w[k] : "").ToArray());
        }).ToArray();
        return Listing("TOLERANCES, DATUMS AND NOTES STATED IN THE FILE (mm)", name, "AP242 semantic PMI, converted to millimetres and degrees from each measure's unit.",
            ["ID", "CONTROL", "REQUIREMENT", "DATUMS", "APPLIES TO", "STEP"], rows);
    }

    private static IEnumerable<DrawingPageIr> HoleSheets(string name, Looker look, BrepFeatureSurvey survey, IReadOnlyList<SheetHole> holes, SheetZero[] zeros)
    {
        const double rowHeight = TableRow; const double stripCell = 53; var leftover = new List<SheetHoleType>();
        foreach (var side in holes.GroupBy(h => SideName(-h.Hole.Direction)))
        {
            var direction = -side.First().Hole.Direction;
            var members = side.ToArray(); var types = members.Select(m => m.Type).Distinct().ToArray();
            string[] columns = ["HOLE", "X", "Y", "Z"]; double[] widths = [17, 16, 16, 16];
            const double blockWidth = 65, blockGap = 4, tableTop = SheetTop + 10;
            var rows = (int)((SheetBottom - tableTop) / rowHeight) - 1;
            var blocks = members.Chunk(rows).ToArray();
            var onFirst = Math.Min(2, blocks.Length);
            var panel = onFirst * blockWidth + (onFirst - 1) * blockGap;
            DrawingTableIr Block(SheetHole[] chunk, int index, double x) => new(blocks.Length == 1 ? "HOLE POSITIONS (mm)" : $"HOLE POSITIONS (mm) {index + 1}/{blocks.Length}", columns,
                chunk.Select(m => (IReadOnlyList<string>)[m.Tag, Model(zeros[0].Read(m.Hole.Mouth.X)), Model(zeros[1].Read(m.Hole.Mouth.Y)), Model(zeros[2].Read(m.Hole.Mouth.Z))]).ToArray(),
                name, "Axis at the mouth of each hole, from the sheet's zero.", DrawingTableKind.HoleCoordinates, new(x, tableTop, blockWidth, rowHeight * (chunk.Length + 1)))
                { ColumnWidths = widths, RowHeightMillimetres = rowHeight };
            var tables = blocks.Take(onFirst).Select((c, i) => Block(c, i, SheetRight - panel + i * (blockWidth + blockGap))).ToArray();

            var inStrip = (int)((SheetRight - panel - 8 - SheetLeft) / stripCell);
            var strip = types.Take(inStrip).ToArray(); var cell = (SheetRight - panel - 8 - SheetLeft) / Math.Max(strip.Length, 4);
            leftover.AddRange(types.Skip(inStrip));
            const double stripHeight = 62;
            var area = new DrawingRect(SheetLeft, SheetTop + 8, SheetRight - panel - 8 - SheetLeft, SheetBottom - stripHeight - 6 - SheetTop - 8);
            var raw = look(side.Key, [direction.X, direction.Y, direction.Z]);
            raw = raw with { Primitives = raw.Primitives.Where(p => p.Kind != DrawingPrimitiveKind.Hidden).ToArray(), HiddenLinePolicy = DrawingHiddenLinePolicy.VisibleOnly };
            var scale = SheetScale(Math.Min((area.Width - 24) / (raw.GeometryBounds.Width / raw.Scale), (area.Height - 20) / (raw.GeometryBounds.Height / raw.Scale)));
            var view = Centre(raw, scale, area.Center.X, area.Center.Y + 2) with { Viewport = new(SheetLeft, SheetTop, area.Width, area.Height + 8) };
            var annotations = new List<DrawingAnnotationIr>();
            view = TagHoles(view, members, annotations, name);
            AxisMark(view, annotations, zeros);
            var views = new List<DrawingViewIr> { view };
            foreach (var (type, i) in strip.Select((t, i) => (t, i)))
                TypeCell(type, new(SheetLeft + i * cell, SheetBottom - stripHeight, cell - 3, stripHeight), name, views, annotations);
            yield return Sheet(views, annotations, tables);

            foreach (var extra in blocks.Skip(onFirst).Select((c, i) => (c, i)).Chunk(5))
                yield return Sheet([], [], extra.Select((x, i) => Block(x.c, x.i + onFirst, SheetLeft + i * (blockWidth + blockGap + 8))).ToArray());
        }
        // Types that did not fit beside their view share sheets.
        foreach (var extra in leftover.Chunk(21))
        {
            var more = new List<DrawingViewIr>(); var text = new List<DrawingAnnotationIr>();
            foreach (var (type, i) in extra.Select((t, i) => (t, i)))
                TypeCell(type, new(SheetLeft + i % 7 * 56.5, SheetTop + 4 + i / 7 * 72, 53, 66), name, more, text);
            yield return Sheet(more, text, []);
        }
    }

    /// <summary>One hole type: what to make, in words, over its true section.</summary>
    private static void TypeCell(SheetHoleType type, DrawingRect cell, string name, List<DrawingViewIr> views, List<DrawingAnnotationIr> annotations)
    {
        var hole = type.Sample; var font = DrawingInterFont.Load(); var identity = "TYPE " + type.Name;
        var lines = Describe(type).SelectMany((l, i) => DrawingTitleBlockLayout.Wrap(l, cell.Width, i == 0 ? 3.2 : SpecText).Select(t => (Text: t, Size: i == 0 ? 3.2 : SpecText))).ToList();
        // At least half the cell is the picture; a type with a long list of limits says so and points to the schedule.
        var budget = cell.Height * .5 - 6;
        var shown = new List<(string Text, double Size)>(); var used = 0d;
        foreach (var line in lines) { if (used + line.Size * 1.35 > budget) break; shown.Add(line); used += line.Size * 1.35; }
        if (shown.Count < lines.Count) shown[^1] = ("MORE LIMITS: SEE TOLERANCE TABLE", SpecText);
        var y = cell.Y + 7;
        foreach (var ((text, size), i) in shown.Select((l, i) => (l, i)))
        {
            annotations.Add(PlainLabel($"{identity}:{i}", identity, text, new(cell.X, y, font.MeasureMillimetres(text, size) + .5, size * 1.2), default, size,
                kind: DrawingAnnotationKind.DiameterDimension, provenance: $"Hole type {type.Name}"));
            y += size * 1.35;
        }
        y += 3;
        var half = hole.LargestDiameter / 2; var block = half * 1.8; var bottom = hole.Through ? hole.Depth : hole.Depth * 1.2 + half * .2;
        var room = new DrawingRect(cell.X + 1, y, cell.Width - 17, cell.Bottom - y - 1);
        var scale = SheetScale(Math.Min(room.Width / (2 * block), room.Height / bottom));
        var x0 = room.X + Math.Min(room.Width / 2, block * scale + 1); var width = block * scale;
        DrawingPoint2 P(double radial, double depth) => new(x0 + radial * scale, y + depth * scale);
        var primitives = new List<DrawingProjectedPrimitiveIr>(); var n = 0;
        void Draw(DrawingPrimitiveKind kind, params DrawingPoint2[] points) => primitives.Add(new($"{identity}:{n++}", kind, points, name, 0));
        // The wall from mouth to end, as (radius, depth).
        var wall = new List<(double R, double D)>();
        foreach (var s in hole.Segments) { wall.Add((s.FromDiameter / 2, s.From)); wall.Add((s.ToDiameter / 2, s.To)); }
        if (!hole.Through && wall[^1].R > 1e-6) wall.Add((0, hole.Depth));
        foreach (var sign in new[] { -1, 1 })
        {
            var inner = wall.Select(p => P(sign * p.R, p.D)).ToList();
            List<DrawingPoint2> outline = [P(sign * block, 0), .. inner, P(hole.Through ? sign * wall[^1].R : 0, bottom), P(sign * block, bottom), P(sign * block, 0)];
            primitives.AddRange(DrawingProjectionEngine.Hatching([outline], 1.8, name).Select(p => p with { StableId = $"{identity}:{n++}" }));
            Draw(DrawingPrimitiveKind.CutEdge, [P(sign * block, 0), .. inner]);
            if (hole.Through) Draw(DrawingPrimitiveKind.CutEdge, P(sign * wall[^1].R, bottom), P(sign * block, bottom));
        }
        // Edges of each step seen beyond the section.
        foreach (var step in hole.Segments.Skip(1).Select(s => (D: s.From, R: s.FromDiameter / 2)).Concat(hole.Segments.SkipLast(1).Select(s => (D: s.To, R: s.ToDiameter / 2))).Distinct())
            if (step.R > 1e-6) Draw(DrawingPrimitiveKind.Visible, P(-step.R, step.D), P(step.R, step.D));
        Draw(DrawingPrimitiveKind.Visible, P(-wall[0].R, 0), P(wall[0].R, 0));
        if (hole.Through) Draw(DrawingPrimitiveKind.Visible, P(-wall[^1].R, bottom), P(wall[^1].R, bottom));
        Draw(DrawingPrimitiveKind.CenterMark, P(0, 0) with { Y = y - 2 }, P(0, bottom) with { Y = y + bottom * scale + 2 });
        var bounds = new DrawingRect(x0 - width, y, 2 * width, bottom * scale);
        views.Add(new(identity, DrawingProjectionKind.Orthographic, DrawingHiddenLinePolicy.VisibleOnly, new(0, 0), [1, 0, 0], new(cell.X, cell.Y, cell.Width, 6), bounds, scale, primitives,
            new Dictionary<string, DrawingPoint2>(), []));
        // Depths from the mouth, in the column to the right.
        var depths = hole.Segments.Where(s => s.ToDiameter > 1e-2 || s == hole.Segments[^1] && s.Shape == SurveyedBoreShape.Cylinder).Select(s => s.To).Distinct().Where(v => v > 1e-3).ToArray();
        if (depths.Length == 0) return;
        var column = x0 + width + 3;
        var places = Spread([.. depths.Select(v => y + v * scale)], OrdinatePitch, y + 1.5, cell.Bottom);
        for (var i = 0; i < depths.Length; i++)
        {
            var text = Model(depths[i]); var at = P(0, depths[i]).Y;
            annotations.Add(PlainLabel($"{identity}:depth:{i}", identity, text, new(column + 4.6, places[i] - SpecText * .6, font.MeasureMillimetres(text, SpecText) + .5, SpecText * 1.2),
                new(x0 + width + .8, at), SpecText, [new(new(x0 + width + .8, at), new(column, at)), new(new(column, at), new(column + 4, places[i]))], provenance: $"Depth from the mouth, hole type {type.Name}"));
        }
    }

    private static DrawingViewIr TagHoles(DrawingViewIr view, IReadOnlyList<SheetHole> holes, List<DrawingAnnotationIr> annotations, string name)
    {
        var camera = view.Camera!; var font = DrawingInterFont.Load(); var marks = new List<DrawingProjectedPrimitiveIr>(view.Primitives);
        DrawingPoint2 Page(Point3D p) => new(camera.OriginX + view.Scale * (p.X * camera.Right[0] + p.Y * camera.Right[1] + p.Z * camera.Right[2]),
            camera.OriginY - view.Scale * (p.X * camera.Up[0] + p.Y * camera.Up[1] + p.Z * camera.Up[2]));
        var centres = holes.Select(h => (Hole: h, At: Page(h.Hole.Mouth), R: h.Hole.LargestDiameter / 2 * view.Scale)).ToArray();
        foreach (var (hole, at, r) in centres)
        {
            var reach = r + Math.Min(1.5, .4 + r * .3);
            marks.Add(new($"center:{hole.Tag}:x", DrawingPrimitiveKind.CenterMark, [new(at.X - reach, at.Y), new(at.X + reach, at.Y)], name, 0));
            marks.Add(new($"center:{hole.Tag}:y", DrawingPrimitiveKind.CenterMark, [new(at.X, at.Y - reach), new(at.X, at.Y + reach)], name, 0));
        }
        view = view with { Primitives = marks };
        var segments = marks.SelectMany(p => p.Points.Zip(p.Points.Skip(1), (a, b) => (A: a, B: b))).ToArray();
        foreach (var (hole, at, r) in centres)
        {
            var width = font.MeasureMillimetres(hole.Tag, 2.6) + .6; const double height = 3;
            DrawingAnnotationIr? best = null; var least = double.PositiveInfinity;
            // Around the rim first, then further out on a short leader. Overlapping another tag or hole is never accepted;
            // crossing an edge of the part is, when nothing better is near.
            for (var ring = 0; ring < 7 && least > 1; ring++)
                for (var k = 0; k < 16; k++)
                {
                    var turn = -Math.PI / 4 + k * Math.PI / 8; var (c, s) = (Math.Cos(turn), Math.Sin(turn));
                    var reach = r + 1.2 + ring * 2.4;
                    var box = new DrawingRect(at.X + c * (reach + width / 2) - width / 2, at.Y + s * (reach + height / 2) - height / 2, width, height);
                    if (!DrawingAnnotationLayout.Contains(view.Viewport, box) || annotations.Any(a => a.SelectedCandidate.Body.Intersects(box))
                        || centres.Any(o => Near(o.At, box) < o.R + .3)) continue;
                    var crossing = segments.Count(e => DrawingAnnotationLayout.SegmentIntersects(e.A, e.B, box));
                    var cost = crossing * 4 + ring * 1.5 + k * .01;
                    if (cost >= least) continue;
                    least = cost;
                    var edge = new DrawingPoint2(at.X + c * (r + .3), at.Y + s * (r + .3)); var end = new DrawingPoint2(Math.Clamp(edge.X, box.X, box.Right), Math.Clamp(edge.Y, box.Y, box.Bottom));
                    best = PlainLabel(hole.Tag, view.Identity, hole.Tag, box, at, 2.6, ring == 0 ? null : [new(edge, end)], kind: DrawingAnnotationKind.Note,
                        provenance: "Hole faces " + string.Join(",", hole.Hole.Faces.Select(f => f.Value)));
                }
            annotations.Add(best ?? PlainLabel(hole.Tag, view.Identity, hole.Tag, new(at.X + r + 1, at.Y - r - 3, width, height), at, 2.6, kind: DrawingAnnotationKind.Note, provenance: "No clear place for this tag"));
        }
        return view;

        static double Near(DrawingPoint2 p, DrawingRect r)
        {
            var dx = Math.Max(0, Math.Max(r.X - p.X, p.X - r.Right)); var dy = Math.Max(0, Math.Max(r.Y - p.Y, p.Y - r.Bottom));
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }

    /// <summary>Which way the position table's axes run in this view.</summary>
    private static void AxisMark(DrawingViewIr view, List<DrawingAnnotationIr> annotations, SheetZero[] zeros)
    {
        var camera = view.Camera!; var at = new DrawingPoint2(view.Viewport.X + 13, view.Viewport.Bottom - 8);
        for (var axis = 0; axis < 3; axis++)
        {
            var x = camera.Right[axis] * zeros[axis].Sign; var y = -camera.Up[axis] * zeros[axis].Sign; var length = Math.Sqrt(x * x + y * y);
            if (length < .2) continue;
            var tip = new DrawingPoint2(at.X + x * 9, at.Y + y * 9);
            annotations.Add(PlainLabel($"axis:{view.Identity}:{"XYZ"[axis]}", view.Identity, "XYZ"[axis].ToString(), new(tip.X + x / length * 2.4 - 1, tip.Y + y / length * 2.4 - 1.5, 2.4, 3), at, 2.6,
                [new(at, tip, ArrowEnd: true)], kind: DrawingAnnotationKind.Note, provenance: "Direction in which positions increase"));
        }
    }

    // ---- sections -------------------------------------------------------------------------------------------------

    /// <summary>A plane square to an axis, seen from the side the standard view of that axis is taken from.</summary>
    private sealed record SectionPlan(string Letter, int Axis, double Station, string Why)
    {
        public double[] Direction => Axis == 0 ? [1, 0, 0] : Axis == 1 ? [0, -1, 0] : [0, 0, 1];
        public double Depth => Axis == 1 ? -Station : Station;
    }

    private static IReadOnlyList<SectionPlan> PlanSections(BrepFeatureSurvey survey, IReadOnlyList<SheetHole> holes, IReadOnlyList<Item> pmi)
    {
        var used = pmi.Where(i => i.Kind == "Datum").Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var letters = "KLMNPRSTUVW".Select(c => c.ToString()).Where(c => !used.Contains(c)).ToArray();
        // A plane through a hole's axis shows its steps. Blind and stepped holes need it; plain through holes do not.
        var candidates = new List<(int Axis, double Station, HashSet<string> Types)>();
        foreach (var hole in holes.Where(h => !h.Hole.Through || h.Hole.Segments.Count > 1))
            for (var axis = 0; axis < 3; axis++)
            {
                if (Math.Abs(Axis(hole.Hole.Direction, axis)) > 1e-6) continue;
                var station = Axis(hole.Hole.Mouth, axis);
                if (candidates.All(c => c.Axis != axis || Math.Abs(c.Station - station) > 1e-3))
                    candidates.Add((axis, station, holes.Where(h => (!h.Hole.Through || h.Hole.Segments.Count > 1) && Math.Abs(Axis(h.Hole.Direction, axis)) < 1e-6
                        && Math.Abs(Axis(h.Hole.Mouth, axis) - station) < 1e-3).Select(h => h.Type.Name).ToHashSet()));
            }
        // A part with pockets but no such hole is cut through its middle.
        var centre = survey.Minimum + survey.Size * .5;
        if (candidates.Count == 0)
        {
            if (survey.Planes.Count <= 6 && survey.Holes.Count == 0) return [];
            candidates.Add((survey.Size.X >= survey.Size.Y ? 1 : 0, survey.Size.X >= survey.Size.Y ? centre.Y : centre.X, []));
        }
        var chosen = new List<SectionPlan>(); var shown = new HashSet<string>();
        for (var round = 0; round < 2 && round < letters.Length; round++)
        {
            var result = new JudgmentEngine<int>().Evaluate(0, candidates.Select((c, i) => new JudgmentCandidate<int>($"{i}", _ => round == 0 || c.Types.Except(shown).Any(),
                _ => c.Types.Except(shown).Count() * 100 - Math.Abs(c.Station - Axis(centre, c.Axis)) / Math.Max(1e-9, Axis(survey.Size, c.Axis)) * 10 - (c.Axis == 2 ? 50 : 0), TieBreakerPriority: i)).ToArray());
            if (!result.IsSuccess) break;
            var pick = candidates[int.Parse(result.Selection!.Value.Candidate.Name, CultureInfo.InvariantCulture)];
            shown.UnionWith(pick.Types);
            chosen.Add(new(letters[round], pick.Axis, pick.Station, pick.Types.Count > 0 ? "Hole types " + string.Join(", ", pick.Types.Order(StringComparer.Ordinal)) : "Middle of the part"));
        }
        return chosen;
    }

    /// <summary>Where a section is taken: a stroke, an arrow and a letter beside the view, and nothing across it.</summary>
    private static DrawingViewIr CuttingLine(DrawingViewIr view, SectionPlan section, List<DrawingAnnotationIr> annotations)
    {
        var camera = view.Camera!; var g = view.GeometryBounds;
        var vertical = Math.Abs(camera.Right[section.Axis]) > .5;
        // The arrows point the way the section is looked at: against its view direction.
        var look = -section.Direction[section.Axis];
        var ids = $"cutting:{section.Letter}"; DrawingPoint2 a, b; double dx = 0, dy = 0;
        if (vertical)
        {
            var x = camera.OriginX + view.Scale * camera.Right[section.Axis] * section.Station;
            (a, b) = (new(x, g.Bottom + 1.5), new(x, g.Bottom + 9)); dx = look * camera.Right[section.Axis] * 6;
        }
        else
        {
            var y = camera.OriginY - view.Scale * camera.Up[section.Axis] * section.Station;
            (a, b) = (new(g.Right + 1.5, y), new(g.Right + 9, y)); dy = -look * camera.Up[section.Axis] * 6;
        }
        annotations.Add(PlainLabel(ids, view.Identity, section.Letter, vertical ? new(b.X + (dx > 0 ? -4 : 1.4), b.Y - 3.6, 3, 4) : new(b.X - 3, b.Y + (dy > 0 ? -4.6 : 1), 3, 4), b, 3.8,
            [new(b, new(b.X + dx, b.Y + dy), ArrowEnd: true)], kind: DrawingAnnotationKind.Note, provenance: $"Section plane {"XYZ"[section.Axis]} = {section.Station:R}"));
        return view with { Primitives = [.. view.Primitives, new(ids, DrawingPrimitiveKind.CuttingPlane, [a, b], null, 0)] };
    }

    private static DrawingPageIr SectionSheet(DrawingProjectionBody solid, BrepFeatureSurvey survey, IReadOnlyList<SectionPlan> sections, IReadOnlyList<FaceLevel>[] levels, SheetZero[] zeros)
    {
        var size = survey.Size; var views = new List<DrawingViewIr>(); var annotations = new List<DrawingAnnotationIr>();
        (double W, double H) Extent(SectionPlan s) => s.Axis switch { 0 => (size.Y, size.Z), 1 => (size.X, size.Z), _ => (size.X, size.Y) };
        // Stacked or side by side, whichever draws the sections larger; both at one scale.
        const double ordinates = 26, gap = 14, head = 10;
        var width = SheetRight - SheetLeft; var height = SheetBottom - SheetTop; var n = sections.Count;
        var stacked = Math.Min((width - ordinates) / sections.Max(s => Extent(s).W), (height - n * head - (n - 1) * gap) / sections.Sum(s => Extent(s).H));
        var beside = Math.Min((width - n * ordinates - (n - 1) * gap) / sections.Sum(s => Extent(s).W), (height - head) / sections.Max(s => Extent(s).H));
        var scale = SheetScale(Math.Max(stacked, beside)); var column = stacked >= beside;
        var total = column ? sections.Sum(s => Extent(s).H) * scale + n * head + (n - 1) * gap : sections.Sum(s => Extent(s).W) * scale + n * ordinates + (n - 1) * gap;
        var at = column ? SheetTop + Math.Max(0, (height - total) / 2) : SheetLeft + Math.Max(0, (width - total) / 2);
        foreach (var section in sections)
        {
            var (w, h) = Extent(section); w *= scale; h *= scale;
            // A hair off the axis, so the cut does not run along the seams of the walls it is meant to show.
            var cut = new DrawingSectionCut(section.Depth - 1.7e-4, 2.6, scale);
            var raw = DrawingProjectionEngine.Project([solid], $"SECTION {section.Letter}-{section.Letter} AT {"XYZ"[section.Axis]} {Model(zeros[section.Axis].Read(section.Station))}", DrawingProjectionKind.Orthographic,
                DrawingHiddenLinePolicy.VisibleOnly, section.Direction, [], new(0, 0, 124, 124), new(1, "B2"), cut);
            var centre = column ? new DrawingPoint2(SheetLeft + (width + ordinates) / 2, at + head + h / 2) : new DrawingPoint2(at + ordinates + w / 2, SheetTop + height / 2);
            // What is behind the plane may be smaller than the part: place by the part's own frame.
            var placed = AtScale(raw, scale); var c = placed.Camera!; var middle = survey.Minimum + size * .5;
            var px = c.OriginX + scale * (middle.X * c.Right[0] + middle.Y * c.Right[1] + middle.Z * c.Right[2]);
            var py = c.OriginY - scale * (middle.X * c.Up[0] + middle.Y * c.Up[1] + middle.Z * c.Up[2]);
            var view = Captioned(Translate(placed, centre.X - px, centre.Y - py), 7);
            var vertical = section.Axis == 2 ? 1 : 2;
            var crossed = levels[vertical].Where(l => l.Points.Min(p => Axis(p, section.Axis)) < section.Station && l.Points.Max(p => Axis(p, section.Axis)) > section.Station).ToArray();
            if (crossed.Length > 0)
            {
                var (labels, _) = Ordinates(view, vertical, false, crossed, zeros[vertical], view.GeometryBounds.Y - 6, view.GeometryBounds.Bottom + 10);
                annotations.AddRange(labels);
            }
            views.Add(view);
            at += column ? h + head + gap : w + ordinates + gap;
        }
        return Sheet(views, annotations, []);
    }
}
