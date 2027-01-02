using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Drawing;

/// <summary>
/// <c>PartDrawing Name { part: "part.firmament"; … }</c>: a drawing somebody designed. Its author chooses the views and the
/// requirements; the numbers are read from the part. Every limit says how it is measured and what it is for, and one that the
/// named tool cannot reach or cannot judge stops the drawing.
/// </summary>
public static partial class FirmamentDrawingCompiler
{
    private sealed record PartView(string Name, string Caption, Vector3D Toward, double Scale, DrawingPoint2 At, int? CutAxis, double Station, string? Letter, string? On, string? Part, DrawingHiddenLinePolicy Lines);
    private sealed record PartRequirement(string Name, int? Number, string Text, double? Low, double? High, double? Nominal, DrawingGage Gage, DrawingInspectionStage Stage, bool Critical, string Where);

    internal static bool IsPartDrawing(string source) => source.Contains("PartDrawing", StringComparison.Ordinal)
        && FirmamentSyntaxParser.Parse(source).Document.Statements.OfType<DeclarationSyntax>().Any(d => d.Type.Name.Text == "PartDrawing");

    private static DrawingCompileResult PartSheets(string path, string source, string output, DrawingSignoffIr? signoff)
    {
        var problems = new List<string>(); var folder = Path.GetDirectoryName(path)!;
        var declared = FirmamentSyntaxParser.Parse(source, path).Document.Statements.ToArray();
        if (declared is not [DeclarationSyntax { Type.Name.Text: "PartDrawing", Name: not null } declaration])
            return Failure("drawing-part-declaration: A part drawing's file holds one PartDrawing Name { … } and nothing else.");
        var sheet = new FirmamentSyntaxScope(declaration, source, path); var name = declaration.Name.Text;
        string Need(FirmamentSyntaxScope scope, string field) { var value = scope.Word(field); if (string.IsNullOrWhiteSpace(value)) problems.Add($"drawing-field-required: {scope.Name} needs {field}."); return value ?? ""; }
        double? Number(FirmamentSyntaxScope scope, string field, string unit = "mm")
        {
            if (scope.Raw(field) is not { } raw) return null;
            var match = Regex.Match(raw.Trim(), $@"^([-+]?\d+(?:\.\d+)?)\s*{unit}$");
            if (match.Success) return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            problems.Add($"drawing-value-invalid: {scope.Name}.{field} is a number{(unit.Length > 0 ? " of " + unit : "")}, not '{raw}'."); return null;
        }
        double[]? Numbers(FirmamentSyntaxScope scope, string field, int count)
        {
            if (scope.Raw(field) is not { } raw) return null;
            var all = Regex.Matches(raw, @"([-+]?\d+(?:\.\d+)?)\s*mm").Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
            if (all.Length == count) return all;
            problems.Add($"drawing-value-invalid: {scope.Name}.{field} is a list of {count} lengths in mm, not '{raw}'."); return null;
        }
        T? Choice<T>(FirmamentSyntaxScope scope, string field) where T : struct, Enum
        {
            if (scope.Word(field) is not { } word) return null;
            if (Enum.GetNames<T>().Contains(word)) return Enum.Parse<T>(word);
            problems.Add($"drawing-value-invalid: {scope.Name}.{field} is one of {string.Join(", ", Enum.GetNames<T>())}, not '{word}'."); return null;
        }
        string[] Words(FirmamentSyntaxScope scope, string field) => scope.Raw(field) is { } raw ? Regex.Matches(raw, @"[A-Za-z_][\w-]*").Select(m => m.Value).ToArray() : [];
        bool Yes(FirmamentSyntaxScope scope, string field)
        {
            if (scope.Raw(field) is not { } raw) return false;
            if (raw.Trim() is not ("true" or "false")) problems.Add($"drawing-value-invalid: {scope.Name}.{field} is true or false, not '{raw}'.");
            return raw.Trim() == "true";
        }

        var (partFile, title, number, revision, material, company, by) = (Need(sheet, "Part"), Need(sheet, "Title"), Need(sheet, "Number"), Need(sheet, "Revision"), Need(sheet, "Material"), Need(sheet, "Company"), Need(sheet, "DrawnBy"));
        var date = sheet.Raw("Date"); var status = sheet.Word("Status") ?? "FOR REVIEW";
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) problems.Add($"drawing-date-iso-invalid: {name} needs a date such as 2027-01-31.");
        var mark = sheet.Word("CriticalMark") ?? "Triangle";
        if (mark is not ("Triangle" or "Diamond" or "Square")) problems.Add($"drawing-value-invalid: criticalMark is Triangle, Diamond or Square, not '{mark}'.");

        var gages = DrawingGageRule.Usual.ToDictionary();
        foreach (var gage in sheet.Children("Gage"))
        {
            if (!Enum.TryParse<DrawingGage>(gage.Name, out var kind)) { problems.Add($"drawing-value-invalid: Gage {gage.Name} is not one of {string.Join(", ", Enum.GetNames<DrawingGage>())}."); continue; }
            gages[kind] = gages[kind] with { Finest = Number(gage, "Finest") ?? gages[kind].Finest, Stations = (int?)Number(gage, "Stations", "") ?? gages[kind].Stations };
        }

