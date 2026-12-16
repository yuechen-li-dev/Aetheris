using System.Diagnostics;
using System.Text.Json;

internal static partial class Perforated
{
    enum Scheme { Exact, Packed, Coverage, Sub4, Sub16 }

    sealed class Sampling(Scheme scheme)
    {
        public int Tests,Points,Fallbacks,Missed,Overfilled;
        public double FalseVoidArea,FalseFullArea;
        // Only true boundary rectangles need testing. The other cells give the
        // same occupancy at every density. Coordinates in the parent [-1,1]^2.
        internal static List<(double R,double S,double Weight)> Pixels(Cell c,int n)
        {
            var kept=new List<(double,double,double)>();
            for(int i=0;i<n;i++)
            for(int j=0;j<n;j++)
            {
                double u=(i+.5)/n,v=(j+.5)/n;
                double x=c.X+u*c.Dx,y=c.Y+v*c.Dy;
                if(x*x+y*y>Radius*Radius) kept.Add((2*u-1,2*v-1,4d/(n*n)));
            }
            return kept;
        }

        internal List<(double R,double S,double Weight)> Integrate(Cell c,List<(double R,double S,double Weight)> exact)
        {
            var rule=Select(c,exact);
            Points+=rule.Count;
            return rule;
        }
        List<(double R,double S,double Weight)> Select(Cell c,List<(double R,double S,double Weight)> exact)
        {
            if(scheme==Scheme.Exact) return exact;
            if(scheme==Scheme.Packed) return Pack(exact,0);
            int n=scheme==Scheme.Sub16?16:4;
            if(scheme==Scheme.Coverage) n=2;
            var hits=Pixels(c,n);
            Tests+=n*n;
            // Oct M12 only upgrades mixed 2x2 cells.
            if(n==2 && hits.Count is >0 and <4)
            {
                n=4;
                hits=Pixels(c,n);
                Tests+=n*n;
            }
            // Diagnose the unguarded estimate before using the analytic fallback.
            // Never discard a sliver or assign stiffness to an entire cut rectangle.
            if(hits.Count==0 || hits.Count==n*n)
            {
                double area=c.Dx*c.Dy;
                double fraction=exact.Sum(p=>p.Weight)/4;
                if(fraction>1e-10 && fraction<1-1e-10)
                {
                    if(hits.Count==0) {Missed++;FalseVoidArea+=area*fraction;}
                    else {Overfilled++;FalseFullArea+=area*(1-fraction);}
                }
                Fallbacks++;
                return Pack(exact,0);
            }
            if(scheme==Scheme.Coverage)
            {
                double g=1/Math.Sqrt(3),w=hits.Count/(double)(n*n);
                return [(-g,-g,w),(g,-g,w),(-g,g,w),(g,g,w)];
            }
            // Integrate the retained subrectangles, including within-pixel variance.
            return Pack(hits,1d/(3*n*n));
        }

        internal static List<(double R,double S,double Weight)> Pack(List<(double R,double S,double Weight)> points,double variance)
            =>PlateIntegration.Pack(points,variance);
    }

