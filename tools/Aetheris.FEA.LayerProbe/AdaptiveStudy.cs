using System.Diagnostics;
using System.Text.Json;

internal static partial class Perforated
{
    sealed record Signal(double[] Hoop,double Peak,double Arc,double ArcAngle)
    {
        internal static Signal From(RimRun rim)
        {
            var y=rim.Top.Select(t=>t.Hoop).ToArray();
            double arc=0,angle=0;
            for(int i=0;i<Samples;i++)
            {
                double sum=0;
                for(int j=-20;j<20;j++) sum+=y[(i+j+Samples)%Samples];
                if(Math.Abs(sum)/40>arc) {arc=Math.Abs(sum)/40;angle=i*360d/Samples;}
            }
            return new(y,y.Max(Math.Abs),arc,angle);
        }
    }

    sealed record Change(double PeakPct,double ArcPct,double ProfilePct,double Shift)
    {
        internal bool Stable=>PeakPct<=2 && ArcPct<=2 && ProfilePct<=3 && Shift<=3;
        internal static Change Between(Signal last,Signal current,bool symmetric)
        {
            double Distance(double a,double b)=>180-Math.Abs(Math.Abs(a-b)-180);
            double shift=Distance(last.ArcAngle,current.ArcAngle);
            if(symmetric) shift=Math.Min(shift,Distance(360-last.ArcAngle,current.ArcAngle));
            var delta=last.Hoop.Zip(current.Hoop,(a,b)=>a-b).ToArray();
            return new(100*Math.Abs(last.Peak/current.Peak-1),100*Math.Abs(last.Arc/current.Arc-1),
                100*Math.Sqrt(Dot(delta,delta)/Dot(current.Hoop,current.Hoop)),shift);
        }
    }

    static HashSet<Tile> Mark(Tile[] owners,RimRun rim,Signal current,Signal? last,bool confirm)
    {
        var marked=new HashSet<Tile>();
        for(int i=0;i<Samples;i++)
        {
            if(last==null || confirm || Math.Abs(current.Hoop[i])>.55*current.Peak ||
                Math.Abs(current.Hoop[i]-last.Hoop[i])>.04*current.Peak ||
                Math.Abs(rim.Top[i].Radial)>.05*current.Peak)
                marked.Add(owners[i]);
        }
        return marked;
    }

    enum Decision { Refine, Confirm, Accept, Budget, Audit }

    static Decision Decide(Change? change,bool confirming,int pass,int dof)
    {
        if(dof>30000) return Decision.Budget;
        if(confirming && change is {Stable:true}) return Decision.Accept;
        if(pass>=6) return Decision.Budget;
        return change is {Stable:true}?Decision.Confirm:Decision.Refine;
    }

    static void Controls()
    {
        LocalMesh.Patch();
        var steady=new Change(.5,.5,1,1);
        if(Decide(steady,false,1,10000)!=Decision.Confirm ||
           Decide(steady,true,2,10000)!=Decision.Accept ||
           Decide(steady,true,2,30001)!=Decision.Budget ||
           Decide(steady,false,6,10000)!=Decision.Budget ||
           Decide(steady with {ProfilePct=4},true,2,10000)!=Decision.Refine ||
           Decide(steady with {Shift=4},true,2,10000)!=Decision.Refine)
            throw new Exception("Convergence gate regression");
    }

