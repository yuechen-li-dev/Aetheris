using P = Aetheris.Surfacing.OutlineVertex;

namespace Aetheris.Surfacing;

/// <summary>Uniform cubic graph ordinates. Boehm knot insertion gives
/// local sector supports and finer grids without resampling the skin.</summary>
internal sealed record OpeningNet(double X,double Y,double W,double H,double[][] Poles)
{
    public int U=>Poles.Length-3;
    public int V=>Poles[0].Length-3;

    private static double[] Transform(double[] row,int first,int last,bool refine)
    {
        int spans=row.Length-3;
        var values=row.ToList();
        var knots=new List<double>{0,0,0};
        for(int i=0;i<=spans;i++) knots.Add(i);
        knots.AddRange([spans,spans,spans]);
        void Insert(double t)
        {
            int k=knots.FindLastIndex(x=>x<=t);
            values.Insert(k-2,values[k-3]);
            for(int i=k-2;i<=k;i++)
            {
                double a=(t-knots[i])/(knots[i+3]-knots[i]);
                values[i]=(1-a)*values[i]+a*values[i+1];
            }
            knots.Insert(k+1,t);
        }
        if (refine)
        {
            for(int i=0;i<spans;i++) Insert(i+.5);
            return values.ToArray();
        }
        if (first>0) { Insert(first); Insert(first); }
        if (last<spans) { Insert(last); Insert(last); }
        int start=first==0 ? 0 : knots.IndexOf(first)-1;
        return values.GetRange(start,last-first+3).ToArray();
    }

    private OpeningNet Window(int a,int b,int c,int d,bool refine)
    {
        static double[][] Transpose(double[][] t)=>Enumerable.Range(0,t[0].Length)
            .Select(i=>t.Select(r=>r[i]).ToArray()).ToArray();
        var columns=Transpose(Poles.Select(r=>Transform(r,c,d,refine)).ToArray());
        return new(X+a*W/U,Y+c*H/V,(b-a)*W/U,(d-c)*H/V,
            Transpose(columns.Select(r=>Transform(r,a,b,refine)).ToArray()));
    }

    public OpeningNet Refine()=>Window(0,U,0,V,true);

    public OpeningNet Restrict(P[] quad)
    {
        int Low(double t,int n)=>Math.Max(0,(int)Math.Floor(t*n)-1);
        int High(double t,int n)=>Math.Min(n,(int)Math.Ceiling(t*n)+1);
        return Window(Low((quad.Min(p=>p.X)-X)/W,U),High((quad.Max(p=>p.X)-X)/W,U),
            Low((quad.Min(p=>p.Y)-Y)/H,V),High((quad.Max(p=>p.Y)-Y)/H,V),false);
    }

    // A tensor basis function vanishes with its first two derivatives
    // at the ends of its four-span support. Reject any rectangle crossed
    // by the rim, including a concave notch between its four corners.
    public (double[][] Grid,int Free) Mask(P[] polygon,Func<double,double,bool> inside)
    {
        var grid=Poles.Select(row=>row.ToArray()).ToArray();
        int count=0;
        for(int i=3;i<U;i++)
        for(int j=3;j<V;j++)
        {
            if (!inside((i-1d)/U,(j-1d)/V)) continue;
            double left=X+(i-3)*W/U,right=X+(i+1)*W/U;
            double bottom=Y+(j-3)*H/V,top=Y+(j+1)*H/V;
            bool Crosses(P a,P b)
            {
                double lo=0,hi=1;
                bool Clip(double p,double q,double min,double max)
                {
                    if (p==q) return p>min && p<max;
                    double t=(min-p)/(q-p),s=(max-p)/(q-p);
                    lo=Math.Max(lo,Math.Min(t,s)); hi=Math.Min(hi,Math.Max(t,s));
                    return lo<hi;
                }
                return Clip(a.X,b.X,left,right) && Clip(a.Y,b.Y,bottom,top);
            }
            if (polygon.Where((p,k)=>Crosses(p,polygon[(k+1)%polygon.Length])).Any()) continue;
            grid[i][j]=double.NaN;
            count++;
        }
        return (grid,count);
    }

    public PanelConstruction Construct(string id,string plane)=>HeightSurface.Create(id,plane,X,X+W,Y,Y+H,Poles);
}
