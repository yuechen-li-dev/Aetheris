using System.Diagnostics;
using Aetheris.Sparse;

internal static partial class Perforated
{
    static readonly PlateIntegration Circle=new(Radius);
    static List<(double R,double S,double Weight)> OutsideCircle(Cell cell)=>Circle.OutsideCircle(cell);

    sealed record PlateRun(CsrMatrix A,double[] Rhs,double Tip,int Steps,double Residual,double Balance,
        double Energy,double Moment,double Stress,double Area,int Cuts);

    static PlateRun Sheet(int nx,int ny,double px,double py,bool hole,int plies,bool project,RimRun? rim=null)
    {
        // Shift the interior grid only. Endpoints and physical opening stay fixed.
        static double[] Grid(int n,double span,double phase) => Enumerable.Range(0,n+1)
            .Select(i=>span*((i+(i==0 || i==n?0:phase))/n-.5)).ToArray();
        var xs=Grid(nx,L,px);
        var ys=Grid(ny,W,py);
        var section=PlateElement.Section(Enumerable.Repeat(Ply.Iso(H/plies,E,Nu),plies).ToArray());
        var regular=new Dictionary<(int,int),double[,]>();
        int Node(int i,int j)=>5*(i*(ny+1)+j);
        int size=5*(nx+1)*(ny+1);
        var k=new SparseBuilder(size,size);
        var map=new int[20];
        double area=0;
        int cuts=0;
        for(int i=0;i<nx;i++)
        for(int j=0;j<ny;j++)
        {
            double x=xs[i], y=ys[j], dx=xs[i+1]-x,dy=ys[j+1]-y;
            double localY=y-(rim?.CenterY??0), top=ys[j+1]-(rim?.CenterY??0);
            double[,] ke;
            if(hole && Circle.CutRule(x,localY,xs[i+1],top) is {} rule)
            {
                if (rule.Count==0) continue;
                area+=rule.Sum(p=>p.Weight)*dx*dy/4;
                ke=PlateElement.Element(dx,dy,section,project,rule);
                cuts++;
            }
            else
            {
                area+=dx*dy;
                var key=(i==0?0:i==nx-1?2:1,j==0?0:j==ny-1?2:1);
                if (!regular.TryGetValue(key,out var cached))
                    regular[key]=cached=PlateElement.Element(dx,dy,section,project);
                ke=cached;
            }
            for(int a=0;a<20;a++) map[a]=Node(i+a/5%2,j+a/10)+a%5;
            for(int a=0;a<20;a++)
            for(int b=0;b<20;b++)
                if(ke[a,b]!=0) k.Add(map[a],map[b],ke[a,b]);
        }
        var load=new double[size];
        for(int j=0;j<ny;j++)
        {
            double f=Force*(ys[j+1]-ys[j])/(2*W);
            load[Node(nx,j)+2]+=f;
            load[Node(nx,j+1)+2]+=f;
        }

        var (matrix,rhs,xsol,solved,u,index,scale,active)=PlateSystem.SolvePlateSystem(k,load,Node(1,0));
        if (rim!=null)
        {
            rim.RecoverPlate(xs,ys,u,index);
            rim.CheckPlate=(direct,reference)=>
            {
                var other=new double[size];
                for(int j=0;j<active.Length;j++) other[active[j]]=direct[j]*scale[active[j]];
                reference.RecoverPlate(xs,ys,other,index);
            };
        }
        var internalForce=new double[size];
        k.Freeze().Multiply(u,internalForce);
        double work=Dot(load,u),reaction=0,moment=0;
        for(int j=0;j<=ny;j++)
        {
            reaction+=internalForce[Node(0,j)+2];
            moment+=internalForce[Node(0,j)+3];
        }

        int samples=0;
        double stress=0;
        for(int i=0;i<nx;i++)
        for(int j=0;j<ny;j++)
        {
            if(xs[i]>-.03+1e-12 || xs[i+1]<-.03-1e-12 || ys[j]>1e-12 || ys[j+1]<-1e-12) continue;
            double dx=xs[i+1]-xs[i],dy=ys[j+1]-ys[j];
            double r=2*(-.03-xs[i])/dx-1,s=-2*ys[j]/dy-1;
            for(int a=0;a<4;a++)
            {
                int m=Node(i+a%2,j+a/2),sx=2*(a%2)-1,sy=2*(a/2)-1;
                double ex=(u[m]+H/2*u[m+3])*sx*(1+sy*s)/(2*dx);
                double ey=(u[m+1]+H/2*u[m+4])*sy*(1+sx*r)/(2*dy);
                stress+=E/(1-Nu*Nu)*(ex+Nu*ey);
            }
            samples++;
        }
        return new(matrix,rhs,work/Force,solved.Iterations,Residual(matrix,xsol,rhs),
            Math.Abs(reaction/Force+1),Math.Abs(Dot(u,internalForce)/work-1),Math.Abs(moment/(Force*L)-1),
            stress/samples/1e6,Math.Abs(area/(L*W-(hole?Math.PI*Radius*Radius:0))-1),cuts);
    }

    static partial void Plates(Action<string> emit,bool hole)
    {
        _=Sheet(10,4,0,0,hole,1,true);
        double single=0;
        void Case(int nx,int ny,double px=0,double py=0,int plies=1,bool project=true)
        {
            var trials=Enumerable.Range(0,3).Select(_=>{
                long t=Stopwatch.GetTimestamp();
                var run=Sheet(nx,ny,px,py,hole,plies,project);
                return (Run:run,Ms:Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            }).OrderBy(t=>t.Ms).ToArray();
            var (r,ms)=trials[1];
            var direct=Direct(r.A,r.Rhs);
            double cs=Dot(direct.X,r.Rhs)/Force;
            string status=Check(r.Tip,cs,r.Residual,direct.Residual,r.Balance,r.Energy);
            if(!(r.Area<1e-9 && r.Moment<1e-5 && double.IsFinite(r.Stress)))
                throw new Exception($"Geometry or moment error {r}");
            if (plies>1 && !(Math.Abs(r.Tip/single-1)<1e-6)) throw new Exception("Layer split changed stiffness");
            if (nx==20 && ny==8 && px==0 && py==0 && project) single=r.Tip;
            string name=project?$"plate{plies}":"raw";
            emit($"{name},{nx}x{ny}@{px}+{py},{hole},{r.A.RowCount},{ms:F4},{r.Steps},{r.Tip*1e6:F7},{cs*1e6:F7},{direct.Ms:F4},{r.Residual:E4},{direct.Residual:E4},{r.Balance:E4},{r.Energy:E4},{r.Cuts},,{r.Area:E4},{r.Moment:E4},{r.Stress:F6},{status}");
        }
        Case(10,4);
        Case(20,8);
        Case(20,8,plies:8);
        Case(20,8,project:false);
        Case(21,9);
        if(hole) { Case(20,8,.5,.5); Case(20,8,.25,.375); }
        Case(40,16);
        if(hole) { Case(40,16,.5,.5); Case(40,16,.25,.375); }
        Case(60,24);
        Case(80,32);
    }
}