        // ---- the solids -------------------------------------------------------------------------------------------
        var solids = new Dictionary<string, (IReadOnlyList<DrawingProjectionBody> Bodies, IReadOnlyList<Step242SemanticPmiInspectionItem> Pmi, AssemblyIr? Assembly)>(StringComparer.Ordinal);
        (IReadOnlyList<DrawingProjectionBody> Bodies, IReadOnlyList<Step242SemanticPmiInspectionItem> Pmi, AssemblyIr? Assembly) Solid(string file)
        {
            if (solids.TryGetValue(file, out var done)) return done;
            var full = Path.GetFullPath(Path.Combine(folder, file)); if (!File.Exists(full)) throw new InvalidOperationException($"drawing-source-file-missing: {file}");
            var text = File.ReadAllText(full); var stem = Path.GetFileNameWithoutExtension(full);
            if (Path.GetExtension(full).Equals(".firmament", StringComparison.OrdinalIgnoreCase))
            {
                var statements = FirmamentSyntaxParser.Parse(text, full).Document.Statements.OfType<DeclarationSyntax>().ToArray();
                if (statements.Any(d => d.Type.Name.Text == "Assembly"))
                {
                    var assembly = new AssemblyM1Pipeline().CompileFile(full);
                    if (!assembly.IsSuccess || assembly.Ir is null || assembly.Geometry is null) throw new InvalidOperationException("drawing-part-build-failed: " + string.Join("; ", assembly.Diagnostics.Select(d => d.Message).Take(3)));
                    var instances = assembly.Ir.Instances.ToDictionary(i => i.StableId, StringComparer.Ordinal);
                    return solids[file] = (assembly.Geometry.InstanceBodies.OrderBy(p => instances[p.Key].Path.ToString(), StringComparer.Ordinal).Select(p => new DrawingProjectionBody(instances[p.Key].Path.ToString(), instances[p.Key].DefinitionIdentity, p.Value)).ToArray(), [], assembly.Ir);
                }
                // The tool in the same file is another document's business.
                foreach (var tool in statements.Where(d => d.Type.Name.Text == "Mold").OrderByDescending(d => d.Span.Start))
                    text = text[..tool.Span.Start] + Regex.Replace(text.Substring(tool.Span.Start, tool.Span.Length), @"[^\r\n]", " ") + text[(tool.Span.Start + tool.Span.Length)..];
                var compiled = FirmamentBuildAndExport.CompileSource(text, Path.GetDirectoryName(full));
                if (!compiled.IsSuccess) throw new InvalidOperationException("drawing-part-build-failed: " + string.Join("; ", compiled.Diagnostics.Select(d => d.Message).Take(3)));
                text = compiled.Value.StepText;
            }
            var body = Step242Importer.ImportBody(text); var pmi = Step242SemanticPmiInspector.Inspect(text);
            if (!body.IsSuccess || !pmi.Success) throw new InvalidOperationException("drawing-part-unreadable: " + string.Join("; ", body.Diagnostics.Select(d => d.Message).Concat(pmi.Diagnostics).Take(3)));
            return solids[file] = ([new(stem, stem, body.Value)], pmi.Items, null);
        }
        if (problems.Count > 0) return new(false, null, problems);
        var main = Solid(partFile);
        var touches = new Dictionary<string, DrawingTouch>(StringComparer.Ordinal);
        DrawingTouch Touch(string file) => touches.TryGetValue(file, out var t) ? t : touches[file] = new(Solid(file).Bodies);

        // ---- the views -------------------------------------------------------------------------------------------
        var views = new List<(PartView Plan, DrawingViewIr View)>(); var ink = new List<DrawingAnnotationIr>();
        foreach (var scope in sheet.Children("View"))
        {
            Vector3D? toward = Need(scope, "From") switch
            {
                "Top" => new(0, 0, 1), "Bottom" => new(0, 0, -1), "Front" => new(0, -1, 0), "Back" => new(0, 1, 0), "Left" => new(-1, 0, 0), "Right" => new(1, 0, 0),
                "Above" => new(1, -1, 1), "Below" => new(1, -1, -1), _ => null,
            };
            if (toward is not { } way) { problems.Add($"drawing-value-invalid: {scope.Name}.from is Top, Bottom, Front, Back, Left, Right, Above or Below."); continue; }
            var at = Numbers(scope, "At", 2); var scale = Number(scope, "Scale", "") ?? 1; var cut = scope.Word("Cut"); var through = Number(scope, "Through"); var letter = scope.Word("Letter");
            if (at is null || scale <= 0) { problems.Add($"drawing-field-required: {scope.Name} needs at: [x, y] on the sheet and a positive scale."); continue; }
            int? axis = cut is null ? null : "XYZ".IndexOf(cut, StringComparison.Ordinal);
            if (cut is not null && (axis is not (>= 0 and <= 2) || cut.Length != 1 || through is null || letter is null || Math.Abs(Axis(way, axis.Value)) < .9))
            { problems.Add($"drawing-section-invalid: {scope.Name} needs cut: X, Y or Z square to its view, through: and letter:."); continue; }
            var on = scope.Word("On"); var file = scope.Word("Part");
            var plan = new PartView(scope.Name, scope.Word("Title")?.ToUpperInvariant() ?? (axis is null ? scope.Name.ToUpperInvariant() : $"SECTION {letter}-{letter}"), way, scale, new(at[0], at[1]), axis, through ?? 0, letter, on, file, Yes(scope, "Hidden") ? DrawingHiddenLinePolicy.VisibleAndHidden : DrawingHiddenLinePolicy.VisibleOnly);
            var sectionCut = axis is null ? null : new DrawingSectionCut(through!.Value * Axis(way, axis.Value) - 1.7e-4, 2.2, scale);
            var raw = DrawingProjectionEngine.Project(Solid(file ?? partFile).Bodies, plan.Caption, way is { X: 1, Y: -1 } ? DrawingProjectionKind.Isometric : DrawingProjectionKind.Orthographic, plan.Lines, [way.X, way.Y, way.Z], [], new(0, 0, 124, 124), new(1, "B2"), sectionCut);
            views.Add((plan, Centre(raw, scale, at[0], at[1])));
        }
        DrawingPoint2 Paper(DrawingViewIr v, Point3D p) { var c = v.Camera!; return new(c.OriginX + v.Scale * (p.X * c.Right[0] + p.Y * c.Right[1] + p.Z * c.Right[2]), c.OriginY - v.Scale * (p.X * c.Up[0] + p.Y * c.Up[1] + p.Z * c.Up[2])); }
        for (var i = 0; i < views.Count; i++)
            foreach (var section in views.Where(s => s.Plan.On == views[i].Plan.Name && s.Plan.CutAxis is not null).ToArray())
                views[i] = (views[i].Plan, CuttingLine(views[i].View, new(section.Plan.Letter!, section.Plan.CutAxis!.Value, section.Plan.Station, ""), ink));

