namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Explicit tooling and one circular relief in the backing plate. Center in work XY.</summary>
public sealed record PlateCycle(MillingPolicy Facing, string Drill, string Counterbore, double Breakthrough,
    MillPoint ExitCenter, double ExitDiameter, double ExitDepth);

internal static class PlatePlanning
{
    private const double Tol = 1e-7;

    internal static MillingPath[] Plan(MillingSetup setup, RemovalReport report, SetupCoverage inventory)
    {
        var planar = PlanarMilling.Plan(setup, report);
        var paths = new List<MillingPath>();
        foreach (var op in inventory.Operations)
        {
            if (op.Kind is "Pocket" or "Island")
            {
                paths.AddRange(planar.Where(p => p.Feature == op.Feature && p.Kind == op.Kind));
                continue;
            }
            if (setup.PlateCycle is not { } cycle || op.Status == "Blocked" ||
                !(op.Id == "face/top" || op.Kind is "Shaft" or "Seat")) continue;
            var top = op.EntryZ!.Value;
            var floor = op.EndZ!.Value;
            try
            {
                var toolName = op.Kind switch { "Facing" => cycle.Facing.Tool, "Shaft" => cycle.Drill, _ => cycle.Counterbore };
                var tool = setup.Tools.SingleOrDefault(t => t.Name == toolName)
                    ?? throw new InvalidDataException($"Mount {toolName} in setup {setup.Name} or change the plate cycle.");
                var stage = op.Kind == "Facing" ? Face(report.Blank, setup, cycle.Facing, tool, top, floor)
                    : Axial(report, setup, cycle, tool, setup.Holes.Single(h => h.Name == op.Feature), op.Kind == "Seat");
                paths.Add(new(op.Feature ?? op.Id, op.Kind, top, floor, null, [stage]));
            }
            catch (InvalidDataException error)
            {
                paths.Add(new(op.Feature ?? op.Id, op.Kind, top, floor, error.Message, []));
            }
        }
        // Preserve refusals for features without a recoverable isolated region.
        paths.AddRange(planar.Except(paths).ToArray());
        return paths.ToArray();
    }

    private static MillStage Face(Blank stock, MillingSetup s, MillingPolicy policy, CncAssembly tool, double top, double floor)
    {
        var depths = PlanarMilling.Steps(top, floor, policy.MaxStepDown);
        double radius = tool.Cutter.Diameter/2;
        if (top - floor > tool.Cutter.FluteLength || top - floor >= tool.Stickout)
            throw new InvalidDataException("Facing exceeds cutter reach. Choose a longer assembly.");
        double intervals = Math.Ceiling(stock.Depth / policy.MaxStepOver);
        if (!(intervals >= 1 && intervals <= 4096 && intervals * depths.Length <= 50000))
            throw new InvalidDataException("Too many facing lanes. Increase the increments or reduce stock.");
        var moves = new List<MillMove>();
        var half = stock.Width/2 + radius + 1;
        for (int i = 0; i <= intervals; i++)
        {
            var y = stock.Depth*(i/intervals - 0.5) - s.Origin[1];
            var x = i % 2 == 0 ? -half : half;
            var a = new MillPoint(x-s.Origin[0], y);
            if (i > 0) moves.Add(new(moves[^1].End, a));
            moves.Add(new(a, new(-x-s.Origin[0], y)));
        }
        var links = new List<MillLink>();
        var start = moves[0].Start;
        var end = moves[^1].End;
        for (int i = 0; i < depths.Length; i++)
        {
            if (i > 0) links.Add(new(i,0,"Traverse",end,s.ClearanceZ,start,s.ClearanceZ));
            links.Add(new(i,0,"Outside",start,s.ClearanceZ,start,depths[i]));
            links.Add(new(i,1,"Retract",end,depths[i],end,s.ClearanceZ));
        }
        return new("Face",tool.Name,tool.Cutter.Diameter,0,0,0,0,stock.Depth/intervals,depths,
            [moves.ToArray()],new(0,0,0,0) { Method = "FacingIntervals" }) { Links = links.ToArray() };
    }

    private static MillStage Axial(RemovalReport report, MillingSetup s, PlateCycle cycle, CncAssembly tool, WorkHole h, bool seat)
    {
        var stock = report.Blank;
        var point = new MillPoint(h.X,h.Y);
        var cutter = tool.Cutter;
        if (Math.Abs(cutter.Diameter - (seat ? h.SeatDiameter!.Value : h.Diameter)) > Tol)
            throw new InvalidDataException($"Select a {(seat ? "counterbore" : "drill")} matching the target diameter.");
        var bottom = stock.Bottom-s.Origin[2];
        var exposedTop = report.Bands.First(b => b.Regions.All(r => r.Kind != "Layer")).To - s.Origin[2];
        if (Math.Abs(h.EndZ-bottom) > Tol || Math.Abs(h.EntryZ-exposedTop) > Tol)
            throw new InvalidDataException("Select a through hole in a flat plate supported at the blank bottom.");
        double z;
        if (seat)
        {
            z = h.EntryZ - h.SeatDepth!.Value;
            if (z <= h.EndZ+Tol) throw new InvalidDataException("Reduce the seat depth to leave a shoulder.");
        }
        else
        {
            double tip = cutter.Diameter/2 / Math.Tan(cutter.PointAngle!.Value * Math.PI/360);
            z = bottom - cycle.Breakthrough - tip;
            if (Math.Abs(cycle.ExitCenter.X+s.Origin[0])+cycle.ExitDiameter/2 >= stock.Width/2 ||
                Math.Abs(cycle.ExitCenter.Y+s.Origin[1])+cycle.ExitDiameter/2 >= stock.Depth/2)
                throw new InvalidDataException("Keep the backing relief inside the plate footprint.");
            if (point.Distance(cycle.ExitCenter) + cutter.Diameter/2 >= cycle.ExitDiameter/2 - Tol)
                throw new InvalidDataException("Drill exit intersects the backing plate. Align or enlarge the relief.");
            if (bottom-z >= cycle.ExitDepth-Tol)
                throw new InvalidDataException("Drill tip reaches the relief floor. Increase exitDepth or reduce breakthrough.");
        }
        if (h.EntryZ-z > cutter.FluteLength || z+tool.Stickout <= h.EntryZ+Tol)
            throw new InvalidDataException("Choose a longer cutter and projection for the full axial travel.");
        var kind = seat ? "Counterbore" : "Drill";
        return new(kind,tool.Name,cutter.Diameter,0,0,0,0,0,[z],[],new(0,0,0,0) { Method = "AxialDimensions" })
        {
            Links = [new(0,0,"Approach",point,s.ClearanceZ,point,h.EntryZ),
                new(0,0,kind,point,h.EntryZ,point,z), new(0,0,"Retract",point,z,point,s.ClearanceZ)]
        };
    }
}
