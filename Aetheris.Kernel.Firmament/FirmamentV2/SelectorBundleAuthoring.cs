using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static class SelectorBundleAuthoring
{
    internal const string Prefix = "firmament-selector-";
    internal enum Shape { Hole, Entry, Exit, Wall }
    internal sealed record Hole(string Identity, string Name);
    internal sealed record Selection(Shape Shape, IReadOnlyList<Hole> Holes);
    internal sealed record Fillet(string Host, string Name, Hole Hole, Shape Rim, double Radius, FirmamentV2SourceSpan? Span, bool Chamfer = false);
    internal sealed record Wall(string Name, Hole Hole, FirmamentV2SourceSpan? Span);
    internal sealed record Result(string Source, IReadOnlyList<Fillet> RimFillets, IReadOnlyList<Wall> Walls,
        IReadOnlyList<FirmamentV2ValidationDiagnostic> Diagnostics);

    internal static Result? Bind(string source, string authoredSource, FirmamentCompileTimeValues scalars,
        IReadOnlyList<FirmamentV2FeatureInvocation> invocations)
    {
        if (!source.Contains("Selection", StringComparison.Ordinal) && !(source.Contains("EdgeFinish", StringComparison.Ordinal)
            && (source.Contains("Entry", StringComparison.Ordinal) || source.Contains("Exit", StringComparison.Ordinal)))) return null;
        var syntax = FirmamentSyntaxParser.Parse(source).Document;
        var roots = syntax.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text is "Model" or "Struct"
            && d.Body is not null && d.Modifiers.All(m => m.Name.Text is not ("Concept" or "Template"))).ToArray();
        var all = FirmamentSyntaxTraversal.Declarations(syntax).Where(d => d.Type.Name.Text == "Selection" && d.Initializer is not null).ToArray();
        if (all.Length == 0 && roots.Length != 1) return null;
        var origins = new FirmamentSyntaxOrigins(FirmamentSyntaxParser.Parse(authoredSource).Document, syntax);
        var diagnostics = new List<FirmamentV2ValidationDiagnostic>();
        var edits = new List<(FirmamentV2SourceSpan Span, string Text)>();
        var declarations = new Dictionary<string, DeclarationSyntax>(StringComparer.Ordinal);
        var selections = new Dictionary<string, Selection>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var walls = new List<Wall>();
        var fillets = new List<Fillet>();
        var candidates = invocations.Where(i => i.IdentityKind == "KeyedPattern" && i.ReturnType == "Hole<Shaft>"
                && i.ResultIdentity is not null && i.GeneratedResults.Count == 1)
            .Select(i => new Hole(i.GeneratedResults[0], i.ResultIdentity!)).Distinct()
            .ToLookup(h => h.Identity, StringComparer.Ordinal);

        void Error(string code, string message, FirmamentV2SourceSpan span)
        {
            var location = origins.Find(span);
            diagnostics.Add(new(Prefix + code, "error", message)
                { SourceSpan = location, IsOriginalSource = location is not null, Stage = "Selection binding" });
        }
        void Remove(FirmamentV2SourceSpan span) =>
            edits.Add((span, new string(source.AsSpan(span.Start, span.Length).ToArray().Select(c => c is '\r' or '\n' ? c : ' ').ToArray())));

        Selection? Named(string name, FirmamentV2SourceSpan span)
        {
            if (selections.TryGetValue(name, out var existing)) return existing;
            if (!declarations.TryGetValue(name, out var declaration)) return null;
            if (active.Count >= FirmamentV2FeatureExpansion.MaximumDepth)
            {
                Error("depth", "The selection dependency chain exceeds the compile-time expansion depth.", span);
                return null;
            }
            if (!active.Add(name))
            {
                Error("cycle", $"Selection '{name}' refers to itself through another selection.", span);
                return null;
            }
            var value = BindValue(declaration.Initializer!, declaration.Span);
            active.Remove(name);
            if (value is not null) selections.Add(name, value);
            return value;
        }

        Selection? BindValue(ExpressionSyntax expression, FirmamentV2SourceSpan owner)
        {
            Selection? Bad(string code, string message)
            {
                Error(code, message, origins.Find(expression.Span) is null ? owner : expression.Span);
                return null;
            }
            if (expression is ReferenceSyntax reference && declarations.ContainsKey(reference.Name.Text))
                return Named(reference.Name.Text, owner);
            if (expression is MemberSyntax member)
            {
                var identity = FirmamentSyntaxValues.Reference(member);
                if (identity is not null && candidates[identity].ToArray() is [var hole])
                    return new(Shape.Hole, [hole]);
                if (member.Member.Text is not ("Entry" or "Exit" or "Wall"))
                    return Bad("unknown-member", $"'{identity}' is not a keyed shaft-hole member in this body.");
                var parent = BindValue(member.Target, owner);
                if (parent is null) return null;
                if (parent.Shape != Shape.Hole)
                    return Bad("role", $"Role '{member.Member.Text}' requires a hole bundle.");
                return new(Enum.Parse<Shape>(member.Member.Text), parent.Holes);
            }
            if (expression is MatchSyntax match)
            {
                var branches = match.Arms.Select(arm => BindValue(arm.Value, owner)).ToArray();
                if (branches.Any(branch => branch is null)) return null;
                // The ordinary choice binder checks all arm types and the finite
                // domain. The opaque values below represent already bound roles.
                var inputs = new Dictionary<string, FirmamentCompileTimeValues.ChoiceInput>(StringComparer.Ordinal);
                var arms = match.Arms.Select((arm, index) =>
                {
                    var key = "#selector-arm-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var value = new ReferenceSyntax(new(key, arm.Value.Span), arm.Value.Span);
                    inputs.Add(key, new("Selector" + branches[index]!.Shape, value));
                    return arm with { Value = value };
                }).ToArray();
                var choiceCodes = new List<string>();
                var before = scalars.Diagnostics.Count;
                var selected = scalars.ResolveChoices(match with { Arms = arms }, choiceCodes, inputs);
                if (selected is ReferenceSyntax chosen)
                {
                    var index = Array.FindIndex(arms, arm => arm.Value is ReferenceSyntax value && value.Name.Text == chosen.Name.Text);
                    if (index >= 0) return branches[index];
                }
                foreach (var choice in scalars.Diagnostics.Skip(before))
                    Error("match", choice.Message, choice.SourceSpan is { } span && origins.Find(span) is not null ? span : owner);
                return diagnostics.Count == 0 ? Bad("match", "The selector match could not choose an arm.") : null;
            }
            if (expression is CallSyntax { Target: ReferenceSyntax function } call && function.Name.Text is "AnyOf" or "AllOf" or "Except")
            {
                if (call.Arguments.Count < 2 || call.Arguments.Any(argument => argument.Name is not null || argument.Default is not null))
                    return Bad("set-arguments", $"{function.Name.Text} takes two or more positional selections.");
                var operands = call.Arguments.Select(argument => BindValue(argument.Value, owner)).ToArray();
                if (operands.Any(operand => operand is null)) return null;
                var first = operands[0]!;
                if (first.Shape == Shape.Hole || operands.Any(operand => operand!.Shape != first.Shape))
                    return Bad("set-kind", $"{function.Name.Text} requires selections of the same topology kind. Choose a role on each hole.");
                var holes = first.Holes.AsEnumerable();
                foreach (var next in operands.Skip(1))
                    holes = function.Name.Text switch
                    {
                        "AnyOf" => holes.Union(next!.Holes),
                        "AllOf" => holes.Intersect(next!.Holes),
                        _ => holes.Except(next!.Holes),
                    };
                return new(first.Shape, holes.ToArray());
            }
            return Bad("expression", "Expected a keyed hole, a named Selection, or a selection expression.");
        }

        if (roots is not [var root] || all.Any(d => !root.Body!.Statements.Contains(d)))
        {
            foreach (var declaration in all)
                Error("scope", "Declare selection expressions in the owning mechanical Model or Struct.", declaration.Span);
            return new(source, [], [], diagnostics);
        }
        foreach (var declaration in all)
        {
            var name = declaration.Name?.Text;
            if (name is null || declaration.Body is not null || declaration.Modifiers.Count != 0 || declaration.Clauses.Count != 0
                || declaration.Type.Arguments.Count != 0 || declaration.Annotation is not null || declaration.HasParameterList
                || !declarations.TryAdd(name, declaration)
                || root.Body!.Statements.OfType<DeclarationSyntax>().Any(d => d != declaration && d.Type.Name.Text == "Selection"
                    && d.Initializer is null && d.Name?.Text == name))
                Error("declaration", "An expression Selection needs a unique name and an initializer.", declaration.Span);
            Remove(declaration.Span);
        }
        if (diagnostics.Count > 0) return new(source, [], [], diagnostics);
        foreach (var (name, declaration) in declarations) _ = Named(name, declaration.Span);
        if (diagnostics.Count > 0) return new(source, [], [], diagnostics);

        bool UsesSelection(ExpressionSyntax expression) => FirmamentSyntaxTraversal.Expressions(expression).Any(value =>
            value is ReferenceSyntax reference && declarations.ContainsKey(reference.Name.Text));
        foreach (var owner in root.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text is "Modify" or "Pmi"))
        {
            var statements = owner.Body?.Statements ?? [];
            var removed = new List<FirmamentV2SourceSpan>();
            foreach (var consumer in statements.OfType<DeclarationSyntax>())
            {
                var fields = consumer.Body?.Statements.OfType<FieldSyntax>().ToArray() ?? [];
                var target = fields.FirstOrDefault(field => FirmamentSyntaxFields.SameField(field.Name.Text, "Target"));
                if (target is null) continue;
                var isFillet = owner.Type.Name.Text == "Modify" && consumer.Type.Name.Text == "EdgeFinish"
                    && consumer.Type.Arguments is [{ Value: ReferenceSyntax { Name.Text: "Fillet" or "Chamfer" } }];
                var isChamfer = isFillet && consumer.Type.Arguments[0].Value is ReferenceSyntax { Name.Text: "Chamfer" };
                var value = UsesSelection(target.Value) ? BindValue(target.Value, target.Span)
                    : isFillet ? NamedShaftRim(root, owner, target.Value) : null;
                if (value is null) continue;
                if (isFillet)
                {
                    var radius = fields.Where(field => FirmamentSyntaxFields.SameField(field.Name.Text, isChamfer ? "Distance" : "Radius")).ToArray();
                    if (value.Shape is not (Shape.Entry or Shape.Exit) || value.Holes is not [var hole] || owner.Name is null
                        || consumer.Name is null || fields.Length != 2 || consumer.Body!.Statements.Count != 2 || radius.Length != 1
                        || !FirmamentSyntaxValues.TryMeasure(scalars.NominalExpression(radius[0].Value), "mm", out var distance)
                        || !double.IsFinite(distance) || distance <= 0
                        || fillets.Any(f => f.Name == consumer.Name.Text || f.Hole == hole && f.Rim == value.Shape))
                    {
                        Error("fillet", $"Give each finish a unique name, a distinct hole entry or exit loop, and a positive {(isChamfer ? "distance" : "radius")}.", target.Value.Span);
                        continue;
                    }
                    fillets.Add(new(owner.Name.Text, consumer.Name.Text, hole, value.Shape, distance, origins.Find(target.Value.Span), isChamfer));
                    removed.Add(consumer.Span);
                }
                else if (owner.Type.Name.Text == "Pmi" && consumer.Type.Name.Text == "HoleDiameter" && consumer.Name is not null)
                {
                    if (value.Shape != Shape.Wall || value.Holes is not [var wall])
                    {
                        Error("pmi", "A selector HoleDiameter requires the shaft wall of one hole.", target.Value.Span);
                        continue;
                    }
                    walls.Add(new(consumer.Name.Text, wall, origins.Find(target.Value.Span)));
                    edits.Add((target.Value.Span, FirmamentV2HoleWallSelector.Format(wall.Name)));
                }
                else Error("consumer", "This selection requires a fillet target or a HoleDiameter target.", target.Value.Span);
            }
            if (removed.Count > 0 && removed.Count == statements.Count) Remove(owner.Span);
            else foreach (var span in removed) Remove(span);
        }
        if (edits.Count == 0 && diagnostics.Count == 0) return null;
        foreach (var edit in edits.OrderByDescending(edit => edit.Span.Start))
            source = source.Remove(edit.Span.Start, edit.Span.Length).Insert(edit.Span.Start, edit.Text);
        return new(source, fillets, walls, diagnostics);
    }

    private static Selection? NamedShaftRim(DeclarationSyntax model, DeclarationSyntax owner, ExpressionSyntax target)
    {
        if (owner.Name is null
            || target is not MemberSyntax { Target: ReferenceSyntax hole, Member.Text: "Entry" or "Exit" } rim)
            return null;
        var compose = model.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d =>
            d.Type.Name.Text == "Compose" && d.Name?.Text == owner.Name.Text);
        if (compose?.Body?.Statements.OfType<DeclarationSyntax>().Any(d => d.Type.Name.Text == "Hole"
            && d.Name?.Text == hole.Name.Text && d.Type.Arguments is [{ Value: ReferenceSyntax { Name.Text: "Shaft" } }]) != true)
            return null;
        return new(Enum.Parse<Shape>(rim.Member.Text), [new(hole.Name.Text, hole.Name.Text)]);
    }
}
