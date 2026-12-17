using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>An isolated rectangular base on a raised bonded pad. Offsets follow the outside
/// of each corner on a quarter circle. A single contour must consume the entire trim strip.</summary>
internal static class PerimeterPlanning
{
    private const double Tol = 1e-7;
    internal readonly record struct Box(double X0, double Y0, double X1, double Y1);

    internal static MillingPath Plan(MillingSetup setup, RemovalReport report, SetupCoverage inventory,
        MachiningOperation op, PlateCycle cycle)
    {
        var process = cycle.Profile!;
        bool bevel = op.Kind == "Chamfer";
        double top = 0, floor = 0;
        try
        {
            var profiles = inventory.Operations.Where(o => o.Kind == "Profile").ToArray();
            if (profiles.Length != 1 || profiles[0].Shares.Length == 0)
                throw new InvalidDataException("Use one isolated outside profile beneath the upper features.");
            var profile = profiles[0];
            top = profile.EntryZ!.Value;
            floor = profile.EndZ!.Value;
            if (Math.Abs(floor - (report.Blank.Bottom-setup.Origin[2])) > Tol)
                throw new InvalidDataException("Place the finished base directly on the support.");
            var boxes = profile.Shares.Select(s => Read(report.Bands[s.Band].Regions[s.Region],setup.Origin,report.Blank)).ToArray();
            var box = boxes[0];
            if (boxes.Any(b => b != box))
                throw new InvalidDataException("Keep the rectangular profile constant through its height.");
            var pad = process.Support;
            if (pad.Center.X-pad.Width/2 <= box.X0+Tol || pad.Center.X+pad.Width/2 >= box.X1-Tol ||
                pad.Center.Y-pad.Depth/2 <= box.Y0+Tol || pad.Center.Y+pad.Depth/2 >= box.Y1-Tol)
                throw new InvalidDataException("Inset the bonded pad inside the retained footprint so the profiling cutter clears it.");
            if (cycle.Breakthrough >= pad.Height-Tol)
                throw new InvalidDataException("Reduce breakthrough or raise the pad above the backing table.");

            var name = bevel ? process.Chamfer : process.Perimeter.Tool;
            if (name == null)
                throw new InvalidDataException("The part has a chamfer. Set chamfer in ProfiledPlateCycle to a mounted ChamferMill assembly.");
            var tool = PlatePlanning.Mounted(setup, name);
            var cutter = tool.Cutter;
            double radius = cutter.Diameter/2, offset = radius;
            double? finishVolume = null;
            double[] levels;
            if (bevel)
            {
                var feature = report.Features.Single(f => f.Name == profile.Feature);
                if (report.OutsideStack is not [{ Kind: "Chamfer", Support: "Top", Extent: double distance } receipt] ||
                    receipt.Target != feature.Profile+".Outer" || !(distance > 0 && distance < top-floor))
                    throw new InvalidDataException("Choose one top outside chamfer on the base profile.");
                // Integrate the difference of nested rectangular sections over the bevel height.
                double removed = distance*distance*(box.X1-box.X0+box.Y1-box.Y0-4*distance/3);
                if (Math.Abs(removed-report.ResidualVolume) > Math.Max(1e-6,report.StepErrorBound ?? 0))
                    throw new InvalidDataException("The final STEP change differs from an isolated 45 degree rim. Inspect neighboring features.");
                finishVolume = removed;
                double tip = cutter.TipDiameter!.Value/2;
                if (distance >= radius-tip-Tol)
                    throw new InvalidDataException("Select a wider 90 degree cutting taper for this edge break.");
                // Place the cutting band halfway along the usable taper. The tip stays outside the wall.
                offset = (tip+radius-distance)/2;
                if (top-(offset+distance-tip) <= floor+Tol)
                    throw new InvalidDataException("Choose a smaller taper to keep the tip above the base.");
                floor = top-(offset+distance-tip);
                levels = [floor];
            }
            else
            {
                var dx = report.Blank.Width/2+Math.Max(box.X0+setup.Origin[0],-box.X1-setup.Origin[0]);
                var dy = report.Blank.Depth/2+Math.Max(box.Y0+setup.Origin[1],-box.Y1-setup.Origin[1]);
                if (Math.Max(dx,dy) > process.Perimeter.MaxStepOver+Tol || double.Hypot(dx,dy) >= cutter.Diameter-Tol)
                    throw new InvalidDataException("Use a larger profile mill and adequate step-over to clear the entire strip including blank corners.");
                levels = PlanarMilling.Steps(top,floor-cycle.Breakthrough,process.Perimeter.MaxStepDown);
            }
            var highest = report.Features.Max(f => f.To)-setup.Origin[2];
            if (top-levels[^1] > cutter.FluteLength+Tol)
                throw new InvalidDataException("Choose longer flutes for the full profile depth including breakthrough.");
            if (levels[^1]+tool.Stickout <= highest+Tol)
                throw new InvalidDataException("Increase projection to keep the holder above the highest retained surface.");
            // Bound the complete cutter envelope along the exposed rim. Unsupported bosses fail closed.
            foreach (var upper in inventory.Operations.Where(o => o.Kind == "Island"))
            {
                var share = upper.Shares[0];
                var island = MillArea.Read(report.Bands[share.Band].Regions[share.Region],true,report.Blank,setup.Origin);
                double gap = Math.Min(Math.Min(island.Center.X-box.X0,box.X1-island.Center.X)-island.ExtentX,
                    Math.Min(island.Center.Y-box.Y0,box.Y1-island.Center.Y)-island.ExtentY);
                if (gap+offset <= radius+Tol)
                    throw new InvalidDataException("The perimeter tool overlaps a raised island. Increase clearance.");
            }
            var chain = Contour(box,offset);
            var start = chain[0].Start;
            var outside = new MillPoint(start.X,-report.Blank.Depth/2-setup.Origin[1]-radius-1);
            var links = new List<MillLink>();
            for (int i=0;i<levels.Length;i++)
            {
                var z = levels[i];
                links.Add(new(i,0,"Outside",outside,setup.ClearanceZ,outside,z));
                links.Add(new(i,0,"SideFeed",outside,z,start,z));
                links.Add(new(i,1,"Lead",start,z,outside,z));
                links.Add(new(i,1,"Retract",outside,z,outside,setup.ClearanceZ));
            }
            var stage = new MillStage(op.Kind,tool.Name,cutter.Diameter,0,0,offset,offset,0,levels,[chain],
                new(0,0,0,0) { Method = bevel ? "TaperSection" : "RectangularStrip" }) { Links = links.ToArray() };
            return new(op.Feature!,op.Kind,top,floor,null,[stage],FinishVolume:finishVolume);
        }
        catch (InvalidDataException ex)
        {
            return new(op.Feature!,op.Kind,top,floor,ex.Message,[]);
        }
    }

