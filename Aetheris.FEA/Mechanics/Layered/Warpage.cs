using System.Diagnostics;
using Aetheris.Sparse;

namespace Aetheris.FEA.Mechanics.Layered;

internal readonly record struct PlaneComponents(double XX,double YY,double XY)
{
    public double Along(double x,double y)=>x*x*XX+y*y*YY+2*x*y*XY;
}

internal sealed partial class PlateMesh
{
    // One-way 3D elastic energy minimization with the five plate fields fixed.
    // t=z/h, u,v use odd Legendre modes from 3 and w even modes from 2.
    // w's final mode can relax sigma_zz from the highest in-plane mode.
    internal sealed class Warpage(PlateModel data,int order)
    {
        readonly double h=data.H/2, lam=data.Nu/((1+data.Nu)*(1-2*data.Nu)),mu=1/(2*(1+data.Nu));
        readonly (int Axis,int Degree)[] modes=Modes(order);
        internal int Count=>modes.Length;
        internal CsrMatrix Matrix {get;private set;}=null!;
        internal double[] Rhs {get;private set;}=[];
        internal double[] Scaled {get;private set;}=[];
        internal PcgResult Solver {get;private set;}
        internal TimeSpan Runtime {get;private set;}
        double[] coefficients=[];

        static (int,int)[] Modes(int n)
        {
            if(n is not (3 or 5 or 7)) throw new ArgumentOutOfRangeException(nameof(n));
            var result=new List<(int,int)>{(2,2)};
            for(int k=3;k<=n;k+=2) {result.Add((0,k)); result.Add((1,k)); result.Add((2,k+1));}
            return result.ToArray();
        }

        // Mean product over [-1,1] of Legendre modes or their derivatives.
        static double Mean(int a,bool da,int b,bool db)
        {
            if(!da && !db) return a==b ? 1d/(2*a+1):0;
            if(da && db)
            {
                int m=Math.Min(a,b);
                return (a+b)%2==0 ? m*(m+1)*.5:0;
            }
            return (a+b)%2==1 && (da?a>b:b>a) ? 1:0;
        }

        // Spatial factors for derivatives h*d/dx, h*d/dy and d/dt.
        void Basis(double dx,double dy,double r,double s,Span<double> f)
        {
            for(int a=0;a<4;a++)
            {
                int x=2*(a%2)-1,y=2*(a/2)-1;
                f[3*a]=h*x*(1+y*s)/(2*dx);
                f[3*a+1]=h*y*(1+x*r)/(2*dy);
                f[3*a+2]=(1+x*r)*(1+y*s)/4;
            }
        }

        internal sealed record Block(double[,] K,double[,] Drive);
        internal Block Element(Cell cell,List<(double R,double S,double Weight)>? cut)
        {
            var (_,_,dx,dy)=cell;
            double g=1/Math.Sqrt(3);
            cut??=[(-g,-g,1),(g,-g,1),(-g,g,1),(g,g,1)];
            int count=modes.Length;
            var gram=new double[12,12];
            var drive=new double[4*count,12];
            var f=new double[12];
            foreach(var (r,s,w) in cut)
            {
                Basis(dx,dy,r,s,f);
                double weight=w*dx*dy/(4*h*h);
                for(int i=0;i<12;i++)
                for(int j=0;j<12;j++) gram[i,j]+=weight*f[i]*f[j];
                // Only trace(bending) x P_even' and projected shear x P_odd'
                // survive in the residual by orthogonality.
                for(int a=0;a<4;a++)
                for(int b=0;b<4;b++)
                {
                    double n=weight*f[3*a+2];
                    for(int k=0;k<count;k++)
                    {
                        int d=modes[k].Axis;
                        if(d==2)
                        {
                            drive[a*count+k,3*b+1]-=lam*n*f[3*b]*h;
                            drive[a*count+k,3*b+2]-=lam*n*f[3*b+1]*h;
                            continue;
                        }
                        double projected=d==0?(1+(2*(b/2)-1)*s)/4:(1+(2*(b%2)-1)*r)/4;
                        drive[a*count+k,3*b]-=mu*n*f[3*b+d];
                        drive[a*count+k,3*b+1+d]-=mu*n*h*projected;
                    }
                }
            }
            var ke=new double[4*count,4*count];
            for(int i=0;i<4*count;i++)
            for(int j=i;j<4*count;j++)
            {
                var (a,p)=modes[i%count];
                var (b,q)=modes[j%count];
                double Product(int d,int e)=>gram[3*(i/count)+d,3*(j/count)+e]*Mean(p,d==2,q,e==2);
                double v=lam*Product(a,b)+mu*Product(b,a);
                if(a==b) v+=mu*(Product(0,0)+Product(1,1)+Product(2,2));
                ke[i,j]=ke[j,i]=v;
            }
            return new(ke,drive);
        }

