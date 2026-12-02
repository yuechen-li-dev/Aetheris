using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Brep;

/// <summary>Whole-span lift bounds for polynomial Bezier patch boundaries and for analytic traces whose lift has a
/// closed form. Unsupported representations retain the ordinary sampled qualification.</summary>
internal static class BrepPcurveLiftBounds
{
    private const double MachinePrecision = 2.2204460492503131e-16;

    internal static bool TryBoundaryBound(SurfaceGeometry surface, CurveGeometry curve,
        PcurveGeometry pcurve, ParameterInterval interval, out double bound)
    {
        bound = double.PositiveInfinity;
        if (surface.BSplineSurfaceWithKnots is not { IsRational: false } patch
            || curve.BSpline3 is not { } edge || pcurve.Kind != PcurveGeometryKind.Line
            || pcurve.Points.Count != 2 || pcurve.Domain != interval
            || !IsBezier(patch.DegreeU, patch.ControlPoints.Count, patch.FullKnotsU)
            || !IsBezier(patch.DegreeV, patch.ControlPoints[0].Count, patch.FullKnotsV)
            || !IsBezier(edge.Degree, edge.ControlPoints.Count, edge.FullKnots)
            || !double.IsFinite(interval.Start) || !double.IsFinite(interval.End)
            || !double.IsFinite(interval.End - interval.Start)
            || double.Abs(interval.End - interval.Start) <= 1e-15
            || double.Min(interval.Start, interval.End) < edge.DomainStart
            || double.Max(interval.Start, interval.End) > edge.DomainEnd)
            return false;

        // Derivative control hulls bound the support's sensitivity to UV error.
        // This also covers a recovered line slightly displaced from the ideal
        // boundary: its endpoints bound its entire affine displacement.
        var lu = 0d; var lv = 0d; var scale = 1d;
        for (var i = 0; i <= patch.DegreeU; i++)
            for (var j = 0; j <= patch.DegreeV; j++)
            {
                var point = patch.ControlPoints[i][j];
                scale = double.Max(scale, Magnitude(point));
                if (i < patch.DegreeU)
                    lu = double.Max(lu, (patch.ControlPoints[i + 1][j] - point).Length);
                if (j < patch.DegreeV)
                    lv = double.Max(lv, (patch.ControlPoints[i][j + 1] - point).Length);
            }
        foreach (var point in edge.ControlPoints) scale = double.Max(scale, Magnitude(point));
        lu *= patch.DegreeU / (patch.DomainEndU - patch.DomainStartU);
        lv *= patch.DegreeV / (patch.DomainEndV - patch.DomainStartV);

        var order = (patch.DegreeU + 1d) * (patch.DegreeV + 1d);
        var roundoff = 128d * MachinePrecision * scale * order * order;
        // Both evaluators snap parameters within 1e-12 of the domain end.
        // Include that displacement and arithmetic allowance instead of calling
        // the observed endpoint fit an exact mathematical identity.
        var uAllowance = ParameterAllowance(patch.DomainStartU, patch.DomainEndU,
            pcurve.Points[0].U, pcurve.Points[1].U, order);
        var vAllowance = ParameterAllowance(patch.DomainStartV, patch.DomainEndV,
            pcurve.Points[0].V, pcurve.Points[1].V, order);
        for (var side = 0; side < 4; side++)
        {
            var fixedU = side < 2;
            var degree = fixedU ? patch.DegreeV : patch.DegreeU;
            var start = fixedU ? patch.DomainStartV : patch.DomainStartU;
            var end = fixedU ? patch.DomainEndV : patch.DomainEndU;
            if (edge.Degree != degree || edge.DomainStart != start || edge.DomainEnd != end) continue;
            for (var reverse = 0; reverse < 2; reverse++)
            {
                var hull = 0d;
                for (var k = 0; k <= degree; k++)
                {
                    var index = reverse == 0 ? k : degree - k;
                    var point = fixedU
                        ? patch.ControlPoints[side == 0 ? 0 : patch.DegreeU][index]
                        : patch.ControlPoints[index][side == 2 ? 0 : patch.DegreeV];
                    hull = double.Max(hull, (edge.ControlPoints[k] - point).Length);
                }
                SurfaceParameterPoint Ideal(double t)
                {
                    var varying = reverse == 0 ? t : end - (t - start);
                    return fixedU
                        ? new(side == 0 ? patch.DomainStartU : patch.DomainEndU, varying)
                        : new(varying, side == 2 ? patch.DomainStartV : patch.DomainEndV);
                }
                var a = Ideal(interval.Start); var b = Ideal(interval.End);
                var du = double.Max(double.Abs(pcurve.Points[0].U - a.U), double.Abs(pcurve.Points[1].U - b.U));
                var dv = double.Max(double.Abs(pcurve.Points[0].V - a.V), double.Abs(pcurve.Points[1].V - b.V));
                // Equal Bernstein bases make the difference a convex combination
                // of paired control differences. Add the UV Lipschitz bound.
                var candidate = double.BitIncrement(hull + lu * (du + uAllowance) + lv * (dv + vAllowance) + roundoff);
                if (double.IsFinite(candidate)) bound = double.Min(bound, candidate);
            }
        }
        return double.IsFinite(bound);
    }

