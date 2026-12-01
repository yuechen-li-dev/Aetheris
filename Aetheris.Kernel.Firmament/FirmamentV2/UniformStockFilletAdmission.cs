namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>Shared AST admission for one whole-stock finish. No arbitrary-body promise.</summary>
internal static class UniformStockFilletAdmission
{
    internal const string Code = "firmament-v2-uniform-stock-fillet-unsupported";
    internal static string? Error(IReadOnlyList<FirmamentV2SolidBinding> solids, IReadOnlyList<FirmamentV2ModifyBlock> modifies, bool hasOtherEdits = false)
    {
        var finishes = modifies.SelectMany(m => m.EdgeFinishes ?? []).ToArray();
        if (!finishes.Any(f => f.Target == "AllEdges")) return null;
        if (solids.Count != 1 || solids[0].Primitive is not (FirmamentV2BoxRecord or FirmamentV2PolyhedronRecord or FirmamentV2ConvexHullRecord)
            || solids[0].ConstructionPolicy != FirmamentV2ConstructionPolicy.Solid)
            return "target: AllEdges stock finishing requires an untouched Box, regular Polyhedron<4|6|8|12|20> or ConvexHull. Use an admitted local EdgeFinish selection for other stocks.";
        if (hasOtherEdits || modifies.Count != 1 || modifies[0].TargetSolid != solids[0].Name || finishes.Length != 1
            || modifies[0].Regions.Count != 0 || modifies[0].SemanticHoles.Count != 0 || modifies[0].Perforations is { Count: > 0 })
            return "target: AllEdges requires one finish on untouched stock. Combining whole-stock rounding with holes, other finishes or body edits is currently unsupported.";
        var finish = finishes[0];
        if (finish.FaceAxis.Length != 0 || finish.Kind is not ("Fillet" or "Chamfer"))
            return "target: AllEdges requires a Fillet or Chamfer with no face selector.";
        if (finish.Kind == "Chamfer" && (finish.Corner is null || solids[0].Primitive is FirmamentV2ConvexHullRecord))
            return "target: AllEdges chamfer currently admits Box and regular Polyhedron with an explicit Flat or Miter corner policy.";
        if (!double.IsFinite(finish.Distance) || finish.Distance <= 0)
            return "target: AllEdges requires a finite positive radius or setback.";
        return null;
    }
}
