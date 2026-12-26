using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>Test rigid modes before PCG, even if the applied load is orthogonal to a mechanism.</summary>
internal sealed class SupportRank(int count)
{
    readonly int[] parents=Enumerable.Range(0,count).ToArray();
    int Root(int i)
    {
        while(parents[i]!=i) { parents[i]=parents[parents[i]]; i=parents[i]; }
        return i;
    }

    internal void Connect(int a,int b)
    {
        int x=Root(a),y=Root(b);
        parents[Math.Max(x,y)]=Math.Min(x,y);
    }

    readonly List<(string Name,int A,int? B,(Point3D Point,Vector3D Along,double Weight)[] Holds)> links=[];

    /// <summary>Two regions, or one and a body that stays still, that move together in some directions only.</summary>
    internal void Link(string name,int a,int? b,IEnumerable<(Point3D,Vector3D,double)> holds)=>links.Add((name,a,b,holds.ToArray()));

    // Regions that pass only some motions on are looked at together: a hinge is held when what it turns is.
    void CheckLinked(LinearElasticAnalysisIr a,(int Id,Point3D Point)[] vertices,HashSet<int> prescribed,HashSet<int> full,
        Func<int,string> body,List<AnalysisDiagnostic> diagnostics)
    {
        var free=vertices.GroupBy(v=>Root(v.Id)).Where(g=>!full.Contains(g.Key)).Select((g,i)=>(g.Key,Index:i,Points:g.ToArray())).ToDictionary(g=>g.Key);
        if(free.Count==0) return;
        var origin=vertices[0].Point; var span=vertices.Max(v=>(v.Point-origin).Length); var size=6*free.Count;
        var gram=new double[size,size];
        void Row(int? at,int? other,Point3D point,Vector3D d,double weight)
        {
            var turn=((point-origin)/span).Cross(d); double[] v=[d.X,d.Y,d.Z,turn.X,turn.Y,turn.Z];
            var into=new[]{(at,1d),(other,-1d)}.Where(x=>x.Item1 is not null).ToArray();
            foreach(var (p,sp) in into) foreach(var (q,sq) in into)
                for(int i=0;i<6;i++) for(int j=0;j<6;j++) gram[6*p!.Value+i,6*q!.Value+j]+=sp*sq*v[i]*v[j]*weight;
        }
        int? Index(int? id)=>id is { } i && free.TryGetValue(Root(i),out var g)?g.Index:null;
        foreach(var g in free.Values) foreach(var (id,point) in g.Points)
            for(int c=0;c<3;c++) if(prescribed.Contains(3*id+c)) Row(g.Index,null,point,new(c==0?1:0,c==1?1:0,c==2?1:0),1d/g.Points.Length);
        foreach(var link in links)
        {
            if(link.B is { } same && Root(link.A)==Root(same)) continue;
            var area=link.Holds.Sum(h=>h.Weight)/3;
            foreach(var (point,along,weight) in link.Holds) Row(Index(link.A),Index(link.B),point,along,weight/area);
        }
        // Symmetric elimination, largest pivot first. What is left without a pivot is a motion that nothing resists.
        var order=Enumerable.Range(0,size).ToList(); var done=new List<int>(); var upper=(double[,])gram.Clone();
        while(order.Count>0)
        {
            var k=order.MaxBy(i=>upper[i,i]);
            if(upper[k,k]<1e-10) break;
            order.Remove(k); done.Add(k);
            foreach(var i in order)
            {
                var f=upper[i,k]/upper[k,k];
                if(f!=0) foreach(var j in order) upper[i,j]-=f*upper[k,j];
            }
        }
        if(order.Count==0) return;
        // The motion with one free unknown at 1 and the others at 0.
        var motion=new double[size]; motion[order[0]]=1;
        for(var n=done.Count-1;n>=0;n--)
        {
            var k=done[n]; var sum=upper[k,order[0]];
            for(var m=n+1;m<done.Count;m++) sum+=upper[k,done[m]]*motion[done[m]];
            motion[k]=-sum/upper[k,k];
        }
        // A turn has a unit size here because lengths are in spans.
        (Vector3D Move,Vector3D Turn) Of(int index)=>(new(motion[6*index],motion[6*index+1],motion[6*index+2]),new(motion[6*index+3],motion[6*index+4],motion[6*index+5]));
        var most=free.Values.MaxBy(g=>Of(g.Index) is var (m,t)?m.Length+t.Length:0); var (move,spin)=Of(most.Index);
        var moving=free.Values.Where(g=>Of(g.Index) is var (m,t)&&m.Length+t.Length>1e-6*(move.Length+spin.Length)).Select(g=>body(g.Points[0].Id)).Distinct().ToArray();
        static double Clean(double x,int digits)=>Math.Round(x,digits)+0d;
        string Said(Vector3D v){ var s=Math.Abs(v.X)>1e-9?v.X:Math.Abs(v.Y)>1e-9?v.Y:v.Z; v*=Math.Sign(s)/v.Length; return FormattableString.Invariant($"({Clean(v.X,3)}, {Clean(v.Y,3)}, {Clean(v.Z,3)})"); }
        string how;
        if(spin.Length<1e-6*move.Length) how="slide along "+Said(move);
        else
        {
            var at=origin+spin.Cross(move)*(span/spin.Dot(spin));
            how=FormattableString.Invariant($"turn about {Said(spin)} through ({Clean(at.X*1000,2)}, {Clean(at.Y*1000,2)}, {Clean(at.Z*1000,2)}) mm");
        }
        diagnostics.Add(new("fea-rigid-body-mode",AnalysisDiagnosticSeverity.Error,
            $"{string.Join(", ",moving.Take(6))} can {how}: no contact or restraint resists it."+(order.Count>1?$" That is one of {order.Count} free motions.":"")+" Add a restraint, or hold a joint with Hold Name { joint: Swing }.",a.Provenance));
    }

