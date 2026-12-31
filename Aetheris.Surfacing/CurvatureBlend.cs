using Aetheris.Geometry;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using static Aetheris.Surfacing.CubicSurfaceJets;

namespace Aetheris.Surfacing;

public sealed record BlendStation(double StartSpeed, double EndSpeed, double StartAcceleration, double EndAcceleration)
{
    internal void Validate()
    {
        if (!double.IsFinite(StartSpeed) || !double.IsFinite(EndSpeed) || StartSpeed<=0 || EndSpeed<=0 ||
            !double.IsFinite(StartAcceleration) || !double.IsFinite(EndAcceleration))
            throw new ArgumentException("Use finite positive blend speeds and finite accelerations at both stations.");
    }
}

public sealed record CurvatureBlendEvidence(string Start, string End, double StartSpeed, double EndSpeed,
    double StartAcceleration, double EndAcceleration, SurfaceJoin StartJoin, SurfaceJoin EndJoin,
    double MinimumNormalAlignment, double MinimumTransverseSpeed, BlendStation? AtU1);

/// <summary>A quintic transition between two full V edges. The incoming and
/// outgoing transverse parameters both run forward. U follows the shared rails.</summary>
public static class CurvatureBlend
{
    // Each value carries its first and second derivatives along a rail.
    private readonly record struct Along(Vector3D P, Vector3D D, Vector3D DD)
    {
        // Product rule for a linear multiplier along normalized U.
        public Along Scale(double factor, double slope) =>
            new(P*factor,D*factor+P*slope,DD*factor+D*(2*slope));
        public static Along operator +(Along a, Along b) => new(a.P+b.P,a.D+b.D,a.DD+b.DD);
        public static Along operator *(Along a, double k) => new(a.P*k,a.D*k,a.DD*k);
    }

    private sealed class Rail
    {
        private readonly BSplineSurfaceWithKnots spline;
        private readonly Axis axis;
        private readonly Weight[] weights = new Weight[4];
        private readonly int first;
        public IReadOnlyList<double> Knots => spline.KnotValuesU;
        public Rail(PanelConstruction panel, bool atEnd)
        {
            spline = panel.Support.BSplineSurfaceWithKnots
                ?? throw new ArgumentException("Blend requires a fitted support.");
            if (spline.IsRational || spline.DegreeU != 3 || spline.DegreeV != 3 ||
                spline.KnotMultiplicitiesU.Skip(1).SkipLast(1).Any(n=>n>2))
                throw new ArgumentException("Blend requires cubic C1 rails on polynomial bicubic supports.");
            _ = new CubicSurfaceJets(spline);
            axis = new(Knots,spline.KnotMultiplicitiesU);
            var transverse = new Axis(spline.KnotValuesV,spline.KnotMultiplicitiesV);
            first = transverse.Basis(atEnd ? spline.KnotValuesV.Count-2 : 0,atEnd ? 1 : 0,weights);
        }

        // Evaluate every transverse derivative as a cubic curve on the original net.
        public (Along Point, Along Tangent, Along Curvature) At(double t, double? spanInterior)
        {
            Span<Weight> basis = stackalloc Weight[4];
            int row = axis.Basis(SpanAt(Knots,spanInterior ?? t),t,basis);
            var origin = spline.ControlPoints[row][first];
            Along point=default, tangent=default, curvature=default;
            for (int i=0; i<4; i++)
            for (int j=0; j<4; j++)
            {
                var d = spline.ControlPoints[row+i][first+j]-origin;
                var value = new Along(d*basis[i].Value,d*basis[i].First,d*basis[i].Second);
                point += value*weights[j].Value;
                tangent += value*weights[j].First;
                curvature += value*weights[j].Second;
            }
            return (point with { P = point.P+(origin-Point3D.Origin) },tangent,curvature);
        }
    }