        // ---- requirements ----------------------------------------------------------------------------------------
        var font = DrawingInterFont.Load(); const double size = 2.9, small = 2.3;
        var required = new List<PartRequirement>(); var stated = new HashSet<string>(StringComparer.Ordinal);
        var lanes = new Dictionary<(string View, string Side), double>();
        double Width(string text, double at = size) => font.MeasureMillimetres(text, at);
        static string Fixed(double v, int digits) => v.ToString("F" + digits, CultureInfo.InvariantCulture);
        static int Digits(double v) => Math.Abs(Math.Round(v, 1) - v) < 1e-9 ? 1 : Math.Abs(Math.Round(v, 2) - v) < 1e-9 ? 2 : 3;
        void Letters(string id, string view, string text, double x, double y, double textSize = size, IReadOnlyList<DrawingDimensionLineIr>? lines = null, string from = "PartDrawing") =>
            ink.Add(PlainLabel(id, view, text, new(x, y - textSize * .6, Width(text, textSize), textSize * 1.2), new(x, y), textSize, lines, provenance: from));
        // The number's sign: a circle, or the customer's mark for a critical one.
        double Tag(string id, string view, int? n, bool critical, double x, double y)
        {
            if (n is null && !critical) return 0;
            var text = n?.ToString(CultureInfo.InvariantCulture) ?? ""; var shape = critical ? mark : "Circle"; var r = shape == "Circle" ? 2.5 : 3.1;
            var (corners, turn) = shape switch { "Triangle" => (3, -Math.PI / 2), "Diamond" => (4, 0d), "Square" => (4, Math.PI / 4), _ => (28, 0d) };
            var middle = shape == "Triangle" ? y + .8 : y;
            DrawingPoint2 Corner(int k) => new(x + r + r * 1.08 * Math.Cos(turn + 2 * Math.PI * k / corners), middle + r * 1.08 * Math.Sin(turn + 2 * Math.PI * k / corners));
            var outline = Enumerable.Range(0, corners).Select(k => new DrawingDimensionLineIr(Corner(k), Corner(k + 1))).ToArray();
            var s = shape == "Circle" ? small : 2.1; Letters(id + ":number", view, text.Length == 0 ? " " : text, x + r - Width(text, s) / 2, shape == "Triangle" ? y + 1.1 : y, s, outline);
            return 2 * r + 1.2;
        }
        bool Judge(string who, DrawingGage gage, DrawingInspectionStage stage, bool critical, double? band)
        {
            var rule = gages[gage]; var before = problems.Count;
            if (band is { } total && total < rule.Finest - 1e-9) problems.Add($"drawing-measure-too-fine: {who} has a total tolerance of {Model(total)} mm, and a {rule.Reading.ToLowerInvariant()} can judge {Model(rule.Finest)} mm or more. Widen it, or name a finer tool.");
            if (critical && !rule.Value) problems.Add($"drawing-measure-critical-needs-value: {who} is critical, so its spread has to be studied, and a {rule.Reading.ToLowerInvariant()} only says pass or fail.");
            if (stage == DrawingInspectionStage.Every && !rule.Automatic) problems.Add($"drawing-measure-every-by-hand: {who} asks for a {rule.Reading.ToLowerInvariant()} on every part. Sample it, or give it to a machine or a go gage.");
            return problems.Count == before;
        }
        void Record(FirmamentSyntaxScope scope, string text, double? low, double? high, double? nominal)
        {
            var who = scope.Name; var gage = Choice<DrawingGage>(scope, "Method"); var stage = Choice<DrawingInspectionStage>(scope, "Stage"); var critical = Yes(scope, "Critical");
            if (gage is null) problems.Add($"drawing-measure-method-missing: {who} is a requirement with no method: {string.Join(", ", Enum.GetNames<DrawingGage>())}. If nobody can measure it, it is not a requirement; make it a Reference.");
            if (stage is null) problems.Add($"drawing-measure-stage-missing: {who} needs a stage: FirstArticle, Sample or Every.");
            if (gage is null || stage is null) return;
            Judge(who, gage.Value, stage.Value, critical, low is null || high is null ? null : high - low);
            required.Add(new(who, (int?)Number(scope, "Number", ""), text, low, high, nominal, gage.Value, stage.Value, critical, scope.Word("Where") ?? ""));
        }

        foreach (var scope in sheet.Children("Datum"))
        {
            var view = views.FirstOrDefault(v => v.Plan.Name == scope.Word("View")); var at = Numbers(scope, "At", 3); var label = Numbers(scope, "Label", 2);
            if (view.View is null || at is null || label is null) { problems.Add($"drawing-field-required: Datum {scope.Name} needs view, at: [x, y, z] and label: [right, down]."); continue; }
            var tip = Paper(view.View, new(at[0], at[1], at[2])); var centre = new DrawingPoint2(tip.X + label[0], tip.Y + label[1]);
            var body = new DrawingRect(centre.X - 2.6, centre.Y - 2.6, 5.2, 5.2); var flat = Math.Abs(label[0]) > Math.Abs(label[1]);
            var candidate = new DrawingAnnotationCandidateIr("part:datum:" + scope.Name, body, [tip, flat ? new(centre.X - Math.Sign(label[0]) * 2.6, tip.Y) : new(tip.X, centre.Y - Math.Sign(label[1]) * 2.6)], "part", 0, 0, []);
            ink.Add(new("datum:" + scope.Name, scope.Name, view.View.Identity, DrawingAnnotationKind.Datum, scope.Name, tip, candidate, [candidate], "PartDrawing") { Shape = DrawingAnnotationShape.DatumFeature });
        }

