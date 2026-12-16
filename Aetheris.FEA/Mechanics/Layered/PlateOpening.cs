namespace Aetheris.FEA.Mechanics.Layered;

// Coordinates in the plate's span frame. Capsule ends are circular, with
// a straight middle of length 2*Half. Vertical slots exchange the two axes.
internal sealed record PlateOpening(string Name,double X,double Y,double Radius,double Half,bool Vertical)
{
    internal double Area=>Math.PI*Radius*Radius+4*Half*Radius;
    internal bool Contains(double x,double y)
    {
        double a=x-X,b=y-Y;
        if(Vertical) (a,b)=(b,a);
        a=Math.Max(0,Math.Abs(a)-Half);
        return a*a+b*b<Radius*Radius;
    }

    internal (double X,double Y,double C,double S) Station(double fraction)
    {
        double arc=Math.PI*Radius;
        double t=fraction*(2*arc+4*Half);
        double x,y,c,s;
        if(t<arc || t>=arc+2*Half && t<2*arc+2*Half)
        {
            bool right=t<arc;
            (s,c)=Math.SinCos((right?t:t-2*Half)/Radius-Math.PI/2);
            x=(right?Half:-Half)+Radius*c;
            y=Radius*s;
        }
        else
        {
            bool top=t<arc+2*Half;
            x=top?Half-(t-arc):t-2*arc-3*Half;
            y=top?Radius:-Radius;
            c=0; s=top?1:-1;
        }
        return Vertical?(X+y,Y+x,s,c):(X+x,Y+y,c,s);
    }

    internal List<(double R,double S,double Weight)>? Rule(Cell cell)
    {
        double x=cell.X-X,y=cell.Y-Y,dx=cell.Dx,dy=cell.Dy;
        if(Vertical) (x,y,dx,dy)=(y,x,dy,dx);
        if(x>=Half+Radius || x+dx<=-Half-Radius || y>=Radius || y+dy<=-Radius) return null;
        var circle=new PlateIntegration(Radius);
        if(Half==0) return circle.CutRule(x,y,x+dx,y+dy);
        var result=new List<(double,double,double)>();
        void Add(double u,double v,double w)
        {
            double r=2*(u-x)/dx-1,s=2*(v-y)/dy-1;
            result.Add(Vertical?(s,r,w):(r,s,w));
        }
        void Rectangle(double a,double b,double lo,double hi)
        {
            if(b<=a || hi<=lo) return;
            double g=1/Math.Sqrt(3);
            for(int i=-1;i<=1;i+=2)
            for(int j=-1;j<=1;j+=2)
                Add((a+b+i*g*(b-a))/2,(lo+hi+j*g*(hi-lo))/2,(b-a)*(hi-lo)/(dx*dy));
        }
        void End(double a,double b,double center)
        {
            if(b<=a) return;
            var rule=circle.CutRule(a-center,y,b-center,y+dy);
            if(rule==null) Rectangle(a,b,y,y+dy);
            else foreach(var (r,s,w) in rule) Add(a+(r+1)*(b-a)/2,y+(s+1)*dy/2,w*(b-a)/dx);
        }
        End(x,Math.Min(x+dx,-Half),-Half);
        End(Math.Max(x,Half),x+dx,Half);
        var left=Math.Max(-Half,x);
        var right=Math.Min(Half,x+dx);
        Rectangle(left,right,y,Math.Min(y+dy,-Radius));
        Rectangle(left,right,Math.Max(y,Radius),y+dy);
        return result;
    }
}

internal sealed partial class PlateMesh
{
    internal IReadOnlyList<PlateOpening> Openings { get; init; } = [];

    List<(double R,double S,double Weight)>? Rule(Tile t,double cx,double cy)
    {
        var cell=Bounds(t);
        if(Openings.Count==0)
            return circle.CutRule(cell.X-cx,cell.Y-cy,xs[t.I+t.Size]-cx,ys[t.J+t.Size]-cy);
        List<(double,double,double)>? rule=null;
        foreach(var opening in Openings)
        {
            var next=opening.Rule(cell);
            if(next==null) continue;
            if(rule!=null) throw new InvalidOperationException("Two openings share a cut cell. Increase MasterGrid or local refinement to separate them.");
            rule=next;
        }
        return rule;
    }
}
