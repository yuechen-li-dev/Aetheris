using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static class SectionBoundaryAuthoring
{
    internal static bool IsSectionBoundary(DeclarationSyntax declaration) =>
        declaration.Type.Name.Text == "Panel" && Policy(declaration) == "Twisted"
        || declaration.Type.Name.Text == "Loft" && (Policy(declaration) is "Guided" or "Convex"
            || Policy(declaration) == "Hollow" && declaration.Body?.Statements.OfType<FieldSyntax>().Any(field =>
                FirmamentSyntaxFields.SameField(field.Name.Text, "From") || FirmamentSyntaxFields.SameField(field.Name.Text, "To")) == true
            || declaration.Body?.Statements.OfType<FieldSyntax>().Any(field => FirmamentSyntaxFields.SameField(field.Name.Text, "Twist")
                && field.Value is CallSyntax { Target: ReferenceSyntax { Name.Text: "AlongSpan" } }) == true);

    private static string? Policy(DeclarationSyntax declaration) =>
        declaration.Type.Arguments is [{ Name: null, Default: null } argument]
            ? FirmamentSyntaxValues.Reference(argument.Value) : null;

    private static readonly FirmamentAuthoringField[] ProfilesAndElevations =
    [
        new("RearProfile", "Profile", true, "Centered rectangular profile in XY."),
        new("FrontProfile", "Profile", true, "Centered front profile in XY."),
        new("From", "Length", true, "Rear section elevation."),
        new("To", "Length", true, "Front section elevation above the rear section."),
    ];

    internal static IReadOnlyList<FirmamentAuthoringField> AuthoringFields(DeclarationSyntax declaration) =>
        Policy(declaration) switch
        {
            "Convex" => ProfilesAndElevations,
            "Hollow" => [.. ProfilesAndElevations, new("Thickness", "Length", true, "Wall thickness normal to each planar side.")],
            "Guided" => [
                new("Rails", "Curve3[]", true, "Four exact corner rails in SW, SE, NE, NW order."),
                new("FrontPoint", "Point3", false, "A terminal point shared by all four rails."),
            ],
            "Twisted" => [
                new("Width", "Length", true, "Constant horizontal strip width."),
                new("Thickness", "Length", true, "Constant thickness measured in each horizontal section."),
                new("Height", "Length", true, "Elevation of the upper end."),
                AlongSpanTwist,
            ],
            _ => [.. ProfilesAndElevations, AlongSpanTwist],
        };

    private static readonly FirmamentAuthoringField AlongSpanTwist =
        new("Twist", "AlongSpan(Angle)", true, "Linear section rotation from zero to a signed angle of at most 360 degrees.");

    internal static FirmamentV2ParseResult Bind(string source, SyntaxParseResult syntax, DeclarationSyntax body,
        List<string> diagnostics)
    {
        diagnostics.AddRange(syntax.Diagnostics.Select(diagnostic => diagnostic.Code + ": " + diagnostic.Message));
        var policy = Policy(body);
        var curves = Array.Empty<FirmamentEquationCurve>();
        if (policy == "Guided")
        {
            var points = ConceptPointAuthoring.Expand(source, diagnostics);
            if (points is null) return Fail("The named spatial rails must bind before building the loft.");
            curves = points.Curves.ToArray();
            source = points.Source;
            syntax = FirmamentSyntaxParser.Parse(source);
            body = FirmamentV2Parser.MechanicalDeclarations(syntax.Document.Statements).First(IsSectionBoundary);
        }
        var model = syntax.Document.Statements.OfType<DeclarationSyntax>()
            .FirstOrDefault(root => root.Type.Name.Text == "Model" && root.Body?.Statements.Contains(body) == true);
        if (model?.Name is null || model.Modifiers.Count != 0 || model.Type.Arguments.Count != 0 || model.HasParameterList
            || model.Clauses.Count != 0 || model.Initializer is not null || model.Annotation is not null
            || model.ResultType is not null || model.Occurrence)
            return Fail("Use these section boundaries inside one ordinary Model.");
        if (syntax.Document.Statements.Any(statement => !ReferenceEquals(statement, model)))
            return Fail("This section boundary requires one Model.");
        var modelFields = new FirmamentSyntaxFields(model, diagnostics);
        if (modelFields.Word("Units") != "mm") return Fail("The Model must declare units: mm.");
        var construction = model.Body!.Statements.OfType<DeclarationSyntax>().ToArray();
        if (construction.Any(declaration => declaration != body && declaration.Type.Name.Text is not ("Profile" or "Rect2" or "Square2" or "Circle2")
                && !(policy == "Guided" && declaration.Type.Name.Text == "Struct" && declaration.Modifiers.Any(m => m.Name.Text == "Concept"))))
            return Fail("This Model supports one material body and its section profiles.");
        modelFields.Complete(construction.ToHashSet<StatementSyntax>());
        if (body.Name is null || body.Body is null || body.Modifiers.Count != 0 || body.HasParameterList || body.Clauses.Count != 0
            || body.Occurrence || body.ResultType is not null || body.Initializer is not null || body.Annotation is not null)
            return Fail("Use a named section boundary block.");

        var fields = new FirmamentSyntaxFields(body, diagnostics);
        if (policy == "Guided")
        {
            if (fields.Take("Rails") is not SequenceSyntax { Kind: SequenceKind.List, Items.Count: 4 } list)
                return Fail("Use rails: [SouthWest, SouthEast, NorthEast, NorthWest].");
            var rails = new List<(string Name, Point3D[] Controls)>();
            foreach (var item in list.Items)
            {
                var name = FirmamentSyntaxValues.Reference(item.Value);
                var curve = curves.FirstOrDefault(candidate => candidate.Name == name);
                if (name is null || item.Name is not null || item.Default is not null
                    || curve is not { ElementType: "Point3", Representation: "Exact", Closed: false, Start: 0, End: 1 }
                    || curve.Segments is not [var segment] || rails.Any(rail => rail.Name == name))
                    return Fail("Each rail must name a distinct open exact Curve3 on [0, 1].");
                var controls = segment.Controls.Select(control => new Point3D(control[0], control[1], control[2])).ToArray();
                if (controls is [var a, var b])
                    controls = [a, a + (b - a) / 3, b - (b - a) / 3, b];
                if (controls.Length != 4) return Fail("A rail must be a line or cubic Bézier.");
                rails.Add((name, controls));
            }
            Point3D? apex = null;
            if (fields.Take("FrontPoint") is { } point)
            {
                if (!FirmamentSyntaxValues.Vector(point, "mm", out var coordinates) || coordinates.Length != 3)
                    return Fail("Use a Point3 for the optional frontPoint.");
                apex = new Point3D(coordinates[0], coordinates[1], coordinates[2]);
            }
            var guided = SectionBoundaryLoft.Guided(body.Name.Text, rails, apex, out var guidedError);
            return Complete(guided, guidedError);
        }
        if (policy == "Hollow")
        {
            if (Rectangle(fields.Word("RearProfile")) is not { } bottom || Rectangle(fields.Word("FrontProfile")) is not { } top)
                return Fail("An open rectangular loft needs two centered, axis-aligned rectangular profiles in XY.");
            var tube = SectionBoundaryLoft.HollowRectangle(body.Name.Text, fields.Number("From", "mm"), fields.Number("To", "mm"),
                bottom, top, fields.Number("Thickness", "mm"), out var wallError);
            return Complete(tube, wallError);
        }
        if (policy == "Convex")
        {
            var rectangle = Rectangle(fields.Word("RearProfile"));
            var frontName = fields.Word("FrontProfile");
            var lowerElevation = fields.Number("From", "mm");
            var upperElevation = fields.Number("To", "mm");
            if (rectangle is not { } stock || frontName is null)
                return Fail("A convex loft needs a centered rectangular rear profile and a centered circular front profile.");
            var frontOutline = ProfileAuthoringParser.ResolveNamedProfile(source, frontName, out var errors);
            diagnostics.AddRange(errors);
            if (frontOutline is not { Draft: null, Loops: [{ IsOuter: true, Segments: [{ Geometry: LineArcFullCircle2D rim }] }] }
                || frontOutline.EffectiveConstructionPlane != ConstructionPlane.WorldXY
                || double.Hypot(rim.Center.X, rim.Center.Y) > 1e-9)
                return Fail("A convex loft needs a full centered circle in XY at the front.");
            var convex = SectionBoundaryLoft.Convex(body.Name.Text, lowerElevation, upperElevation, stock.X, stock.Y,
                rim.Radius, out var convexError);
            return Complete(convex, convexError);
        }
        var twist = fields.Take("Twist");
        if (twist is not CallSyntax { Target: ReferenceSyntax { Name.Text: "AlongSpan" }, Arguments: [{ Name: null, Default: null } angle] }
            || !FirmamentSyntaxValues.TryMeasure(angle.Value, "deg", out var degrees))
            return Fail("Use twist: AlongSpan(angle), with an angle in degrees.");

        (double X, double Y) rear;
        (double X, double Y) front;
        double from;
        double to;
        if (body.Type.Name.Text == "Panel")
        {
            rear = (fields.Number("Width", "mm") / 2, fields.Number("Thickness", "mm") / 2);
            front = rear;
            from = 0;
            to = fields.Number("Height", "mm");
        }
        else
        {
            if (body.Type.Arguments.Count != 0 || fields.Reference("Rule", "Ruled") != "Ruled")
                return Fail("An AlongSpan loft requires solid ruled construction.");
            var rearProfile = Rectangle(fields.Word("RearProfile"));
            var frontProfile = Rectangle(fields.Word("FrontProfile"));
            if (rearProfile is null || frontProfile is null)
                return Fail("An AlongSpan loft needs two centered, axis-aligned rectangular profiles in XY.");
            rear = rearProfile.Value;
            front = frontProfile.Value;
            from = fields.Number("From", "mm");
            to = fields.Number("To", "mm");
        }
        var plan = SectionBoundaryLoft.Twist(body.Name.Text, from, to, rear.X, rear.Y, front.X, front.Y,
            degrees * double.Pi / 180, out var error);
        return Complete(plan, error);

        FirmamentV2ParseResult Complete(BoundaryComposePlan? bound, string? detail)
        {
            fields.Complete();
            if (diagnostics.Any(FirmamentV2Parser.IsFatalDiagnosticCode))
                return Fail("Fix the section boundary fields.");
            if (bound is null) return Fail(detail!);
            return FirmamentV2ParseResult.Success(new(model.Name.Text, "mm", []), diagnostics.Append("firmament-v2-parse-succeeded").ToArray())
                with { ParserRoute = "UnifiedSectionBoundary", OwnsUnifiedAdmission = true, BoundSchema = FirmamentFrontendSchema.Mechanical,
                    BoundBoundaryComposition = bound, BoundSource = source };
        }

        (double X, double Y)? Rectangle(string? name)
        {
            if (name is null) return null;
            var profile = ProfileAuthoringParser.ResolveNamedProfile(source, name, out var errors);
            diagnostics.AddRange(errors);
            if (profile is not { Draft: null, Loops: [{ IsOuter: true, Segments.Count: 4 } loop] }
                || !loop.Segments.All(span => span.Geometry is LineArcLineSegment2D)
                || profile.EffectiveConstructionPlane != ConstructionPlane.WorldXY
                || !ResolvedProfile2DValidator.Validate(profile).IsValid) return null;
            var corners = loop.Segments.Select(span => ((LineArcLineSegment2D)span.Geometry).Start).ToArray();
            var hx = corners.Max(corner => double.Abs(corner.X));
            var hy = corners.Max(corner => double.Abs(corner.Y));
            return corners.All(corner => double.Abs(double.Abs(corner.X) - hx) <= 1e-9
                    && double.Abs(double.Abs(corner.Y) - hy) <= 1e-9)
                && corners.Select(corner => (double.Sign(corner.X), double.Sign(corner.Y))).Distinct().Count() == 4
                ? (hx, hy) : null;
        }

        FirmamentV2ParseResult Fail(string message) =>
            FirmamentV2ParseResult.Failure(diagnostics.Append("firmament-section-boundary-invalid: " + message).ToArray(),
                FirmamentV2ParseDisposition.RecognizedInvalid)
                with { ParserRoute = "UnifiedSectionBoundary", OwnsUnifiedAdmission = true, SyntaxDiagnostics = syntax.Diagnostics };
    }
}