        foreach (var (scope, reference) in sheet.Children("Dimension").Select(s => (s, false)).Concat(sheet.Children("Reference").Select(s => (s, true))))
        {
            var who = scope.Name; if (!stated.Add(who)) problems.Add($"drawing-name-repeated: {who} is stated twice.");
            var view = views.FirstOrDefault(v => v.Plan.Name == scope.Word("View")); var along = "XYZ".IndexOf(scope.Word("Along") ?? "?", StringComparison.Ordinal);
            var from = Numbers(scope, "From", 3); var to = Numbers(scope, "To", 3); var value = Number(scope, "Value"); var (plus, minus) = (Number(scope, "Plus"), Number(scope, "Minus"));
            if (Number(scope, "Tolerance") is { } both) (plus, minus) = (both, both);
            if (view.View is null || along < 0 || from is null || to is null) { problems.Add($"drawing-field-required: {who} needs view, along: X, Y or Z, from: and to:."); continue; }
            var file = view.Plan.Part ?? partFile; var touch = Touch(file); var axis = along == 0 ? new Vector3D(1, 0, 0) : along == 1 ? new Vector3D(0, 1, 0) : new Vector3D(0, 0, 1);
            var centres = Yes(scope, "Centers"); (Point3D At, int Air)? a = null, b = null;
            if (centres) (a, b) = ((new(from[0], from[1], from[2]), 1), (new(to[0], to[1], to[2]), -1));
            else
            {
                (a, b) = (touch.Snap(new(from[0], from[1], from[2]), axis, .35), touch.Snap(new(to[0], to[1], to[2]), axis, .35));
                foreach (var (end, hit) in new[] { ("from", a), ("to", b) }) if (hit is null) problems.Add($"drawing-measure-off-part: {who}.{end} is not on the part's surface. Has the part changed?");
            }
            if (a is not { } first || b is not { } second) continue;
            if (Axis(first.At, along) > Axis(second.At, along)) (first, second) = (second, first);
            var measured = Axis(second.At, along) - Axis(first.At, along);
            // The part's own record of the same name decides value and limits. The drawing says how it is measured and where it is drawn.
            if (main.Pmi.FirstOrDefault(i => (i.AuthoredName ?? i.Name) == who && i.Kind is not ("Datum" or "Annotation")) is { } owner)
            {
                if (value is not null || plus is not null || minus is not null) problems.Add($"drawing-requirement-restated: {who} has its value and limits in the part's Pmi. State them once, there.");
                (value, plus, minus) = (owner.Value, owner.TolerancePlus, owner.ToleranceMinus is { } below ? Math.Abs(below) : null);
            }
            if (value is null) { problems.Add($"drawing-field-required: {who} needs value: the part measures {Model(measured)} mm there."); continue; }
            if (Math.Abs(measured - value.Value) > .006) { problems.Add($"drawing-value-differs: {who} says {Model(value.Value)} mm and the part measures {Model(measured)} mm."); continue; }
            var (basic, advice) = (Yes(scope, "Basic"), Yes(scope, "Advice"));
            if (!reference && (plus is null || minus is null)) { problems.Add($"drawing-limit-missing: {who} has no limits. Give it tolerance:, or plus: and minus:, or make it a Reference."); continue; }
            if (reference && !advice && plus is not null) problems.Add($"drawing-reference-with-limits: {who} is a Reference, and nobody checks one. Drop its limits or make it a Dimension.");
            var count = (int?)Number(scope, "Count", ""); var round = Yes(scope, "Diameter");
            var digits = Math.Max(Digits(value.Value), plus is null ? 1 : Math.Max(Digits(plus.Value), Digits(minus!.Value)));
            var limits = plus is null ? "" : Math.Abs(plus.Value - minus!.Value) < 1e-9 ? $" ±{Fixed(plus.Value, digits)}" : $" +{Fixed(plus.Value, digits)}/-{Fixed(minus.Value, digits)}";
            var figure = (round ? "Ø" : "") + Fixed(value.Value, digits) + limits; var text = (count is > 1 ? $"{count}X " : "") + (reference && !basic && !advice ? $"({figure})" : figure);
            if (!reference)
            {
                Record(scope, (count is > 1 ? $"{count}X " : "") + figure, value - minus, value + plus, value);
                if (required.LastOrDefault()?.Name == who)
                {
                    var gage = required[^1].Gage; var reading = gages[gage].Reading.ToLowerInvariant();
                    var span = first.Air == -1 && second.Air == 1 ? DrawingSpanKind.Outside : first.Air == 1 && second.Air == -1 ? DrawingSpanKind.Inside : DrawingSpanKind.Step;
                    void No(string why) => problems.Add($"drawing-measure-cannot-reach: {who}: {why}");
                    bool Jaws() => touch.JawPath(first.At, first.Air, second.At, second.Air, axis) is not null;
                    switch (gage)
                    {
                        case DrawingGage.Micrometer when span != DrawingSpanKind.Outside: No("a micrometer closes on the outside of something, and this is " + (span == DrawingSpanKind.Inside ? "a gap." : "a step.")); break;
                        case DrawingGage.Caliper when span == DrawingSpanKind.Inside && measured < 3: No($"a caliper's inside jaws do not go into {Model(measured)} mm."); break;
                        case DrawingGage.Caliper or DrawingGage.Micrometer or DrawingGage.Ruler when span != DrawingSpanKind.Step && !Jaws(): No($"no side lets both jaws of a {reading} in."); break;
                        case DrawingGage.DepthGage or DrawingGage.Caliper when span == DrawingSpanKind.Step:
                            var deep = first.Air > 0 ? first : second;
                            if (!touch.Free(deep.At + axis * (deep.Air * .05), axis * deep.Air)) No("the rod cannot get down to the lower face."); break;
                        case DrawingGage.DepthGage: No("a depth gage measures from a face down to another that looks the same way. These two do not."); break;
                        case DrawingGage.PinGage when !round || span != DrawingSpanKind.Inside || !Jaws(): No("a pin gage goes into a round hole that is open at one end."); break;
                        case DrawingGage.HeightGage:
                            bool Stands((Point3D At, int Air) foot, (Point3D At, int Air) top) => foot.Air != 0 && Math.Abs((foot.At - Point3D.Origin).Dot(axis * foot.Air) - touch.Extreme(axis * foot.Air)) < .02 && touch.Free(top.At + axis * (-foot.Air * .05), axis * -foot.Air);
                            if (!Stands(first, second) && !Stands(second, first)) No("one end has to stand on the plate, and the other has to be open from above."); break;
                        case DrawingGage.AOI or DrawingGage.Optical when !new[] { first, second }.All(e => touch.Free(e.At + axis * (e.Air * .02) + view.Plan.Toward * .02, view.Plan.Toward)): No("the camera does not see both ends from this view."); break;
                    }
                }
            }
            var (p, q) = (Paper(view.View, first.At), Paper(view.View, second.At)); var g = view.View.GeometryBounds; var n = reference ? null : required.LastOrDefault(r => r.Name == who)?.Number; var critical = !reference && Yes(scope, "Critical");
            var id = "dimension:" + who; var tagged = n is not null || critical ? critical ? 7.4 : 6.2 : 0; var wide = Width(text) + tagged; var identity = view.View.Identity;
            void Write(double x, double y, IReadOnlyList<DrawingDimensionLineIr> lines)
            {
                var step = Tag(id, identity, n, critical, x, y); Letters(id, identity, text, x + step, y, size, lines, $"{who}: {Model(measured)} measured on the part");
                if (basic) { var box = new DrawingRect(x + step - .8, y - 2.3, Width(text) + 1.6, 4.6); DrawingPoint2[] c = [new(box.X, box.Y), new(box.Right, box.Y), new(box.Right, box.Bottom), new(box.X, box.Bottom)]; ink[^1] = ink[^1] with { DimensionLines = [.. lines, .. Enumerable.Range(0, 4).Select(k => new DrawingDimensionLineIr(c[k], c[(k + 1) % 4]))] }; }
            }
            if (Numbers(scope, "Label", 2) is { } offset)
            {
                // A note on a leader: for a hole, or wherever a dimension line would be in the way.
                var mid = round ? new DrawingPoint2((p.X + q.X) / 2, (p.Y + q.Y) / 2) : p; var place = new DrawingPoint2(mid.X + offset[0], mid.Y + offset[1]); var right = offset[0] >= 0;
                var length = Math.Sqrt(offset[0] * offset[0] + offset[1] * offset[1]); var r = round ? Math.Max(Math.Abs(p.X - q.X), Math.Abs(p.Y - q.Y)) / 2 : 0;
                var tip = new DrawingPoint2(mid.X + offset[0] / length * r, mid.Y + offset[1] / length * r); var elbow = new DrawingPoint2(place.X + (right ? 3 : -3), place.Y);
                Write(right ? elbow.X + 1 : elbow.X - 1 - wide, place.Y, [new(tip, place, ArrowStart: true), new(place, elbow)]);
                continue;
            }
            var side = scope.Word("Side") ?? ""; var key = (view.Plan.Name, side); var horizontal = Math.Abs(p.Y - q.Y) < 1e-6 || side is "Above" or "Below";
            if (side is not ("Above" or "Below" or "Left" or "Right") || (side is "Above" or "Below") != (Math.Abs(Axis(new Vector3D(view.View.Camera!.Right[0], view.View.Camera.Right[1], view.View.Camera.Right[2]), along)) > .9))
            { problems.Add($"drawing-value-invalid: {who} needs side: Above or Below for a level dimension, Left or Right for an upright one, or label: [right, down]."); continue; }
            if (side is "Above" or "Below")
            {
                var outward = side == "Above" ? -1 : 1; var lane = lanes.GetValueOrDefault(key, 8); lanes[key] = lane + 8.5; var y = (side == "Above" ? g.Y : g.Bottom) + outward * lane;
                if (p.X > q.X) (p, q) = (q, p);
                DrawingDimensionLineIr[] ends = [new(new(p.X, p.Y + outward), new(p.X, y + outward * 1.5)), new(new(q.X, q.Y + outward), new(q.X, y + outward * 1.5))];
                var inside = q.X - p.X > wide + 8; var gap = (q.X - p.X - wide) / 2;
                if (inside) Write(p.X + gap, y, [.. ends, new(new(p.X, y), new(p.X + gap - 1.2, y), ArrowStart: true), new(new(q.X, y), new(q.X - gap + 1.2, y), ArrowStart: true)]);
                else Write(q.X + 7.5, y, [.. ends, new(new(p.X, y), new(p.X - 6, y), ArrowStart: true), new(new(q.X, y), new(q.X + 6, y), ArrowStart: true), new(new(p.X, y), new(q.X, y))]);
            }
            else
            {
                var outward = side == "Left" ? -1 : 1; var lane = lanes.GetValueOrDefault(key, 7); lanes[key] = lane + wide + 5; var x = (side == "Left" ? g.X : g.Right) + outward * lane;
                if (p.Y > q.Y) (p, q) = (q, p);
                DrawingDimensionLineIr[] ends = [new(new(p.X + outward, p.Y), new(x + outward * 1.5, p.Y)), new(new(q.X + outward, q.Y), new(x + outward * 1.5, q.Y))];
                var room = q.Y - p.Y > 9; var y = room ? (p.Y + q.Y) / 2 : p.Y - 5.5;
                DrawingDimensionLineIr[] shaft = room ? [new(new(x, p.Y), new(x, q.Y), ArrowStart: true, ArrowEnd: true)] : [new(new(x, p.Y), new(x, p.Y - 5.5), ArrowStart: true), new(new(x, q.Y), new(x, q.Y + 5.5), ArrowStart: true), new(new(x, p.Y), new(x, q.Y))];
                Write(side == "Left" ? x - 1.6 - wide : x + 1.6, y, [.. ends, .. shaft]);
            }
        }

