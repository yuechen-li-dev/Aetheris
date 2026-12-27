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
            // How far two ports are turned against each other about the axis they share, up to a step of an n-fold pattern.
            if (e is CallSyntax { Target: ReferenceSyntax { Name.Text: "Turn" }, Arguments: [{ Name: null, Value: ReferenceSyntax first }, { Name: null, Value: ReferenceSyntax second }, { Name: null, Value: { } step }] })
            { found.Add(first.Name.Text); found.Add(second.Name.Text); return Visit(step); }
            return e switch
            {
                BinarySyntax { Operator: BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply or BinaryOperator.Divide } b => Visit(b.Left) && Visit(b.Right),
                UnarySyntax u => Visit(u.Operand),
                _ => FirmamentNumericEvaluation.TryEvaluate(e, out var n) && n.Unit is "" or "mm" or "deg",
            };
        }
    }

    /// <summary>Whether it asks how two ports are turned.</summary>
    internal static bool Turns(ExpressionSyntax e) => e switch { CallSyntax => true, BinarySyntax b => Turns(b.Left) || Turns(b.Right), UnarySyntax u => Turns(u.Operand), _ => false };

    /// <summary>What each side comes to, and whether it holds. Or why it cannot be said.</summary>
    /// <param name="port">The port in a role, with its path.</param>
    /// <param name="turn">The angle between the X of the two ports in degrees, or why there is none. Null when the parts are not placed yet, and then nothing is found and nothing wrong.</param>
    internal static (bool Holds, string Found, string? Wrong) Check(BinarySyntax relation, Func<string, (string Path, SemanticValue Value)?> port, Func<string, string, (double Angle, string? Wrong)?> turn)
    {
        string? wrong = null; var left = Of(relation.Left); var right = Of(relation.Right);
        if (left is not { } l || right is not { } r) return (false, "", wrong);
        // An angle may be compared with a plain 0.
        if (l.Power == 9 && r is { Power: 0, Value: 0 }) r.Power = 9; if (r.Power == 9 && l is { Power: 0, Value: 0 }) l.Power = 9;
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
                case CallSyntax { Target: ReferenceSyntax { Name.Text: "Turn" }, Arguments: [{ Value: ReferenceSyntax first }, { Value: ReferenceSyntax second }, { Value: { } step }] }:
                    if (Of(step) is not { Power: 0, Value: >= 1 } count) { wrong ??= "Turn takes two Roles and the number of steps in a circle"; return null; }
                    if (turn(first.Name.Text, second.Name.Text) is not var (angle, none)) return null;
                    if (none is not null) { wrong ??= none; return null; }
                    var part = 360 / count.Value; var rest = angle - part * Math.Round(angle / part); return (Math.Abs(rest) < 1e-6 ? 0 : Math.Abs(rest), 9);
                case UnarySyntax { Operator: UnaryOperator.Negative } u: return Of(u.Operand) is { } o ? (-o.Value, o.Power) : null;
                default:
                    return FirmamentNumericEvaluation.TryEvaluate(e, out var n) ? (n.Number, n.Unit == "mm" ? 1 : n.Unit == "deg" ? 9 : 0) : null;
            }
        }
        static string Text((double Value, int Power) n) => n.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + n.Power switch { 0 => "", 1 => " mm", 9 => "°", var p => $" mm^{p}" };
    }

    internal static string Sign(BinaryOperator op) => op switch { BinaryOperator.Equal => "==", BinaryOperator.NotEqual => "!=", BinaryOperator.Less => "<", BinaryOperator.LessEqual => "<=", BinaryOperator.Greater => ">", _ => ">=" };
}
