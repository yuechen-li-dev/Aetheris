using Aetheris.Kernel.Core.Brep;
using Item = Aetheris.Kernel.Core.Step242.Step242SemanticPmiInspectionItem;

namespace Aetheris.Kernel.Firmament.Drawing;

public static partial class FirmamentDrawingCompiler
{
    private static DrawingCompileResult MountSheets(string path, string source, string name, string sourceKind,
        BrepBody body, IReadOnlyList<Item> items, MountDefinition part, DrawingSignoffIr? signoff,
        DrawingGenerationOptions options, string output)
    {
        if (options.LinearToleranceMillimetres != null)
            return Failure("drawing-pmi-conflicting-requirements: Use the part's size limits and position controls. Omit the plate-wide linear option.");
        var labelErrors = new List<string>();
        if (sourceKind != "AP242" && (DrawingLabelDirectives.Read(source, labelErrors).Count != 0 || labelErrors.Count != 0))
            return Failure("drawing-definition-pmi-unsupported: Manual balloons require the reference layout.");
        var membership = DrawingPmiBundle.Resolve(options.Bundles, items);
        var material = MaterialNote(items) ?? options.Material;
        if (options.Material != null && !string.Equals(material?.Trim(), options.Material.Trim(), StringComparison.OrdinalIgnoreCase))
            return Failure("drawing-pmi-conflicting-requirements: Check the material against the authored Material note.");
        if (material?.StartsWith("MATERIAL:", StringComparison.OrdinalIgnoreCase) == true) material = material[9..].Trim();
        var missing = part.Missing.ToList();
        var angle = options.AngularToleranceDegrees;
        if (angle == null) missing.Add("Specify the 45 degree edge break angle tolerance.");
        else if (!(angle > 0 && angle < 45))
            return Failure("drawing-angular-tolerance-invalid: The edge break needs a positive tolerance below 45 degrees.");
        var angleLimit = angle.HasValue ? " ±" + Number(angle.Value) + "°" : " (NOM)";
        part.ScreenLimits(angle ?? 0);
        if (string.IsNullOrWhiteSpace(material)) missing.Add("Specify material.");
        var metadata = new DrawingMetadataIr(name + " / Machining definition", name, null, null, material,
            name + "Drawing", "BossPlate", Author: signoff?.Drawn.Name, Date: signoff?.Drawn.Date) { Signoff = signoff };
        var s = part.Sizes;
        var frame = part.Axes[0].Frame;
        var zones = Zones(420, 297);
        var pages = new List<DrawingPageIr>();
        var tables = new List<DrawingTableIr>();
        var labels = new List<DrawingAnnotationIr>();
        var views = new List<DrawingViewIr>();
        var page = 1;
        var font = DrawingInterFont.Load();
        static void Fit(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException($"drawing-layout-impossible: {what} does not fit this A3 layout. Use an authored drawing.");
        }
        string Control(string key)
        {
            var i = part.Controls[key];
            return (i.ZoneForms.Count > 0 ? "Ø" : "") + Number(i.Value!.Value) +
                (i.Modifiers.Count == 0 ? "" : " (M)") +
                string.Concat(i.DatumReferences.Select(d => " | " + d));
        }
        DrawingViewIr Bind(DrawingViewIr view, string role)
        {
            var records = part.Views[role];
            var groups = records.Where(i => membership.ContainsKey(i.EntityId)).Select(i => membership[i.EntityId]).Distinct().ToArray();
            if (groups.Any(g => g.View != null && g.View != (role == "DRILL" ? "TOP" : role)))
                throw new InvalidOperationException("drawing-definition-pmi-unsupported: The requested bundle projection needs the reference layout.");
            return view with { PmiBundles = groups.Select(g => g.Name).ToArray(),
                AssignedPmi = records.Select(i => $"step:{i.EntityId}:{i.AuthoredName ?? i.Name}").ToArray() };
        }
        void Register(string title, double y, string[] headers, IReadOnlyList<IReadOnlyList<string>> rows,
            DrawingTableKind kind = DrawingTableKind.Design)
        {
            var rect = new DrawingRect(274, y, 134, 7 * (1 + rows.Count));
            var min = MinimumColumnWidths(headers, rows);
            Fit(min.Sum() <= rect.Width && font.MeasureMillimetres(title, 3.5) < rect.Width &&
                !tables.Any(t => t.Bounds.Bottom > y - 7), title);
            tables.Add(new(title, headers, rows, name, "Finished support geometry and associated semantic PMI.", kind,
                rect, new(page, ZoneAt(zones, rect.Center))) { ColumnWidths = min.Select(m => m + (rect.Width - min.Sum()) / headers.Length).ToArray() });
        }
        void Datum(string id, string view, DrawingPoint2 point, DrawingPoint2 center)
        {
            var width = font.MeasureMillimetres(id, 3.2) + 3;
            labels.Add(DefinedLabel($"datum:{page}:" + id, view, id, new(center.X - width / 2, center.Y - 3),
                [point, center], point, "Associated datum feature") with { Kind = DrawingAnnotationKind.Datum, Shape = DrawingAnnotationShape.DatumFeature });
        }
        void Sheet(string title, string[] notes)
        {
            var fields = new Dictionary<string, string> { ["Product"] = name, ["Units"] = "mm", ["Scale"] = "SEE VIEWS",
                ["Sheet"] = $"{page}/2", ["Status"] = missing.Count == 0 ? "DIMENSIONED - REVIEW" : "INCOMPLETE REQUIREMENTS" };
            pages.Add(new(page, DrawingPageOrientation.Landscape, 420, 297, new(10, 17, 400, 224),
                views.ToArray(), labels.ToArray(), tables.ToArray(), notes, zones,
                DrawingTitleBlockLayout.Create(metadata with { Title = name + " / " + title }, fields, 420, 297, new(page, "D5")),
                LocateNotes(notes, page, zones, DrawingTitleBlockLayout.NotesArea(420, 297))));
            tables.Clear(); views.Clear(); labels.Clear(); page++;
        }

        // One analytic top projection, reused at the same orientation on both sheets.
        var projected = DrawingProjectionEngine.Project([new(name, name, body)], "TOP", DrawingProjectionKind.Orthographic,
            DrawingHiddenLinePolicy.VisibleOnly, [0, 0, 1], [], new(0, 0, 230, 160), new(1, "B2"));
        var scale = new[] { 2, 1.5, 1, .75, .5 }.FirstOrDefault(k => part.Width * k <= 196 && part.Height * k <= 136 &&
            (part.Thickness + part.Rise) * k <= 43 && part.Width * k >= 70);
        Fit(scale > 0, "Stock");
        DrawingViewIr Top(double y, DrawingRect area)
        {
            var top = AtScale(projected, scale);
            return Translate(top, 137 - top.GeometryBounds.Center.X, y - top.GeometryBounds.Center.Y) with
                { Viewport = area, Location = new(page, "B2") };
        }
        var plan = Top(103, new(11, 17, 258, 169));
        var g = plan.GeometryBounds;
        labels.Add(Measure("Width", "TOP", MountLimit(s["Width"]), new(g.X, g.Y), new(g.Right, g.Y), g.Y - 10, true));
        labels.Add(Measure("Height", "TOP", MountLimit(s["Height"]), new(g.X, g.Y), new(g.X, g.Bottom), g.X - 26, false));
        Datum(frame.X, "TOP", new(g.X, g.Y + g.Height * .24), new(g.X - 11, g.Y + g.Height * .24));
        Datum(frame.Y, "TOP", new(g.X + g.Width * .15, g.Bottom), new(g.X + g.Width * .15, g.Bottom + 9));
        var marks = plan.Primitives.ToList();
        var centres = new List<IReadOnlyList<string>>();
        void Center(string id, Item x, Item y)
        {
            var p = new DrawingPoint2(g.X + x.Value!.Value * scale, g.Bottom - y.Value!.Value * scale);
            marks.Add(new(id + ":x", DrawingPrimitiveKind.CenterMark, [new(p.X - 4, p.Y), new(p.X + 4, p.Y)], name, 0));
            marks.Add(new(id + ":y", DrawingPrimitiveKind.CenterMark, [new(p.X, p.Y - 4), new(p.X, p.Y + 4)], name, 0));
            var at = new DrawingPoint2(p.X - (font.MeasureMillimetres(id, 3.2) + 3) / 2, p.Y - 11);
            labels.Add(DefinedLabel("center:" + id, "TOP", id, at, [], p, "Center of associated footprint"));
            centres.Add([id, MountLimit(x), MountLimit(y)]);
        }
        Center("HUB", s["BossX"], s["BossY"]);
        for (int i = 0; i < part.Pockets.Length; i++)
            Center("P" + (i + 1), part.Pockets[i].FromX, part.Pockets[i].FromY);
        views.Add(Bind(plan with { Primitives = marks }, "TOP"));

        var baseline = 230d;
        var deck = baseline - scale * part.Thickness;
        var crown = deck - scale * part.Rise;
        var left = g.X + (s["BossX"].Value!.Value - s["Boss"].Value!.Value / 2) * scale;
        var right = left + s["Boss"].Value!.Value * scale;
        var bevel = part.Chamfer * scale;
        var front = new List<DrawingProjectedPrimitiveIr>
        {
            new("stock", DrawingPrimitiveKind.Visible, [new(g.X, baseline), new(g.X, deck + bevel),
                new(g.X + bevel, deck), new(left, deck), new(left, crown), new(right, crown), new(right, deck),
                new(g.Right - bevel, deck), new(g.Right, deck + bevel), new(g.Right, baseline), new(g.X, baseline)], name, 0),
            new("rim", DrawingPrimitiveKind.Visible, [new(g.X, deck + bevel), new(g.Right, deck + bevel)], name, 0),
            new("axis", DrawingPrimitiveKind.CenterMark, [new((left + right) / 2, crown - 2), new((left + right) / 2, baseline + 2)], name, 0)
        };
        views.Add(Bind(new("FRONT", DrawingProjectionKind.Orthographic, DrawingHiddenLinePolicy.VisibleOnly, new(0,-1), [0,-1,0],
            new(11, 180, 258, 62), new(g.X, crown, g.Width, baseline - crown), scale, front, new Dictionary<string, DrawingPoint2>(), []), "FRONT"));
        labels.Add(Measure("Thickness", "FRONT", MountLimit(s["Thickness"]), new(g.Right - bevel, deck), new(g.Right, baseline), g.Right + 7, false));
        labels.Add(Measure("Rise", "FRONT", MountLimit(s["Rise"]), new(left, crown), new(g.X + bevel, deck), g.X - 8, false));
        Datum(frame.Primary, "FRONT", new(g.X + g.Width * .7, baseline), new(g.X + g.Width * .7, 238));
        Register("01   /   CENTERS FROM FINISHED EDGES", 27, ["FEATURE", "X FROM " + frame.X, "Y FROM " + frame.Y], centres);
        Register("02   /   MACHINED FEATURES", 71, ["FEATURE", "REQUIREMENT", "SIZE (mm)"],
            [[part.Pockets.Length + "X POCKET", "X LENGTH", MountLimit(s["PocketX"])],
             [part.Pockets.Length + "X POCKET", "Y LENGTH", MountLimit(s["PocketY"])],
             [s["Radius"].Quantity + "X CORNER", "INTERNAL RADIUS", "R" + MountLimit(s["Radius"])],
             ["TOP PERIMETER", "4 EDGES", MountLimit(s["Break"]) + " x 45°" + angleLimit]]);
        Register("03   /   SURFACE CONTROLS", 126, ["SURFACE", "CONTROL", "ZONE (mm)"],
            [["BASE", "FLATNESS", Control("Base")], ["HUB TOP", "PARALLELISM", Control("Crown")]]);
        views.Add(Bind(MountSection(name, true, part, labels), "RIGHT"));
        var notes = part.Notes.ToList();
        var first = new List<string> { "ALL DIMENSIONS IN mm. DO NOT SCALE. THIRD ANGLE PROJECTION. HUB DIAMETER, HOLES AND REVIEW NOTES ON SHEET 2." };
        while (notes.Count > 0 && first.Append(notes[0]).Sum(n => DrawingTitleBlockLayout.Wrap(n, 229, 2.8).Count) <= 9)
        {
            first.Add(notes[0]); notes.RemoveAt(0);
        }
        Sheet("Stock, hub and pockets", first.ToArray());

        var drilling = Top(115, new(11, 18, 258, 218));
        views.Add(Bind(MarkBasicAxes(drilling, name, part.Axes, labels, out var clear), "DRILL"));
        Fit(clear, "Axis marks");
        var outline = drilling.GeometryBounds;
        Datum(frame.X, "TOP", new(outline.X, 115), new(outline.X - 10, 115));
        Datum(frame.Y, "TOP", new(137, outline.Bottom), new(137, outline.Bottom + 8));
        Register("04   /   BASIC AXIS LOCATIONS", 27, ["ID", "X FROM " + frame.X, "Y FROM " + frame.Y, "GROUP"],
            part.Axes.Select(axis => (IReadOnlyList<string>)[axis.Id, Number(axis.X - frame.X0), Number(axis.Y - frame.Y0), axis.Control]).ToArray(),
            DrawingTableKind.HoleCoordinates);
        var mountCount = part.Axes.Length - 1;
        Register("05   /   AXIS CONTROLS", 85, ["GROUP", "CONTROL", "ZONE (mm)"],
            [["BORE", "PERPENDICULARITY", Control("Square")], ["BORE", "POSITION", Control("Axis")],
             [mountCount + "X MOUNT", "POSITION", Control("Pattern")]]);
        // A diameter may slide on its own circular rim. Keep the two concentric
        // requirements on opposite shoulders and aim the pattern at a real seat.
        var boss = new DrawingPoint2(outline.X + s["BossX"].Value!.Value * scale,
            outline.Bottom - s["BossY"].Value!.Value * scale);
        void Radial(string id, string key, string text, DrawingPoint2 center, int side, int up)
        {
            var item = s[key];
            var label = DefinedLabel(id, "TOP", text, default, [], center, $"Circular rim, STEP #{item.EntityId}");
            labels.Add(DrawingAnnotationLayout.OnRim(label with { Kind = DrawingAnnotationKind.DiameterDimension },
                views.Single(v => v.Identity == "TOP"), labels, item.Value!.Value * scale / 2, side, up));
        }
        Radial("hub:outside", "Boss", "HUB   /   Ø" + MountLimit(s["Boss"]) + " OUTSIDE", boss, -1, -1);
        Radial("group:BORE", "Bore", "BORE   /   Ø" + MountLimit(s["Bore"]) + " THRU HUB AND BASE", boss, 1, -1);
        var seat = part.Axes.Where(a => a.Control == "MOUNT").OrderBy(a => a.Y).ThenBy(a => a.X).First();
        Radial("mount:entry", "Seat", $"MOUNT   /   {mountCount}X THRU BASE   /   COUNTERBORE FROM STOCK TOP   /   SEE AXIAL SECTION",
            new(outline.X + (seat.X - frame.X0) * scale, outline.Bottom - (seat.Y - frame.Y0) * scale), 1, 1);
        views.Add(MountSection(name, false, part, labels));
        if (!angle.HasValue) notes.Add("OPEN REQUIREMENT - SPECIFY ANGULAR TOLERANCE FOR THE 45 DEG EDGE BREAK.");
        notes.Add("REVIEW COUNTERBORE ALIGNMENT TO SHAFT BEFORE RELEASE. NO SEPARATE SEAT POSITION LIMIT SPECIFIED.");
        Sheet("Bore and mounting pattern",
            [$"BASIC COORDINATES IN mm. X RIGHT FROM {frame.X}, Y UP FROM {frame.Y}. PRIMARY DATUM {frame.Primary}. SEE SHEET 1 FOR DATUMS.",
             "APPLY EACH POSITION CONTROL TO ITS GROUP. SEE SHEET 1 FOR STOCK AND GENERAL NOTES.", .. notes]);

        var holes = part.Axes.Select(axis => new DrawingDefinedHoleIr(axis.Id, axis.X - frame.X0, axis.Y - frame.Y0,
            axis.Diameter, "THRU", axis.Control, ["STEP #" + part.Controls[axis.Control == "BORE" ? "Axis" : "Pattern"].EntityId])
            { EntryFace = axis.Control == "MOUNT" ? "TOP" : null, MouthDiameter = axis.Control == "MOUNT" ? s["Seat"].Value : null,
                RecessDepth = axis.Control == "MOUNT" ? s["Recess"].Value : null }).ToArray();
        var evidence = new DrawingDefinitionEvidenceIr(true, part.Missing.Length == 0 && angle.HasValue, !string.IsNullOrWhiteSpace(material), false,
            "CounterboredBossPlate", part.Faces, missing, new Dictionary<string, double>
                { ["Width"] = part.Width, ["Height"] = part.Height, ["Thickness"] = part.Thickness }, holes)
            { AngularToleranceDegrees = angle, ToleranceScreenScope = "Nominal supports and volume. Size and location clearance envelopes assume ideal datums, concentric seats and straight axes. Datum variation and process capability require review." };
        // These records have already been placed as dimensions, section views or table rows.
        var audit = DrawingAnnotationLayout.Layout(pages.Select(p => p with
            { Views = p.Views.Select(v => v with { AssignedPmi = [] }).ToArray() }).ToArray(), new Dictionary<string, PmiPresentation>());
        if (audit.Diagnostics.Count > 0) return new(false, null, audit.Diagnostics);
        var drawing = new DrawingIr(name + "Drawing", metadata, new(name, null, "BossPlate",
            new Dictionary<string, string> { ["Source"] = path, ["SHA256"] = StableHash(source) }, StableHash(source)[..16], [], sourceKind),
            LocateAnnotations(pages), audit.Evidence, new(0, 0, 0, 0, 0), [],
            "Exact supports and top projection. Local axial sections show material at feature centers.") { DefinitionEvidence = evidence };
        return WriteArtifacts(drawing, Path.GetFullPath(output), 1, 0);
    }

