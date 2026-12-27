using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    /// <summary>A <c>Reference</c>, measured on the built body. The source states no number, so it cannot disagree with the part.</summary>
    private static Step242SemanticPmiDimension MeasureReference(string solid, FirmamentV2BoundPmiRecord record, BrepBody body, Func<string, int[]> targetFaces)
    {
        Step242SemanticPmiDimension Row(string kind, double value, string standard, int[] faces) =>
            new($"{solid}.{record.Name}", record.Name, kind, Math.Round(value, 9), null, null) { StandardKind = standard, GeometricFaceIds = faces, Reference = true };
        Step242SemanticPmiDimension No(string reason) => Row("distance", 0, "unresolved", [-1]) with { Unresolved = reason };

        var named = record.Targets.Select(t => t.Contains(".edge(", StringComparison.Ordinal) ? [] : targetFaces(t)).ToArray();
        for (var i = 0; i < named.Length; i++)
            if (named[i].Length == 0 && !record.Targets[i].Contains(".edge(", StringComparison.Ordinal)) return No($"{record.Targets[i]} names no face of the built part.");
        var measure = new EdgeDimension.Body(body);
        switch (record.ReferenceForm)
        {
            case "between":
                if (PlanePair(body, named[0], named[1]) is not { } pair) return No("the two faces are not parallel planes.");
                if (pair.Distance <= 1e-6) return No("the two faces are on one plane.");
                return Row("distance", pair.Distance, pair.Thickness ? "thickness" : "linear distance", named[0].Concat(named[1]).Distinct().Order().ToArray())
                    with { LocationFaces = pair.Thickness ? null : (named[0], named[1]) };
            case "target":
                var walls = named.SelectMany(n => n).Distinct().Order().ToArray();
                return measure.Diameter(walls.Select(id => new FaceId(id)).ToArray()) is { } diameter ? Row("diameter", diameter, "diameter", walls)
                    : No("a target reference measures one cylinder. For a flat face, use between: [face, face].");
            default:
                EdgeId[] edges;
                if (record.Targets is [var single])
                {
                    var entity = int.Parse(single[(single.IndexOf('#') + 1)..single.LastIndexOf('"')], System.Globalization.CultureInfo.InvariantCulture);
                    edges = body.Bindings.EdgeBindings.Where(b => b.SourceStepEntityId == entity).Select(b => b.EdgeId).ToArray();
                }
                else edges = measure.Between(named[0].Select(id => new FaceId(id)).ToArray(), named[1].Select(id => new FaceId(id)).ToArray());
                var own = measure.Own(edges);
                if (own.Kind is null) return No(own.Reason!);
                return Row(own.Kind, own.ValueMillimetres, own.Kind == "edge length" ? "curve length" : own.Kind,
                    edges.SelectMany(measure.FacesOf).Select(f => f.Value).Distinct().Order().ToArray()) with { GeometricEdgeIds = edges.Select(e => e.Value).ToArray() };
        }
    }
}
