using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public static partial class FirmamentV2Parser
{
    /// <summary>
    /// The authored <c>Pmi</c> plus the hole sizes the source already states: a hole whose <c>diameter</c> names a
    /// toleranced value publishes that requirement, unless an authored size covers the hole. Holes driven by one
    /// value are one requirement, named after the value.
    /// </summary>
    private static (IReadOnlyList<FirmamentV2PmiDecl> Legacy, FirmamentV2PmiBlock? Block, FirmamentV2BoundPmiBlock? Bound) ParsePmi(
        string source,
        Dictionary<string, FirmamentV2SolidBinding> solids,
        IReadOnlyList<FirmamentV2ModifyBlock> modifyBlocks,
        IReadOnlyList<FirmamentV2RecognizedRegion> recognizedRegions,
        IReadOnlyList<FirmamentV2BoundLet> boundLets,
        IReadOnlyList<FirmamentV2BoundLetRecord> boundLetRecords,
        List<string> diagnostics,
        IEnumerable<string>? additionalHoleNames = null,
        IEnumerable<string>? namedFaceTargets = null,
        string? holeSource = null)
    {
        var holes = modifyBlocks.SelectMany(m => m.SemanticHoles).Select(h => h.Name).Concat(additionalHoleNames ?? []).ToHashSet(StringComparer.Ordinal);
        var authored = ParseAuthoredPmi(source, solids, modifyBlocks, recognizedRegions, boundLets, boundLetRecords, diagnostics, holes, namedFaceTargets);
        if (holes.Count == 0 || boundLets.All(l => l.Tolerance is null) && boundLetRecords.All(r => r.Fields.Values.All(l => l.Tolerance is null))) return authored;

        var covered = (authored.Bound?.Dimensions ?? []).Where(d => d.Kind == FirmamentV2PmiKind.HoleDiameter)
            .SelectMany(d => d.HoleWallTarget is { } wall ? d.Targets.Append(wall.HoleName) : d.Targets).ToHashSet(StringComparer.Ordinal);
        var lets = boundLets.ToDictionary(l => l.Name, StringComparer.Ordinal);
        var records = boundLetRecords.ToDictionary(r => r.Name, StringComparer.Ordinal);
        var stated = new List<(string Hole, string Reference, FirmamentV2BoundLet Value, FirmamentV2SourceSpan Span)>();
        foreach (var hole in FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(holeSource ?? source).Document)
            .Where(d => d.Type.Name.Text == "Hole" && d.Name is not null && holes.Contains(d.Name.Text) && !covered.Contains(d.Name.Text)))
            if (hole.Body?.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Diameter")) is { } field
                && FirmamentSyntaxValues.Reference(field.Value) is { } reference
                && ResolveBoundLet(reference, lets, records) is { Type: FirmamentV2PrimitiveType.Length, Tolerance: not null } value)
                stated.Add((hole.Name!.Text, reference, value, field.Span));
        // A name declared twice does not say which hole is meant; the binder reports it.
        var once = stated.GroupBy(s => s.Hole, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
        if (once.Length == 0) return authored;

        var legacy = authored.Legacy.ToList();
        var block = authored.Block?.Records.ToList() ?? [];
        var dimensions = authored.Bound?.Dimensions.ToList() ?? [];
        var taken = block.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var group in once.GroupBy(s => s.Reference, StringComparer.Ordinal))
        {
            var (_, reference, value, span) = group.First();
            var targets = group.Select(s => s.Hole).ToArray();
            // A value passed through a Feature or Template is bound under a generated name; its origin has the author's.
            var label = value.Origins.FirstOrDefault()?.Binding ?? reference;
            var name = taken.Add(label) ? label : targets[0] + ".Diameter";
            taken.Add(name);
            legacy.Add(new(name, FirmamentV2PmiKind.HoleDiameter, targets[0], value.Value.NumericValue));
            block.Add(new(FirmamentV2PmiKind.HoleDiameter, name, new Dictionary<string, FirmamentV2PmiField>(StringComparer.Ordinal)
            {
                ["target"] = new("target", targets.Length == 1 ? targets[0] : $"[{string.Join(", ", targets)}]", span),
                ["dimension"] = new("dimension", reference, span)
            }, span));
            dimensions.Add(new(FirmamentV2PmiKind.HoleDiameter, name, targets, value.Value, value.Tolerance, null, [], span, ProjectionSource: label)
                { DimensionOrigins = value.Origins });
        }
        return (legacy, authored.Block is null ? new(block, once[0].Span) : authored.Block with { Records = block },
            authored.Bound is null ? new([], dimensions, [], []) : authored.Bound with { Dimensions = dimensions });
    }
}
