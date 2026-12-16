using Aetheris.Sparse;

internal static partial class Perforated
{
    sealed partial class LocalMesh
    {
        internal sealed class Warpage(int order)
        {
            const double h=H/2;
            internal readonly PlateMesh.Warpage Kernel=new(Model,order);
            public readonly double[][] Hoop=Enumerable.Range(0,(order-1)/2).Select(_=>new double[Samples]).ToArray();
            public double Ms,Residual,DirectError,CheckMs;
            public int Dof,Iterations;
            // Under uniform curvature and zero projected shear, Poisson
            // contraction is purely quadratic. Higher modes must remain zero
            // even for a partially integrated rectangle and a rigid tilt.
            internal void BendingPatch()
            {
                Cell cell=new(-.001,Radius-.0007,.002,.0012);
                foreach(var rule in new[]{null,OutsideCircle(cell)})
                {
                    var block=Kernel.Element(cell,rule);
                    const double kx=2.0,ky=-.35;
                    double a2=-Lambda/(Lambda+2*Mu)*h*h*(kx+ky)/3;
                    double[] plate=new double[12];
                    for(int j=0;j<4;j++)
                    {
                        double x=j%2*cell.Dx,y=j/2*cell.Dy;
                        plate[3*j]=.005*x-.002*y-(kx*x*x+ky*y*y)/2;
                        plate[3*j+1]=kx*x-.005;
                        plate[3*j+2]=ky*y+.002;
                    }
                    for(int i=0;i<4*Kernel.Count;i++)
                    {
                        double residual=0;
                        for(int j=0;j<4;j++) residual+=block.K[i,j*Kernel.Count]*a2;
                        for(int j=0;j<12;j++) residual-=block.Drive[i,j]*plate[j];
                        if(!(Math.Abs(residual)<1e-10*Math.Abs(a2)))
                            throw new Exception($"Uniform bending excited mode {i%Kernel.Count}");
                    }
                }
            }

            internal void Check(PlateMesh mesh,Tile[] owners,RimRun rim,PlateMesh.State state)
            {
                var clock=System.Diagnostics.Stopwatch.StartNew();
                var field=new PlaneComponents[Hoop.Length];
                for(int i=0;i<Samples;i++)
                {
                    double c=Math.Cos(Angle(i)),s=Math.Sin(Angle(i));
                    var t=owners[i];
                    Kernel.Stress(mesh.Bounds(t),state.Nodes[t],Radius*c,rim.CenterY+Radius*s,field);
                    for(int j=0;j<field.Length;j++) Hoop[j][i]=field[j].Along(-s,c)/1e6;
                }
                var matrix=Kernel.Matrix;
                Dof=matrix.RowCount;
                Iterations=Kernel.Solver.Iterations;
                Residual=Kernel.Solver.RelativeResidual;
                Ms=Kernel.Runtime.TotalMilliseconds+clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                var direct=Direct(matrix,Kernel.Rhs);
                var sol=Kernel.Scaled;
                DirectError=Math.Sqrt(sol.Zip(direct.X,(a,b)=>(a-b)*(a-b)).Sum()/Dot(direct.X,direct.X));
                CheckMs=clock.Elapsed.TotalMilliseconds;
                if(!(direct.Residual<=1e-7 && DirectError<1e-5 && Residual<=1e-8))
                    throw new Exception($"Enrichment solve failed {Residual} {direct.Residual} {DirectError}");
            }
        }
    }
}
