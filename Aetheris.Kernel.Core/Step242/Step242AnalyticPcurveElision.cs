using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Step242;

internal static class Step242AnalyticPcurveElision
{
    // Keep the UV representation for the whole part if any edge use needs
    // it. In particular, an exported seam always keeps both of its pcurves.
    internal static bool CanOmit(BrepBody body) => body.Topology.Coedges.All(use => IsRedundant(body, use));

    private static bool IsRedundant(BrepBody body, Coedge use)
    {
        if (!body.Bindings.TryGetPcurveBinding(use.Id, out var binding)
            || binding.SourceStepPcurveEntityId is not null
            || binding.Qualification is not { } qualification
            || qualification.Origin == PcurveBindingOrigin.SourceValidated
            || qualification.RecoveryMethod.StartsWith(BrepPcurveRecovery.SourceTolerantMethod, StringComparison.Ordinal)
            || !body.Bindings.TryGetEdgeBinding(use.EdgeId, out var edgeBinding)
            || edgeBinding.TrimInterval is not { } interval
            || !body.TryGetEdgeCurveGeometry(use.EdgeId, out var curve) || curve is null
            || !body.TryGetFaceSurfaceGeometry(binding.FaceId, out var surface) || surface is null)
            return false;

        // A reader recovers a spline face's trace by projection, not derivation: keep it.
        if (surface.BSplineSurfaceWithKnots is not null) return false;

        if (curve.Kind == CurveGeometryKind.Circle3)
        {
            // This rule covers complete rims. Partial periodic arcs can rely
            // on the recorded chart to reconstruct the retained interval.
            var edge = body.Topology.GetEdge(use.EdgeId);
            if (edge.StartVertexId != edge.EndVertexId || double.Abs(interval.End - interval.Start - double.Tau) > 1e-10d)
                return false;
        }
        else if (curve.Kind != CurveGeometryKind.Line3)
        {
            return false;
        }

        if (surface.Plane is not null)
            return qualification.Origin == PcurveBindingOrigin.DerivedAnalytic;

        if (BrepPcurveRecovery.TryBuildIsoParametricPcurve(surface, curve, interval) is not { } recovered)
            return false;

        // Preserve a selected period or branch in the authored chart even
        // when another UV line would lift onto the same 3D curve.
        var uv = binding.Pcurve;
        if (uv.Kind == PcurveGeometryKind.Line)
            return SamePoint(uv.Points[binding.SameSense ? 0 : 1], recovered.Points[0])
                && SamePoint(uv.Points[binding.SameSense ? 1 : 0], recovered.Points[1]);
        if (uv.PolynomialCurve is not { } spline || uv.RationalWeights is not null || spline.Degree < 1)
            return false;

        // A polynomial B-spline represents an affine function when its
        // control points lie on that function at the Greville abscissae.
        // This also recognizes the older fit recovered by the STEP reader
        // when a native assembly definition goes through its STEP round trip.
        var knots = spline.KnotValues.Zip(spline.KnotMultiplicities, (knot, count) => Enumerable.Repeat(knot, count))
            .SelectMany(knot => knot).ToArray();
        var uvSpan = uv.Domain.End - uv.Domain.Start;
        var edgeSpan = interval.End - interval.Start;
        if (uvSpan <= 0d) return false;
        for (var i = 0; i < spline.ControlPoints.Count; i++)
        {
            var parameter = 0d;
            for (var j = 1; j <= spline.Degree; j++) parameter += knots[i + j];
            var fraction = (parameter / spline.Degree - uv.Domain.Start) / uvSpan;
            var expected = recovered.Evaluate(interval.Start + edgeSpan * (binding.SameSense ? fraction : 1d - fraction));
            var control = spline.ControlPoints[i];
            if (!SamePoint(new(control.X, control.Y), expected)) return false;
        }
        return true;
    }

    private static bool SamePoint(SurfaceParameterPoint a, SurfaceParameterPoint b) =>
        double.Abs(a.U - b.U) <= 1e-10d && double.Abs(a.V - b.V) <= 1e-10d;
}
