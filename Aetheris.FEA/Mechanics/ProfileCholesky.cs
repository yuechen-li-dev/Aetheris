using Aetheris.Sparse;

namespace Aetheris.FEA.Mechanics;

// Exact fill within the skyline of a reverse Cuthill-McKee ordering.
// Bounded admission keeps wide or large surfaces on the sparse IC path.
internal sealed class ProfileCholesky(int[] order,int[] start,double[][] rows) : ISpdPreconditioner
{
    public string Name => "RCM skyline Cholesky";

    internal static ProfileCholesky? TryCreate(CsrMatrix matrix)
    {
        int n=matrix.RowCount;
        if(n>40000) return null;
        int Degree(int i)=>matrix.RowOffsets[i+1]-matrix.RowOffsets[i];
        var seeds=Enumerable.Range(0,n).OrderBy(Degree);
        var order=new int[n];
        var seen=new bool[n];
        int end=0;
        foreach(int root in seeds)
        {
            if(seen[root]) continue;
            int begin=end;
            order[end++]=root;
            seen[root]=true;
            for(int k=begin;k<end;k++)
            {
                int row=order[k],first=end;
                for(int j=matrix.RowOffsets[row];j<matrix.RowOffsets[row+1];j++)
                {
                    int neighbor=matrix.ColumnIndices[j];
                    if(seen[neighbor] || matrix.Values[j]==0) continue;
                    seen[neighbor]=true;
                    order[end++]=neighbor;
                }
                Array.Sort(order,first,end-first,Comparer<int>.Create((a,b)=>
                    Degree(a)==Degree(b)?a.CompareTo(b):Degree(a).CompareTo(Degree(b))));
            }
        }
        Array.Reverse(order);
        var inverse=new int[n];
        for(int i=0;i<n;i++) inverse[order[i]]=i;
        var start=new int[n];
        long entries=0,work=0;
        for(int i=0;i<n;i++)
        {
            int row=order[i];
            start[i]=i;
            for(int j=matrix.RowOffsets[row];j<matrix.RowOffsets[row+1];j++)
                if(matrix.Values[j]!=0) start[i]=Math.Min(start[i],inverse[matrix.ColumnIndices[j]]);
            long width=i-start[i]+1;
            entries+=width;
            work+=width*width/2;
            if(entries>16000000 || work>6000000000L) return null;
        }
        var rows=new double[n][];
        for(int i=0;i<n;i++)
        {
            int row=order[i],lo=start[i];
            var current=rows[i]=new double[i-lo+1];
            for(int k=matrix.RowOffsets[row];k<matrix.RowOffsets[row+1];k++)
            {
                int j=inverse[matrix.ColumnIndices[k]];
                if(j>=lo && j<=i) current[j-lo]=matrix.Values[k];
            }
            for(int j=lo;j<=i;j++)
            {
                int first=Math.Max(lo,start[j]);
                var prior=rows[j];
                double v=current[j-lo]-Dot(current.AsSpan(first-lo,j-first),prior.AsSpan(first-start[j],j-first));
                if(!double.IsFinite(v) || i==j && v<=0) return null;
                current[j-lo]=i==j?Math.Sqrt(v):v/prior[^1];
            }
        }
        return new(order,start,rows);
    }

    static double Dot(ReadOnlySpan<double> x,ReadOnlySpan<double> y)
    {
        int size=System.Numerics.Vector<double>.Count,i=0;
        var acc=System.Numerics.Vector<double>.Zero;
        for(;i<=x.Length-size;i+=size)
            acc+=new System.Numerics.Vector<double>(x.Slice(i))*new System.Numerics.Vector<double>(y.Slice(i));
        double sum=System.Numerics.Vector.Sum(acc);
        for(;i<x.Length;i++) sum+=x[i]*y[i];
        return sum;
    }

    public double[] Apply(IReadOnlyList<double> residual)=>ISpdPreconditioner.Evaluate(this,residual);
    public void Apply(ReadOnlySpan<double> residual,Span<double> result)
    {
        var work=new double[order.Length];
        for(int i=0;i<order.Length;i++)
            work[i]=(residual[order[i]]-Dot(rows[i].AsSpan(0,i-start[i]),work.AsSpan(start[i],i-start[i])))/rows[i][^1];
        for(int i=order.Length-1;i>=0;i--)
        {
            double v=result[order[i]]=work[i]/rows[i][^1];
            for(int j=start[i];j<i;j++) work[j]-=v*rows[i][j-start[i]];
        }
    }
}