    /// <param name="body">The name of the body that a vertex is on.</param>
    internal void Check(LinearElasticAnalysisIr a,IEnumerable<(int Id,Point3D Point)> vertices,
        IEnumerable<int> fixedDofs,IEnumerable<int> clampedCells,List<AnalysisDiagnostic> diagnostics,Func<int,string>? body=null)
    {
        if(links.Count>0)
        {
            CheckLinked(a,vertices.ToArray(),fixedDofs.ToHashSet(),clampedCells.Select(Root).ToHashSet(),body??(_=>"A body"),diagnostics);
            return;
        }
        var prescribed=fixedDofs.ToHashSet();
        // A Nitsche clamp enforces all three translations over a finite-area trace.
        var full=clampedCells.Select(Root).ToHashSet();
        foreach(var group in vertices.GroupBy(v=>Root(v.Id)))
        {
            if(full.Contains(group.Key)) continue;
            var origin=group.First().Point;
            double span=group.Max(v=>(v.Point-origin).Length);
            var rows=new List<double[]>(6);
            foreach(var (id,point) in group)
            {
                if(rows.Count==6 || span==0) break;
                var p=(point-origin)/span;
                // Constrained components of translation + rotation cross position.
                if(prescribed.Contains(3*id)) Add([1,0,0,0,p.Z,-p.Y]);
                if(prescribed.Contains(3*id+1)) Add([0,1,0,-p.Z,0,p.X]);
                if(prescribed.Contains(3*id+2)) Add([0,0,1,p.Y,-p.X,0]);
            }
            if(rows.Count<6)
            {
                diagnostics.Add(new("fea-rigid-body-mode",AnalysisDiagnosticSeverity.Error,
                    $"A connected region near {origin} restrains only {rows.Count} of 6 rigid modes. Add supports that also prevent rotation and translation.",a.Provenance));
                return;
            }

            void Add(double[] v)
            {
                foreach(var q in rows)
                {
                    double dot=0;
                    for(int i=0;i<6;i++) dot+=q[i]*v[i];
                    for(int i=0;i<6;i++) v[i]-=q[i]*dot;
                }
                double norm=Math.Sqrt(v.Sum(x=>x*x));
                if(norm<1e-10) return;
                for(int i=0;i<6;i++) v[i]/=norm;
                rows.Add(v);
            }
        }
    }
}

internal static class AnalysisChecks
{
    internal static Vector3D Arm(Point3D p) => new(p.X,p.Y,p.Z);

    // A shared corner has a single residual per component, even on intersecting faces.
    internal static Vector3D Reaction(DisplacementConstraintIr c,IEnumerable<int> indices,double[] residual,
        HashSet<int> owned,Func<int,Point3D> position,ref Vector3D torque)
    {
        var total=Vector3D.Zero;
        foreach(int i in indices)
        {
            double Part(DisplacementComponent d)
            {
                int k=3*i+(int)d;
                return c.Components.Contains(d) && owned.Add(k) ? residual[k] : 0;
            }
            var f=new Vector3D(Part(DisplacementComponent.X),Part(DisplacementComponent.Y),Part(DisplacementComponent.Z));
            total+=f;
            torque+=Arm(position(i)).Cross(f);
        }
        return total;
    }