        foreach (var scope in sheet.Children("Position"))
        {
            var who = scope.Name; if (!stated.Add(who)) problems.Add($"drawing-name-repeated: {who} is stated twice.");
            var view = views.FirstOrDefault(v => v.Plan.Name == scope.Word("View")); var at = Numbers(scope, "At", 3); var label = Numbers(scope, "Label", 2); var zone = Number(scope, "Zone"); var datums = Words(scope, "Datums");
            if (view.View is null || at is null || label is null || zone is null) { problems.Add($"drawing-field-required: Position {who} needs view, at, label and zone."); continue; }
            foreach (var missing in datums.Where(d => !ink.Any(i => i.Identity == "datum:" + d))) problems.Add($"drawing-datum-unknown: {who} is measured from {missing}, which the drawing does not show.");
            var touch = Touch(view.Plan.Part ?? partFile); var eye = view.Plan.Toward;
            var count = (int?)Number(scope, "Count", "") ?? 1;
            Record(scope, $"{(count > 1 ? count + "X " : "")}POSITION Ø{Model(zone.Value)} | {string.Join(" | ", datums)}", 0, zone, 0);
            if (touch.Snap(new(at[0], at[1], at[2]), eye, .35) is not { } seen) problems.Add($"drawing-measure-off-part: {who}.at is not on the part's surface. Has the part changed?");
            else if (required.LastOrDefault() is { Gage: DrawingGage.AOI or DrawingGage.Optical } last && last.Name == who && !touch.Free(seen.At + eye * .02, eye)) problems.Add($"drawing-measure-cannot-reach: {who}: something is between the camera and the feature in this view.");
            var tip = Paper(view.View, new(at[0], at[1], at[2])); var place = new DrawingPoint2(tip.X + label[0], tip.Y + label[1]); var right = label[0] >= 0; var identity = view.View.Identity; var id = "position:" + who;
            var prefix = count > 1 ? $"{count}X " : ""; string[] cells = [$"Ø{Model(zone.Value)}", .. datums]; double[] widths = [5.4, .. cells.Select(c => Width(c) + 2.4)]; var critical = Yes(scope, "Critical"); var n = required.LastOrDefault(r => r.Name == who)?.Number;
            var total = widths.Sum() + Width(prefix) + (n is not null || critical ? critical ? 7.4 : 6.2 : 0); var elbow = new DrawingPoint2(place.X + (right ? 3 : -3), place.Y); var x = right ? elbow.X + 1 : elbow.X - 1 - total;
            x += Tag(id, identity, n, critical, x, place.Y); if (prefix.Length > 0) { Letters(id + ":count", identity, prefix.Trim(), x, place.Y); x += Width(prefix); }
            var lines = new List<DrawingDimensionLineIr> { new(tip, place, ArrowStart: true), new(place, elbow) };
            var end = x + widths.Sum(); lines.Add(new(new(x, place.Y - 2.7), new(end, place.Y - 2.7))); lines.Add(new(new(x, place.Y + 2.7), new(end, place.Y + 2.7)));
            for (double edge = x, k = 0; k <= widths.Length; k++) { lines.Add(new(new(edge, place.Y - 2.7), new(edge, place.Y + 2.7))); if (k < widths.Length) edge += widths[(int)k]; }
            // The position sign: a circle with a cross through it.
            var (cx, cy) = (x + 2.7, place.Y); for (var k = 0; k < 20; k++) { DrawingPoint2 On(int j) => new(cx + 1.2 * Math.Cos(Math.PI * j / 10), cy + 1.2 * Math.Sin(Math.PI * j / 10)); lines.Add(new(On(k), On(k + 1))); }
            lines.Add(new(new(cx - 2, cy), new(cx + 2, cy))); lines.Add(new(new(cx, cy - 2), new(cx, cy + 2)));
            var cell = x + widths[0]; foreach (var (c, k) in cells.Select((c, k) => (c, k))) { Letters($"{id}:{k}", identity, c, cell + 1.2, place.Y, size, k == 0 ? lines : null); cell += widths[k + 1]; }
        }

