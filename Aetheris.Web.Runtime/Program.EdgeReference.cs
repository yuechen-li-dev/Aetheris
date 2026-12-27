using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Web.Runtime;

/// <summary>
/// The <c>Reference</c> a display edge can be labeled with. <c>Form</c> is its target field: <c>between</c> and
/// <c>target</c> name the faces the edge runs between or the cylinder it rims, which a toleranced size can hold later;
/// <c>edge</c> names only the edge, and <c>Reason</c> says why. With no form, <c>Reason</c> says why it cannot be labeled.
/// </summary>
internal sealed record WebEdgeReference(string? Form, string? Measure, double? ValueMm, IReadOnlyList<string> Selectors, string? Reason);

internal sealed class EdgeReferences(BrepBody body, string? importedBodyName, GeometrySourceMap? sourceMap)
{
    private readonly EdgeDimension.Body measure = new(body);
    private readonly Dictionary<FaceId, string?> selectors = [];
    private ILookup<string, FaceId>? named;

    private string? Selector(FaceId face)
    {
        if (selectors.TryGetValue(face, out var known)) return known;
        var imported = importedBodyName is not null && body.Bindings.TryGetFaceBinding(face, out var binding) ? binding.SourceStepEntityId : null;
        return selectors[face] = imported is not null ? $"{importedBodyName}.face(\"#{imported}\")"
            : sourceMap is not null && sourceMap.TryGetByBrepFace(face, out var semantic) ? semantic.FirmamentSelector : null;
    }

    public WebEdgeReference Describe(EdgeId edge)
    {
        var found = measure.Measure(edge, f => Selector(f) is not null);
        if (found.Kind is null) return new(null, null, null, [], Sentence(found.Reason!));
        if (found.Kind is "distance" or "diameter" && found.Faces.Count > 0)
        {
            var faces = found.Faces.Select(Selector).Distinct().ToArray();
            if (faces.All(f => f is not null) && (found.Kind != "distance" || faces.Length == 2))
                return new(found.Kind == "distance" ? "between" : "target", found.Kind, found.ValueMillimetres, faces!, null);
            found = measure.Own(found.Edges, "A face this edge runs between has no name a requirement can use.");
        }
        // An imported edge has its own name; a native one is where two named faces meet, when they meet in it alone.
        if (importedBodyName is not null && found.Edges.All(e => body.Bindings.TryGetEdgeBinding(e, out var b) && b.SourceStepEntityId is not null))
        {
            var own = measure.Own([edge], found.Reason);
            return new("edge", own.Kind, own.ValueMillimetres, [$"{importedBodyName}.edge(\"#{body.Bindings.GetEdgeBinding(edge).SourceStepEntityId}\")"], found.Reason);
        }
        var sides = measure.FacesOf(edge).Select(Selector).ToArray();
        if (sides is not [{ } a, { } b2] || a == b2) return new(null, null, null, [], "A face beside this edge has no name, so nothing in the source could name the edge.");
        named ??= body.Topology.Faces.Where(f => Selector(f.Id) is not null).ToLookup(f => Selector(f.Id)!, f => f.Id);
        var meeting = measure.Own(measure.Between(named[a].ToArray(), named[b2].ToArray()), found.Reason);
        return meeting.Kind is null || !meeting.Edges.Contains(edge) ? new(null, null, null, [], "The faces beside this edge meet in more than one edge, so they do not name this one.")
            : new("edge", meeting.Kind, meeting.ValueMillimetres, [a, b2], found.Reason);
    }

    private static string Sentence(string reason) => char.ToUpperInvariant(reason[0]) + reason[1..];
}