    internal static void CheckDrive(LinearElasticAnalysisIr a,double[] load,Dictionary<int,double> fixedDofs,
        List<AnalysisDiagnostic> diagnostics)
    {
        if(fixedDofs.Values.Any(v=>v!=0)) return;
        double scale=0,free=0;
        for(int i=0;i<load.Length;i++)
        {
            scale=Math.Max(scale,Math.Abs(load[i]));
            if(!fixedDofs.ContainsKey(i)) free=Math.Max(free,Math.Abs(load[i]));
        }
        if(!(free>1e-12*scale)) diagnostics.Add(new("fea-no-free-load",AnalysisDiagnosticSeverity.Error,
            "The applied loads cancel or act only on restrained degrees of freedom. Check directions and load a free region.",a.Provenance));
    }

    // Use a sum of magnitudes for the scale so a pure couple has a nonzero budget.
    internal static EquilibriumResult Balance(LinearElasticAnalysisIr a,Vector3D reaction,Vector3D reactionMoment,
        IEnumerable<BoundaryLoadEvidence> loads,IEnumerable<BodyLoadEvidence> bodyLoads,double span,
        List<AnalysisDiagnostic> diagnostics,bool curved=false,double contactForces=0,double contactMoments=0)
    {
        var applied=Vector3D.Zero;
        var moment=Vector3D.Zero;
        // What comes in through contacts can be all that loads a body, and can cancel.
        double forceScale=contactForces,momentScale=contactMoments;
        void Accumulate(Vector3D force,Vector3D torque)
        {
            applied+=force;
            moment+=torque;
            forceScale+=force.Length;
            momentScale+=torque.Length;
        }
        foreach(var load in loads) Accumulate(load.ExpectedResultant,load.ExpectedMoment);
        foreach(var load in bodyLoads) Accumulate(load.IntegratedResultantNewton,load.IntegratedMomentNewtonMeters);
        var forceError=applied+reaction;
        var momentError=moment+reactionMoment;
        var forceLimit=Math.Max(1e-10,1e-5*(forceScale+(span>0?momentScale/span:0)));
        var momentLimit=Math.Max(1e-12,1e-5*(momentScale+forceScale*span));
        if(!(forceError.Length<=forceLimit))
            diagnostics.Add(new("fea-force-imbalance",AnalysisDiagnosticSeverity.Error,
                $"The reactions miss the applied force by {forceError.Length:G5} N (limit {forceLimit:G5} N). Check the supports and refine or tighten the solve.",a.Provenance));
        // A curved hierarchical trace cannot represent an exact rigid rotation with vertex coefficients alone.
        if(!(momentError.Length<=momentLimit))
            diagnostics.Add(new("fea-moment-imbalance",curved && double.IsFinite(momentError.Length) ? AnalysisDiagnosticSeverity.Warning : AnalysisDiagnosticSeverity.Error,
                $"Moment residual {momentError.Length:G5} N m exceeds {momentLimit:G5} N m. "+
                (curved?"Moment balance is unverified on this curved mesh. Refine the bend or raise the order before using the reactions.":"Check supports and refine or tighten the solve."),a.Provenance));
        return new(applied,reaction,forceError){Moment=new(new(0,0,0),moment,reactionMoment,momentError)};
    }

    /// <summary>Whether a stress leaves the elastic range the analysis assumes.</summary>
    internal static AnalysisDiagnostic? YieldExceeded(LinearElasticAnalysisIr a,double stress)=>
        a.Materials.Single().YieldStrengthPascal is double yield && stress>yield
            ? new("fea-elastic-range-exceeded",AnalysisDiagnosticSeverity.Error,
                $"Sampled von Mises stress {stress/1e6:G5} MPa exceeds catalog yield {yield/1e6:G5} MPa. Check load units and local refinement. Reduce the load or use an inelastic analysis.",a.Provenance)
            : null;

    internal static void CheckRange(LinearElasticAnalysisIr a,double displacement,double span,double stress,
        List<AnalysisDiagnostic> diagnostics,bool checkYield=true)
    {
        void Error(string code,string message)=>diagnostics.Add(new(code,AnalysisDiagnosticSeverity.Error,message,a.Provenance));
        if(!double.IsFinite(displacement) || !double.IsFinite(stress))
            Error("fea-nonfinite-response","The response is nonfinite. Check units, supports and material properties.");
        if(checkYield && YieldExceeded(a,stress) is { } exceeded) diagnostics.Add(exceeded);
        if(span>0 && displacement>.05*span)
            diagnostics.Add(new("fea-large-displacement",AnalysisDiagnosticSeverity.Warning,
                $"Displacement {displacement*1000:G5} mm exceeds the 5% small-displacement screening threshold for span {span*1000:G5} mm. Check geometry changes with a nonlinear model.",a.Provenance));
    }
}
