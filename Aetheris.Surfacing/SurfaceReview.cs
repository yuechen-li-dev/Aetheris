using Aetheris.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public sealed record SurfacePeak(double Value, double U, double V);
public sealed record SurfaceFieldReview(int Samples, SurfacePeak AbsoluteResidual, double RootMeanSquare);
public sealed record SurfaceJoin(string Axis, double Knot, int Samples, string Status,
    SurfacePeak GapMm, SurfacePeak NormalDegrees, SurfacePeak CurvatureJumpPerMm)
{
    public SurfacePeak? ReflectionDegrees { get; init; }
}
public sealed record SurfaceReviewReport(string Name, int Samples, SurfacePeak PositionMm, SurfacePeak NormalDegrees,
    SurfacePeak CurvatureErrorPerMm, SurfacePeak ReflectionDegrees, SurfacePeak CurvatureJumpPerMm,
    IReadOnlyList<SurfaceJoin> Joins)
{
    public CurvatureBlendEvidence? Blend { get; init; }
    public JunctionEvidence? Junction { get; init; }
    public OpeningEvidence? Opening { get; init; }
    public string Evidence => "Sampled in normalized UV, including each one-sided knot limit. " +
        "Shape operator Frobenius norm in inverse mm. G0 1e-7 mm, G1 0.001 deg, G2 1e-6/mm.";
}

public static class SurfaceReview
{
    // Fixed world view for comparable orthographic zebra reflections.
    public static readonly Vector3D Eye = new(-.36,-.8,.48);
    public static Vector3D Reflection(Vector3D normal) => normal*(2*normal.Dot(Eye))-Eye;
    public static double Angle(Vector3D a, Vector3D b) =>
        Math.Atan2(a.Cross(b).Length,a.Dot(b))*180/Math.PI;

    public static SurfaceReviewReport Measure(PanelConstruction panel) =>
        Analyze(panel.AuthoredPatch,panel.Support.BSplineSurfaceWithKnots
            ?? throw new ArgumentException("Expected a fitted spline."),rightLimitOnly:panel.Blend != null).Report with { Blend = panel.Blend, Junction = panel.Junction, Opening = panel.Opening };

    /// <summary>Sample a CIR evaluator or another implicit target on the realized
    /// net. A residual has the field's units. It only measures distance for an SDF.</summary>
    public static SurfaceFieldReview MeasureField(PanelConstruction panel, Func<Point3D,double> field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var spline = panel.Support.BSplineSurfaceWithKnots ?? throw new ArgumentException("Expected a fitted spline.");
        var jets = new CubicSurfaceJets(spline);
        static IEnumerable<double> Grid(IReadOnlyList<double> knots) =>
            knots.Concat(Enumerable.Range(0,128).Select(i=>i/127d))
                 .Concat(knots.Zip(knots.Skip(1),(a,b)=>(a+b)/2)).Distinct().Order();
        var vs = Grid(spline.KnotValuesV).ToArray();
        SurfacePeak? peak = null;
        double sum = 0;
        int samples = 0;
        foreach (var u in Grid(spline.KnotValuesU))
        foreach (var v in vs)
        {
            var value = field(jets.Evaluate(u,v).Point);
            peak = Max(peak,Math.Abs(value),u,v);
            sum += value*value;
            samples++;
        }
        if (!double.IsFinite(sum)) throw new ArithmeticException("Overflow measuring the target field.");
        return new(samples,peak!,Math.Sqrt(sum/samples));
    }

    internal sealed record Review(SurfaceReviewReport Report, HashSet<int> SplitU, HashSet<int> SplitV);

    internal static double At(IReadOnlyList<double> knots, int i, double s) =>
        s == 1 ? knots[i+1] : knots[i]+s*(knots[i+1]-knots[i]);

    internal static SurfacePeak Max(SurfacePeak? peak, double value, double u, double v)
    {
        if (!double.IsFinite(value)) throw new InvalidOperationException($"Non-finite surface evidence at ({u:G6}, {v:G6}).");
        return peak == null || value > peak.Value ? new(value,u,v) : peak;
    }

    private static readonly double[] QuinticStations = Enumerable.Range(0,65).Select(i=>i/64d).ToArray();

