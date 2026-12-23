using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Core.Step242;

public sealed partial class Step242PmiTransfer
{
    private Step242PmiTransfer(Step242PmiTransfer source, HashSet<int> kept) : this(source, source.witness)
    {
        selected = kept; replaced = source.replaced; Consequences = source.Consequences;
        SemanticRecordCount = kept.Count(id => IsSemanticRoot(entities[id]));
        datumEntities = source.datumEntities.Where(d => kept.Contains(d.Value)).ToDictionary(d => d.Key, d => d.Value, StringComparer.Ordinal);
    }

    /// <summary>The same annotations without some records, which a document of higher authority replaces. A record that
    /// another one depends on is not removed: leaving the other behind would change what it means.</summary>
    /// <param name="records">Entity ids as <see cref="Step242SemanticPmiInspector"/> reports them.</param>
    public KernelResult<Step242PmiTransfer> Without(IReadOnlyCollection<int> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        try
        {
            if (records.FirstOrDefault(id => !selected.Contains(id)) is var unknown and not 0)
                throw new PmiTransferException($"#{unknown} is not one of these annotations.");
            var removed = records.ToHashSet();
            // Aetheris writes a size or distance as its own record, its limits, and again in the standard form.
            foreach (var id in records)
                if (entities[id] is { Name: "PROPERTY_DEFINITION" } native && Label(native) is { } label && (label.StartsWith("diameter:", StringComparison.Ordinal) || label.StartsWith("dimension:", StringComparison.Ordinal)))
                {
                    var limits = label.Insert(label.IndexOf(':'), "_tolerance");
                    foreach (var other in selected.Select(i => entities[i]).Where(e => e.Name == "PROPERTY_DEFINITION" && Label(e) == limits
                        || e.Name is "DIMENSIONAL_SIZE" or "DIMENSIONAL_LOCATION" or "ANGULAR_LOCATION" or "ANGULAR_SIZE" && References(e.Instance).Intersect(References(native.Instance)).Any(r => entities[r].Name.Contains("SHAPE_ASPECT", StringComparison.Ordinal))))
                        removed.Add(other.Id);
                }
            // What only describes a removed record goes with it: its limits, measures and zone.
            var kept = selected.Except(removed).ToHashSet();
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var entity in kept.Select(id => entities[id]).Where(e => !IsBoundary(e) && References(e.Instance).Any(removed.Contains)).ToArray())
                {
                    if (IsSemanticRoot(entity) || References(entity.Instance).Any(id => kept.Contains(id) && IsSemanticRoot(entities[id])))
                        throw new PmiTransferException($"#{entity.Id} ({entity.Name}) depends on it.");
                    kept.Remove(entity.Id); removed.Add(entity.Id); changed = true;
                }
            }
            for (var changed = true; changed;)
            {
                var used = kept.SelectMany(id => References(entities[id].Instance)).ToHashSet();
                var orphans = removed.SelectMany(id => References(entities[id].Instance)).Where(id => kept.Contains(id) && !used.Contains(id) && !IsSemanticRoot(entities[id])).ToHashSet();
                foreach (var id in orphans) { kept.Remove(id); removed.Add(id); }
                changed = orphans.Count > 0;
            }
            return KernelResult<Step242PmiTransfer>.Success(new(this, kept));
        }
        catch (PmiTransferException error) { return Failure<Step242PmiTransfer>("pmi-override-unsupported", error.Message); }

        static string? Label(Step242ParsedEntity e) => (e.Arguments.FirstOrDefault() as Step242StringValue)?.Value;
    }
}