        foreach (var scope in sheet.Children("Check")) { if (!stated.Add(scope.Name)) problems.Add($"drawing-name-repeated: {scope.Name} is stated twice."); Record(scope, Need(scope, "Text"), null, null, null); }
        foreach (var scope in sheet.Children("Callout"))
        {
            var view = views.FirstOrDefault(v => v.Plan.Name == scope.Word("View")); var at = Numbers(scope, "At", 3); var label = Numbers(scope, "Label", 2); var text = Need(scope, "Text");
            if (view.View is null || at is null || label is null) { problems.Add($"drawing-field-required: Callout {scope.Name} needs view, at and label."); continue; }
            var tip = Paper(view.View, new(at[0], at[1], at[2])); var place = new DrawingPoint2(tip.X + label[0], tip.Y + label[1]); var right = label[0] >= 0;
            var mine = text.Split('\n'); foreach (var (line, k) in mine.Select((l, k) => (l, k)))
                Letters($"callout:{scope.Name}:{k}", view.View.Identity, line, right ? place.X + 4 : place.X - 4 - Width(line, 2.6), place.Y + 3.9 * k, 2.6, k > 0 ? null : [new(tip, place, ArrowStart: true), new(place, new(place.X + (right ? 3 : -3), place.Y))]);
        }

        // ---- what holds for all of them --------------------------------------------------------------------------
        foreach (var twice in required.Where(r => r.Number is not null).GroupBy(r => r.Number).Where(g => g.Count() > 1)) problems.Add($"drawing-number-repeated: {string.Join(" and ", twice.Select(r => r.Name))} are both number {twice.Key}.");
        foreach (var (gage, rule) in gages.Where(g => required.Count(r => r.Gage == g.Key) > g.Value.Stations))
            problems.Add($"drawing-measure-stations: {string.Join(" and ", required.Where(r => r.Gage == gage).Select(r => r.Name))} each need {rule.Reading}, and the line has {rule.Stations}. Choose one, or buy a station and say so: Gage {gage} {{ stations: {required.Count(r => r.Gage == gage)} }}.");
        foreach (var lost in main.Pmi.Where(i => i.Kind is not ("Datum" or "Annotation") && !i.Reference && i.TolerancePlus is not null && !stated.Contains(i.AuthoredName ?? i.Name)))
            problems.Add($"drawing-requirement-not-drawn: The part's Pmi asks for {lost.AuthoredName ?? lost.Name}, and the drawing does not show it.");
        var bundles = sheet.Children("Bundle").Select(b => (b.Name, Records: Words(b, "Records"), Purpose: Need(b, "Purpose"))).ToArray();
        foreach (var unknown in bundles.SelectMany(b => b.Records.Where(r => required.All(q => q.Name != r)).Select(r => (b.Name, Record: r)))) problems.Add($"drawing-bundle-record-unknown: Bundle {unknown.Name} names {unknown.Record}, which is not a requirement here.");
        foreach (var r in required) if (bundles.Count(b => b.Records.Contains(r.Name)) != 1) problems.Add($"drawing-requirement-without-purpose: {r.Name} belongs in exactly one Bundle, whose purpose says what it is for.");

        var items = sheet.Children("Item").Select(i =>
        {
            var definition = Need(i, "Definition"); var quantity = main.Assembly?.Instances.Count(o => main.Assembly.DefinitionName(o.DefinitionIdentity) == definition) ?? 0;
            if (quantity == 0) problems.Add($"drawing-item-unknown: {i.Name}: the assembly has no {definition}.");
            return (IReadOnlyList<string>)[((int?)Number(i, "Number", ""))?.ToString(CultureInfo.InvariantCulture) ?? "-", Need(i, "PartNumber"), Need(i, "Text"), quantity.ToString(CultureInfo.InvariantCulture)];
        }).ToArray();
        var notes = sheet.Children("Note").Select(n => Need(n, "Text")).ToArray(); var notesAt = Numbers(sheet, "NotesAt", 3); var itemsAt = Numbers(sheet, "ItemsAt", 2);
        problems.AddRange(sheet.CompleteTree().Select(d => d.Code + ": " + d.Message));
        if (problems.Count > 0) return new(false, null, problems);

