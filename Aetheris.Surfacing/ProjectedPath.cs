using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public readonly record struct OutlineVertex(double X,double Y);

public sealed partial class ProjectedTrim
{
    private readonly record struct Segment(OutlineVertex A, OutlineVertex B, string Name, double From=0, double To=0);

    private const double eps=1e-7; // mm
    private static double Distance(OutlineVertex p,OutlineVertex q)=>double.Hypot(p.X-q.X,p.Y-q.Y);
    private static double Cross(OutlineVertex p,OutlineVertex q,OutlineVertex r)=>(q.X-p.X)*(r.Y-p.Y)-(q.Y-p.Y)*(r.X-p.X);

    internal static double ValidatePolygon(OutlineVertex[] a)
    {
        if (a.Length is < 3 or > 4096 || a.Any(p=>!double.IsFinite(p.X+p.Y)))
            throw new ArgumentException("Use 3 to 4096 finite vertices for a closed outline.");
        int Next(int i)=>(i+1)%a.Length;
        static bool Touches(OutlineVertex p,OutlineVertex q,OutlineVertex r) =>
            Math.Abs(Cross(p,q,r))<=eps*Distance(p,q) &&
            r.X>=Math.Min(p.X,q.X)-eps && r.X<=Math.Max(p.X,q.X)+eps &&
            r.Y>=Math.Min(p.Y,q.Y)-eps && r.Y<=Math.Max(p.Y,q.Y)+eps;
        double twiceArea=0;
        for(int i=0;i<a.Length;i++)
        {
            var p=a[i]; var q=a[Next(i)]; var r=a[Next(Next(i))];
            if (Distance(p,q)<=eps || Touches(p,q,r) || Touches(q,r,p))
                throw new ArgumentException("Remove duplicate vertices or backtracking outline edges. Closure is automatic.");
            twiceArea+=Cross(a[0],p,q);
            for(int j=0;j<i;j++)
            {
                if (Next(j)==i || Next(i)==j) continue;
                var c=a[j]; var d=a[Next(j)];
                if (Math.Max(c.X,d.X)+eps<Math.Min(p.X,q.X) || Math.Min(c.X,d.X)-eps>Math.Max(p.X,q.X)
                    || Math.Max(c.Y,d.Y)+eps<Math.Min(p.Y,q.Y) || Math.Min(c.Y,d.Y)-eps>Math.Max(p.Y,q.Y)) continue;
                if (Touches(p,q,c) || Touches(p,q,d) || Touches(c,d,p) || Touches(c,d,q) ||
                    Cross(p,q,c)*Cross(p,q,d)<0 && Cross(c,d,p)*Cross(c,d,q)<0)
                    throw new ArgumentException($"Outline edges {j+1} and {i+1} intersect or touch. Use a simple closed path.");
            }
        }
        if (Math.Abs(twiceArea)<eps*eps) throw new ArgumentException("The outline encloses no area.");
        return twiceArea;
    }

