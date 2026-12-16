using Aetheris.Sparse;

namespace Aetheris.FEA.Mechanics.Layered;

internal sealed class PlateSolveException(PcgResult result):InvalidOperationException(result.Status.ToString())
{
    public PcgResult Result {get;}=result;
}

internal static class PlateSystem
{
    internal static (CsrMatrix Matrix,double[] Rhs,double[] X,PcgResult Solved,double[] U,int[] Index,double[] Scale,int[] Active)
        SolvePlateSystem(SparseBuilder k,double[] load,int firstFree,MechanicsSolveOptions? options=null,List<double>? history=null)
    {
        int size=load.Length;
        // Eliminate only the clamp and nodes without material support. Keep tiny supported modes.
        var active=Enumerable.Range(firstFree,size-firstFree).Where(i=>k.Rows[i].Count!=0).ToArray();
        var index=new int[size];
        Array.Fill(index,-1);
        var scale=new double[size];
        int n=active.Length;
        var rhs=new double[n];
        var offsets=new int[n+1];
        for(int i=0;i<n;i++)
        {
            int a=active[i];
            index[a]=i;
            if (!k.Rows[a].TryGetValue(a,out var diagonal) || !(diagonal>0 && double.IsFinite(diagonal)))
                throw new InvalidOperationException("Degenerate plate support. Check the geometry and change the grid resolution.");
            scale[a]=1/Math.Sqrt(diagonal);
            rhs[i]=load[a]*scale[a];
        }
        var entries=new List<double>();
        var cols=new List<int>();
        for(int i=0;i<n;i++)
        {
            int a=active[i];
            foreach(var (b,val) in k.Rows[a])
            {
                if (index[b]<0) continue;
                cols.Add(index[b]);
                entries.Add(val*(scale[a]*scale[b]));
            }
            offsets[i+1]=entries.Count;
        }
        var matrix=CsrMatrix.FromArrays(n,offsets,cols.ToArray(),entries.ToArray());
        var xsol=new double[n];
        var solved=new PcgSolver(n).Solve(matrix.Multiply,rhs,xsol,relativeTolerance:options?.RelativeResidualTolerance??1e-8,maximumIterations:options?.MaximumIterations??15000,observe:history==null?null:s=>history.Add(s.Residual));
        options?.ObserveSolve?.Invoke(matrix,rhs,xsol);
        if (!solved.Converged) throw new PlateSolveException(solved);
        var u=new double[size];
        for(int i=0;i<n;i++) u[active[i]]=xsol[i]*scale[active[i]];
        return (matrix,rhs,xsol,solved,u,index,scale,active);
    }
}
