using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Brep;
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
    private const string BoxSingleEdgeRoute = "BoxSingleEdgeFinish";

    private static (BrepBody? Body, double RemovedVolume, IReadOnlyList<string> Diagnostics) BuildBoxSingleEdgeStock(
        FirmamentV2Document document, FirmamentV2SolidBinding solid, FirmamentV2BoxRecord box,
        FirmamentV2EdgeFinishDecl finish, BoxEdgeFacePair pair)
    {
        var frame = pair.Frame(box.Size);
        var span = new AirSourceSpan(finish.SourceSpan.Start, finish.SourceSpan.Length, document.ModelName);
        var feature = $"{solid.Name}.{finish.Name}";
        var fillet = finish.Kind == "Fillet";
        var (local, diagnostics) = fillet ? Fillet() : Chamfer();
        var removedArea = finish.Distance * finish.Distance * (fillet ? 1d - Math.PI / 4d : .5d);
        return (local is null ? null : FirmasmAssemblyExecutor.TransformBody(local, frame.ToWorld), removedArea * frame.Length, diagnostics);

        (BrepBody?, IReadOnlyList<string>) Fillet()
        {
            var result = AirLocalizedTangentBlendFilletCompiler.Compile(new(solid.Name, feature, finish.Name, frame.Width,
                frame.Length, frame.Height, "+X", "+Z", finish.Kind, finish.Distance, span));
            return (result.Succeeded ? result.Body : null, result.Diagnostics);
        }

        (BrepBody?, IReadOnlyList<string>) Chamfer()
        {
            var result = AirLocalizedPlanarReplacementChamferCompiler.Compile(new(solid.Name, feature, finish.Name, frame.Width,
                frame.Length, frame.Height, "+X", "+Z", finish.Kind, finish.Distance, span));
            return (result.Succeeded ? result.Body : null, result.Diagnostics);
        }
    }

    private static BoxEdgeFacePair? Corner(FirmamentV2EdgeFinishDecl finish) =>
        BoxEdgeFacePair.Parse(finish.FaceAxis, finish.Target) is { } pair
            ? BoxEdgeFacePair.FromFaces(pair.First, pair.Second) : null;

    private static bool Parallel(BoxEdgeFacePair a, BoxEdgeFacePair? b) =>
        b is not null && a.First[1] == b.First[1] && a.Second[1] == b.Second[1];

    // Sweep one exact cross section. Neighbouring corners spend the same side length,
    // and the retained planar sides must stay wide enough to support a real edge.
    private static (BrepBody? Body, double RemovedVolume, IReadOnlyList<string> Diagnostics) BuildParallelCorners(
        FirmamentV2SolidBinding solid, FirmamentV2BoxRecord box, FirmamentV2EdgeFinishDecl[] finishes,
        BoxEdgeFacePair first, out List<SemanticTopologyDescendant> replacements)
    {
        replacements = [];
        var z = "XYZ".Single(axis => axis != first.First[1] && axis != first.Second[1]) - 'X';
        var x = (z + 1) % 3;
        var y = (z + 2) % 3;
        var (w, d, h) = (box.Size[x], box.Size[y], box.Size[z]);
        var corners = new Dictionary<BoxEdgeFacePair, FirmamentV2EdgeFinishDecl>();
        foreach (var finish in finishes)
        {
            if (finish.Kind is not ("Fillet" or "Chamfer") || finish.SideDistance is not null
                || finish.Corner is not null || finish.ImportedTarget is not null
                || !double.IsFinite(finish.Distance) || finish.Distance < .01)
                return (null, 0, [$"Use a fillet or equal-distance chamfer of at least 0.01 mm for {finish.Name}."]);
            if (!corners.TryAdd(Corner(finish)!, finish))
                return (null, 0, [$"That corner already has a finish. Edit it instead of adding {finish.Name}."]);
        }

        (int X, int Y)[] signs = [(1, -1), (1, 1), (-1, 1), (-1, -1)];
        static string Face(int axis, int sign) => (sign > 0 ? "+" : "-") + "XYZ"[axis];
        var ordered = signs.Select(s => corners.GetValueOrDefault(BoxEdgeFacePair.FromFaces(Face(x, s.X), Face(y, s.Y))!)).ToArray();
        const string name = "CornerOutline";
        var segments = new List<ResolvedProfileSegment2D>();
        void Add(string id, LineArcProfileCurve2D curve) =>
            segments.Add(new(id, curve, new ProfileSegmentProvenance(id, name, "generated", "box-corner", "XY")));
        double removed = 0;
        for (int i = 0; i < 4; i++)
        {
            var horizontal = i % 2 == 0;
            var previous = ordered[(i + 3) % 4]?.Distance ?? 0;
            var r = ordered[i]?.Distance ?? 0;
            if ((horizontal ? w : d) - previous - r < .01 - 1e-9)
                return (null, 0, ["Leave at least 0.01 mm of straight edge between adjacent corners."]);
            var (sx, sy) = signs[i];
            var (u, v) = (sx * w / 2, sy * d / 2);
            var center = (u - sx * r, v - sy * r);
            var start = horizontal ? (-u + sx * previous, v) : (u, -v + sy * previous);
            var entry = horizontal ? (center.Item1, v) : (u, center.Item2);
            var exit = horizontal ? (u, center.Item2) : (center.Item1, v);
            Add($"side:{i}", new LineArcLineSegment2D(start, entry));
            if (ordered[i] is not { } finish) continue;
            var round = finish.Kind == "Fillet";
            Add($"edgefinish:{finish.Name}", round
                ? new LineArcCircularArc2D(center, r, (i - 1) * Math.PI / 2, Math.PI / 2)
                : new LineArcLineSegment2D(entry, exit));
            removed += h * r * r * (round ? 1 - Math.PI / 4 : .5);
        }

        var outline = new ResolvedProfile2D(name, "XY", [new ResolvedProfileLoop2D($"{name}.Outer", true, segments)]);
        var op = new PrismaticProfileOperation("Stock", PrismaticProfileIntent.Base, name, 0d, h, "Stock", "primitive", null, null);
        var composition = new PrismaticProfileCompositionFeature(solid.Name, "XY", "+Z",
            new PrismaticProfilePlacement("LegacyImplicitWorldXY", 0, 0, 0, "XY", "+Z", "+X", false), [op], [0d, h], "primitive");
        var stack = PrismaticSectionStackCompiler.Normalize(new PrismaticProfileCompositionParseResult(composition,
            new Dictionary<string, ResolvedProfile2D> { [name] = outline }, []), out var diagnostics);
        if (stack is null) return (null, 0, diagnostics);
        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        if (emitted.Body is null || emitted.Correspondence is null) return (null, 0, emitted.Diagnostics);
        foreach (var finish in finishes)
        {
            var id = $"edgefinish:{finish.Name}";
            var faces = emitted.Correspondence.Descendants.Where(d =>
                d.Role == SemanticTopologyRole.ExtrusionSideFace && d.SourceStableId == id).ToArray();
            if (faces.Length != 1) return (null, 0, [$"Lost side correspondence for {id}."]);
            replacements.Add(new($"{id}:replacement", "Face", SemanticTopologyRole.EdgeFinishReplacementFace,
                id, Face: faces[0].Face, ParentStableId: finish.Name));
        }
        if (z == 2) return (emitted.Body, removed, []);
        // Cyclic permutation preserves handedness. Stock is centered in XY and sits on Z=0.
        var matrix = new double[16];
        matrix[x] = matrix[4 + y] = matrix[8 + z] = matrix[15] = 1;
        matrix[12 + z] = -h / 2;
        matrix[14] = box.Size[2] / 2;
        return (FirmasmAssemblyExecutor.TransformBody(emitted.Body, Transform3D.FromRowMajor(matrix)), removed, []);
    }

    private static SemanticTopologyCorrespondence? SingleCornerCorrespondence(BrepBody body,
        FirmamentV2SolidBinding solid, FirmamentV2BoxRecord box, FirmamentV2EdgeFinishDecl finish)
    {
        var stock = AttachBoxThroughHoles(body, solid.Name, solid.Name, box.Size,
            [], [BoxSingleEdgeReplacement(finish)], BoxSingleEdgeRoute);
        return stock.Correspondence is { } c && Corner(finish) is { } pair ? RemainingCorners(c, body, box, pair) : null;
    }

    private static SemanticTopologyCorrespondence RemainingCorners(SemanticTopologyCorrespondence correspondence,
        BrepBody body, FirmamentV2BoxRecord box, BoxEdgeFacePair first)
    {
        var indexed = BoxConstructionCorrespondence.WithStockEdges(correspondence, body, box.Size);
        return indexed with { Descendants = indexed.Descendants.Where(d => d.Role != SemanticTopologyRole.BoxEdge
            || Parallel(first, BoxEdgeFacePair.FromSelector(d.FirmamentSelector))).ToArray() };
    }

    private static SemanticTopologyDescendant BoxSingleEdgeReplacement(FirmamentV2EdgeFinishDecl finish) =>
        // The localized emitter creates both end faces, then the swept sides in cross-section order.
        new($"edgefinish:{finish.Name}:replacement", "Face", SemanticTopologyRole.EdgeFinishReplacementFace,
            $"edgefinish:{finish.Name}", Face: new FaceId(5), ParentStableId: finish.Name);

    private static KernelResult<FirmamentStepExportResult> ExportV2BoxSingleEdge(
        FirmamentV2Document document, FirmamentV2SolidBinding solid, FirmamentV2BoxRecord box,
        FirmamentV2EdgeFinishDecl finish, BoxEdgeFacePair pair)
    {
        var (body, _, diagnostics) = BuildBoxSingleEdgeStock(document, solid, box, finish, pair);
        if (body is null)
            return CombinedFailure("BoxSingleEdgeSizeRejected: The finish must fit both faces at the selected corner.", diagnostics, finish.SourceSpan);
        var proof = BrepExportPreflight.Validate(body);
        if (!proof.IsValid || !FirmamentManifoldChecker.IsManifold(body))
            return CombinedFailure("BoxSingleEdgePreflightFailed: The finished Box failed analytic validation.", proof.Diagnostics.Select(d => d.Message), finish.SourceSpan);
        var support = ValidateV2PmiExportSupport(document);
        if (!support.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(support.Diagnostics);
        var pmi = BuildV2SemanticPmi(document, [], solid.Name, body: body);
        var step = Step242Exporter.ExportBody(body, pmi);
        if (!step.IsSuccess) return KernelResult<FirmamentStepExportResult>.Failure(step.Diagnostics);
        var imported = Step242Importer.ImportBody(step.Value);
        if (!imported.IsSuccess || !FirmamentManifoldChecker.IsManifold(imported.Value))
            return CombinedFailure("BoxSingleEdgeRoundtripFailed: STEP did not retain one closed solid.", imported.Diagnostics.Select(d => d.Message), finish.SourceSpan);
        return KernelResult<FirmamentStepExportResult>.Success(new(step.Value, document.ModelName, 0, "box-single-edge-finish", BoxSingleEdgeRoute)
        {
            RuntimeStepPmi = pmi,
            RuntimeBody = body,
            RuntimeCorrespondence = SingleCornerCorrespondence(body, solid, box, finish),
            MaterializedFeatures = FirmamentFeatureAccounting.Receipts(solid.Name, "EdgeFinish", finish.Name),
            EngineeringFeatures = [new(finish.Name, "EdgeFinish", $"edgefinish:{finish.Name}", solid.Name,
                finish.FaceAxis, pair.Selector, finish.Distance, finish.Kind == "Fillet" ? "Radius" : "Distance", "Remove",
                PolicySource: finish.Kind, MaterializationRoute: BoxSingleEdgeRoute)]
        });
    }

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
