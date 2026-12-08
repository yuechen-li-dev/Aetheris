using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

/// <summary>
/// Deterministic approximation-layer sampling for non-rational foreign STEP
/// trim curves. This is deliberately not a NURBS support-surface capability.
/// </summary>
public static class BSplineTrimSampler
{
    public static BSplineTrimSamplingResult Sample(BSpline3Curve curve, ParameterInterval interval, SurfaceMeshPolicy policy)
    {
        var spans = curve.GetNonZeroKnotSpans(interval);
        if (spans.Count == 0) return BSplineTrimSamplingResult.Failed("The requested interval contains no non-zero B-spline knot spans.");
        if (spans.Count > 1 && curve.Degree == 3
            && interval.Start == curve.DomainStart && interval.End == curve.DomainEnd
            && curve.KnotMultiplicities[0] == 4 && curve.KnotMultiplicities[^1] == 4
            && curve.KnotMultiplicities.Skip(1).SkipLast(1).All(count => count == 3))
            return SampleDenseBezierChain(curve, spans, policy);
        var samples = new List<BSplineTrimSample>
        {
            new(spans[0].Start, curve.Evaluate(spans[0].Start))
        };
        var maximumChordalDeviation = 0d;
        var maximumTangentDeviation = 0d;
        // A high-degree span can turn several times even with no interior
        // knots. Give its adaptive search more starting intervals.
        var partitions = (curve.Degree + 2) / 3;
        foreach (var span in spans)
        {
            for (var i = 0; i < partitions; i++)
            {
                var start = double.Lerp(span.Start, span.End, i / (double)partitions);
                var end = double.Lerp(span.Start, span.End, (i + 1d) / partitions);
                if (!AppendSegment(curve, start, end, curve.Evaluate(start), curve.Evaluate(end), policy, samples, 0,
                        ref maximumChordalDeviation, ref maximumTangentDeviation, out var failure))
                    return BSplineTrimSamplingResult.Failed(failure!);
            }
        }
        return new BSplineTrimSamplingResult(true, samples, maximumChordalDeviation, maximumTangentDeviation, null);
    }

    private static BSplineTrimSamplingResult SampleDenseBezierChain(BSpline3Curve curve,
        IReadOnlyList<ParameterInterval> spans, SurfaceMeshPolicy policy)
    {
        var controls = curve.ControlPoints;
        var samples = new List<BSplineTrimSample> { new(spans[0].Start, controls[0]) };
        var maximumChord = 0d;
        var maximumTangent = 0d;
        string? failure = null;
        return Append(0, spans.Count)
            ? new(true, samples, maximumChord, maximumTangent, null)
            : BSplineTrimSamplingResult.Failed(failure ?? $"Dense B-spline trim exceeded the maximum of {policy.MaxBoundarySamples} samples.");

        bool Append(int first, int end)
        {
            if (samples.Count >= policy.MaxBoundarySamples) return false;
            var a = controls[first * 3];
            var b = controls[end * 3];
            var chord = b - a;
            if (chord.TryNormalizeNonzero(out var direction))
            {
                // All Bezier spans lie in the convex tube around the chord if
                // their controls do. Their derivatives lie in the convex cone
                // of the control-leg vectors, so dense knots need not all emit.
                var maxDistance = 0d;
                var maxAngle = 0d;
                for (var i = first * 3; i < end * 3; i++)
                {
                    maxDistance = double.Max(maxDistance, PointToSegmentDistance(controls[i], a, b));
                    if ((controls[i + 1] - controls[i]).TryNormalizeNonzero(out var leg))
                        maxAngle = double.Max(maxAngle, double.Atan2(leg.Cross(direction).Length, leg.Dot(direction)));
                    if (maxDistance > policy.TargetChordalError || maxAngle * 2d > policy.TargetNormalErrorRadians) break;
                }
                if (maxDistance <= policy.TargetChordalError && maxAngle * 2d <= policy.TargetNormalErrorRadians)
                {
                    samples.Add(new(spans[end - 1].End, b));
                    maximumChord = double.Max(maximumChord, maxDistance);
                    maximumTangent = double.Max(maximumTangent, maxAngle * 2d);
                    return true;
                }
            }
            if (end - first == 1)
                return AppendSegment(curve, spans[first].Start, spans[first].End, a, b, policy, samples, 0,
                    ref maximumChord, ref maximumTangent, out failure);
            var middle = first + (end - first) / 2;
            return Append(first, middle) && Append(middle, end);
        }
    }

