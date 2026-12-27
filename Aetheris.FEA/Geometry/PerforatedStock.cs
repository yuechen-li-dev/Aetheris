using Aetheris.Continuum.Boundaries;
using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Geometry;

// A disk is a capsule with a zero-length spine. All dimensions are in the analysis frame.
public sealed record ThroughOpening(string Name, Point3D Center, double Radius, Vector3D HalfSpine)
{
    internal double Distance(Point3D p)
    {
        var d=new Vector3D(p.X-Center.X,p.Y-Center.Y,0);
        double t=HalfSpine.LengthSquared==0?0:Math.Clamp(d.Dot(HalfSpine)/HalfSpine.LengthSquared,-1,1);
        return (d-HalfSpine*t).Length-Radius;
    }

    internal bool Intersects(ThroughOpening other)
    {
        double gap=Math.Min(Math.Min(Distance(other.Center+other.HalfSpine),Distance(other.Center-other.HalfSpine))-other.Radius,
            Math.Min(other.Distance(Center+HalfSpine),other.Distance(Center-HalfSpine))-Radius);
        if(gap<=1e-10) return true;
        double cross=HalfSpine.Cross(other.HalfSpine).Z;
        var d=other.Center-Center;
        return cross!=0 && Math.Abs(d.Cross(HalfSpine).Z)<=Math.Abs(cross) && Math.Abs(d.Cross(other.HalfSpine).Z)<=Math.Abs(cross);
    }

    internal static string? Check(BoundingBox3D b,IReadOnlyList<ThroughOpening> cuts)
    {
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<cuts.Count;i++)
        {
            var c=cuts[i];
            if(!names.Add(c.Name)) return $"Duplicate opening name '{c.Name}'.";
            double dx=c.Radius+Math.Abs(c.HalfSpine.X),dy=c.Radius+Math.Abs(c.HalfSpine.Y);
            if(!(c.Radius>0 && c.Center.X-dx>b.Min.X && c.Center.X+dx<b.Max.X &&
                c.Center.Y-dy>b.Min.Y && c.Center.Y+dy<b.Max.Y)) return $"Keep opening '{c.Name}' strictly inside the stock.";
            for(int j=0;j<i;j++) if(c.Intersects(cuts[j]))
                return $"Leave material between '{c.Name}' and '{cuts[j].Name}'.";
        }
        return null;
    }
}

internal sealed class PerforatedStock(RegionId id,BoundingBox3D bounds,IReadOnlyList<ThroughOpening> cuts)
    : IContinuumRegion, IBoundsClassificationCapability,IPlanarBoundaryDomainCapability,ISurfaceSidesCapability
{
    readonly AxisAlignedBoxRegion box=new(id,bounds);
    public RegionId Id=>box.Id;
    public BoundingBox3D Bounds=>box.Bounds;
    public ContinuumPointClassification Classify(Point3D point,double tolerance=1e-9)
    {
        var state=box.Classify(point,tolerance);
        if(state==ContinuumPointClassification.Outside) return state;
        foreach(var cut in cuts)
        {
            double distance=cut.Distance(point);
            if(distance < -tolerance) return ContinuumPointClassification.Outside;
            if(distance<=tolerance) state=ContinuumPointClassification.Boundary;
        }
        return state;
    }

    public ContinuumBoundsClassification ClassifyBounds(BoundingBox3D cell,double tolerance=1e-9)
    {
        var state=box.ClassifyBounds(cell,tolerance);
        if(state!=ContinuumBoundsClassification.Inside) return state;
        var span=cell.Max-cell.Min;
        double reach=Math.Sqrt(span.X*span.X+span.Y*span.Y)*.5+tolerance;
        foreach(var cut in cuts)
        {
            double distance=cut.Distance(cell.Min+span*.5);
            if(distance < -reach) return ContinuumBoundsClassification.Outside;
            if(distance<=reach) state=ContinuumBoundsClassification.Cut;
        }
        return state;
    }

    public IReadOnlyList<SurfaceSide> SidesNear(BoundingBox3D cell)
    {
        var b=box.Bounds;var span=cell.Max-cell.Min;var sides=new List<SurfaceSide>();
        void Face(double at,double low,double high,Func<Point3D,double> along){if(at>=low&&at<=high)sides.Add(new(p=>along(p)-at,true));}
        Face(b.Min.X,cell.Min.X,cell.Max.X,p=>p.X);Face(b.Max.X,cell.Min.X,cell.Max.X,p=>p.X);
        Face(b.Min.Y,cell.Min.Y,cell.Max.Y,p=>p.Y);Face(b.Max.Y,cell.Min.Y,cell.Max.Y,p=>p.Y);
        Face(b.Min.Z,cell.Min.Z,cell.Max.Z,p=>p.Z);Face(b.Max.Z,cell.Min.Z,cell.Max.Z,p=>p.Z);
        double reach=Math.Sqrt(span.X*span.X+span.Y*span.Y)*.5;
        foreach(var cut in cuts)if(Math.Abs(cut.Distance(cell.Min+span*.5))<=reach)sides.Add(new(cut.Distance,false));
        return sides;
    }

    public bool TryResolvePlanarBoundary(string path,string? faceId,out PlanarBoundaryDomain domain)
    {
        if(!box.TryResolvePlanarBoundary(path,faceId,out domain)) return false;
        if(Math.Abs(domain.OutwardNormal.Z)>.5)
            throw new NotSupportedException("Select a side face. Distributed loading on a multiply trimmed cap needs trimmed-face quadrature.");
        return true;
    }
}
