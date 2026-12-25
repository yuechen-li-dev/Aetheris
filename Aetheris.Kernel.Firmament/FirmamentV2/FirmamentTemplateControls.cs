using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Number = Aetheris.Kernel.Firmament.FirmamentV2.Syntax.FirmamentNumericEvaluation.Value;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public sealed record FirmamentTemplateControls(string Template, IReadOnlyList<FirmamentTemplateInput> Inputs);
public sealed record FirmamentTemplateInput(string Name, string Type, string Unit, double Value, string Text,
    FirmamentOutlineSpan ValueSpan, FirmamentInputBound? Minimum, FirmamentInputBound? Maximum, string? InsertPrefix);
public sealed record FirmamentInputBound(double Value, bool Exclusive, string Requirement);

public static partial class FirmamentLanguageOutlineService
{
    // A literal default becomes an explicit argument at this instance only.
    // Keep records and driving expressions intact, including computed defaults.
    private static FirmamentTemplateControls? Controls(Entry instance, List<Entry> roots, string source)
    {
        if (instance.Syntax.Initializer is not SpecializationSyntax { Target: ReferenceSyntax name } call ||
            Lookup(instance, roots, [name.Name.Text], instance, true) is not { Ambiguous: false, Entry: { } family } ||
            family.Syntax.Modifiers.FirstOrDefault(m => m.Name.Text == "Template") is not { } template)
            return null;

        var supplied = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var arg in call.Arguments)
            if (arg.Name is null || !supplied.TryAdd(arg.Name.Text, arg.Value)) return null;
        var values = new Dictionary<string, Number>(StringComparer.Ordinal);
        foreach (var p in template.Arguments)
            if (p.Name is { } id && FirmamentNumericEvaluation.TryEvaluate(supplied.GetValueOrDefault(id.Text) ?? p.Default, out var value))
                values[id.Text] = value;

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
            var (min, max) = Bounds(family, roots, values, key.Text, unit);
            inputs.Add(new(key.Text, kind, unit, number.Number, explicitValue ? Text(source, expr.Span) : "",
                explicitValue ? Span(expr.Span) : new(end, 0), min, max, insert));
        }
        return inputs.Count == 0 ? null : new(name.Name.Text, inputs);

        static bool Literal(ExpressionSyntax e, string unit) => e switch
        {
            UnarySyntax { Operator: UnaryOperator.Negative or UnaryOperator.Positive } u => Literal(u.Operand, unit),
            QuantitySyntax q => q.Unit.Text == unit && Literal(q.Value, ""),
            LiteralSyntax { Kind: LiteralKind.Number } => unit == "",
            _ => false,
        };
    }

    // Project necessary conditions, never claim admission. With the moving input
    // removed from the numeric scope, bounds may use other actuals but cannot
    // depend on the moving input itself. Only conjunctions imply both children.
    private static (FirmamentInputBound? Min, FirmamentInputBound? Max) Bounds(Entry family,
        List<Entry> roots, Dictionary<string, Number> values, string input, string unit)
    {
        FirmamentInputBound? min = null, max = null;
        var fixedValues = new Dictionary<string, Number>(values, StringComparer.Ordinal);
        fixedValues.Remove(input);
        var budget = 512;
        foreach (var req in Body(family.Syntax).OfType<DeclarationSyntax>())
            if (req.Type.Name.Text == "Require" && req.Initializer is { } expression)
                Visit(expression, family, [input], fixedValues, req.Name?.Text ?? "Require", 0);
        foreach (var parameter in family.Syntax.Modifiers.Where(m => m.Name.Text == "Template").SelectMany(m => m.Arguments))
            if (parameter is { Name: { } own, Range: { } range } && own.Text == input) Visit(range.Requirement(own), family, [input], fixedValues, input, 0);
        return (min, max);

        void Visit(ExpressionSyntax expr, Entry scope, HashSet<string> moving, Dictionary<string, Number> known,
            string label, int depth)
        {
            if (--budget < 0 || depth > 32) return;
            bool Moves(ExpressionSyntax e) => e is ReferenceSyntax r && moving.Contains(r.Name.Text);
            if (expr is BinarySyntax { Operator: BinaryOperator.And } and)
            {
                Visit(and.Left, scope, moving, known, label, depth + 1);
                Visit(and.Right, scope, moving, known, label, depth + 1);
            }
            else if (expr is BinarySyntax b && b.Operator is BinaryOperator.Greater or BinaryOperator.GreaterEqual
                     or BinaryOperator.Less or BinaryOperator.LessEqual)
            {
                // Translate simple clearances in either direction, e.g. bore <= stock - wall.
                // Do not invert an arbitrary arithmetic expression or a disjunction.
                bool Offset(ExpressionSyntax e, out double offset)
                {
                    offset = 0;
                    if (Moves(e)) return true;
                    if (e is not BinarySyntax { Operator: BinaryOperator.Add or BinaryOperator.Subtract } sum ||
                        !Moves(sum.Left) || !FirmamentNumericEvaluation.TryEvaluate(sum.Right, out var term, known) ||
                        term.Unit != unit) return false;
                    offset = sum.Operator == BinaryOperator.Add ? term.Number : -term.Number;
                    return true;
                }
                var left = Offset(b.Left, out var delta);
                if (!left && !Offset(b.Right, out delta)) return;
                if (!FirmamentNumericEvaluation.TryEvaluate(left ? b.Right : b.Left, out var limit, known) ||
                    limit.Unit != unit || !double.IsFinite(limit.Number - delta)) return;
                limit = limit with { Number = limit.Number - delta };
                var strict = b.Operator is BinaryOperator.Less or BinaryOperator.Greater;
                var lower = left == (b.Operator is BinaryOperator.Greater or BinaryOperator.GreaterEqual);
                ref var bound = ref (lower ? ref min : ref max);
                if (bound is null || (lower ? limit.Number > bound.Value : limit.Number < bound.Value) ||
                    limit.Number == bound.Value && strict)
                    bound = new(limit.Number, strict, label);
            }
            else if (expr is CallSyntax { Target: ReferenceSyntax target } call &&
                     Lookup(scope, roots, [target.Name.Text], scope, true) is { Ambiguous: false, Entry: { Kind: "Concept" } concept })
            {
                var parameters = concept.Syntax.Parameters;
                if (parameters.Count != call.Arguments.Count) return;
                var aliases = new HashSet<string>(StringComparer.Ordinal);
                var locals = new Dictionary<string, Number>(StringComparer.Ordinal);
                for (int i = 0; i < parameters.Count; ++i)
                {
                    var a = call.Arguments[i];
                    var name = (a.Name ?? parameters[i].Name)?.Text;
                    if (name is null) return;
                    if (Moves(a.Value)) aliases.Add(name);
                    else if (FirmamentNumericEvaluation.TryEvaluate(a.Value, out var v, known)) locals[name] = v;
                }
                if (aliases.Count == 0) return;
                if (concept.Syntax.Initializer is { } body) Visit(body, concept, aliases, locals, label, depth + 1);
                foreach (var field in Body(concept.Syntax).OfType<FieldSyntax>())
                    Visit(field.Value, concept, aliases, locals, label + "." + field.Name.Text, depth + 1);
            }
        }
    }
}
