namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record ExitRelief(MillPoint Center, double Diameter, double Depth);
public sealed record BondedPad(MillPoint Center, double Width, double Depth, double Height);
public sealed record ProfileProcess(BondedPad Support, MillingPolicy Perimeter, string? Chamfer,
    string? BoreDrill, string? BoreFinish, double BoreAllowance);

/// <summary>Explicit tooling and backing reliefs. Centers in work XY.</summary>
public sealed record PlateCycle(MillingPolicy Facing, string? Drill, string? Counterbore, double Breakthrough,
    ExitRelief[] Reliefs, ProfileProcess? Profile = null)
{
    public ViseSetup? Vise { get; init; }
    public string? ViseChamfer { get; init; }
    internal string? ChamferTool => Profile?.Chamfer ?? ViseChamfer;
}

internal static class PlatePlanning
{
    private const double Tol = 1e-7;

    // A named tool always wins. For an unbound role require one exact match, never the nearest size.
    internal static string? Match(MillingSetup setup, string kind, double diameter)
    {
        var cycle = setup.PlateCycle;
        if (cycle == null) return null;
        var named = kind == "Drill" ? cycle.Drill : cycle.Counterbore;
        if (named != null || cycle.Profile == null && cycle.Vise == null) return named;
        var candidates = setup.Tools.Where(t => t.Cutter.Kind == kind &&
            Math.Abs(t.Cutter.Diameter-diameter) <= Tol).Take(2).ToArray();
        return candidates is [var tool] ? tool.Name : null;
    }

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
            if (setup.PlateCycle is not { } cycle || op.Status == "Blocked") continue;
            if (cycle.Profile != null && op.Kind is "Profile" or "Chamfer")
            {
                paths.Add(PerimeterPlanning.Plan(setup, report, inventory, op, cycle));
                continue;
            }
            if (!(op.Id == "face/top" || setup.Flipped && op.Id == "face/bottom" || op.Kind is "Shaft" or "Seat")) continue;
            double top = op.EntryZ!.Value, floor = op.EndZ!.Value;
            try
            {
                MillStage[] stages;
                if (op.Kind == "Facing")
                    stages = [Face(report.Blank,setup,cycle.Facing,Mounted(setup,cycle.Facing.Tool),top,floor)];
                else
                {
                    var h = setup.Holes.Single(h => h.Name == op.Feature);
                    MillStage Cut(string tool, string kind) => Axial(report,setup,cycle,Mounted(setup,tool),h,kind);
                    MillStage Matched(string kind, double diameter) => Cut(Match(setup,kind,diameter)
                        ?? throw new InvalidDataException($"Mount exactly one {diameter} mm {kind} for {h.Name}, or name the tool on the cycle."),kind);
                    if (op.Kind == "Seat" && h.SinkAngle != null)
                        stages = [Cut(cycle.ChamferTool ?? throw new InvalidDataException(
                            "Mount a matching tapered chamfer mill on the cycle for the countersink."),"Countersink")];
                    else if (op.Kind == "Seat") stages = [Matched("Counterbore",h.SeatDiameter!.Value)];
                    else if (cycle.Profile is { } process && cycle.Drill != null && h.SeatDepth == null && !h.MatchingDrills.Contains(cycle.Drill))
                    {
                        if (process.BoreDrill == null || process.BoreFinish == null)
                            throw new InvalidDataException("Choose a matching drill or supply boreDrill, boreFinish and boreAllowance.");
                        stages = [Cut(process.BoreDrill,"BoreRough"),Cut(process.BoreFinish,"BoreFinish")];
                    }
                    else stages = [Matched("Drill",h.Diameter)];
                }
                paths.Add(new(op.Feature ?? op.Id, op.Kind, top, floor, null, stages));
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

    internal static CncAssembly Mounted(MillingSetup setup, string name) =>
        setup.Tools.SingleOrDefault(t => t.Name == name)
            ?? throw new InvalidDataException($"Mount {name} in setup {setup.Name} or change the cycle.");

    internal static MillStage Face(Blank stock, MillingSetup s, MillingPolicy policy, CncAssembly tool, double top, double floor)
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

    private static MillStage Axial(RemovalReport report, MillingSetup s, PlateCycle cycle, CncAssembly tool, WorkHole h, string kind)
    {
        var stock = report.Blank;
        var point = new MillPoint(h.X,h.Y);
        var cutter = tool.Cutter;
        bool seat = kind is "Counterbore" or "Countersink";
        double diameter = h.CutDiameter(kind, cycle);
        if (kind == "Countersink")
        {
            if (cutter.Kind != "ChamferMill" || cutter.PointAngle != h.SinkAngle ||
                cutter.TipDiameter >= h.Diameter-Tol || cutter.Diameter <= diameter+Tol)
                throw new InvalidDataException($"Use a {h.SinkAngle} degree chamfer mill with tip below {h.Diameter} mm and diameter above {diameter} mm.");
        }
        else if (Math.Abs(cutter.Diameter - diameter) > Tol)
            throw new InvalidDataException($"Select a {kind} cutter matching the required diameter of {diameter:0.###} mm.");
        var bottom = stock.Bottom-s.Origin[2];
        var exposedTop = (s.Flipped ? -s.Transfer!.FinishedBottom :
            report.Bands.First(b => b.Regions.All(r => r.Kind != "Layer")).To) - s.Origin[2];
        if (Math.Abs(h.EndZ-bottom) > Tol || cycle.Profile == null && Math.Abs(h.EntryZ-exposedTop) > Tol)
            throw new InvalidDataException("Select a through hole in a flat plate supported at the blank bottom.");
        double z;
        if (seat)
        {
            z = h.EntryZ - h.SeatDepth!.Value;
            // The tip enters the drilled core below the small end of the cone.
            if (kind == "Countersink")
                z -= (h.Diameter-cutter.TipDiameter!.Value)/(2*Math.Tan(h.SinkAngle!.Value*Math.PI/360));
            if (z <= h.EndZ+Tol) throw new InvalidDataException("Reduce the seat depth to leave a shoulder.");
        }
        else
        {
            double tip = cutter.PointAngle is double angle ? cutter.Diameter/2 / Math.Tan(angle * Math.PI/360) : 0;
            z = bottom - cycle.Breakthrough - tip;
            // A vise has an open span. Replay checks the actual ledges and bed below each exit.
            if (cycle.Vise == null) CheckBacking();

            void CheckBacking()
            {
                var relief = cycle.Reliefs.FirstOrDefault(r => point.Distance(r.Center)+cutter.Diameter/2 < r.Diameter/2-Tol);
                if (relief == null)
                    throw new InvalidDataException("Drill exit intersects the backing plate. Align or enlarge the relief.");
                if (Math.Abs(relief.Center.X+s.Origin[0])+relief.Diameter/2 >= stock.Width/2 ||
                    Math.Abs(relief.Center.Y+s.Origin[1])+relief.Diameter/2 >= stock.Depth/2)
                    throw new InvalidDataException("Keep the backing relief inside the plate footprint.");
                if (bottom-z >= relief.Depth-Tol)
                    throw new InvalidDataException("Drill tip reaches the relief floor. Increase exitDepth or reduce breakthrough.");
            }
        }
        if (h.EntryZ-z > cutter.FluteLength || z+tool.Stickout <= h.EntryZ+Tol)
            throw new InvalidDataException("Choose a longer cutter and projection for the full axial travel.");
        if (z+tool.Stickout <= exposedTop+Tol)
            throw new InvalidDataException("Increase stickout to keep the holder above the highest retained surface.");
        return new(kind,tool.Name,cutter.Diameter,0,0,0,0,0,[z],[],new(0,0,0,0) { Method = "AxialDimensions" })
        {
            Links = [new(0,0,"Approach",point,s.ClearanceZ,point,h.EntryZ),
                new(0,0,kind,point,h.EntryZ,point,z), new(0,0,"Retract",point,z,point,s.ClearanceZ)]
        };
    }
}
