using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Cnc;

public readonly record struct MillPoint(double X, double Y)
{
    internal double Distance(MillPoint p) => double.Hypot(X - p.X, Y - p.Y);
}

/// <summary>Work XY. A null center denotes a line. Signed sweeps are in radians.</summary>
public sealed record MillMove(MillPoint Start, MillPoint End, MillPoint? Center = null, double Sweep = 0)
{
    public double Length => Center is { } c ? Start.Distance(c) * Math.Abs(Sweep) : Start.Distance(End);
}

public sealed record SweepCheck(double WallClearance, double GridPitch, int InteriorSamples, int MissedSamples)
{
    public string Method { get; init; } = "Sampled";
    public int PreviouslyCleared { get; init; }
}

/// <summary>Repeat the ordered XY chains at each work Z with the corresponding approach and link moves.</summary>
public sealed record MillStage(string Kind, string Tool, double Diameter, double WallAllowance, double FloorAllowance,
    double Offset, double PathRadius, double StepOver, double[] Depths, MillMove[][] Chains, SweepCheck Check)
{
    public double CuttingLength => Chains.Sum(chain => chain.Sum(m => m.Length)) * Depths.Length;
    public StockLevel[] Stock { get; init; } = [];
    public MillLink[] Links { get; init; } = [];
    public bool RestOnly { get; init; }
    public RoughEngagement? Engagement { get; init; }
    public double RasterRadius { get; init; }
    public double TravelLength => CuttingLength + Links.Sum(m => m.Length);
}

public sealed record MillingPath(string Feature, string Kind, double Top, double Floor, string? Refusal,
    MillStage[] Stages, string? TargetPath = null, double? RoughStockVolume = null, double? FinishVolume = null);

/// <summary>Flat end mill review for isolated rounded pockets and one circular or rectangular island in open stock.
/// The input is the normalized material difference. Never substitute a feature's bounding box for its boundary.</summary>
internal static class PlanarMilling
{
    private const double Tol = 1e-7;

    internal static MillingPath[] Plan(MillingSetup setup, RemovalReport report) =>
        report.Features.Where(f => f.Kind is "Pocket" or "Boss").OrderByDescending(f => f.To)
            .Select(f => PlanFeature(f, setup, report)).ToArray();

