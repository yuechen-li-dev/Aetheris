using Aetheris.FEA.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.FEA.Firmament;

internal static class StockBinding
{
    // Consume the existing resolved Compose operations. No second profile or slot parser.
    internal static string? Compose(string source,string name,List<ThroughOpening> openings,out BoundingBox3D bounds)
    {
        bounds=default;
        var parsed=PrismaticProfileCompositionParser.Parse(source);
        var f=parsed.Feature;
        if(f==null || parsed.Diagnostics.Count>0) return string.Join(", ",parsed.Diagnostics);
        if(f.Name!=name || f.Placement.IsExplicit || f.Frame!="XY" || f.Axis!="+Z" || f.Hollow!=null ||
           f.Operations.Count==0 || f.Operations.Any(op=>op.DraftRadians!=0) || f.FaceHoles.Count>0 ||
           f.MaterialOffsets?.Count>0 || f.ConstructionPlaneBlindDrills?.Count>0 ||
           f.Pockets?.Count>0 || f.Bosses?.Count>0 || f.CounterboreHoles?.Count>0 ||
           f.CountersinkHoles?.Count>0 || f.RoundedRectangleSlots?.Count>0)
            return "Use a solid, undrafted rectangular Compose in the default XY frame.";
        var stock=f.Operations[0];
        if(stock.Intent!=PrismaticProfileIntent.Base || !(stock.To>stock.From) ||
           !parsed.Profiles.TryGetValue(stock.ProfileReference,out var profile) || profile.Draft!=null ||
           profile.Loops.Count!=1 || profile.Loops[0].Segments.Count!=4)
            return "Use a single rectangular Base profile.";
        var lines=profile.Loops[0].Segments.Select(s=>s.Geometry).OfType<LineArcLineSegment2D>().ToArray();
        if(lines.Length!=4 || lines.Any(l=>(l.Start.X==l.End.X)==(l.Start.Y==l.End.Y)) ||
            lines.Select(l=>l.Start).Distinct().Count()!=4 ||
            lines.Where((line,i)=>line.End!=lines[(i+1)%4].Start).Any())
            return "Use a closed axis-aligned rectangle with four straight sides.";
        double x=lines.Min(l=>l.Start.X),y=lines.Min(l=>l.Start.Y);
        double dx=lines.Max(l=>l.Start.X)-x,dy=lines.Max(l=>l.Start.Y)-y,h=stock.To-stock.From;
        bounds=new(new(0,0,0),new(dx*.001,dy*.001,h*.001));
        Point3D Center(double u,double v)=>new((u-x)*.001,(v-y)*.001,h*.0005);
        var profiles=new HashSet<string>();
        foreach(var hole in f.ShaftHoles??[])
        {
            if(hole.BottomFlatBlind || hole.From>stock.From || hole.To<stock.To) return "Use through shafts.";
            openings.Add(new(hole.Name,Center(hole.CenterX,hole.CenterY),hole.Diameter*.0005,Vector3D.Zero));
            profiles.Add(hole.ProfileReference);
        }
        foreach(var slot in f.CapsuleSlots??[])
        {
            if(slot.Extent!="ThroughAll" || !new Vector3D(slot.DirectionX,slot.DirectionY,0).TryNormalize(out var axis))
                return "Use through capsule slots with a nonzero direction.";
            openings.Add(new(slot.Name,Center(slot.CenterX,slot.CenterY),slot.Width*.0005,axis*(slot.StraightSpan*.0005)));
            profiles.Add(slot.ProfileReference);
        }
        if(f.Operations.Count!=openings.Count+1 || f.Operations.Skip(1).Any(op=>op.Intent!=PrismaticProfileIntent.Remove || !profiles.Remove(op.ProfileReference)))
            return "Only through shafts and through capsule slots may modify the analysis Base.";
        return ThroughOpening.Check(bounds,openings);
    }
}
