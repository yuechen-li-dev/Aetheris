using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>
/// The diameter tolerance each part states for a face, read from the PMI of its own STEP, so a fit uses the limits the shop
/// will be given. A part is read once, and only when a fit asks for it.
/// </summary>
internal sealed class AssemblyFaceTolerances(AssemblyExecutedGeometry geometry)
{
    private readonly Dictionary<string, IReadOnlyDictionary<int, (double Plus, double Minus)>> parts = new(StringComparer.Ordinal);

    internal (double Plus, double Minus)? Diameter(string definition, int face)
    {
        if (!parts.TryGetValue(definition, out var known)) parts[definition] = known = Read(definition);
        return known.TryGetValue(face, out var found) ? found : null;
    }

    private IReadOnlyDictionary<int, (double, double)> Read(string definition)
    {
        var result = new Dictionary<int, (double, double)>();
        if (!geometry.DefinitionPmiSources.TryGetValue(definition, out var step) || !geometry.DefinitionBodies.TryGetValue(definition, out var body)) return result;
        var byEntity = body.Bindings.FaceBindings.Where(b => b.SourceStepEntityId is not null).ToLookup(b => b.SourceStepEntityId!.Value, b => b.FaceId.Value);
        foreach (var item in Step242SemanticPmiInspector.Inspect(step).Items)
            if (!item.Reference && (item.Kind == "Diameter" || string.Equals(item.DimensionKind, "diameter", StringComparison.OrdinalIgnoreCase))
                && item is { TolerancePlus: { } plus, ToleranceMinus: { } minus })
                foreach (var face in item.GeometricFaceEntityIds.SelectMany(id => byEntity[id])) result[face] = (plus, minus);
        return result;
    }
}
