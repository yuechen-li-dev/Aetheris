using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public sealed record JunctionCandidate(string Name, double GuidePeakMm, double GuideRmsMm,
    double NormalVariation, double ReflectionVariation, double Utility, string? Refusal);
public sealed record JunctionEvidence(string Plane, IReadOnlyList<string> Supports, string Selected,
    int GuideCount, double? GuideToleranceMm, IReadOnlyList<SurfaceJoin> Rails, IReadOnlyList<JunctionCandidate> Candidates);

/// <summary>Fill the rectangular opening between four aligned cubic graphs.
/// Boundary conditions are immutable. Judgment ranks only the free interior.</summary>
public static class SurfaceJunction
{
    internal static (double X,double Y,double W,double H) CheckGraph(BSplineSurfaceWithKnots net,string plane)
    {
        static bool Uniform(IReadOnlyList<double> knots,IReadOnlyList<int> counts) =>
            counts[0]==4 && counts[^1]==4 && counts.Skip(1).SkipLast(1).All(m=>m==1) &&
            knots.Select((k,i)=>Math.Abs(k-(double)i/(knots.Count-1))).All(delta=>delta<=1e-13);
        if (net.IsRational || net.DegreeU!=3 || net.DegreeV!=3 ||
            !Uniform(net.KnotValuesU,net.KnotMultiplicitiesU) || !Uniform(net.KnotValuesV,net.KnotMultiplicitiesV))
            throw new ArgumentException("Use uniform clamped cubic height nets with simple internal knots.");
        return ProjectedTrim.Graph(net,plane);
    }

    public static PanelConstruction Build(string id,string plane,IReadOnlyList<PanelConstruction> supports,
        double[][] guides,double? tolerance)
    {
        if (supports.Count!=4 || supports.Select(p=>p.StableId).Distinct().Count()!=4)
            throw new ArgumentException("Supply four different surrounding surfaces in U1, U0, V1, V0 order.");
        if (guides.Length>0 ? !(tolerance is >0 && double.IsFinite(tolerance.Value)) ||
            guides.Length>32 || guides[0].Length is <1 or >32 ||
            guides.Any(row=>row.Length!=guides[0].Length || row.Any(x=>!double.IsFinite(x))) : tolerance!=null)
            throw new ArgumentException("Pair a rectangular guideHeights grid (up to 32 × 32) with a positive maxGuideError.");
        var nets=supports.Select(p=>p.Support.BSplineSurfaceWithKnots ??
            throw new ArgumentException("Use four cubic height supports.")).ToArray();
        var graph=nets.Select(s=>CheckGraph(s,plane)).ToArray();
        var (left,right,bottom,top)=(graph[0],graph[1],graph[2],graph[3]);
        double x=bottom.X,y=left.Y,w=bottom.W,h=left.H;
        int nu=nets[2].ControlPoints.Count,nv=nets[0].ControlPoints[0].Count;
        if (nu is <7 or >24 || nv is <7 or >24 ||
            nets[3].ControlPoints.Count!=nu || nets[1].ControlPoints[0].Count!=nv)
            throw new ArgumentException("Match opposite rail pole counts. Use 7 to 24 controls along each edge of the opening.");
        if (new[]{left.X+left.W-x,right.X-x-w,right.Y-y,right.H-h,bottom.Y+bottom.H-y,
            top.Y-y-h,top.X-x,top.W-w}.Any(d=>Math.Abs(d)>1e-8))
            throw new ArgumentException("The four rails must bound one rectangular opening. Check ranges and edge order.");
        double Height(Point3D p)=>plane=="XY" ? p.Z : plane=="XZ" ? p.Y : p.X;
        var boundary=Enumerable.Range(0,nu).Select(_=>Enumerable.Repeat(double.NaN,nv).ToArray()).ToArray();
        for(int edge=0;edge<4;edge++)
        {
            bool u=edge<2,low=edge%2==0;
            var poles=nets[edge].ControlPoints;
            int count=u ? poles.Count : poles[0].Count;
            double span=(u ? graph[edge].W : graph[edge].H)/(count-3);
            double ratio=(u ? w/(nu-3) : h/(nv-3))/span;
            for(int k=0;k<(u ? nv : nu);k++)
            {
                double Control(int index)
                {
                    int a=low ? count-1-index : index;
                    return Height(u ? poles[a][k] : poles[k][a]);
                }
                // Continue the clamped position, first and second derivatives
                // across the seam. The first two knot intervals may differ.
                double a=Control(0),b=Control(1),c=Control(2);
                double slope=(a-b)*ratio;
                double bend=((a-b)-(b-c)/(count==4 ? 1 : 2))*ratio*ratio;
                double[] fixedRows=[a,a+slope,a+3*slope+2*bend];
                for(int d=0;d<3;d++)
                {
                    int index=low ? d : (u ? nu : nv)-1-d;
                    ref double slot=ref boundary[u ? index : k][u ? k : index];
                    if (double.IsFinite(slot) && Math.Abs(slot-fixedRows[d])>1e-7)
                        throw new ArgumentException($"Incompatible corner jets at {supports[edge].StableId}, pole {k}. Match the adjacent support derivatives.");
                    slot=fixedRows[d];
                }
            }
        }

        var fairing=new JunctionFairing(boundary,w,h,guides);
        var trials=new List<(PanelConstruction Patch,JunctionCandidate Evidence,SurfaceJoin[] Joins)>();
        void Try(string name,int order,double attraction)
        {
            var patch=HeightSurface.Create(id,plane,x,x+w,y,y+h,fairing.Solve(order,attraction));
            var spline=patch.Support.BSplineSurfaceWithKnots!;
            var joins=new[]{
                SurfaceReview.CompareEdges(nets[0],"U1",spline,"U0"),
                SurfaceReview.CompareEdges(spline,"U1",nets[1],"U0"),
                SurfaceReview.CompareEdges(nets[2],"V1",spline,"V0"),
                SurfaceReview.CompareEdges(spline,"V1",nets[3],"V0")};
            var jets=new CubicSurfaceJets(spline);
            double peak=0,sum=0;
            for(int i=0;i<guides.Length;i++)
            for(int j=0;j<guides[i].Length;j++)
            {
                var p=jets.Evaluate((i+1d)/(guides.Length+1),(j+1d)/(guides[i].Length+1)).Point;
                var error=Math.Abs(Height(p)-guides[i][j]);
                peak=Math.Max(peak,error);
                sum+=error*error;
            }
            var (normal,reflection)=Variation(jets,w,h,nu,nv);
            var rms=Math.Sqrt(sum/Math.Max(1,guides.Sum(row=>row.Length)));
            string? refusal=joins.Any(seam=>seam.Status!="G2WithinSampledTolerance") ? "G2 rail mismatch"
                : peak>tolerance ? FormattableString.Invariant($"Guide miss {peak:G6} mm exceeds {tolerance:G6} mm.") : null;
            // Dimensionless costs. Peak error is a hard limit. RMS rewards
            // following the guide field even when several fits qualify.
            double utility=Utility(w,h,normal,reflection,rms,tolerance);
            trials.Add((patch,new(name,peak,rms,normal,reflection,utility,refusal),joins));
        }
        EvaluateTrials(Try,guides.Length>0);
        var candidates=trials.Select(t=>t.Evidence).ToArray();
        var chosen=trials[Choose(candidates)];
        var parents=supports.Select(p=>p.StableId).ToArray();
        return chosen.Patch with
        {
            Approximation=chosen.Patch.Approximation! with
            {
                SamplingPolicy="Exact relative to the constructed junction net. Guide residuals are sampled at interior stations."
            },
            Junction=new(plane,parents,chosen.Evidence.Name,guides.Sum(row=>row.Length),tolerance,chosen.Joins,candidates),
            Provenance=parents.Select((p,i)=>new BoundaryProvenance(id+":rail"+i,p,"junctionG2")).ToArray()
        };
    }

