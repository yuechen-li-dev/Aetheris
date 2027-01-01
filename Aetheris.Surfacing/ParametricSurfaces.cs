using Aetheris.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public enum SurfaceConstructionKind { ParametricSurface, HyperbolicParaboloid, ParabolicCylinder, EllipticParaboloid, Helicoid, RuledSurface, RuledTransition, SectionSurface, BoundaryPatch, CurvatureBlend, HeightNet, StationGrid }
public enum SurfaceMaterializationKind { ExactAnalytic, ExactPolynomialBSpline, ApproximatedNonRationalBSpline }
public sealed record ApproximationCertificate(double RequestedTolerance, double MaximumSampledPositionResidual,
    double? MaximumNormalDeviationDegrees, int ControlCountU, int ControlCountV, string SamplingPolicy, string SourceIdentity)
{
    public double? InterpolationErrorBound { get; init; }
    public double? WorstNormalizedU { get; init; }
    public double? WorstNormalizedV { get; init; }
    public int SingularSamples { get; init; }
    public double? RequestedCurvaturePerMm { get; init; }
    public double? MaximumSampledCurvatureErrorPerMm { get; init; }
    public double? MaximumSampledCurvatureJumpPerMm { get; init; }
}

public sealed record ParametricSurfaceIr
{
    public ParametricSurfaceIr(string stableId,SurfaceConstructionKind constructionKind,ParametricDomain domain,
        SurfacePointExpression pointExpression,string provenance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stableId);ArgumentException.ThrowIfNullOrWhiteSpace(provenance);
        Patch=new BoundedParametricPatch3(stableId,domain,pointExpression,provenance);
        StableId=stableId;ConstructionKind=constructionKind;Domain=domain;PointExpression=pointExpression;Provenance=provenance;
    }
    public string StableId { get; }
    public SurfaceConstructionKind ConstructionKind { get; }
    public ParametricDomain Domain { get; }
    public SurfacePointExpression PointExpression { get; }
    public string Provenance { get; }
    public BoundedParametricPatch3 Patch { get; }

    public SurfaceDifferential Evaluate(double u, double v) => Patch.Evaluate(u,v);
    public PatchJet2 EvaluateJet2(double u,double v)=>Patch.EvaluateJet2(u,v);
}

public sealed record ParametricMaterialization(BSplineSurfaceWithKnots Surface, ApproximationCertificate Certificate,
    SurfaceMaterializationKind Kind);