    /// <summary>
    /// A closed-form lift bound for an analytic trace whose lift and edge share one form in the edge's parameter. The
    /// lift <c>S(P(t)) − C(t)</c> is then either affine in <c>t</c> (a line traced by a line on a plane, or along a
    /// cylinder's or a cone's straight generator), so it is largest at an end; or a constant plus a cosine and a sine of
    /// <c>t</c> (a conic traced by an ellipse on a plane, or along a parallel or meridian of a cylinder, cone,
    /// sphere, ellipsoid or torus at the angle's own rate), so it is no more than <c>|A| + √(|B|² + |D|²)</c>. The form comes from
    /// the representations; its coefficients come from the lift at the ends and middle, and two more points must agree
    /// with them, or no bound is claimed and the sampled qualification runs as before.
    /// </summary>
    internal static bool TryAnalyticBound(SurfaceGeometry surface, CurveGeometry curve,
        PcurveGeometry pcurve, ParameterInterval interval, out double bound)
    {
        bound = double.PositiveInfinity;
        var start = interval.Start; var end = interval.End;
        if (!double.IsFinite(start) || !double.IsFinite(end) || double.Abs(end - start) <= 1e-9 || pcurve.Domain != interval
            || pcurve.PolynomialCurve is not null)
            return false;
        var form = FormOf(surface, curve, pcurve, end - start);
        if (form == LiftForm.None) return false;
        Vector3D? Lift(double t) => BrepPcurveValidator.Evaluate(surface, pcurve.Evaluate(t)) is { } onSurface
            && BrepPcurveValidator.Evaluate(curve, t) is { } onCurve ? onSurface - onCurve : null;
        var scale = 1d;
        void Scale(Point3D? p) { if (p is { } q) scale = double.Max(scale, Magnitude(q)); }
        Scale(BrepPcurveValidator.Evaluate(curve, start)); Scale(BrepPcurveValidator.Evaluate(curve, end));
        // Rounding in the two evaluators and in the solve, generously: well under any qualification tolerance.
        var roundoff = 1e-11d * scale;
        if (form == LiftForm.Affine)
        {
            if (Lift(start) is not { } a || Lift(end) is not { } b || Lift(0.5d * (start + end)) is not { } m
                || Lift(start + 0.25d * (end - start)) is not { } q) return false;
            if ((m - (a + b) * 0.5d).Length > roundoff || (q - (a * 0.75d + b * 0.25d)).Length > roundoff) return false;
            bound = double.BitIncrement(double.Max(a.Length, b.Length) + roundoff);
            return double.IsFinite(bound);
        }
        // f(t) = A + B cos t + D sin t, from three points spread over the span.
        double t0 = start, t1 = 0.5d * (start + end), t2 = end;
        if (double.Abs(end - start) >= 2d * double.Pi - 1e-9) { t1 = start + (end - start) / 3d; t2 = start + 2d * (end - start) / 3d; }
        if (Lift(t0) is not { } f0 || Lift(t1) is not { } f1 || Lift(t2) is not { } f2) return false;
        double c0 = double.Cos(t0), s0 = double.Sin(t0), c1 = double.Cos(t1), s1 = double.Sin(t1), c2 = double.Cos(t2), s2 = double.Sin(t2);
        var det = (c1 * s2 - c2 * s1) - (c0 * s2 - c2 * s0) + (c0 * s1 - c1 * s0);
        if (double.Abs(det) < 1e-6) return false;
        // Cramer's rule for [1 c s]·[A B D]ᵀ = f, per component.
        (double A, double B, double D) Component(double y0, double y1, double y2)
        {
            var a = (y0 * (c1 * s2 - c2 * s1) - c0 * (y1 * s2 - y2 * s1) + s0 * (y1 * c2 - y2 * c1)) / det;
            var b = ((y1 * s2 - y2 * s1) - y0 * (s2 - s1) + s0 * (y2 - y1)) / det;
            var d = ((c1 * y2 - c2 * y1) - c0 * (y2 - y1) + y0 * (c2 - c1)) / det;
            return (a, b, d);
        }
        var x = Component(f0.X, f1.X, f2.X); var y = Component(f0.Y, f1.Y, f2.Y); var z = Component(f0.Z, f1.Z, f2.Z);
        var constant = new Vector3D(x.A, y.A, z.A); var cosine = new Vector3D(x.B, y.B, z.B); var sine = new Vector3D(x.D, y.D, z.D);
        foreach (var fraction in new[] { 0.25d, 0.8d })
        {
            var t = start + fraction * (end - start);
            if (Lift(t) is not { } f || (f - (constant + cosine * double.Cos(t) + sine * double.Sin(t))).Length > roundoff) return false;
        }
        // Coefficients scale the rounding by the solve's conditioning.
        var allowance = roundoff * (1d + 3d / double.Abs(det));
        bound = double.BitIncrement(constant.Length + double.Sqrt(cosine.LengthSquared + sine.LengthSquared) + allowance);
        return double.IsFinite(bound);
    }

