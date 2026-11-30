using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public static partial class FirmamentV2Parser
{
    private static bool IsSphericalPocket(DeclarationSyntax declaration) => declaration.Type.Name.Text == "Pocket"
        && declaration.Type.Arguments.Count > 0 && PositionalReference(declaration.Type.Arguments[0]) == "Spherical";

    private static FirmamentV2ParseResult BindSphericalPocket(DeclarationSyntax model, DeclarationSyntax pocket,
        string source, List<string> diagnostics, IReadOnlyList<FirmamentV2BoundLet> values)
    {
        var located = new List<FirmamentV2ValidationDiagnostic>();
        void Error(string detail, string message, FirmamentV2SourceSpan span)
        {
            var code = "firmament-compose-boundary-" + detail;
            diagnostics.Add(code);
            located.Add(new(code, "fatal", message) { SourceSpan = span, Stage = "Capability" });
        }
        FirmamentV2ParseResult Failure() => CanonicalFailure(diagnostics, CanonicalDocumentMalformed) with { SyntaxDiagnostics = located };

        var modelFields = new FirmamentSyntaxFields(model, diagnostics);
        var units = modelFields.Reference("Units");
        if (units != "mm" && !(units is null && model.Type.Name.Text == "Struct")) diagnostics.Add(CanonicalUnitsInvalid);
        var members = model.Body!.Statements.OfType<DeclarationSyntax>().ToArray();
        modelFields.Complete(members.ToHashSet<StatementSyntax>());
        var material = members.Where(member => member.Type.Name.Text != "Static").ToArray();
        var stock = material.FirstOrDefault(member => member.Type.Name.Text == "Box");
        var modify = material.FirstOrDefault(member => member.Type.Name.Text == "Modify");
        if (material.Length != 2 || stock is not { Name: { } stockName, Body: not null, Type.Arguments.Count: 0, Modifiers.Count: 0 }
            || modify is null || modify.Name?.Text != stockName.Text || modify.Type.Arguments.Count != 0
            || modify.Modifiers.Count != 0 || modify.Body?.Statements is not [var feature] || feature != pocket)
        {
            Error("pocket-host", "Use one size-based Box and one Pocket<Spherical> inside Modify targeting that box.", pocket.Span);
            return Failure();
        }
        if (pocket.Name is null || pocket.Body is null || pocket.Type.Arguments.Count != 1 || pocket.Modifiers.Count != 0)
        {
            Error("pocket-declaration", "Use a named Pocket<Spherical> block.", pocket.Span);
            return Failure();
        }
        if (values.Any(value => value.Tolerance is not null))
            Error("tolerance-unsupported", "Pocket<Spherical> takes nominal dimensions without typed tolerances.", pocket.Span);
        new FirmamentSyntaxFields(modify, diagnostics).Complete(new HashSet<StatementSyntax> { pocket });
        var stockFields = new FirmamentSyntaxFields(stock, diagnostics);
        var box = BindMechanicalPrimitive(stockFields, diagnostics) as FirmamentV2BoxRecord;
        stockFields.Complete();

        var fields = new FirmamentSyntaxFields(pocket, diagnostics, "mm");
        if (fields.Reference("On") != stockName.Text + ".Top")
            Error("pocket-support", $"Use on: {stockName.Text}.Top for a spherical pocket.", pocket.Span);
        if (!fields.Vector("At", "mm", out var at) || at.Length != 2)
            Error("pocket-point", "Use at: [x, y] in the top face's centered XY frame.", pocket.Span);
        var radius = fields.Number("Radius", "mm");
        var depth = fields.Number("Depth", "mm");
        fields.Complete();
        if (box is null || diagnostics.Any(IsFatalDiagnosticCode)) return Failure();

        var bounds = new BoundaryBox(new(-box.Size[0] / 2d, -box.Size[1] / 2d, 0d),
            new(box.Size[0] / 2d, box.Size[1] / 2d, box.Size[2]));
        if (!BoundaryBox.IsValid(bounds.Min, bounds.Max))
        {
            Error("box-invalid", "Use finite stock extents above linear tolerance.", stock.Span);
            return Failure();
        }
        var bound = BoundaryComposePlanner.PlanSphericalPocket(stockName.Text, bounds, pocket.Name.Text, at[0], at[1], radius, depth);
        if (!bound.IsSuccess)
        {
            foreach (var diagnostic in bound.Diagnostics)
                Error(diagnostic.Source ?? "pocket-invalid", diagnostic.Message, pocket.Span);
            return Failure();
        }
        var document = new FirmamentV2Document(model.Name!.Text, "mm",
            [new(stockName.Text, "Box", box, SourceSpan: stock.Span, AuthoredFields: stockFields.AuthoredFields)]);
        return FirmamentV2ParseResult.Success(document, diagnostics.Append("firmament-v2-parse-succeeded").ToArray())
            with { BoundBoundaryComposition = bound.Value, BoundSource = source };
    }

    private static bool IsBoundaryComposition(DeclarationSyntax compose) => compose.Type.Name.Text == "Compose"
        && compose.Body?.Statements.Any(statement => statement is DeclarationSyntax { Type.Name.Text: "Face" }
            || statement is FieldSyntax field && FirmamentSyntaxFields.SameField(field.Name.Text, "Region")) == true;

    private static FirmamentV2ParseResult BindBoundaryComposition(DeclarationSyntax model, DeclarationSyntax compose,
        string source, List<string> diagnostics, IReadOnlyList<FirmamentV2BoundLet> values)
    {
        var located = new List<FirmamentV2ValidationDiagnostic>();
        void Error(string detail, string message, FirmamentV2SourceSpan span)
        {
            var code = "firmament-compose-boundary-" + detail;
            diagnostics.Add(code);
            located.Add(new(code, "fatal", message) { SourceSpan = span, Stage = "Capability" });
        }
        FirmamentV2ParseResult Failure() => CanonicalFailure(diagnostics, CanonicalDocumentMalformed) with { SyntaxDiagnostics = located };

        var modelFields = new FirmamentSyntaxFields(model, diagnostics);
        var units = modelFields.Reference("Units");
        if (units != "mm" && !(units is null && model.Type.Name.Text == "Struct")) diagnostics.Add(CanonicalUnitsInvalid);
        var modelMembers = model.Body!.Statements.OfType<DeclarationSyntax>().ToArray();
        modelFields.Complete(modelMembers.ToHashSet<StatementSyntax>());
        if (values.Any(value => value.Tolerance is not null))
            Error("tolerance-unsupported", "Boundary Compose takes nominal dimensions without typed tolerances.", compose.Span);

        var spheres = new Dictionary<string, BoundarySphere>(StringComparer.Ordinal);
        var boxes = new Dictionary<string, BoundaryBox>(StringComparer.Ordinal);
        var planes = new Dictionary<string, BoundaryPlane>(StringComparer.Ordinal);
        var axes = new Dictionary<string, (Point3D Origin, Direction3D Direction)>(StringComparer.Ordinal);
        var cylinders = new Dictionary<string, BoundaryCylinder>(StringComparer.Ordinal);
        var cylinderGuides = new List<(string Key, string Layout, string Axis, double Radius, double From, double To, FirmamentV2SourceSpan Span)>();
        var rims = new List<(string Name, string Layout, string First, string Second, bool CurveSet, FirmamentV2SourceSpan Span)>();
        var layoutNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layout in modelMembers.Where(member => member != compose))
        {
            if (layout.Type.Name.Text == "Static") continue; // Consumed by BindStaticValues.
            if (layout is not { Type.Name.Text: "Struct", Name: { } layoutName, Body: { } layoutBody }
                || layout.Modifiers is not [{ Name.Text: "Concept" }])
            {
                Error("model-member-unsupported", "Use Concept Struct geometry and a single face-based Compose.", layout.Span);
                continue;
            }
            if (!layoutNames.Add(layoutName.Text))
            {
                Error("layout-duplicate", $"Construction layout '{layoutName.Text}' is already declared.", layout.Span);
                continue;
            }
            var guides = layoutBody.Statements.OfType<DeclarationSyntax>().ToArray();
            new FirmamentSyntaxFields(layout, diagnostics).Complete(guides.ToHashSet<StatementSyntax>());
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var guide in guides)
            {
                if (!Named(guide, names)) continue;
                var key = layoutName.Text + "." + guide.Name!.Text;
                var fields = new FirmamentSyntaxFields(guide, diagnostics, "mm");
                switch (guide.Type.Name.Text)
                {
                    case "Sphere":
                        var center = Point(fields, "Center");
                        var radius = fields.Number("Radius", "mm");
                        if (center is { } point && radius > BoundaryComposePlanner.LinearTolerance && double.IsFinite(radius))
                            spheres.Add(key, new(point, radius));
                        else Error("sphere-invalid", "Give the sphere a finite center and positive radius above linear tolerance.", guide.Span);
                        break;
                    case "Box":
                        var min = Point(fields, "Min");
                        var max = Point(fields, "Max");
                        if (min is { } lower && max is { } upper && BoundaryBox.IsValid(lower, upper))
                            boxes.Add(key, new(lower, upper));
                        else Error("box-invalid", "Give the box finite min and max corners with positive extents above linear tolerance.", guide.Span);
                        break;
                    case "Plane":
                    case "Axis":
                        var origin = Point(fields, "Origin");
                        var isPlane = guide.Type.Name.Text == "Plane";
                        var vectorField = isPlane ? "Normal" : "Direction";
                        if (origin is not { } anchor || !fields.Vector(vectorField, "", out var vector)
                            || vector is not [var x, var y, var z] || !Direction3D.TryCreate(new Vector3D(x, y, z), out var direction))
                            Error("support-invalid", $"Give {guide.Type.Name.Text} a finite origin and a nonzero {vectorField.ToLowerInvariant()}.", guide.Span);
                        else if (isPlane) planes.Add(key, new(anchor, direction));
                        else axes.Add(key, (anchor, direction));
                        break;
                    case "Cylinder":
                        var axis = fields.Reference("Axis");
                        var bore = fields.Number("Radius", "mm");
                        var from = fields.Number("From", "mm");
                        var to = fields.Number("To", "mm");
                        if (axis is not null && double.IsFinite(bore) && bore > BoundaryComposePlanner.LinearTolerance
                            && (double.IsNaN(from) && double.IsNaN(to) || double.IsFinite(to - from) && to - from > BoundaryComposePlanner.LinearTolerance))
                            cylinderGuides.Add((key, layoutName.Text, axis, bore, from, to, guide.Span));
                        else Error("cylinder-invalid", "Give the cylinder an axis and positive radius. A finite cylinder also needs increasing from and to stations.", guide.Span);
                        break;
                    case "Circle3":
                    case "CurveSet3":
                        if (fields.Take("Intersection") is SequenceSyntax { Kind: SequenceKind.List, Items: [var first, var second] }
                            && PositionalReference(first) is { } firstName && PositionalReference(second) is { } secondName)
                            rims.Add((key, layoutName.Text, firstName, secondName, guide.Type.Name.Text == "CurveSet3", guide.Span));
                        else Error("intersection-invalid", "Use intersection: [supportA, supportB] to derive the shared trim.", guide.Span);
                        break;
                    default:
                        Error("guide-unsupported", "Boundary Compose admits Sphere, Box, Plane, Axis, Cylinder, Circle3 and CurveSet3 guides.", guide.Span);
                        break;
                }
                fields.Complete();
            }
        }
        foreach (var guide in cylinderGuides)
        {
            if (axes.TryGetValue(guide.Layout + "." + guide.Axis, out var axis) || axes.TryGetValue(guide.Axis, out axis))
                cylinders.Add(guide.Key, new(axis.Origin, axis.Direction, guide.Radius, guide.From, guide.To));
            else Error("axis-unresolved", $"Cylinder axis '{guide.Axis}' must name an Axis guide.", guide.Span);
        }

        var faces = new List<BoundaryFaceRequest>();
        var faceNames = new HashSet<string>(StringComparer.Ordinal);
        var members = compose.Body?.Statements.OfType<DeclarationSyntax>().ToArray() ?? [];
        var composeFields = new FirmamentSyntaxFields(compose, diagnostics);
        var selection = composeFields.Take("Region");
        composeFields.Complete(members.ToHashSet<StatementSyntax>());
        if (!Named(compose, new(StringComparer.Ordinal))) return Failure();
        if (selection is not null)
        {
            if (members.Length != 0 || rims.Count != 0)
            {
                Error("region-mixed", "A region derives its own trim and faces. Use region by itself or use an explicit intersection and Face declarations.", selection.Span);
                return Failure();
            }
            if (selection is not CallSyntax { Target: ReferenceSyntax function, Arguments: [var left, var right] }
                || function.Name.Text is not ("AllOf" or "AnyOf")
                || PositionalReference(left) is not { } first || PositionalReference(right) is not { } second || first == second)
            {
                Error("region-invalid", "Use region: AllOf(A, B) or AnyOf(A, B) with two distinct Concept volume guides.", selection.Span);
                return Failure();
            }
            var cylinderPair = cylinders.ContainsKey(first) && cylinders.ContainsKey(second);
            if (!cylinderPair && !(spheres.ContainsKey(first) && spheres.ContainsKey(second)))
            {
                Error("region-support-unsupported", "A region currently takes two named Concept spheres or two named Concept cylinders.", selection.Span);
                return Failure();
            }

            var trim = compose.Name!.Text + ".Junction";
            var keep = function.Name.Text == "AllOf" ? BoundaryKeep.Inside : BoundaryKeep.Outside;
            var supportA = cylinderPair ? first + ".Wall" : first;
            var supportB = cylinderPair ? second + ".Wall" : second;
            faces.Add(new(cylinderPair ? "WallA" : "FaceA", supportA, trim, keep, second, false));
            faces.Add(new(cylinderPair ? "WallB" : "FaceB", supportB, trim, keep, first, false));
            if (cylinderPair && keep == BoundaryKeep.Outside)
            {
                faces.Add(new("AStart", first + ".Start", null, BoundaryKeep.Whole, null, false));
                faces.Add(new("AEnd", first + ".End", null, BoundaryKeep.Whole, null, false));
                faces.Add(new("BStart", second + ".Start", null, BoundaryKeep.Whole, null, false));
                faces.Add(new("BEnd", second + ".End", null, BoundaryKeep.Whole, null, false));
            }
            rims.Add((trim, "", supportA, supportB, cylinderPair, selection.Span));
        }
        foreach (var member in members)
        {
            if (member.Type.Name.Text != "Face")
            {
                Error("operation-unsupported", "A face-based Compose contains Face declarations.", member.Span);
                continue;
            }
            if (!Named(member, faceNames)) continue;
            var fields = new FirmamentSyntaxFields(member, diagnostics);
            var trace = fields.Reference("Trace");
            var trim = fields.Reference("Trim");
            var orientation = fields.Reference("Orientation");
            var keep = fields.Take("Keep");
            var region = BoundaryKeep.Whole;
            string? operand = null;
            if (keep is not null)
            {
                region = keep is CallSyntax { Target: ReferenceSyntax function, Arguments: [var argument] }
                    && (operand = PositionalReference(argument)) is not null
                    ? function.Name.Text switch
                    {
                        "Inside" => BoundaryKeep.Inside,
                        "Outside" => BoundaryKeep.Outside,
                        "Below" => BoundaryKeep.Below,
                        "Above" => BoundaryKeep.Above,
                        _ => BoundaryKeep.Whole
                    } : BoundaryKeep.Whole;
                if (region == BoundaryKeep.Whole)
                    Error("keep-invalid", "Use keep: Inside or Outside a solid guide, or Above or Below a plane.", keep.Span);
            }
            if (trace is null || orientation is not (null or "Reverse"))
                Error("face-invalid", "Give every Face a trace reference. The optional orientation field admits Reverse.", member.Span);
            else faces.Add(new(member.Name!.Text, trace, trim, region, operand, orientation == "Reverse"));
            fields.Complete();
        }
        if (rims.Count != 1)
            Error("rim-count", "This Compose requires one shared intersection declaration.", compose.Span);
        if (diagnostics.Any(IsFatalDiagnosticCode)) return Failure();

        var rim = rims.Single();
        if (faces.Any(face => face.Trim is not null && face.Trim != rim.Name))
        {
            Error("trim-unresolved", $"Trim faces with the shared intersection '{rim.Name}'.", compose.Span);
            return Failure();
        }
        var name = compose.Name!.Text;
        var bound = BoundaryComposePlanner.Plan(name, faces, rim.Name, Qualify(rim.First), Qualify(rim.Second), spheres, boxes,
            planes, cylinders, rim.CurveSet);
        if (!bound.IsSuccess)
        {
            foreach (var diagnostic in bound.Diagnostics)
                Error(diagnostic.Source ?? "invalid", diagnostic.Message, diagnostic.Source == "intersection-invalid" ? rim.Span : compose.Span);
            return Failure();
        }
        var document = new FirmamentV2Document(model.Name!.Text, "mm",
            [new(name, "Compose", new FirmamentV2AdvancedMaterialRecord("Compose"))],
            Composes: [new(name, faces.Select(face => face.Name).ToArray(), compose.Span)]);
        return FirmamentV2ParseResult.Success(document, diagnostics.Append("firmament-v2-parse-succeeded").ToArray())
            with { BoundBoundaryComposition = bound.Value, BoundSource = source };

        string Qualify(string support)
        {
            var local = rim.Layout + "." + support;
            return spheres.ContainsKey(local) || planes.ContainsKey(local)
                || local.EndsWith(".Top", StringComparison.Ordinal) && boxes.ContainsKey(local[..^4])
                || local.EndsWith(".Wall", StringComparison.Ordinal) && cylinders.ContainsKey(local[..^5])
                ? local : support;
        }

        bool Named(DeclarationSyntax declaration, HashSet<string> names)
        {
            if (declaration.Name is { } id && declaration.Body is not null && declaration.Type.Arguments.Count == 0
                && declaration.Modifiers.Count == 0 && names.Add(id.Text)) return true;
            Error("declaration-invalid", $"Use a uniquely named {declaration.Type.Name.Text} block.", declaration.Span);
            return false;
        }
    }

    private static string? PositionalReference(ArgumentSyntax argument) =>
        argument is { Name: null, Default: null } ? FirmamentSyntaxValues.Reference(argument.Value) : null;

    private static Point3D? Point(FirmamentSyntaxFields fields, string name) =>
        fields.Vector(name, "mm", out var values) && values is [var x, var y, var z] && values.All(double.IsFinite)
            ? new(x, y, z) : null;
}
