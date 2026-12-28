using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Cnc;

// A connected opening on the -Y stock edge with a concave, tangent graph y=f(x).
// Translate the compensated finish pass towards the opening. Every earlier disk
// is farther from the retained wall. Entry and exit are wholly outside stock.
internal static class OpenShoulder
{
    const double Tol=1e-7;

    internal static MillingPath Plan(Obligation feature,Removal area,MillingSetup setup,Blank blank,double top,double floor)
    {
        const string invalid="Use one open shoulder along the front edge, with tangent lines and inside radii. Rotate the opening to −Y or separate the cuts.";
        if(area.Region.Outer.Loops.Count!=1 || setup.PlateCycle?.Vise==null || setup.Flipped ||
            setup.IslandClearing!=null || setup.IslandFloor!=null || setup.IslandRoughing!=null)
            throw new InvalidDataException(invalid);
        var policy=setup.Finishing;
        if(setup.Roughing!=policy || policy.WallAllowance!=0 || policy.FloorAllowance!=0)
            throw new InvalidDataException("Use the same zero-allowance pass for roughing and finishing the open shoulder.");
        var tool=PlatePlanning.Mounted(setup,policy.Tool);
        double r=tool.Cutter.Diameter/2;
        if(tool.Cutter.Kind!="FlatEndMill" || top-floor>tool.Cutter.FluteLength+Tol)
            throw new InvalidDataException("Choose a flat end mill with enough flute length to reach the seat.");
        double x0=-blank.Width/2-setup.Origin[0],x1=x0+blank.Width,y0=-blank.Depth/2-setup.Origin[1];
        MillPoint XY((double X,double Y) p)=>new(p.X-setup.Origin[0],p.Y-setup.Origin[1]);
        bool Near(double a,double b)=>Math.Abs(a-b)<Tol;
        var spans=new List<MillMove>();
        int front=0;
        foreach(var segment in area.Region.Outer.Loops.Single().Segments)
        {
            MillMove span;
            if(segment.Geometry is LineArcLineSegment2D line)
            {
                var a=XY(line.Start);var b=XY(line.End);
                if(Near(a.Y,y0)&&Near(b.Y,y0)){front++;continue;}
                if(Near(a.X,b.X)&&(Near(a.X,x0)||Near(a.X,x1)))continue;
                span=new(a,b);
            }
            else if(segment.Geometry is LineArcCircularArc2D arc)
            {
                var c=XY(arc.Center);
                MillPoint P(double t)=>new(c.X+arc.Radius*Math.Cos(t),c.Y+arc.Radius*Math.Sin(t));
                span=new(P(arc.StartAngleRadians),P(arc.StartAngleRadians+arc.SweepAngleRadians),c,arc.SweepAngleRadians);
            }
            else throw new InvalidDataException(invalid);
            if(span.End.X<span.Start.X)span=new(span.End,span.Start,span.Center,-span.Sweep);
            if(span.End.X-span.Start.X<Tol)throw new InvalidDataException(invalid);
            spans.Add(span);
        }
        spans.Sort((a,b)=>a.Start.X.CompareTo(b.Start.X));
        if(front!=1 || spans.Count<3 || spans[0].Center!=null || spans[^1].Center!=null ||
            !Near(spans[0].Start.X,x0)&&!Near(spans[0].Start.Y,y0) ||
            !Near(spans[^1].End.X,x1)&&!Near(spans[^1].End.Y,y0))throw new InvalidDataException(invalid);

        var offset=new List<MillMove>();
        foreach(var m in spans)
        {
            MillMove pass;
            if(m.Center is { } c)
            {
                double radius=m.Start.Distance(c);
                if(radius<=r+Tol)throw new InvalidDataException($"The cutter must be smaller than Ø{2*radius:0.###} mm to follow this seat.");
                if(m.Sweep>=0 || m.Sweep<=-Math.PI || m.Start.Y<=c.Y || m.End.Y<=c.Y)
                    throw new InvalidDataException(invalid);
                MillPoint In(MillPoint p)=>new(p.X+(c.X-p.X)*r/radius,p.Y+(c.Y-p.Y)*r/radius);
                pass=new(In(m.Start),In(m.End),c,m.Sweep);
            }
            else
            {
                double dx=(m.End.Y-m.Start.Y)*r/m.Length,dy=(m.Start.X-m.End.X)*r/m.Length;
                MillPoint Down(MillPoint p)=>new(p.X+dx,p.Y+dy);
                pass=new(Down(m.Start),Down(m.End));
            }
            if(offset.Count>0 && offset[^1].End.Distance(pass.Start)>Tol)
                throw new InvalidDataException("Use tangent transitions or add cutter-accessible corner reliefs to the shoulder.");
            offset.Add(pass);
        }
        MillPoint Extend(MillMove line,bool left)
        {
            var p=left?line.Start:line.End;
            double direction=left?-1:1;
            double slope=direction*(line.End.Y-line.Start.Y)/(line.End.X-line.Start.X);
            if(slope>Tol)throw new InvalidDataException(invalid);
            double run=left?p.X-x0+r+1:x1-p.X+r+1;
            if(slope < -Tol)run=Math.Min(run,(p.Y-y0+r+1)/-slope);
            return new(p.X+direction*run,p.Y+run*slope);
        }
        offset[0]=offset[0] with { Start=Extend(offset[0],true) };
        offset[^1]=offset[^1] with { End=Extend(offset[^1],false) };
        // The highest tool center lies one radius below the horizontal tangent.
        double height=spans.Max(s=>s.Center is { } center ? center.Y+s.Start.Distance(center) :
            Math.Max(s.Start.Y,s.End.Y))-y0;
        var depths=PlanarMilling.Steps(top,floor,policy.MaxStepDown);
        double step=Math.Min(policy.MaxStepOver,r);
        if(height/step>4096 || height<=Tol)throw new InvalidDataException("Adjust the open shoulder step-over.");
        int rows=(int)Math.Ceiling(height/step);
        if((long)rows*depths.Length*(offset.Count+3)>200000)
            throw new InvalidDataException("Reduce the number of shoulder passes.");
        var chains=new List<MillMove[]>();
        for(int i=rows-1;i>=0;i--)
        {
            MillPoint Shift(MillPoint p)=>p with {Y=p.Y-i*step};
            // Keep the cutter just clear of the lip on outside entry. Long
            // tangent extensions on the early passes can enter the opposite jaw.
            var row=new List<MillMove>();
            double limit=y0-r-.75;
            foreach(var m in offset)
            {
                var a=Shift(m.Start);
                var b=Shift(m.End);
                MillPoint? center=m.Center is { } c?Shift(c):null;
                // Upper arcs can cross the limit twice. Intersect their X
                // interval with the portion of the supporting circle above it.
                if(center is { } o)
                {
                    double radius=o.Distance(a),dy=limit-o.Y;
                    if(dy>=radius)continue;
                    if(dy>0)
                    {
                        double half=Math.Sqrt(radius*radius-dy*dy);
                        if(a.X>=o.X+half || b.X<=o.X-half)continue;
                        if(a.X<o.X-half)a=new(o.X-half,limit);
                        if(b.X>o.X+half)b=new(o.X+half,limit);
                    }
                    if(b.X-a.X>Tol)row.Add(new(a,b,o,
                        Math.Atan2(b.Y-o.Y,b.X-o.X)-Math.Atan2(a.Y-o.Y,a.X-o.X)));
                }
                else
                {
                    if(Math.Max(a.Y,b.Y)<=limit)continue;
                    MillPoint Intersect()=>new(a.X+(b.X-a.X)*(limit-a.Y)/(b.Y-a.Y),limit);
                    if(a.Y<limit)a=Intersect();
                    else if(b.Y<limit)b=Intersect();
                    if(b.X-a.X>Tol)row.Add(new(a,b));
                }
            }
            if(row.Count==0 || row.Skip(1).Where((m,k)=>row[k].End.Distance(m.Start)>Tol).Any())
                throw new InvalidDataException("Cannot keep the open approach connected. Change the step-over.");
            chains.Add(row.ToArray());
        }
        var links=new List<MillLink>();
        MillPoint? previous=null;
        double safe=setup.ClearanceZ;
        for(int k=0;k<depths.Length;k++)
        for(int i=0;i<chains.Count;i++)
        {
            var start=chains[i][0].Start;
            var end=chains[i][^1].End;
            if(previous is { } p)links.Add(new(k,i,"Traverse",p,safe,start,safe));
            links.Add(new(k,i,"Outside",start,safe,start,depths[k]));
            links.Add(new(k,i+1,"Retract",end,depths[k],end,safe));
            previous=end;
        }
        var stage=new MillStage("Floor",tool.Name,2*r,0,0,r,0,step,depths,chains.ToArray(),
            new(0,0,0,0){Method="Tangent offset, final STEP stock replay required"}){Links=links.ToArray()};
        return new(feature.Name,"Island",top,floor,null,[stage],area.Path);
    }
}
