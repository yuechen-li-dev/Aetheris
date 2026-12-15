namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Links in execution order. BeforeChain == chain count means final retract.
/// Only Traverse is horizontal rapid motion. Cut chains are inserted after their links.</summary>
public sealed record MillLink(int Level, int BeforeChain, string Kind, MillPoint Start, double StartZ, MillPoint End, double EndZ)
{
    public double Length => double.Hypot(Start.Distance(End), EndZ - StartZ);
}

internal static class MillLinking
{
    internal static MillLink[] Build(MillArea area, double clearance, double top, string kind, double[] depths,
        List<MillMove[]> chains, double radius, double allowance, double roughFloor, double roughWall)
    {
        var links = new List<MillLink>();
        MillPoint? current = null;
        double height = clearance;
        for (int level = 0; level < depths.Length; level++)
        {
            double z = depths[level];
            for (int i = 0; i < chains.Count; i++)
            {
                var start = chains[i][0].Start;
                // A short handoff between adjacent rows, or a lead to the
                // contour through the just rastered strip. Check the entire disk.
                if (area.Island && i > 0 && current is { } last &&
                    (last.Distance(start) <= 2 * radius || i == chains.Count - 1) &&
                    MillSweep.LineDistance(new(last, start), area.Center) >= area.Radius + radius + allowance - 1e-7)
                    Add("StayDown", start, z);
                else if (area.Island)
                {
                    // A spiral can already start clear of the blank in Y.
                    // Otherwise enter from the nearer open X side of the boss.
                    var side = start.X < area.Center.X ? -1 : 1;
                    var outside = Math.Abs(start.Y-area.StockCenter.Y) >= area.HalfY+radius+1 ? start :
                        new MillPoint(area.StockCenter.X + side * (area.HalfX + radius + 1), start.Y);
                    Approach(outside, z, "Outside");
                    Add("SideFeed", start, z);
                }
                else if (i == 0)
                {
                    // Use the same open core for subsequent depths and finishing tools.
                    // A smaller wall allowance does not make the rough opening wider.
                    var vertical = area.HalfY >= area.HalfX;
                    var half = Math.Max(area.HalfX, area.HalfY) - radius - roughWall;
                    if (half <= 1e-6 || Math.Min(area.HalfX, area.HalfY) <= radius + roughWall)
                        throw new InvalidDataException("The entry cannot fit in the rough opening. Reduce cutter diameter or wall allowance.");
                    double entry = kind == "Rough" ? level == 0 ? top : depths[level-1] : Math.Max(z, roughFloor);
                    if (entry == z) Approach(area.Center, z, "OpenCore");
                    else
                    {
                        // Review assumption: a ramp-capable flat end mill at up to 3 degrees.
                        double run = (entry - z) / Math.Tan(Math.PI / 60);
                        var legs = Math.Ceiling(run / (2 * half));
                        if (!(legs >= 1 && legs <= 256))
                            throw new InvalidDataException("Too many ramp reversals. Reduce step-down or use a smaller cutter.");
                        var extent = run / (2 * legs);
                        MillPoint At(double t) => vertical ? area.Center with { Y = area.Center.Y + t }
                            : area.Center with { X = area.Center.X + t };
                        Approach(At(-extent), entry, "Approach");
                        for (int leg = 1; leg <= legs; leg++)
                            Add("Ramp", At(leg % 2 == 1 ? extent : -extent), leg == legs ? z : entry - (entry - z) * leg / legs);
                    }
                    Add("Lead", start, z);
                }
                else Add("StayDown", start, z); // The inset pocket is convex and already rastered.

                current = chains[i][^1].End;
                height = z;

                void Approach(MillPoint xy, double to, string strategy)
                {
                    current ??= xy;
                    Add("Retract", current.Value, clearance);
                    Add("Traverse", xy, clearance);
                    Add(strategy, xy, to);
                }

                void Add(string move, MillPoint xy, double to)
                {
                    var from = current!.Value;
                    if (height == to && from == xy) return;
                    if (move is "Ramp" or "Lead" or "StayDown" or "SideFeed")
                    {
                        var gap = area.Island ? MillSweep.LineDistance(new(from, xy), area.Center) - area.Radius :
                            Math.Min(area.Clearance(from), area.Clearance(xy));
                        if (gap < radius + allowance - 1e-6)
                            throw new InvalidDataException("Entry crosses the protected wall. Reduce the cutter diameter or allowance.");
                    }
                    links.Add(new(level, i, move, from, height, xy, to));
                    current = xy;
                    height = to;
                }
            }
            links.Add(new(level, chains.Count, "Retract", current!.Value, z, current.Value, clearance));
            height = clearance;
        }
        return links.ToArray();
    }

    // Feature changes and tool changes happen at setup clearance. The first XY
    // is a declared start pose. No machine home or tool-change position is assumed.
    internal static MillingPath[] Connect(MillingPath[] paths, double clearance)
    {
        MillPoint? end = null;
        foreach (var path in paths)
        for (int i = 0; i < path.Stages.Length; i++)
        {
            var stage = path.Stages[i];
            path.Stages[i] = ConnectStage(stage,end,clearance);
            end = stage.Links[^1].End;
        }
        return paths;
    }

    internal static MillStage ConnectStage(MillStage stage, MillPoint? previous, double clearance)
    {
        var start = stage.Links[0].Start;
        return previous is { } end && end != start
            ? stage with { Links = [new(0, 0, "Traverse", end, clearance, start, clearance), .. stage.Links] }
            : stage;
    }
}