    internal static void EvaluateTrials(Action<string,int,double> evaluate,bool guided)
    {
        evaluate("Bending",2,0);
        evaluate("Variation",3,0);
        if (!guided) return;
        evaluate("Guided",3,1);
        evaluate("Close",3,32);
        evaluate("Tight",3,1024);
    }

    internal static int Choose(JunctionCandidate[] candidates)
    {
        var judgment=new JudgmentEngine<JunctionCandidate[]>().Evaluate(candidates,candidates.Select((c,i)=>
            new JudgmentCandidate<JunctionCandidate[]>(c.Name,_=>c.Refusal==null,_=>c.Utility,_=>c.Refusal??"",i)).ToArray());
        if (!judgment.IsSuccess)
            throw new ArgumentException("No fair junction satisfies the rails and guides. Check guide heights or refine the supports. "+
                string.Join(" ",candidates.Select(c=>c.Name+": "+c.Refusal)));
        return Array.FindIndex(candidates,c=>c.Name==judgment.Selection!.Value.Candidate.Name);
    }

    internal static double Utility(double w,double h,double normal,double reflection,double rms,double? tolerance)
        => 1/(1+w*h*(normal+reflection*.25)+(tolerance is {} budget ? rms/budget : 0));

    // RMS second spatial differences of unit normals and reflected rays
    // along the two axes of the projection plane, in inverse square mm.
    internal static (double Normal,double Reflection) Variation(CubicSurfaceJets jets,double w,double h,int nu,int nv)
    {
        int m=6*(nu-3),n=6*(nv-3),count=0;
        var normals=new Vector3D[m+1,n+1];
        for(int i=0;i<=m;i++)
        for(int j=0;j<=n;j++)
        {
            var p=jets.Evaluate((double)i/m,(double)j/n);
            if (!p.Du.Cross(p.Dv).TryNormalize(out normals[i,j]))
                throw new ArgumentException("Singular junction frame.");
        }
        double normal=0,reflection=0;
        void Observe(Vector3D a,Vector3D b,Vector3D c,double step)
        {
            var d=(a-2*b+c)*(1/(step*step));
            var r=(SurfaceReview.Reflection(a)-2*SurfaceReview.Reflection(b)+SurfaceReview.Reflection(c))*(1/(step*step));
            normal+=d.Dot(d);
            reflection+=r.Dot(r);
            count++;
        }
        for(int i=0;i<=m;i++)
        for(int j=0;j<=n;j++)
        {
            if (i>0 && i<m) Observe(normals[i-1,j],normals[i,j],normals[i+1,j],w/m);
            if (j>0 && j<n) Observe(normals[i,j-1],normals[i,j],normals[i,j+1],h/n);
        }
        return (Math.Sqrt(normal/count),Math.Sqrt(reflection/count));
    }
}
