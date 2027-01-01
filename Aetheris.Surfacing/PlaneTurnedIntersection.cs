using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Intersections;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public static partial class BoundedSurfaceIntersector
{
    private static bool IsTurned(SurfaceGeometry s) => s.Cone is not null || s.Sphere is not null || s.Torus is not null;

    // The whole section is found first. A plane window that holds all of a curve keeps it and one that holds none drops it;
    // a window that cuts through a curve is refused, since trimming it is not done here.
    private static SurfaceIntersectionResult PlaneTurned(SurfaceIntersectionRequest request, bool reverse)
    {
        var r = reverse ? Swap(request) : request;
        var plane = r.SurfaceA.Plane!.Value; var window = r.DomainA; var trim = r.DomainB;
        var budget = double.Min(r.IntersectionTolerance, r.PcurveTolerance);
        SurfaceIntersectionResult Refuse(SurfaceIntersectionClassification why, string code) => Failure(request, why, code);
        if (trim.UMax - trim.UMin < double.Tau - 1e-9 || r.SurfaceB.Torus is not null && trim.VMax - trim.VMin < double.Tau - 1e-9)
            return Refuse(SurfaceIntersectionClassification.Unsupported, "surf-turned-partial-turn");

        var (verdict, arcs) = PlaneTurnedSection.Cut(plane, r.SurfaceB, trim.VMin, trim.VMax, r.IntersectionTolerance, budget * .1);
        switch (verdict)
        {
            case SectionVerdict.Contact: return Refuse(SurfaceIntersectionClassification.TangentContact, "surf-turned-tangent-contact");
            case SectionVerdict.Singular: return Refuse(SurfaceIntersectionClassification.Ambiguous, "surf-turned-through-apex");
            case SectionVerdict.Unresolved: return Refuse(SurfaceIntersectionClassification.NumericalFailure, "surf-turned-section-unresolved");
        }
        var branches = new List<SurfaceIntersectionBranch>();
        foreach (var arc in arcs)
        {
            var (curve, interval) = (arc.Span.Curve, arc.Span.Interval);
            const int samples = 256;
            var seen = Enumerable.Range(0, samples + 1).Select(i => PlaneUv(plane, SurfacePairCurve.Evaluate(curve, interval.Start + (interval.End - interval.Start) * i / samples)))
                .Select(uv => uv.U >= window.UMin && uv.U <= window.UMax && uv.V >= window.VMin && uv.V <= window.VMax).ToArray();
            if (seen.All(x => !x) && !Covers(seen.Length)) continue;
            if (!seen.All(x => x)) return Refuse(SurfaceIntersectionClassification.Unsupported, "surf-turned-window-crosses-section");
            // Beside a pole the longitude races, and a trace in it cannot be held to the budget.
            if (r.SurfaceB.Sphere is { } ball && double.Abs(double.Abs((plane.Origin - ball.Center).Dot(plane.Normal.ToVector())) - double.Abs(plane.Normal.ToVector().Dot(ball.Axis.ToVector())) * ball.Radius) < 3e-2 * ball.Radius
                && double.Abs(plane.Normal.ToVector().Dot(ball.Axis.ToVector())) < 1 - 1e-12)
                return Refuse(SurfaceIntersectionClassification.Ambiguous, "surf-turned-near-pole");
            if (BrepPcurveRecovery.TryBuildAtEdgeParameter(r.SurfaceA, curve, interval, budget) is not { } onPlane || BrepPcurveRecovery.TryBuildAtEdgeParameter(r.SurfaceB, curve, interval, budget) is not { } onTurned)
                return Refuse(SurfaceIntersectionClassification.NumericalFailure, "surf-turned-trace-unproved");
            var kind = curve.Line3 is not null ? "line" : curve.Circle3 is not null ? "circle" : curve.Ellipse3 is not null ? "ellipse" : "section";
            var branch = Branch(request, branches.Count == 0 ? kind : $"{kind}-{branches.Count}", curve, interval, reverse ? onTurned : onPlane, reverse ? onPlane : onTurned);
            if (!(branch.Evidence.MaximumResidual <= double.Min(r.IntersectionTolerance, r.PcurveTolerance))) return Refuse(SurfaceIntersectionClassification.NumericalFailure, "surf-turned-trace-unproved");
            branches.Add(branch);

            // Nothing seen in the window is only proof when no gap between samples could hide a corner of it.
            bool Covers(int count)
            {
                var points = Enumerable.Range(0, count).Select(i => PlaneUv(plane, SurfacePairCurve.Evaluate(curve, interval.Start + (interval.End - interval.Start) * i / samples))).ToArray();
                return points.Zip(points.Skip(1)).Any(p =>
                {
                    var reach = double.Hypot(p.Second.U - p.First.U, p.Second.V - p.First.V);
                    var (u, v) = ((p.First.U + p.Second.U) / 2, (p.First.V + p.Second.V) / 2);
                    return u > window.UMin - reach && u < window.UMax + reach && v > window.VMin - reach && v < window.VMax + reach;
                });
            }
        }
        return Complete(request, branches);
    }
}
