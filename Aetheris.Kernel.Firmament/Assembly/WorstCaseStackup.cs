namespace Aetheris.Kernel.Firmament.Assembly;

internal static class WorstCaseStackup
{
    // Allowances are signed deviations. Reversing the path swaps the limits as well as the sign.
    internal static StackupContributionIr Orient(StackupContributionIr forward, int sign) => sign switch
    {
        1 => forward,
        -1 => forward with
        {
            Sign = -1, Nominal = -forward.Nominal,
            LowerTolerance = -forward.UpperTolerance, UpperTolerance = -forward.LowerTolerance
        },
        _ => throw new ArgumentOutOfRangeException(nameof(sign))
    };

    // Sum decimal engineering values before returning the result to the floating
    // point geometry API. Never add a clearance epsilon to pass a marginal stack.
    internal static double Sum(IEnumerable<double> values)
    {
        var terms = values.ToArray();
        decimal total = 0;
        foreach (var term in terms)
        {
            if (!decimal.TryParse(term.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
                || (double)value != term) return terms.Sum();
            try { total += value; }
            catch (OverflowException) { return terms.Sum(); }
        }
        return (double)total;
    }

    internal static ToleranceStackupResultIr Evaluate(string name, string start, string end,
        double minimum, string unit, IReadOnlyList<StackupContributionIr> terms)
    {
        var nominal = Sum(terms.Select(t => t.Nominal));
        var min = Sum(terms.SelectMany(t => new[] { t.Nominal, t.LowerTolerance }));
        var max = Sum(terms.SelectMany(t => new[] { t.Nominal, t.UpperTolerance }));
        var passed = double.IsFinite(min) && double.IsFinite(max) && min >= minimum;
        return new(name, start, end, nominal, min, max, minimum, unit, passed, passed ? "passed" : "failed", terms);
    }
}
