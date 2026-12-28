using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Blends;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament;

public static partial class FirmamentBuildAndExport
{
    private const string BoxEdgeRoute = "BoxEdgeFinish";

    /// <summary>The Box with any of its edges rounded or chamfered, all in one construction, standing on Z = 0.</summary>
    private static (BrepBody? Body, IReadOnlyList<string> Diagnostics) BuildBoxEdgeStock(
        FirmamentV2BoxRecord box, IReadOnlyList<FirmamentV2EdgeFinishDecl> finishes, out List<SemanticTopologyDescendant> replacements)
    {
        replacements = [];
        var byEdge = new Dictionary<BoxEdgeFacePair, FirmamentV2EdgeFinishDecl>();
        foreach (var finish in finishes)
        {
            if (BoxEdges(finish) is not { Count: > 0 } pairs || finish.Kind is not ("Fillet" or "Chamfer") || finish.SideDistance is not null
                || finish.Corner is not null || finish.ImportedTarget is not null || !double.IsFinite(finish.Distance) || finish.Distance < .01)
                return (null, [$"Use a fillet Radius or chamfer Distance of at least 0.01 mm for {finish.Name}."]);
            foreach (var pair in pairs)
                if (!byEdge.TryAdd(pair, finish))
                    return (null, [$"{pair.Selector} is already finished by {byEdge[pair].Name}; {finish.Name} selects it again."]);
        }
        double[] low = [-box.Size[0] / 2, -box.Size[1] / 2, 0], high = [box.Size[0] / 2, box.Size[1] / 2, box.Size[2]];
        var stock = BrepPrimitives.CreateBox(box.Size[0], box.Size[1], box.Size[2]);
        if (!stock.IsSuccess) return (null, stock.Diagnostics.Select(d => d.Message).ToArray());
        var sharp = FirmamentPrimitiveExecutionTranslation.TranslateBody(stock.Value, new Vector3D(0, 0, box.Size[2] / 2));

        static double Along(Point3D p, char axis) => axis switch { 'X' => p.X, 'Y' => p.Y, _ => p.Z };
        double Side(string face) => (face[0] == '+' ? high : low)[face[1] - 'X'];
        bool On(Point3D p, string face) => double.Abs(Along(p, face[1]) - Side(face)) < 1e-7;
        FirmamentV2EdgeFinishDecl? FinishAt(Point3D p) => byEdge.Where(x => On(p, x.Key.First) && On(p, x.Key.Second)).Select(x => x.Value).FirstOrDefault();
        var chamfered = new HashSet<EdgeId>();
        var finished = UniformRounding.RoundSelectedEdges(sharp, edge =>
        {
            if (FinishAt(edge.Midpoint) is not { } finish) return null;
            if (finish.Kind == "Chamfer") chamfered.Add(edge.Edge);
            return finish.Distance;
        }, null, chamfered.Contains);
        if (!finished.IsSuccess) return (null, finished.Diagnostics.Select(d => d.Message).ToArray());
        var body = finished.Value;

        // A finish's face is the one that is neither a side of the Box nor, for a corner's ball, a sphere.
        foreach (var (pair, finish) in byEdge)
        {
            var face = body.Topology.Faces.SingleOrDefault(f => body.TryGetFaceSurfaceGeometry(f.Id, out var surface) && surface is not null
                && surface.Kind == (finish.Kind == "Fillet" ? SurfaceGeometryKind.Cylinder : SurfaceGeometryKind.Plane)
                && Faces(surface, pair, finish));
            if (face is null) return (null, [$"The face of {finish.Name} on {pair.Selector} could not be identified."]);
            var side = finish.Target == "Boundary" ? $":{pair.Selector}" : "";
            replacements.Add(new($"edgefinish:{finish.Name}:replacement{side}", "Face", SemanticTopologyRole.EdgeFinishReplacementFace,
                $"edgefinish:{finish.Name}", Face: face.Id, ParentStableId: finish.Name));
        }
        return (body, []);

        // The strip's axis, or its flat, lies one setback in from both of the edge's sides.
        bool Faces(SurfaceGeometry surface, BoxEdgeFacePair pair, FirmamentV2EdgeFinishDecl finish)
        {
            double Inset(Point3D p, string face) => (Side(face) - Along(p, face[1])) * (face[0] == '+' ? 1 : -1);
            var free = "XYZ".Single(axis => axis != pair.First[1] && axis != pair.Second[1]);
            if (surface.Cylinder is { } cylinder)
                return double.Abs(double.Abs(Along(Point3D.Origin + cylinder.Axis.ToVector(), free)) - 1) < 1e-9
                    && double.Abs(Inset(cylinder.Origin, pair.First) - finish.Distance) < 1e-7 && double.Abs(Inset(cylinder.Origin, pair.Second) - finish.Distance) < 1e-7;
            var plane = surface.Plane!.Value; var n = Point3D.Origin + plane.Normal.ToVector();
            return double.Abs(Along(n, free)) < 1e-9 && double.Abs(Along(n, pair.First[1])) > 0.1 && double.Abs(Along(n, pair.Second[1])) > 0.1
                && double.Abs(Inset(plane.Origin, pair.First) + Inset(plane.Origin, pair.Second) - finish.Distance) < 1e-7;
        }
    }

    private static BoxEdgeFacePair? Corner(FirmamentV2EdgeFinishDecl finish) =>
        BoxEdgeFacePair.Parse(finish.FaceAxis, finish.Target) is { } pair
            ? BoxEdgeFacePair.FromFaces(pair.First, pair.Second) : null;

    /// <summary>The Box edges a finish selects: the one its two faces share, or a face's four.</summary>
    private static IReadOnlyList<BoxEdgeFacePair> BoxEdges(FirmamentV2EdgeFinishDecl finish) =>
        finish.Target == "Boundary"
            ? new[] { "+X", "-X", "+Y", "-Y", "+Z", "-Z" }.Select(other => BoxEdgeFacePair.FromFaces(finish.FaceAxis, other)).OfType<BoxEdgeFacePair>().ToArray()
            : Corner(finish) is { } pair ? [pair] : [];

    private static SemanticTopologyCorrespondence? BoxThroughHolePickEdges(SemanticTopologyCorrespondence? correspondence,
        BrepBody body, FirmamentV2SolidBinding solid, FirmamentV2BoxRecord box, IReadOnlyList<AirHoleFeature> holes)
    {
        if (holes.Any(hole => hole.EndCondition is not AirHoleEndCondition.ThroughAll || hole.Axis.Direction.Z < 1d - 1e-9))
            return correspondence;
        var top = FirmamentSelectorResolver.ResolveSupportPlaneFaces(body, "top_face");
        var bottom = FirmamentSelectorResolver.ResolveSupportPlaneFaces(body, "bottom_face");
        if (top.Count != 1 || bottom.Count != 1 || body.Topology.GetFace(top[0]).LoopIds.Count != holes.Count + 1
            || body.Topology.GetFace(bottom[0]).LoopIds.Count != holes.Count + 1)
            return correspondence;
        var stock = BoxConstructionCorrespondence.RetainedCaps(solid.Name, bottom[0], top[0], body);
        if (stock.Count != 6) return correspondence;
        correspondence ??= new(solid.Name, stock, ["RetainedBoxCaps"]);
        return BoxConstructionCorrespondence.WithStockEdges(correspondence, body, box.Size);
    }
}