    public static PanelConstruction Build(string id, PanelConstruction start, PanelConstruction end,
        double startSpeed = 1, double endSpeed = 1, double startAcceleration = 0, double endAcceleration = 0,
        BlendStation? atU1 = null)
    {
        var initial = new BlendStation(startSpeed,endSpeed,startAcceleration,endAcceleration);
        initial.Validate();
        atU1?.Validate();
        var final = atU1 ?? initial;
        var varying = initial != final;
        var a = new Rail(start,true);
        var b = new Rail(end,false);
        var knots = a.Knots.Concat(b.Knots).Distinct().Order().ToArray();
        if (knots.Zip(knots.Skip(1),(x,y)=>y-x).Any(h=>h<1e-9))
            throw new ArgumentException("Blend stations are indistinguishable. Align the rail knot vectors.");

        // Chain rule for the transverse parameter map: P'' = s² Svv + a Sv.
        // Positive speeds preserve orientation. The acceleration is tangential.
        Along[] Section(double t, double? spanInterior = null)
        {
            var (p,d,k) = a.At(t,spanInterior);
            var (q,e,l) = b.At(t,spanInterior);
            Along Scale(Along x,double left,double right) => x.Scale(left*(1-t)+right*t,right-left);
            Along Start(Along x) => Scale(x,startSpeed,final.StartSpeed);
            Along End(Along x) => Scale(x,endSpeed,final.EndSpeed);
            var dd = Start(Start(k))+Scale(d,startAcceleration,final.StartAcceleration);
            var ee = End(End(l))+Scale(e,endAcceleration,final.EndAcceleration);
            var first = Start(d);
            var last = End(e);
            return [p,p+first*.2,p+first*.4+dd*.05,
                q+last*(-.4)+ee*.05,q+last*(-.2),q];
        }

        var domain = new ParametricDomain(new(0,1),new(0,1));
        var degree = varying ? 5 : 3;
        // Squaring a linear speed raises cubic rail data to degree five.
        // Retain the smaller cubic representation for constant controls.
        var net = varying ? QuinticRows().ToArray() :
            ParametricSurfaceMaterializer.Handles(knots,domain.U)
                .Select(h=>Section(h.At).Select(c=>Point3D.Origin+c.P+c.D*h.Scale).ToArray()).ToArray();
        IEnumerable<Point3D[]> QuinticRows()
        {
            for (int i=0;i<knots.Length-1;i++)
            {
                var mid = (knots[i]+knots[i+1])/2;
                var h = knots[i+1]-knots[i];
                var left = Section(knots[i],mid);
                var right = Section(knots[i+1],mid);
                // At a C1 join the shared endpoint is implicit between the two
                // tangent handles. Each side owns its second derivative.
                Point3D[] Row(Along[] values,int index,double step) =>
                    values.Select(c=>Point3D.Origin+c.P+c.D*(step*index/5)+c.DD*(index==2 ? step*step/20 : 0)).ToArray();
                if (i==0) yield return Row(left,0,h);
                yield return Row(left,1,h);
                yield return Row(left,2,h);
                yield return Row(right,2,-h);
                yield return Row(right,1,-h);
                if (i==knots.Length-2) yield return Row(right,0,-h);
            }
        }
        var spline = new BSplineSurfaceWithKnots(degree,5,net,"UNSPECIFIED",false,false,false,
            [degree+1,.. Enumerable.Repeat(degree-1,knots.Length-2),degree+1],[6,6],knots,[0,1],"UNSPECIFIED");
        var jets = new CubicSurfaceJets(spline);
        var (alignment,speed) = CheckStrip(jets,knots);
        var left = SurfaceReview.CompareEdges(start.Support.BSplineSurfaceWithKnots!,"V1",spline,"V0");
        var right = SurfaceReview.CompareEdges(spline,"V1",end.Support.BSplineSurfaceWithKnots!,"V0");
        if (left.Status != "G2WithinSampledTolerance" || right.Status != "G2WithinSampledTolerance")
            throw new InvalidOperationException($"Blend does not meet sampled G2. Start {left.Status}, end {right.Status}. Check rail alignment.");

        // Evaluate the construction from its parents, independently of the
        // merged control net. This is also the source used by .At and review.
        PatchJet2 Law(double u,double v)
        {
            var c = Section(u);
            Along First(int i) => (c[i+1]+c[i]*-1)*5;
            Along Second(int i) => (First(i+1)+First(i)*-1)*4;
            Along Casteljau(Along[] row)
            {
                for (int n=row.Length-1;n>0;n--)
                for (int i=0;i<n;i++) row[i]=row[i]*(1-v)+row[i+1]*v;
                return row[0];
            }
            var dvv = Casteljau([Second(0),Second(1),Second(2),Second(3)]);
            var dv = Casteljau([First(0),First(1),First(2),First(3),First(4)]);
            var point = Casteljau(c);
            return new(Point3D.Origin+point.P,point.D,dv.P,point.DD,dv.D,dvv.P,
                point.D.Cross(dv.P).TryNormalize(out _) ? DifferentialSingularityKind.Regular : DifferentialSingularityKind.Singular);
        }
        SurfaceDifferential Evaluate(double u,double v)
        {
            var p = Law(u,v);
            return new(p.Point,p.Du,p.Dv,p.IsRegular ? Direction3D.Create(p.Du.Cross(p.Dv)) : null,!p.IsRegular);
        }
        var source = BoundedParametricPatch3.Procedural(id,domain,Evaluate,Law,"G2 blend of realized rails");
        var report = SurfaceReview.Analyze(source,spline,rightLimitOnly:true).Report;
        var certificate = new ApproximationCertificate(0,report.PositionMm.Value,report.NormalDegrees.Value,
            net.Length,6,"Exact quintic in V on the union of rail breaks. Residuals relative to realized supports.",id)
        {
            InterpolationErrorBound=0, WorstNormalizedU=report.PositionMm.U, WorstNormalizedV=report.PositionMm.V,
            MaximumSampledCurvatureErrorPerMm=report.CurvatureErrorPerMm.Value,
            MaximumSampledCurvatureJumpPerMm=report.CurvatureJumpPerMm.Value
        };
        return new PanelConstruction(id,SurfaceConstructionKind.CurvatureBlend,domain,
            SurfaceGeometry.FromBSplineSurfaceWithKnots(spline),source.EvaluatePoint,source,
            SurfaceMaterializationKind.ExactPolynomialBSpline,certificate,
            new(DevelopabilityKind.Indeterminate,"curvature blend",null,0,"Developability is unqualified."),
            [new(start.StableId,start.AuthoredPatch.StableId,"V1"),new(end.StableId,end.AuthoredPatch.StableId,"V0")])
        {
            Blend = new(start.StableId,end.StableId,startSpeed,endSpeed,startAcceleration,endAcceleration,left,right,alignment,speed,varying ? final : null)
        };
    }

