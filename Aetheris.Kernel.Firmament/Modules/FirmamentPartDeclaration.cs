using System.Globalization;
using System.Text.Json;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Modules;

/// <summary>The face names and parameter values another CAD tool gave for one exact STEP file, read from
/// <c>part.faces.json</c> beside <c>part.step</c>. Aetheris does not know or care which tool wrote it.</summary>
internal sealed record StepFaceNames(string StepSha256, IReadOnlyDictionary<string, IReadOnlyList<int>> Faces,
    IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> Parameters, string? SourceFile, string? SourceSha256)
{
    internal const string Schema = "aetheris/step-face-names/v1";
    internal const string Extension = ".faces.json";

    internal static StepFaceNames Parse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.GetProperty("schema").GetString() != Schema) throw new FormatException($"expected schema '{Schema}'");
            var faces = root.GetProperty("faces").EnumerateObject().ToDictionary(p => p.Name,
                p => (IReadOnlyList<int>)p.Value.EnumerateArray().Select(v => v.GetInt32()).ToArray(), StringComparer.Ordinal);
            var parameters = new Dictionary<string, FirmamentNumericEvaluation.Value>(StringComparer.Ordinal);
            if (root.TryGetProperty("parameters", out var declared))
                foreach (var p in declared.EnumerateObject())
                    parameters[p.Name] = new(p.Value.GetProperty("value").GetDouble(), p.Value.GetProperty("unit").GetString() ?? "");
            string? Text(string name) => root.TryGetProperty(name, out var value) ? value.GetString() : null;
            var sourceFile = Text("sourceFile");
            if (sourceFile is not null && (sourceFile.AsSpan().IndexOfAny('/', '\\', ':') >= 0 || sourceFile is "" or "." or "..")) throw new FormatException("sourceFile must be the name of a file beside it");
            return new(root.GetProperty("stepSha256").GetString() ?? throw new FormatException("stepSha256 is missing"), faces, parameters, sourceFile, Text("sourceSha256"));
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        { throw new FormatException(error.Message, error); }
    }
}

/// <summary>
/// <c>Declare Pedestal: BearingHousing { from: Step("parts/pedestal") … }</c>: a typed surface over a part some other tool
/// built. Every member is resolved to faces of the actual body and measured there, so a member is what the part is, not
/// what its source says. <c>Template&lt;bore: Length&gt; Declare …</c> is a family: each set of arguments is a variant with a
/// STEP file of its own, and every variant is checked.
/// </summary>
[FirmamentConstruct("DeclaredPart", "Declare", Context = "Document",
    Entry = "Declare Housing: BearingHousing { from: Step(\"parts/housing\") Bore: Face(\"bore.wall\") }",
    Description = "Typed ports and requirements over a STEP part, checked against its built geometry.")]
internal static class FirmamentPartDeclaration
{
    internal sealed record Contract(IReadOnlyList<SemanticValue> Ports);
    private sealed record Measured(string Kind, IReadOnlyList<FaceId> Faces, PlaneSurface? Plane, CylinderSurface? Cylinder, bool Outward);

    internal static bool IsGeneric(DeclarationSyntax d) => d.Modifiers.Any(m => m.Name.Text == "Template");