    // The sketch and the rectangular support contribute directed arcs to the same
    // boundary. Keep material on the left. Reuse the identical clipped vertex
    // on both arcs, including where the sketch crosses a support seam.
    internal static ProjectedTrim Clip(BSplineSurfaceWithKnots spline,string id,string plane,
        IReadOnlyList<OutlineVertex> points,bool inside,PeriodicOutline? source=null,
        BSplineSurfaceWithKnots? recessed=null,(double X,double Y,double W,double H)? chart=null)
    {
        var (x,y,w,h)=chart ?? Graph(spline,plane);
        if (source?.GapOn!=null && recessed!=null)
            throw new ArgumentException("A recessed insert changes the measured gap. Use a projected gap or a flush insert.");
        var path=source?.Rim(inside);
        var a=path==null ? points.ToArray() : Witness(path);
        var twiceArea=ValidatePolygon(a);
        if(source!=null && source.GapMm>0)
        {
            // A remote neck can close before the curvature limit is reached.
            ValidatePolygon(Witness(source));
            ValidatePolygon(Witness(source.Rim(!inside)));
        }
        var Retained=path==null ? PolygonMask(a,inside,x,y,w,h) : SplineMask(path,inside,x,y,w,h);
        int Next(int i)=>(i+1)%a.Length;
        OutlineVertex[] corners=[new(0,0),new(1,0),new(1,1),new(0,1)];
        string[] names=["South","East","North","West"];
        var sides=corners.Select((p,i)=>new List<OutlineVertex>{p,corners[(i+1)%4]}).ToArray();
        var parts=new List<Segment>();
        var support=recessed ?? spline;
        var breaks=new SortedSet<double>();
        if(path!=null)
            ClipSpline(path,support,x,y,w,h,inside==(twiceArea>0),sides,parts,breaks);
        else
        for(int i=0;i<a.Length;i++)
        {
            var p=a[i]; var q=a[Next(i)];
            double lo=0,hi=1;
            bool Limit(double from,double delta,double length)
            {
                if (delta==0) return from>=0 && from<=length;
                var t=-from/delta; var r=(length-from)/delta;
                lo=Math.Max(lo,Math.Min(t,r)); hi=Math.Min(hi,Math.Max(t,r));
                return lo<=hi;
            }
            if (!Limit(p.X-x,q.X-p.X,w) || !Limit(p.Y-y,q.Y-p.Y,h)) continue;
            OutlineVertex ClipPoint(double t)
            {
                // Consecutive segments must use the identical dictionary key at
                // a shared vertex. Reconstructing q as p + (q - p) can lose a bit.
                double u=t==1 ? (q.X-x)/w : (p.X-x+t*(q.X-p.X))/w;
                double v=t==1 ? (q.Y-y)/h : (p.Y-y+t*(q.Y-p.Y))/h;
                var column=u*w<=eps || (1-u)*w<=eps;
                var row=v*h<=eps || (1-v)*h<=eps;
                if (!column && !row) return new(u,v);
                if (column && row || t==0 || t==1)
                    throw new ArgumentException($"Move outline vertex or support seam near edge {i+1}. Avoid tangencies and panel corners.");
                var b=new OutlineVertex(column ? Math.Round(u) : u,row ? Math.Round(v) : v);
                sides[column ? (b.X==1 ? 1 : 3) : (b.Y==1 ? 2 : 0)].Add(b);
                return b;
            }
            var start=ClipPoint(lo); var end=ClipPoint(hi);
            if ((twiceArea>0)!=inside) (start,end)=(end,start);
            parts.Add(new(start,end,$"Trim{i+1}"));
        }
        if (parts.Count==0) throw new ArgumentException("No outline crosses this surface. Choose a panel containing part of the cut.");
        var split=new List<string>();
        for(int i=0;i<4;i++)
        {
            var side=sides[i].OrderBy(p=>Distance(p,corners[i])).ToArray();
            if (side.Length>2) split.Add(names[i]);
            for(int j=1;j<side.Length;j++)
            {
                var p=side[j-1]; var q=side[j];
                if (Retained((p.X+q.X)/2,(p.Y+q.Y)/2))
                    parts.Add(new(p,q,side.Length==2 ? names[i] : names[i]+j));
            }
        }
        var jets=new CubicSurfaceJets(support);
        var fit=new EdgeFit(jets);
        SheetSegment Build(Segment e)
        {
            if (path!=null && e.From!=e.To)
            {
                var dt=e.To-e.From;
                Sample Lift(double t)
                {
                    var (p,d)=path.At(e.From+t*dt);
                    double u=Math.Clamp((p.X-x)/w,0,1),v=Math.Clamp((p.Y-y)/h,0,1);
                    var jet=jets.Evaluate(u,v);
                    source!.CheckSupport(p,jet.Point);
                    double a=d.X*dt/w,b=d.Y*dt/h;
                    return new(new(u,v,0),new(a,b,0),jet.Point,jet.Du*a+jet.Dv*b);
                }
                var stations=new SortedSet<double>{0,1};
                foreach(var k in breaks)
                {
                    double t=(k-e.From)/dt;
                    if(t>1e-9 && t<1-1e-9) stations.Add(t);
                }
                return fit.Fit(e.Name,Lift,stations);
            }
            var du=e.B.X-e.A.X; var dv=e.B.Y-e.A.Y;
            if (double.Hypot(du*w,dv*h)<=eps) throw new ArgumentException("A clipped edge is too short. Move the seam away from the outline corner.");
            Sample At(double t)
            {
                double u=Math.Clamp(e.A.X+du*t,0,1),v=Math.Clamp(e.A.Y+dv*t,0,1);
                var jet=jets.Evaluate(u,v);
                return new(new(u,v,0),new(du,dv,0),jet.Point,jet.Du*du+jet.Dv*dv);
            }
            var cuts=new SortedSet<double>{0,1};
            void Breaks(IReadOnlyList<double> values,double from,double step)
            {
                if (step==0) return;
                foreach (var k in values)
                {
                    var t=(k-from)/step;
                    if (t>1e-10 && t<1-1e-10) cuts.Add(t);
                }
            }
            Breaks(spline.KnotValuesU,e.A.X,du);
            Breaks(spline.KnotValuesV,e.A.Y,dv);
            return fit.Fit(e.Name,At,cuts);
        }
        var pending=new Dictionary<OutlineVertex,Segment>();
        foreach(var e in parts)
            if (!pending.TryAdd(e.A,e)) throw new ArgumentException("Ambiguous boundary junction. Move the cut away from a tangency.");
        var loops=new List<(double Area,List<SheetSegment> Edges)>();
        foreach(var seed in parts)
        {
            if (!pending.ContainsKey(seed.A)) continue;
            var loop=new List<SheetSegment>();
            var current=seed.A;
            double area=0;
            do
            {
                if (!pending.Remove(current,out var e)) throw new ArgumentException("The projected boundary did not close.");
                if (path!=null && e.From!=e.To)
                {
                    var previous=e.A;
                    for(int i=1;i<=32;i++)
                    {
                        var point=path.At(e.From+(e.To-e.From)*i/32).P;
                        var sample=new OutlineVertex((point.X-x)/w,(point.Y-y)/h);
                        area+=Cross(seed.A,previous,sample);
                        previous=sample;
                    }
                }
                else area+=Cross(seed.A,e.A,e.B);
                loop.Add(Build(e));
                current=e.B;
            } while (current!=seed.A);
            loops.Add((area,loop));
        }
        if (loops.Count(l=>l.Area>0)!=1 || loops.Count>2)
            throw new ArgumentException("The cut leaves disconnected areas. Divide the support or change the retained side.");
        var ordered=loops.OrderByDescending(l=>l.Area).ToArray();
        var edges=ordered.SelectMany(l=>l.Edges).ToArray();
        int spans=edges.Where(e=>e.Name.StartsWith("Trim",StringComparison.Ordinal)).Sum(e=>e.Curve.KnotValues.Count-1);
        return new(new(id,plane,split.Count==0 ? "Interior" : string.Join("+",split),spans,0,0,0,0,0,1,
            fit.Projection,fit.Lift) { OutlineKind=path==null ? "Polyline" : "PeriodicCubic", GapMm=source?.GapMm ?? 0,
                GapMode=source?.GapMode ?? "Projected", GapOn=source?.GapOn, MaximumGapFitErrorMm=source?.MaximumGapFitErrorMm ?? 0, RetainedSide=inside ? "Inside" : "Outside",
                WireCount=ordered.Length },edges) { OuterCount=ordered.Length==2 ? ordered[0].Edges.Count : 0, Mask=Retained, SourceOutline=source };
    }

    internal static Func<double,double,bool> PolygonMask(OutlineVertex[] a,bool inside,double x,double y,double w,double h)
    {
        int Next(int i)=>(i+1)%a.Length;
        // Index crossing candidates once. The review raster asks this same
        // winding question hundreds of thousands of times.
        int Row(double yy)=>Math.Clamp((int)((yy-y)*256/h),0,255);
        var rows=Enumerable.Range(0,256).Select(_=>new List<int>()).ToArray();
        for(int i=0;i<a.Length;i++)
        {
            var low=Row(a[i].Y); var high=Row(a[Next(i)].Y);
            for(int j=Math.Min(low,high);j<=Math.Max(low,high);j++) rows[j].Add(i);
        }
        return (u,v)=>
        {
            double px=x+u*w,py=y+v*h;
            bool hit=false;
            foreach(var i in rows[Row(py)])
            {
                var p=a[i]; var q=a[Next(i)];
                if ((p.Y>py)!=(q.Y>py) && px<p.X+(py-p.Y)*(q.X-p.X)/(q.Y-p.Y)) hit=!hit;
            }
            return inside==hit;
        };
    }

}