    private static (double Alignment,double Speed) CheckStrip(CubicSurfaceJets jets, double[] knots)
    {
        double alignment=1,speed=double.PositiveInfinity;
        for (var i=0;i<knots.Length-1;i++)
        for (var j=0;j<=8;j++)
        {
            var u = SurfaceReview.At(knots,i,j/8d);
            var a = jets.Evaluate(i,0,u,0);
            var b = jets.Evaluate(i,0,u,1);
            if (!(a.Du.Cross(a.Dv)).TryNormalize(out var na) || !b.Du.Cross(b.Dv).TryNormalize(out var nb)
                || (a.Point-b.Point).Length < 1e-7)
                throw new ArgumentException($"Collapsed blend rail at U={u:G6}. Separate the edges and check their orientation.");
            for (int k=0;k<=32;k++)
            {
                var v = k/32d;
                var p = jets.Evaluate(i,0,u,v);
                if (!p.Du.Cross(p.Dv).TryNormalize(out var n) ||
                    !(na*(1-v)+nb*v).TryNormalize(out var expected) || n.Dot(expected)<=1e-6)
                    throw new ArgumentException($"Folded or singular blend at ({u:G6}, {v:G6}). Align the rails or reduce the speeds.");
                alignment = double.Min(alignment,n.Dot(expected));
                speed = double.Min(speed,p.Dv.Length);
            }
        }
        return (alignment,speed);
    }
}
