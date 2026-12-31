using Aetheris.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public enum SurfaceConstructionKind { ParametricSurface, HyperbolicParaboloid, ParabolicCylinder, EllipticParaboloid, Helicoid, RuledSurface, RuledTransition, SectionSurface, BoundaryPatch }
public enum SurfaceMaterializationKind { ExactAnalytic, ExactPolynomialBSpline, ApproximatedNonRationalBSpline }
public sealed record ApproximationCertificate(double RequestedTolerance, double MaximumSampledPositionResidual,
    double? MaximumNormalDeviationDegrees, int ControlCountU, int ControlCountV, string SamplingPolicy, string SourceIdentity)
{
    public double? InterpolationErrorBound { get; init; }
    public double? WorstNormalizedU { get; init; }
    public double? WorstNormalizedV { get; init; }
    public int SingularSamples { get; init; }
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
    public static ParametricMaterialization Materialize(ParametricSurfaceIr source, int controlCountU=9, int controlCountV=9, double tolerance=0.1)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (controlCountU is < 2 or > 129 || controlCountV is < 2 or > 129)
            throw new ArgumentException("Require 2 to 129 controls per surface direction.");
        if (!double.IsFinite(tolerance) || tolerance <= 0) throw new ArgumentOutOfRangeException(nameof(tolerance));

        var polynomial = SurfaceInterpolation.IsBicubic(source.PointExpression);
        var bound = 0d;
        BSplineSurfaceWithKnots spline;
        if (polynomial)
        {
            spline = Hermite(source);
            controlCountU = controlCountV = 4;
        }
        else
        {
            var (uu,vv) = SurfaceInterpolation.SecondDerivativeBounds(source.PointExpression,source.Domain);
            while (true)
            {
                var eu = double.BitIncrement(uu / (8d * (controlCountU-1) * (controlCountU-1)));
                var ev = double.BitIncrement(vv / (8d * (controlCountV-1) * (controlCountV-1)));
                bound = double.BitIncrement(eu + ev);
                if (bound <= tolerance) break;
                if (controlCountU == 129 && controlCountV == 129)
                    throw new InvalidOperationException($"Surface '{source.StableId}' cannot establish {tolerance:G6} mm within 129 x 129 controls (interpolation bound {bound:G6} mm). Narrow the domain or increase maxDeviation.");
                if (controlCountV == 129 || controlCountU < 129 && eu >= ev)
                    controlCountU = System.Math.Min(129,2*controlCountU - 1);
                else controlCountV = System.Math.Min(129,2*controlCountV - 1);
            }
            var controls = new Point3D[controlCountU][];
            for (var i=0; i<controlCountU; i++)
            {
                controls[i] = new Point3D[controlCountV];
                var u = source.Domain.U.Map(i/(double)(controlCountU-1));
                for (var j=0; j<controlCountV; j++)
                    controls[i][j] = source.Evaluate(u,source.Domain.V.Map(j/(double)(controlCountV-1))).Point;
            }
            var ku = Knots(controlCountU);
            var kv = Knots(controlCountV);
            spline = new(1,1,controls,"UNSPECIFIED",false,false,false,ku.multiplicities,kv.multiplicities,ku.values,kv.values,"UNSPECIFIED");
        }

        var residual = 0d;
        var maxNormal = 0d;
        var singular = 0;
        var worstU = 0d;
        var worstV = 0d;
        // Check off-centre positions independently of the refinement decision.
        // Stay inside a knot span for one-sided normal evidence on linear supports.
        ReadOnlySpan<double> offsets = [.21132486540518713, .5, .7886751345948129];
        for (var i=0; i<controlCountU-1; i++)
        for (var j=0; j<controlCountV-1; j++)
        foreach (var offset in offsets)
        {
            var u = (i+offset)/(controlCountU-1);
            var v = (j+(i%2 == 0 ? 1-offset : offset))/(controlCountV-1);
            var exact = source.Evaluate(source.Domain.U.Map(u),source.Domain.V.Map(v));
            var error = (spline.Evaluate(u,v)-exact.Point).Length;
            if (!double.IsFinite(error) || error > tolerance)
                throw new InvalidOperationException($"Surface '{source.StableId}' exceeds {tolerance:G6} mm at normalized ({u:G6}, {v:G6}).");
            if (error > residual) (residual,worstU,worstV) = (error,u,v);
            const double h = 1e-5;
            var du = (spline.Evaluate(u+h,v)-spline.Evaluate(u-h,v)) * (0.5/h);
            var dv = (spline.Evaluate(u,v+h)-spline.Evaluate(u,v-h)) * (0.5/h);
            if (exact.IsSingular || !du.Cross(dv).TryNormalize(out var normal)) { singular++; continue; }
            var dot = System.Math.Clamp(exact.Normal!.Value.ToVector().Dot(normal),-1d,1d);
            maxNormal = double.Max(maxNormal,double.Acos(dot)*180d/double.Pi);
        }
        var policy = polynomial ? "bicubic degree proof and corner jets" : "linear tensor interpolation, bounded directional second derivatives";
        var certificate = new ApproximationCertificate(tolerance,residual,singular == 0 ? maxNormal : null,
            controlCountU,controlCountV,policy + "; centre and off-centre checks",source.StableId)
        {
            InterpolationErrorBound = bound, WorstNormalizedU = worstU, WorstNormalizedV = worstV, SingularSamples = singular
        };
        return new(spline,certificate,polynomial ? SurfaceMaterializationKind.ExactPolynomialBSpline
            : SurfaceMaterializationKind.ApproximatedNonRationalBSpline);
    }

    // Tensor cubic Hermite to Bernstein. Each corner owns its 2 x 2 block.
    private static BSplineSurfaceWithKnots Hermite(ParametricSurfaceIr source)
    {
        var net = Enumerable.Range(0,4).Select(_ => new Point3D[4]).ToArray();
        var (u,v) = source.Domain;
        foreach (var i in new[] {0,3})
        foreach (var j in new[] {0,3})
        {
            var jet = source.EvaluateJet2(i == 0 ? u.Minimum : u.Maximum, j == 0 ? v.Minimum : v.Maximum);
            var a = i == 0 ? 1 : -1;
            var b = j == 0 ? 1 : -1;
            var du = a*(u.Maximum-u.Minimum)/3;
            var dv = b*(v.Maximum-v.Minimum)/3;
            net[i][j] = jet.Point;
            net[i+a][j] = jet.Point + jet.Du*du;
            net[i][j+b] = jet.Point + jet.Dv*dv;
            net[i+a][j+b] = net[i+a][j] + jet.Dv*dv + jet.Duv*(du*dv);
        }
        return new(3,3,net,"UNSPECIFIED",false,false,false,[4,4],[4,4],[0,1],[0,1],"UNSPECIFIED");
    }

    private static (int[] multiplicities,double[] values) Knots(int count)
    {var values=Enumerable.Range(0,count).Select(i=>i/(double)(count-1)).ToArray();var multiplicities=Enumerable.Repeat(1,count).ToArray();multiplicities[0]=2;multiplicities[^1]=2;return(multiplicities,values);}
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