public static class ParametricSurfaceMaterializer
{
    // The legacy count arguments set the minimum inspection grid density.
    // The proof and error budget determine the actual number of controls.
    public static ParametricMaterialization Materialize(ParametricSurfaceIr source, int controlCountU=9, int controlCountV=9, double tolerance=0.1, double? maxCurvatureErrorPerMm=null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (controlCountU is < 2 or > 129 || controlCountV is < 2 or > 129)
            throw new ArgumentException("Require 2 to 129 controls per surface direction.");
        if (!double.IsFinite(tolerance) || tolerance <= 0) throw new ArgumentOutOfRangeException(nameof(tolerance));

        var polynomial = SurfaceInterpolation.IsBicubic(source.PointExpression);
        var (us,vs,bound) = polynomial
            ? (new double[] {0,1}, new double[] {0,1}, 0d)
            : Refine(source,tolerance);
        var spline = Hermite(source,us,vs);
        SurfaceReviewReport? review = null;
        if (maxCurvatureErrorPerMm is double goal)
        {
            if (!double.IsFinite(goal) || goal <= 0) throw new ArgumentOutOfRangeException(nameof(maxCurvatureErrorPerMm));
            var jumpGoal = goal;
            while (true)
            {
                var evidence = SurfaceReview.Analyze(source.Patch,spline,goal,jumpGoal);
                // Avoid introducing a larger visible break at a coarse/fine transition.
                // Use the starting worst jump, with the review's sampled G2 floor.
                if (review == null)
                    jumpGoal = double.Min(goal,double.Max(1e-6,evidence.Report.CurvatureJumpPerMm.Value));
                review = evidence.Report;
                if (evidence.SplitU.Count == 0 && evidence.SplitV.Count == 0) break;
                if (us.Length+evidence.SplitU.Count > 65 || vs.Length+evidence.SplitV.Count > 65)
                {
                    var p = review.CurvatureErrorPerMm.Value/goal >= review.CurvatureJumpPerMm.Value/jumpGoal
                        ? review.CurvatureErrorPerMm : review.CurvatureJumpPerMm;
                    throw new InvalidOperationException($"Surface '{source.StableId}' exceeds curvature error {goal:G6}/mm or knot jump {jumpGoal:G6}/mm " +
                        $"(sampled {p.Value:G6}/mm at normalized {p.U:G6}, {p.V:G6}). Refinement needs over 64 spans. " +
                        "Narrow the domain or increase maxCurvatureErrorPerMm.");
                }
                us = Split(us,evidence.SplitU);
                vs = Split(vs,evidence.SplitV);
                spline = Hermite(source,us,vs);
            }
        }

        var residual = 0d;
        var maxNormal = 0d;
        var singular = 0;
        var worstU = 0d;
        var worstV = 0d;
        // Check off-centre positions independently of the refinement decision.
        var vSamples = Samples(vs,controlCountV);
        foreach (var u in Samples(us,controlCountU))
        foreach (var v in vSamples)
        {
            var exact = source.Evaluate(source.Domain.U.Map(u),source.Domain.V.Map(v));
            var error = (spline.Evaluate(u,v)-exact.Point).Length;
            if (!double.IsFinite(error) || error > tolerance)
                throw new InvalidOperationException($"Surface '{source.StableId}' exceeds {tolerance:G6} mm at normalized ({u:G6}, {v:G6}).");
            if (error > residual) (residual,worstU,worstV) = (error,u,v);
            const double h = 1e-6;
            var u0 = double.Max(0,u-h);
            var u1 = double.Min(1,u+h);
            var v0 = double.Max(0,v-h);
            var v1 = double.Min(1,v+h);
            var du = (spline.Evaluate(u1,v)-spline.Evaluate(u0,v)) * (1/(u1-u0));
            var dv = (spline.Evaluate(u,v1)-spline.Evaluate(u,v0)) * (1/(v1-v0));
            if (exact.IsSingular || !du.Cross(dv).TryNormalize(out var normal)) { singular++; continue; }
            var dot = System.Math.Clamp(exact.Normal!.Value.ToVector().Dot(normal),-1d,1d);
            maxNormal = double.Max(maxNormal,double.Acos(dot)*180d/double.Pi);
        }
        var policy = polynomial ? "bicubic degree proof and corner jets" : "adaptive bicubic Hermite, bounded fourth and mixed derivatives";
        var certificate = new ApproximationCertificate(tolerance,residual,singular == 0 ? maxNormal : null,
            2*us.Length,2*vs.Length,policy + "; knots, centre and off-centre checks",source.StableId)
        {
            RequestedCurvaturePerMm = maxCurvatureErrorPerMm,
            MaximumSampledCurvatureErrorPerMm = review?.CurvatureErrorPerMm.Value,
            MaximumSampledCurvatureJumpPerMm = review?.CurvatureJumpPerMm.Value,
            InterpolationErrorBound = bound, WorstNormalizedU = worstU, WorstNormalizedV = worstV, SingularSamples = singular
        };
        return new(spline,certificate,polynomial ? SurfaceMaterializationKind.ExactPolynomialBSpline
            : SurfaceMaterializationKind.ApproximatedNonRationalBSpline);
    }