    internal static Box Read(Removal region, double[] origin, Blank blank)
    {
        const string error = "Select an isolated axis-aligned rectangular base with stock on all four sides.";
        if (region.Region.Holes.Count != 1) throw new InvalidDataException(error);
        var (x0,y0,x1,y1) = Footprint(region.Region.Holes[0]);
        if (x0 <= -blank.Width/2 || x1 >= blank.Width/2 || y0 <= -blank.Depth/2 || y1 >= blank.Depth/2 ||
            Math.Abs(blank.Width*blank.Depth - (x1-x0)*(y1-y0) - region.Area) > 1e-6)
            throw new InvalidDataException(error);
        return new(x0-origin[0],y0-origin[1],x1-origin[0],y1-origin[1]);
    }

    internal static Box Footprint(ResolvedProfile2D profile)
    {
        const string error = "Use a single axis-aligned rectangular base for the bonded plate setup.";
        var segments = profile.Loops.Single().Segments;
        var lines = segments.Select(l => l.Geometry).OfType<LineArcLineSegment2D>().ToArray();
        if (lines.Length != 4 || segments.Count != 4 ||
            lines.Any(l => Math.Min(Math.Abs(l.Start.X-l.End.X),Math.Abs(l.Start.Y-l.End.Y)) > Tol))
            throw new InvalidDataException(error);
        var x0 = lines.Min(l => l.Start.X);
        var x1 = lines.Max(l => l.Start.X);
        var y0 = lines.Min(l => l.Start.Y);
        var y1 = lines.Max(l => l.Start.Y);
        return new(x0,y0,x1,y1);
    }

    internal static MillMove[] Contour(Box b, double r)
    {
        var mid = new MillPoint((b.X0+b.X1)/2,b.Y0-r);
        var moves = new List<MillMove>();
        MillPoint last = mid;
        void To(double x, double y, MillPoint? center = null)
        {
            var next = new MillPoint(x,y);
            moves.Add(new(last,next,center,center.HasValue ? Math.PI/2 : 0));
            last = next;
        }
        To(b.X1,b.Y0-r); To(b.X1+r,b.Y0,new(b.X1,b.Y0));
        To(b.X1+r,b.Y1); To(b.X1,b.Y1+r,new(b.X1,b.Y1));
        To(b.X0,b.Y1+r); To(b.X0-r,b.Y1,new(b.X0,b.Y1));
        To(b.X0-r,b.Y0); To(b.X0,b.Y0-r,new(b.X0,b.Y0));
        To(mid.X,mid.Y);
        return moves.ToArray();
    }
}
