using System.Diagnostics;
using Aetheris.Sparse;

internal static partial class Perforated
{
    // Independent isoparametric 27-node brick control. Full body by default. The rim study also verifies bending symmetry.
    // Mesh a square annulus in four sectors, then extend the two ends to the clamp and load.
    private readonly record struct Point(double X,double Y,double Z);
    private sealed record Brick(int[] Nodes, bool Loaded, int RimIndex=-1);
    static (List<Point>, List<Brick>) Mesh(int n,int nz,bool hole,RimRun? rim)
    {
        var ids=new Dictionary<(long,long,long),int>();
        var points=new List<Point>();
        var bricks=new List<Brick>();
        void Block(int nx,int ny,Func<double,double,(double,double)> xy,bool loaded,int sector=-1)
        {
            for(int k=0;k<nz;k++)
            for(int j=0;j<ny;j++)
            for(int i=0;i<nx;i++)
            {
                var nodes=new int[27];
                for(int a=0;a<27;a++)
                {
                    var (x,y)=xy((i+.5*(a%3))/nx,(j+.5*(a/3%3))/ny);
                    double z=H*((k+.5*(a/9))/nz-.5);
                    if (rim?.Half==true) z=(z+H/2)/2;
                    var key=((long)Math.Round(x*1e12),(long)Math.Round(y*1e12),(long)Math.Round(z*1e12));
                    if(!ids.TryGetValue(key,out int id))
                    {
                        id=points.Count;
                        ids.Add(key,id);
                        points.Add(new(x,y,z));
                    }
                    nodes[a]=id;
                }
                bricks.Add(new(nodes,loaded && i==nx-1,sector>=0 && i==0 ? sector*n+j : -1));
            }
        }
        double end=(L-W)/2;
        Block(n*3/4,n,(u,v)=>(-L/2+end*u,W*(v-.5)),false);
        Block(n*3/4,n,(u,v)=>(W/2+end*u,W*(v-.5)),true);
        if (!hole) Block(n,n,(u,v)=>(W*(u-.5),W*(v-.5)),false);
        else for(int side=0;side<4;side++)
            Block(n/4,n,(u,v)=>
            {
                if (rim?.Focused==true)
                {
                    // Place quadratic midside nodes at the angular midpoint of each
                    // redistributed interval, preserving the circle to fourth order.
                    int j=Math.Min((int)(v*n),n-1);
                    double lo=rim.Parameter(side,(double)j/n), hi=rim.Parameter(side,(j+1d)/n);
                    v=lo+(hi-lo)*(v*n-j);
                }
                double angle=(v-.5)*Math.PI/2;
                // Grade toward the bore. The outer square and the matching end blocks stay fixed.
                if (rim!=null) u*=.22+.78*u;
                double x=(1-u)*Radius*Math.Cos(angle)+u*W/2;
                double y=(1-u)*Radius*Math.Sin(angle)+u*W*(v-.5);
                var (xx,yy)=side switch {0=>(x,y),1=>(-y,x),2=>(-x,-y),_=>(y,-x)};
                return (xx,yy+(1-u)*(rim?.CenterY??0));
            },false,side);
        return (points,bricks);
    }

    static double N(int i,double s)=>i switch {0=>.5*s*(s-1),1=>1-s*s,_=>.5*s*(s+1)};
    static double D(int i,double s)=>i switch {0=>s-.5,1=>-2*s,_=>s+.5};
    // Extrusion has no mixed plan/thickness Jacobian entries.
    static double Gradients(List<Point> nodes, int[] ids, double r,double s,double t, double[] grad)
    {
        double xr=0,xs=0,yr=0,ys=0,zt=(nodes[ids[18]].Z-nodes[ids[0]].Z)/2;
        for(int a=0;a<9;a++)
        {
            var pt=nodes[ids[a]];
            double dr=D(a%3,r)*N(a/3,s),ds=N(a%3,r)*D(a/3,s);
            xr+=dr*pt.X; xs+=ds*pt.X; yr+=dr*pt.Y; ys+=ds*pt.Y;
        }
        double jac=xr*ys-xs*yr;
        if (!(jac>0 && zt>0)) throw new Exception("Inverted brick");
        for(int a=0;a<27;a++)
        {
            int i=a%3,j=a/3%3,k=a/9;
            double dr=D(i,r)*N(j,s)*N(k,t),ds=N(i,r)*D(j,s)*N(k,t);
            grad[3*a]=(ys*dr-yr*ds)/jac;
            grad[3*a+1]=(xr*ds-xs*dr)/jac;
            grad[3*a+2]=N(i,r)*N(j,s)*D(k,t)/zt;
        }
        return jac*zt;
    }

