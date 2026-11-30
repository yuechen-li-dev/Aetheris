namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// Interior features of a hollow body: ribs and standoffs grown from the cavity's closed end toward its opening.
/// Each is an <c>Add</c> of its footprint after the cavity is removed, so a rib that runs into a wall joins it and a
/// standoff's core hole (an inner loop of its footprint) stays part of the cavity. A drafted interior feature narrows
/// toward the opening from its full footprint at the closed end, so the core that forms it releases toward the
/// opening.
/// </summary>
public static class HollowInterior
{
    private const double Tol = 1e-7;

    public static bool IsInterior(PrismaticProfileOperation operation) => operation.SemanticFeatureKind is "Rib" or "Standoff";

    /// <summary>
    /// The interior features against a cavity from <paramref name="low"/> to <paramref name="high"/>: on the floor of
    /// a body open at the top, under the ceiling of one open at the bottom. Null, with the reason, when a feature
    /// has no closed end to grow from or is taller than the cavity.
    /// </summary>
    public static IReadOnlyList<PrismaticProfileOperation>? Place(PrismaticProfileCompositionFeature feature, PrismaticHollowIntent hollow,
        double low, double high, List<string> d)
    {
        var interior = feature.Operations.Where(IsInterior).ToArray();
        if (interior.Length == 0) return [];
        if (hollow.OpenTop && hollow.OpenBottom)
        {
            d.Add($"hollow-interior-needs-closed-end:{feature.Name}: {feature.Name} is open at both ends; its interior features ({string.Join(", ", interior.Select(o => o.Name))}) need a floor or ceiling to grow from.");
            return null;
        }
        var placed = new List<PrismaticProfileOperation>();
        foreach (var feature_ in interior)
        {
            var height = feature_.To - feature_.From;
            if (height >= high - low - Tol)
            {
                d.Add($"hollow-interior-too-tall:{feature_.SemanticFeatureKind}:{feature_.Name}: {feature_.SemanticFeatureKind} {feature_.Name} is {height:0.###} mm tall and reaches the opening of a cavity {high - low:0.###} mm deep.");
                continue;
            }
            // A closed bottom: from the floor up. A closed top: down from the ceiling.
            placed.Add(hollow.OpenBottom
                ? feature_ with { From = high - height, To = high, DraftNeutral = high, DraftNarrowsUpward = false }
                : feature_ with { From = low, To = low + height, DraftNeutral = low, DraftNarrowsUpward = true });
        }
        return d.Any(x => x.StartsWith("hollow-interior-", StringComparison.Ordinal)) ? null : placed;
    }
}
