using System.Collections.Immutable;
using System.Globalization;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>Scoped, finite AST specialization of pure terminal-return Features.
/// Source serialization is the boundary to domain adapters not yet migrated to AST inputs.</summary>
internal static class FirmamentV2FeatureExpansion
{
    internal const string Prefix = "firmament-feature-";
    internal const string DuplicateName = Prefix + "duplicate-name";
    internal const string Unknown = Prefix + "unknown";
    internal const string DuplicateParameter = Prefix + "duplicate-parameter";
    internal const string InvalidParameter = Prefix + "invalid-parameter";
    internal const string ArgumentCount = Prefix + "argument-count";
    internal const string UnknownArgument = Prefix + "unknown-argument";
    internal const string DuplicateArgument = Prefix + "duplicate-argument";
    internal const string ArgumentType = Prefix + "argument-type";
    internal const string MissingReturn = Prefix + "missing-return";
    internal const string MultipleReturns = Prefix + "multiple-returns";
    internal const string ReturnType = Prefix + "return-type";
    internal const string ControlFlowUnsupported = Prefix + "control-flow-unsupported";
    internal const string Recursion = Prefix + "recursion";
    internal const string LocalType = Prefix + "local-type";
    internal const string LocalDuplicate = Prefix + "local-duplicate";
    internal const string UnsupportedBody = Prefix + "body-unsupported";
    internal const int MaximumDepth = 64;
    internal const int MaximumInvocations = 4096;
    internal const int MaximumOutputCharacters = 4 * 1024 * 1024;

    private sealed record PatternRecord(ExpressionSyntax Value, string Type, IReadOnlyDictionary<string, string> Fields,
        string Identity, bool Keyed, string Binder, FirmamentV2SourceSpan? RowSpan);
    private sealed record Variant(DeclarationSyntax Source, CallSyntax Call, Definition Producer, IReadOnlySet<string> Overrides);
    private sealed record Definition(DeclarationSyntax Syntax, FirmamentBindingScope Scope, string ResultType,
        ReturnSyntax Return, IReadOnlyList<DeclarationSyntax> Locals, IReadOnlyList<DeclarationSyntax> Construction);
    internal sealed record Result(string Source, IReadOnlyList<FirmamentV2FeatureDefinition> Definitions,
        IReadOnlyList<FirmamentV2FeatureInvocation> Invocations, FirmamentV2FeatureExpansionMetrics Metrics)
    {
        internal DocumentSyntax? Document { get; init; }
        internal IReadOnlyList<FirmamentV2ValidationDiagnostic> Diagnostics { get; init; } = [];
        internal IReadOnlyList<FirmamentV2CanonicalPatternDecl> RecordPatterns { get; init; } = [];
        internal IReadOnlyDictionary<int, IReadOnlyDictionary<string, IReadOnlyList<FirmamentV2InputOrigin>>> ResultInputs { get; init; }
            = new Dictionary<int, IReadOnlyDictionary<string, IReadOnlyList<FirmamentV2InputOrigin>>>();
    }

