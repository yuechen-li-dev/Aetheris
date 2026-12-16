using Aetheris.FEA.Mechanics;

// Cylindrical bending of a simply supported strip, unit sinusoidal pressure on the top.
// nu=0, k=pi/L. Solve one Fourier mode in x and discretize only z. This isolates
// thickness kinematics from in-plane mesh errors or a fitted shear correction.
internal static class LayerStrip
{
    public static void Run()
    {
        const double h=.005;
        // The last case deliberately stresses the short-wavelength limit.
        foreach (double ratio in new[]{20.0, 4.0}) Compare(ratio,h);
    }

    static void Compare(double ratio, double h)
    {
        double k=Math.PI/(ratio*h);
        Console.WriteLine($"Strip L/t={ratio}: contrast, equivalent, piecewise U, both 1/ply, both 32/ply, both 64/ply, exact (m/Pa)");
        foreach (int contrast in new[]{1,10,100,1000})
        {
            var skin=Ply.Iso(.0005,70e9,0);
            var core=Ply.Iso(.004,70e9/contrast,0);
            Ply[] stack=[skin,core,skin];
            var c=PlateElement.Section(stack);
            double equivalent=1/(c[3,3]*Math.Pow(k,4))+1/(c[6,6]*k*k);
            double zig=Compliance(stack,k,1,false);
            double coarse=Compliance(stack,k,1,true);
            double mid=Compliance(stack,k,32,true);
            double fine=Compliance(stack,k,64,true);
            double exact=Exact(stack,k);
            Console.WriteLine($"{contrast},{equivalent:G9},{zig:G9},{coarse:G9},{mid:G9},{fine:G9},{exact:G9}   errors: {equivalent/exact-1:P3}, {zig/exact-1:P3}, {coarse/exact-1:P3}");
            if (!(Math.Abs(mid/fine-1)<.001 && Math.Abs(fine/exact-1)<.0005 && zig<=coarse*1.000001 && coarse<=mid*1.000001 &&
                mid<=fine*1.000001 && (ratio!=20 || contrast!=1 || Math.Abs(equivalent/exact-1)<.01) &&
                (contrast!=1000 || Math.Abs(zig/fine-1)<Math.Abs(equivalent/fine-1))))
                throw new Exception("Layered strip convergence or nesting failed");
        }
    }

    // Independent continuum state transfer. Propagate [kU,kW,T/E0,N/E0] in k*z,
    // where T and N are the shear and normal tractions. Both start at zero.
    // exp(A*k*h) by Taylor series is well conditioned for the short transfers here.
    private static double Exact(Ply[] plies, double k)
    {
        double e0=plies[0].Ex;
        double[] Transfer(double[] state)
        {
            foreach (var p in plies)
            {
                double[] term=(double[])state.Clone();
                for (int m=1;m<=32;m++)
                {
                    double dz=p.H*k/m;
                    term=[dz*(term[2]*e0/p.Gxz-term[1]), dz*term[3]*e0/p.Ex,
                          dz*term[0]*p.Ex/e0, dz*term[2]];
                    for (int j=0;j<4;j++) state[j]+=term[j];
                }
            }
            return state;
        }
        var a=Transfer([1,0,0,0]);
        var b=Transfer([0,1,0,0]);
        // Choose bottom displacement for T_top=0, N_top=1 Pa.
        return (a[2]*b[1]-b[2]*a[1])/(a[2]*b[3]-b[2]*a[3])/(e0*k);
    }

    // u = U(z) cos(k x), w = W(z) sin(k x). Piecewise-linear continuous U.
    // Shared W gives a layerwise slope model. Independent W nodes add thickness strain.
    private static double Compliance(Ply[] plies, double k, int subdivisions, bool stretch)
    {
        int n=plies.Length*subdivisions;
        int size=stretch ? 2*(n+1) : n+2;
        int U(int i)=>stretch ? 2*i : i;
        int W(int i)=>stretch ? 2*i+1 : n+1;
        var matrix=new SparseSymmetricMatrix(size);
        var force=new double[size];
        force[W(n)]=1;
        double g=1/Math.Sqrt(3);
        for(int j=0;j<n;j++)
        {
            var p=plies[j/subdivisions];
            var dz=p.H/subdivisions;
            int[] map=[U(j),W(j),U(j+1),W(j+1)];
            foreach(double z in new[]{-g,g})
            {
                double left=(1-z)/2, right=(1+z)/2;
                double[] ex=[-k*left,0,-k*right,0];
                double[] ez=[0,-1/dz,0,1/dz];
                double[] shear=[-1/dz,k*left,1/dz,k*right];
                for(int a=0;a<4;a++)
                for(int b=0;b<4;b++)
                    matrix.Add(map[a],map[b],dz/2*(p.Ex*(ex[a]*ex[b]+ez[a]*ez[b])+p.Gxz*shear[a]*shear[b]));
            }
        }
        var eq=SymmetricDiagonalScaling.Create(matrix,force);
        var (x,info)=PreconditionedConjugateGradient.Solve(eq.Matrix,eq.RightHandSide,
            new JacobiPreconditioner(eq.Matrix),1e-10,10000);
        var sol=eq.Recover(x);
        var norm=Math.Sqrt(matrix.Multiply(sol).Select((v,i)=>Math.Pow(v-force[i],2)).Sum());
        if (!info.Converged || !(norm<1e-5 && sol[W(n)]>0))
            throw new Exception($"Layer solve failed, residual {norm}");
        return sol[W(n)];
    }
}
