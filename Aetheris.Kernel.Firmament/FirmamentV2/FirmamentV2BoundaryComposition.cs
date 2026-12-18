using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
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
        var sphereStock = material.FirstOrDefault(member => member.Type.Name.Text == "Sphere");
        if (sphereStock is not null)
        {
            var modifySphere = material.FirstOrDefault(member => member.Type.Name.Text == "Modify");
            if (material.Length != 2 || sphereStock is not { Name: { } sphereName, Body: not null, Type.Arguments.Count: 0, Modifiers.Count: 0 }
                || modifySphere?.Name?.Text != sphereName.Text || modifySphere is not { Body: not null, Type.Arguments.Count: 0, Modifiers.Count: 0 }
                || modifySphere.Body.Statements.Any(statement => statement is not DeclarationSyntax declaration || !IsSphericalPocket(declaration)))
            {
                Error("dimple-host", "Use a Sphere and one Modify containing the spherical pockets on that sphere.", pocket.Span);
                return Failure();
            }
            if (values.Any(value => value.Tolerance is not null))
                Error("tolerance-unsupported", "Pocket<Spherical> takes nominal dimensions without typed tolerances.", pocket.Span);
            var sphereFields = new FirmamentSyntaxFields(sphereStock, diagnostics);
            var sphere = BindMechanicalPrimitive(sphereFields, diagnostics) as FirmamentV2SphereRecord;
            sphereFields.Complete();
            var dimples = new List<BoundaryDimple>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cut in modifySphere.Body.Statements.OfType<DeclarationSyntax>())
            {
                if (!IsSphericalPocket(cut) || cut is not { Name: { } cutName, Body: not null, Type.Arguments.Count: 1, Modifiers.Count: 0 })
                {
                    Error("dimple-declaration", "Use named Pocket<Spherical> declarations.", cut.Span);
                    continue;
                }
                var cutFields = new FirmamentSyntaxFields(cut, diagnostics, "mm");
                cutFields.Take("PatternIdentity");
                var center = Point(cutFields, "Center");
                var cutRadius = cutFields.Number("Radius", "mm");
                cutFields.Complete();
                if (center is not { } site || !names.Add(cutName.Text))
                    Error("dimple-location", "Each pocket needs a unique name and a Point3 cutter center.", cut.Span);
                else dimples.Add(new(cutName.Text, site, cutRadius));
            }
            if (sphere is null || diagnostics.Any(IsFatalDiagnosticCode)) return Failure();
            var dimplePlan = BoundaryComposePlanner.PlanSphereDimples(sphereName.Text, new(Point3D.Origin, sphere.Radius), dimples);
            if (!dimplePlan.IsSuccess)
            {
                foreach (var diagnostic in dimplePlan.Diagnostics)
                    Error(diagnostic.Source ?? "dimple-invalid", diagnostic.Message, pocket.Span);
                return Failure();
            }
            var authored = new FirmamentV2Document(model.Name!.Text, "mm",
                [new(sphereName.Text, "Sphere", sphere, SourceSpan: sphereStock.Span, AuthoredFields: sphereFields.AuthoredFields)]);
            return FirmamentV2ParseResult.Success(authored, diagnostics.Append("firmament-v2-parse-succeeded").ToArray())
                with { BoundBoundaryComposition = dimplePlan.Value, BoundSource = source };
        }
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

    internal static bool IsBoundaryComposition(DeclarationSyntax compose) => compose.Type.Name.Text == "Compose"
        && compose.Body?.Statements.Any(statement => statement is DeclarationSyntax { Type.Name.Text: "Face" or "Raster" or "Dome" or "RoundBox" or "Bore" }
            || statement is FieldSyntax field && FirmamentSyntaxFields.SameField(field.Name.Text, "Region")) == true;

    private static FirmamentV2ParseResult BindBoundaryComposition(DeclarationSyntax model, DeclarationSyntax compose,
        string source, List<string> diagnostics, IReadOnlyList<FirmamentV2BoundLet> values, FirmamentCompileTimeValues? compileTime)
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

        var modifies = modelMembers.Where(member => member.Type.Name.Text == "Modify").ToArray();
        BoundaryBoreChamfer? chamfer = null;
        BoundaryJunctionRound? round = null;
        FirmamentV2SourceSpan? requestedFinishSpan = null;
        if (modifies.Length != 0)
        {
            if (modifies is not [{ Type.Arguments.Count: 0, Modifiers.Count: 0 } modify] || modify.Name?.Text != compose.Name?.Text
                || modify.Body?.Statements is not [DeclarationSyntax { Type.Name.Text: "EdgeFinish", Name: { } finishName, Body: not null, Modifiers.Count: 0 } finish])
            {
                Error("chamfer-modify-unsupported", "Use one named EdgeFinish on an admitted boundary composition.", modifies[0].Span);
                return Failure();
            }

            var fields = new FirmamentSyntaxFields(finish, diagnostics);
            var kind = MechanicalFinishKind(fields, diagnostics);
            if (kind == "Fillet")
            {
                var where = fields.Take("Where");
                var radius = fields.Number("Radius", "mm");
                fields.Complete();
                if (where is JunctionSyntax { Left.Role: false, Right.Role: false } junction
                    && junction.Left.Name.Text != junction.Right.Name.Text && double.IsFinite(radius) && radius > 0d)
                    round = new(finishName.Text, junction.Left.Name.Text, junction.Right.Name.Text, radius);
                else Error("junction-round-invalid", "Select the two guides with where: Ball meets Post and give a positive radius.", finish.Span);
            }
            else
            {
                var face = fields.Reference("Face");
                var target = fields.Reference("Target");
                var distance = fields.Number("Distance", "mm");
                var side = fields.Take("SideDistance");
                double? sideDistance = FirmamentSyntaxValues.TryMeasure(side, "mm", out var setback) ? setback : null;
                fields.Complete();
                if (kind != "Chamfer" || face != "Bore" && face != compose.Name?.Text + ".Bore" || target != "BothBoundaries"
                    || !(distance > 0d) || !double.IsFinite(distance)
                    || side is not null && !(sideDistance is > 0d && double.IsFinite(sideDistance.Value)))
                    Error("chamfer-rule-invalid", "Use face: Bore, target: BothBoundaries, a positive distance and an optional positive sideDistance. Build axial finishes from their final supports in Compose.", finish.Span);
                chamfer = new(finishName.Text, distance, sideDistance ?? distance);
            }
            if (diagnostics.Any(IsFatalDiagnosticCode)) return Failure();
            requestedFinishSpan = finish.Span;
        }

        var roundBoxBore = compose.Body?.Statements.OfType<DeclarationSyntax>()
            .Any(member => member.Type.Name.Text == "Bore") == true;
        var earlyFields = new FirmamentSyntaxFields(compose, []);
        var hornGuide = earlyFields.Reference("Unsafe") == "Pinched" ? earlyFields.Reference("Region") : null;
        var spheres = new Dictionary<string, BoundarySphere>(StringComparer.Ordinal);
        var spherePatterns = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var boxes = new Dictionary<string, BoundaryBox>(StringComparer.Ordinal);
        var planes = new Dictionary<string, BoundaryPlane>(StringComparer.Ordinal);
        var axes = new Dictionary<string, (Point3D Origin, Direction3D Direction)>(StringComparer.Ordinal);
        var cylinders = new Dictionary<string, BoundaryCylinder>(StringComparer.Ordinal);
        var ovalGuides = new Dictionary<string, BoundaryOvalPrism>(StringComparer.Ordinal);
        var spheroids = new Dictionary<string, (double Equator, double Pole)>(StringComparer.Ordinal);
        var screws = new Dictionary<string, BoundaryScrewTube>(StringComparer.Ordinal);
        var cones = new Dictionary<string, BoundaryCone>(StringComparer.Ordinal);
        var frustums = new Dictionary<string, BoundaryFrustum>(StringComparer.Ordinal);
        var seamAngles = new Dictionary<string, double>(StringComparer.Ordinal);
        var tori = new Dictionary<string, BoundaryTorus>(StringComparer.Ordinal);
        var paraboloids = new Dictionary<string, BoundaryParaboloid>(StringComparer.Ordinal);
        var hyperboloids = new Dictionary<string, BoundaryHyperboloid>(StringComparer.Ordinal);
        var axialGuides = new List<(string Key, string Layout, string Axis, double Radius, double From, double To, bool IsCone, FirmamentV2SourceSpan Span)>();
        var screwGuides = new List<(string Key, string Layout, string Axis, Vector3D Reference, double Radius, double SectionRadius,
            double Pitch, double Turns, FirmamentV2SourceSpan Span)>();
        var frustumGuides = new List<(string Key, string Layout, string Axis, double Bottom, double Top, double From, double To, FirmamentV2SourceSpan Span)>();
        var torusGuides = new List<(string Key, string Layout, string Axis, double MajorRadius, double MinorRadius, FirmamentV2SourceSpan Span)>();
        var paraboloidGuides = new List<(string Key, string Layout, string Axis, double FocalLength, double Height, FirmamentV2SourceSpan Span)>();
        var hyperboloidGuides = new List<(string Key, string Layout, string Axis, double Axial, double Radial, double Height, FirmamentV2SourceSpan Span)>();
        var rims = new List<(string Name, string Layout, string First, string Second, bool CurveSet, FirmamentV2SourceSpan Span)>();
        var layoutNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layout in modelMembers.Where(member => member != compose && member.Type.Name.Text != "Modify"))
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
            var localGuideNames = guides.Select(guide => guide.Name?.Text).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var guide in guides)
            {
                if (!Named(guide, names)) continue;
                var key = layoutName.Text + "." + guide.Name!.Text;
                var fields = new FirmamentSyntaxFields(guide, diagnostics, "mm",
                    compileTime is null ? null : expression => compileTime.NominalExpression(expression, localGuideNames));
                if (guide.Type.Name.Text is "Sphere" or "Cylinder" or "Cone" or "Frustum"
                    && fields.Take("Seam") is { } seam)
                {
                    if (FirmamentSyntaxValues.TryMeasure(seam, "rad", out var angle) && double.IsFinite(angle))
                        seamAngles.Add(key, angle);
                    else if (FirmamentSyntaxValues.TryMeasure(seam, "deg", out var degrees) && double.IsFinite(degrees))
                        seamAngles.Add(key, degrees * (double.Pi / 180d));
                    else Error("seam-angle-invalid", "Give the Concept seam a finite angle.", seam.Span);
                }
                switch (guide.Type.Name.Text)
                {
                    case "Sphere":
                        var patternIdentity = fields.Reference("PatternIdentity");
                        if (patternIdentity?.IndexOf('.') is > 0 and var separator)
                        {
                            var patternKey = layoutName.Text + "." + patternIdentity[..separator];
                            if (!spherePatterns.TryGetValue(patternKey, out var sites)) spherePatterns.Add(patternKey, sites = []);
                            sites.Add(key);
                        }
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
                    case "Ellipsoid":
                        if (fields.Vector("Radii", "mm", out var axesLengths) && axesLengths is [var equator, var secondAxis, var pole]
                            && equator == secondAxis && equator > 0 && pole > 0 && double.IsFinite(equator + pole))
                            spheroids.Add(key, (equator, pole));
                        else Error("offset-spheroid", "Use three positive radii with equal X and Y radii for a spheroid about Z.", guide.Span);
                        break;
                    case "EllipticCylinder":
                        var basePoint = Point(fields, "Origin");
                        var length = fields.Number("Height", "mm");
                        if (basePoint is { } foot && fields.Vector("Radii", "mm", out var radii)
                            && radii is [var ovalX, var ovalY] && ovalX > 0 && ovalY > 0 && length > 0)
                            ovalGuides.Add(key, new(foot, ovalX, ovalY, length));
                        else Error("elliptic-cylinder-invalid", "Give a base origin, two positive radii and a positive height along Z.", guide.Span);
                        break;
                    case "Cylinder":
                    case "Cone":
                        var axis = fields.Reference("Axis");
                        var guideRadius = fields.Number("Radius", "mm");
                        var from = fields.Number("From", "mm");
                        var to = fields.Number("To", "mm");
                        var isCone = guide.Type.Name.Text == "Cone";
                        var hasSpan = double.IsFinite(to - from) && to - from > BoundaryComposePlanner.LinearTolerance;
                        if (axis is not null && double.IsFinite(guideRadius) && guideRadius > BoundaryComposePlanner.LinearTolerance
                            && (hasSpan || !isCone && double.IsNaN(from) && double.IsNaN(to)))
                            axialGuides.Add((key, layoutName.Text, axis, guideRadius, from, to, isCone, guide.Span));
                        else if (isCone)
                            Error("cone-invalid", "Give the cone an axis, positive base radius and increasing from (apex) and to (base) stations.", guide.Span);
                        else Error("cylinder-invalid", "Give the cylinder an axis and positive radius. A finite cylinder also needs increasing from and to stations.", guide.Span);
                        break;
                    case "Frustum":
                        var frustumAxis = fields.Reference("Axis");
                        var bottomRadius = fields.Number("BottomRadius", "mm");
                        var topRadius = fields.Number("TopRadius", "mm");
                        var fromStation = fields.Number("From", "mm");
                        var toStation = fields.Number("To", "mm");
                        if (frustumAxis is not null && double.IsFinite(bottomRadius + topRadius + toStation - fromStation)
                            && bottomRadius > BoundaryComposePlanner.LinearTolerance && topRadius > BoundaryComposePlanner.LinearTolerance
                            && toStation - fromStation > BoundaryComposePlanner.LinearTolerance)
                            frustumGuides.Add((key, layoutName.Text, frustumAxis, bottomRadius, topRadius, fromStation, toStation, guide.Span));
                        else Error("frustum-invalid", "Give the frustum an axis, two positive radii and increasing from and to stations.", guide.Span);
                        break;
                    case "Coil":
                        var screwAxis = fields.Reference("Axis");
                        var sectionPlane = fields.Word("SectionPlane");
                        var screwRadius = fields.Number("Radius", "mm");
                        var sectionRadius = fields.Number("SectionRadius", "mm");
                        var pitch = fields.Number("Pitch", "mm");
                        var turns = fields.Number("Turns", "");
                        if (screwAxis is not null && sectionPlane == "Radial" && fields.Vector("Reference", "", out var radial)
                            && radial is [var rx, var ry, var rz] && double.IsFinite(screwRadius + sectionRadius + pitch + turns)
                            && sectionRadius > BoundaryComposePlanner.LinearTolerance && screwRadius > sectionRadius
                            && double.Abs(pitch) > 2d * sectionRadius && turns is > 0d and <= 8d)
                            screwGuides.Add((key, layoutName.Text, screwAxis, new(rx, ry, rz), screwRadius, sectionRadius, pitch, turns, guide.Span));
                        else Error("coil-guide-invalid", "Use sectionPlane: Radial, a winding axis, radial Reference, valid tube radii, pitch exceeding the section diameter, and up to eight turns.", guide.Span);
                        break;
                    case "Torus":
                        var torusAxis = fields.Reference("Axis");
                        var major = fields.Number("MajorRadius", "mm");
                        var minor = fields.Number("MinorRadius", "mm");
                        if (torusAxis is not null && double.IsFinite(major + minor)
                            && minor > BoundaryComposePlanner.LinearTolerance
                            && ((roundBoxBore ? major : major - minor) > BoundaryComposePlanner.LinearTolerance
                                || key == hornGuide && major == minor))
                            torusGuides.Add((key, layoutName.Text, torusAxis, major, minor, guide.Span));
                        else Error("torus-invalid", roundBoxBore ? "Give the lip an axis and two positive radii."
                            : "Give the ring torus an axis and radii satisfying majorRadius > minorRadius > 0.", guide.Span);
                        break;
                    case "Paraboloid":
                        var paraboloidAxis = fields.Reference("Axis");
                        var focalLength = fields.Number("FocalLength", "mm");
                        var height = fields.Number("Height", "mm");
                        if (paraboloidAxis is not null && focalLength > 0d && double.IsFinite(focalLength)
                            && height > BoundaryComposePlanner.LinearTolerance && double.IsFinite(height))
                            paraboloidGuides.Add((key, layoutName.Text, paraboloidAxis, focalLength, height, guide.Span));
                        else Error("paraboloid-invalid", "Give the paraboloid an axis, a finite positive focalLength, and a finite cap height above linear tolerance.", guide.Span);
                        break;
                    case "Hyperboloid":
                        var hyperboloidAxis = fields.Reference("Axis");
                        var axialSemiAxis = fields.Number("AxialSemiAxis", "mm");
                        var radialSemiAxis = fields.Number("RadialSemiAxis", "mm");
                        var capHeight = fields.Number("Height", "mm");
                        if (hyperboloidAxis is not null && axialSemiAxis > 0d && radialSemiAxis > 0d
                            && capHeight > BoundaryComposePlanner.LinearTolerance && double.IsFinite(axialSemiAxis + radialSemiAxis + capHeight))
                            hyperboloidGuides.Add((key, layoutName.Text, hyperboloidAxis, axialSemiAxis, radialSemiAxis, capHeight, guide.Span));
                        else Error("hyperboloid-invalid", "Give the hyperboloid an axis, positive semiaxes and a finite height above its pole.", guide.Span);
                        break;
                    case "Circle3":
                    case "CurveSet3":
                        if (fields.Take("Intersection") is SequenceSyntax { Kind: SequenceKind.List, Items: [var first, var second] }
                            && PositionalReference(first) is { } firstName && PositionalReference(second) is { } secondName)
                            rims.Add((key, layoutName.Text, firstName, secondName, guide.Type.Name.Text == "CurveSet3", guide.Span));
                        else Error("intersection-invalid", "Use intersection: [supportA, supportB] to derive the shared trim.", guide.Span);
                        break;
                    default:
                        Error("guide-unsupported", "Boundary Compose admits Sphere, Ellipsoid, Box, Plane, Axis, Cylinder, EllipticCylinder, Cone, Frustum, Torus, Paraboloid, Hyperboloid, Coil, Circle3 and CurveSet3 guides.", guide.Span);
                        break;
                }
                fields.Complete();
            }
        }
        foreach (var guide in axialGuides)
        {
            if (!axes.TryGetValue(guide.Layout + "." + guide.Axis, out var axis) && !axes.TryGetValue(guide.Axis, out axis))
            {
                Error("axis-unresolved", $"{(guide.IsCone ? "Cone" : "Cylinder")} axis '{guide.Axis}' must name an Axis guide.", guide.Span);
                continue;
            }
            if (guide.IsCone)
                cones.Add(guide.Key, new(axis.Origin + axis.Direction.ToVector() * guide.From,
                    axis.Direction, guide.Radius, guide.To - guide.From));
            else
                cylinders.Add(guide.Key, new(axis.Origin, axis.Direction, guide.Radius, guide.From, guide.To));
        }
        foreach (var guide in torusGuides)
        {
            if (axes.TryGetValue(guide.Layout + "." + guide.Axis, out var axis) || axes.TryGetValue(guide.Axis, out axis))
                tori.Add(guide.Key, new(axis.Origin, axis.Direction, guide.MajorRadius, guide.MinorRadius));
            else Error("axis-unresolved", $"Torus axis '{guide.Axis}' must name an Axis guide.", guide.Span);
        }
        foreach (var guide in screwGuides)
        {
            if (!axes.TryGetValue(guide.Layout + "." + guide.Axis, out var axis) && !axes.TryGetValue(guide.Axis, out axis))
            {
                Error("axis-unresolved", $"Coil axis '{guide.Axis}' must name an Axis guide.", guide.Span);
                continue;
            }
            var direction = axis.Direction.ToVector();
            if (!Direction3D.TryCreate(guide.Reference - direction * guide.Reference.Dot(direction), out var radial))
            {
                Error("coil-guide-reference-invalid", "The radial Reference must have a component perpendicular to the winding axis.", guide.Span);
                continue;
            }
            screws.Add(guide.Key, new(axis.Origin, axis.Direction, radial, guide.Radius, guide.SectionRadius, guide.Pitch, guide.Turns));
        }
        foreach (var guide in frustumGuides)
        {
            if (axes.TryGetValue(guide.Layout + "." + guide.Axis, out var axis) || axes.TryGetValue(guide.Axis, out axis))
                frustums.Add(guide.Key, new(axis.Origin, axis.Direction, guide.Bottom, guide.Top, guide.From, guide.To));
            else Error("axis-unresolved", $"Frustum axis '{guide.Axis}' must name an Axis guide.", guide.Span);
        }
        foreach (var guide in paraboloidGuides)
        {
            if (!axes.TryGetValue(guide.Layout + "." + guide.Axis, out var axis) && !axes.TryGetValue(guide.Axis, out axis))
            {
                Error("axis-unresolved", $"Paraboloid axis '{guide.Axis}' must name an Axis guide.", guide.Span);
                continue;
            }
            var paraboloid = new BoundaryParaboloid(axis.Origin, axis.Direction, guide.FocalLength, guide.Height);
            if (BoundaryComposePlanner.HasParaboloidPatch(paraboloid, guide.Height)) paraboloids.Add(guide.Key, paraboloid);
            else Error("paraboloid-invalid", "The paraboloid's cap must leave a finite rim above linear tolerance.", guide.Span);
        }
        foreach (var guide in hyperboloidGuides)
        {
            if (axes.TryGetValue(guide.Layout + "." + guide.Axis, out var axis) || axes.TryGetValue(guide.Axis, out axis))
                hyperboloids.Add(guide.Key, new(axis.Origin, axis.Direction, guide.Axial, guide.Radial, guide.Height));
            else Error("axis-unresolved", $"Hyperboloid axis '{guide.Axis}' must name an Axis guide.", guide.Span);
        }

        var faces = new List<BoundaryFaceRequest>();
        var faceNames = new HashSet<string>(StringComparer.Ordinal);
        var members = compose.Body?.Statements.OfType<DeclarationSyntax>().ToArray() ?? [];
        var composeFields = new FirmamentSyntaxFields(compose, diagnostics);
        var selection = composeFields.Take("Region");
        var unsafeMode = composeFields.Reference("Unsafe");
        var axialTrace = composeFields.Reference("Axis");
        composeFields.Complete(members.ToHashSet<StatementSyntax>());
        if (!Named(compose, new(StringComparer.Ordinal))) return Failure();
        if (seamAngles.Count != 0 && axialTrace is null)
        {
            Error("seam-route-unsupported", "Use an ordered axial Face trace to preserve Concept seam angles.", compose.Span);
            return Failure();
        }
        if (roundBoxBore || members.Any(member => member.Type.Name.Text == "RoundBox"))
        {
            if (members is not [
                    DeclarationSyntax { Type.Name.Text: "RoundBox", Type.Arguments.Count: 0, Name: { } stockName, Body: not null, Modifiers.Count: 0 } stock,
                    DeclarationSyntax { Type.Name.Text: "Bore", Type.Arguments: [var boreKind], Name: { } boreName, Body: not null, Modifiers.Count: 0 } bore]
                || PositionalReference(boreKind) != "Toroidal" || selection is not null || unsafeMode is not null
                || axialTrace is not null || modifies.Length != 0 || rims.Count != 0)
            {
                Error("round-box-bore-declaration", "Compose one named RoundBox followed by one Bore<Toroidal>.", compose.Span);
                return Failure();
            }

            var stockFields = new FirmamentSyntaxFields(stock, diagnostics, "mm",
                compileTime is null ? null : expression => compileTime.NominalExpression(expression));
            var core = stockFields.Reference("Core");
            var radius = stockFields.Number("Radius", "mm");
            stockFields.Complete();
            var boreFields = new FirmamentSyntaxFields(bore, diagnostics);
            var top = boreFields.Reference("On");
            var lip = boreFields.Reference("Lip");
            var floor = boreFields.Reference("Floor");
            var to = boreFields.Reference("To");
            boreFields.Complete();
            BoundaryPlane? plane = floor is not null && planes.TryGetValue(floor, out var support) ? support : null;
            if (core is null || !boxes.TryGetValue(core, out var box) || !(radius > 0d) || !double.IsFinite(radius)
                || top != stockName.Text + ".Top" || lip is null || !tori.TryGetValue(lip, out var torus)
                || !(to is null && plane?.Normal.ToVector() == new Vector3D(0, 0, 1)
                    || floor is null && to == stockName.Text + ".Bottom"))
            {
                Error("round-box-bore-support", "Select the RoundBox top and give the bore a Torus lip and either an upward Plane floor or the stock Bottom as its destination.", bore.Span);
                return Failure();
            }
            var plan = new BoundaryComposePlan(compose.Name!.Text, [])
            {
                RoundBoxBore = new(stockName.Text, boreName.Text, box, radius, torus, plane),
                PathFinishes = [("RoundBox", stockName.Text), ("Bore", boreName.Text)],
            };
            return diagnostics.Any(IsFatalDiagnosticCode) ? Failure() : Finish(KernelResult<BoundaryComposePlan>.Success(plan),
                bore.Span, bore.Span, [stockName.Text, boreName.Text]);
        }
        if (members.Any(member => member.Type.Name.Text == "Dome"))
        {
            if (members is not [DeclarationSyntax { Type.Name.Text: "Dome", Name: { } domeName, Body: not null,
                Type.Arguments: [var kind], Modifiers.Count: 0 } dome] || PositionalReference(kind) != "BallEnd"
                || selection is not null || unsafeMode is not null || axialTrace is not null || modifies.Length != 0 || rims.Count != 0)
            {
                Error("dome-declaration", "Use a single named Dome<BallEnd> in Compose.", compose.Span);
                return Failure();
            }
            var fields = new FirmamentSyntaxFields(dome, diagnostics, "mm",
                compileTime is null ? null : expression => compileTime.NominalExpression(expression));
            var radius = fields.Number("Radius", "mm");
            var ball = fields.Number("CutterRadius", "mm");
            var passes = fields.Number("Meridians", "");
            var first = fields.Number("From", "deg") * double.Pi / 180d;
            var last = fields.Number("To", "deg") * double.Pi / 180d;
            var polar = fields.Number("PolarPasses", "");
            var seatMembers = dome.Body!.Statements.OfType<DeclarationSyntax>().ToArray();
            fields.Complete(seatMembers.ToHashSet<StatementSyntax>());
            if (passes != double.Truncate(passes) || polar != double.Truncate(polar)
                || passes is < 4 or > 360 || polar is < 1 or > 90)
            {
                Error("dome-passes", "Use 4 to 360 meridian passes and 1 to 90 polar passes.", dome.Span);
                return Failure();
            }
            DomeSpotDrill? spotDrill = null;
            if (seatMembers.Length != 0)
            {
                if (seatMembers is not [DeclarationSyntax { Type.Name.Text: "SpotDrill" } seat] || !Named(seat, new(StringComparer.Ordinal)))
                {
                    Error("dome-spot-drill-declaration", "Use one named SpotDrill pattern within Dome<BallEnd>.", dome.Span);
                    return Failure();
                }
                var drill = new FirmamentSyntaxFields(seat, diagnostics, "mm",
                    compileTime is null ? null : expression => compileTime.NominalExpression(expression));
                var count = drill.Number("Count", "");
                var latitude = drill.Number("Latitude", "deg");
                var phase = drill.Number("Phase", "deg");
                var seatRadius = drill.Number("SeatRadius", "mm");
                var seatStation = drill.Number("SeatStation", "mm");
                var drillRadius = drill.Number("DrillRadius", "mm");
                var tipStation = drill.Number("TipStation", "mm");
                var pointAngle = drill.Number("PointAngle", "deg");
                drill.Complete();
                if (count != double.Truncate(count) || count is < 1 or > 360
                    || !new[] { latitude, phase, seatRadius, seatStation, drillRadius, tipStation, pointAngle }.All(double.IsFinite))
                {
                    Error("dome-spot-drill-fields", "Give finite seat and drill dimensions, angles, and an integral pattern count.", seat.Span);
                    return Failure();
                }
                spotDrill = new(seat.Name!.Text, (int)count, latitude * double.Pi / 180d, phase * double.Pi / 180d,
                    seatRadius, seatStation, drillRadius, tipStation, pointAngle * double.Pi / 360d);
            }
            return diagnostics.Any(IsFatalDiagnosticCode) ? Failure() : Finish(
                BoundaryComposePlanner.PlanBallEndDome(compose.Name!.Text, domeName.Text, radius, ball, (int)passes, first, last, (int)polar, spotDrill),
                dome.Span, dome.Span, [domeName.Text]);
        }
        if (members.Any(member => member.Type.Name.Text == "Raster"))
        {
            if (members is not [DeclarationSyntax { Type.Name.Text: "Raster", Name: { } rasterName, Body: not null,
                Type.Arguments: [var kind], Modifiers.Count: 0 } raster] || PositionalReference(kind) != "BallEnd"
                || selection is not null || unsafeMode is not null || axialTrace is not null || modifies.Length != 0 || rims.Count != 0)
            {
                Error("raster-declaration", "Use a single named Raster<BallEnd> in Compose with one Concept Box stock.", compose.Span);
                return Failure();
            }
            var fields = new FirmamentSyntaxFields(raster, diagnostics, "mm",
                compileTime is null ? null : expression => compileTime.NominalExpression(expression, RasterCoordinates));
            var stockName = fields.Reference("Stock");
            var radius = fields.Number("Radius", "mm");
            var hasPasses = TryRasterCoordinates(fields.Take("Passes"), out var passes);
            var path = fields.Take("Path");
            var height = fields.Take("Height");
            fields.Complete();
            if (stockName is null || !boxes.TryGetValue(stockName, out var stock) || !hasPasses)
            {
                Error("raster-inputs", "Give a Concept Box stock, Y pass coordinates, and a path of tool-tip stations.", raster.Span);
                return Failure();
            }
            if (height is not null)
            {
                if (diagnostics.Any(IsFatalDiagnosticCode)) return Failure();
                if (!TryRasterCoordinates(path, out var xs)
                    || !TryRasterHeights(height, passes, xs, out var heights))
                {
                    Error("raster-height", "With height, use X coordinates in path and a length expression in x and y for the tool-tip height.", height.Span);
                    return Failure();
                }
                return Finish(BoundaryComposePlanner.PlanRasterEnvelope(compose.Name!.Text, rasterName.Text, stockName,
                    stock, radius, passes, xs, heights), raster.Span, raster.Span, [rasterName.Text]);
            }
            if (path is not SequenceSyntax { Kind: SequenceKind.List } stations)
            {
                Error("raster-path", "Give a path of [x, z] tool-tip stations or use X stations with height.", raster.Span);
                return Failure();
            }
            var tips = new List<RasterTip>();
            foreach (var station in stations.Items)
            {
                if (station.Name is not null || station.Default is not null
                    || !FirmamentSyntaxValues.Vector(station.Value, "mm", out var coordinates, "mm")
                    || coordinates is not [var x, var z])
                {
                    Error("raster-path", "Each path station must be an [x, z] pair of tool-tip coordinates.", station.Value.Span);
                    return Failure();
                }
                tips.Add(new(x, z));
            }
            return diagnostics.Any(IsFatalDiagnosticCode) ? Failure() : Finish(
                BoundaryComposePlanner.PlanBallEndRaster(compose.Name!.Text, rasterName.Text, stockName, stock, radius, passes, tips),
                raster.Span, raster.Span, [rasterName.Text]);
        }
        if (axialTrace is not null)
        {
            if (selection is not null || unsafeMode is not null || chamfer is not null || rims.Count != 0
                || !axes.TryGetValue(axialTrace, out var frame))
            {
                Error("axial-trace-invalid", "Select a named Concept Axis and ordered Face traces for an axial boundary.", compose.Span);
                return Failure();
            }
            var traced = BindAxialTrace(compose.Name!.Text, frame, members, cylinders, cones, frustums, spheres, planes,
                seamAngles, round, diagnostics);
            return diagnostics.Any(IsFatalDiagnosticCode) ? Failure() : Finish(traced, requestedFinishSpan ?? compose.Span, compose.Span);
        }
        if (unsafeMode is not null && (unsafeMode != "Pinched" || selection is null))
        {
            Error("topology-invalid", "Use unsafe: Pinched only with a supported pinched volume region.", compose.Span);
            return Failure();
        }
        if (selection is not null)
        {
            if (members.Length != 0 || rims.Count != 0)
            {
                Error("region-mixed", "A region derives its own trim and faces. Use region by itself or use an explicit intersection and Face declarations.", selection.Span);
                return Failure();
            }
            if (unsafeMode == "Pinched" && hornGuide is not null && tori.TryGetValue(hornGuide, out var horn)
                && horn.MajorRadius == horn.MinorRadius && modifies.Length == 0 && !diagnostics.Any(IsFatalDiagnosticCode))
                return FinishRegion(() => BoundaryComposePlanner.PlanHornTorus(compose.Name!.Text, hornGuide, horn));
            if (chamfer is not null && requestedFinishSpan is { } finishSpan)
            {
                if (diagnostics.Any(IsFatalDiagnosticCode)) return Failure();
                var finished = unsafeMode is null
                    ? BindOverhangingPostChamfer(compose.Name!.Text, selection, chamfer, cylinders, boxes)
                    : null;
                if (finished is not null) return Finish(finished, finishSpan, selection.Span);
                Error("chamfer-region-unsupported", "The bore finish requires a supported overhanging post region. Build axial finishes from their final supports in Compose.", finishSpan);
                return Failure();
            }
            if (round is not null && requestedFinishSpan is { } roundSpan)
            {
                var finished = unsafeMode is null
                    ? BindSpherePostRound(compose.Name!.Text, selection, round, spheres, cylinders)
                    : null;
                if (finished is not null) return Finish(finished, roundSpan, selection.Span);
                Error("junction-round-unsupported", "The junction must identify the sphere and finite post in the same axial AnyOf region.", roundSpan);
                return Failure();
            }
            if (unsafeMode is null && modifies.Length == 0 && selection is CallSyntax { Target: ReferenceSyntax { Name.Text: "Offset" },
                    Arguments: [{ Name: null, Default: null, Value: var sourceRegion }, { Name: null, Default: null, Value: var shift }] })
            {
                if (!FirmamentSyntaxValues.TryMeasure(compileTime?.NominalExpression(shift) ?? shift, "mm", out var distance)
                    || !double.IsFinite(distance) || Math.Abs(distance) <= BoundaryComposePlanner.LinearTolerance)
                {
                    Error("offset-distance", "Offset requires a finite nonzero signed length.", shift.Span);
                    return Failure();
                }
                if (FirmamentSyntaxValues.Reference(sourceRegion) is { } boxGuide && boxes.TryGetValue(boxGuide, out var plainBox))
                    return FinishRegion(() => KernelResult<BoundaryComposePlan>.Success(new(compose.Name!.Text, [])
                        { ParallelBox = (boxGuide, plainBox, distance) }));
                if (FirmamentSyntaxValues.Reference(sourceRegion) is { } oval && ovalGuides.TryGetValue(oval, out var prism))
                    return FinishRegion(() => BoundaryComposePlanner.PlanOvalOffset(compose.Name!.Text, oval, prism, null, distance));
                if (FirmamentSyntaxValues.Reference(sourceRegion) is { } ellipsoid && spheroids.TryGetValue(ellipsoid, out var radii))
                    return FinishRegion(() => BoundaryComposePlanner.PlanSpheroidOffset(compose.Name!.Text, ellipsoid,
                        radii.Equator, radii.Pole, distance, null));
                if (sourceRegion is CallSyntax { Target: ReferenceSyntax { Name.Text: "Except" }, Arguments: [var block, var voidGuide] }
                    && PositionalReference(block) is { } boxKey && boxes.TryGetValue(boxKey, out var boxStock)
                    && PositionalReference(voidGuide) is { } voidKey && spheroids.TryGetValue(voidKey, out var cavityRadii))
                    return FinishRegion(() => BoundaryComposePlanner.PlanSpheroidOffset(compose.Name!.Text, voidKey,
                        cavityRadii.Equator, cavityRadii.Pole, distance, boxStock));
                if (sourceRegion is CallSyntax { Target: ReferenceSyntax { Name.Text: "Below" }, Arguments: [var blank, var capPlane] }
                    && PositionalReference(blank) is { } shaft && cylinders.TryGetValue(shaft, out var stockCylinder)
                    && PositionalReference(capPlane) is { } clipName && planes.TryGetValue(clipName, out var cutPlane)
                    && stockCylinder.IsFinite && stockCylinder.Axis.Z == 1d)
                    return FinishRegion(() => BoundaryComposePlanner.PlanOvalOffset(compose.Name!.Text, shaft,
                        new(stockCylinder.Origin + stockCylinder.Axis.ToVector() * stockCylinder.From, stockCylinder.Radius,
                            stockCylinder.Radius, stockCylinder.To - stockCylinder.From), cutPlane, distance));
                Error("offset-guide", "Use a box, an EllipticCylinder, a plane-clipped finite Z cylinder, a spheroid or a box with a spheroidal cavity.", sourceRegion.Span);
                return Failure();
            }
            if (unsafeMode is null && !diagnostics.Any(IsFatalDiagnosticCode)
                && BindToroidalBore(compose.Name!.Text, selection, boxes, tori) is { } toroidalBore)
                return Finish(toroidalBore, selection.Span, selection.Span);
            if (unsafeMode is null && !diagnostics.Any(IsFatalDiagnosticCode)
                && BindAxialStack(compose.Name!.Text, selection, cylinders, cones, frustums, spheres, planes) is { } stack)
                return Finish(stack, selection.Span, selection.Span);
            var clip = selection as AliasSyntax;
            if (unsafeMode is null && selection is CallSyntax { Target: ReferenceSyntax { Name.Text: "Except" }, Arguments: [var disk,
                    { Name: null, Default: null, Value: CallSyntax { Target: ReferenceSyntax { Name.Text: "AnyOf" }, Arguments.Count: 3 } tools }] }
                && PositionalReference(disk) is { } diskKey && cylinders.TryGetValue(diskKey, out var undercutStock))
            {
                var names = tools.Arguments.Select(PositionalReference).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
                if (names.Length == 3 && !names.Contains(diskKey, StringComparer.Ordinal)
                    && names.Where(frustums.ContainsKey).ToArray() is [var transition]
                    && names.Where(cylinders.ContainsKey).OrderByDescending(key => cylinders[key].Origin.Z + cylinders[key].To).ToArray()
                        is [var recess, var drill])
                    return FinishRegion(() => BoundaryComposePlanner.PlanCounterboreUndercut(compose.Name!.Text,
                        diskKey, undercutStock, recess, cylinders[recess], drill, cylinders[drill], transition, frustums[transition]));
            }
            if (unsafeMode is null && clip is null && selection is CallSyntax clusterSelection)
            {
                var region = clusterSelection;
                BoundaryPlane? section = null;
                if (clusterSelection is { Target: ReferenceSyntax { Name.Text: "Above" or "Below" } side,
                    Arguments: [{ Name: null, Default: null, Value: CallSyntax nested }, var planeArgument] }
                    && PositionalReference(planeArgument) is { } planeName && planes.TryGetValue(planeName, out var plane))
                {
                    region = nested;
                    section = side.Name.Text == "Above" ? plane : plane with { Normal = Direction3D.Create(-plane.Normal.ToVector()) };
                    if (nested is { Target: ReferenceSyntax { Name.Text: "Except" }, Arguments: [var stockArg, var voidArg] }
                        && PositionalReference(stockArg) is { } outerKey && spheres.TryGetValue(outerKey, out var outside)
                        && PositionalReference(voidArg) is { } innerKey && spheres.TryGetValue(innerKey, out var inside))
                        return FinishRegion(() => BoundaryComposePlanner.PlanClippedSphericalVoid(compose.Name!.Text,
                            outerKey, outside, innerKey, inside, planeName, section.Value));
                }
                if (region.Target is ReferenceSyntax { Name.Text: "AnyOf" or "AllOf" } operation)
                {
                    var references = region.Arguments.Select(PositionalReference).ToArray();
                    var pattern = references is [var reference] && reference is not null && !spheres.ContainsKey(reference)
                        ? spherePatterns.GetValueOrDefault(reference) : null;
                    var names = pattern?.ToArray() ?? references;
                    if (names.Length >= 3 && names.All(key => key is not null && spheres.ContainsKey(key))
                        && names.Distinct(StringComparer.Ordinal).Count() == names.Length)
                    {
                        var guides = names.Select(key => (Name: key!, Sphere: spheres[key!])).ToArray();
                        if (operation.Name.Text == "AnyOf")
                            return FinishRegion(() => BoundaryComposePlanner.PlanSphereCluster(compose.Name!.Text, guides, section));
                        if (section is null && pattern is null && guides.Length == 4)
                            return FinishRegion(() => BoundaryComposePlanner.PlanReuleauxTetrahedron(compose.Name!.Text, guides));
                    }
                }
            }
            if (unsafeMode is null && (clip?.Value ?? selection) is CallSyntax halfRegion
                && TryHalfRegion(halfRegion, out var stockName, out var flatPlane, out var above)
                && frustums.TryGetValue(stockName, out var frustum) && planes.TryGetValue(flatPlane, out var frustumClipPlane))
                return Finish(BoundaryComposePlanner.PlanFrustumSideFlat(compose.Name!.Text, stockName, frustum,
                    flatPlane, frustumClipPlane, above, clip?.Name.Text ?? "Flat"), selection.Span, selection.Span);
            if (unsafeMode is null && selection is CallSyntax { Target: ReferenceSyntax { Name.Text: "AnyOf" }, Arguments.Count: 3 } corner)
            {
                var names = corner.Arguments.Select(PositionalReference).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
                if (names.Length == 3 && names.Where(spheres.ContainsKey).ToArray() is [var ballName]
                    && names.Where(cylinders.ContainsKey).ToArray() is [var firstRun, var secondRun])
                    return FinishRegion(() => BoundaryComposePlanner.PlanRoundedCorner(compose.Name!.Text, ballName, spheres[ballName],
                        firstRun, cylinders[firstRun], secondRun, cylinders[secondRun]));
            }
            if (unsafeMode is null && selection is CallSyntax { Target: ReferenceSyntax { Name.Text: "AnyOf" },
                    Arguments: [{ Name: null, Default: null, Value: CallSyntax halfA }, { Name: null, Default: null, Value: CallSyntax halfB }] }
                && TryHalfRegion(halfA, out var supportAName, out var planeAName)
                && TryHalfRegion(halfB, out var supportBName, out var planeBName))
            {
                if (supportAName == supportBName && planes.TryGetValue(planeAName, out var planeA)
                    && planes.TryGetValue(planeBName, out var planeB))
                {
                    if (spheres.TryGetValue(supportAName, out var ball))
                        return FinishRegion(() => BoundaryComposePlanner.PlanOverlappingHalfSphere(compose.Name!.Text, supportAName, ball,
                            planeAName, planeA, planeBName, planeB));
                    if (tori.TryGetValue(supportAName, out var ring))
                        return FinishRegion(() => BoundaryComposePlanner.PlanOverlappingHalfTorus(compose.Name!.Text, supportAName, ring,
                            planeAName, planeA, planeBName, planeB));
                }
                Error("half-region-support-unsupported", "Use two Above regions of the same Concept sphere or ring torus, each with a named plane.", selection.Span);
                return Failure();
            }
            if (selection is not CallSyntax { Target: ReferenceSyntax function, Arguments: [var left, var right] }
                || function.Name.Text is not ("AllOf" or "AnyOf" or "Except")
                || PositionalReference(left) is not { } first || PositionalReference(right) is not { } second || first == second)
            {
                Error("region-invalid", "Use AllOf(A, B), AnyOf(A, B), or the supported Except(Stock, Tool) pair with distinct Concept volume guides.", selection.Span);
                return Failure();
            }
            if (unsafeMode == "Pinched")
            {
                if (function.Name.Text == "AllOf")
                {
                    if (tori.TryGetValue(first, out var ring) && planes.TryGetValue(second, out var split))
                        return FinishRegion(() => BoundaryComposePlanner.PlanVillarceau(compose.Name!.Text, first, ring, second, split));
                    if (tori.TryGetValue(second, out ring) && planes.TryGetValue(first, out split))
                        return FinishRegion(() => BoundaryComposePlanner.PlanVillarceau(compose.Name!.Text, second, ring, first, split));
                }
                if (function.Name.Text == "Except")
                {
                    if (cones.TryGetValue(first, out var outer) && cones.TryGetValue(second, out var inner))
                        return FinishRegion(() => BoundaryComposePlanner.PlanPinchedConeShell(compose.Name!.Text, first, outer, second, inner));
                    if (spheres.TryGetValue(first, out var hollowBall) && cylinders.TryGetValue(second, out var bore))
                        return FinishRegion(() => BoundaryComposePlanner.PlanViviani(compose.Name!.Text, first, hollowBall, second, bore, VivianiOperation.Cut));
                }
                Error("pinched-region-unsupported", "This volume region does not have a supported pinched construction.", selection.Span);
                return Failure();
            }
            if (function.Name.Text == "Except")
            {
                if (boxes.TryGetValue(first, out var outerBox) && boxes.TryGetValue(second, out var voidBox))
                    return FinishRegion(() => BoundaryComposePlanner.PlanBoxVoid(compose.Name!.Text, first, outerBox, second, voidBox));
                if (cylinders.TryGetValue(first, out var stock) && spheres.TryGetValue(second, out var cutter))
                    return FinishRegion(() => BoundaryComposePlanner.PlanKnifeEdgeDish(compose.Name!.Text, first, stock, second, cutter));
                if (spheres.TryGetValue(first, out var sphereStock) && spheres.TryGetValue(second, out var voidSphere))
                    return FinishRegion(() => BoundaryComposePlanner.PlanSphericalVoid(compose.Name!.Text, first, sphereStock, second, voidSphere));
                if (cones.ContainsKey(first) && cones.ContainsKey(second)
                    || spheres.TryGetValue(first, out var ball) && cylinders.TryGetValue(second, out var cylinder)
                        && BoundaryComposePlanner.IsVivianiPair(ball, cylinder))
                {
                    Error("pinched-opt-in-required", "Use unsafe: Pinched to opt into a pinched boundary for a benchmark.", selection.Span);
                    return Failure();
                }
                Error("region-support-unsupported", "Except supports nested boxes, nested spheres or a finite cylinder with a spherical dish cutter.", selection.Span);
                return Failure();
            }
            if (function.Name.Text == "AnyOf")
            {
                if (screws.TryGetValue(first, out var coil) && cylinders.TryGetValue(second, out var rod))
                    return FinishRegion(() => BoundaryComposePlanner.PlanScrewTubeWithRod(compose.Name!.Text, first, coil, second, rod));
                if (screws.TryGetValue(second, out coil) && cylinders.TryGetValue(first, out rod))
                    return FinishRegion(() => BoundaryComposePlanner.PlanScrewTubeWithRod(compose.Name!.Text, second, coil, first, rod));
                if (paraboloids.TryGetValue(first, out var paraboloid) && boxes.TryGetValue(second, out var block))
                    return FinishRegion(() => BoundaryComposePlanner.PlanParaboloidAboveBox(compose.Name!.Text, first, paraboloid, second, block));
                if (paraboloids.TryGetValue(second, out paraboloid) && boxes.TryGetValue(first, out block))
                    return FinishRegion(() => BoundaryComposePlanner.PlanParaboloidAboveBox(compose.Name!.Text, second, paraboloid, first, block));
                if (paraboloids.TryGetValue(first, out paraboloid) && spheres.TryGetValue(second, out var capBall))
                    return FinishRegion(() => BoundaryComposePlanner.PlanParaboloidWithBall(compose.Name!.Text, first, paraboloid, second, capBall));
                if (paraboloids.TryGetValue(second, out paraboloid) && spheres.TryGetValue(first, out capBall))
                    return FinishRegion(() => BoundaryComposePlanner.PlanParaboloidWithBall(compose.Name!.Text, second, paraboloid, first, capBall));
                if (spheres.TryGetValue(first, out var sphere) && cones.TryGetValue(second, out var cone))
                    return FinishRegion(() => BoundaryComposePlanner.PlanTangentSphereCone(compose.Name!.Text, first, sphere, second, cone));
                if (spheres.TryGetValue(second, out sphere) && cones.TryGetValue(first, out cone))
                    return FinishRegion(() => BoundaryComposePlanner.PlanTangentSphereCone(compose.Name!.Text, second, sphere, first, cone));
                if (spheres.TryGetValue(first, out sphere) && cylinders.TryGetValue(second, out var cylinder))
                    return FinishRegion(() => BoundaryComposePlanner.IsVivianiPair(sphere, cylinder)
                        ? BoundaryComposePlanner.PlanViviani(compose.Name!.Text, first, sphere, second, cylinder, VivianiOperation.Union)
                        : BoundaryComposePlanner.PlanBandedSphere(compose.Name!.Text, first, sphere, second, cylinder));
                if (spheres.TryGetValue(second, out sphere) && cylinders.TryGetValue(first, out cylinder))
                    return FinishRegion(() => BoundaryComposePlanner.IsVivianiPair(sphere, cylinder)
                        ? BoundaryComposePlanner.PlanViviani(compose.Name!.Text, second, sphere, first, cylinder, VivianiOperation.Union)
                        : BoundaryComposePlanner.PlanBandedSphere(compose.Name!.Text, second, sphere, first, cylinder));
                if (tori.TryGetValue(first, out var torus) && cylinders.TryGetValue(second, out cylinder))
                    return FinishRegion(() => BoundaryComposePlanner.PlanCylinderWithTorus(compose.Name!.Text, first, torus, second, cylinder));
                if (tori.TryGetValue(second, out torus) && cylinders.TryGetValue(first, out cylinder))
                    return FinishRegion(() => BoundaryComposePlanner.PlanCylinderWithTorus(compose.Name!.Text, second, torus, first, cylinder));
                if (tori.TryGetValue(first, out torus) && boxes.TryGetValue(second, out var box))
                    return FinishRegion(() => BoundaryComposePlanner.PlanBoxWithTorus(compose.Name!.Text, second, box, first, torus));
                if (tori.TryGetValue(second, out torus) && boxes.TryGetValue(first, out box))
                    return FinishRegion(() => BoundaryComposePlanner.PlanBoxWithTorus(compose.Name!.Text, first, box, second, torus));
                if (cylinders.TryGetValue(first, out cylinder) && boxes.TryGetValue(second, out box))
                    return FinishRegion(() => BoundaryComposePlanner.PlanBoxWithInscribedCylinder(compose.Name!.Text, second, box, first, cylinder));
                if (cylinders.TryGetValue(second, out cylinder) && boxes.TryGetValue(first, out box))
                    return FinishRegion(() => BoundaryComposePlanner.PlanBoxWithInscribedCylinder(compose.Name!.Text, first, box, second, cylinder));
            }
            else
            {
                if (tori.ContainsKey(first) && planes.ContainsKey(second) || tori.ContainsKey(second) && planes.ContainsKey(first))
                {
                    Error("pinched-opt-in-required", "Use unsafe: Pinched to opt into a pinched torus section for a benchmark.", selection.Span);
                    return Failure();
                }
                if (spheres.TryGetValue(first, out var vivianiBall) && cylinders.TryGetValue(second, out var vivianiCylinder)
                    && BoundaryComposePlanner.IsVivianiPair(vivianiBall, vivianiCylinder))
                    return FinishRegion(() => BoundaryComposePlanner.PlanViviani(compose.Name!.Text, first, vivianiBall, second, vivianiCylinder, VivianiOperation.Common));
                if (spheres.TryGetValue(second, out vivianiBall) && cylinders.TryGetValue(first, out vivianiCylinder)
                    && BoundaryComposePlanner.IsVivianiPair(vivianiBall, vivianiCylinder))
                    return FinishRegion(() => BoundaryComposePlanner.PlanViviani(compose.Name!.Text, second, vivianiBall, first, vivianiCylinder, VivianiOperation.Common));
                if (paraboloids.TryGetValue(first, out var paraboloid) && planes.TryGetValue(second, out var clipPlane))
                    return FinishRegion(() => BoundaryComposePlanner.PlanParaboloidBelowPlane(compose.Name!.Text, first, paraboloid, second, clipPlane));
                if (paraboloids.TryGetValue(second, out paraboloid) && planes.TryGetValue(first, out clipPlane))
                    return FinishRegion(() => BoundaryComposePlanner.PlanParaboloidBelowPlane(compose.Name!.Text, second, paraboloid, first, clipPlane));
                if (hyperboloids.TryGetValue(first, out var hyperboloid) && planes.TryGetValue(second, out clipPlane))
                    return FinishRegion(() => BoundaryComposePlanner.PlanHyperboloidBelowPlane(compose.Name!.Text, first, hyperboloid, second, clipPlane));
                if (hyperboloids.TryGetValue(second, out hyperboloid) && planes.TryGetValue(first, out clipPlane))
                    return FinishRegion(() => BoundaryComposePlanner.PlanHyperboloidBelowPlane(compose.Name!.Text, second, hyperboloid, first, clipPlane));
                if (boxes.TryGetValue(first, out var box) && spheres.TryGetValue(second, out var sphere))
                    return FinishRegion(() => BoundaryComposePlanner.PlanCubeMidsphere(compose.Name!.Text, first, box, second, sphere));
                if (boxes.TryGetValue(second, out box) && spheres.TryGetValue(first, out sphere))
                    return FinishRegion(() => BoundaryComposePlanner.PlanCubeMidsphere(compose.Name!.Text, second, box, first, sphere));
            }
            var cylinderPair = cylinders.ContainsKey(first) && cylinders.ContainsKey(second);
            if (!cylinderPair && !(spheres.ContainsKey(first) && spheres.ContainsKey(second)))
            {
                Error("region-support-unsupported", "Use two named Concept spheres, two named Concept cylinders, or a supported mixed pair.", selection.Span);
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

            FirmamentV2ParseResult FinishRegion(Func<KernelResult<BoundaryComposePlan>> plan) =>
                diagnostics.Any(IsFatalDiagnosticCode) ? Failure()
                    : Finish(plan(), selection.Span, selection.Span);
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
        if (requestedFinishSpan is { } unsupportedFinish)
            Error(round is null ? "chamfer-region-unsupported" : "junction-round-unsupported",
                "Select an admitted volume region for this finish.", unsupportedFinish);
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
        return Finish(bound, compose.Span, rim.Span, faces.Select(face => face.Name).ToArray());

        FirmamentV2ParseResult Finish(KernelResult<BoundaryComposePlan> result, FirmamentV2SourceSpan errorSpan,
            FirmamentV2SourceSpan intersectionSpan, IReadOnlyList<string>? authoredFaceNames = null)
        {
            if (!result.IsSuccess)
            {
                foreach (var diagnostic in result.Diagnostics)
                    Error(diagnostic.Source ?? "invalid", diagnostic.Message,
                        diagnostic.Source == "intersection-invalid" ? intersectionSpan : errorSpan);
                return Failure();
            }
            var plan = result.Value;
            var document = new FirmamentV2Document(model.Name!.Text, "mm",
                [new(plan.Name, "Compose", new FirmamentV2AdvancedMaterialRecord("Compose"))],
                Composes: [new(plan.Name, authoredFaceNames ?? (plan.Meridian?.Spans.Select(span => span.Name).OfType<string>()
                    ?? plan.Faces.Select(face => face.Name)).ToArray(), compose.Span)]);
            return FirmamentV2ParseResult.Success(document, diagnostics.Append("firmament-v2-parse-succeeded").ToArray())
                with { BoundBoundaryComposition = plan, BoundSource = source };
        }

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

    private static bool TryHalfRegion(CallSyntax call, out string support, out string plane) =>
        TryHalfRegion(call, out support, out plane, out var above) && above;

    private static bool TryHalfRegion(CallSyntax call, out string support, out string plane, out bool above)
    {
        if (call is { Target: ReferenceSyntax { Name.Text: "Above" or "Below" } operation, Arguments: [var region, var boundary] }
            && PositionalReference(region) is { } supportName && PositionalReference(boundary) is { } planeName)
        {
            support = supportName;
            plane = planeName;
            above = operation.Name.Text == "Above";
            return true;
        }
        support = plane = "";
        above = false;
        return false;
    }

    private static Point3D? Point(FirmamentSyntaxFields fields, string name) =>
        fields.Vector(name, "mm", out var values) && values is [var x, var y, var z] && values.All(double.IsFinite)
            ? new(x, y, z) : null;

    private static readonly IReadOnlySet<string> RasterCoordinates = new HashSet<string>(StringComparer.Ordinal) { "x", "y" };

    private static bool TryRasterCoordinates(ExpressionSyntax? expression, out double[] values)
    {
        if (expression is not CallSyntax { Target: ReferenceSyntax { Name.Text: "Linear" }, Arguments: [var first, var last, var count] })
            return FirmamentSyntaxValues.Vector(expression, "mm", out values, "mm");
        values = [];
        if (first.Name is not null || first.Default is not null || last.Name is not null || last.Default is not null
            || count.Name is not null || count.Default is not null
            || !FirmamentSyntaxValues.TryMeasure(first.Value, "mm", out var from, "mm")
            || !FirmamentSyntaxValues.TryMeasure(last.Value, "mm", out var to, "mm")
            || !FirmamentSyntaxValues.TryMeasure(count.Value, "", out var n) || n != double.Truncate(n) || n is < 2 or > 4096
            || !(to > from) || !double.IsFinite(to - from))
            return false;
        var step = (to - from) / (n - 1);
        values = Enumerable.Range(0, (int)n).Select(i => i == n - 1 ? to : from + i * step).ToArray();
        return true;
    }

    private static bool TryRasterHeights(ExpressionSyntax height, double[] ys, double[] xs, out double[][] heights)
    {
        heights = new double[ys.Length][];
        var coordinates = new Dictionary<string, FirmamentNumericEvaluation.Value>(StringComparer.Ordinal);
        for (var row = 0; row < ys.Length; row++)
        {
            coordinates["y"] = new(ys[row], "mm");
            heights[row] = new double[xs.Length];
            for (var i = 0; i < xs.Length; i++)
            {
                coordinates["x"] = new(xs[i], "mm");
                if (!FirmamentNumericEvaluation.TryEvaluate(height, out var z, coordinates) || z.Unit != "mm")
                    return false;
                heights[row][i] = z.Number;
            }
        }
        return true;
    }
}