    internal static Result? Expand(string source, List<string> diagnostics, FirmamentCompileTimeValues? scalars = null,
        string? originalSource = null, IReadOnlySet<string>? domainResults = null,
        IReadOnlyDictionary<string, List<FirmamentV2Capture>>? templateCaptures = null)
    {
        var parsed = FirmamentSyntaxParser.Parse(source);
        var declarations = FirmamentSyntaxTraversal.Declarations(parsed.Document)
            .Where(d => d.Type.Name.Text == "Feature" && d.ResultType is not null).ToArray();
        if (declarations.Length == 0) return new(source, [], [], new(0, 0, 0, "BoundedSourceOrder")) { Document = parsed.Document };
        var located = new List<FirmamentV2ValidationDiagnostic>();
        var unchanged = originalSource is null || originalSource == source;
        var origins = new FirmamentSyntaxOrigins(unchanged ? parsed.Document : FirmamentSyntaxParser.Parse(originalSource!).Document, parsed.Document);
        FirmamentV2SourceSpan? OriginalSpan(FirmamentV2SourceSpan span) => unchanged ? span : origins.Find(span);
        FirmamentV2SourceSpan? OriginalDefinition(DeclarationSyntax d)
        {
            return OriginalSpan(d.Span);
        }
        void Error(string code, string message, FirmamentV2SourceSpan span, DeclarationSyntax? definition = null,
            string? application = null, IReadOnlyList<FirmamentV2InputOrigin>? inputs = null)
        {
            diagnostics.Add(code);
            var invocation = origins.Find(span);
            var anchor = invocation ?? (definition is null ? null : OriginalDefinition(definition));
            var diagnostic = new FirmamentV2ValidationDiagnostic(code, "fatal", message, Target: definition?.Name?.Text)
            {
                SourceFile = unchanged || anchor is not null ? "inline" : "inline#pre-feature-expansion",
                SourceSpan = unchanged ? span : anchor ?? span, IsOriginalSource = unchanged || anchor is not null, Stage = "Feature binding",
                LocationNote = anchor is not null && !unchanged ? invocation is not null ? "Location identifies the original Feature use." : "Location identifies the original Feature definition; its invocation is in expanded source."
                    : unchanged ? null : "Location is in the input to Feature expansion; original-file mapping is unavailable."
            };
            located.Add(application is null ? diagnostic : FirmamentInputProvenance.Locate(
                diagnostic with { FieldName = inputs?.FirstOrDefault()?.Input }, application, inputs ?? [], OriginalSpan(span)));
        }
        Result? Failure()
        {
            scalars?.AddExpansionDiagnostics(located);
            return null;
        }
        bool Failed() => located.Count > 0 || diagnostics.Any(d => d.StartsWith(Prefix, StringComparison.Ordinal));
        if (!parsed.IsSuccess)
        {
            foreach (var d in parsed.Diagnostics) { diagnostics.Add(d.Code); located.Add(d); }
            return Failure();
        }
        var scopes = new Dictionary<DeclarationSyntax, FirmamentBindingScope>(ReferenceEqualityComparer.Instance);
        var bodies = new Dictionary<BlockSyntax, FirmamentBindingScope>(ReferenceEqualityComparer.Instance);
        var definitions = new Dictionary<DeclarationSyntax, Definition>(ReferenceEqualityComparer.Instance);
        var root = new FirmamentBindingScope(null, "document");
        void Collect(IReadOnlyList<StatementSyntax> statements, FirmamentBindingScope scope)
        {
            foreach (var mapping in statements.OfType<MappingSyntax>()) Collect([mapping.Value], scope);
            foreach (var d in statements.OfType<DeclarationSyntax>())
            {
                scopes[d] = scope;
                var kind = d.Type.Name.Text == "Feature" && d.ResultType is not null ? "Feature" : d.Type.Name.Text;
                if (d.Name is not null && !scope.Declare(kind, d) && kind == "Feature")
                    Error(DuplicateName + ":" + d.Name.Text, $"Duplicate Feature '{d.Name.Text}' in {scope.Identity}.", d.Span, d);
            }
            foreach (var d in statements.OfType<DeclarationSyntax>().Where(d => d.Body is not null))
            {
                var child = new FirmamentBindingScope(scope, scope.Identity + "/" + d.Type.Name.Text + " " + d.Name?.Text);
                bodies[d.Body!] = child; Collect(d.Body!.Statements, child);
            }
        }
        Collect(parsed.Document.Statements, root);
        foreach (var d in declarations)
        {
            var name = d.Name?.Text ?? "<unnamed>"; var resultType = TypeName(d.ResultType!);
            if (!AllowedResult(resultType) && domainResults?.Contains(resultType) != true) Error(ReturnType + $":{name}:unsupported-{resultType}", $"Feature '{name}' cannot return {resultType}; expected a supported engineering result admitted by its consuming domain.", d.Span, d);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in d.Parameters)
                if (p.Name is null || p.Value is not ReferenceSyntax)
                    Error(InvalidParameter + ":" + name, $"Feature '{name}' expects named typed parameters.", p.Span, d);
                else if (!names.Add(p.Name.Text)) Error(DuplicateParameter + $":{name}:{p.Name.Text}", $"Duplicate parameter '{p.Name.Text}' in Feature '{name}'.", p.Span, d);
            if (d.Body is null || d.Name is null || d.Annotation is not null || d.Clauses.Count > 0 || d.Modifiers.Count > 0 || d.Initializer is not null
                || d.Type.Span.Length > d.Type.Name.Span.Length || d.Occurrence || d.Target is not null || !d.HasParameterList)
            { Error(UnsupportedBody + ":" + name, $"Feature '{name}' expects a non-generic name(parameters) definition, a body and terminal return; header placement and initialization clauses are not admitted.", d.Span, d); continue; }
            var returns = d.Body.Statements.OfType<ReturnSyntax>().ToArray();
            if (returns.Length != 1)
            { Error((returns.Length == 0 ? MissingReturn : MultipleReturns) + ":" + name, $"Feature '{name}' must have exactly one terminal return.", d.Span, d); continue; }
            if (!ReferenceEquals(returns[0], d.Body.Statements.Last()))
                Error(UnsupportedBody + ":" + name + ":return-must-be-terminal", $"Feature '{name}' has statements after its return.", returns[0].Span, d);
            var locals = new List<DeclarationSyntax>(); var construction = new List<DeclarationSyntax>();
            foreach (var statement in d.Body.Statements.Where(s => s is not ReturnSyntax))
            {
                if (statement is DeclarationSyntax { Type.Name.Text: "let", Name: not null, Annotation: ReferenceSyntax, Initializer: not null, Body: null,
                    Parameters.Count: 0, Modifiers.Count: 0, Clauses.Count: 0, ResultType: null, Occurrence: false, HasParameterList: false } local
                    && local.Type.Span.Length == local.Type.Name.Span.Length) locals.Add(local);
                else if (statement is DeclarationSyntax { Body: not null, Name: not null, HasParameterList: false } c && c.Type.Name.Text is "Point2" or "Line2" or "CubicBezier2" or "Circle2" or "RoundedRect2" or "Rect2" or "Profile") construction.Add(c);
                else { Error(UnsupportedBody + ":" + name, $"Unsupported statement in Feature '{name}'; use typed immutable let values and admitted private construction before return.", statement.Span, d); continue; }
                var localName = ((DeclarationSyntax)statement).Name!.Text;
                if (!names.Add(localName)) Error(LocalDuplicate + $":{name}:{localName}", $"Duplicate local name '{localName}' in Feature '{name}'.", statement.Span, d);
            }
            definitions[d] = new(d, scopes[d], resultType, returns[0], locals, construction);
        }
        foreach (var definition in definitions.Values)
        {
            var returned = definition.Return.Value;
            if (scalars is not null)
            {
                var inputs = definition.Syntax.Parameters.Where(p => p.Name is not null).ToDictionary(p => p.Name!.Text,
                    p => new FirmamentCompileTimeValues.ChoiceInput(TypeName(p.Value), new ReferenceSyntax(p.Name!, p.Name!.Span)), StringComparer.Ordinal);
                foreach (var local in definition.Locals) inputs[local.Name!.Text] = new(TypeName(local.Annotation!), local.Initializer!);
                var before = scalars.Diagnostics.Count;
                foreach (var value in definition.Syntax.Parameters.Select(p => p.Default).OfType<ExpressionSyntax>()
                    .Concat(definition.Locals.Select(l => l.Initializer!)).Append(returned))
                    _ = scalars.ResolveChoices(value, diagnostics, inputs, select: false);
                scalars.LocateChoiceErrors(before, OriginalDefinition(definition.Syntax), "Location identifies the original enclosing Feature definition; its body was checked before expansion.");
            }
            if (returned is ObjectSyntax { Name: not null })
                Error(UnsupportedBody + ":" + definition.Syntax.Name!.Text + ":named-return", "A return constructor is unnamed. Name its consuming invocation with Feature name = Recipe(arguments).", returned.Span, definition.Syntax);
            else if (returned is CallSyntax { Target: ReferenceSyntax call })
            {
                if (definition.Scope.Resolve("Feature", call.Name.Text) is not { } target || !definitions.TryGetValue(target, out var nested))
                    Error(Unknown + ":" + call.Name.Text, $"Feature '{call.Name.Text}' is not visible from definition '{definition.Syntax.Name!.Text}'.", returned.Span, definition.Syntax);
                else if (!SameType(definition.ResultType, nested.ResultType))
                    Error(ReturnType + $":{definition.Syntax.Name!.Text}:expected-{definition.ResultType}:actual-{nested.ResultType}", "Delegated Feature result does not match the declared return type.", returned.Span, definition.Syntax);
            }
            else if (returned is not ObjectSyntax { Type: not null, Name: null } obj || !SameType(definition.ResultType, TypeName(obj.Type)))
                Error(ReturnType + $":{definition.Syntax.Name!.Text}:expected-{definition.ResultType}", $"Feature '{definition.Syntax.Name!.Text}' must return {definition.ResultType} construction or a Feature with that result type.", returned.Span, definition.Syntax);
        }
        var checkedDefinitions = new HashSet<DeclarationSyntax>(ReferenceEqualityComparer.Instance);
        void CheckCycles(Definition definition, List<Definition> stack)
        {
            if (stack.Contains(definition))
            { Error(Recursion + ":" + string.Join(":", stack.SkipWhile(d => d != definition).Append(definition).Select(d => d.Syntax.Name!.Text)), "Feature calls contain a recursive dependency. Use a finite, acyclic recipe.", definition.Return.Span, definition.Syntax); return; }
            if (stack.Count >= MaximumDepth)
            { Error(Prefix + "depth-limit", $"Feature specialization exceeds depth {MaximumDepth}.", definition.Syntax.Span, definition.Syntax); return; }
            if (!checkedDefinitions.Add(definition.Syntax)) return;
            if (definition.Return.Value is CallSyntax { Target: ReferenceSyntax r }
                && definition.Scope.Resolve("Feature", r.Name.Text) is { } target && definitions.TryGetValue(target, out var nested)) CheckCycles(nested, [.. stack, definition]);
        }
        foreach (var definition in definitions.Values) CheckCycles(definition, []);
        if (Failed()) return Failure();
        var invocations = new List<FirmamentV2FeatureInvocation>(); var ordinal = 0;
        long emittedCharacters = 0;
        var emittedDeclarations = 0;
        var changes = new List<(FirmamentV2SourceSpan Span, string Text)>();
        var replacements = new Dictionary<StatementSyntax, IReadOnlyList<StatementSyntax>>(ReferenceEqualityComparer.Instance);
        var recordPatterns = new List<FirmamentV2CanonicalPatternDecl>();
        var resultInputs = new Dictionary<int, IReadOnlyDictionary<string, IReadOnlyList<FirmamentV2InputOrigin>>>();

