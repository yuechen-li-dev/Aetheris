using System.Diagnostics;
using System.Text.Json;

internal static partial class Perforated
{
    const string SectionFolder="artifacts/local/section";

    // Order whole columns of the extrusion together. Scalar AMD on these
    // multi-layer bricks can create a very large front. Only the permutation
    // changes. The full 3D system and all material couplings stay intact.
    static int[] ColumnOrder(List<Point> points,List<Brick> bricks)
    {
        var groups=Enumerable.Range(0,points.Count).GroupBy(i=>
            (Math.Round(points[i].X,12),Math.Round(points[i].Y,12))).Select(g=>g.ToArray()).ToArray();
        var column=new int[points.Count];
        for(int i=0;i<groups.Length;i++)
            foreach(int node in groups[i]) column[node]=i;
        var graph=new Aetheris.Sparse.SparseBuilder(groups.Length,groups.Length);
        foreach(var b in bricks)
        for(int a=0;a<9;a++)
        for(int c=0;c<9;c++) graph.Add(column[b.Nodes[a]],column[b.Nodes[c]],1);
        var mat=graph.Freeze();
        var cs=new CSparse.Double.SparseMatrix(groups.Length,groups.Length,mat.Values.ToArray(),
            mat.ColumnIndices.ToArray(),mat.RowOffsets.ToArray());
        var order=CSparse.Ordering.AMD.Generate(cs,CSparse.ColumnOrdering.MinimumDegreeAtPlusA);
        return order.Take(groups.Length).SelectMany(i=>groups[i]).SelectMany(i=>new[]{3*i,3*i+1,3*i+2}).ToArray();
    }

    internal static void SectionStudy(string[] args)
    {
        Directory.CreateDirectory(SectionFolder);
        foreach(double gap in args.Contains("--intermediate")?new[]{1d,2,4,6}:new[]{.5,10d})
        {
            Compile(true,true,W/2-Radius-gap/1000);
            void Capture(int n,int nz,bool half=true)
            {
                var rim=new RimRun(gap,half,true) {
                    Sections=Enumerable.Range(0,Samples).Select(_=>new double[3*nz]).ToArray()
                };
                long start=Stopwatch.GetTimestamp();
                var v=Solid(n,nz,true,rim);
                double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                string tag=$"{gap}-{n}x{nz}{(half?"h":"f")}";
                if(!(v.Residual<1e-5 && v.Balance<1e-5 && v.Moment<1e-5 &&
                    v.Energy<1e-5 && v.Area<1e-5 && v.Tip>0))
                    throw new Exception($"Rejected {tag} {v}");
                double error=0;
                for(int i=0;i<Samples;i++)
                {
                    var seq=rim.Sections[i];
                    // Reintegrate the captured polynomial by Simpson, independently
                    // of the Gauss moment used in the fitted reference.
                    double integral=0;
                    for(int k=0;k<nz;k++)
                    for(int j=0;j<3;j++)
                    {
                        double t=(k+.5*j)/nz;
                        double z=half?t:2*t-1;
                        integral+=seq[3*k+j]*z*(j==1?4:1)/(2*nz);
                    }
                    error=Math.Max(error,Math.Abs(integral-rim.Bending[i]));
                    if(seq[^1]!=rim.Top[i].Hoop || !(error<1e-9))
                        throw new Exception($"Thickness recovery {tag} sample {i}, error {error}");
                }
                double peak=rim.Top.Max(t=>Math.Abs(t.Hoop)), bending=rim.Bending.Max(Math.Abs);
                Console.WriteLine($"{tag} {v.Count} {ms:F1} ms top {peak:F6} bending {bending:F6} moment check {error:E2}");
                File.WriteAllText($"{SectionFolder}/{tag}.json",JsonSerializer.Serialize(new {
                    gap,n,nz,half,ms,v.Count,v.Tip,v.Balance,v.Residual,v.Energy,v.Area,v.Moment,
                    error,rim.Bending,rim.Sections
                }));
            }
            if(args.Contains("--fine") || args.Contains("--intermediate")) { Capture(32,3); continue; }
            if(gap==.5) { Capture(12,2); Capture(12,4,false); }
            Capture(24,1);
            Capture(24,2);
            Capture(24,3);
            Capture(24,4);
            Capture(32,2);
        }
    }
}
