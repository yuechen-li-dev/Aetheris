using Aetheris.Kernel.Core.Brep;

namespace Aetheris.Surfacing;

public sealed record ChartOutline(string Id,OutlineVertex[] Vertices);

public sealed partial class ProjectedTrim
{
    // The outline lives in the authored station chart. It is not a parallel
    // projection onto a height graph. Lift each wire once and share its edges.
    internal static (ProjectedTrim,BrepBody) Partition(PanelConstruction surface,IReadOnlyList<ChartOutline> paths)
    {
        if (surface.StationChart is not { } chart || surface.Support.BSplineSurfaceWithKnots is not { } spline)
            throw new ArgumentException("chartBoundary needs a depthRows surface.");
        if (paths.Count is <1 or >64 || paths.Sum(p=>p.Vertices.Length)>4096)
            throw new ArgumentException("Use a boundary and up to 63 inserts with at most 4096 vertices in total.");
        var pieces=new List<ProjectedTrim>();
        foreach(var path in paths)
        {
            var ring=path.Vertices;
            ValidatePolygon(ring);
            if (ring.Any(p=>p.X<=chart.X+eps || p.Y<=chart.Y+eps ||
                p.X>=chart.X+chart.W-eps || p.Y>=chart.Y+chart.H-eps))
                throw new ArgumentException($"Keep {path.Id} strictly within the chart.");
            bool ContainsPoint(ProjectedTrim trim,OutlineVertex p) =>
                trim.Contains((p.X-chart.X)/chart.W,(p.Y-chart.Y)/chart.H);
            for(int i=0;i<pieces.Count;i++)
            {
                var other=paths[i];
                if (ContainsPoint(pieces[i],ring[0])!=(i==0) || Intersects(ring,other.Vertices))
                    throw new ArgumentException($"Keep {path.Id} inside the boundary and clear of {other.Id}.");
            }
            var part=Clip(spline,path.Id,"UV",ring,true,chart:chart);
            for(int i=1;i<pieces.Count;i++)
                if (ContainsPoint(part,paths[i].Vertices[0]))
                    throw new ArgumentException($"{path.Id} encloses {paths[i].Id}. Use separate inserts.");
            pieces.Add(part);
        }
        var outer=pieces[0];
        var holes=pieces.Skip(1).Select(t=>t.Segments.Reverse()
            .Select(SurfacePatchBrepMaterializer.ReverseSegment).ToArray()).ToArray();
        var skin=new ProjectedTrim(outer.Evidence with { WireCount=pieces.Count },outer.Segments)
            { Inserts=holes, Mask=outer.Mask };
        return (outer,SurfacePatchBrepMaterializer.Partition(spline,[skin,..pieces.Skip(1)]));
    }

    private static bool Intersects(OutlineVertex[] a,OutlineVertex[] b)
    {
        static bool Separate(double a,double b,double c,double d)=>
            Math.Max(Math.Min(a,b),Math.Min(c,d))>Math.Min(Math.Max(a,b),Math.Max(c,d))+eps;
        static bool SameSide(OutlineVertex p,OutlineVertex q,OutlineVertex r,OutlineVertex s)
        {
            var a=Cross(p,q,r); var b=Cross(p,q,s); var tol=Distance(p,q)*eps;
            return Math.Min(a,b)>tol || Math.Max(a,b)<-tol;
        }
        for(int i=0;i<a.Length;i++)
        for(int j=0;j<b.Length;j++)
        {
            var p=a[i]; var q=a[(i+1)%a.Length]; var r=b[j]; var s=b[(j+1)%b.Length];
            if (!Separate(p.X,q.X,r.X,s.X) && !Separate(p.Y,q.Y,r.Y,s.Y)
                && !SameSide(p,q,r,s) && !SameSide(r,s,p,q)) return true;
        }
        return false;
    }
}