    // Each span contributes its own boundary limits, even at a four-way knot crossing.
    internal static Review Analyze(BoundedParametricPatch3 source, BSplineSurfaceWithKnots spline,
        double goal = double.PositiveInfinity, double jumpGoal = double.PositiveInfinity, bool rightLimitOnly = false)
    {
        var jets = new CubicSurfaceJets(spline);
        var us = spline.KnotValuesU;
        var vs = spline.KnotValuesV;
        HashSet<int> splitU = [], splitV = [];
        var seams = new Dictionary<(bool U,int Index),JoinAccumulator>();
        SurfacePeak? position = null, angle = null, error = null, reflection = null, jump = null;
        int count = 0;
        ReadOnlySpan<double> offsets = [0,.1127016653792583,.21132486540518713,.25,.5,.75,.7886751345948129,.8872983346207417,1];
        // A quintic transition may have a narrow interior peak in the
        // curvature jump along a U knot. Include closely spaced V stations.
        ReadOnlySpan<double> transverse = spline.DegreeV == 5 ? QuinticStations : offsets;
        for (int i=0; i<us.Count-1; i++)
        for (int j=0; j<vs.Count-1; j++)
        foreach (var x in offsets)
        foreach (var y in transverse)
        {
            var u = At(us,i,x);
            var v = At(vs,j,y);
            // The procedural blend law selects the right span at an interior U knot.
            // Measure both limits against each other in Join below.
            if (rightLimitOnly && x==1 && i<us.Count-2) continue;
            var exact = source.EvaluateJet2(source.Domain.U.Map(u),source.Domain.V.Map(v));
            var fit = jets.Evaluate(i,j,u,v);
            var diff = Compare(exact,fit,u,v);
            count++;
            position = Max(position,diff.Gap,u,v);
            angle = Max(angle,diff.Angle,u,v);
            error = Max(error,diff.Curvature,u,v);
            reflection = Max(reflection,diff.Reflection,u,v);
            if (diff.Curvature > goal)
            {
                // Prefer the dominant directional error. Splitting both axes on
                // any mixed term wastes controls on nearly ruled surfaces.
                if (diff.Mixed >= Math.Max(diff.U,diff.V))
                {
                    splitU.Add(i);
                    splitV.Add(j);
                }
                else if (diff.U >= diff.V) splitU.Add(i);
                else splitV.Add(j);
            }
            if (i>0 && x==0) Join(true,i,jets.Evaluate(i-1,j,u,v));
            if (j>0 && y==0) Join(false,j,jets.Evaluate(i,j-1,u,v));

            void Join(bool alongU, int index, PatchJet2 previous)
            {
                var delta = Compare(previous,fit,u,v);
                if (!seams.TryGetValue((alongU,index),out var seam))
                    seams.Add((alongU,index),seam = new());
                seam.Observe(delta,u,v);
                jump = Max(jump,delta.Curvature,u,v);
                if (delta.Curvature > jumpGoal)
                {
                    var left = Compare(exact,previous,u,v);
                    (alongU ? splitU : splitV).Add(left.Curvature > diff.Curvature ? index-1 : index);
                }
            }
        }
        var joins = seams.OrderByDescending(k => k.Key.U).ThenBy(k => k.Key.Index)
            .Select(k => k.Value.Finish(k.Key.U ? "U" : "V",(k.Key.U ? us : vs)[k.Key.Index])).ToArray();
        return new(new(source.StableId,count,position!,angle!,error!,reflection!,jump ?? new(0,0,0),joins),splitU,splitV);
    }

