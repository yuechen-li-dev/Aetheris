using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Number = Aetheris.Kernel.Firmament.FirmamentV2.Syntax.FirmamentNumericEvaluation.Value;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public sealed record FirmamentTemplateControls(string Template, IReadOnlyList<FirmamentTemplateInput> Inputs)
{
    public IReadOnlyList<FirmamentTemplatePreset> Presets { get; init; } = [];
    public IReadOnlyList<FirmamentTemplateValue> Values { get; init; } = [];
    public IReadOnlyList<FirmamentTemplateIssue> Issues { get; init; } = [];
}

public sealed record FirmamentTemplateValue(string Path, string Type, string Text, string Origin, double? Number, string? Unit)
{
    public FirmamentInputBound? Minimum { get; init; }
    public FirmamentInputBound? Maximum { get; init; }
}
public sealed record FirmamentTemplatePreset(string Path, string Table, string RowType, string? KeyField, int Row,
    string Owner, FirmamentOutlineSpan SelectorSpan, string SelectorText, bool Editable, IReadOnlyList<FirmamentTemplateOption> Options);
public sealed record FirmamentTemplateOption(string Selector, IReadOnlyList<FirmamentTemplateValue> Fields);
public sealed record FirmamentTemplateIssue(string Input, string Requirement, string Message, double Limit, bool Exclusive, bool Lower);
public sealed record FirmamentTemplateInput(string Name, string Type, string Unit, double Value, string Text,
    FirmamentOutlineSpan ValueSpan, FirmamentInputBound? Minimum, FirmamentInputBound? Maximum, string? InsertPrefix);
public sealed record FirmamentInputBound(double Value, bool Exclusive, string Requirement);