    private static MillingPath PlanFeature(Obligation feature, MillingSetup setup, RemovalReport report)
    {
        double top = feature.To - setup.Origin[2], floor = feature.From - setup.Origin[2];
        var island = feature.Kind == "Boss";
        var kind = island ? "Island" : "Pocket";
        try
        {
            if (report.ShadowVolume > Tol)
                throw new InvalidDataException("Stock has material hidden from +Z. Review the setup before planning.");
            var bands = report.Bands.Where(b => b.From < feature.To && b.To > feature.From).ToArray();
            // Refuse intersecting or shape-changing regions instead of planning through the change.
            var regions = bands.Select(b => b.Regions.Where(r => r.Kind == (island ? "Exterior" : "Pocket")
                && r.Boundaries.Length == 1 && feature.Operations.Contains(r.Boundaries[0].Operation)).ToArray()).ToArray();
            if (regions.Length == 0 || regions.Any(rs => rs.Length != 1) ||
                regions.Any(rs => rs[0].Path != regions[0][0].Path))
                throw new InvalidDataException("Use one isolated region with an unchanged outline through its depth.");
            var region = regions[0][0];
            if(island && region.Region.Holes.Count==0)
                return OpenShoulder.Plan(feature,region,setup,report.Blank,top,floor);
            var area = MillArea.Read(region, island, report.Blank, setup.Origin);
            var rough = island ? setup.IslandRoughing ?? setup.Roughing : setup.Roughing;
            var bulkFloor = island ? setup.IslandFloor : null;
            var finish = setup.Finishing;
            if (top - floor <= rough.FloorAllowance + Tol || rough.FloorAllowance > finish.MaxStepDown ||
                rough.WallAllowance > finish.MaxStepOver)
                throw new InvalidDataException("Reduce the allowances to fit the depth and one finishing increment.");
            var stock = new MillStock(area, top, floor);
            var levels = Steps(top, floor + rough.FloorAllowance, rough.MaxStepDown);
            var cuts = new List<MillStage>();
            cuts.Add(Stage("Rough", rough, levels, true));
            if (bulkFloor != null)
            {
                if (rough.FloorAllowance <= Tol || rough.FloorAllowance > bulkFloor.MaxStepDown ||
                    rough.WallAllowance <= Tol || bulkFloor.WallAllowance != rough.WallAllowance ||
                    bulkFloor.FloorAllowance != 0)
                    throw new InvalidDataException("Clear the floor skin in one pass, retaining the same positive wall stock for the finisher.");
                var previous = Stage("BulkFloor", bulkFloor, [floor], true);
                EngagementPlanner.SweepFloor(stock, previous);
                cuts.Add(previous);
            }
            var finishing = Steps(top, floor, finish.MaxStepDown);
            if (finishing.Length > 1)
            {
                // The last wall pass cannot descend below the still uncut floor skin.
                finishing[^2] = Math.Max(finishing[^2], levels[^1]);
                cuts.Add(Stage("Wall", finish, finishing[..^1], false));
            }
            cuts.Add(Stage("Floor", finish, [floor], true));
            return new(feature.Name, kind, top, floor, null, cuts.ToArray(), region.Path, cuts[0].Stock[^1].RemainingVolume);

            MillStage Stage(string name, MillingPolicy policy, double[] depths, bool fill)
            {
                var tool = setup.Tools.Single(t => t.Name == policy.Tool);
                if (top - depths[^1] > tool.Cutter.FluteLength + Tol)
                    throw new InvalidDataException($"{tool.Name} needs at least {top - depths[^1]:0.###} mm of flute for this wall. Choose a longer cutter.");
                // Conservative: keep the holder above the highest finished surface, even over adjacent features.
                var highest = report.Bands.First(b => b.Regions.All(r => r.Kind != "Layer")).To - setup.Origin[2];
                if (depths[^1] + tool.Stickout <= highest + Tol)
                    throw new InvalidDataException($"{tool.Name} holder can reach the part. Increase stickout or check a different setup.");
                var radius = tool.Cutter.Diameter / 2;
                var offset = radius + policy.WallAllowance;
                if (!island && offset >= area.Radius - Tol)
                    throw new InvalidDataException($"{tool.Name} offset {offset:0.###} mm collapses R{area.Radius:0.###}. Choose a smaller cutter or wall allowance.");
                if (island && (Math.Abs(area.Center.X - area.StockCenter.X) + area.ExtentX + 2 * radius + policy.WallAllowance >= area.HalfX ||
                               Math.Abs(area.Center.Y - area.StockCenter.Y) + area.ExtentY + 2 * radius + policy.WallAllowance >= area.HalfY))
                    throw new InvalidDataException("The cutter cannot pass between the island and stock edge in this strategy. Use a smaller cutter.");
                MillMove[] contour;
                if (area.Rectangle is { } box)
                {
                    if (setup.IslandClearing is "Adaptive" or "Contour")
                        throw new InvalidDataException("Choose Raster for a rectangular island.");
                    contour = PerimeterPlanning.Contour(box,offset);
                }
                else
                {
                    if (!ProfileDraftOffset.TryOffset([area.Loop], offset, out var shifted, out var error))
                        throw new InvalidDataException($"Cutter offset failed. Use a smaller end mill. {error}");
                    contour = Moves(shifted[0], setup.Origin);
                }
                var arc = contour.First(m => m.Center != null);
                double pathRadius = arc.Start.Distance(arc.Center!.Value);
                var rest = name == "Floor" ? stock.RoughStock : null;
                var restOnly = rest != null && stock.CanSkipRaster(rest, tool.Cutter.Diameter);
                if (name == "Floor" && bulkFloor != null && !restOnly)
                    throw new InvalidDataException("The finishing contour cannot clear the remaining floor. Use the original floor pass.");
                var original = Pattern(0);
                var selected = name == "Rough" ? EngagementPlanner.Select(stock, area, original,
                    () => Pattern(Math.Min(radius / 2, policy.MaxStepOver * 0.8)),
                    island ? setup.IslandClearing : null, Spiral, island && setup.MeasureIslandContact) : original;
                return selected with { Stock = stock.Advance(name, policy.WallAllowance, depths) };

                (MillStage Stage,int Reductions) Spiral(ContactProbe? probe,HubReserve reserve)
                {
                    var (moves,reductions) = IslandClearing.Generate(area,radius,policy.WallAllowance,policy.MaxStepOver,probe,reserve);
                    var rim = StartNear(contour,moves[^1].End,true);
                    rim[0] = rim[0] with { Start = moves[^1].End };
                    return (Assemble([moves,rim],policy.MaxStepOver,pathRadius),reductions);
                }

                MillStage Pattern(double reserve)
                {
                    var chains = new List<MillMove[]>();
                    double spacing = 0, rasterRadius = pathRadius + (island ? reserve : -reserve);
                    if (fill && !restOnly)
                    {
                        if (island) spacing = IslandRaster(area, rasterRadius, policy.MaxStepOver, radius, chains, reserve > 0, setup.PlateCycle?.Vise!=null);
                        else spacing = PocketRaster(area, rasterRadius, policy.MaxStepOver, chains);
                    }
                    chains.Add(reserve == 0 || area.Rectangle != null ? contour : StartNear(contour, chains[^1][^1].End, island));
                    return Assemble(chains,spacing,rasterRadius);
                }

                MillStage Assemble(List<MillMove[]> chains,double spacing,double rasterRadius)
                {
                    var check = MillSweep.Check(area, chains, radius, policy.WallAllowance, fill,
                        rest, stock.ProbeZ, restOnly ? cuts.Last(c => c.Kind is "Rough" or "BulkFloor") : null);
                    var links = MillLinking.Build(area, setup.ClearanceZ, top, name, depths, chains,
                        radius, policy.WallAllowance, floor + rough.FloorAllowance, rough.WallAllowance);
                    return new(name, tool.Name, tool.Cutter.Diameter, policy.WallAllowance, policy.FloorAllowance,
                        offset, pathRadius, spacing, depths, chains.ToArray(), check)
                        { Links = links, RestOnly = restOnly, RasterRadius = Math.Max(0,rasterRadius) };
                }
            }
        }
        catch (InvalidDataException error)
        {
            return new(feature.Name, kind, top, floor, error.Message, []);
        }
    }

