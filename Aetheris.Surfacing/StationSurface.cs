using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

/// <summary>Tensor interpolation on uniformly indexed stations. The authored
/// surface is the natural cubic interpolant, with no claim about unsampled data.</summary>
public static class StationSurface
{
    public static PanelConstruction Create(string id,Point3D[][] stations)
    {
        int n=stations.Length, m=n==0 ? 0 : stations[0].Length;
        if (n is <3 or >512 || m is <3 or >512 || n*m>131072 ||
            stations.Any(row=>row.Length!=m || row.Any(p=>!double.IsFinite(p.X+p.Y+p.Z))))
            throw new ArgumentException("Supply a rectangular grid of 3–512 finite stations per axis, at most 131072 points.");
        static Point3D[][] Transpose(Point3D[][] grid) => Enumerable.Range(0,grid[0].Length)
            .Select(j=>grid.Select(row=>row[j]).ToArray()).ToArray();
        var net=Transpose(Transpose(stations.Select(Interpolate).ToArray()).Select(Interpolate).ToArray());
        static int[] Counts(int n)=>[4,..Enumerable.Repeat(1,n-2),4];
        static double[] Knots(int n)=>Enumerable.Range(0,n).Select(i=>i/(n-1d)).ToArray();
        var spline=new BSplineSurfaceWithKnots(3,3,net,"UNSPECIFIED",false,false,false,
            Counts(n),Counts(m),Knots(n),Knots(m),"UNSPECIFIED");
        var result=HeightSurface.FromSpline(id,spline,SurfaceConstructionKind.StationGrid,"station-grid");
        var jets=new CubicSurfaceJets(spline);
        for(int i=0;i<n;i++)
        for(int j=0;j<m;j++)
        {
            var jet=jets.Evaluate(i/(n-1d),j/(m-1d));
            if (!jet.Du.Cross(jet.Dv).TryNormalize(out _))
                throw new ArgumentException($"Singular station [{i},{j}]. Separate the rows and columns.");
            if (!((jet.Point-stations[i][j]).Length<=1e-6))
                throw new ArgumentException($"Interpolation failed at station [{i},{j}]. Check the coordinates.");
        }
        return result;
    }

    // Solve C[i-1]+4C[i]+C[i+1]=6P[i] with zero end moments, then
    // insert the two end knots to obtain the clamped STEP representation.
    private static Point3D[] Interpolate(Point3D[] samples)
    {
        int last=samples.Length-1;
        var c=samples.Select(p=>new Vector3D(p.X,p.Y,p.Z)).ToArray();
        var upper=new double[last];
        for(int i=1;i<last;i++)
        {
            upper[i]=1/(4-upper[i-1]);
            c[i]=(c[i]*6-c[i-1])*upper[i];
        }
        for(int i=last-1;i>0;i--) c[i]-=c[i+1]*upper[i];
        static Point3D P(Vector3D v)=>new(v.X,v.Y,v.Z);
        return [samples[0],P((c[0]*2+c[1])*(1d/3)),..c[1..last].Select(P),
            P((c[last]*2+c[last-1])*(1d/3)),samples[last]];
    }
}
