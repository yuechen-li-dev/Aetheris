using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>Reads region: as AnyOf, AllOf, Except, Above and Below over any Concept volumes, to any depth.</summary>
internal sealed record RegionGuides(IReadOnlyDictionary<string, BoundarySphere> Spheres, IReadOnlyDictionary<string, BoundaryBox> Boxes, IReadOnlyDictionary<string, BoundaryPlane> Planes,
    IReadOnlyDictionary<string, BoundaryCylinder> Cylinders, IReadOnlyDictionary<string, BoundaryCone> Cones, IReadOnlyDictionary<string, BoundaryFrustum> Frustums, IReadOnlyDictionary<string, BoundaryTorus> Tori,
    IReadOnlyDictionary<string, RegionNode.Guide> Sweeps, IReadOnlyDictionary<string, List<string>> Patterns)
{
    /// <summary>Null, with the expression that it cannot read.</summary>
    internal RegionNode? Read(ExpressionSyntax expression, out ExpressionSyntax? unread)
    {
        unread = null;
        if (FirmamentSyntaxValues.Reference(expression) is { } name)
        {
            if (Named(name) is { } guide) return guide;
            if (Patterns.TryGetValue(name, out var sites)) return new RegionNode.Any(sites.Select(Named).OfType<RegionNode>().ToArray());
        }
        if (expression is CallSyntax { Target: ReferenceSyntax { Name.Text: var function }, Arguments: { Count: > 0 } arguments } && arguments.All(a => a is { Name: null, Default: null }))
        {
            if (function is "Above" or "Below" && arguments.Count == 2 && FirmamentSyntaxValues.Reference(arguments[1].Value) is { } at && Planes.TryGetValue(at, out var plane))
            {
                if (Read(arguments[0].Value, out unread) is not { } of) return null;
                return new RegionNode.All([of, RegionNode.Half(at, plane.Origin, plane.Normal.ToVector() * (function == "Above" ? -1 : 1))]);
            }
            if (function is "AnyOf" or "AllOf" or "Except" && (function != "Except" || arguments.Count > 1))
            {
                var nodes = new List<RegionNode>(); foreach (var a in arguments) { if (Read(a.Value, out unread) is not { } node) return null; nodes.Add(node); }
                return function switch { "AnyOf" => new RegionNode.Any(nodes), "AllOf" => new RegionNode.All(nodes), _ => new RegionNode.Except(nodes[0], nodes.Skip(1).ToArray()) };
            }
        }
        unread = expression; return null;
    }

    /// <summary>The volumes of a region that a round names, by their own name without that of the layout. A pattern stands for its sites.</summary>
    internal IReadOnlySet<RegionNode.Guide> Find(RegionNode region, string name)
    {
        bool Is(string full) => full == name || full.EndsWith("." + name, StringComparison.Ordinal); var sites = Patterns.Where(p => Is(p.Key)).SelectMany(p => p.Value).ToHashSet(StringComparer.Ordinal);
        var found = RegionRounds.Leaves(region).Where(g => Is(g.Name) || sites.Contains(g.Name)).ToHashSet<RegionNode.Guide>(ReferenceEqualityComparer.Instance);
        if (found.Count == 0) throw new RegionRounds.Refused("junction-round-unknown", $"'{name}' is no volume of this region. It has {string.Join(", ", RegionRounds.Leaves(region).Select(g => g.Name.Split('.')[^1]).Distinct())}.");
        return found;
    }

    private RegionNode? Named(string name)
    {
        if (Sweeps.TryGetValue(name, out var sweep)) return sweep;
        if (Spheres.TryGetValue(name, out var sphere)) return RegionNode.Ball(name, sphere);
        if (Boxes.TryGetValue(name, out var box)) return RegionNode.Block(name, box);
        if (Cylinders.TryGetValue(name, out var cylinder)) return RegionNode.Shaft(name, cylinder);
        if (Cones.TryGetValue(name, out var cone)) return RegionNode.Taper(name, cone.Apex, cone.Axis.ToVector(), 0, cone.Height, 0, cone.Radius);
        if (Frustums.TryGetValue(name, out var frustum)) return RegionNode.Taper(name, frustum.Origin, frustum.Axis.ToVector(), frustum.From, frustum.To, frustum.BottomRadius, frustum.TopRadius);
        return Tori.TryGetValue(name, out var torus) ? RegionNode.Ring(name, torus) : null;
    }
}