        IReadOnlyList<StatementSyntax> ExpandCall(Definition definition, CallSyntax call, FirmamentBindingScope callScope,
            IReadOnlyList<Definition> stack, bool pattern, string? resultName = null, string? patternName = null,
            string? applicationIdentity = null, FirmamentV2ValueOrigin? applicationOrigin = null, string? derivedFrom = null,
            PatternRecord? patternRecord = null, IReadOnlySet<string>? overrides = null, CallSyntax? authoredCall = null,
            IReadOnlyList<FirmamentV2InputOrigin>[]? forwardedArguments = null)
        {
            if (stack.Contains(definition)) { Error(Recursion + ":" + string.Join(":", stack.Append(definition).Select(d => d.Syntax.Name!.Text)), "Recursive Feature invocation is not admitted.", call.Span, definition.Syntax); return []; }
            if (stack.Count >= MaximumDepth || ordinal >= MaximumInvocations)
            { Error(Prefix + "expansion-limit", $"Feature expansion is limited to depth {MaximumDepth} and {MaximumInvocations} invocations; no output was truncated.", call.Span, definition.Syntax); return []; }
            var invocationOrdinal = ordinal++;
            applicationOrigin ??= new(origins.Find(call.Span) is null ? "inline#pre-feature-expansion" : "inline", origins.Find(call.Span) ?? call.Span, definition.Syntax.Name!.Text,
                origins.Find(call.Span) is null ? "Invocation offsets refer to the AST input of Feature expansion; original include/Template mapping is not yet available." : null);
            applicationIdentity ??= callScope.Identity + "/" + (resultName ?? (patternName is not null ? definition.Syntax.Name!.Text
                : definition.Syntax.Name!.Text + "__" + invocationOrdinal.ToString(CultureInfo.InvariantCulture)));
            var environment = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
            var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
            var inputOrigins = new Dictionary<string, IReadOnlyList<FirmamentV2InputOrigin>>(StringComparer.Ordinal);
            var captures = new Dictionary<string, FirmamentV2Capture>(StringComparer.Ordinal);
            IReadOnlyList<FirmamentV2InputOrigin> Dependencies(ExpressionSyntax expression) =>
                FirmamentInputProvenance.References(expression).SelectMany(r => inputOrigins.GetValueOrDefault(r)
                    ?? inputOrigins.GetValueOrDefault(r.Split('.')[0])
                    ?? (captures.TryGetValue(r, out var capture) ? [new(r, "Capture", capture.SourceSpan, capture.Binding)] : []))
                    .Distinct().ToArray();
            void Capture(ExpressionSyntax expression)
            {
                foreach (var reference in FirmamentInputProvenance.References(expression))
                {
                    var rootName = reference.Split('.')[0];
                    if (inputOrigins.ContainsKey(rootName) || definition.Syntax.Parameters.Any(p => p.Name!.Text == rootName)
                        || definition.Locals.Any(l => l.Name!.Text == rootName) || definition.Construction.Any(c => c.Name!.Text == rootName)) continue;
                    if (definition.Scope.Resolve("Static", rootName) is { } declaration)
                    {
                        var binding = (scalars?.DataBindings.FirstOrDefault(s => s.Identity == rootName)?.Name ?? rootName)
                            + reference[rootName.Length..];
                        captures.TryAdd(reference, new(binding, scopes[declaration].Identity + "/" + binding, "Static",
                            OriginalSpan(declaration.Initializer?.Span ?? declaration.Span)));
                    }
                }
            }
            void ArgumentError(string code, string message, string name, FirmamentV2SourceSpan span)
                => Error(code, message, span, definition.Syntax, applicationIdentity, inputOrigins.GetValueOrDefault(name)
                    ?? [new(name, "Argument", OriginalSpan(span))]);
            var supplied = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal); var position = 0;
            for (var index = 0; index < call.Arguments.Count; index++)
            {
                var arg = call.Arguments[index];
                var name = arg.Name?.Text ?? (position < definition.Syntax.Parameters.Count ? definition.Syntax.Parameters[position++].Name!.Text : null);
                var authored = authoredCall?.Arguments[index] ?? arg;
                if (name is null) { ArgumentError(ArgumentCount + ":" + definition.Syntax.Name!.Text, "Too many positional Feature arguments.", "positional argument", authored.Value.Span); continue; }
                if (!definition.Syntax.Parameters.Any(p => p.Name?.Text == name)) { ArgumentError(UnknownArgument + $":{definition.Syntax.Name!.Text}:{name}", $"Unknown Feature argument '{name}'.", name, authored.Value.Span); continue; }
                if (!supplied.TryAdd(name, arg.Value))
                {
                    Error(DuplicateArgument + $":{definition.Syntax.Name!.Text}:{name}", $"Duplicate Feature argument '{name}'.", authored.Span,
                        definition.Syntax, applicationIdentity, [new(name, "Argument", OriginalSpan(authored.Value.Span))]);
                    continue;
                }
                var path = patternRecord is { } row ? FirmamentInputProvenance.References(authored.Value)
                    .FirstOrDefault(r => r == row.Binder || r.StartsWith(row.Binder + ".", StringComparison.Ordinal)) : null;
                inputOrigins[name] = forwardedArguments is not null && forwardedArguments[index].Count > 0
                    ? forwardedArguments[index]
                    : path is not null
                        ? [new(name, "PatternRow", patternRecord!.RowSpan, patternRecord.Identity + path[patternRecord.Binder.Length..])]
                        : [new(name, overrides?.Contains(name) == true ? "Override" : "Argument", OriginalSpan(authored.Value.Span))];
            }
            bool BindValue(ExpressionSyntax expression, string type, string name, FirmamentV2SourceSpan span, out ExpressionSyntax bound)
            {
                bound = expression; var text = FirmamentSyntaxWriter.Expression(expression);
                if (scalars?.IsChoice(type) == true)
                {
                    var before = scalars.Diagnostics.Count;
                    var choiceTransferred = scalars.TryChoiceTransfer(text, type, diagnostics, out var tag);
                    scalars.LocateChoiceErrors(before, OriginalDefinition(definition.Syntax),
                        "Location identifies the original enclosing Feature definition; the argument was decoded at its invocation.");
                    if (!choiceTransferred)
                    {
                        ArgumentError(ArgumentType + $":{definition.Syntax.Name!.Text}:{name}:expected-{type}",
                            $"Feature input '{name}' requires a value of {type}; supplied {text}.", name, span);
                        return false;
                    }
                    bound = ParseValue(tag); return true;
                }
                if (scalars?.IsRecordType(type) == true)
                {
                    IReadOnlyDictionary<string, string> fields;
                    if (patternRecord is { } record && expression == record.Value && record.Type == type)
                        fields = record.Fields;
                    else if (!scalars.TryRecordTransfer(text, type, $"Feature {definition.Syntax.Name!.Text}.{name}", call.Span, diagnostics, out fields))
                    { ArgumentError(ArgumentType + $":{definition.Syntax.Name!.Text}:{name}:expected-{type}", $"Feature input '{name}' requires Record {type}.", name, span); return false; }
                    foreach (var field in fields)
                    {
                        environment[name + "." + field.Key] = ParseValue(field.Value);
                        bindings[name + "." + field.Key] = field.Value;
                        if (inputOrigins.TryGetValue(name, out var fieldOrigins))
                            inputOrigins[name + "." + field.Key] = fieldOrigins.Select(origin => origin with
                            {
                                Input = name + "." + field.Key,
                                Dependency = origin.Kind == "PatternRow" ? origin.Dependency + "." + field.Key : origin.Dependency,
                            }).ToArray();
                    }
                    return true;
                }
                if (scalars?.IsScalar(type) == true && scalars.TryTransfer(text, type, $"Feature {definition.Syntax.Name!.Text}.{name}", call.Span, diagnostics, out var transferred))
                { bound = ParseValue(transferred); return true; }
                if (!Matches(expression, type))
                { ArgumentError(ArgumentType + $":{definition.Syntax.Name!.Text}:{name}:expected-{type}", $"Feature input '{name}' requires {type}; supplied {text}.", name, span); return false; }
                bound = Normalize(expression, type); return true;
            }
            var resolving = new HashSet<string>(StringComparer.Ordinal);
            var attempted = new HashSet<string>(StringComparer.Ordinal);
            void BindParameter(ArgumentSyntax p)
            {
                var name = p.Name!.Text;
                if (resolving.Contains(name))
                { Error(Prefix + "default-cycle:" + name, $"Feature default for '{name}' contains a dependency cycle.", p.Span, definition.Syntax); return; }
                if (!attempted.Add(name)) return;
                if (resolving.Count >= MaximumDepth)
                { Error(Prefix + "default-depth-limit:" + name, $"Feature defaults exceed dependency depth {MaximumDepth}.", p.Span, definition.Syntax); return; }
                resolving.Add(name);
                var explicitArgument = supplied.TryGetValue(name, out var value);
                if (!explicitArgument)
                {
                    if (p.Default is null) { ArgumentError(ArgumentCount + $":{definition.Syntax.Name!.Text}:missing-{name}", $"Missing required Feature argument '{name}'.", name, call.Span); resolving.Remove(name); return; }
                    var dependencies = FirmamentSyntaxTraversal.Expressions(p.Default).OfType<ReferenceSyntax>()
                        .Select(reference => definition.Syntax.Parameters.FirstOrDefault(parameter => parameter.Name!.Text == reference.Name.Text))
                        .OfType<ArgumentSyntax>().Distinct().ToArray();
                    foreach (var dependency in dependencies) BindParameter(dependency);
                    if (dependencies.Any(dependency => !environment.ContainsKey(dependency.Name!.Text)))
                    { resolving.Remove(name); return; }
                    var defaults = definition.Syntax.Parameters.Where(p => p.Name is not null && environment.ContainsKey(p.Name.Text))
                        .ToDictionary(p => p.Name!.Text, p => scalars?.CheckedChoiceInput(TypeName(p.Value), environment[p.Name!.Text]) ?? new(TypeName(p.Value), environment[p.Name!.Text]), StringComparer.Ordinal);
                    var before = scalars?.Diagnostics.Count ?? 0;
                    var resolved = scalars?.ResolveChoices(p.Default, diagnostics, defaults, expected: TypeName(p.Value)) ?? p.Default;
                    scalars?.LocateChoiceErrors(before, OriginalDefinition(definition.Syntax), "Location identifies the original enclosing Feature default.");
                    Capture(resolved);
                    inputOrigins[name] = [new(name, "Default", OriginalSpan(p.Default.Span)), .. Dependencies(resolved)];
                    value = new FirmamentSyntaxSubstitution(environment).Expression(resolved);
                }
                var type = TypeName(p.Value);
                if (type is "Point2" or "Point3") value = ResolvePoint(value!, explicitArgument ? callScope : definition.Scope);
                if (BindValue(value!, type, name, p.Span, out var bound)) { environment[name] = bound; bindings[name] = FirmamentSyntaxWriter.Expression(bound); }
                resolving.Remove(name);
            }
            foreach (var p in definition.Syntax.Parameters) BindParameter(p);
            if (Failed()) return [];
            var choiceInputs = new Dictionary<string, FirmamentCompileTimeValues.ChoiceInput>(StringComparer.Ordinal);
            foreach (var parameter in definition.Syntax.Parameters)
            {
                if (environment.TryGetValue(parameter.Name!.Text, out var input)) choiceInputs[parameter.Name.Text] = scalars?.CheckedChoiceInput(TypeName(parameter.Value), input) ?? new(TypeName(parameter.Value), input);
                if (scalars?.IsRecordType(TypeName(parameter.Value)) == true)
                    foreach (var field in environment.Where(p => p.Key.StartsWith(parameter.Name!.Text + ".", StringComparison.Ordinal)))
                        if (scalars.RecordFieldType(TypeName(parameter.Value), field.Key[(parameter.Name!.Text.Length + 1)..]) is { } type)
                            choiceInputs[field.Key] = scalars.CheckedChoiceInput(type, field.Value);
            }
            ExpressionSyntax ResolveChoices(ExpressionSyntax expression)
            {
                if (scalars is null) return expression;
                var before = scalars.Diagnostics.Count;
                var resolved = scalars.ResolveChoices(expression, diagnostics, choiceInputs);
                scalars.LocateChoiceErrors(before, OriginalDefinition(definition.Syntax), "Location identifies the original enclosing Feature definition; parameter values were checked at its invocation.");
                return resolved;
            }
            foreach (var local in definition.Locals)
            {
                var initializer = ResolveChoices(local.Initializer!);
                Capture(initializer);
                inputOrigins[local.Name!.Text] = Dependencies(initializer);
                var expression = new FirmamentSyntaxSubstitution(environment).Expression(initializer);
                var type = TypeName(local.Annotation!);
                if (BindValue(expression, type, local.Name!.Text, local.Span, out var bound))
                { environment[local.Name.Text] = bound; choiceInputs[local.Name.Text] = scalars?.CheckedChoiceInput(type, bound) ?? new(type, bound); }
                else Error(LocalType + $":{definition.Syntax.Name!.Text}:{local.Name.Text}:expected-{type}", $"Feature local '{local.Name.Text}' requires {type}.", local.Span, definition.Syntax);
            }
            if (Failed()) return [];
            var prefix = resultName is null ? definition.Syntax.Name!.Text + "__" + invocationOrdinal.ToString(CultureInfo.InvariantCulture)
                : stack.Count == 0 ? resultName : resultName + "__Call" + stack.Count.ToString(CultureInfo.InvariantCulture);
            var renames = definition.Construction.ToDictionary(d => d.Name!.Text, d => prefix + "__" + d.Name!.Text, StringComparer.Ordinal);
            var transform = new FirmamentSyntaxSubstitution(environment, renames);
            var output = definition.Construction.Select(transform.Statement).ToList();
            var authoredReturn = ResolveChoices(definition.Return.Value);
            var returned = transform.Expression(authoredReturn);
            Capture(authoredReturn);
            if (returned is CallSyntax { Target: ReferenceSyntax nestedName } nestedCall
                && definition.Scope.Resolve("Feature", nestedName.Name.Text) is { } nestedSyntax && definitions.TryGetValue(nestedSyntax, out var nested))
            {
                if (!SameType(definition.ResultType, nested.ResultType)) Error(ReturnType + $":{definition.Syntax.Name!.Text}:expected-{definition.ResultType}:actual-{nested.ResultType}", "Delegated Feature result does not match the declared return type.", definition.Return.Span, definition.Syntax);
                else
                {
                    var sourceCall = authoredReturn as CallSyntax;
                    output.AddRange(ExpandCall(nested, nestedCall, definition.Scope, stack.Append(definition).ToArray(),
                        pattern, resultName, patternName, applicationIdentity, applicationOrigin, derivedFrom, patternRecord,
                        authoredCall: sourceCall, forwardedArguments: sourceCall?.Arguments.Select(a => Dependencies(a.Value)).ToArray()));
                }
            }
            else if (returned is ObjectSyntax { Type: not null, Name: null } obj && SameType(definition.ResultType, TypeName(obj.Type)))
            {
                // Pattern lowering owns the concrete names. Keep its iteration
                // placeholder even when the recipe application has a source name.
                var generated = pattern ? PatternItemName(obj, definition.Syntax.Name!.Text, invocationOrdinal)
                    : resultName ?? definition.Syntax.Name!.Text + "__" + invocationOrdinal.ToString(CultureInfo.InvariantCulture);
                output.Add(new DeclarationSyntax(ToType(obj.Type), new(generated, call.Span), [], [], null, null, [], null, obj.Body, false, definition.Return.Span));
                if (authoredReturn is ObjectSyntax constructor)
                {
                    foreach (var field in constructor.Body.Statements.OfType<FieldSyntax>()) Capture(field.Value);
                    resultInputs[invocationOrdinal] = constructor.Body.Statements.OfType<FieldSyntax>()
                        .GroupBy(field => field.Name.Text, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => (IReadOnlyList<FirmamentV2InputOrigin>)group
                            .SelectMany(field => Dependencies(field.Value)).Distinct().ToArray(), StringComparer.OrdinalIgnoreCase);
                }
            }
            else Error(ReturnType + $":{definition.Syntax.Name!.Text}:expected-{definition.ResultType}", $"Feature '{definition.Syntax.Name!.Text}' must return {definition.ResultType} construction or a Feature with that result type.", definition.Return.Span, definition.Syntax);
            invocations.Add(new(definition.Syntax.Name!.Text, invocationOrdinal, definition.ResultType, bindings.ToImmutableDictionary(StringComparer.Ordinal), call.Span, definition.ResultType, "ExpandedBeforeFeatureAir", resultName)
            {
                BindingScope = definition.Scope.Identity,
                ApplicationIdentity = applicationIdentity,
                IdentityKind = patternRecord is { } element ? element.Keyed ? "KeyedPattern" : "PositionalPattern"
                    : patternName is not null ? "PatternRecipe" : resultName is null ? "Positional" : "Named",
                DerivedFrom = derivedFrom,
                Pattern = patternName,
                GeneratedResults = patternRecord is not null ? [patternRecord.Identity]
                    : output.TakeLast(1).OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == definition.ResultType.Split('<')[0])
                        .Select(d => d.Name!.Text).ToArray(),
                DefinitionOrigin = new(OriginalDefinition(definition.Syntax) is null ? "inline#pre-feature-expansion" : "inline", OriginalDefinition(definition.Syntax) ?? definition.Syntax.Span, definition.Syntax.Name.Text,
                    OriginalDefinition(definition.Syntax) is null ? "Definition is in expanded input; original-file mapping unavailable." : null),
                InvocationOrigin = applicationOrigin,
                ExpansionChain = stack.Select(d => d.Syntax.Name!.Text).Append(definition.Syntax.Name.Text).ToArray(),
                InputOrigins = inputOrigins.Where(pair => definition.Locals.All(l => l.Name!.Text != pair.Key))
                    .SelectMany(pair => pair.Value).Distinct().ToArray(),
                Captures = captures.Values.Concat(templateCaptures?.GetValueOrDefault(definition.Scope.Identity + "/Feature " + definition.Syntax.Name!.Text) ?? [])
                    .Distinct().ToArray(),
            });
            // Account only this invocation's own nodes; delegated nodes were already
            // charged by their owner. Reject before retaining another large expansion.
            foreach (var node in output.Take(definition.Construction.Count).Concat(returned is ObjectSyntax ? output.TakeLast(1) : []))
            {
                emittedCharacters += FirmamentSyntaxWriter.Statement(node).Length;
                emittedDeclarations += FirmamentSyntaxTraversal.Declarations(node).Count();
                if (emittedCharacters > MaximumOutputCharacters || emittedDeclarations > 65536)
                { Error(Prefix + "output-limit", "Feature expansion exceeds 4 MiB or 65,536 declarations; no construction was truncated.", call.Span, definition.Syntax); return []; }
            }
            return output;
        }
        var variants = new Dictionary<DeclarationSyntax, Variant>(ReferenceEqualityComparer.Instance);
        var superseded = new HashSet<DeclarationSyntax>(ReferenceEqualityComparer.Instance);
        foreach (var derived in scopes.Keys.Where(d => d.Type.Name.Text == "Feature" && d.Initializer is WithSyntax)
            .OrderBy(d => d.Span.Start))
        {
            var with = (WithSyntax)derived.Initializer!;
            if (!ValidNamedApplication(derived))
            { Error(UnsupportedBody + ":invocation-header", "A Feature variant needs a name and a with block.", derived.Span); continue; }
            var scope = scopes[derived];
            if (with.Target is not ReferenceSyntax reference || scope.Resolve("Feature", reference.Name.Text) is not { } previous)
                continue; // Literal and mirrored features have their own lowering.
            Variant? basis = variants.GetValueOrDefault(previous);
            if (basis is null && previous.Initializer is CallSyntax { Target: ReferenceSyntax target } call
                && scopes[previous].Resolve("Feature", target.Name.Text) is { } function && definitions.TryGetValue(function, out var producer))
                basis = new(previous, call, producer, new HashSet<string>(StringComparer.Ordinal));
            if (basis is null) continue;

            if (previous.Span.Start >= derived.Span.Start || !ReferenceEquals(scopes[previous], scope) || superseded.Contains(previous))
            {
                Error(Prefix + "with-source:" + reference.Name.Text,
                    "Feature with requires an earlier, active recipe application in the same owning scope.", derived.Span);
                continue;
            }

            var parameterNames = basis.Producer.Syntax.Parameters.Select(p => p.Name!.Text).ToArray();
            var application = scope.Identity + "/" + derived.Name!.Text;
            void OverrideError(string code, string message, string name, FirmamentV2SourceSpan span) =>
                Error(code, message, span, basis.Producer.Syntax, application, [new(name, "Override", OriginalSpan(span))]);
            var arguments = new Dictionary<string, ArgumentSyntax>(StringComparer.Ordinal);
            var position = 0;
            foreach (var argument in basis.Call.Arguments)
            {
                var name = argument.Name?.Text ?? (position < parameterNames.Length ? parameterNames[position++] : null);
                if (name is null || !parameterNames.Contains(name, StringComparer.Ordinal))
                    Error(UnknownArgument + ":" + name, $"Unknown Feature argument '{name}'.", argument.Span);
                else if (!arguments.TryAdd(name, argument with { Name = new(name, argument.Span) }))
                    Error(DuplicateArgument + ":" + name, $"Duplicate Feature argument '{name}'.", argument.Span);
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var statement in with.Body.Statements)
            {
                if (statement is not FieldSyntax field)
                {
                    Error(Prefix + "with-field", "A recipe override takes named Feature arguments.", statement.Span);
                    continue;
                }
                var parameter = field.Name.Text;
                if (!seen.Add(parameter))
                    OverrideError(DuplicateArgument + ":" + parameter, $"Feature argument '{parameter}' is overridden twice.", parameter, field.Value.Span);
                else if (!parameterNames.Contains(parameter, StringComparer.Ordinal))
                    OverrideError(UnknownArgument + ":" + parameter,
                        $"Unknown Feature argument '{parameter}'. Available arguments: {string.Join(", ", parameterNames)}.", parameter, field.Name.Span);
                else arguments[parameter] = new(field.Name, field.Value, null, field.Span);
            }
            variants.Add(derived, new(previous, new CallSyntax(basis.Call.Target, arguments.Values.ToArray(), derived.Span),
                basis.Producer, basis.Overrides.Concat(seen).ToHashSet(StringComparer.Ordinal)));
            superseded.Add(previous);
        }

        bool ExpandRecordPattern(DeclarationSyntax pattern, FirmamentBindingScope scope, DeclarationSyntax? owner)
        {
            if (pattern is not { Type.Name.Text: "Pattern", Name: { } name, Body.Statements: [MappingSyntax mapping] }
                || pattern.Clauses is not [ClauseSyntax { Kind: ClauseKind.Over, Value: ReferenceSyntax sourceReference }]
                || scope.Resolve("Static", sourceReference.Name.Text) is not { } collection)
                return false;
            var call = mapping.Value switch
            {
                ExpressionStatementSyntax { Value: CallSyntax expression } => expression,
                DeclarationSyntax { Type.Name.Text: "Feature", Initializer: CallSyntax expression, ResultType: null } => expression,
                _ => null,
            };
            if (call?.Target is not ReferenceSyntax target || scope.Resolve("Feature", target.Name.Text) is not { } recipe
                || !definitions.TryGetValue(recipe, out var definition)) return false;

            var keyed = collection.Annotation is SpecializationSyntax { Target: ReferenceSyntax { Name.Text: "Set" } };
            ReferenceSyntax? elementType = collection.Annotation switch
            {
                IndexSyntax { Target: ReferenceSyntax type, Index: null } => type,
                SpecializationSyntax { Target: ReferenceSyntax { Name.Text: "Set" }, Arguments: [ArgumentSyntax { Value: ReferenceSyntax type }] } => type,
                _ => null,
            };
            if (elementType is null || scalars?.IsRecordType(elementType.Name.Text) != true) return false;
            if (pattern.Modifiers.Count > 0 || pattern.Type.Arguments.Count > 0 || pattern.HasParameterList || pattern.Occurrence
                || pattern.Annotation is not null || pattern.Initializer is not null || pattern.ResultType is not null
                || mapping.Value is DeclarationSyntax application && !ValidNamedApplication(application))
            { Error(Prefix + "pattern-record-header", "A record Pattern takes a source and a single recipe mapping.", pattern.Span); return true; }

            var entries = new List<(string Key, ExpressionSyntax Value, FirmamentV2SourceSpan Span)>();
            if (keyed && collection.Body is { } body)
            {
                foreach (var entry in body.Statements)
                {
                    if (entry is not MappingSyntax row)
                    { Error(Prefix + "pattern-record-row", "A keyed record Pattern needs name => RecordValue rows.", entry.Span); return true; }
                    var expression = FirmamentSyntaxParser.ParseExpression(source.Substring(row.Value.Span.Start, row.Value.Span.Length).TrimEnd(';'));
                    if (expression.Diagnostics.Count != 0 || expression.Expression is not { } value)
                    { Error(Prefix + "pattern-record-value", $"Pattern entry '{row.Key.Text}' needs a Record value.", row.Span); return true; }
                    entries.Add((row.Key.Text, value, row.Span));
                }
            }
            else if (!keyed && collection.Initializer is SequenceSyntax { Kind: SequenceKind.List } items)
            {
                for (var index = 0; index < items.Items.Count; index++)
                    entries.Add((index.ToString(CultureInfo.InvariantCulture), items.Items[index].Value, items.Items[index].Span));
            }
            else return false;
            if (entries.Count > 1024)
            { Error(Prefix + "pattern-expansion-limit", "A finite record Pattern admits at most 1024 entries.", pattern.Span); return true; }

            var generated = new List<string>();
            var nodes = new List<StatementSyntax>();
            var associations = new List<FirmamentV2PatternAssociation>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                if (!keys.Add(entry.Key))
                { Error(Prefix + "pattern-record-key", $"Duplicate Pattern key '{entry.Key}'.", entry.Span); return true; }
                var semanticId = keyed ? $"{name.Text}.{entry.Key}" : $"{name.Text}[{entry.Key}]";
                var physicalId = name.Text + "_" + entry.Key;
                var sourceValue = FirmamentSyntaxWriter.Expression(entry.Value);
                var broken = new List<FirmamentV2ValidationDiagnostic>();
                var recordName = "__RecipePattern_" + pattern.Span.Start.ToString(CultureInfo.InvariantCulture) + "_" + entry.Key;
                var fields = FirmamentV2TemplateExpansion.BindRecordExpression(source, elementType.Name.Text, sourceValue, recordName, diagnostics,
                    label: collection.Name!.Text + (keyed ? "." + entry.Key : "[" + entry.Key + "]"), broken: broken);
                if (broken.Count > 0)
                {
                    diagnostics.RemoveAll(d => d.StartsWith(FirmamentRecordRequirements.Failed, StringComparison.Ordinal));
                    foreach (var rule in broken) Error(rule.Code, rule.Message, entry.Span);
                    return true;
                }
                if (fields is null)
                { Error(Prefix + "pattern-record-value", $"Pattern entry '{entry.Key}' requires Record {elementType.Name.Text}.", entry.Span); return true; }
                var inputs = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal) { [mapping.Key.Text] = entry.Value };
                foreach (var field in fields) inputs[mapping.Key.Text + "." + field.Key] = ParseValue(field.Value);
                var specialized = (CallSyntax)new FirmamentSyntaxSubstitution(inputs).Expression(call);
                var result = ExpandCall(definition, specialized, scope, [], false, physicalId, name.Text,
                    scope.Identity + "/" + semanticId,
                    patternRecord: new(entry.Value, elementType.Name.Text, fields, semanticId, keyed, mapping.Key.Text, OriginalSpan(entry.Span)),
                    authoredCall: call);
                if (Failed()) return true;
                if (keyed && result.LastOrDefault() is DeclarationSyntax { Body: { } resultBody } member)
                {
                    var identity = FirmamentSyntaxParser.ParseExpression(semanticId).Expression!;
                    result = result.Take(result.Count - 1).Append(member with { Body = resultBody with
                    { Statements = new StatementSyntax[] { new FieldSyntax(new("PatternIdentity", pattern.Span), identity, pattern.Span) }
                        .Concat(resultBody.Statements).ToArray() } }).ToArray();
                    associations.Add(new(semanticId, sourceReference.Name.Text, entry.Key, sourceValue, generated.Count, entry.Span));
                }
                nodes.AddRange(result);
                generated.Add(semanticId);
            }

            if (owner?.Type.Name.Text is "Model" or "Struct")
            {
                var bodies = owner.Body!.Statements.OfType<DeclarationSyntax>()
                    .Where(d => FirmamentV2Parser.IsPrimitiveDeclaration(d) || d.Type.Name.Text is "Compose" or "Extrude").ToArray();
                if (bodies is not [{ Name: { } bodyName }])
                { Error(Prefix + "pattern-target-ambiguous", "A body-scope Pattern requires exactly one material body. Use Modify target.", pattern.Span); return true; }
                var wrapped = FirmamentSyntaxParser.Parse("Modify " + bodyName.Text + " {\n" + FirmamentSyntaxWriter.Statements(nodes) + "\n}").Document;
                nodes = wrapped.Statements.ToList();
            }
            recordPatterns.Add(new(name.Text, sourceReference.Name.Text, target.Name.Text, generated.Count, generated, pattern.Span,
                keyed ? associations : null));
            changes.Add((pattern.Span, FirmamentSyntaxWriter.Statements(nodes)));
            replacements[pattern] = nodes;
            return true;
        }

        void Visit(IReadOnlyList<StatementSyntax> statements, FirmamentBindingScope scope, bool pattern, string? patternName = null,
            DeclarationSyntax? parent = null)
        {
            foreach (var statement in statements)
            {
                if (statement is DeclarationSyntax d && (definitions.ContainsKey(d) || superseded.Contains(d)))
                { changes.Add((d.Span, "")); replacements[d] = []; continue; }
                if (statement is DeclarationSyntax derived && variants.TryGetValue(derived, out var variant))
                {
                    var nodes = ExpandCall(variant.Producer, variant.Call, scope, [], pattern, derived.Name!.Text, patternName,
                        derivedFrom: scope.Identity + "/" + variant.Source.Name!.Text, overrides: variant.Overrides);
                    changes.Add((statement.Span, FirmamentSyntaxWriter.Statements(nodes)));
                    replacements[statement] = nodes;
                    continue;
                }
                if (statement is DeclarationSyntax finite && ExpandRecordPattern(finite, scope, parent)) continue;
                var call = statement switch { ExpressionStatementSyntax { Value: CallSyntax c } => c,
                    DeclarationSyntax { Type.Name.Text: "Feature", Initializer: CallSyntax c, ResultType: null } => c, _ => null };
                if (call?.Target is ReferenceSyntax target)
                {
                    if (statement is DeclarationSyntax named && !ValidNamedApplication(named))
                    { Error(UnsupportedBody + ":invocation-header", "A named invocation is Feature name = Recipe(arguments), without parameter, type, placement or body clauses.", named.Span); continue; }
                    if (scope.Resolve("Feature", target.Name.Text) is { } declaration && definitions.TryGetValue(declaration, out var definition))
                    {
                        var nodes = ExpandCall(definition, call, scope, [], pattern, (statement as DeclarationSyntax)?.Name?.Text, patternName);
                        changes.Add((statement.Span, FirmamentSyntaxWriter.Statements(nodes))); replacements[statement] = nodes;
                    }
                    else Error(Unknown + ":" + target.Name.Text, $"Feature '{target.Name.Text}' is not visible in {scope.Identity}.", call.Span);
                }
                // Static mappings contain values (Point2 constructors, for example),
                // not statements invoking a Feature. Their owner binds those values.
                else if (statement is DeclarationSyntax { Type.Name.Text: "Static" or "Table" or "Record" or "Enum" }) continue;
                else if (statement is DeclarationSyntax { Body: not null } owner) Visit(owner.Body.Statements, bodies[owner.Body], pattern || owner.Type.Name.Text == "Pattern",
                    owner.Type.Name.Text == "Pattern" ? owner.Name?.Text : patternName, owner);
                else if (statement is MappingSyntax mapping) Visit([mapping.Value], scope, true, patternName);
            }
        }
        Visit(parsed.Document.Statements, root, false);
        if (Failed()) return Failure();
        if (source.Length + changes.Sum(c => (long)c.Text.Length - c.Span.Length) > MaximumOutputCharacters)
        { Error(Prefix + "output-limit", $"Feature output exceeds {MaximumOutputCharacters} characters; no construction was truncated.", parsed.Document.Span); return Failure(); }
        var projected = new ExpansionProjection(replacements).Rewrite(parsed.Document);
        foreach (var change in changes.OrderByDescending(c => c.Span.Start)) source = source.Remove(change.Span.Start, change.Span.Length).Insert(change.Span.Start, change.Text);
        var summaries = definitions.Values.Select(d => new FirmamentV2FeatureDefinition(d.Syntax.Name!.Text,
            d.Syntax.Parameters.Select(p => new FirmamentV2FeatureParameter(p.Name!.Text, TypeName(p.Value), p.Default is null ? null : FirmamentSyntaxWriter.Expression(p.Default))).ToArray(),
            d.ResultType, d.Syntax.Span, d.Scope.Identity, "PureTerminalReturn")).ToArray();
        return new(source, summaries, invocations.OrderBy(i => i.Ordinal).ToArray(), new(summaries.Length, invocations.Count, emittedDeclarations, "BoundedSourceOrder"))
        { Document = projected, Diagnostics = located, RecordPatterns = recordPatterns, ResultInputs = resultInputs };
    }

    private sealed class ExpansionProjection(IReadOnlyDictionary<StatementSyntax, IReadOnlyList<StatementSyntax>> replacements) : FirmamentSyntaxRewriter
    {
        internal DocumentSyntax Rewrite(DocumentSyntax document) => document with { Statements = Project(document.Statements) };
        private StatementSyntax[] Project(IReadOnlyList<StatementSyntax> statements) => statements.SelectMany(s => replacements.TryGetValue(s, out var r) ? r : [Statement(s)]).ToArray();
        internal override BlockSyntax Block(BlockSyntax block) => block with { Statements = Project(block.Statements) };
        internal override StatementSyntax Statement(StatementSyntax statement) => statement is MappingSyntax m && replacements.TryGetValue(m.Value, out var nodes) && nodes.Count == 1
            ? m with { Value = nodes[0] } : base.Statement(statement);
    }
    private static bool ValidNamedApplication(DeclarationSyntax declaration) => declaration is
        { Name: not null, HasParameterList: false, Modifiers.Count: 0, Clauses.Count: 0, Annotation: null, Body: null, Occurrence: false }
        && declaration.Type.Span.Length == declaration.Type.Name.Span.Length;

    private static TypeSyntax ToType(ExpressionSyntax e) => e switch
    {
        ReferenceSyntax r => new(r.Name, [], r.Span),
        SpecializationSyntax { Target: ReferenceSyntax r } s => new(r.Name, s.Arguments, s.Span),
        _ => throw new InvalidOperationException("A checked Feature return must have a constructor type.")
    };
    private static string TypeName(ExpressionSyntax e) => FirmamentSyntaxWriter.Expression(e).Replace(" ", "", StringComparison.Ordinal);
    private static bool SameType(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static bool AllowedResult(string type) => type is "Hole<Shaft>" or "Hole<Counterbore>" or "Hole<Countersink>" or "Hole<Stepped>" or "Hole<Spotface>" or "Boss" or "Pocket" or "Add" or "Remove" or "Slot<Capsule>" or "EdgeFinish" or "Profile";
    private static ExpressionSyntax ParseValue(string source) => FirmamentSyntaxParser.ParseExpression(source).Expression ?? throw new InvalidOperationException("A checked compile-time value did not serialize as a Firmament expression.");
    private static ExpressionSyntax ResolvePoint(ExpressionSyntax expression, FirmamentBindingScope scope)
    {
        DeclarationSyntax? point = expression switch
        {
            ReferenceSyntax r => scope.Resolve("Point2", r.Name.Text) ?? scope.Resolve("Point3", r.Name.Text),
            MemberSyntax { Target: ReferenceSyntax owner } member when scope.Resolve("Struct", owner.Name.Text)?.Body is { } body
                => body.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Name?.Text == member.Member.Text && d.Type.Name.Text is "Point2" or "Point3"),
            _ => null
        };
        if (point?.Body?.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Position"))?.Value is not SequenceSyntax position) return expression;
        return new CallSyntax(new ReferenceSyntax(point.Type.Name, point.Type.Span), position.Items, expression.Span);
    }
    private static bool Matches(ExpressionSyntax e, string type)
    {
        if (type is "FaceId" or "EdgeId" or "Body") return false;
        if (type is "Length" or "Angle" or "Int" or "Float") return FirmamentNumericEvaluation.TryEvaluate(e, out var n)
            && n.Unit == (type == "Length" ? "mm" : type == "Angle" ? "deg" : "") && (type != "Int" || n.Number == Math.Truncate(n.Number));
        if (type == "Bool") return e is LiteralSyntax { Kind: LiteralKind.Boolean };
        if (type == "String") return e is LiteralSyntax { Kind: LiteralKind.String };
        if (type is "Point2" or "Point3") return FirmamentSyntaxValues.Vector(e, "mm", out var components) && components.Length == (type == "Point2" ? 2 : 3) || e is ReferenceSyntax or MemberSyntax or IndexSyntax;
        return e is ReferenceSyntax or MemberSyntax or IndexSyntax;
    }
    private static ExpressionSyntax Normalize(ExpressionSyntax e, string type)
    {
        if (type is "Length" or "Angle" or "Int" or "Float" && FirmamentNumericEvaluation.TryEvaluate(e, out var n)) return ParseValue(n.Number.ToString("R", CultureInfo.InvariantCulture) + n.Unit);
        if (type is "Point2" or "Point3" && FirmamentSyntaxValues.Vector(e, "mm", out var components))
        {
            var args = components.Select(n => new ArgumentSyntax(null, ParseValue(n.ToString("R", CultureInfo.InvariantCulture) + "mm"), null, e.Span)).ToArray();
            return e is CallSyntax c ? c with { Arguments = args } : new SequenceSyntax(SequenceKind.List, args, e.Span);
        }
        return e;
    }
    internal static FirmamentV2FeatureInvocation? ApplicationFor(FirmamentV2Document document, string name)
    {
        var matches = document.FeatureInvocations?.Where(i => i.GeneratedResults.Any(result => result == name
            || i.Pattern is not null && (result.Replace('.', '_').Replace('[', '_').Replace("]", "", StringComparison.Ordinal) == name
                || result.EndsWith("::" + name, StringComparison.Ordinal))))
            .DistinctBy(i => i.ApplicationIdentity).ToArray() ?? [];
        return matches.Length == 1 ? matches[0] : null;
    }

    private static string PatternItemName(ObjectSyntax obj, string feature, int ordinal) => obj.Body.Statements.OfType<FieldSyntax>()
        .FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Center"))?.Value is ReferenceSyntax r ? r.Name.Text : feature + "__" + ordinal.ToString(CultureInfo.InvariantCulture);

}