    private enum LiftForm { None, Affine, Trigonometric }

    private static LiftForm FormOf(SurfaceGeometry surface, CurveGeometry curve, PcurveGeometry pcurve, double span)
    {
        if (surface.Kind == SurfaceGeometryKind.Plane)
        {
            if (curve.Kind == CurveGeometryKind.Line3 && pcurve.Kind == PcurveGeometryKind.Line) return LiftForm.Affine;
            if (curve.Kind is CurveGeometryKind.Circle3 or CurveGeometryKind.Ellipse3 && pcurve.Kind == PcurveGeometryKind.Ellipse) return LiftForm.Trigonometric;
            return LiftForm.None;
        }
        if (pcurve.Kind != PcurveGeometryKind.Line || pcurve.Points.Count != 2) return LiftForm.None;
        var du = pcurve.Points[1].U - pcurve.Points[0].U;
        var dv = pcurve.Points[1].V - pcurve.Points[0].V;
        // Which parameter the trace runs along: the other is fixed.
        var alongU = dv == 0d && du != 0d;
        var alongV = du == 0d && dv != 0d;
        if (!alongU && !alongV) return LiftForm.None;
        var rate = (alongU ? du : dv) / span;
        // About the axis, every one of these surfaces turns by its U angle; along V a cylinder and a cone run straight,
        // a sphere and a torus turn by their V angle.
        var angular = alongU || surface.Kind is SurfaceGeometryKind.Sphere or SurfaceGeometryKind.Torus or SurfaceGeometryKind.Ellipsoid;
        var straight = alongV && surface.Kind is SurfaceGeometryKind.Cylinder or SurfaceGeometryKind.Cone;
        if (surface.Kind is not (SurfaceGeometryKind.Cylinder or SurfaceGeometryKind.Cone or SurfaceGeometryKind.Sphere or SurfaceGeometryKind.Torus or SurfaceGeometryKind.Ellipsoid))
            return LiftForm.None;
        if (straight && curve.Kind == CurveGeometryKind.Line3) return LiftForm.Affine;
        // A circle at the angle's own rate: one frequency in both.
        if (angular && curve.Kind is CurveGeometryKind.Circle3 or CurveGeometryKind.Ellipse3 && double.Abs(double.Abs(rate) - 1d) <= 1e-12d) return LiftForm.Trigonometric;
        return LiftForm.None;
    }

    private static bool IsBezier(int degree, int controls, IReadOnlyList<double> knots)
    {
        // Keep the certificate away from near-degenerate parameter ranges and
        // the evaluator's absolute 1e-12 end-snap scale. These cases still sample.
        if (degree is < 1 or > 8 || controls != degree + 1 || knots.Count != 2 * controls
            || !double.IsFinite(knots[0]) || !double.IsFinite(knots[^1])
            || !double.IsFinite(knots[^1] - knots[0]) || knots[^1] - knots[0] <= 1e-9) return false;
        for (var i = 0; i < controls; i++)
            if (knots[i] != knots[0] || knots[i + controls] != knots[^1]) return false;
        return true;
    }

    private static double Magnitude(Point3D point) => double.Max(double.Abs(point.X), double.Max(double.Abs(point.Y), double.Abs(point.Z)));

    private static double ParameterAllowance(double start, double end, double a, double b, double order) =>
        2e-12 + 128d * MachinePrecision * order * double.Max(1d,
            double.Max(double.Max(double.Abs(start), double.Abs(end)), double.Max(double.Abs(a), double.Abs(b))));
}