    internal static void AdaptiveStudy(string[] args)
    {
        Controls();
        var quick=args.Contains("--quick");
        string folder=quick?"artifacts/local/adaptive/quick":"artifacts/local/adaptive";
        Directory.CreateDirectory(folder);
        _=new LocalMesh(0,0).Solve(new RimRun(10));
        int unresolved=0;
        foreach(double gap in new double[]{.5,1,2,4,6,10})
        {
            if(quick && gap is not (.5 or 10)) continue;
            Compile(true,true,W/2-Radius-gap/1000);
            foreach(var (px,py) in new[]{(0d,0d),(.5,.5),(.25,.375)})
            {
                if(quick && px!=0) continue;
                // Fresh controls. Neither the uniform solution nor the 3D reference
                // participates in marking or deciding convergence.
                var coarse=new RimRun(gap);
                var initial=Sheet(40,16,px,py,true,1,true,coarse);
                var fine=new RimRun(gap);
                long start=Stopwatch.GetTimestamp();
                var uniform=Sheet(160,64,px,py,true,1,true,fine);
                double uniformMs=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if(!(uniform.Residual<=1e-8 && uniform.Area<1e-9 && uniform.Balance<1e-5 &&
                    uniform.Moment<1e-5 && uniform.Energy<1e-5)) throw new Exception("Uniform control failed");
                var records=new List<object>();
                var timer=Stopwatch.StartNew();
                var mesh=new LocalMesh(px,py);
                Signal? prior=null;
                bool confirming=false,converged=false,verified=false;
                Tile[]? previousOwners=null;
                for(int pass=0;;pass++)
                {
                    var rim=new RimRun(gap);
                    var (r,owners,cells,slaves)=mesh.Solve(rim);
                    var s=Signal.From(rim);
                    var change=prior==null?null:Change.Between(prior,s,gap==10);
                    bool audit=converged;
                    if((confirming || audit) && owners.Where((t,i)=>t.Size*2!=previousOwners![i].Size).Any())
                        throw new Exception("Incomplete rim refinement");
                    var decision=audit?Decision.Audit:Decide(change,confirming,pass,r.A.RowCount);
                    converged=decision==Decision.Accept;
                    bool confirm=decision==Decision.Confirm;
                    verified=audit && change is {Stable:true};
                    if(converged) timer.Stop(); // Exclude even the marking cost of the withheld test.
                    int split=audit || decision==Decision.Budget?0:mesh.Split(Mark(owners,rim,s,prior,confirm || converged));
                    timer.Stop();
                    double ms=timer.Elapsed.TotalMilliseconds;
                    if(pass==0 && (initial.A.RowCount!=r.A.RowCount || Math.Abs(initial.Tip/r.Tip-1)>1e-6 ||
                        Change.Between(Signal.From(coarse),s,gap==10).ProfilePct>1e-4))
                        throw new Exception("Initial quadtree differs from uniform plate");
                    var check=Direct(r.A,r.Rhs);
                    var reference=new RimRun(gap);
                    rim.CheckPlate!(check.X,reference);
                    double difference=rim.Top.Zip(reference.Top,(a,b)=>Math.Abs(a.Hoop-b.Hoop)).Max()/s.Peak;
                    double workError=Math.Abs(Dot(r.Rhs,check.X)/(r.Tip*Force)-1);
                    if(!(r.Tip>0 && r.Residual<=1e-8 && r.Balance<1e-5 && r.Moment<1e-5 && r.Energy<1e-5 &&
                        r.Area<1e-9 && check.Residual<1e-5 && difference<1e-5 && workError<1e-5))
                        throw new Exception($"Rejected {gap} {px} pass {pass} {r} direct={check.Residual} profile={difference} work={workError}");
                    int sampled=owners.Distinct().Count();
                    Console.WriteLine($"{gap} {px} {pass} {r.A.RowCount} {ms:F1} {s.Peak:F3} {s.Arc:F3} {s.ArcAngle} {change?.PeakPct:F2} {change?.ArcPct:F2} {change?.ProfilePct:F2} {change?.Shift} {decision} {split}/{sampled}");
                    records.Add(new {pass,dof=r.A.RowCount,ms,r.Tip,r.Steps,r.Residual,r.Area,r.Balance,r.Moment,r.Energy,
                        r.Cuts,slaves,split,sampled,change,decision=decision.ToString(),difference,workError,directResidual=check.Residual,
                        signal=s,cells=cells.Select(c=>new[]{c.X,c.Y,c.Dx,c.Dy}.Select(x=>Math.Round(x*1000,8)).ToArray()).ToArray()});
                    if(split==0) break;
                    previousOwners=owners;
                    prior=s;
                    confirming=confirm;
                    timer.Start();
                }
                if(!verified) unresolved++;
                File.WriteAllText($"{folder}/{gap}-{px}.json",JsonSerializer.Serialize(new {gap,px,py,uniformMs,uniformDof=uniform.A.RowCount,uniformTip=uniform.Tip,uniformSignal=Signal.From(fine),records}));
            }
        }
        if(unresolved!=0) throw new Exception($"{unresolved} unresolved adaptive runs");
    }
}