    private static MillMove[] StartNear(MillMove[] contour, MillPoint end, bool island)
    {
        if (!island)
        {
            int first = Enumerable.Range(0,contour.Length).MinBy(i => end.Distance(contour[i].Start));
            return [..contour[first..], ..contour[..first]];
        }
        // A circular contour can start exactly opposite the last raster contact.
        var c = contour[0].Center!.Value;
        double angle = Math.Atan2(end.Y-c.Y,end.X-c.X), r = c.Distance(contour[0].Start);
        MillPoint At(double a) => new(c.X+r*Math.Cos(a),c.Y+r*Math.Sin(a));
        var result = new List<MillMove>();
        foreach (var arc in contour)
        {
            result.Add(new(At(angle),At(angle+arc.Sweep),c,arc.Sweep));
            angle += arc.Sweep;
        }
        return result.ToArray();
    }

    private static int Count(double distance, double limit)
    {
        var count = Math.Ceiling(distance / limit);
        if (!(count >= 1 && count <= 4096))
            throw new InvalidDataException("This review supports at most 4096 lanes or depth levels. Check the pass increments.");
        return (int)count;
    }

    internal static double[] Steps(double high, double low, double step)
    {
        int n = Count(high - low, step);
        return Enumerable.Range(1, n).Select(i => i == n ? low : high - i * step).ToArray();
    }

    private static MillMove[] Moves(LineArcProfileLoop2D loop, double[] origin)
    {
        MillPoint Work((double X, double Y) p) => new(p.X - origin[0], p.Y - origin[1]);
        MillMove Convert(LineArcProfileCurve2D curve)
        {
            if (curve is LineArcLineSegment2D l) return new(Work(l.Start), Work(l.End));
            var a = (LineArcCircularArc2D)curve;
            var c = Work(a.Center);
            MillPoint At(double angle) => new(c.X + a.Radius * Math.Cos(angle), c.Y + a.Radius * Math.Sin(angle));
            return new(At(a.StartAngleRadians), At(a.StartAngleRadians + a.SweepAngleRadians), c, a.SweepAngleRadians);
        }
        return loop.Curves.Select(Convert).ToArray();
    }

    // Traverse the long dimension. Straight connectors between adjacent lanes stay inside the convex inset.
    private static double PocketRaster(MillArea a, double r, double step, List<MillMove[]> chains)
    {
        var vertical = a.HalfY >= a.HalfX;
        var across = Math.Min(a.HalfX, a.HalfY) - a.Radius;
        var along = Math.Max(a.HalfX, a.HalfY) - a.Radius;
        int n = Count(2 * (across + r), step);
        var pitch = 2 * (across + r) / n;
        MillPoint last=default;
        var path = new List<MillMove>();
        for (int i = 0; i <= n; i++)
        {
            double u = i * pitch - across - r;
            var d = Math.Max(Math.Abs(u) - across, 0);
            double v = along + (r <= 0 ? r : Math.Sqrt(Math.Max(0, r * r - d * d)));
            MillPoint Point(double t) => vertical ? new(a.Center.X + u, a.Center.Y + t) : new(a.Center.X + t, a.Center.Y + u);
            if (i % 2 == 1) v = -v;
            if (i != 0) path.Add(new(last, Point(-v)));
            if (Math.Abs(v)>Tol) path.Add(new(Point(-v), Point(v)));
            last=Point(v);
        }
        chains.Add(path.ToArray());
        return pitch;
    }

