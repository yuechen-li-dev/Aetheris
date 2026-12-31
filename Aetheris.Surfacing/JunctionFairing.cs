using Aetheris.Sparse;

namespace Aetheris.Surfacing;

// The first three rows at each boundary are hard constraints. Only the
// interior ordinates enter the solve. A graph keeps its projection regular
// independently of the solver. All distances in the objective are scaled
// by one geometric-mean span, so refining one axis does not change units.
internal sealed class JunctionFairing
{
    private sealed class Axis
    {
        private readonly CubicSurfaceJets.Axis basis;
        private readonly double[] knots;
        public readonly double[,,] Gram;

        public Axis(int count,double length)
        {
            int spans=count-3;
            knots=Enumerable.Range(0,spans+1).Select(i=>(double)i/spans).ToArray();
            basis=new(knots,[4,..Enumerable.Repeat(1,spans-1),4]);
            Gram=new double[4,count,count];
            // Four Gauss points integrate products of two cubics exactly.
            ReadOnlySpan<double> sites=[-.8611363115940526,-.3399810435848563,.3399810435848563,.8611363115940526];
            ReadOnlySpan<double> weights=[.3478548451374539,.6521451548625461,.6521451548625461,.3478548451374539];
            Span<CubicSurfaceJets.Weight> a=stackalloc CubicSurfaceJets.Weight[4];
            Span<CubicSurfaceJets.Weight> b=stackalloc CubicSurfaceJets.Weight[4];
            Span<CubicSurfaceJets.Weight> w=stackalloc CubicSurfaceJets.Weight[4];
            Span<double> d=stackalloc double[4];
            for(int k=0;k<spans;k++)
            {
                basis.Basis(k,knots[k],a);
                basis.Basis(k,knots[k+1],b);
                for(int q=0;q<4;q++)
                {
                    basis.Basis(k,SurfaceReview.At(knots,k,(sites[q]+1)/2),w);
                    for(int order=0;order<=3;order++)
                    {
                        double scale=weights[q]/(2*spans*Math.Pow(length,2*order));
                        for(int i=0;i<4;i++)
                            d[i]=order switch {0=>w[i].Value,1=>w[i].First,2=>w[i].Second,
                                _=>(b[i].Second-a[i].Second)*spans};
                        for(int i=0;i<4;i++)
                        for(int j=0;j<4;j++)
                            Gram[order,k+i,k+j]+=d[i]*d[j]*scale;
                    }
                }
            }
        }

        public double[] At(double t)
        {
            var values=new double[knots.Length+2];
            Span<CubicSurfaceJets.Weight> w=stackalloc CubicSurfaceJets.Weight[4];
            int first=basis.Basis(CubicSurfaceJets.SpanAt(knots,t),t,w);
            for(int i=0;i<4;i++) values[first+i]=w[i].Value;
            return values;
        }
    }

    private readonly Axis u,v;
    private readonly int nu,nv;
    private readonly double[][] boundary;
    private readonly List<(double[] U,double[] V,double Height)> guides=[];

    internal JunctionFairing(double[][] net,double width,double height,double[][] targets)
        : this(net,width,height,targets.SelectMany((row,i)=>row.Select((z,j)=>
            ((i+1d)/(targets.Length+1),(j+1d)/(row.Length+1),z)))) { }

    internal JunctionFairing(double[][] net,double width,double height,
        IEnumerable<(double U,double V,double Height)> targets)
    {
        boundary=net;
        nu=net.Length;
        nv=net[0].Length;
        double unit=Math.Sqrt(width/(nu-3)*(height/(nv-3)));
        u=new(nu,width/unit);
        v=new(nv,height/unit);
        foreach(var g in targets) guides.Add((u.At(g.U),v.At(g.V),g.Height));
    }

    public double[][] Solve(int order,double attraction)
    {
        // NaN identifies the unknowns. A polygon can lock additional
        // controls anywhere inside the outer three rows.
        int count=0;
        var indices=new int[nu,nv];
        for(int i=0;i<nu;i++)
        for(int j=0;j<nv;j++)
            indices[i,j]=double.IsNaN(boundary[i][j]) ? count++ : -1;
        var matrix=new SparseBuilder(count,count);
        var rhs=new double[count];

        // Integrate the squared Hessian or third derivative tensor. Mixed
        // components have multiplicity two or three respectively.
        for(int i=3;i<nu-3;i++)
        for(int j=3;j<nv-3;j++)
        {
            int row=indices[i,j];
            if (row<0) continue;
            if (attraction>0)
                foreach(var g in guides) rhs[row]+=g.U[i]*g.V[j]*g.Height*attraction/guides.Count;
            for(int a=i-3;a<=i+3;a++)
            for(int b=j-3;b<=j+3;b++)
            {
                double value=0;
                for(int k=0;k<=order;k++)
                    value+=(k==0 || k==order ? 1 : order)*u.Gram[k,i,a]*v.Gram[order-k,j,b];
                if (attraction>0)
                    foreach(var g in guides) value+=g.U[i]*g.V[j]*g.U[a]*g.V[b]*attraction/guides.Count;
                if (indices[a,b]>=0)
                    matrix.Add(row,indices[a,b],value);
                else rhs[row]-=value*boundary[a][b];
            }
        }
        var result=boundary.Select(row=>row.ToArray()).ToArray();
        var solution=new double[count];
        SparseCholesky.Factor(matrix.Freeze()).Solve(rhs,solution);
        for(int i=3;i<nu-3;i++)
        for(int j=3;j<nv-3;j++) if (indices[i,j]>=0) result[i][j]=solution[indices[i,j]];
        return result;
    }
}
