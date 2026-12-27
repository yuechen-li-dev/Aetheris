using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>
/// A Require of an Interface that compares what the ports in its roles publish, as <c>A.Bore == B.Bore</c>. Lengths and whole numbers
/// come from the ports; nothing is looked up by name between them.
/// </summary>
internal static class AssemblyInterfaceNumbers
{
    /// <summary>The roles that a comparison names, or null when it is not one.</summary>
    internal static IReadOnlyList<string>? Roles(ExpressionSyntax expression)
    {
        if (expression is not BinarySyntax { Operator: BinaryOperator.Equal or BinaryOperator.NotEqual or BinaryOperator.Less or BinaryOperator.LessEqual or BinaryOperator.Greater or BinaryOperator.GreaterEqual } relation) return null;
        var found = new List<string>();
        return Visit(relation.Left) && Visit(relation.Right) && found.Count > 0 ? found.Distinct(StringComparer.Ordinal).ToArray() : null;

        bool Visit(ExpressionSyntax e)
        {
            if (e is MemberSyntax { Target: ReferenceSyntax role }) { found.Add(role.Name.Text); return true; }
            return e switch
            {
                BinarySyntax { Operator: BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply or BinaryOperator.Divide } b => Visit(b.Left) && Visit(b.Right),
                UnarySyntax u => Visit(u.Operand),
                _ => FirmamentNumericEvaluation.TryEvaluate(e, out var n) && n.Unit is "" or "mm",
            };
        }
    }

    /// <summary>What each side comes to, and whether it holds. Or why it cannot be said.</summary>
    /// <param name="port">The port in a role, with its path.</param>
    internal static (bool Holds, string Found, string? Wrong) Check(BinarySyntax relation, Func<string, (string Path, SemanticValue Value)?> port)
    {
        string? wrong = null; var left = Of(relation.Left); var right = Of(relation.Right);
        if (left is not { } l || right is not { } r) return (false, "", wrong);
        if (l.Power != r.Power) return (false, "", $"{Text(l)} and {Text(r)} are not of one kind");
        var by = l.Value - r.Value; var same = Math.Abs(by) <= 1e-9;
        var holds = relation.Operator switch
        {
            BinaryOperator.Equal => same, BinaryOperator.NotEqual => !same, BinaryOperator.Less => by < 0 && !same, BinaryOperator.LessEqual => by <= 0 || same, BinaryOperator.Greater => by > 0 && !same, _ => by >= 0 || same,
        };
        return (holds, $"{Text(l)} {Sign(relation.Operator)} {Text(r)}", null);

        (double Value, int Power)? Of(ExpressionSyntax e)
        {
            switch (e)
            {
                case MemberSyntax { Target: ReferenceSyntax role } member:
                    if (port(role.Name.Text) is not { } at) { wrong ??= $"there is no port in the role {role.Name.Text}"; return null; }
                    if (at.Value.ExposedMembers.TryGetValue(member.Member.Text, out var found) && found.TryBinding<TolerancedDimensionBinding>(out var number)) return (number!.Nominal, number.Unit == "mm" ? 1 : 0);
                    var numbers = at.Value.ExposedMembers.Values.Where(v => v.TryBinding<TolerancedDimensionBinding>(out _)).Select(v => v.ExposedName).ToArray();
                    wrong ??= $"'{at.Path}' publishes no number '{member.Member.Text}'" + (numbers.Length == 0 ? $". Write one beside its Region: Semantic {at.Path.Split('.')[^1]} {{ ...; Dimension {member.Member.Text} = ...; }}" : $", only {string.Join(", ", numbers)}");
                    return null;
                case BinarySyntax b:
                    if (Of(b.Left) is not { } p || Of(b.Right) is not { } q) return null;
                    if (b.Operator is BinaryOperator.Add or BinaryOperator.Subtract)
                    { if (p.Power != q.Power) { wrong ??= $"{Text(p)} and {Text(q)} are not of one kind"; return null; } return (b.Operator == BinaryOperator.Add ? p.Value + q.Value : p.Value - q.Value, p.Power); }
                    return b.Operator == BinaryOperator.Multiply ? (p.Value * q.Value, p.Power + q.Power) : (p.Value / q.Value, p.Power - q.Power);
                case UnarySyntax { Operator: UnaryOperator.Negative } u: return Of(u.Operand) is { } o ? (-o.Value, o.Power) : null;
                default:
                    return FirmamentNumericEvaluation.TryEvaluate(e, out var n) ? (n.Number, n.Unit == "mm" ? 1 : 0) : null;
            }
        }
        static string Text((double Value, int Power) n) => n.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + n.Power switch { 0 => "", 1 => " mm", var p => $" mm^{p}" };
    }

    internal static string Sign(BinaryOperator op) => op switch { BinaryOperator.Equal => "==", BinaryOperator.NotEqual => "!=", BinaryOperator.Less => "<", BinaryOperator.LessEqual => "<=", BinaryOperator.Greater => ">", _ => ">=" };
}
