using Aetheris.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public sealed partial class PeriodicOutline
{
    private sealed record MetricGap(string Mode,string Name,GapSkin Skin,
        PeriodicOutline Insert,PeriodicOutline Opening,double Error);
    private readonly MetricGap? metric;
    public string GapMode => metric?.Mode ?? "Projected";
    public string? GapOn => metric?.Name;
    public double MaximumGapFitErrorMm => metric?.Error ?? 0;

    private PeriodicOutline(PeriodicOutline source,double gap,MetricGap pair)
        => (Spans,knots,GapMm,metric)=(source.Spans,source.knots,gap,pair);

    private PeriodicOutline(Cubic[] fitted)
    {
        Spans=fitted;
        knots=[0,..fitted.Select(c=>c.End)];
    }

    // Both measured modes put the insert half a gap along the geodesic.
    // Advance that same ray another gauge to define the inside of a return.
    internal PeriodicOutline Inset(double gauge,string plane,BSplineSurfaceWithKnots local)
    {
        if (metric==null && GapMm>0)
            throw new ArgumentException("Choose a measured gap with gapOn before adding a return to a gapped rim.");
        return new PeriodicOutline(Spans.ToArray()).WithMetricGap("SurfaceDistance",GapMm+2*gauge,
            GapOn ?? "Panel",plane,metric?.Skin.Support ?? local).Rim(true);
    }

    // A sphere centred on the bend spine touches the opening at gap + outer radius.
    // The centre is also on the inward normal offset of the trimmed skin. Solve
    // for the skin contact point before clipping, so both halves use one locus.
    internal PeriodicOutline BendContact(double radius,string plane,BSplineSurfaceWithKnots local,bool same)
    {
        if (GapMm==0) return Inset(radius,plane,local);
        if (metric is not { Mode:"PhysicalClearance" } pair)
            throw new ArgumentException("Choose PhysicalClearance and gapOn to hold a gapped rim through a bend.");
        var skin=pair.Skin;
        double offset=same ? -radius : radius;
        double width=GapMm+radius;
        Pair Contacts(double t)
        {
            var (q,d)=pair.Opening.At(t);
            var p=skin.Contact(pair.Insert.At(t).P,q,d,width,offset);
            return new(p,q);
        }
        var result=FitRims(skin,Contacts).Insert;
        CheckClearance(skin,result,pair.Opening,width,offset);
        return result;
    }

    // Average nearby rim tangents in world space, across clip boundaries.
    // A compact radial weight avoids tying the lip direction to UV speed.
    internal sealed record HemGuide(Func<Point3D,Vector3D> Direction,Action<Point3D> CheckInside);

    internal HemGuide LipGuide(PeriodicOutline contact,string plane,BSplineSurfaceWithKnots local,double leg,
        bool same,double gauge)
    {
        var skin=metric?.Skin ?? new GapSkin(plane,local);
        var chords=new List<(Point3D Mid,Vector3D Delta)>();
        Point3D Point(double t)=>skin.At(contact.At(t).P).Point;
        void Divide(double a,double b,Point3D p,Point3D q,int level)
        {
            var d=q-p;
            var mid=Point((a+b)*.5);
            if (d.Length>Math.Max(.5,leg/2) || (mid-(p+d*.5)).Length>.02)
            {
                if (level>=20 || chords.Count>=32768)
                    throw new ArgumentException("Hem guide sampling budget exceeded. Simplify the rim.");
                Divide(a,(a+b)*.5,p,mid,level+1);
                Divide((a+b)*.5,b,mid,q,level+1);
            }
            else chords.Add((p+d*.5,d));
        }
        foreach(var c in contact.Spans) Divide(c.Start,c.End,Point(c.Start),Point(c.End),0);
        double width=4*leg;
        var ordered=chords.OrderBy(c=>c.Mid.X).ToArray();
        var xs=ordered.Select(c=>c.Mid.X).ToArray();
        Vector3D Direction(Point3D p)
        {
            int first=Array.BinarySearch(xs,p.X-width);
            Vector3D direction=default;
            for(int i=first<0 ? ~first : first;i<xs.Length && xs[i]<p.X+width;i++)
            {
                var (mid,d)=ordered[i];
                var diff=mid-p;
                var w=1-diff.Dot(diff)/(width*width);
                if(w>0) direction+=d*(w*w*w);
            }
            return direction;
        }

        void CheckInside(Point3D p)
        {
            var (x,y)=HeightSurface.Project(plane,p);
            var j=skin.At(new(x,y,0));
            if (!j.Du.Cross(j.Dv).TryNormalize(out var n) ||
                (j.Point-p).Dot(n)*(same ? 1 : -1)<=gauge+.01)
                throw new ArgumentException("The open hem approaches the inside skin. Shorten hemLength or increase returnDepth.");
        }
        return new(Direction,CheckInside);
    }

    internal void CheckSupport(Vector3D p,Point3D actual)
    {
        if (metric!=null && (metric.Skin.At(p).Point-actual).Length>1e-5)
            throw new ArgumentException($"The trimmed panel leaves gapOn '{metric.Name}'. Use matching subpatches of that skin.");
    }

    // Work in the two sketch coordinates in mm. The graph contract makes
    // these affine in UV, and is checked on the entire control net.
    private sealed class GapSkin
    {
        private readonly double x,y,w,h;
        private readonly CubicSurfaceJets jets;
        internal BSplineSurfaceWithKnots Support { get; }
        internal GapSkin(string plane,BSplineSurfaceWithKnots net)
        {
            Support=net;
            (x,y,w,h)=ProjectedTrim.Graph(net,plane);
            if (net.KnotMultiplicitiesU.Skip(1).SkipLast(1).Any(m=>m>net.DegreeU-2)
                || net.KnotMultiplicitiesV.Skip(1).SkipLast(1).Any(m=>m>net.DegreeV-2))
                throw new ArgumentException("Choose a C2 gapOn skin. Split or smooth the internal creases.");
            jets=new(net);
        }

        internal PatchJet2 At(Vector3D p)
        {
            double u=(p.X-x)/w,v=(p.Y-y)/h;
            if (!(u>=0 && u<=1 && v>=0 && v<=1))
                throw new ArgumentException("Gap leaves the reference skin. Extend gapOn to cover both rims or reduce the gap.");
            return jets.Evaluate(u,v);
        }

        internal Vector3D Lift(PatchJet2 j,Vector3D a)=>j.Du*(a.X/w)+j.Dv*(a.Y/h);

        internal Point3D Centre(Vector3D p,double offset)
        {
            var j=At(p);
            if (!j.Du.Cross(j.Dv).TryNormalize(out var n))
                throw new ArgumentException("Singular bend support.");
            return j.Point+n*offset;
        }

        internal Vector3D Contact(Vector3D p,Vector3D q,Vector3D tangent,double width,double offset)
        {
            var edge=At(q);
            var axis=Lift(edge,tangent);
            axis*=1/axis.Length;
            var initial=At(p).Point-edge.Point;
            for(int i=0;i<10;i++)
            {
                var delta=Centre(p,offset)-edge.Point;
                double f=(delta.Dot(delta)-width*width)*.5,g=delta.Dot(axis);
                if (Math.Abs(f)<1e-9*width && Math.Abs(g)<1e-9 && delta.Dot(initial)>0) return p;
                var j=At(p);
                var cross=j.Du.Cross(j.Dv);
                var n=cross*(1/cross.Length);
                Vector3D D(Vector3D v,Vector3D dc)=>v+(dc-n*n.Dot(dc))*(offset/cross.Length);
                var u=D(j.Du,j.Duu.Cross(j.Dv)+j.Du.Cross(j.Duv))*(1/w);
                var v=D(j.Dv,j.Duv.Cross(j.Dv)+j.Du.Cross(j.Dvv))*(1/h);
                double a=delta.Dot(u),b=delta.Dot(v),c=axis.Dot(u),d=axis.Dot(v);
                double det=a*d-b*c;
                if (Math.Abs(det)<1e-10) break;
                p+=new Vector3D(b*g-d*f,c*f-a*g,0)*(1/det);
            }
            throw new ArgumentException("Cannot place a bend at this clearance. Reduce bendRadius or ease the corner.");
        }

        // A geodesic's world acceleration is normal. Set both tangent
        // components to zero and solve for the two chart accelerations.
        private Vector3D Acceleration(Vector3D p,Vector3D velocity)
        {
            var j=At(p);
            double u=velocity.X/w,v=velocity.Y/h;
            var bend=j.Duu*(u*u)+j.Duv*(2*u*v)+j.Dvv*(v*v);
            var a=j.Du*(1/w); var b=j.Dv*(1/h);
            var n=a.Cross(b);
            return new Vector3D(-bend.Dot(b.Cross(n)),-bend.Dot(n.Cross(a)),0)*(1/n.Dot(n));
        }

        private readonly record struct Ray(Vector3D P,Vector3D V);
        private Ray Advance(Ray ray,double step)
        {
            var (p,v)=ray;
            double half=step*.5;
            var a=Acceleration(p,v);
            var b=Acceleration(p+v*half,v+a*half);
            var c=Acceleration(p+(v+a*half)*half,v+b*half);
            var d=Acceleration(p+(v+b*half)*step,v+c*step);
            return new(p+v*step+(a+b+c)*(step*step/6),v+(a+2*b+2*c+d)*(step/6));
        }

        private Ray Travel(Ray start,double length)
        {
            var coarse=Advance(start,length);
            for(int n=2;n<=128;n*=2)
            {
                var fine=start;
                for(int i=0;i<n;i++) fine=Advance(fine,length/n);
                var jet=At(fine.P);
                if ((jet.Point-At(coarse.P).Point).Length<1e-7 &&
                    Lift(jet,fine.V-coarse.V).Length<1e-7 && Math.Abs(Lift(jet,fine.V).Length-1)<1e-7)
                    return fine;
                coarse=fine;
            }
            throw new ArgumentException("The cross-gap geodesic did not converge. Reduce the gap or ease the skin curvature.");
        }

        internal Pair Offset(Vector3D p,Vector3D tangent,double signedHalf,bool physical)
        {
            var j=At(p);
            var t=Lift(j,tangent);
            var normal=new Vector3D(-t.Dot(j.Dv)/h,t.Dot(j.Du)/w,0);
            normal*=1/Lift(j,normal).Length;
            var inside=Travel(new(p,normal),signedHalf);
            var outside=Travel(new(p,normal),-signedHalf);
            if (!physical) return new(inside.P,outside.P);

            // Keep the insert at half-width along the skin. Find the outer
            // envelope of spheres centred on it. By the first variation of
            // arc length the arriving ray is perpendicular to the insert rim.
            var end=At(inside.P);
            var axis=end.Du.Cross(end.Dv).Cross(Lift(end,inside.V));
            axis*=1/axis.Length;
            var q=outside.P;
            for(int i=0;i<10;i++)
            {
                var s=At(q);
                var delta=s.Point-end.Point;
                double f=(delta.Dot(delta)-4*signedHalf*signedHalf)*.5,g=delta.Dot(axis);
                if (Math.Abs(f)<1e-9*Math.Abs(signedHalf) && Math.Abs(g)<1e-9 &&
                    delta.Dot(Lift(end,inside.V))*signedHalf<0) return new(inside.P,q);
                double a=delta.Dot(s.Du)/w,b=delta.Dot(s.Dv)/h,c=axis.Dot(s.Du)/w,d=axis.Dot(s.Dv)/h;
                double det=a*d-b*c;
                if (Math.Abs(det)<1e-10) break;
                q+=new Vector3D(b*g-d*f,c*f-a*g,0)*(1/det);
            }
            throw new ArgumentException("No regular facing rim at that physical clearance. Reduce the gap or soften the skin.");
        }
    }

    // A solution of the local envelope equations may have a closer point
    // on a remote return. Check both directions against spatial chords.
    private static void CheckClearance(GapSkin skin,PeriodicOutline insert,PeriodicOutline opening,double width,double offset=0)
    {
        const double tolerance=.0005;
        List<Point3D> Sample(PeriodicOutline rim)
        {
            var points=new List<Point3D>();
            Point3D World(double t)=>offset!=0 && rim==insert
                ? skin.Centre(rim.At(t).P,offset) : skin.At(rim.At(t).P).Point;
            void Split(double a,Point3D p,double b,Point3D q,int depth)
            {
                if (depth>20 || points.Count>32768)
                    throw new ArgumentException("Clearance sampling budget exceeded. Simplify the rim.");
                double m=(a+b)*.5;
                var r=World(m);
                if (depth>=2 && (r-(p+(q-p)*.5)).Length<tolerance*.4)
                {
                    points.Add(p);
                    return;
                }
                Split(a,p,m,r,depth+1);
                Split(m,r,b,q,depth+1);
            }
            foreach(var c in rim.Spans) Split(c.Start,World(c.Start),c.End,World(c.End),0);
            points.Add(points[0]);
            return points;
        }
        void Check(List<Point3D> probes,List<Point3D> rim)
        {
            var segments=rim.Zip(rim.Skip(1),(a,b)=>(A:a,B:b,Min:Math.Min(a.X,b.X),Max:Math.Max(a.X,b.X)))
                .OrderBy(e=>e.Min).ToArray();
            double window=width+tolerance;
            int first=0;
            foreach(var p in probes.OrderBy(p=>p.X))
            {
                while(first<segments.Length && segments[first].Max<p.X-window) first++;
                double best=double.PositiveInfinity;
                for(int i=first;i<segments.Length && segments[i].Min<=p.X+window;i++)
                {
                    var (a,b,_,max)=segments[i];
                    if (max<p.X-window || Math.Min(a.Y,b.Y)>p.Y+window || Math.Max(a.Y,b.Y)<p.Y-window ||
                        Math.Min(a.Z,b.Z)>p.Z+window || Math.Max(a.Z,b.Z)<p.Z-window) continue;
                    var d=b-a;
                    double t=Math.Clamp((p-a).Dot(d)/d.Dot(d),0,1);
                    best=Math.Min(best,(p-(a+d*t)).Length);
                }
                if (!(Math.Abs(best-width)<=tolerance))
                    throw new ArgumentException("Facing rims lose physical clearance. Reduce the gap or separate nearby returns.");
            }
        }
        var a=Sample(insert);
        var b=Sample(opening);
        Check(a,b);
        Check(b,a);
    }

    private readonly record struct Pair(Vector3D Insert,Vector3D Opening);

    public PeriodicOutline WithMetricGap(string mode,double width,string name,string plane,BSplineSurfaceWithKnots net)
    {
        if (mode is not ("PhysicalClearance" or "SurfaceDistance") || !(width>0 && double.IsFinite(width)) || GapMm!=0)
            throw new ArgumentException("Supply a positive physical or surface gap on a centre spline.");
        var skin=new GapSkin(plane,net);
        double half=Math.Sign(Spans.Sum(s=>s.A.Cross(s.D).Z))*width*.5;
        if (half==0) throw new ArgumentException("The outline must have a consistent inside.");
        Pair Rims(double t)
        {
            var (p,d)=At(t);
            return skin.Offset(p,d,half,mode=="PhysicalClearance");
        }
        var (insert,opening,peak)=FitRims(skin,Rims);
        if (mode=="PhysicalClearance") CheckClearance(skin,insert,opening,width);
        return new(this,width,new(mode,name,skin,insert,opening,peak));
    }

    private (PeriodicOutline Insert,PeriodicOutline Opening,double Peak) FitRims(GapSkin skin,Func<double,Pair> Rims)
    {
        // Fit both projected offsets on common stations. The resulting cubics
        // have analytic extrema, so the ordinary mask and seam clipper apply.
        var inner=new List<Cubic>();
        var outer=new List<Cubic>();
        double peak=0;
        var step=Math.Min(.001,Spans.Min(c=>c.End-c.Start)*.001);
        Pair Derivative(double t)
        {
            var a=Rims(t<step ? t-step+LengthParameter : t-step);
            var b=Rims(t+step>LengthParameter ? t+step-LengthParameter : t+step);
            var d=new Pair((b.Insert-a.Insert)*(.5/step),(b.Opening-a.Opening)*(.5/step));
            var tangent=At(t).D;
            if (!(d.Insert.Dot(tangent)>0 && d.Opening.Dot(tangent)>0))
                throw new ArgumentException("A gap rim folds back. Reduce the gap or soften the corner.");
            return d;
        }
        void Fit(double a,double b,Pair p,Pair q,Pair da,Pair db,int depth)
        {
            if (depth>18 || inner.Count>=1024)
                throw new ArgumentException("Gap fit exceeds its budget. Reduce the gap or smooth the outline.");
            double k=(b-a)/3;
            Cubic ci=new(a,b,p.Insert,p.Insert+da.Insert*k,q.Insert-db.Insert*k,q.Insert);
            Cubic co=new(a,b,p.Opening,p.Opening+da.Opening*k,q.Opening-db.Opening*k,q.Opening);
            double error=0;
            for(int i=1;i<8;i++)
            {
                double t=i/8d,r=1-t;
                var actual=Rims(a+(b-a)*t);
                double Miss(Cubic c,Vector3D target)
                {
                    var predicted=c.A*(r*r*r)+c.B*(3*r*r*t)+c.C*(3*r*t*t)+c.D*(t*t*t);
                    return (skin.At(predicted).Point-skin.At(target).Point).Length;
                }
                error=Math.Max(error,Math.Max(Miss(ci,actual.Insert),Miss(co,actual.Opening)));
                if (error>2e-5)
                {
                    var mid=(a+b)*.5;
                    var m=Rims(mid);
                    var dm=Derivative(mid);
                    Fit(a,mid,p,m,da,dm,depth+1);
                    Fit(mid,b,m,q,dm,db,depth+1);
                    return;
                }
            }
            peak=Math.Max(peak,error);
            inner.Add(ci);
            outer.Add(co);
        }
        var start=Rims(0);
        var initial=Derivative(0);
        var point=start;
        var slope=initial;
        foreach(var span in Spans)
        {
            var next=span.End==LengthParameter ? start : Rims(span.End);
            var d=span.End==LengthParameter ? initial : Derivative(span.End);
            Fit(span.Start,span.End,point,next,slope,d,0);
            point=next;
            slope=d;
        }
        return (new(inner.ToArray()),new(outer.ToArray()),peak);
    }
}