public static partial class FirmamentLanguageOutlineService
{
    // A literal default becomes an explicit argument at this instance only.
    // Keep records and driving expressions intact, including computed defaults.
    private static FirmamentTemplateControls? Controls(Entry instance, List<Entry> roots, string source, Lazy<ControlCatalog?> records)
    {
        if (instance.Syntax.Initializer is not SpecializationSyntax { Target: ReferenceSyntax name } call ||
            Lookup(instance, roots, [name.Name.Text], instance, true) is not { Ambiguous: false, Entry: { } family } ||
            family.Syntax.Modifiers.FirstOrDefault(m => m.Name.Text == "Template") is not { } template)
            return null;

        var supplied = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var arg in call.Arguments)
            if (arg.Name is null || !supplied.TryAdd(arg.Name.Text, arg.Value)) return null;
        var values = new Dictionary<string, Number>(StringComparer.Ordinal);
        var descriptors = new List<FirmamentTemplateValue>();
        var presets = new List<FirmamentTemplatePreset>();
        var defaults = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var p in template.Arguments)
        {
            if (p.Name is not { } id || p.Value is not ReferenceSyntax type) continue;
            var provided = supplied.TryGetValue(id.Text, out var actual);
            if ((actual ?? p.Default) is not { } expr) continue;
            if (expr is ReferenceSyntax reference && source.Contains("Record", StringComparison.Ordinal)
                && records.Value is { } catalog && catalog.Describe(id.Text, type, reference, descriptors, presets, values)) continue;
            if (!provided) defaults[id.Text] = expr;
            if (!FirmamentNumericEvaluation.TryEvaluate(expr, out var value, provided ? null : values)) continue;
            values[id.Text] = value;
            descriptors.Add(new(id.Text, type.Name.Text, Text(source, expr.Span),
                !provided ? "Default" : Literal(expr, value.Unit) ? "Argument" : "Expression", value.Number, value.Unit));
        }

        // A Record field can constrain another input even when a shared table
        // or an expression owns its value. Only literal arguments get edit spans.
        for (int i = 0; i < descriptors.Count; ++i)
        {
            var field = descriptors[i];
            if (field.Unit is null) continue;
            var (min, max) = Bounds(family, roots, values, defaults, field.Path, field.Unit);
            descriptors[i] = field with { Minimum = min, Maximum = max };
        }
        var inputs = new List<FirmamentTemplateInput>();
        foreach (var p in template.Arguments)
        {
            if (p.Name is not { } key || p.Value is not ReferenceSyntax type ||
                !values.TryGetValue(key.Text, out var number)) continue;
            var kind = type.Name.Text switch { "int" => "Int", "float" => "Float", var t => t };
            var unit = kind switch { "Length" => "mm", "Angle" => "deg", "Int" or "Float" => "", _ => null };
            var explicitValue = supplied.TryGetValue(key.Text, out var actual);
            if (unit is null || unit != number.Unit || (actual ?? p.Default) is not { } expr || !Literal(expr, unit)) continue;
            if (kind == "Int" && double.Abs(number.Number) > 9007199254740991d) continue;
            var end = call.Span.Start + call.Span.Length - 1;
            if (!explicitValue && (end < 0 || end >= source.Length || source[end] != '>')) continue;
            var insert = explicitValue ? null : (supplied.Count == 0 ? "" : ", ") + key.Text + ": ";
            var descriptor = descriptors.First(d => d.Path == key.Text);
            inputs.Add(new(key.Text, kind, unit, number.Number, explicitValue ? Text(source, expr.Span) : "",
                explicitValue ? Span(expr.Span) : new(end, 0), descriptor.Minimum, descriptor.Maximum, insert));
        }
        return inputs.Count == 0 && descriptors.Count == 0 ? null : new(name.Name.Text, inputs)
        {
            Presets = presets, Values = descriptors, Issues = Issues(descriptors)
        };

        static bool Literal(ExpressionSyntax e, string unit) => e switch
        {
            UnarySyntax { Operator: UnaryOperator.Negative or UnaryOperator.Positive } u => Literal(u.Operand, unit),
            QuantitySyntax q => q.Unit.Text == unit && Literal(q.Value, ""),
            LiteralSyntax { Kind: LiteralKind.Number } => unit == "",
            _ => false,
        };
    }

    internal static string RequirementGuidance(string source, FirmamentV2SourceSpan application, string instance, string name)
    {
        var node = Outline(source, "inline", "").Nodes.FirstOrDefault(n => n.Name == instance && n.Span.Start == application.Start);
        var issues = node?.TemplateControls?.Issues ?? [];
        return string.Join(" ", issues.Where(i => i.Requirement == name || i.Requirement.StartsWith(name + ".", StringComparison.Ordinal))
            .Select(i => i.Message));
    }

    private static IReadOnlyList<FirmamentTemplateIssue> Issues(IEnumerable<FirmamentTemplateValue> inputs)
    {
        var issues = new List<FirmamentTemplateIssue>();
        foreach (var input in inputs)
        {
            if (input.Number is not { } actual) continue;
            Check(input.Minimum, true);
            Check(input.Maximum, false);

            void Check(FirmamentInputBound? bound, bool lower)
            {
                if (bound is null) return;
                var limit = bound.Value;
                var strict = bound.Exclusive;
                if (input.Type is "Int" or "int")
                {
                    limit = lower ? strict ? Math.Floor(limit) + 1 : Math.Ceiling(limit)
                                  : strict ? Math.Ceiling(limit) - 1 : Math.Floor(limit);
                    strict = false;
                }
                if (lower ? actual > limit : actual < limit) return;
                if (!strict && actual == limit) return;
                var relation = lower ? strict ? "greater than" : "at least" : strict ? "less than" : "at most";
                var message = FormattableString.Invariant($"{input.Path} is {actual:G12}{input.Unit}. With the other inputs fixed, {bound.Requirement} requires {relation} {limit:R}{input.Unit}.");
                issues.Add(new(input.Path, bound.Requirement, message, limit, strict, lower));
            }
        }
        return issues;
    }

    // Quantities are normalized by the language evaluator. Represent an expression
    // as Constant + Slope * x, where x is one input in its declared unit.
    private readonly record struct Affine(Number Constant, double Slope);

    private static Affine? Linear(ExpressionSyntax expr, IReadOnlyDictionary<string, Affine> scope, int depth = 0)
    {
        if (depth > 64) return null;
        if (expr is ReferenceSyntax or MemberSyntax && FirmamentSyntaxValues.Reference(expr) is { } path)
            return scope.TryGetValue(path, out var value) ? value : null;
        if (expr is SequenceSyntax { Kind: SequenceKind.Tuple, Items.Count: 1 } group)
            return Linear(group.Items[0].Value, scope, depth + 1);
        if (expr is UnarySyntax { Operator: UnaryOperator.Positive or UnaryOperator.Negative } unary)
        {
            if (Linear(unary.Operand, scope, depth + 1) is not { } operand) return null;
            return unary.Operator == UnaryOperator.Positive ? operand
                : new(operand.Constant with { Number = -operand.Constant.Number }, -operand.Slope);
        }
        if (expr is BinarySyntax b)
        {
            if (Linear(b.Left, scope, depth + 1) is not { } a || Linear(b.Right, scope, depth + 1) is not { } z
                || !FirmamentNumericEvaluation.TryBinary(a.Constant, b.Operator, z.Constant, out var constant)) return null;
            var slope = b.Operator switch
            {
                BinaryOperator.Add => a.Slope + z.Slope,
                BinaryOperator.Subtract => a.Slope - z.Slope,
                BinaryOperator.Multiply when a.Slope == 0 || z.Slope == 0 =>
                    a.Slope * z.Constant.Number + z.Slope * a.Constant.Number,
                BinaryOperator.Divide when z.Slope == 0 => a.Slope / z.Constant.Number,
                _ => double.NaN
            };
            return double.IsFinite(slope) ? new(constant, slope) : null;
        }
        // An intrinsic is constant only when all of its arguments are independent of x.
        var known = expr is CallSyntax ? scope.Where(p => p.Value.Slope == 0)
            .ToDictionary(p => p.Key, p => p.Value.Constant, StringComparer.Ordinal) : null;
        return FirmamentNumericEvaluation.TryEvaluate(expr, out var fixedValue, known) ? new(fixedValue, 0) : null;
    }

    private static (FirmamentInputBound? Min, FirmamentInputBound? Max) Bounds(Entry family, List<Entry> roots,
        Dictionary<string, Number> values, Dictionary<string, ExpressionSyntax> defaults, string input, string unit)
    {
        FirmamentInputBound? min = null, max = null;
        var scope = values.Where(p => !defaults.ContainsKey(p.Key))
            .ToDictionary(p => p.Key, p => new Affine(p.Value, 0), StringComparer.Ordinal);
        scope[input] = new(new(0, unit), 1);
        // Re-evaluate dependent defaults when their driver moves.
        foreach (var (name, expr) in defaults)
            if (name != input && Linear(expr, scope) is { } value) scope[name] = value;
        var budget = 512;
        foreach (var req in Body(family.Syntax).OfType<DeclarationSyntax>())
            if (req.Type.Name.Text == "Require" && req.Initializer is { } expr)
                Visit(expr, family, scope, req.Name?.Text ?? "Require", 0);
        foreach (var parameter in family.Syntax.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments))
            if (parameter is { Name: { } own, Range: { } range }) Visit(range.Requirement(own), family, scope, own.Text, 0);
        return (min, max);

        void Visit(ExpressionSyntax expr, Entry owner, Dictionary<string, Affine> bindings, string label, int depth)
        {
            if (--budget < 0 || depth > 32) return;
            if (expr is SequenceSyntax { Kind: SequenceKind.Tuple, Items.Count: 1 } group)
                Visit(group.Items[0].Value, owner, bindings, label, depth + 1);
            else if (expr is BinarySyntax { Operator: BinaryOperator.And } and)
            {
                Visit(and.Left, owner, bindings, label, depth + 1);
                Visit(and.Right, owner, bindings, label, depth + 1);
            }
            else if (expr is BinarySyntax b && b.Operator is BinaryOperator.Greater or BinaryOperator.GreaterEqual
                     or BinaryOperator.Less or BinaryOperator.LessEqual)
            {
                if (Linear(b.Left, bindings) is not { } left || Linear(b.Right, bindings) is not { } right
                    || left.Constant.Unit != right.Constant.Unit) return;
                var slope = left.Slope - right.Slope;
                if (slope == 0 || !double.IsFinite(slope)) return;
                var limit = (right.Constant.Number - left.Constant.Number) / slope;
                if (!double.IsFinite(limit)) return;
                var strict = b.Operator is BinaryOperator.Less or BinaryOperator.Greater;
                var lower = (slope > 0) == (b.Operator is BinaryOperator.Greater or BinaryOperator.GreaterEqual);
                ref var bound = ref (lower ? ref min : ref max);
                if (bound is null || (lower ? limit > bound.Value : limit < bound.Value) || limit == bound.Value && strict)
                    bound = new(limit, strict, label);
            }
            else if (expr is CallSyntax { Target: ReferenceSyntax target } call &&
                     Lookup(owner, roots, [target.Name.Text], owner, true) is { Ambiguous: false, Entry: { Kind: "Concept" } concept })
            {
                var parameters = concept.Syntax.Parameters;
                if (parameters.Count != call.Arguments.Count) return;
                var locals = new Dictionary<string, Affine>(StringComparer.Ordinal);
                for (int i = 0; i < parameters.Count; ++i)
                {
                    var arg = call.Arguments[i];
                    var name = (arg.Name ?? parameters[i].Name)?.Text;
                    if (name is null) return;
                    if (Linear(arg.Value, bindings) is { } value) locals[name] = value;
                }
                if (!locals.Values.Any(v => v.Slope != 0)) return;
                if (concept.Syntax.Initializer is { } body) Visit(body, concept, locals, label, depth + 1);
                foreach (var field in Body(concept.Syntax).OfType<FieldSyntax>())
                    Visit(field.Value, concept, locals, label + "." + field.Name.Text, depth + 1);
            }
        }
    }
}