        internal void Recover(PlateMesh mesh,double cx,double cy,Dictionary<Tile,int[]> elements,
            Term[][] prolong,double[] plate,int masters,int clamp,MechanicsSolveOptions? options)
        {
            long start=Stopwatch.GetTimestamp();
            int count=modes.Length;
            var k=new SparseBuilder(count*masters,count*masters);
            var load=new double[count*masters];
            var cache=new Dictionary<(int,int,int),Block>();
            foreach(var (t,nodes) in elements)
            {
                var cell=mesh.Bounds(t);
                var rule=mesh.Rule(t,cx,cy);
                Block block;
                if(rule!=null) block=Element(cell,rule);
                else
                {
                    static int Band(int i,int n)=>i<Unit?0:i>=(n-1)*Unit?2:1;
                    var key=(Band(t.I,mesh.Nx),Band(t.J,mesh.Ny),t.Size);
                    if(!cache.TryGetValue(key,out var full)) cache[key]=full=Element(cell,null);
                    block=full;
                }
                // Use the scalar interpolation at hanging nodes for every
                // higher mode. The base w already contains its shear tie.
                for(int i=0;i<4*count;i++)
                {
                    double rhs=0;
                    for(int j=0;j<12;j++) rhs+=block.Drive[i,j]*plate[nodes[j/3]+2+j%3];
                    foreach(var a in prolong[nodes[i/count]])
                    {
                        int row=count*(a.Dof/5)+i%count;
                        load[row]+=rhs*a.Weight;
                        for(int j=0;j<4*count;j++)
                        {
                            double value=block.K[i,j];
                            if(value==0) continue;
                            foreach(var b in prolong[nodes[j/count]])
                                k.Add(row,count*(b.Dof/5)+j%count,value*(a.Weight*b.Weight));
                        }
                    }
                }
            }
            var (matrix,rhsVector,sol,solve,u,_,_,_)=PlateSystem.SolvePlateSystem(k,load,count*clamp,options);
            if(matrix.RowCount!=(masters-clamp)*count) throw new InvalidOperationException("Inactive warping master.");
            Matrix=matrix;
            Rhs=rhsVector;
            Scaled=sol;
            Solver=solve;
            coefficients=new double[prolong.Length/5*count];
            for(int a=0;a<prolong.Length;a+=5)
            foreach(var term in prolong[a])
            for(int j=0;j<count;j++)
                coefficients[count*(a/5)+j]+=term.Weight*u[count*(term.Dof/5)+j];
            Runtime=Stopwatch.GetElapsedTime(start);
        }

        // Return only P3, P5, ... in global plate axes, in Pa. Discarding
        // P1 from the normal strain preserves the original moment pointwise.
        internal void Stress(Cell cell,int[] nodes,double x,double y,Span<PlaneComponents> result)
        {
            var (x0,y0,dx,dy)=cell;
            Span<double> f=stackalloc double[12];
            Basis(dx,dy,2*(x-x0)/dx-1,2*(y-y0)/dy-1,f);
            result.Clear();
            for(int a=0;a<4;a++)
            for(int j=1;j<Count;j++)
            {
                var (d,p)=modes[j];
                double v=coefficients[Count*(nodes[a]/5)+j]*data.E/h;
                if(d<2)
                {
                    ref var t=ref result[(p-3)/2];
                    double trace=lam*f[3*a+d]*v;
                    t=new(t.XX+trace+(d==0?2*mu*f[3*a]*v:0),
                        t.YY+trace+(d==1?2*mu*f[3*a+1]*v:0),t.XY+mu*f[3*a+1-d]*v);
                }
                else for(int m=3;m<p;m+=2)
                {
                    ref var t=ref result[(m-3)/2];
                    double normal=v*lam*f[3*a+2]*(2*m+1);
                    t=new(t.XX+normal,t.YY+normal,t.XY);
                }
            }
        }
    }
}
