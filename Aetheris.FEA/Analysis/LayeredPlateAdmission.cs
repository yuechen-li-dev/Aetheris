using Aetheris.Continuum.Regions.Analytic;

namespace Aetheris.FEA.Analysis;

internal static class LayeredPlateAdmission
{
    // Local X runs from clamp to loaded edge. Local Y completes a right-handed frame with +Z.
    internal static (int X,int Y,string Opposite) Frame(LinearElasticAnalysisIr analysis)
    {
        var body = analysis.Body.Id;
        var edge = analysis.Constraints[0].Region;
        if (edge.Body != body) return default;
        foreach (var (side,x,y,opposite) in new[] { ("-X",1,0,"+X"), ("+X",-1,0,"-X"), ("-Y",0,1,"+Y"), ("+Y",0,-1,"-Y") })
            if (edge.Path == $"{body}.face({side})") return (x,y,$"{body}.face({opposite})");
        return default;
    }

    internal static void Validate(LinearElasticAnalysisIr a,List<AnalysisDiagnostic> diagnostics)
    {
        void Reject(string code,string message) =>
            diagnostics.Add(new(code,AnalysisDiagnosticSeverity.Error,message,a.Provenance));

        if (a.Body.SourceKind != nameof(AnalysisGeometrySourceKind.FirmamentNative)
            || a.Body.ContinuumRegion is not (AxisAlignedBoxRegion or BlockWithCylindricalHoleRegion or Geometry.PerforatedStock)
            || a.ExperimentalShell != null || a.MidsurfacePatchGraph != null)
            Reject("layered-geometry","Use flat XY stock with interior through holes or axis-aligned capsule slots. Remove shell settings.");
        if(a.Body.Openings.Any(o=>o.HalfSpine.X!=0 && o.HalfSpine.Y!=0))
            Reject("layered-slot-axis","Align slots to X or Y or choose ProductionSolid for angled slots.");
        if(a.Body.Openings.Count>32) Reject("layered-opening-count","Use at most 32 openings for plate recovery.");
        var bounds = a.Body.ContinuumRegion.Bounds;
        var thickness = bounds.Max.Z - bounds.Min.Z;
        if (thickness>=Math.Min(bounds.Max.X-bounds.Min.X,bounds.Max.Y-bounds.Min.Y))
            Reject("layered-span","LayeredPlate needs Z to be the thin direction. Reorient the part or use a solid analysis.");
        if (a.LayeredPlate is not { } settings)
            Reject("layered-settings","LayeredPlate requires plate discretization settings.");
        else
        {
            if (settings.Order is not (3 or 5 or 7))
                Reject("layered-order","Choose Order 3, 5 or 7 for the highest odd through-thickness stress mode.");
            if (settings.RimSplits is < 0 or > 4)
                Reject("layered-depth","Use MaxSubdivisionDepth between 0 and 4 for local opening refinement.");
            if (settings.Along < 2 || settings.Across < 2 || (long)settings.Along * settings.Across > 4096)
                Reject("layered-grid","Use at least two MasterGrid cells per axis and at most 4096 total.");
            if (!double.IsFinite(settings.ThicknessMeters) || settings.ThicknessMeters <= 0 ||
                Math.Abs(settings.ThicknessMeters-thickness) > Math.Max(1e-12,1e-9*thickness))
                Reject("layered-thickness","Remove Thickness to use the Box thickness or match its Z size.");
        }
        if (a.Constraints.Count != 1 || Frame(a).Opposite == null ||
            !a.Constraints[0].Components.SetEquals(Enum.GetValues<DisplacementComponent>()) ||
            a.Constraints[0].ValueMeters.Length != 0)
        {
            Reject("layered-clamp","Fix X, Y and Z at zero on one entire side face (±X or ±Y). This clamps plate rotations too.");
            return;
        }
        var (x,_,opposite) = Frame(a);
        double area = thickness * (x == 0 ? bounds.Max.X-bounds.Min.X : bounds.Max.Y-bounds.Min.Y);
        if (a.Loads.Count != 1 || a.Loads.Any(l => l.Region.Body != a.Body.Id || l.Region.Path != opposite ||
            l.VectorSi.X != 0 || l.VectorSi.Y != 0 || l.VectorSi.Z == 0 ||
            !double.IsFinite(l.VectorSi.Z) || !double.IsFinite(l.VectorSi.Z * area) ||
            (l.Kind,l.Distribution) is not ((BoundaryLoadKind.ResultantForce,LoadDistributionPolicy.TotalResultantOverSelectedArea)
                or (BoundaryLoadKind.Traction,LoadDistributionPolicy.TractionPerUnitArea))))
            Reject("layered-load",$"Apply one nonzero Z Force or Traction to {opposite}. Remove pressure, in-plane and additional loads.");
    }
}
