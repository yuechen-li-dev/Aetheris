using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public sealed partial class ProjectedTrim
{
    internal BSplineSurfaceWithKnots? RecessedSupport { get; private set; }

    // Two clamped restrictions of one height net can have identical boundary
    // poles but slightly different one-sided normals after decimal rounding.
    // Give an identical boundary one offset row before fitting any trim.
    // The ordinary fold and displacement checks still use each original law.
    internal sealed class OffsetSeams
    {
        private readonly Dictionary<(double,Point3D,Point3D),(Point3D[] Source,double[] Knots,Point3D[] Target)> rows=new();

        internal void Share(BSplineSurfaceWithKnots master,Point3D[][] poles,double depth)
        {
            int lastU=poles.Length-1,lastV=poles[0].Length-1;
            void Boundary(int count,IReadOnlyList<double> knots,Func<int,(int,int)> index)
            {
                var keys=Enumerable.Range(0,count).Select(index).ToArray();
                var line=keys.Select(k=>master.ControlPoints[k.Item1][k.Item2]).ToArray();
                var key=(depth,line[0],line[^1]);
                if (!rows.TryGetValue(key,out var prior))
                {
                    rows[key]=(line,knots.ToArray(),keys.Select(k=>poles[k.Item1][k.Item2]).ToArray());
                    return;
                }
                if (!line.SequenceEqual(prior.Source) || !knots.SequenceEqual(prior.Knots)) return;
                for(int i=0;i<count;i++)
                {
                    var (u,v)=keys[i];
                    if ((poles[u][v]-prior.Target[i]).Length>2e-7)
                        throw new ArgumentException("Offset seam separates. Match the skin normals before adding thickness.");
                    poles[u][v]=prior.Target[i];
                }
            }
            foreach(var u in new[]{0,lastU}) Boundary(lastV+1,master.KnotValuesV,i=>(u,i));
            foreach(var v in new[]{0,lastV}) Boundary(lastU+1,master.KnotValuesU,i=>(i,v));
        }
    }

    internal static ProjectedTrim Project(BSplineSurfaceWithKnots master,string id,string plane,
        IReadOnlyList<OutlineVertex> vertices,bool inside,PeriodicOutline? outline,double recess,bool sameSense,OffsetSeams? seams=null)
    {
        if (recess==0) return Clip(master,id,plane,vertices,inside,outline);
        if (master.DegreeU!=3 || master.DegreeV!=3 || master.KnotMultiplicitiesU.Skip(1).SkipLast(1).Any(m=>m!=1)
            || master.KnotMultiplicitiesV.Skip(1).SkipLast(1).Any(m=>m!=1))
            throw new ArgumentException("Recess requires a C2 bicubic master with simple internal knots.");
        var original=new CubicSurfaceJets(master);
        var us=HeightSurface.Greville(3,master.KnotValuesU,master.KnotMultiplicitiesU);
        var vs=HeightSurface.Greville(3,master.KnotValuesV,master.KnotMultiplicitiesV);
        Vector3D Offset(double u,double v)
        {
            var p=original.Evaluate(u,v);
            if (!p.Du.Cross(p.Dv).TryNormalize(out var normal))
                throw new ArgumentException("Recess requires a regular master.");
            return normal*(sameSense ? -recess : recess);
        }
        // Tensor interpolation of displacement, preserving the knot layout and
        // boundary correspondence. Clamping makes boundary rows independent.
        var offsets=us.Select(u=>vs.Select(v=>Offset(u,v)).ToArray()).ToArray();
        Solve(us,master.KnotValuesU,master.KnotMultiplicitiesU,offsets,false);
        Solve(vs,master.KnotValuesV,master.KnotMultiplicitiesV,offsets,true);
        var poles=master.ControlPoints.Select((row,i)=>row.Select((p,j)=>p+offsets[i][j]).ToArray()).ToArray();
        seams?.Share(master,poles,recess);
        var result=new BSplineSurfaceWithKnots(3,3,poles,"UNSPECIFIED",false,false,false,
            master.KnotMultiplicitiesU,master.KnotMultiplicitiesV,master.KnotValuesU,master.KnotValuesV,"UNSPECIFIED");
        var trim=Clip(master,id,plane,vertices,inside,outline,result);
        var fitted=new CubicSurfaceJets(result);
        double peak=0;
        void Check(double u,double v)
        {
            var p=original.Evaluate(u,v);
            var q=fitted.Evaluate(u,v);
            if (!(p.Du.Cross(p.Dv).Dot(q.Du.Cross(q.Dv))>0 && p.Du.Dot(q.Du)>0 && p.Dv.Dot(q.Dv)>0))
                throw new ArgumentException("Recess folds the retained surface. Reduce recess or ease the local curvature.");
            peak=Math.Max(peak,(q.Point-(p.Point+Offset(u,v))).Length);
        }
        static IEnumerable<double> Samples(IReadOnlyList<double> knots)
        {
            for(int i=1;i<knots.Count;i++)
                for(int j=0;j<4;j++) yield return SurfaceReview.At(knots,i-1,j/4d);
            yield return 1;
        }
        var ys=Samples(master.KnotValuesV).ToArray();
        foreach(var u in Samples(master.KnotValuesU))
        foreach(var v in ys)
            if (trim.Contains(u,v)) Check(u,v);
        foreach(var edge in trim.Segments)
        foreach(var t in Samples(edge.Curve.KnotValues))
        {
            var uv=edge.Trace.Evaluate(t);
            Check(Math.Clamp(uv.U,0,1),Math.Clamp(uv.V,0,1));
        }
        if (!(peak<=.01))
            throw new ArgumentException(FormattableString.Invariant($"Recess misses its normal target by {peak:G5} mm (limit 0.01 mm). Refine the master or reduce recess."));
        trim.RecessedSupport=result;
        trim.Evidence=trim.Evidence with { RecessMm=recess, MaximumRecessResidualMm=peak };
        return trim;
    }

    private static void Solve(double[] sites,IReadOnlyList<double> knots,IReadOnlyList<int> counts,Vector3D[][] data,bool transpose)
    {
        // Greville collocation has nonzero diagonal and bandwidth at most three.
        int n=sites.Length, columns=transpose ? data.Length : data[0].Length;
        var axis=new CubicSurfaceJets.Axis(knots,counts);
        var matrix=new double[n,n];
        Span<CubicSurfaceJets.Weight> basis=stackalloc CubicSurfaceJets.Weight[4];
        for(int i=0;i<n;i++)
        {
            int first=axis.Basis(CubicSurfaceJets.SpanAt(knots,sites[i]),sites[i],basis);
            for(int j=0;j<4;j++) matrix[i,first+j]=basis[j].Value;
        }
        ref Vector3D Entry(int i,int j)
        {
            if(transpose) return ref data[j][i];
            return ref data[i][j];
        }
        for(int i=0;i<n;i++)
        {
            if (!(matrix[i,i]>1e-10)) throw new ArgumentException("Recess interpolation is ill-conditioned. Spread the support knots.");
            for(int j=i+1;j<Math.Min(i+4,n);j++)
            {
                var scale=matrix[j,i]/matrix[i,i];
                for(int k=i+1;k<Math.Min(i+4,n);k++) matrix[j,k]-=scale*matrix[i,k];
                for(int k=0;k<columns;k++) Entry(j,k)-=Entry(i,k)*scale;
            }
        }
        for(int i=n-1;i>=0;i--)
        for(int k=0;k<columns;k++)
        {
            for(int j=i+1;j<Math.Min(i+4,n);j++) Entry(i,k)-=Entry(j,k)*matrix[i,j];
            Entry(i,k)*=1/matrix[i,i];
        }
    }
}