    private static bool AppendSegment(
        BSpline3Curve curve,
        double start,
        double end,
        Point3D startPoint,
        Point3D endPoint,
        SurfaceMeshPolicy policy,
        List<BSplineTrimSample> samples,
        int depth,
        ref double maximumChordalDeviation,
        ref double maximumTangentDeviation,
        out string? failure)
    {
        var middle = (start + end) * 0.5d;
        var middlePoint = curve.Evaluate(middle);
        var chordalDeviation = PointToSegmentDistance(middlePoint, startPoint, endPoint);
        var tangentDeviation = MaximumTangentAngle(curve, start, middle, end);
        var accepted = chordalDeviation <= policy.TargetChordalError && tangentDeviation <= policy.TargetNormalErrorRadians;
        if (accepted)
        {
            if (samples.Count >= policy.MaxBoundarySamples)
            {
                failure = $"B-spline trim sampling exceeded the maximum of {policy.MaxBoundarySamples} samples.";
                return false;
            }
            samples.Add(new BSplineTrimSample(end, endPoint));
            maximumChordalDeviation = double.Max(maximumChordalDeviation, chordalDeviation);
            maximumTangentDeviation = double.Max(maximumTangentDeviation, tangentDeviation);
            failure = null;
            return true;
        }
        if (depth >= policy.MaxRefinementDepth)
        {
            failure = $"B-spline trim sampling could not meet chordal/tangent tolerances within refinement depth {policy.MaxRefinementDepth} (chord={chordalDeviation:R}, tangent={tangentDeviation:R}).";
            return false;
        }
        if (!AppendSegment(curve, start, middle, startPoint, middlePoint, policy, samples, depth + 1,
                ref maximumChordalDeviation, ref maximumTangentDeviation, out failure)) return false;
        return AppendSegment(curve, middle, end, middlePoint, endPoint, policy, samples, depth + 1,
            ref maximumChordalDeviation, ref maximumTangentDeviation, out failure);
    }

    private static double PointToSegmentDistance(Point3D point, Point3D start, Point3D end)
    {
        var chord = end - start;
        if (chord.LengthSquared <= 1e-24d) return (point - start).Length;
        var t = double.Clamp((point - start).Dot(chord) / chord.LengthSquared, 0d, 1d);
        return (point - (start + (chord * t))).Length;
    }

    private static double MaximumTangentAngle(BSpline3Curve curve, double start, double middle, double end)
    {
        var a = curve.EvaluateTangent(start);
        var b = curve.EvaluateTangent(middle);
        var c = curve.EvaluateTangent(end);
        return double.Max(Angle(a, b), Angle(b, c));
    }

    private static double Angle(Vector3D left, Vector3D right)
    {
        if (left.LengthSquared <= 1e-24d || right.LengthSquared <= 1e-24d) return double.Pi;
        return double.Acos(double.Clamp(left.Dot(right) / double.Sqrt(left.LengthSquared * right.LengthSquared), -1d, 1d));
    }
}

public sealed record BSplineTrimSample(double Parameter, Point3D Point);

public sealed record BSplineTrimSamplingResult(
    bool IsSuccess,
    IReadOnlyList<BSplineTrimSample> Samples,
    double MaxChordalDeviation,
    double MaxTangentDeviationRadians,
    string? Failure)
{
    internal static BSplineTrimSamplingResult Failed(string failure) => new(false, [], 0d, 0d, failure);
}
