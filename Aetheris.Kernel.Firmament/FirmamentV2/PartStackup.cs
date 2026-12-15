using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

// Part-local stacks use explicit signed PMI terms. An assembly still resolves
// a unique path between interfaces before entering the same interval evaluator.
internal sealed record PartStackup(string Name, IReadOnlyList<(string Record, int Sign)> Chain, double Required,
    FirmamentV2SourceSpan Span)
{
    internal static void Bind(DeclarationSyntax declaration, FirmamentCompileTimeValues values,
        List<PartStackup> stacks, List<string> errors)
    {
        var name = declaration.Name!.Text;
        var fields = new FirmamentSyntaxFields(declaration, errors);
        var chain = fields.Take("chain");
        var require = fields.Take("require");
        fields.Complete();
        var terms = new List<(string Record, int Sign)>();
        if (stacks.Any(s => s.Name == name) || !Visit(chain, 1) || terms.Count < 2 ||
            terms.DistinctBy(t => t.Record).Count() != terms.Count ||
            require is not BinarySyntax { Operator: BinaryOperator.GreaterEqual,
                Left: ReferenceSyntax { Name.Text: "clearance" or "Clearance" } } comparison ||
            !FirmamentSyntaxValues.TryMeasure(values.NominalExpression(comparison.Right), "mm", out var limit) ||
            !double.IsFinite(limit))
        {
            errors.Add($"firmament-v2-assert-stack-invalid:{name}: Use a unique stack name, chain: A - B with distinct PMI names and require: clearance >= length.");
            return;
        }
        stacks.Add(new(name, terms, limit, declaration.Span));

        bool Visit(ExpressionSyntax? expression, int sign)
        {
            if (expression is BinarySyntax { Operator: BinaryOperator.Add or BinaryOperator.Subtract } b)
                return Visit(b.Left, sign) && Visit(b.Right, b.Operator == BinaryOperator.Add ? sign : -sign);
            if (expression is not (ReferenceSyntax or MemberSyntax) || FirmamentSyntaxValues.Reference(expression) is not { } id)
                return false;
            terms.Add((id, sign));
            return true;
        }
    }

    internal ToleranceStackupResultIr? Evaluate(IReadOnlyList<DimensionalRequirement> dimensions,
        string model, Action<string, FirmamentV2SourceSpan> error)
    {
        var terms = new List<StackupContributionIr>();
        foreach (var (id, sign) in Chain)
        {
            var matches = dimensions.Where(d => d.Name == id).ToArray();
            if (matches is not [var row] || row.Plus == null || row.Minus == null)
            {
                var reason = matches is [var found] ? found.Source : "missing or ambiguous";
                if (matches is [{ Source: "Unresolved", Policy: { } policy } gap])
                    reason += FormattableString.Invariant($" under {policy} for {gap.Rule} at {gap.Nominal:G12} mm");
                error($"firmament-v2-assert-stack-unresolved:{Name}: {id} is {reason}. Name a length PMI with explicit or general limits. Basic coordinates cannot serve as zero-width allowances.", Span);
                return null;
            }
            var origin = row.Provenance ?? row.Source;
            terms.Add(WorstCaseStackup.Orient(new(id, 1, row.Nominal, -row.Minus.Value, row.Plus.Value,
                "mm", model, origin, null, null), sign));
        }
        var result = WorstCaseStackup.Evaluate(Name, Chain[0].Record, Chain[^1].Record, Required, "mm", terms);
        if (!result.Passed)
        {
            var contributors = string.Join(", ", terms.Select(t => FormattableString.Invariant(
                $"{t.RelationStableId} ({t.Provenance}) {t.LowerTolerance:G8} mm")));
            error(FormattableString.Invariant($"firmament-v2-assert-stack-failed:{Name}: worst-case minimum {result.WorstCaseMinimum:G12} mm < required {Required:G12} mm. Lower deviations: {contributors}."), Span);
        }
        return result;
    }
}
