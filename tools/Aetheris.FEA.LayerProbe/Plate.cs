global using Aetheris.FEA.Mechanics.Layered;
global using static Aetheris.FEA.Mechanics.Layered.PlateElement;
using Aetheris.FEA.Mechanics;

internal sealed record PlateResponse(Sample Sample, double Axial, double Center, double Reaction, double Work);

internal static class Plate
{
    internal static PlateResponse Solve(double length, double width, int nx, int ny, Ply[] layers,
        double transverse, bool project=true, double axial=0, double offset=0, double? sinePressure=null)
    {
        if (nx<1 || ny<1 || !(length>0 && width>0) || Math.Abs(offset)>layers.Sum(p=>p.H)/2)
            throw new ArgumentException("Invalid grid or eccentricity");
        var dx=length/nx;
        var dy=width/ny;
        var element=Element(dx,dy,Section(layers),project);
        int Node(int i,int j)=>5*(i*(ny+1)+j);
        int size=5*(nx+1)*(ny+1);
        var k=new SparseSymmetricMatrix(size);
        var rhs=new double[size];
        var fixedDofs=new Dictionary<int,double>();
        var map=new int[20];
        for (int x=0;x<nx;x++)
        for (int y=0;y<ny;y++)
        {
            for (int i=0;i<20;i++) map[i]=Node(x+(i/5)%2,y+i/10)+i%5;
            for (int i=0;i<20;i++)
            for (int j=0;j<20;j++) k.Add(map[i],map[j],element[i,j]);
        }
        var edge=new double[ny+1];
        if (sinePressure is double q)
        {
            // Simply supported, tangential rotation fixed. Identical symmetric single material only.
            if (layers.Length!=1 || transverse!=0 || axial!=0 || nx%2!=0 || ny%2!=0)
                throw new ArgumentException("The pressure witness needs a single ply and a center node");
            static double Integrate(int i,int n,double h) =>
                h*Math.Pow(Math.Sin(Math.PI/(2*n))/(Math.PI/(2*n)),2)*Math.Sin(i*Math.PI/n);
            for (int x=0;x<=nx;x++)
            for (int y=0;y<=ny;y++)
            {
                int n=Node(x,y);
                fixedDofs[n]=fixedDofs[n+1]=0; // in-plane response decouples
                if (x==0 || x==nx) fixedDofs[n+2]=fixedDofs[n+4]=0;
                if (y==0 || y==ny) fixedDofs[n+2]=fixedDofs[n+3]=0;
                if (x>0 && x<nx && y>0 && y<ny)
                    rhs[n+2]=q*Integrate(x,nx,dx)*Integrate(y,ny,dy);
            }
        }
        else
        {
            for (int j=0;j<=ny;j++)
            {
                for (int i=0;i<5;i++) fixedDofs[Node(0,j)+i]=0;
                edge[j]=(j==0 || j==ny ? .5 : 1)/ny;
                int n=Node(nx,j);
                rhs[n]=axial*edge[j];
                rhs[n+2]=transverse*edge[j];
                rhs[n+3]=offset*rhs[n]; // work-conjugate first moment, referenced to geometric midplane
            }
        }
        var original=k.Copy();
        k.ApplyDirichlet(fixedDofs,rhs);
        var scaled=SymmetricDiagonalScaling.Create(k,rhs);
        var (v,info)=PreconditionedConjugateGradient.Solve(scaled.Matrix,scaled.RightHandSide,
            new JacobiPreconditioner(scaled.Matrix),1e-8,10000);
        var u=scaled.Recover(v);
        double w=0, extension=0, reaction=0;
        var internalForce=original.Multiply(u);
        for (int j=0;j<=ny;j++)
        {
            w+=u[Node(nx,j)+2]*edge[j];
            extension+=u[Node(nx,j)]*edge[j];
            reaction+=internalForce[Node(0,j)+2];
        }
        // Recompute residual from K u, independent of the recursive PCG residual.
        double residual=0, work=0, energy2=0;
        for (int i=0;i<size;i++)
        {
            if (!fixedDofs.ContainsKey(i))
                residual+=Math.Pow((internalForce[i]-rhs[i])*scaled.Scale[i],2);
            work+=rhs[i]*u[i];
            energy2+=internalForce[i]*u[i];
        }
        double rel=Math.Sqrt(residual)/info.InitialResidual;
        bool ok=info.Converged && rel<1e-5 && work>0 && Math.Abs(energy2/work-1)<1e-6;
        if (sinePressure is null && transverse!=0) ok &= Math.Abs(reaction/transverse+1)<1e-5;
        return new(new(ok,size,info.Iterations,rel,w,info.Runtime.TotalMilliseconds),
            extension,u[Node(nx/2,ny/2)+2],reaction,work);
    }
}
