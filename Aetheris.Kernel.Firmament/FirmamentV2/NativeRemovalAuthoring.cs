using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static class NativeRemovalAuthoring
{
    internal sealed record Request(string Kind, string Name, string Body, string Target, ThroughHoleEditBounds? Within,
        string Predecessor, string? Successor);

    internal static Request? Bind(string source, List<string> diagnostics, SyntaxParseResult? syntax = null)
    {
        if (!source.Contains("Remove", StringComparison.Ordinal)) return null;
        syntax ??= FirmamentSyntaxParser.Parse(source);
        var declarations = FirmamentV2Parser.MechanicalDeclarations(syntax.Document.Statements)
            .Where(item => item.Type.Name.Text == "Remove" && item.Type.Arguments.Count > 0).ToArray();
        if (declarations.Length == 0) return null;
        diagnostics.AddRange(syntax.Diagnostics.Select(diagnostic => diagnostic.Code + ": " + diagnostic.Message));
        if (declarations is not [var declaration] || declaration.Type.Arguments is not [{ Name: null, Default: null } policy]
            || declaration.Name is null || declaration.Body is null || declaration.Modifiers.Count != 0
            || declaration.Clauses.Count != 0 || declaration.HasParameterList || declaration.Initializer is not null
            || declaration.Annotation is not null || declaration.ResultType is not null || declaration.Occurrence)
            return Fail("Use one named Remove<Hole>, Remove<Boss> or Remove<Round> declaration.");
        var kind = FirmamentSyntaxValues.Reference(policy.Value);
        if (kind is not ("Hole" or "Boss" or "Round"))
            return Fail("The removal policy must be Hole, Boss or Round.");
        var model = syntax.Document.Statements.OfType<DeclarationSyntax>().SingleOrDefault(root => root.Type.Name.Text == "Model"
            && root.Body?.Statements.Contains(declaration) == true);
        if (model?.Body?.Statements.LastOrDefault() != declaration)
            return Fail("Place the removal at the end of its Model, after the starting body's construction.");

        var fields = new FirmamentSyntaxFields(declaration, diagnostics);
        var expression = fields.Take("Target");
        string? body = null;
        string? target = null;
        var selectsSide = kind == "Round" && expression is CallSyntax;
        if (selectsSide && expression is CallSyntax
            { Target: MemberSyntax { Target: ReferenceSyntax host, Member.Text: "Side" },
              Arguments: [{ Name: null, Default: null, Value: LiteralSyntax { Kind: LiteralKind.String } segment }] })
        {
            body = host.Name.Text;
            target = FirmamentSyntaxValues.Reference(segment);
        }
        else if (expression is MemberSyntax { Target: ReferenceSyntax owner } member)
        {
            body = owner.Name.Text;
            target = member.Member.Text;
        }
        if (body is null || string.IsNullOrWhiteSpace(target))
            return Fail("Target a named Body.Feature or use Body.Side(\"profile:...\") for a round.");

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
        if (selectsSide) return new(kind, declaration.Name.Text, body, target, within, predecessor, null);

        var members = model.Body.Statements.OfType<DeclarationSyntax>().ToArray();
        var hosts = members.Where(d => d.Name?.Text == body && d.Type.Name.Text == (kind == "Round" ? "Extrude" : "Compose")).ToArray();
        if (hosts.Length != 1) return Reject("The target must belong to a single named Compose or Extrude in the same Model.");
        var containers = kind == "Round" ? members.Where(d => d.Type.Name.Text == "Modify" && d.Name?.Text == body) : hosts;
        var targets = containers.SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? [])
            .Where(d => d.Name?.Text == target).ToArray();
        if (targets is not [var feature] || !MatchesKind(feature))
            return Reject($"'{body}.{target}' does not name an authored {kind} on that body.");

        var successor = Mask(predecessor, feature.Span);
        if (kind == "Round")
        {
            var container = containers.Single(d => d.Body!.Statements.Contains(feature));
            if (container.Body!.Statements.Count == 1) successor = Mask(predecessor, container.Span);
        }
        return new(kind, declaration.Name.Text, body, target, within, predecessor, successor);

        bool MatchesKind(DeclarationSyntax feature)
        {
            var variant = feature.Type.Arguments is [{ Name: null, Default: null } argument]
                ? FirmamentSyntaxValues.Reference(argument.Value) : null;
            return kind switch
            {
                "Hole" => feature.Type.Name.Text == "Hole" && variant == "Shaft",
                "Boss" => feature.Type.Name.Text == "Boss" && feature.Type.Arguments.Count == 0,
                _ => ProfileLongitudinalEdgeFinish.IsLongitudinal(feature) && variant == "Fillet",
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

    private static string Mask(string source, FirmamentV2SourceSpan span)
    {
        var blank = new string(source.AsSpan(span.Start, span.Length).ToArray().Select(ch => ch is '\r' or '\n' ? ch : ' ').ToArray());
        return source.Remove(span.Start, span.Length).Insert(span.Start, blank);
    }

    internal static string? ValidateSuppression(Request request, FirmamentV2ParseResult before, FirmamentV2ParseResult after)
    {
        if (before.Document is { } document
            && (document.Pmi is { Count: > 0 } || document.PmiBlock?.Records.Count > 0))
            return "PMI rebinding across a native removal is not qualified.";

        if (request.Kind == "Round")
        {
            if (before.BoundProfile is not { } profile || after.BoundProfile is null)
                return "The named longitudinal fillet must belong to a resolved profile extrusion.";
            var finishes = ProfileLongitudinalEdgeFinish.ApplyAll(before.BoundSource ?? request.Predecessor, profile, request.Body);
            return finishes.Profile is not null && finishes.Finishes.Any(finish => finish.Name == request.Target && finish.Kind == "Fillet")
                ? null : finishes.Diagnostic ?? "The named round did not bind to the extrusion.";
        }

        if (before.BoundComposition?.Feature is not { } starting || after.BoundComposition?.Feature is not { } remaining
            || starting.Name != request.Body || remaining.Name != request.Body)
            return "The feature must belong to the bound prismatic Compose.";

        string id;
        if (request.Kind == "Hole")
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

        if (!starting.Operations.Where(o => o.SemanticFeatureId != id).SequenceEqual(remaining.Operations)
            || !(starting.ShaftHoles ?? []).Where(h => h.StableId != id).SequenceEqual(remaining.ShaftHoles ?? [])
            || !(starting.Bosses ?? []).Where(b => b.StableId != id).SequenceEqual(remaining.Bosses ?? [])
            || !starting.FaceHoles.SequenceEqual(remaining.FaceHoles)
            || !starting.PlanarCapAdditions.SequenceEqual(remaining.PlanarCapAdditions)
            || !starting.PlanarBlindDrills.SequenceEqual(remaining.PlanarBlindDrills))
            return "Suppressing the feature changes the support or extent of another feature.";
        return null;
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
