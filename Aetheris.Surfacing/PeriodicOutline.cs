using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

/// <summary>Periodic C2 interpolant in chord-length coordinates. The positive
/// offset direction is left of the tangent, independent of the sketch plane.</summary>
public sealed partial class PeriodicOutline
{
    public readonly record struct Cubic(double Start,double End,Vector3D A,Vector3D B,Vector3D C,Vector3D D);
    public IReadOnlyList<Cubic> Spans { get; }
    public double LengthParameter => Spans[^1].End;
    public double GapMm { get; }
    private readonly double[] knots;
    private readonly double left;

    public PeriodicOutline(IReadOnlyList<OutlineVertex> points,double gapMm=0)
    {
        int n=points.Count;
        if(n is < 4 or > 256 || !(gapMm>=0 && double.IsFinite(gapMm)))
            throw new ArgumentException("Use 4 to 256 distinct spline stations and a finite non-negative gap.");
        GapMm=gapMm;
        var p=points.Select(q=>new Vector3D(q.X,q.Y,0)).ToArray();
        var h=new double[n];
        var slopes=new Vector3D[n];
        knots=new double[n+1];
        for(int i=0;i<n;i++)
        {
            var chord=p[(i+1)%n]-p[i];
            h[i]=chord.Length;
            if(!(h[i]>1e-5 && double.IsFinite(h[i])))
                throw new ArgumentException("Remove repeated spline stations. The last station closes automatically.");
            knots[i+1]=knots[i]+h[i];
            slopes[i]=chord*(1/h[i]);
        }
        // Solve for first derivatives. The cyclic Jacobi iteration contracts
        // by 1/2 in the infinity norm, including the first/last equation.
        var m=new Vector3D[n];
        var next=new Vector3D[n];
        for(int pass=0;pass<56;pass++)
        {
            for(int i=0;i<n;i++)
            {
                int j=(i+n-1)%n;
                next[i]=((3*slopes[j]-m[j])*h[i]+(3*slopes[i]-m[(i+1)%n])*h[j])*(.5/(h[i]+h[j]));
            }
            (m,next)=(next,m);
        }
        var spans=new Cubic[n];
        for(int i=0;i<n;i++)
        {
            int j=(i+1)%n;
            spans[i]=new(knots[i],knots[i+1],p[i],p[i]+m[i]*(h[i]/3),p[j]-m[j]*(h[i]/3),p[j]);
        }
        foreach (var c in spans)
            CheckSpeedAndRadius(c.B-c.A,c.C-c.B,c.D-c.C,0);
        Spans=spans;
    }

    // Derivative control hull on a subinterval. Bound speed from below
    // along its mean tangent, and |d x d'| from above using the hulls.
    // Thus a short cusp between sample stations cannot evade the gap check.
    private void CheckSpeedAndRadius(Vector3D a,Vector3D b,Vector3D c,int depth)
    {
        var axis=a+2*b+c;
        if (axis.Length>1e-12)
        {
            axis*=1/axis.Length;
            var speed=Math.Min(a.Dot(axis),Math.Min(b.Dot(axis),c.Dot(axis)));
            double Cross(Vector3D v)=>Math.Max(Math.Abs(v.Cross(b-a).Z),Math.Abs(v.Cross(c-b).Z));
            var upper=Math.Max(Cross(a),Math.Max(Cross(b),Cross(c)));
            // The actual Bezier derivative has poles 3a, 3b, 3c.
            if (speed>1e-12 && Math.ScaleB(GapMm,depth)*upper < 2.997*speed*speed*speed) return;
        }
        if(depth==18)
            throw new ArgumentException("Spline speed or local curvature radius is too small. Reduce the gap or soften the corner.");
        var m=(a+2*b+c)*.25;
        CheckSpeedAndRadius(a,(a+b)*.5,m,depth+1);
        CheckSpeedAndRadius(m,(b+c)*.5,c,depth+1);
    }

    private PeriodicOutline(PeriodicOutline source,double offset)
        => (Spans,GapMm,knots,left)=(source.Spans,source.GapMm,source.knots,offset);

    internal PeriodicOutline Rim(bool inside)
    {
        if (metric!=null) return inside ? metric.Insert : metric.Opening;
        double area=Spans.Sum(s=>s.A.Cross(s.D).Z);
        return new(this,(inside ? 1 : -1)*Math.Sign(area)*GapMm/2);
    }

    internal (Vector3D P,Vector3D D) At(double station)
    {
        var i=Array.BinarySearch(knots,station);
        var c=Spans[Math.Clamp(i<0 ? ~i-1 : i,0,Spans.Count-1)];
        double h=c.End-c.Start,t=(station-c.Start)/h,r=1-t;
        var a=c.A*r+c.B*t; var b=c.B*r+c.C*t; var d=c.C*r+c.D*t;
        var e=a*r+b*t; var f=b*r+d*t;
        var point=e*r+f*t;
        var tangent=(f-e)*(3/h);
        var second=(a-2*b+d)*(6/(h*h));
        double speed=tangent.Length;
        if (!(speed>1e-6)) throw new ArgumentException("Spline tangent vanishes. Spread or reorder the stations.");
        double curvature=tangent.Cross(second).Z/(speed*speed*speed);
        if (metric==null && !(Math.Abs(curvature)*GapMm/2 < .999))
            throw new ArgumentException("Panel gap reaches a local curvature radius. Reduce the gap or soften the corner.");
        return (point+new Vector3D(-tangent.Y,tangent.X,0)*(left/speed),tangent*(1-left*curvature));
    }

    // A regular parallel curve has the same tangent direction as the base
    // curve. Split at both coordinate extrema before bracketing any crossings.
    internal double[] MonotoneBreaks()
    {
        var result=new SortedSet<double>(knots);
        foreach(var c in Spans)
        {
            void Roots(double d0,double d1,double d2)
            {
                double a=d0-2*d1+d2,b=2*(d1-d0);
                void Add(double t) { if(t>0 && t<1) result.Add(c.Start+t*(c.End-c.Start)); }
                if(Math.Abs(a)<1e-14) { if(b!=0) Add(-d0/b); return; }
                double disc=b*b-4*a*d0;
                if(disc<0) return;
                var q=-.5*(b+Math.CopySign(Math.Sqrt(disc),b));
                Add(q/a);
                if(q!=0) Add(d0/q);
            }
            var a=c.B-c.A; var b=c.C-c.B; var d=c.D-c.C;
            Roots(a.X,b.X,d.X);
            Roots(a.Y,b.Y,d.Y);
        }
        return result.ToArray();
    }
}
