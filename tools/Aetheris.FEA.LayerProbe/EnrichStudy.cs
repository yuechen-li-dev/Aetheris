using System.Diagnostics;
using System.Text.Json;

internal static partial class Perforated
{
    // Independently integrate the actual reported stress at each ray. Five
    // Gauss points integrate both the force and first moment through P7.
    static double CheckSection(double[] baseStress,double[][] modes,double[] surface)
    {
        ReadOnlySpan<(double T,double W)> rule=[
            (-.906179845938664,.236926885056189),(-.538469310105683,.478628670499366),
            (0,.568888888888889),(.538469310105683,.478628670499366),(.906179845938664,.236926885056189)];
        double worst=0;
        for(int i=0;i<Samples;i++)
        {
            double force=0,moment=0;
            foreach(var (t,w) in rule)
            {
                double prev=1,current=t,sigma=t*baseStress[i];
                for(int k=2;k<=2*modes.Length+1;k++)
                {
                    (prev,current)=(current,((2*k-1)*t*current-(k-1)*prev)/k);
                    if(k%2==1) sigma+=current*modes[(k-3)/2][i];
                }
                force+=.5*w*sigma;
                moment+=1.5*w*sigma*t;
            }
            worst=Math.Max(worst,Math.Max(Math.Abs(force),Math.Abs(moment-baseStress[i])));
        }
        if(!(worst<1e-10 && surface.All(double.IsFinite))) throw new Exception($"Lost section resultants {worst}");
        return worst;
    }

    public static void EnrichStudy(string[] args)
    {
        bool quick=args.Contains("--quick");
        string folder="artifacts/local/enrichment"+(quick?"/quick":"");
        Directory.CreateDirectory(folder);
        LocalMesh.Patch();
        foreach(int order in new[]{3,5,7}) new LocalMesh.Warpage(order).BendingPatch();
        // Warm both PCG paths before measuring fixed-budget solves.
        _=new LocalMesh(0,0).Solve(new RimRun(10),new Sampling(Scheme.Packed),new LocalMesh.Warpage(3));
        foreach(double gap in new[]{.5,10d,1,2,4,6})
        {
            if(quick && gap!=.5 && gap!=10) continue;
            Compile(true,true,W/2-Radius-gap/1000);
            foreach(var (px,py) in new[]{(0d,0d),(.5,.5),(.25,.375)})
            {
                if(quick && px!=0) continue;
                foreach(int depth in new[]{3,4})
                foreach(int order in new[]{3,5,7})
                {
                    long start=Stopwatch.GetTimestamp();
                    var mesh=new LocalMesh(px,py);
                    var rim=new RimRun(gap);
                    for(int j=0;j<depth;j++)
                        if(mesh.Split(mesh.RimOwners(rim).ToHashSet())==0) throw new Exception("Failed rim refinement");
                    var warp=new LocalMesh.Warpage(order);
                    var (v,_,_,_)=mesh.Solve(rim,new Sampling(Scheme.Packed),warp);
                    var y=rim.Top.Select(t=>t.Hoop).ToArray();
                    var surface=y.Select((a,i)=>a+warp.Hoop.Sum(m=>m[i])).ToArray();
                    double sectionError=CheckSection(y,warp.Hoop,surface);
                    double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds-warp.CheckMs;
                    var check=Direct(v.A,v.Rhs);
                    var direct=new RimRun(gap);
                    rim.CheckPlate!(check.X,direct);
                    double difference=rim.Top.Zip(direct.Top,(a,b)=>Math.Abs(a.Hoop-b.Hoop)).Max()/v.Stress;
                    if(!(v.Residual<=1e-8 && v.Moment<1e-5 && v.Balance<1e-5 && v.Energy<1e-5 && v.Area<1e-9 &&
                        check.Residual<=1e-7 && difference<1e-5 && v.Tip>0))
                        throw new Exception($"Bad plate {v} {difference}");
                    string id=$"{gap}-{px}-{depth}-{order}";
                    Console.WriteLine($"{id} {v.A.RowCount} {warp.Dof} {ms:F1} {warp.Ms:F1} {warp.Iterations} {y.Max(Math.Abs):F4} -> {surface.Max(Math.Abs):F4}");
                    File.WriteAllText($"{folder}/{id}.json",JsonSerializer.Serialize(new {
                        gap,px,py,depth,order,ms,plateDof=v.A.RowCount,plateResidual=v.Residual,v.Tip,
                        v.Moment,v.Balance,v.Energy,v.Area,difference,sectionError,warp.Dof,extraMs=warp.Ms,
                        warp.Iterations,warp.Residual,warp.DirectError,y,warp.Hoop,surface}));
                }
            }
        }
    }
}