    // Subdivision only shrinks the widths in the parent Hermite error bound.
    private static double[] Split(double[] knots, HashSet<int> indices)
    {
        var result = new List<double> { 0 };
        for (var i=0; i<knots.Length-1; i++)
        {
            if (indices.Contains(i)) result.Add((knots[i]+knots[i+1])*.5);
            result.Add(knots[i+1]);
        }
        return result.ToArray();
    }

    private static double[] Samples(double[] knots, int requested)
    {
        var samples = new List<double> { knots[0] };
        for (int i=1; i<knots.Length; i++)
        {
            var width = knots[i]-knots[i-1];
            var subdivisions = (int)double.Ceiling(width*(requested-1)/3);
            for (int j=0; j<subdivisions; j++)
            foreach (var t in new[] {.21132486540518713,.5,.7886751345948129})
                samples.Add(knots[i-1]+width*((j+t)/subdivisions));
            samples.Add(knots[i]);
        }
        return samples.ToArray();
    }

    private sealed record Strip(double Start, double End, double Error, double Transverse);

    private static (double[] U, double[] V, double Bound) Refine(ParametricSurfaceIr source, double tolerance)
    {
        Strip Measure(bool u, double start, double end)
        {
            var domain = source.Domain;
            var axis = u ? domain.U : domain.V;
            var interval = new ParameterInterval2(axis.Map(start),axis.Map(end));
            var (error,cross) = SurfaceInterpolation.CubicErrorBounds(source.PointExpression,
                u ? domain with { U = interval } : domain with { V = interval },u);
            return new(start,end,error,cross);
        }

        // f - Hu Hv f = (f - Hu f) + Hu(f - Hv f). Hermite value weights are
        // nonnegative and sum to one. Absolute derivative weights sum to <= h/4.
        // Both orders produce the same tensor patch. Use the tighter bound.
        var us = new List<Strip> { Measure(true,0,1) };
        var vs = new List<Strip> { Measure(false,0,1) };
        static double[] Knots(List<Strip> strips) => [.. strips.Select(x => x.Start),1d];
        while (true)
        {
            double worst = 0;
            Strip? split = null;
            bool alongU = false;
            foreach (var u in us)
            foreach (var v in vs)
            {
                var cross = double.Min(u.Transverse*(v.End-v.Start),v.Transverse*(u.End-u.Start))/4;
                var bound = double.BitIncrement(double.BitIncrement(u.Error+v.Error)+double.BitIncrement(cross));
                if (bound <= worst) continue;
                worst = bound;
                alongU = u.Error >= v.Error;
                // If one axis is full, the other may still reduce the combined error.
                if (us.Count == 64 && u.Error < tolerance) alongU = false;
                if (vs.Count == 64 && v.Error < tolerance) alongU = true;
                split = alongU ? u : v;
            }
            if (worst <= tolerance) return (Knots(us),Knots(vs),worst);
            var strips = alongU ? us : vs;
            if (strips.Count >= 64)
                throw new InvalidOperationException($"Surface '{source.StableId}' cannot establish {tolerance:G6} mm within 64 spans per direction (interpolation bound {worst:G6} mm). Narrow the domain or increase maxDeviation.");
            var index = strips.IndexOf(split!);
            var mid = (split!.Start+split.End)/2;
            strips[index] = Measure(alongU,split.Start,mid);
            strips.Insert(index+1,Measure(alongU,mid,split.End));
        }
    }

    // At a double knot the two neighbouring Bezier handles determine the shared
    // point by linear interpolation. Omit that redundant point, even for uneven spans.
    internal static (double At, double Scale)[] Handles(double[] knots, ParameterInterval2 axis)
    {
        var handles = new (double,double)[2*knots.Length];
        handles[0] = (axis.Minimum,0);
        for (var i=1; i<knots.Length; i++)
        {
            var a = axis.Map(knots[i-1]);
            var b = axis.Map(knots[i]);
            handles[2*i-1] = (a,(b-a)/3);
            handles[2*i] = (b,(a-b)/3);
        }
        handles[^1] = (axis.Maximum,0);
        return handles;
    }