    static void SampleControls()
    {
        // Reproduce Oct's 6x6 fixture, center (2.5,2.5), radius 2.1.
        double h=Radius/2.1;
        int mixed=0;
        for(int i=0;i<6;i++)
        for(int j=0;j<6;j++)
        {
            var c=new Cell((i-2.5)*h,(j-2.5)*h,h,h);
            if(Sampling.Pixels(c,2).Count is >0 and <4) mixed++;
        }
        if(mixed!=12) throw new Exception("Oct M12 coverage mask");
        var box=new Cell(-.001,Radius-.0009,.002,.001);
        var original=OutsideCircle(box);
        var probe=new Sampling(Scheme.Coverage);
        probe.Integrate(box,original);
        if(probe.Missed!=1) throw new Exception("Lost the thin cap negative control");
        var c0=PlateElement.Section([Ply.Iso(H,E,Nu)]);
        var hits=Sampling.Pixels(new Cell(-.001,Radius-.0004,.002,.001),4);
        var sub=new List<(double R,double S,double Weight)>();
        foreach(var (r,s,w) in hits)
        foreach(int i in new[]{-1,1})
        foreach(int j in new[]{-1,1}) sub.Add((r+i/Math.Sqrt(48),s+j/Math.Sqrt(48),w/4));
        void Compare(List<(double,double,double)> a,List<(double,double,double)> b)
        {
            var first=PlateElement.Element(box.Dx,box.Dy,c0,true,a);
            var second=PlateElement.Element(box.Dx,box.Dy,c0,true,b);
            for(int i=0;i<20;i++)
            for(int j=0;j<20;j++)
                if(Math.Abs(first[i,j]-second[i,j])>1e-11*Math.Sqrt(first[i,i]*first[j,j]))
                    throw new Exception("Quadrature changed element stiffness");
        }
        Compare(original,Sampling.Pack(original,0));
        Compare(sub,Sampling.Pack(hits,1d/48));
    }

    internal static void SampleStudy()
    {
        SampleControls();
        Directory.CreateDirectory(SectionFolder);
        foreach(double gap in new double[]{.5,1,2,4,6,10})
        {
            Compile(true,true,W/2-Radius-gap/1000);
            foreach(var (px,py) in new[]{(0d,0d),(.5,.5),(.25,.375)})
            {
                var mesh=new LocalMesh(px,py);
                var runs=new List<object>();
                for(int depth=0;depth<=3;depth++)
                {
                    Tile[] owners=[];
                    Signal? baseline=null;
                    int expectedDof=0;
                    foreach(var mode in Enum.GetValues<Scheme>())
                    {
                        if(depth is 1 or 3 && mode is not (Scheme.Exact or Scheme.Packed)) continue;
                        var sample=new Sampling(mode);
                        var rim=new RimRun(gap);
                        long start=Stopwatch.GetTimestamp();
                        var (v,tiles,_,_)=mesh.Solve(rim,sample);
                        double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        var signal=Signal.From(rim);
                        if(baseline==null) {baseline=signal;expectedDof=v.A.RowCount;}
                        if(v.A.RowCount!=expectedDof) throw new Exception("Sampled rule lost supported nodes");
                        owners=tiles;
                        var check=Direct(v.A,v.Rhs);
                        var direct=new RimRun(gap);
                        rim.CheckPlate!(check.X,direct);
                        double discrepancy=rim.Top.Zip(direct.Top,(a,b)=>Math.Abs(a.Hoop-b.Hoop)).Max()/signal.Peak;
                        double drift=Change.Between(baseline,signal,gap==10).ProfilePct;
                        if(!(v.Residual<=1e-8 && v.Tip>0 && v.Balance<1e-5 && v.Moment<1e-5 && v.Energy<1e-5 &&
                            check.Residual<1e-5 && discrepancy<1e-5 && (mode is not (Scheme.Exact or Scheme.Packed)
                            || (drift<1e-4 && v.Area<1e-9))))
                            throw new Exception($"Sample failure {gap} {px} {depth} {mode} {v} {drift} {discrepancy}");
                        runs.Add(new {depth,mode=mode.ToString(),ms,dof=v.A.RowCount,v.Cuts,v.Area,v.Tip,v.Residual,
                            v.Balance,v.Moment,v.Energy,discrepancy,drift,sample.Tests,sample.Points,sample.Fallbacks,
                            sample.Missed,sample.Overfilled,sample.FalseVoidArea,sample.FalseFullArea,signal.Hoop});
                    }
                    if(depth<3 && mesh.Split(owners.ToHashSet())==0) throw new Exception("Local split limit");
                }
                File.WriteAllText($"{SectionFolder}/samples-{gap}-{px}.json",JsonSerializer.Serialize(new {gap,px,py,runs}));
                Console.WriteLine($"gap {gap} shift {px} completed {runs.Count} solves");
            }
        }
    }
}
