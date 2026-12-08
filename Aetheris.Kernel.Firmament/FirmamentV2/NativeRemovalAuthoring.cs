using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static partial class NativeRemovalAuthoring
{
    internal sealed record Request(string Kind, string Name, string Body, IReadOnlyList<string> Targets, ThroughHoleEditBounds? Within,
        string Predecessor, string? Successor, bool Longitudinal = false, bool ProfileRound = false,
        bool BoundaryTrace = false)
    {
        internal string Target => Targets.Count == 1 ? Targets[0] : string.Join(", ", Targets);
        internal bool IsReplacement => Kind == "ReplaceHole";
    }

    internal static Request? Bind(string source, List<string> diagnostics, SyntaxParseResult? syntax = null)
    {
        if (!source.Contains("Remove", StringComparison.Ordinal) && !source.Contains("Replace", StringComparison.Ordinal)
            && !source.Contains("replace", StringComparison.Ordinal)) return null;
        syntax ??= FirmamentSyntaxParser.Parse(source);
        var replacement = BindReplacement(source, syntax, diagnostics);
        if (replacement is not null || diagnostics.Count > 0) return replacement;
        var declarations = FirmamentV2Parser.MechanicalDeclarations(syntax.Document.Statements)
            .Where(item => item.Type.Name.Text == "Remove" && item.Type.Arguments.Count > 0).ToArray();
        if (declarations.Length == 0) return null;
        diagnostics.AddRange(syntax.Diagnostics.Select(diagnostic => diagnostic.Code + ": " + diagnostic.Message));
        if (declarations is not [var declaration] || declaration.Type.Arguments is not [{ Name: null, Default: null } policy]
            || declaration.Name is null || declaration.Body is null || declaration.Modifiers.Count != 0
            || declaration.Clauses.Count != 0 || declaration.HasParameterList || declaration.Initializer is not null
            || declaration.Annotation is not null || declaration.ResultType is not null || declaration.Occurrence)
            return Fail("Use one named Remove<Cut>, Remove<Groove>, Remove<Hole>, Remove<Boss>, Remove<Round> or Remove<Chamfer> declaration.");
        var kind = FirmamentSyntaxValues.Reference(policy.Value);
        if (kind is not ("Cut" or "Groove" or "Hole" or "Boss" or "Round" or "Chamfer"))
            return Fail("The removal policy must be Cut, Groove, Hole, Boss, Round or Chamfer.");
        var model = syntax.Document.Statements.OfType<DeclarationSyntax>().SingleOrDefault(root => root.Type.Name.Text == "Model"
            && root.Body?.Statements.Contains(declaration) == true);
        if (model?.Body?.Statements.LastOrDefault() != declaration)
            return Fail("Place the removal at the end of its Model, after the starting body's construction.");

        var fields = new FirmamentSyntaxFields(declaration, diagnostics);
        var expression = fields.Take("Target");
        var isFinish = kind is "Round" or "Chamfer";
        string body;
        string[] targets;
        var selectsSide = kind == "Round" && expression is CallSyntax;
        if (selectsSide && expression is CallSyntax
            { Target: MemberSyntax { Target: ReferenceSyntax host, Member.Text: "Side" },
              Arguments: [{ Name: null, Default: null, Value: LiteralSyntax { Kind: LiteralKind.String } segment }] })
        {
            body = host.Name.Text;
            targets = [FirmamentSyntaxValues.Reference(segment) ?? ""];
        }
        else if (expression is MemberSyntax { Target: ReferenceSyntax owner } member)
        {
            body = owner.Name.Text;
            targets = [member.Member.Text];
        }
        else if ((isFinish || kind is "Cut" or "Groove") && expression is SequenceSyntax { Kind: SequenceKind.List, Items.Count: > 0 } list
            && list.Items[0].Value is MemberSyntax { Target: ReferenceSyntax first })
        {
            body = first.Name.Text;
            targets = list.Items.Select(item => item is { Name: null, Default: null,
                Value: MemberSyntax { Target: ReferenceSyntax receiver } selection } && receiver.Name.Text == body
                    ? selection.Member.Text : "").ToArray();
        }
        else return Fail("Target a named Body.Feature, a list of features or groove traces on one body, or Body.Side(\"profile:...\") for a round.");
        if (targets.Any(string.IsNullOrWhiteSpace) || targets.Distinct(StringComparer.Ordinal).Count() != targets.Length)
            return Fail("Select distinct features on one body.");

        ThroughHoleEditBounds? within = null;
        if (kind == "Hole")
        {
            if (fields.Take("Within") is not ObjectSyntax obj)
                return Fail("Choose within bounds that span the hole and both support planes.");
            var bounds = FirmamentV2Parser.ImportedObject(obj, "EditBounds", diagnostics);
            if (!bounds.Vector("Min", "mm", out var min) || min.Length != 3
                || !bounds.Vector("Max", "mm", out var max) || max.Length != 3)
                return Fail("Use min and max Point3 values for the hole removal bounds.");
            bounds.Complete();
            within = new(new Point3D(min[0], min[1], min[2]), new Point3D(max[0], max[1], max[2]));
        }
        fields.Complete();
        if (diagnostics.Count > 0) return null;
        var predecessor = Mask(source, declaration.Span);
        if (selectsSide) return new(kind, declaration.Name.Text, body, targets, within, predecessor, null);

        var members = model.Body.Statements.OfType<DeclarationSyntax>().ToArray();
        var hosts = members.Where(d => d.Name?.Text == body && (d.Type.Name.Text == "Compose"
            || isFinish && d.Type.Name.Text is "Extrude" or "Revolve" or "Cylinder" or "Box"
            || kind == "Groove" && d.Type.Name.Text == "Cylinder")).ToArray();
        if (hosts is not [var material])
            return Reject("The target must belong to a single supported body in the same Model.");
        if (targets is [var trace] && material.Type.Name.Text == "Compose" && kind is "Cut" or "Chamfer"
            && material.Body?.Statements.Any(statement => statement switch
            {
                DeclarationSyntax { Type.Name.Text: "Face", Name.Text: var face } => face == trace,
                FieldSyntax { Value: AliasSyntax { Name.Text: var clip } } field =>
                    kind == "Cut" && clip == trace && FirmamentSyntaxFields.SameField(field.Name.Text, "Region"),
                _ => false,
            }) == true)
            return new(kind, declaration.Name.Text, body, targets, within, predecessor, null, BoundaryTrace: true);
        if (kind == "Groove" && material.Type.Name.Text == "Compose")
        {
            var restored = RestoreAxialGroove(predecessor, material, targets);
            return restored is null
                ? Reject("An axial groove needs a contiguous run of Face traces between two traces of the same stock support.")
                : new(kind, declaration.Name.Text, body, targets, within, predecessor, restored);
        }
        if (kind == "Groove" && targets.Length != 1)
            return Reject("Select one named Groove on the Cylinder.");
        if (kind == "Round" && material.Type.Name.Text == "Revolve")
        {
            var spans = NamedMeridianRounds(material, members, targets);
            if (spans.Count != targets.Length) return Reject("Select distinct named Round stages in the revolve's profile.");
            return new(kind, declaration.Name.Text, body, targets, within, predecessor,
                spans.Aggregate(predecessor, Mask), ProfileRound: true);
        }

        var containers = isFinish || kind == "Groove"
            ? hosts.Concat(members.Where(d => d.Type.Name.Text == "Modify" && d.Name?.Text == body)) : hosts;
        var features = containers.SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? [])
            .Where(d => d.Name is { } name && targets.Contains(name.Text)).ToArray();
        if (!features.All(MatchesKind) || features.Length != targets.Length
            || features.Select(f => f.Name!.Text).Distinct(StringComparer.Ordinal).Count() != targets.Length)
            return Reject($"Select authored {kind} features on '{body}'.");

        var successor = features.Aggregate(predecessor, (current, feature) => Mask(current, feature.Span));
        foreach (var container in containers.Where(d => d.Type.Name.Text == "Modify"
            && d.Body is { Statements.Count: > 0 } block
            && block.Statements.All(statement => statement is DeclarationSyntax feature && features.Contains(feature))))
            successor = Mask(successor, container.Span);
        return new(kind, declaration.Name.Text, body, targets, within, predecessor, successor,
            isFinish && features.All(ProfileLongitudinalEdgeFinish.IsLongitudinal));

        bool MatchesKind(DeclarationSyntax feature)
        {
            var variant = feature.Type.Arguments is [{ Name: null, Default: null } argument]
                ? FirmamentSyntaxValues.Reference(argument.Value) : null;
            return kind switch
            {
                "Cut" => feature.Type.Name.Text == "Remove" && feature.Type.Arguments.Count == 0,
                "Groove" => feature.Type.Name.Text == "Groove" && variant is "Rectangular" or "Semicircular",
                "Hole" => feature.Type.Name.Text == "Hole" && variant == "Shaft",
                "Boss" => feature.Type.Name.Text == "Boss" && feature.Type.Arguments.Count == 0,
                "Round" => feature.Type.Name.Text == "EdgeFinish" && variant == "Fillet",
                _ => feature.Type.Name.Text == "EdgeFinish" && variant == "Chamfer",
            };
        }

        Request? Reject(string reason)
        {
            diagnostics.Add("firmament-native-removal-rejected: " + reason);
            return null;
        }

        Request? Fail(string reason)
        {
            diagnostics.Add("firmament-native-removal-invalid: " + reason);
            return null;
        }
    }

    private static Request? BindReplacement(string source, SyntaxParseResult syntax, List<string> diagnostics)
    {
        if (!source.Contains("Replace", StringComparison.Ordinal) && !source.Contains("replace", StringComparison.Ordinal)) return null;
        foreach (var model in syntax.Document.Statements.OfType<DeclarationSyntax>()
            .Where(d => d.Type.Name.Text == "Model" && d.Body is not null))
        {
            var statements = model.Body!.Statements;
            foreach (var statement in statements)
            {
                var (receiver, target, hole) = statement switch
                {
                    DeclarationSyntax { Type.Name.Text: "Replace", Name: { } name, ResultType: SpecializationSyntax result,
                        Initializer: ReferenceSyntax replacementName } d when name.Text.Split('.') is [var body, var feature]
                        && result.Target is ReferenceSyntax type =>
                        (body, feature, d with { Type = new(type.Name, result.Arguments, result.Span), Name = replacementName.Name, ResultType = null, Initializer = null }),
                    ReplacementSyntax { Target: MemberSyntax { Target: ReferenceSyntax body } member, Replacement: var d } =>
                        (body.Name.Text, member.Member.Text, d),
                    _ => (null, null, null),
                };
                if (receiver is null || hole is null) continue;
                var hosts = statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Compose" && d.Name?.Text == receiver).ToArray();
                if (hosts is not [var host]) continue; // InlineStep has its own replacement binder.
                diagnostics.AddRange(syntax.Diagnostics.Select(d => d.Code + ": " + d.Message));
                if (diagnostics.Count > 0) return null;
                var candidates = host.Body?.Statements.OfType<DeclarationSyntax>().Where(d => d.Name?.Text == target).ToArray();
                if (!ReferenceEquals(statements.LastOrDefault(), statement)
                    || statements.OfType<DeclarationSyntax>().Any(d => d.Type.Name.Text == "Remove" && d.Type.Arguments.Count > 0)
                    || candidates is not [var original] || Variant(original, "Hole") != "Countersink"
                    || Variant(hole, "Hole") != "Shaft" || hole.Name?.Text != target || hole.Body is null
                    || hole.Clauses.Count != 0 || hole.Modifiers.Count != 0 || hole.HasParameterList
                    || hole.Annotation is not null || hole.Initializer is not null || hole.ResultType is not null)
                {
                    diagnostics.Add("firmament-native-replacement-rejected: Finish the Model with Replace Body.Bore with Hole<Shaft> Bore { ... }, targeting a named Hole<Countersink> in Compose.");
                    return null;
                }
                var before = Mask(source, statement.Span);
                var bodySpan = hole.Body.Span;
                var newHole = $"Hole<Shaft> {target} " + source.Substring(bodySpan.Start, bodySpan.Length);
                var after = before.Remove(original.Span.Start, original.Span.Length)
                    .Insert(original.Span.Start, newHole.PadRight(original.Span.Length));
                return new("ReplaceHole", target!, receiver, [target!], null, before, after);
            }
        }
        return null;
    }

    private static string? Variant(DeclarationSyntax feature, string type) =>
        feature.Type.Name.Text == type && feature.Type.Arguments is [{ Name: null, Default: null } argument]
            ? FirmamentSyntaxValues.Reference(argument.Value) : null;

    private static IReadOnlyList<FirmamentV2SourceSpan> NamedMeridianRounds(DeclarationSyntax revolve,
        IReadOnlyList<DeclarationSyntax> members, IReadOnlyList<string> targets)
    {
        var profileName = revolve.Body?.Statements.OfType<FieldSyntax>()
            .FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Profile"))?.Value as ReferenceSyntax;
        var profiles = members.Where(d => d.Type.Name.Text == "Profile" && d.Name?.Text == profileName?.Name.Text).ToArray();
        if (profiles is not [var profile]) return [];

        var edits = new Dictionary<string, FirmamentV2SourceSpan>(StringComparer.Ordinal);
        foreach (var loop in profile.Body?.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Loop") ?? [])
        foreach (var expression in loop.Body?.Statements.OfType<ExpressionStatementSyntax>() ?? [])
        {
            var stage = expression.Value;
            while (stage is BinarySyntax { Operator: BinaryOperator.Pipeline } pipe)
            {
                if (pipe.Right is AliasSyntax { Value: CallSyntax { Target: ReferenceSyntax { Name.Text: "Round" } } } alias
                    && targets.Contains(alias.Name.Text))
                {
                    var start = pipe.Left.Span.Start + pipe.Left.Span.Length;
                    if (!edits.TryAdd(alias.Name.Text, new(start, pipe.Span.Start + pipe.Span.Length - start))) return [];
                }
                stage = pipe.Left;
            }
        }
        return edits.Values.ToArray();
    }

    private static string Mask(string source, FirmamentV2SourceSpan span)
    {
        var blank = new string(source.AsSpan(span.Start, span.Length).ToArray().Select(ch => ch is '\r' or '\n' ? ch : ' ').ToArray());
        return source.Remove(span.Start, span.Length).Insert(span.Start, blank);
    }

    internal static string? ValidateEdit(Request request, FirmamentV2ParseResult before, FirmamentV2ParseResult after)
    {
        if (before.Document is { } document
            && (document.Pmi is { Count: > 0 } || document.PmiBlock?.Records.Count > 0))
            return "PMI rebinding across a native feature edit is not qualified.";

        if (request.ProfileRound)
        {
            if (before.BoundRevolve is not { } revolve || after.BoundRevolve?.Name != request.Body
                || !request.Targets.All(target => revolve.Profile.Loops.SelectMany(l => l.Segments)
                    .Any(segment => segment.Name == target)))
                return "The named round did not bind to the revolve's profile.";
            return null;
        }

        if (request.Longitudinal)
        {
            if (before.BoundProfile is not { } profile || after.BoundProfile is null)
                return "The named longitudinal finish must belong to a resolved profile extrusion.";
            var finishes = ProfileLongitudinalEdgeFinish.ApplyAll(before.BoundSource ?? request.Predecessor, profile, request.Body);
            return finishes.Profile is not null && request.Targets.All(target => finishes.Finishes.Any(finish => finish.Name == target))
                ? null : finishes.Diagnostic ?? "The named finish did not bind to the extrusion.";
        }
        if (request.Kind is "Round" or "Chamfer") return null;
        if (request.Kind == "Groove")
        {
            if (before.BoundBoundaryComposition?.Meridian is { } startingMeridian)
                return ValidateAxialGroove(request, startingMeridian, after.BoundBoundaryComposition?.Meridian);
            if (before.Document is not { } startingDocument || after.Document is not { } remainingDocument
                || startingDocument.Solids is not [{ Name: var host, Cylinder: not null }] || host != request.Body
                || startingDocument.PathFeatures.Count(f => f.Host == host && f.Feature.Name == request.Target && !f.Feature.Add) != 1)
                return "The target must resolve to a named circumferential groove on a Cylinder.";
            return startingDocument.PathFeatures.Where(f => f.Feature.Name != request.Target).SequenceEqual(remainingDocument.PathFeatures)
                ? null : "Suppressing the groove changes another path feature.";
        }

        if (before.BoundComposition?.Feature is not { } starting || after.BoundComposition?.Feature is not { } remaining
            || starting.Name != request.Body || remaining.Name != request.Body)
            return "The feature must belong to the bound prismatic Compose.";

        string? id = null;
        if (request.Kind == "Cut")
        {
            if (starting.Operations.Count(SuppressesOperation) != request.Targets.Count)
                return "Each selected cut must bind to a named prismatic Remove operation.";
        }
        else if (request.IsReplacement)
        {
            var original = (starting.CountersinkHoles ?? []).SingleOrDefault(h => h.Name == request.Target);
            var shaft = (remaining.ShaftHoles ?? []).SingleOrDefault(h => h.Name == request.Target);
            if (original is null || shaft is null
                || (original.CenterX, original.CenterY, original.Diameter, original.From, original.To, original.SupportSpan, original.ParentSupport)
                    != (shaft.CenterX, shaft.CenterY, shaft.Diameter, shaft.From, shaft.To, shaft.SupportSpan, shaft.ParentSupport))
                return "A countersink-to-shaft replacement must preserve the bore's center, diameter, support and axial span.";
            id = original.StableId;
        }
        else if (request.Kind == "Hole")
        {
            var hole = (starting.ShaftHoles ?? []).SingleOrDefault(h => h.Name == request.Target);
            if (hole is null || !EnclosesHole(request.Within!, starting.Placement, hole))
                return "Choose within bounds spanning the hole's two stations and enclosing its full radius with positive clearance.";
            id = hole.StableId;
        }
        else
        {
            var boss = (starting.Bosses ?? []).SingleOrDefault(b => b.Name == request.Target);
            if (boss is null) return "The named boss did not bind to the Compose.";
            id = boss.StableId;
        }

        if (!starting.Operations.Where(o => !SuppressesOperation(o)).SequenceEqual(remaining.Operations.Where(o => !request.IsReplacement || o.SemanticFeatureId != id))
            || !(starting.ShaftHoles ?? []).Where(h => h.StableId != id).SequenceEqual((remaining.ShaftHoles ?? []).Where(h => !request.IsReplacement || h.StableId != id))
            || !(starting.CountersinkHoles ?? []).Where(h => h.StableId != id).SequenceEqual(remaining.CountersinkHoles ?? [])
            || !(starting.Bosses ?? []).Where(b => b.StableId != id).SequenceEqual(remaining.Bosses ?? [])
            || !starting.FaceHoles.SequenceEqual(remaining.FaceHoles)
            || !starting.PlanarCapAdditions.SequenceEqual(remaining.PlanarCapAdditions)
            || !starting.PlanarBlindDrills.SequenceEqual(remaining.PlanarBlindDrills))
            return "The edit changes the support or extent of another feature.";
        return null;

        bool SuppressesOperation(PrismaticProfileOperation operation) => request.Kind == "Cut"
            ? operation.Intent == PrismaticProfileIntent.Remove && operation.SemanticFeatureKind is null && request.Targets.Contains(operation.Name)
            : operation.SemanticFeatureId == id;
    }

    private static bool EnclosesHole(ThroughHoleEditBounds bounds, PrismaticProfilePlacement placement, PrismaticShaftHoleFeature hole)
    {
        const double tolerance = 1e-7;
        if (!placement.TryResolveConstructionPlane(out var frame, out _) || frame is null) return false;
        var start = frame.ToWorld((hole.CenterX, hole.CenterY), hole.From);
        var end = frame.ToWorld((hole.CenterX, hole.CenterY), hole.To);
        var axis = frame.AxisZ.ToVector();
        return Spans(bounds.Min.X, bounds.Max.X, start.X, end.X, axis.X)
            && Spans(bounds.Min.Y, bounds.Max.Y, start.Y, end.Y, axis.Y)
            && Spans(bounds.Min.Z, bounds.Max.Z, start.Z, end.Z, axis.Z);

        bool Spans(double min, double max, double from, double to, double normal)
        {
            if (!double.IsFinite(min) || !double.IsFinite(max) || min >= max) return false;
            if (Math.Abs(normal) >= 1 - 1e-12)
                return Math.Abs(min - Math.Min(from, to)) <= tolerance && Math.Abs(max - Math.Max(from, to)) <= tolerance;
            var radius = hole.Diameter / 2 * Math.Sqrt(1 - normal * normal);
            return min + tolerance < Math.Min(from, to) - radius && max - tolerance > Math.Max(from, to) + radius;
        }
    }
}