    /// <summary>The names a <c>Face("…")</c> member asks the part's own tool for.</summary>
    internal static IReadOnlyList<string> FaceNames(DeclarationSyntax declaration) => declaration.Body!.Statements.OfType<FieldSyntax>()
        .Select(f => f.Value is CallSyntax { Target: ReferenceSyntax { Name.Text: "Face" }, Arguments: [{ Name: null, Value: LiteralSyntax { Kind: LiteralKind.String } name }] } ? FirmamentSyntaxValues.Reference(name) : null)
        .OfType<string>().Where(n => !n.StartsWith('#')).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>The value of each <c>Param</c>, in order. A later one may use an earlier one and the family's arguments.</summary>
    internal static Dictionary<string, FirmamentNumericEvaluation.Value>? Parameters(DeclarationSyntax declaration,
        IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> arguments, Action<string, string, FirmamentV2SourceSpan> error)
    {
        var known = new Dictionary<string, FirmamentNumericEvaluation.Value>(arguments, StringComparer.Ordinal);
        var result = new Dictionary<string, FirmamentNumericEvaluation.Value>(StringComparer.Ordinal);
        var valid = true;
        foreach (var parameter in declaration.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Param"))
        {
            var name = parameter.Name?.Text ?? "";
            if (!FirmamentNumericEvaluation.TryEvaluate(parameter.Initializer, out var value, known))
            { valid = false; error("firmament-declare-param-invalid", $"{declaration.Name!.Text}: Param {name} needs a value with its unit, such as Param {name}: Length = 30mm.", parameter.Span); }
            // Arithmetic such as 0.1mm + 0.2mm must not name a different file than 0.3mm.
            else known[name] = result[name] = value with { Number = double.Round(value.Number, 9) + 0d };
        }
        return valid ? result : null;
    }

    /// <summary>Checks the requirements that speak only of parameters, so that a wrong family member is refused before anyone builds it.</summary>
    internal static bool AdmitsParameters(DeclarationSyntax declaration, IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> values,
        Action<string, string, FirmamentV2SourceSpan> error)
    {
        var admitted = true;
        void Walk(DeclarationSyntax requirement, ExpressionSyntax? expression)
        {
            if (expression is BinarySyntax { Operator: BinaryOperator.And } and) { Walk(requirement, and.Left); Walk(requirement, and.Right); }
            else if (expression is BinarySyntax c && FirmamentNumericEvaluation.TryEvaluate(c.Left, out var left, values)
                && FirmamentNumericEvaluation.TryEvaluate(c.Right, out var right, values) && left.Unit == right.Unit && Holds(c.Operator, left.Number - right.Number) == false)
            {
                admitted = false;
                error("firmament-declare-require-failed", $"{declaration.Name!.Text}: {Unmet(requirement, c, left, right)}", requirement.Span);
            }
        }
        foreach (var requirement in declaration.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Require")) Walk(requirement, requirement.Initializer);
        return admitted;
    }
    private static string Unmet(DeclarationSyntax requirement, BinarySyntax c, FirmamentNumericEvaluation.Value left, FirmamentNumericEvaluation.Value right) =>
        $"Require {requirement.Name?.Text ?? "Require"} does not hold: {FirmamentSyntaxWriter.Expression(c)} is {Show(left)} against {Show(right)}.";
    // A STEP reader's own noise is far below this; a real change of size is far above it.
    private static bool? Holds(BinaryOperator comparison, double difference)
    {
        const double same = 1e-6;
        return comparison switch
        {
            BinaryOperator.Equal => double.Abs(difference) <= same,
            BinaryOperator.Less => difference < -same, BinaryOperator.LessEqual => difference <= same,
            BinaryOperator.Greater => difference > same, BinaryOperator.GreaterEqual => difference >= -same, _ => null
        };
    }

    internal static bool IsDeclaration(DeclarationSyntax d) => d.Type.Name.Text == "Declare" && d.Name is not null && d.Body is not null;

    /// <summary>The STEP locator of the declaration's <c>from:</c>, or null when it is not one.</summary>
    internal static LiteralSyntax? Source(DeclarationSyntax declaration, out bool geometryOnly)
    {
        geometryOnly = false;
        if (declaration.Body!.Statements.OfType<FieldSyntax>().Where(f => f.Name.Text == "from").ToArray() is not [{ Value: CallSyntax { Target: ReferenceSyntax { Name.Text: "Step" } } call }]
            || call.Arguments.Count is < 1 or > 2 || call.Arguments[0] is not { Name: null, Value: LiteralSyntax { Kind: LiteralKind.String } locator }) return null;
        if (call.Arguments.Count == 2)
        {
            var flag = FirmamentSyntaxWriter.Expression(call.Arguments[1].Value);
            if (call.Arguments[1].Name?.Text != "geometryOnly" || flag is not ("true" or "false")) return null;
            geometryOnly = flag == "true";
        }
        return locator;
    }

    /// <summary>The Concept a declaration claims, with every member it asks for.</summary>
    internal sealed record Claim(string Concept, IReadOnlyDictionary<string, string> Members);

    internal static Contract? Bind(DeclarationSyntax declaration, Claim? claim, string identity, string step,
        BrepBody body, StepFaceNames? names, string path, IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> arguments,
        IReadOnlyDictionary<string, FirmamentNumericEvaluation.Value> parameters, Action<string, string, FirmamentV2.FirmamentV2SourceSpan> error)
    {
        var part = declaration.Name!.Text;
        var failed = false;
        void Fail(string code, string message, StatementSyntax at) { failed = true; error(code, $"{part}: {message}", at.Span); }

        var byEntity = body.Bindings.FaceBindings.Where(b => b.SourceStepEntityId is not null).ToLookup(b => b.SourceStepEntityId!.Value, b => b.FaceId);
        var annotations = new Lazy<IReadOnlyList<Step242SemanticPmiInspectionItem>>(() => Step242SemanticPmiInspector.Inspect(step).Items);
        var values = new Dictionary<string, FirmamentNumericEvaluation.Value>(arguments, StringComparer.Ordinal);
        var members = new Dictionary<string, Measured>(StringComparer.Ordinal);
        var frames = new Dictionary<string, SemanticValue>(StringComparer.Ordinal);
        var spans = new Dictionary<string, StatementSyntax>(StringComparer.Ordinal);

        foreach (var parameter in declaration.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Param"))
        {
            var name = parameter.Name?.Text ?? "";
            var expected = parameters[name];
            if (names is null || !names.Parameters.TryGetValue(name, out var actual))
                Fail("firmament-declare-param-unknown", $"the names file of '{path}' records no parameter '{name}'." + Known(names?.Parameters.Keys), parameter);
            else if (actual.Unit != expected.Unit || double.Abs(actual.Number - expected.Number) > 1e-9)
                Fail("firmament-declare-param-stale", $"'{path}' was built with {name} = {Show(actual)}, not {Show(expected)}. Rebuild it with the new value.", parameter);
            else values[name] = expected;
        }

        foreach (var field in declaration.Body.Statements.OfType<FieldSyntax>().Where(f => f.Name.Text != "from"))
        {
            if (!spans.TryAdd(field.Name.Text, field)) { Fail("firmament-declare-member-repeated", $"member '{field.Name.Text}' is repeated.", field); continue; }
            if (field.Value is ObjectSyntax { Type: ReferenceSyntax { Name.Text: "DatumFrame" } }) continue;
            if (field.Value is not CallSyntax { Target: ReferenceSyntax { Name.Text: "Face" or "Datum" or "Tolerance" } selector, Arguments: [{ Name: null, Value: LiteralSyntax { Kind: LiteralKind.String } quoted }] })
            { Fail("firmament-declare-member-invalid", $"member '{field.Name.Text}' must be Face(\"name\"), Datum(\"A\"), Tolerance(\"name\") or DatumFrame {{ axis: … at: … }}.", field); continue; }
            var name = FirmamentSyntaxValues.Reference(quoted)!;
            var entities = Entities(selector.Name.Text, name, field);
            if (entities is null) continue;
            var faces = entities.SelectMany(e => byEntity[e]).Distinct().OrderBy(f => f.Value).ToArray();
            if (entities.Count == 0 || entities.Any(e => byEntity[e].Count() != 1))
            { Fail("firmament-declare-face-missing", $"'{name}' does not name faces of this body.", field); continue; }
            var measured = Measure(body, faces);
            if (measured is null) Fail("firmament-declare-face-unsupported", $"'{name}' is not one plane, one cylinder or a set of equal cylinders.", field);
            else members[field.Name.Text] = measured;
        }

        foreach (var field in declaration.Body.Statements.OfType<FieldSyntax>().Where(f => f.Value is ObjectSyntax { Type: ReferenceSyntax { Name.Text: "DatumFrame" } }))
        {
            string? Of(string key) => ((ObjectSyntax)field.Value).Body.Statements.OfType<FieldSyntax>().SingleOrDefault(f => f.Name.Text == key)?.Value is ReferenceSyntax r ? r.Name.Text : null;
            if (Of("axis") is not { } axisName || Of("at") is not { } planeName)
            { Fail("firmament-declare-frame-invalid", $"'{field.Name.Text}' needs axis: a cylinder member and at: a plane member.", field); continue; }
            if (!members.TryGetValue(axisName, out var hole) || !members.TryGetValue(planeName, out var seat))
            { if (!failed) Fail("firmament-declare-frame-invalid", $"'{field.Name.Text}' uses '{axisName}' and '{planeName}', which must both be members.", field); continue; }
            if (hole.Kind != "Cylinder" || hole.Cylinder is not { } cylinder || seat.Plane is not { } plane)
            { Fail("firmament-declare-frame-invalid", $"'{field.Name.Text}' needs a cylinder for axis: ('{axisName}' is a {hole.Kind}) and a plane for at: ('{planeName}' is a {seat.Kind}).", field); continue; }
            if (Frame(cylinder, plane, seat.Outward, identity, field.Name.Text) is { } frame) frames[field.Name.Text] = frame;
            else Fail("firmament-declare-frame-invalid", $"the axis of '{axisName}' is not square to '{planeName}'.", field);
        }

        if (claim is not null)
        {
            var (concept, required) = (claim.Concept, claim.Members);
            foreach (var (name, type) in required)
            {
                var actual = members.TryGetValue(name, out var m) ? m.Kind : frames.ContainsKey(name) ? "DatumFrame" : null;
                if (type is not ("Plane" or "Cylinder" or "Cylinder[]" or "DatumFrame"))
                    Fail("firmament-declare-contract-type", $"{concept}.{name} must be a Plane, Cylinder, Cylinder[] or DatumFrame.", declaration);
                else if (actual is null)
                { if (!spans.ContainsKey(name)) Fail("firmament-declare-contract-member-missing", $"{concept} requires {name}: {type}.", declaration); }
                else if (actual != type)
                    Fail("firmament-declare-contract-mismatch", $"{concept} requires {name} to be a {type}, but on this body it is a {actual}.", spans[name]);
            }
            foreach (var extra in spans.Where(s => !required.ContainsKey(s.Key)))
                Fail("firmament-declare-contract-member-extra", $"{concept} has no member '{extra.Key}'.", extra.Value);
        }

        if (!failed)
            foreach (var requirement in declaration.Body.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Require"))
                Check(requirement);
        foreach (var unknown in declaration.Body.Statements.Where(s => s is not FieldSyntax && s is not DeclarationSyntax { Type.Name.Text: "Param" or "Require" }))
            Fail("firmament-declare-member-invalid", "a Declare block holds from:, Param, members and Require.", unknown);
        if (failed) return null;

        return new(members.Select(m => Port(m.Key, m.Value)).Concat(frames.Values).ToArray());

        IReadOnlyList<int>? Entities(string selector, string name, StatementSyntax at)
        {
            if (selector is "Datum" or "Tolerance")
            {
                var found = annotations.Value.Where(i => selector == "Datum" ? i.Kind == "Datum" && i.Name == name : i.Kind != "Datum" && (i.AuthoredName ?? i.Name) == name).ToArray();
                if (found.Length == 1) return found[0].GeometricFaceEntityIds;
                Fail("firmament-declare-annotation-missing", $"'{path}' has {(found.Length == 0 ? "no" : "more than one")} {selector.ToLowerInvariant()} '{name}'.", at);
                return null;
            }
            if (name.StartsWith('#') && int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var entity)) return [entity];
            if (names is null)
            { Fail("firmament-declare-names-missing", $"'{path}' has no names file, so Face(\"{name}\") cannot be resolved. Use Datum, Tolerance or a STEP entity such as Face(\"#526\").", at); return null; }
            if (names.Faces.TryGetValue(name, out var faces)) return faces;
            Fail("firmament-declare-name-unknown", $"the names file of '{path}' has no face '{name}'." + Known(names.Faces.Keys, name.Split('.')[0] + "."), at);
            return null;
        }

        void Check(DeclarationSyntax requirement)
        {
            var name = requirement.Name?.Text ?? "Require";
            FirmamentNumericEvaluation.Value Member(MemberSyntax m) =>
                m is { Target: ReferenceSyntax owner, Member.Text: "Diameter" } && members.TryGetValue(owner.Name.Text, out var measured) && measured.Cylinder is { } c
                    ? new(2 * c.Radius, "mm") : new(double.NaN, "");
            var comparisons = new List<BinarySyntax>();
            bool Collect(ExpressionSyntax? e) => e switch
            {
                BinarySyntax { Operator: BinaryOperator.And } and => Collect(and.Left) && Collect(and.Right),
                CallSyntax { Target: ReferenceSyntax { Name.Text: "Opens" }, Arguments: [{ Name: null, Value: ReferenceSyntax }, { Name: null, Value: ReferenceSyntax }] } call => Opening(call),
                BinarySyntax { Operator: BinaryOperator.Equal or BinaryOperator.Less or BinaryOperator.LessEqual or BinaryOperator.Greater or BinaryOperator.GreaterEqual } c => Add(c),
                _ => false
            };
            bool Add(BinarySyntax c) { comparisons.Add(c); return true; }
            var openings = new List<CallSyntax>();
            bool Opening(CallSyntax c) { openings.Add(c); return true; }
            if (!Collect(requirement.Initializer))
            { Fail("firmament-declare-require-invalid", $"Require {name} must compare lengths, such as Bore.Diameter == bore_d, or say where holes open, such as Opens(Heads, Deck).", requirement); return; }
            foreach (var opening in openings) CheckOpening(name, ((ReferenceSyntax)opening.Arguments[0].Value).Name.Text, ((ReferenceSyntax)opening.Arguments[1].Value).Name.Text, requirement);
            foreach (var c in comparisons)
            {
                if (!FirmamentNumericEvaluation.TryEvaluate(c.Left, out var left, values, resolveMember: Member)
                    || !FirmamentNumericEvaluation.TryEvaluate(c.Right, out var right, values, resolveMember: Member) || left.Unit != right.Unit)
                { Fail("firmament-declare-require-invalid", $"Require {name}: '{FirmamentSyntaxWriter.Expression(c)}' does not compare two values of one unit. Use a Param, a literal or a cylinder's Diameter.", requirement); return; }
                if (Holds(c.Operator, left.Number - right.Number) == false)
                    Fail("firmament-declare-require-failed", Unmet(requirement, c, left, right), requirement);
            }
        }

        // A hole opens in a face when the edge they share is a whole circle. Anything that cuts into the rim, such as a
        // fillet or a pocket, leaves an arc or no shared edge at all.
        void CheckOpening(string require, string holes, string face, StatementSyntax at)
        {
            if (!members.TryGetValue(holes, out var hole) || hole.Cylinder is null || !members.TryGetValue(face, out var plane) || plane.Plane is null)
            { Fail("firmament-declare-require-invalid", $"Require {require}: Opens({holes}, {face}) needs a cylinder member and a plane member.", at); return; }
            var deck = plane.Faces.SelectMany(EdgesOf).ToHashSet();
            var cut = new List<string>();
            foreach (var one in Coaxial(body, hole.Faces))
            {
                var rim = one.SelectMany(EdgesOf).Where(deck.Contains).Distinct().Where(e => body.TryGetEdgeCurveGeometry(e, out var curve) && curve?.Circle3 is not null)
                    .Sum(e => body.Bindings.GetEdgeBinding(e).TrimInterval is { } arc ? double.Abs(arc.End - arc.Start) : 0);
                if (double.Abs(rim - double.Tau) <= 1e-6) continue;
                body.TryGetFaceSurface(one[0], out var surface);
                var o = surface!.Cylinder!.Value.Origin;
                cut.Add(string.Create(CultureInfo.InvariantCulture, $"({o.X:0.###}, {o.Y:0.###}, {o.Z:0.###}) {(rim < 1e-6 ? "does not open there" : $"opens there for {rim / double.Tau:P0} of its rim")}"));
            }
            if (cut.Count > 0)
                Fail("firmament-declare-require-failed", $"Require {require} does not hold: {cut.Count} of {Coaxial(body, hole.Faces).Count} in '{holes}' do not open cleanly in '{face}'. The hole at {string.Join("; at ", cut)}.", at);
        }
        IEnumerable<EdgeId> EdgesOf(FaceId face) => body.Topology.GetFace(face).LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).Select(c => body.Topology.GetCoedge(c).EdgeId);

        SemanticValue Port(string name, Measured m)
        {
            var id = $"definition:{identity}:{name}";
            var capabilities = new List<ISemanticCapability> { new BoundaryRegionCapability(), new ExactGeometryCapability(), new AnalysisRegionCapability() };
            var bindings = new List<SemanticBinding> { new ExactBrepRegionBinding(body, m.Faces, id) };
            var exposed = new List<SemanticValue>();
            if (m.Plane is { } plane)
            {
                var n = m.Outward ? plane.Normal.ToVector() : -plane.Normal.ToVector();
                var binding = new ExactPlaneBinding(plane.Origin.X, plane.Origin.Y, plane.Origin.Z, n.X, n.Y, n.Z, id + ":Plane");
                capabilities.Add(new PlaneCapability()); bindings.Add(binding);
                exposed.Add(new(binding.PlaneStableId, new("Plane"), [new PlaneCapability()], [binding], exposedName: "Plane"));
            }
            if (m.Kind == "Cylinder" && m.Cylinder is { } c)
            {
                var axis = new ExactAxisBinding(c.Origin.X, c.Origin.Y, c.Origin.Z, c.Axis.X, c.Axis.Y, c.Axis.Z, id + ":Axis");
                var diameter = new TolerancedDimensionBinding(2 * c.Radius, 0, 0, "mm", id + ":Diameter");
                capabilities.Add(new AxisCapability()); capabilities.Add(new DimensionalCapability()); bindings.Add(axis); bindings.Add(diameter);
                exposed.Add(new(axis.AxisStableId, new("Axis"), [new AxisCapability()], [axis], exposedName: "Axis"));
                exposed.Add(new(diameter.DimensionStableId, new("Length"), [new DimensionalCapability()], [diameter], exposedName: "Diameter"));
            }
            return new(id, new("Region"), capabilities, bindings, exposed, [new("definition-port-publication", identity, name, SemanticSourceSpan.Generated(path))], exposedName: name);
        }
    }

    /// <summary>What a part publishes under one name, in a Concept's terms. The kind is null when it is none of them.</summary>
    internal sealed record PartMember(string? Kind, double? Diameter);
    /// <summary>The published members of a built part, measured on its body, whichever tool built it.</summary>
    internal static IReadOnlyDictionary<string, PartMember> Members(BrepBody body, IReadOnlyList<SemanticValue> published)
    {
        var result = new Dictionary<string, PartMember>(StringComparer.Ordinal);
        foreach (var value in published.Where(v => v.ExposedName is not null))
        {
            if (value.TryBinding<ExactBrepRegionBinding>(out var region))
            {
                var measured = Measure(body, region!.Faces);
                result[value.ExposedName!] = new(measured?.Kind, 2 * measured?.Cylinder?.Radius);
            }
            else if (value.ExposedMembers.TryGetValue("Frame", out var frame) && frame.TryBinding<ExactDatumFrameBinding>(out _)) result[value.ExposedName!] = new("DatumFrame", null);
        }
        return result;
    }
    /// <summary>What a part lacks to be used where the Concept is asked for. More members than it asks for are fine.</summary>
    internal static IReadOnlyList<string> Unsatisfied(IReadOnlyDictionary<string, string> required, IReadOnlyDictionary<string, PartMember> members) => required
        .Select(m => m.Value is not ("Plane" or "Cylinder" or "Cylinder[]" or "DatumFrame") ? $"{m.Key} must be a Plane, Cylinder, Cylinder[] or DatumFrame, not {m.Value}"
            : !members.TryGetValue(m.Key, out var actual) ? $"it publishes no {m.Key}: {m.Value}"
            : actual.Kind == m.Value ? null
            : actual.Kind is null ? $"{m.Key} must be a {m.Value}, but its faces are not one plane, one cylinder or a set of equal cylinders"
            : $"{m.Key} must be a {m.Value}, but on this body it is a {actual.Kind}").OfType<string>().ToArray();

    internal static (Core.Math.Point3D Origin, Core.Math.Vector3D Outward)? PlaneOf(BrepBody body, IReadOnlyList<FaceId> faces) =>
        Measure(body, faces) is { Plane: { } plane } m ? (plane.Origin, m.Outward ? plane.Normal.ToVector() : -plane.Normal.ToVector()) : null;
    /// <summary>The separate cylinders the faces lie on; empty when any face is something else.</summary>
    internal static IReadOnlyList<(Core.Math.Point3D Origin, Core.Math.Vector3D Axis, double Diameter)> CylindersOf(BrepBody body, IReadOnlyList<FaceId> faces) =>
        Coaxial(body, faces).Select(g => { body.TryGetFaceSurface(g[0], out var s); var c = s!.Cylinder!.Value; return (c.Origin, c.Axis.ToVector(), 2 * c.Radius); }).ToArray();

    private static Measured? Measure(BrepBody body, IReadOnlyList<FaceId> faces)
    {
        PlaneSurface? plane = null; CylinderSurface? cylinder = null; var outward = true;
        if (Coaxial(body, faces) is { Count: > 1 } several)
        {
            body.TryGetFaceSurface(several[0][0], out var first);
            return several.All(g => body.TryGetFaceSurface(g[0], out var s) && double.Abs(s!.Cylinder!.Value.Radius - first!.Cylinder!.Value.Radius) <= 1e-6)
                ? new("Cylinder[]", faces, null, first!.Cylinder, true) : null;
        }
        foreach (var face in faces)
        {
            if (!body.TryGetFaceSurface(face, out var surface) || surface is null) return null;
            if (surface.Plane is { } p && cylinder is null)
            {
                var aligned = body.Bindings.GetFaceBinding(face).Orientation.IsAlignedWithSurface;
                if (plane is null) { plane = p; outward = aligned; continue; }
                var same = plane.Value.Normal.ToVector().Dot(p.Normal.ToVector());
                if (double.Abs(double.Abs(same) - 1) > 1e-9 || double.Abs((p.Origin - plane.Value.Origin).Dot(plane.Value.Normal.ToVector())) > 1e-6
                    || (same > 0) != (aligned == outward)) return null;
            }
            else if (surface.Cylinder is { } c && plane is null)
            {
                if (cylinder is null) { cylinder = c; continue; }
                var first = cylinder.Value; var axis = first.Axis.ToVector(); var offset = c.Origin - first.Origin;
                if (double.Abs(first.Radius - c.Radius) > 1e-6 || double.Abs(double.Abs(axis.Dot(c.Axis.ToVector())) - 1) > 1e-9
                    || (offset - axis * offset.Dot(axis)).Length > 1e-6) return null;
            }
            else return null;
        }
        return plane is not null ? new("Plane", faces, plane, null, outward) : cylinder is not null ? new("Cylinder", faces, null, cylinder, true) : null;
    }

    /// <summary>Cylinder faces grouped by the cylinder they lie on; empty when any face is something else.</summary>
    private static List<List<FaceId>> Coaxial(BrepBody body, IReadOnlyList<FaceId> faces)
    {
        var groups = new List<List<FaceId>>();
        foreach (var face in faces)
        {
            if (!body.TryGetFaceSurface(face, out var surface) || surface?.Cylinder is not { } c) return [];
            var group = groups.FirstOrDefault(g =>
            {
                body.TryGetFaceSurface(g[0], out var known);
                var k = known!.Cylinder!.Value; var axis = k.Axis.ToVector(); var offset = c.Origin - k.Origin;
                return double.Abs(k.Radius - c.Radius) <= 1e-6 && double.Abs(double.Abs(axis.Dot(c.Axis.ToVector())) - 1) <= 1e-9 && (offset - axis * offset.Dot(axis)).Length <= 1e-6;
            });
            if (group is null) groups.Add([face]); else group.Add(face);
        }
        return groups;
    }

    // Origin where the axis meets the plane, Z out of the material, X along the part's own X where that lies in the plane.
    private static SemanticValue? Frame(CylinderSurface cylinder, PlaneSurface plane, bool outward, string identity, string name)
    {
        var z = outward ? plane.Normal.ToVector() : -plane.Normal.ToVector();
        var axis = cylinder.Axis.ToVector();
        if (double.Abs(double.Abs(axis.Dot(z)) - 1) > 1e-6) return null;
        var origin = cylinder.Origin + axis * ((plane.Origin - cylinder.Origin).Dot(z) / axis.Dot(z));
        var reference = double.Abs(z.X) < 0.9 ? new Core.Math.Vector3D(1, 0, 0) : new Core.Math.Vector3D(0, 1, 0);
        var x = reference - z * reference.Dot(z); x /= x.Length;
        var y = z.Cross(x);
        var binding = new ExactDatumFrameBinding(origin.X, origin.Y, origin.Z, x.X, x.Y, x.Z, y.X, y.Y, y.Z, z.X, z.Y, z.Z, $"definition:{identity}:{name}:Frame");
        return new($"definition:{identity}:{name}", new("Semantic"), [new DatumFrameCapability()], [binding],
            [new(binding.FrameStableId, new("AssemblyDatumFrame"), [new DatumFrameCapability()], [binding], exposedName: "Frame")],
            [new("definition-port-publication", identity, name, SemanticSourceSpan.Generated(identity))], exposedName: name);
    }

    internal static string Show(FirmamentNumericEvaluation.Value v) => v.Number.ToString("0.######", CultureInfo.InvariantCulture) + v.Unit;
    private static string Known(IEnumerable<string>? names, string near = "\0") => names?.OrderBy(n => !n.StartsWith(near, StringComparison.Ordinal)).ThenBy(n => n, StringComparer.Ordinal).ToArray() is { Length: > 0 } known
        ? $" It has {string.Join(", ", known.Take(12))}{(known.Length > 12 ? $" and {known.Length - 12} more" : "")}." : "";
}