    // Split the raster around the expanded island. Connect on the circle, never chord through the island.
    private static double IslandRaster(MillArea a, double r, double step, double radius, List<MillMove[]> chains, bool allowTrim, bool preSized)
    {
        double left = a.StockCenter.X - a.HalfX, right = a.StockCenter.X + a.HalfX;
        double bottom = a.StockCenter.Y - a.HalfY, top = a.StockCenter.Y + a.HalfY;
        // Leave only the disk overhang needed at the blank edges. The corner
        // and the midpoint between successive rows are the limiting cases.
        // A pre-sized blank has no subsequent profile cut to remove corner cusps.
        // Overlap the corner by a stock cell instead of merely touching it.
        var inset = radius / Math.Sqrt(2) - (preSized ? Math.Min(.1,radius/8) : 0);
        var dyMax = Math.Max(inset, step / 2);
        var dx = Math.Sqrt(Math.Max(0, radius * radius - dyMax * dyMax)) - (preSized ? Math.Min(.2,radius/4) : 0);
        left += dx;
        right -= dx;
        bottom += inset;
        top -= inset;
        // Split rows around the inflated rectangle. The final offset contour
        // clears the small regions between the square raster and its corner rolls.
        double rx = a.ExtentX-a.Radius+r, ry = a.ExtentY-a.Radius+r;
        if (bottom >= a.Center.Y - ry || top <= a.Center.Y + ry ||
            left >= a.Center.X - rx || right <= a.Center.X + rx)
            throw new InvalidDataException("Not enough room for the island raster. Use a smaller cutter.");
        var pitch = 0d;
        // End the lower strip on the left and the upper strip on the right.
        // This gives each split strip a short tangent-side link at cutting depth.
        Strip(bottom, a.Center.Y - ry, 0, endLeft: true);
        Strip(a.Center.Y - ry, a.Center.Y + ry, -1);
        Strip(top, a.Center.Y + ry, 0);
        Strip(a.Center.Y + ry, a.Center.Y - ry, 1);
        return pitch;

        void Strip(double lo, double hi, int side, bool endLeft = false)
        {
            int n = Count(Math.Abs(hi - lo), step);
            double dy = (hi - lo) / n;
            pitch = Math.Max(pitch, Math.Abs(dy));
            var path = new List<MillMove>();
            // The two unsplit strips own their tangent rows. Do not recut either tangent in halves.
            int skip = side == 0 ? 0 : 1;
            for (int i = skip; i <= n - skip; i++)
            {
                double y = i == n ? hi : lo + i * dy;
                double v = y - a.Center.Y;
                var inner = a.Center.X + side * (a.Rectangle != null ? rx : Math.Sqrt(Math.Max(0, r * r - v * v)));
                // Opposing strips can meet three pitches apart after an empty
                // out-and-back is removed. Extend the neighboring cutter caps
                // enough to overlap even at the outermost edge of the blank.
                double extra = allowTrim && Math.Abs(r - Math.Abs(v)) <= 3.01 * step
                    ? Math.Max(0, dx - Math.Sqrt(Math.Max(0, radius * radius - 2.25 * step * step))) : 0;
                MillPoint p = new(side == 1 ? right + extra : left - extra, y), q = new(side == 0 ? right + extra : inner, y);
                bool returning = (i - skip) % 2 == 1;
                if (side == 0 && (n % 2 == 1) != endLeft) returning = !returning;
                if (returning) (p, q) = (q, p);
                if (i > skip)
                {
                    var last = path[^1].End;
                    if (a.Rectangle == null && side != 0 && returning)
                    {
                        double Angle(double height) => Math.Asin(Math.Clamp((height - a.Center.Y) / r, -1, 1));
                        path.Add(new(last, p, a.Center, side * (Angle(y) - Angle(last.Y))));
                    }
                    else path.Add(new(last, p));
                }
                path.Add(new(p, q));
            }
            chains.Add(path.ToArray());
        }
    }
}
