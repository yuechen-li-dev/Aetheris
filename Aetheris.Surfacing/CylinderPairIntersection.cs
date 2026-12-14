using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Numerics;

namespace Aetheris.Surfacing;

public static partial class BoundedSurfaceIntersector
{
    // Trace each regular branch once around the smaller cylinder. The angle
    // stays continuous across both UV seams. Full-period supports accept U
    // modulo 2π, while V always uses the original cylinder origin and axis.
    private static SurfaceIntersectionResult CylinderPair(SurfaceIntersectionRequest request,
        CylinderSurface a, CylinderSurface b)
    {
        SurfaceIntersectionResult Deferred(string reason) =>
            Failure(request, SurfaceIntersectionClassification.Unsupported, reason);
        SurfaceIntersectionResult Failed(string reason) =>
            Failure(request, SurfaceIntersectionClassification.NumericalFailure, reason);

        if (double.Abs(a.Radius - b.Radius) <= request.IntersectionTolerance)
            return Deferred("surf-cylinder-equal-or-unresolved-radii");
        var swap = a.Radius < b.Radius;
        var (host, tool) = swap ? (b, a) : (a, b);
        var (hostDomain, toolDomain) = swap ? (request.DomainB, request.DomainA) : (request.DomainA, request.DomainB);
        if (!FullPeriod(hostDomain) || !FullPeriod(toolDomain))
            return Deferred("surf-cylinder-partial-angular-trim");
        var z = host.Axis.ToVector();
        var hostV = (tool.Origin - host.Origin).Dot(z);
        var center = host.Origin + z * hostV;
        var toolV = (center - tool.Origin).Dot(tool.Axis.ToVector());
        var domain = new ParameterInterval(0, double.Tau);
        var linear = request.IntersectionTolerance;
        // For y=e+r cos(t) the axial extent is sqrt(R²-y²). A bore
        // entirely to one side of the axis can clear a shorter cutter.
        var eccentricity = double.Abs((tool.Origin - host.Origin).Dot(z.Cross(tool.Axis.ToVector())));
        var reach = eccentricity + tool.Radius;
        if (host.Radius - reach <= linear)
            return Deferred("surf-cylinder-side-contact-or-breakout");
        var nearest = double.Max(0, eccentricity - tool.Radius);
        var gap = double.Sqrt((host.Radius - reach) * (host.Radius + reach));
        var extent = double.Sqrt((host.Radius - nearest) * (host.Radius + nearest));
        var edgeBudget = double.Min(linear, request.PcurveTolerance / 2);
        if (!(edgeBudget > 0)) return Failed("surf-cylinder-tolerance-exhausted");
        var branches = new List<SurfaceIntersectionBranch>(2);
        foreach (var side in new[] { CylinderIntersectionBranch.PositiveCutterAxis, CylinderIntersectionBranch.NegativeCutterAxis })
        {
            var exact = CylinderCylinderIntersectionCurve.CreateOffset(host, tool, side, domain,
                tolerance: new ToleranceContext(linear, 1e-9));
            if (!exact.IsSuccess) return Deferred(exact.Diagnostics[0].Source ?? "surf-cylinder-unsupported");

            // Extrema over the whole revolution. Never return one complete
            // branch alongside a silently dropped, partially clipped one.
            var positive = side == CylinderIntersectionBranch.PositiveCutterAxis;
            var low = toolV + (positive ? gap : -extent);
            var high = toolV + (positive ? extent : -gap);
            if (Outside(hostDomain, hostV - tool.Radius, hostV + tool.Radius) || Outside(toolDomain, low, high)) continue;
            if (!Interior(hostDomain, hostV - tool.Radius, hostV + tool.Radius) || !Interior(toolDomain, low, high))
                return Deferred("surf-cylinder-axial-trim-required");

            var edge = CylinderIntersectionCurveRealizer.Realize(exact.Value, new ToleranceContext(edgeBudget, 1e-9));
            if (!edge.IsSuccess) return Failed(edge.Diagnostics[0].Source ?? "surf-cylinder-edge-fit-failed");
            var pair = CylinderIntersectionPcurveRealizer.Realize(edge.Value, new ToleranceContext(request.PcurveTolerance, 1e-9));
            if (!pair.IsSuccess) return Failed(pair.Diagnostics[0].Source ?? "surf-cylinder-pcurve-fit-failed");

            var fit = pair.Value;
            var mismatch = double.Max(fit.HostEdgeMismatchBoundMm, fit.ToolEdgeMismatchBoundMm);
            if (!double.IsFinite(mismatch) || mismatch > request.PcurveTolerance ||
                fit.Edge.CertifiedDeviationBoundMm > linear)
                return Failed("surf-cylinder-trace-outside-tolerance");

            var hostUv = PcurveGeometry.Polynomial(domain, fit.Host);
            var toolUv = PcurveGeometry.Polynomial(domain, fit.Tool);
            var residual = 0d;
            var samples = 0;
            // Independently check the assembled splines at all shared breakpoints
            // and span midpoints in addition to the continuous Hermite bounds.
            var knots = fit.Edge.Curve.KnotValues.Concat(fit.Host.KnotValues).Concat(fit.Tool.KnotValues).Distinct().Order();
            var previous = domain.Start;
            foreach (var t in knots)
            {
                if (t > previous) Check((previous + t) / 2);
                Check(t);
                previous = t;
            }
            if (!double.IsFinite(residual) || residual > request.PcurveTolerance)
                return Failed("surf-cylinder-pcurve-lift-mismatch");

            branches.Add(new($"{request.SupportA}|{request.SupportB}|{side}", CurveGeometry.FromCertifiedIntersection(fit.Edge),
                domain, swap ? toolUv : hostUv, swap ? hostUv : toolUv, true, true,
                new(linear, request.PcurveTolerance, residual, samples, "perpendicular-cylinder-adaptive-hermite")) { CylinderFit = fit });

            void Check(double t)
            {
                var point = fit.Edge.Curve.Evaluate(t);
                var h = hostUv.Evaluate(t);
                var k = toolUv.Evaluate(t);
                residual = double.Max(residual, double.Max((host.Evaluate(h.U, h.V) - point).Length,
                    (tool.Evaluate(k.U, k.V) - point).Length));
                samples++;
            }
        }
        return Complete(request, branches);

        static bool FullPeriod(SurfaceParameterDomain d) => double.Abs(d.UMax - d.UMin - double.Tau) <= 1e-12;
        bool Outside(SurfaceParameterDomain d, double min, double max) => max < d.VMin - linear || min > d.VMax + linear;
        bool Interior(SurfaceParameterDomain d, double min, double max) => min > d.VMin + linear && max < d.VMax - linear;
    }
}
