using Aetheris.Sparse;

namespace Aetheris.FEA.Mechanics.Layered;

internal readonly record struct Cell(double X,double Y,double Dx,double Dy);

internal sealed class PlateIntegration(double Radius)
{
    // Split each vertical slice at the circle. In the circle's x-range use x=R sin(theta)
    // to remove endpoint square roots. Split theta again where the arc crosses either y-edge.
    // The plate stiffness integrand is at most quadratic in y, so two y points suffice.
    internal List<(double R,double S,double Weight)> OutsideCircle(Cell cell)
    {
        var (x,y,dx,dy)=cell;
        var rule=new List<(double,double,double)>();
        double g=1/Math.Sqrt(3);
        void Segment(double u,double wx,double lo,double hi)
        {
            if (hi<=lo) return;
            double r=2*(u-x)/dx-1, s=(lo+hi-2*y)/dy-1, delta=g*(hi-lo)/dy;
            double weight=2*wx*(hi-lo)/(dx*dy);
            rule.Add((r,s-delta,weight));
            rule.Add((r,s+delta,weight));
        }
        void Rectangle(double lo,double hi)
        {
            if(hi<=lo) return;
            double w=(hi-lo)/2;
            Segment(lo+w*(1-g),w,y,y+dy);
            Segment(lo+w*(1+g),w,y,y+dy);
        }
        Rectangle(x,Math.Min(-Radius,x+dx));
        Rectangle(Math.Max(Radius,x),x+dx);
        double left=Math.Max(-Radius,x),right=Math.Min(Radius,x+dx);
        if(right<=left) return rule;
        var cuts=new SortedSet<double> {left,right};
        foreach(double v in new[]{y,y+dy})
        {
            if(Math.Abs(v)>=Radius) continue;
            double u=Math.Sqrt(Radius*Radius-v*v);
            if (u>left && u<right) cuts.Add(u);
            if (-u>left && -u<right) cuts.Add(-u);
        }
        ReadOnlySpan<(double,double)> gauss=[
            (.1834346424956498,.3626837833783620),(.5255324099163290,.3137066458778873),
            (.7966664774136267,.2223810344533745),(.9602898564975363,.1012285362903763)];
        double last=Math.Asin(left/Radius);
        foreach(double next in cuts.Skip(1))
        {
            double stop=Math.Asin(next/Radius);
            foreach(var (point,weight) in gauss)
            for(int sign=-1;sign<=1;sign+=2)
            {
                double theta=(last+stop+sign*point*(stop-last))/2;
                double u=Radius*Math.Sin(theta), h=Radius*Math.Cos(theta);
                double wx=weight*h*(stop-last)/2;
                Segment(u,wx,y,Math.Min(y+dy,-h));
                Segment(u,wx,Math.Max(y,h),y+dy);
            }
            last=stop;
        }
        return rule;
    }

    // null denotes a full rectangle, an empty rule denotes void.
    internal List<(double R,double S,double Weight)>? CutRule(double x,double y,double right,double top)
    {
        if(Radius==0) return null;
        double nearX=Math.Max(0,Math.Max(x,-right)),nearY=Math.Max(0,Math.Max(y,-top));
        double farX=Math.Max(Math.Abs(x),Math.Abs(right)),farY=Math.Max(Math.Abs(y),Math.Abs(top));
        if(farX*farX+farY*farY<=Radius*Radius) return [];
        return nearX*nearX+nearY*nearY<Radius*Radius ? OutsideCircle(new(x,y,right-x,top-y)) : null;
    }

    // For affine projected Q1 plates B is linear in r,s. Four algebraic
    // quadrature points with matching area, centroid and covariance integrate
    // B^T C B exactly. They are not physical sites for material queries.
    internal static List<(double R,double S,double Weight)> Pack(List<(double R,double S,double Weight)> points,double variance)
    {
        double w=0,x=0,y=0;
        foreach(var (r,s,a) in points) { w+=a; x+=r*a; y+=s*a; }
        if(!(w>0)) throw new InvalidOperationException("Empty plate quadrature. Refine the grid.");
        x/=w; y/=w;
        double xx=0,xy=0,yy=0;
        foreach(var (r,s,a) in points)
        {
            xx+=a*(r-x)*(r-x);
            xy+=a*(r-x)*(s-y);
            yy+=a*(s-y)*(s-y);
        }
        double l=Math.Sqrt(xx/w+variance),m=l>0?xy/(w*l):0;
        double t=Math.Sqrt(Math.Max(0,yy/w+variance-m*m));
        return [(x-l,y-m-t,w/4),(x-l,y-m+t,w/4),(x+l,y+m-t,w/4),(x+l,y+m+t,w/4)];
    }
}