        // ---- sheets -----------------------------------------------------------------------------------------------
        var scheme = Zones(SheetWidth, SheetHeight);
        var column = notesAt is null ? new DrawingRect(296, 24, 112, 210) : new DrawingRect(notesAt[0], notesAt[1], notesAt[2], SheetBottom - notesAt[1]);
        var written = notes.SelectMany((t, i) => DrawingTitleBlockLayout.Wrap($"{i + 1}. {t}", column.Width, 2.8).Select((l, k) => (Text: k == 0 ? l : "   " + l, Id: $"note:{i + 1}:{k}"))).Prepend((Text: "SIZES IN mm. THIRD-ANGLE PROJECTION. DO NOT SCALE.", Id: "note:0:1")).Prepend((Text: "NOTES", Id: "note:0:0")).ToArray();
        if (written.Length * 4.1 > column.Height) throw new InvalidOperationException($"drawing-notes-overflow: The notes need {Model(written.Length * 4.1)} mm and have {Model(column.Height)} mm.");
        var located = written.Select((l, i) => new DrawingNoteIr(l.Id, l.Text, new(column.X, column.Y + 4.1 * i, column.Width, 4.1), new(1, ZoneAt(scheme, new(column.X, column.Y + 4.1 * i))))).ToArray();
        var tables = new List<DrawingTableIr>();
        if (items.Length > 0) { var list = Listing("PARTS", name, "PartDrawing items counted in the assembly", ["ITEM", "PART NUMBER", "DESCRIPTION", "QTY"], items); tables.Add(list with { Bounds = new(itemsAt?[0] ?? 12, itemsAt?[1] ?? 28, list.Bounds.Width, TableRow * (items.Length + 1)) }); }
        static string Stage(DrawingInspectionStage s) => s switch { DrawingInspectionStage.FirstArticle => "FIRST ARTICLE", DrawingInspectionStage.Every => "EVERY PART", _ => "SAMPLE" };
        var ordered = bundles.SelectMany(b => b.Records.Select(r => (Bundle: b, Need: required.First(q => q.Name == r)))).ToArray();
        var plan2 = Listing("INSPECTION PLAN", name, "PartDrawing requirements", ["NO.", "NAME", "MARK", "REQUIREMENT", "LOW", "HIGH", "METHOD", "STAGE", "WHERE AND HOW"],
            ordered.Select(o => (IReadOnlyList<string>)[o.Need.Number?.ToString(CultureInfo.InvariantCulture) ?? "-", o.Need.Name, o.Need.Critical ? "CRITICAL" : "-", o.Need.Text, o.Need.Low is null ? "-" : Fixed(o.Need.Low.Value, 2), o.Need.High is null ? "-" : Fixed(o.Need.High.Value, 2), gages[o.Need.Gage].Reading, Stage(o.Need.Stage), o.Need.Where.Length == 0 ? "-" : o.Need.Where.ToUpperInvariant()]).ToArray(), 190);
        var why = Listing("WHAT EACH GROUP IS FOR", name, "PartDrawing bundles", ["GROUP", "NO.", "PURPOSE"], bundles.Select(b => (IReadOnlyList<string>)[b.Name, string.Join(", ", b.Records.Select(r => required.First(q => q.Name == r).Number?.ToString(CultureInfo.InvariantCulture) ?? r)), b.Purpose]).ToArray(), 330);
        if (plan2.Bounds.Width > SheetRight - SheetLeft + .5) throw new InvalidOperationException("drawing-table-too-wide: Shorten a where: text; the inspection plan is wider than the sheet.");
        plan2 = plan2 with { Bounds = new(SheetLeft, 30, plan2.Bounds.Width, TableRow * (plan2.Rows.Count + 1)) };
        why = why with { Bounds = new(SheetLeft, plan2.Bounds.Bottom + 14, why.Bounds.Width, TableRow * (why.Rows.Count + 1)) };
        var used = required.Select(r => r.Gage).Distinct().Order().ToArray();
        var tools = Listing("TOOLS", name, "Shop values", ["METHOD", "SMALLEST TOTAL TOLERANCE IT CAN JUDGE"], used.Select(g => (IReadOnlyList<string>)[gages[g].Reading, gages[g].Finest > 0 ? Model(gages[g].Finest) + " mm" : gages[g].Value ? "READS A VALUE" : "PASS OR FAIL"]).ToArray());
        tools = tools with { Bounds = new(SheetLeft, why.Bounds.Bottom + 14, tools.Bounds.Width, TableRow * (tools.Rows.Count + 1)) };
        string[] planNotes = ["NUMBERS AND NAMES ARE THE SAME ON BOTH SHEETS. A NUMBER IS NEVER USED AGAIN FOR SOMETHING ELSE.", "LOW AND HIGH ARE THE LIMITS TO JUDGE A READING BY, IN mm."];
        var metadata = new DrawingMetadataIr(title, title, number, new DrawingSemanticVersionIr(1, 0, 0) { Text = revision }, material, number, "PartDrawing-v1", company, by, date, title)
        { Signoff = signoff ?? new(new(by, date), new(), new()) };
        DrawingPageIr Finish(DrawingPageIr page, int at, string scale, string[] text, IReadOnlyList<DrawingNoteIr> placed) => page with
        {
            PageNumber = at, ZoneScheme = scheme, Notes = text, LocatedNotes = placed,
            InformationBlock = DrawingTitleBlockLayout.Create(metadata, new Dictionary<string, string> { ["Product"] = title, ["Units"] = "mm", ["Scale"] = scale, ["Sheet"] = $"{at}/2", ["Status"] = status }, SheetWidth, SheetHeight, new(at, "D5")),
            Views = page.Views.Select(v => v with { Location = new(at, ZoneAt(scheme, v.GeometryBounds.Center)) }).ToArray(), Tables = page.Tables.Select(t => t with { Location = new(at, ZoneAt(scheme, t.Bounds.Center)) }).ToArray()
        };
        // A caption stands clear of everything drawn above its view.
        DrawingViewIr Titled(PartView plan, DrawingViewIr v) { var g = v.GeometryBounds; var below = lanes.GetValueOrDefault((plan.Name, "Below"), 0); return v with { Viewport = new(g.X, g.Bottom + Math.Max(below + 1, 3) + (views.Any(s => s.Plan.On == plan.Name && Math.Abs(v.Camera!.Right[s.Plan.CutAxis!.Value]) > .5) && below == 0 ? 8 : 0), Math.Max(g.Width, 40), 6) }; }
        var scales = views.Select(v => v.Plan.Scale).Distinct().ToArray();
        var pages = new[]
        {
            Finish(Sheet(views.Select(v => Titled(v.Plan, v.View)).ToArray(), ink, tables), 1, scales.Length == 1 ? DrawingScaleText.Ratio(scales[0]) : "SEE VIEWS", written.Select(w => w.Text).ToArray(), located),
            Finish(Sheet([], [], [plan2, why, tools]), 2, "-", planNotes, LocateNotes(planNotes, 2, scheme, DrawingTitleBlockLayout.NotesArea(SheetWidth, SheetHeight))),
        };
        var clashes = Clashes(pages[0]); if (clashes.Count > 0) return new(false, null, clashes);
        var drawing = new DrawingIr(name, metadata, new(title, null, "PartDrawing-v1", new Dictionary<string, string> { ["Source"] = path, ["SHA256"] = StableHash(source) }, StableHash(source)[..16], [], main.Assembly is null ? "FirmamentPart" : "Assembly"),
            LocateAnnotations(pages), Audit(pages), new(0, 0, 0, 0, 0), [], "Exact edges classified against the part's mesh. Every dimension was measured on the part where it is drawn.");
        var result = WriteArtifacts(drawing, Path.GetFullPath(output), main.Bodies.Count, items.Length);
        if (!result.IsSuccess) return result;
        // The same list for a spreadsheet, with room for readings.
        string Cell(string s) => s.IndexOfAny([',', '"', '\n']) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
        var csv = new StringBuilder("Drawing,Revision,No,Name,Group,Critical,Requirement,Low,High,Unit,Method,Stage,Where,Part 1,Part 2,Part 3,Part 4,Part 5\n");
        foreach (var (bundle, r) in ordered) csv.Append(string.Join(',', new[] { number, revision, r.Number?.ToString(CultureInfo.InvariantCulture) ?? "", r.Name, bundle.Name, r.Critical ? "yes" : "", r.Text, r.Low?.ToString("0.###", CultureInfo.InvariantCulture) ?? "", r.High?.ToString("0.###", CultureInfo.InvariantCulture) ?? "", r.Low is null ? "" : "mm", gages[r.Gage].Reading.ToLowerInvariant(), Stage(r.Stage).ToLowerInvariant(), r.Where, "", "", "", "", "" }.Select(Cell))).Append('\n');
        var csvPath = Path.Combine(Path.GetFullPath(output), name + ".inspection.csv"); File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(true));
        return result with { Artifacts = result.Artifacts! with { InspectionPath = csvPath } };
    }

    /// <summary>Letters over other letters, over a dimension's lines or over the part: the author has to move one.</summary>
    private static List<string> Clashes(DrawingPageIr page)
    {
        var result = new List<string>(); var letters = page.Annotations.Where(a => a.EngineeringDisplay.Trim().Length > 0).ToArray();
        static DrawingRect Shrink(DrawingRect r) => new(r.X + .2, r.Y + .5, Math.Max(.1, r.Width - .4), Math.Max(.1, r.Height - 1));
        var captions = page.Views.Select(v => (v.Identity, Box: new DrawingRect(v.Viewport.X, v.Viewport.Y + .8, 30, 3))).ToArray();
        for (var i = 0; i < letters.Length; i++)
        {
            var box = Shrink(letters[i].SelectedCandidate.Body);
            void Say(string what) => result.Add($"drawing-layout-clash: {letters[i].Identity} ({letters[i].EngineeringDisplay}) runs into {what}. Move one of them.");
            if (box.X < 9 || box.Right > SheetRight + 3 || box.Y < 17 || box.Bottom > SheetHeight - 13) Say("the edge of the sheet");
            if (box.Intersects(page.InformationBlock!.Bounds)) Say("the title block");
            foreach (var other in letters.Skip(i + 1)) if (box.Intersects(Shrink(other.SelectedCandidate.Body))) Say(other.Identity);
            foreach (var (id, caption) in captions) if (box.Intersects(caption)) Say("the caption of " + id);
            foreach (var note in page.LocatedNotes ?? []) if (box.Intersects(note.Bounds)) { Say("the notes"); break; }
            foreach (var table in page.Tables) if (box.Intersects(table.Bounds)) Say(table.Identity);
            if (page.Views.Any(v => DrawingAnnotationLayout.CollidesModel(box, v))) Say("the part");
            foreach (var line in page.Annotations.Where(a => a.Identity != letters[i].Identity && !(a.Identity.StartsWith(letters[i].Identity, StringComparison.Ordinal) || letters[i].Identity.StartsWith(a.Identity.Split(':') is [var k, var n, ..] ? k + ":" + n : a.Identity, StringComparison.Ordinal))))
                if (line.Strokes.Any(s => Crossed(s.Start, s.End, box))) { Say("a line of " + line.Identity); break; }
        }
        foreach (var (id, caption) in captions)
            if (page.Annotations.FirstOrDefault(a => a.Strokes.Any(s => Crossed(s.Start, s.End, caption))) is { } through) result.Add($"drawing-layout-clash: A line of {through.Identity} runs through the caption of {id}. Move one of them.");
        return result;

        static bool Crossed(DrawingPoint2 a, DrawingPoint2 b, DrawingRect r)
        {
            double low = 0, high = 1;
            foreach (var (from, by, min, max) in new[] { (a.X, b.X - a.X, r.X, r.Right), (a.Y, b.Y - a.Y, r.Y, r.Bottom) })
            {
                if (Math.Abs(by) < 1e-12) { if (from < min || from > max) return false; continue; }
                var (s, t) = ((min - from) / by, (max - from) / by); if (s > t) (s, t) = (t, s); low = Math.Max(low, s); high = Math.Min(high, t);
            }
            return low <= high;
        }
    }
}
