using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Kernel.Firmament.Execution;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    private static PrismaticSectionStackEmissionResult AttachBoxThroughHoles(BrepBody body, string planId, string bodyName,
        IReadOnlyList<double> size, IReadOnlyList<AirHoleFeature> holes, IEnumerable<SemanticTopologyDescendant> finishFaces,
        string finishRoute, bool allowConvexRoundedCorner = false)
    {
        // The oriented Box emitter produces one cap for each world-Z direction. A fillet
        // trim may reference a larger circle whose untrimmed extent lies outside the stock.
        var tops = FirmamentSelectorResolver.ResolveUniquePlanarFace(body, "top_face");
        var bottoms = FirmamentSelectorResolver.ResolveUniquePlanarFace(body, "bottom_face");
        if (tops.Count != 1 || bottoms.Count != 1)
            return new(null, null, ["BoxFinishHoleSupportLost: Expected one retained top and bottom plane."]);

        var caps = BoxConstructionCorrespondence.RetainedCaps(bodyName, bottoms[0], tops[0], body);
        var entry = caps.Single(face => face.Face == tops[0]);
        var descendants = caps.Select(face => face == entry ? face with { SupportOrigin = [0d, 0d, size[2]] } : face);
        var correspondence = new SemanticTopologyCorrespondence(bodyName,
            [.. descendants, .. finishFaces], [finishRoute, "OrientedBoxStock"]);
        var points = body.Topology.Vertices.ToDictionary(vertex => vertex.Id, vertex =>
            body.TryGetVertexPoint(vertex.Id, out var point) ? point : throw new InvalidOperationException("Missing Box rim vertex."));
        var topology = new PrismaticSectionStackTopologyPlan(planId, body.Topology, body.Geometry, body.Bindings, points,
            [], correspondence, correspondence.ProvenanceChain);
        var emitted = new PrismaticSectionStackEmissionResult(body, new(planId, points.Count, body.Topology.Edges.Count(),
            body.Topology.Faces.Count(), finishRoute, true, correspondence, topology), [], correspondence);
        foreach (var hole in holes)
        {
            var section = BoxThroughHoleSection(hole);
            var cut = new PrismaticFaceHoleFeature(hole.Name, $"hole:{hole.FeatureId}", "", section.CenterX, section.CenterY,
                hole.Shaft.Diameter, hole.Stack.Kind == AirHoleStackKind.SimpleShaft ? "Shaft" : hole.Stack.Kind.ToString(),
                2d * (section.CounterboreRadius ?? section.CountersinkRadius), section.CounterboreDepth, section.CountersinkAngleDegrees);
            // The two signs of a Box face share the same positive U,V axes. Resolve the mouth in
            // stock space before looking up the retained support, whose local frame may have flipped.
            var outward = hole.Axis.Direction.ToVector();
            var mouth = Math.Abs(outward.X) > .5d ? new Point3D(outward.X * size[0] / 2, cut.X, cut.Y)
                : Math.Abs(outward.Y) > .5d ? new Point3D(cut.X, outward.Y * size[1] / 2, cut.Y)
                : new Point3D(cut.X, cut.Y, outward.Z > 0 ? size[2] : 0);
            emitted = PlanarFaceThroughHole.Apply(emitted, cut with { WorldMouth = mouth, WorldAxis = -outward },
                allowConvexRoundedCorner);
            if (emitted.Body is null) return emitted;
        }
        return emitted;
    }
}
