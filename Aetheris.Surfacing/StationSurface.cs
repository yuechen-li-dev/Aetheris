using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

/// <summary>Tensor interpolation on rectangular station grids. The authored
/// surface is the natural cubic interpolant, with no claim about unsampled data.</summary>
public static class StationSurface
{
    public static PanelConstruction Create(string id,Point3D[][] stations,
        IReadOnlyList<double>? stationsU=null,IReadOnlyList<double>? stationsV=null)
    {
        int n=stations.Length, m=n==0 ? 0 : stations[0].Length;
        if (n is <3 or >512 || m is <3 or >512 || n*m>131072 ||
            stations.Any(row=>row.Length!=m || row.Any(p=>!double.IsFinite(p.X+p.Y+p.Z))))
            throw new ArgumentException("Supply a rectangular grid of 3–512 finite stations per axis, at most 131072 points.");
        static Point3D[][] Transpose(Point3D[][] grid) => Enumerable.Range(0,grid[0].Length)
            .Select(j=>grid.Select(row=>row[j]).ToArray()).ToArray();
        var u=new Axis(n,stationsU);
        var v=new Axis(m,stationsV);
        var net=Transpose(Transpose(stations.Select(v.Interpolate).ToArray()).Select(u.Interpolate).ToArray());
        var spline=new BSplineSurfaceWithKnots(3,3,net,"UNSPECIFIED",false,false,false,
            u.Counts,v.Counts,u.Knots,v.Knots,"UNSPECIFIED");
        var result=HeightSurface.FromSpline(id,spline,SurfaceConstructionKind.StationGrid,"station-grid");
        var jets=new CubicSurfaceJets(spline);
        for(int i=0;i<n;i++)
        for(int j=0;j<m;j++)
        {
            var jet=jets.Evaluate(i==n-1 ? n-2 : i,j==m-1 ? m-2 : j,u.Knots[i],v.Knots[j]);
            if (!jet.Du.Cross(jet.Dv).TryNormalize(out _))
                throw new ArgumentException($"Singular station [{i},{j}]. Separate the rows and columns.");
            if (!((jet.Point-stations[i][j]).Length<=1e-6))
                throw new ArgumentException($"Interpolation failed at station [{i},{j}]. Check the coordinates.");
        }
        return result;
    }

    public static double[] Parameters(int count,IReadOnlyList<double>? values)
    {
        if(count is <3 or >512 || values!=null && values.Count!=count)
            throw new ArgumentException("Supply one parameter for each station, 3 to 512 in total.");
        var knots=values?.ToArray() ?? Enumerable.Range(0,count).Select(i=>i/(count-1d)).ToArray();
        if(knots[0]!=0 || knots[^1]!=1 || knots.Zip(knots.Skip(1),(a,b)=>b-a).Any(h=>!(h>=1e-8)))
            throw new ArgumentException("Use increasing station parameters from 0 to 1, spaced at least 1e-8 apart.");
        return knots;
    }

    // Each distinct interior knot corresponds to a station and a C2 join.
    // At station i the only nonzero coefficients are for poles i..i+2.
    // The two extra equations impose zero end moments. Factor once per
    // axis so adding more section curves does not repeat the basis solve.
    private sealed class Axis
    {
        internal readonly double[] Knots;
        internal readonly int[] Counts;
        private readonly double[] lower,upper,inverse;

        internal Axis(int n,IReadOnlyList<double>? values)
        {
            Knots=Parameters(n,values);
            Counts=[4,..Enumerable.Repeat(1,n-2),4];
            lower=new double[n+2];
            upper=new double[n+2];
            inverse=new double[n+2];
            var axis=new CubicSurfaceJets.Axis(Knots,Counts);
            Span<CubicSurfaceJets.Weight> w=stackalloc CubicSurfaceJets.Weight[4];
            void Factor(int i,double a,double b,double c)
            {
                lower[i]=a;
                inverse[i]=1/(b-a*upper[i-1]);
                upper[i]=c*inverse[i];
            }
            Factor(1,-Knots[2],Knots[2]+Knots[1],-Knots[1]);
            for(int i=1;i<n-1;i++)
            {
                axis.Basis(i,Knots[i],w);
                Factor(i+1,w[0].Value,w[1].Value,w[2].Value);
            }
            Factor(n,Knots[^2]-1,(1-Knots[^2])+(1-Knots[^3]),Knots[^3]-1);
        }

        internal Point3D[] Interpolate(Point3D[] samples)
        {
            int n=samples.Length;
            var poles=new Point3D[n+2];
            var origin=samples[0];
            poles[0]=origin;
            poles[^1]=samples[^1];
            for(int i=1;i<=n;i++)
            {
                var rhs=i==1 || i==n ? default : samples[i-1]-origin;
                poles[i]=origin+(rhs-(poles[i-1]-origin)*lower[i])*inverse[i];
            }
            for(int i=n;i>0;i--) poles[i]-=(poles[i+1]-origin)*upper[i];
            return poles;
        }
    }
}
