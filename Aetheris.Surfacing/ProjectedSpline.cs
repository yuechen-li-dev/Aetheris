using Aetheris.Kernel.Core.Geometry.Surfaces;

namespace Aetheris.Surfacing;

public sealed partial class ProjectedTrim
{
    // Bracket each ray crossing on a monotone span, including straight
    // runs. Only spans straddling both query coordinates need a root solve.
    private static Func<double,double,bool> SplineMask(PeriodicOutline path,bool inside,double x,double y,double w,double h)
    {
        var stations=path.MonotoneBreaks();
        var knots=stations.Select(s=>path.At(s).P).ToArray();
        int Row(double v)=>Math.Clamp((int)(256*v),0,255);
        var bins=Enumerable.Range(0,256).Select(_=>new List<int>()).ToArray();
        for(int i=1;i<stations.Length;i++)
        {
            var a=Row((knots[i-1].Y-y)/h); var b=Row((knots[i].Y-y)/h);
            for(int j=Math.Min(a,b);j<=Math.Max(a,b);j++) bins[j].Add(i);
        }
        return (u,v)=>
        {
            var px=x+u*w; var py=y+v*h;
            bool hit=false;
            foreach(var i in bins[Row(v)])
            {
                var a=knots[i-1]; var b=knots[i];
                if ((a.Y>py)==(b.Y>py) || px>=Math.Max(a.X,b.X)) continue;
                if (px>=Math.Min(a.X,b.X))
                {
                    double lo=stations[i-1],hi=stations[i];
                    for(int j=0;j<45;j++)
                    {
                        var mid=(lo+hi)*.5;
                        if ((path.At(mid).P.Y<py)==(a.Y<b.Y)) lo=mid;
                        else hi=mid;
                    }
                    if (px>=path.At((lo+hi)*.5).P.X) continue;
                }
                hit=!hit;
            }
            return inside==hit;
        };
    }

    // A separate polygon is used only for collision checks.
    // Neither the spatial trim nor its pcurve is interpolated from this polygon.
    private static OutlineVertex[] Witness(PeriodicOutline path)
    {
        var samples=new List<OutlineVertex>();
        OutlineVertex At(double t)
        {
            var p=path.At(t).P;
            return new(p.X,p.Y);
        }
        void Divide(double a,double b,OutlineVertex p,OutlineVertex q,int depth)
        {
            double t=(a+b)*.5;
            var m=At(t);
            var length=Distance(p,q);
            if (samples.Count>=4096 || depth>=24)
                throw new ArgumentException("Outline exceeds the review budget. Simplify the stations or ease tight corners.");
            if (depth>=2 && length>eps && Math.Abs(Cross(p,q,m))<.005*length)
            {
                samples.Add(p);
                return;
            }
            Divide(a,t,p,m,depth+1);
            Divide(t,b,m,q,depth+1);
        }
        foreach (var c in path.Spans) Divide(c.Start,c.End,At(c.Start),At(c.End),0);
        return samples.ToArray();
    }

    private static void ClipSpline(PeriodicOutline path,BSplineSurfaceWithKnots surface,
        double x,double y,double w,double h,bool forward,List<OutlineVertex>[] sides,
        List<Segment> parts,SortedSet<double> breaks)
    {
        var stops=path.MonotoneBreaks();
        var cuts=new SortedSet<double>{0,path.LengthParameter};
        var ends=new Dictionary<double,OutlineVertex>();
        OutlineVertex UV(double t)
        {
            var p=path.At(t).P;
            return new((p.X-x)/w,(p.Y-y)/h);
        }
        void Intersect(bool horizontal,IReadOnlyList<double> levels)
        {
            double Coord(double t)
            {
                var q=UV(t);
                return horizontal ? q.X : q.Y;
            }
            for(int i=1;i<stops.Length;i++)
            {
                var a=stops[i-1]; var b=stops[i];
                var p=Coord(a); var q=Coord(b);
                foreach(var k in levels)
                {
                    if (k<Math.Min(p,q)-1e-13 || k>Math.Max(p,q)+1e-13) continue;
                    double lo=a,hi=b;
                    if (Math.Abs(p-k)<1e-13) hi=lo;
                    else if (Math.Abs(q-k)<1e-13) lo=hi;
                    else for(int j=0;j<53;j++)
                    {
                        var mid=(lo+hi)*.5;
                        if ((Coord(mid)<k)==(p<q)) lo=mid;
                        else hi=mid;
                    }
                    var t=(lo+hi)*.5;
                    breaks.Add(t);
                    if (k!=0 && k!=1) continue;
                    var uv=UV(t);
                    var other=horizontal ? uv.Y : uv.X;
                    if (other<0 || other>1) continue;
                    var tangent=path.At(t).D;
                    if (other<1e-9 || other>1-1e-9 || Math.Abs(horizontal ? tangent.X : tangent.Y)<1e-7)
                        throw new ArgumentException("The spline touches a panel corner or grazes a support seam. Move the seam or a station.");
                    if (t==path.LengthParameter) t=0;
                    var point=horizontal ? new OutlineVertex(k,other) : new OutlineVertex(other,k);
                    if (!ends.TryAdd(t,point)) continue;
                    sides[horizontal ? (k==1 ? 1 : 3) : (k==1 ? 2 : 0)].Add(point);
                    cuts.Add(t);
                }
            }
        }
        foreach(var span in path.Spans) breaks.Add(span.Start);
        Intersect(true,surface.KnotValuesU);
        Intersect(false,surface.KnotValuesV);
        var intervals=cuts.ToArray();
        // Do not introduce an artificial, nearly coincident split beside a seam.
        for(int j=1;j<4;j++)
        {
            var t=j*path.LengthParameter/4;
            if(intervals.All(s=>Math.Abs(t-s)>.0001)) cuts.Add(t);
        }
        OutlineVertex End(double t) => ends.TryGetValue(t==path.LengthParameter ? 0 : t,out var point) ? point : UV(t);
        var stations=cuts.ToArray();
        for(int i=1;i<stations.Length;i++)
        {
            var a=stations[i-1]; var b=stations[i];
            var sample=UV((a+b)*.5);
            if (sample.X<=0 || sample.X>=1 || sample.Y<=0 || sample.Y>=1) continue;
            if (!forward) (a,b)=(b,a);
            if (Math.Abs(b-a)<1e-6) throw new ArgumentException("A seam nearly coincides with the spline start. Move the first station.");
            parts.Add(new(End(a),End(b),$"Trim{i}",a,b));
        }
    }
}