    private static BSplineSurfaceWithKnots Hermite(ParametricSurfaceIr source, double[] us, double[] vs)
    {
        var u = Handles(us,source.Domain.U);
        var v = Handles(vs,source.Domain.V);
        var net = new Point3D[u.Length][];
        for (int i=0; i<u.Length; i++)
        {
            net[i] = new Point3D[v.Length];
            for (int j=0; j<v.Length; j++)
            {
                var jet = source.EvaluateJet2(u[i].At,v[j].At);
                var du = u[i].Scale;
                var dv = v[j].Scale;
                net[i][j] = jet.Point + jet.Du*du + jet.Dv*dv + jet.Duv*(du*dv);
            }
        }
        static int[] Multiplicities(double[] knots) => [4,.. Enumerable.Repeat(2,knots.Length-2),4];
        return new(3,3,net,"UNSPECIFIED",false,false,false,Multiplicities(us),Multiplicities(vs),us,vs,"UNSPECIFIED");
    }
}

public static class MathematicalSurfaces
{
    public static ParametricSurfaceIr HyperbolicParaboloid(string id,double halfX,double halfY,double rise) => Graph(id,SurfaceConstructionKind.HyperbolicParaboloid,halfX,halfY,
        SurfaceExpression.Multiply(SurfaceExpression.Length(rise),SurfaceExpression.Multiply(SurfaceExpression.U,SurfaceExpression.V)));
    public static ParametricSurfaceIr ParabolicCylinder(string id,double halfX,double halfY,double rise) => Graph(id,SurfaceConstructionKind.ParabolicCylinder,halfX,halfY,
        SurfaceExpression.Multiply(SurfaceExpression.Length(rise),SurfaceExpression.Power(SurfaceExpression.U,2)));
    public static ParametricSurfaceIr EllipticParaboloid(string id,double halfX,double halfY,double rise) => Graph(id,SurfaceConstructionKind.EllipticParaboloid,halfX,halfY,
        SurfaceExpression.Multiply(SurfaceExpression.Length(rise),SurfaceExpression.Add(SurfaceExpression.Power(SurfaceExpression.U,2),SurfaceExpression.Power(SurfaceExpression.V,2))));
    public static ParametricSurfaceIr Helicoid(string id,double radius,double risePerTurn,double turns=1)
    {
        if(radius<=0||!double.IsFinite(radius)||!double.IsFinite(risePerTurn)||turns<=0||!double.IsFinite(turns))throw new ArgumentOutOfRangeException(nameof(radius));
        var angle=SurfaceExpression.Multiply(SurfaceExpression.Number(2d*double.Pi*turns),SurfaceExpression.V);
        return new(id,SurfaceConstructionKind.Helicoid,new(new(0,1),new(0,1)),new(
            SurfaceExpression.Multiply(SurfaceExpression.Length(radius),SurfaceExpression.Multiply(SurfaceExpression.U,SurfaceExpression.Cos(angle))),
            SurfaceExpression.Multiply(SurfaceExpression.Length(radius),SurfaceExpression.Multiply(SurfaceExpression.U,SurfaceExpression.Sin(angle))),
            SurfaceExpression.Multiply(SurfaceExpression.Length(risePerTurn*turns),SurfaceExpression.V)),id+":named-helicoid");
    }

    private static ParametricSurfaceIr Graph(string id,SurfaceConstructionKind kind,double halfX,double halfY,SurfaceScalarExpression z)
    {
        if(halfX<=0||halfY<=0||!double.IsFinite(halfX)||!double.IsFinite(halfY))throw new ArgumentOutOfRangeException(nameof(halfX));
        return new(id,kind,new(new(-1,1),new(-1,1)),new(SurfaceExpression.Multiply(SurfaceExpression.Length(halfX),SurfaceExpression.U),SurfaceExpression.Multiply(SurfaceExpression.Length(halfY),SurfaceExpression.V),z),id+":named-mathematical-surface");
    }
}