    /// <summary>Compare corresponding full edges. Reverse only changes parameter
    /// correspondence. Both surface normals follow their authored parameter order.</summary>
    public static SurfaceJoin CompareEdges(BSplineSurfaceWithKnots first, string edgeA,
        BSplineSurfaceWithKnots second, string edgeB, bool reverse = false)
    {
        static (bool U,double At) Edge(string name) => name switch
        {
            "U0" => (true,0), "U1" => (true,1), "V0" => (false,0), "V1" => (false,1),
            _ => throw new ArgumentException("Choose U0, U1, V0 or V1 for each boundary.")
        };
        var a = new CubicSurfaceJets(first);
        var b = new CubicSurfaceJets(second);
        var (au,ax) = Edge(edgeA);
        var (bu,bx) = Edge(edgeB);
        var knotsA = au ? first.KnotValuesV : first.KnotValuesU;
        var knotsB = bu ? second.KnotValuesV : second.KnotValuesU;
        var knots = knotsA.Concat(knotsB.Select(t => reverse ? 1-t : t)).Distinct().Order().ToArray();
        var acc = new JoinAccumulator();
        for (int i=1; i<knots.Length; i++)
        for (int k=0; k<=8; k++)
        {
            var t = At(knots,i-1,k/8d);
            var other = reverse ? 1-t : t;
            var u = au ? ax : t;
            var v = au ? t : ax;
            // Select the adjacent span by its interior on each side of a knot.
            var mid = At(knots,i-1,.5);
            var ia = CubicSurfaceJets.SpanAt(knotsA,mid);
            var ib = CubicSurfaceJets.SpanAt(knotsB,reverse ? 1-mid : mid);
            var ja = CubicSurfaceJets.SpanAt(au ? first.KnotValuesU : first.KnotValuesV,ax);
            var jb = CubicSurfaceJets.SpanAt(bu ? second.KnotValuesU : second.KnotValuesV,bx);
            other = Math.Clamp(other,knotsB[ib],knotsB[ib+1]);
            var left = a.Evaluate(au ? ja : ia,au ? ia : ja,u,v);
            var right = b.Evaluate(bu ? jb : ib,bu ? ib : jb,bu ? bx : other,bu ? other : bx);
            acc.Observe(Compare(left,right,u,v),u,v);
        }
        return acc.Finish(edgeA+" / "+edgeB,ax);
    }

    internal sealed class JoinAccumulator
    {
        private SurfacePeak? gap, angle, curvature, reflection;
        private int count;
        public void Observe(Difference d, double u, double v)
        {
            gap = Max(gap,d.Gap,u,v);
            angle = Max(angle,d.Angle,u,v);
            reflection = Max(reflection,d.Reflection,u,v);
            curvature = Max(curvature,d.Curvature,u,v);
            count++;
        }
        public SurfaceJoin Finish(string axis, double knot)
        {
            var status = gap!.Value > 1e-7 ? "BelowG0" : angle!.Value > .001 ? "G0" :
                curvature!.Value > 1e-6 ? "G1" : "G2WithinSampledTolerance";
            return new(axis,knot,count,status,gap,angle!,curvature!) { ReflectionDegrees=reflection };
        }
    }

    internal readonly record struct Difference(double Gap, double Angle, double Reflection,
        double U, double Mixed, double V)
    {
        public double Curvature => Math.Sqrt(U*U+2*Mixed*Mixed+V*V);
    }

    // Transport the tangent basis by the shortest normal rotation. Comparing raw
    // parameter second derivatives would depend on chart speed and units.
    internal static Difference Compare(PatchJet2 a, PatchJet2 b, double u, double v)
    {
        InvalidOperationException Bad() => new($"Undefined surface frame at normalized ({u:G6}, {v:G6}). Check for a fold or singularity.");
        if (!a.IsRegular || !b.IsRegular || !a.Du.TryNormalize(out var e1) ||
            !a.Du.Cross(a.Dv).TryNormalize(out var na) || !b.Du.Cross(b.Dv).TryNormalize(out var nb))
            throw Bad();
        var axis = na.Cross(nb);
        var dot = na.Dot(nb);
        if (dot <= -1+1e-12) throw Bad();
        var f1 = e1 + axis.Cross(e1) + axis.Cross(axis.Cross(e1))*(1/(1+dot));
        if (!SectionChainDifferentialInspection.Form(a,na,e1,na.Cross(e1),out var aa) ||
            !SectionChainDifferentialInspection.Form(b,nb,f1,nb.Cross(f1),out var bb)) throw Bad();
        return new((a.Point-b.Point).Length,Angle(na,nb),Angle(Reflection(na),Reflection(nb)),
            Math.Abs(aa.K11-bb.K11),Math.Abs(aa.K12-bb.K12),Math.Abs(aa.K22-bb.K22));
    }
}