    private static string MountLimit(Item i)
    {
        var value = Number(i.Value!.Value);
        return i.TolerancePlus is not { } p || i.ToleranceMinus is not { } m ? value + " (NOM)" :
            p == m ? $"{value} ±{Number(p)}" : $"{value} +{Number(p)}/{(m == 0 ? "0" : "-" + Number(m))}";
    }

    // Local axial cuts through the straight pocket walls or through the two
    // concentric diameters. Clip parallel hatch strokes to material rectangles.
    private static DrawingViewIr MountSection(string name, bool pocket, MountDefinition part, List<DrawingAnnotationIr> labels)
    {
        var key = pocket ? "POCKET" : "MOUNT";
        var s = part.Sizes;
        var depth = s[pocket ? "Depth" : "Recess"];
        var width = s[pocket ? "PocketY" : "Seat"].Value!.Value;
        var k = new[] { 5d, 4, 3, 2, 1.5, 1, .5 }.FirstOrDefault(f => f * width <= 75 && part.Thickness * f <= (pocket ? 46 : 68));
        if (k == 0) throw new InvalidOperationException("drawing-layout-impossible: Section exceeds the detail area.");
        var area = new DrawingRect(274, pocket ? 159 : 125, 134, pocket ? 81 : 115);
        var profile = new List<DrawingProjectedPrimitiveIr>();
        var cx = 326d;
        var y = area.Center.Y + 4 - part.Thickness * k / 2;
        var floor = y + depth.Value!.Value * k;
        var bottom = y + part.Thickness * k;
        var radius = width * k / 2;
        var hole = pocket ? 0 : s["Shaft"].Value!.Value * k / 2;
        var outer = radius + 10;
        void Line(DrawingPrimitiveKind kind, params DrawingPoint2[] points) =>
            profile.Add(new(key + ":" + profile.Count, kind, points, name, 0));
        void Hatch(double l, double r, double t, double b)
        {
            for (var u = Math.Ceiling((l + t) / 2.7) * 2.7; u < r + b; u += 2.7)
            {
                var start = Math.Max(l, u - b);
                var stop = Math.Min(r, u - t);
                if (stop > start) Line(DrawingPrimitiveKind.SurfaceGrid, new(start, u - start), new(stop, u - stop));
            }
        }
        foreach (var d in new[] { -1, 1 })
        {
            var end = cx + d * outer;
            var wall = cx + d * radius;
            var shaft = cx + d * hole;
            Hatch(Math.Min(end, wall), Math.Max(end, wall), y, floor);
            Hatch(Math.Min(end, shaft), Math.Max(end, shaft), floor, bottom);
            Line(DrawingPrimitiveKind.Visible, new(end, y), new(wall, y), new(wall, floor), new(shaft, floor));
            if (!pocket) Line(DrawingPrimitiveKind.Visible, new(shaft, floor), new(shaft, bottom));
            Line(DrawingPrimitiveKind.Visible, new(end, bottom), new(shaft, bottom));
            var mid = (bottom + y) / 2;
            Line(DrawingPrimitiveKind.SurfaceGrid, new(end, y), new(end, mid - 1), new(end - 1.5, mid),
                new(end + 1.5, mid + 1), new(end, mid + 2), new(end, bottom));
        }
        Line(DrawingPrimitiveKind.CenterMark, new(cx, y - 4), new(cx, bottom + 4));
        var title = pocket ? "RIGHT SECTION  /  POCKET CENTER" : "AXIAL SECTION  /  MOUNT";
        if (!pocket)
        {
            void Diameter(string id, string key, double r, double level, double line)
            {
                var display = "Ø" + MountLimit(s[key]);
                labels.Add(Measure(id, title, display, new(cx - r, level), new(cx + r, level), line, true) with
                {
                    Identity = id, SemanticReference = id, Kind = DrawingAnnotationKind.DiameterDimension,
                    Provenance = "Counterbore axial section, STEP #" + s[key].EntityId
                });
            }
            Diameter("section:MOUNT", "Seat", radius, y, y - 10);
            Diameter("group:MOUNT", "Shaft", hole, bottom, bottom + 10);
        }
        var depthText = (pocket ? (depth.Quantity ?? 1) + "X " : "") + MountLimit(depth);
        labels.Add(Measure(key + ":depth", title, depthText, new(cx + outer, y), new(cx + radius, floor), cx + outer + 5, false));
        return new(title, DrawingProjectionKind.Orthographic, DrawingHiddenLinePolicy.VisibleOnly,
            new(1, 0), pocket ? [1, 0, 0] : [0, -1, 0], area, new(cx - outer, y, outer * 2, bottom - y), k,
            profile, new Dictionary<string, DrawingPoint2>(), []);
    }
}