    const double Mu=E/(2*(1+Nu)), Lambda=E*Nu/((1+Nu)*(1-2*Nu));
    static (int Count, double Tip,double Ms,double Residual,double Balance,double Energy,
        double Area,double Moment,double Stress) Solid(int n,int nz,bool hole,RimRun? rim=null)
    {
        var (points,bricks)=Mesh(n,nz,hole,rim);
        bool half=rim?.Half==true;
        double resultant=half?Force/2:Force;
        int size=3*points.Count;
        var free=new bool[size];
        var rhs=new double[size];
        var k=new SparseBuilder(size,size);
        for(int i=0;i<size;i++)
        {
            // Symmetric section, transverse end traction. In-plane displacements are odd in z.
            free[i]=points[i/3].X>-L/2+1e-12 && !(half && points[i/3].Z==0 && i%3!=2);
            if(!free[i]) k.Add(i,i,1);
        }
        double g=Math.Sqrt(.6),volume=0;
        (double X,double Weight)[] gauss=[(-g,5d/9),(0,8d/9),(g,5d/9)];
        double[] grad=new double[81],ke=new double[81*81];
        // Retain root rows for an independent force and moment balance.
        var root=new List<(int Row,int Col,double Value)>();
        var map=new int[81];
        foreach(var brick in bricks)
        {
            var ids=brick.Nodes;
            for(int i=0;i<81;i++) map[i]=3*ids[i/3]+i%3;
            if(brick.Loaded)
            {
                // Uniform end traction. Quadratic Lagrange edge weights 1:4:1.
                for(int j=0;j<3;j++)
                for(int z=0;z<3;z++)
                    rhs[3*ids[2+3*j+9*z]+2]+=resultant*(j==1?4:1)*(z==1?4:1)/(36*n*nz);
            }
            Array.Clear(ke);
            foreach(var (r,wr) in gauss)
            foreach(var (s,ws) in gauss)
            foreach(var (t,wt) in gauss)
            {
                double dv=wr*ws*wt*Gradients(points,ids,r,s,t,grad);
                volume+=dv;
                for(int a=0;a<81;a+=3)
                for(int b=a;b<81;b+=3)
                {
                    double dot=grad[a]*grad[b]+grad[a+1]*grad[b+1]+grad[a+2]*grad[b+2];
                    for(int i=0;i<3;i++)
                    for(int j=0;j<3;j++)
                        ke[(a+i)*81+b+j]+=dv*(Lambda*grad[a+i]*grad[b+j]+
                            Mu*(grad[a+j]*grad[b+i]+(i==j?dot:0)));
                }
            }
            for(int i=0;i<81;i++)
            for(int j=i;j<81;j++)
            {
                int a=map[i],b=map[j];
                double value=ke[81*i+j];
                if (value==0) continue;
                if (free[a] && free[b])
                {
                    k.Add(a,b,value);
                    if (i!=j) k.Add(b,a,value);
                }
                else if(free[a]) root.Add((b,a,value));
                else if(free[b]) root.Add((a,b,value));
            }
        }
        if (Math.Abs(rhs.Sum()/resultant-1)>1e-12) throw new Exception("End load");
        var aMatrix=k.Freeze();
        var order=rim?.Sections!=null?ColumnOrder(points,bricks):null;
        var (x,ms,residual)=Direct(aMatrix,rhs,order);
        rim?.RecoverSolid(n,nz,points,bricks,x);
        double reaction=0,moment=0;
        foreach(var (row,col,value) in root)
        {
            if(row%3==2) reaction+=value*x[col];
            if(row%3==0) moment+=points[row/3].Z*value*x[col];
        }
        double stress=0;
        int samples=0;
        // Average both sides of element boundaries at x = 20 mm from clamp, y = 0, z = +t/2.
        foreach(var brick in bricks)
        {
            var ids=brick.Nodes;
            var p=points[ids[0]];
            var q=points[ids[26]];
            if (Math.Abs(q.Z-H/2)>1e-12 || q.X>-W/2+1e-12 || p.X>-.03+1e-12 ||
                q.X<-.03-1e-12 || p.Y>1e-12 || q.Y< -1e-12) continue;
            Gradients(points,ids,2*(-.03-p.X)/(q.X-p.X)-1,-2*p.Y/(q.Y-p.Y)-1,1,grad);
            for (int i=0;i<81;i++) stress+=(Lambda+(i%3==0?2*Mu:0))*grad[i]*x[3*ids[i/3]+i%3];
            samples++;
        }
        if(samples==0) throw new Exception("Missing stress sample");
        var product=new double[size];
        aMatrix.Multiply(x,product);
        double work=Dot(x,rhs);
        return (size,work/resultant,ms,residual,Math.Abs(reaction/resultant+1),Math.Abs(Dot(x,product)/work-1),
            Math.Abs((half?2:1)*volume/(H*(L*W-(hole?Math.PI*Radius*Radius:0)))-1),Math.Abs(moment/(resultant*L)-1),
            stress/samples/1e6);
    }

    static partial void Solids(Action<string> emit,bool hole)
    {
        _=Solid(4,1,hole);
        foreach (var (n,z) in new[]{(4,1),(8,1),(8,2),(12,2),(16,2),(16,3),(24,2)})
        {
            if (!hole && n>12) continue;
            var runs=Enumerable.Range(0,3).Select(_=>{
                long t=Stopwatch.GetTimestamp();
                var result=Solid(n,z,hole);
                return (Result:result,Time:Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            }).OrderBy(run=>run.Time).ToArray();
            var (r,ms)=runs[1];
            if (!(r.Residual<1e-5 && r.Balance<1e-5 && r.Energy<1e-5 && r.Moment<1e-5 && r.Area<1e-4 && r.Tip>0))
                throw new Exception($"Solid check failed {r}");
            emit($"hex27,{n}x{z},{hole},{r.Count},{ms:F4},,{r.Tip*1e6:F7},{r.Tip*1e6:F7},{r.Ms:F4},,{r.Residual:E4},{r.Balance:E4},{r.Energy:E4},,,{r.Area:E4},{r.Moment:E4},{r.Stress:F6},ok");
        }
    }
}
