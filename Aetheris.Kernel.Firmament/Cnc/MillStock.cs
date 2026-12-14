using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Continuum.Cir;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Remaining material in one +Z removal obligation. A filled, checked raster is
/// compacted into its analytic section. Keep the actual disk-union check separate:
/// CIR occupancy describes the nominal result, not the scallops of an unverified path.</summary>
internal sealed class MillStock
{
    private readonly MillArea area;
    private readonly double top, floor;
    private readonly SdfNode target;
    private double roughWall;
    private double roughZ, wallZ;

    internal MillStock(MillArea area, double top, double floor)
    {
        this.area = area;
        this.top = roughZ = wallZ = top;
        this.floor = floor;
        target = Section(area, 0, floor, top);
    }

    // At most two prisms: the unfinished floor and the sleeve left at the wall.
    internal SdfContinuumRegion Remaining()
    {
        SdfNode rest = target;
        if (roughZ < wallZ)
            rest = new SdfSubtractNode(rest, Section(area, roughWall, roughZ, top + 1));
        if (wallZ < top)
            rest = new SdfSubtractNode(rest, Section(area, 0, wallZ, top + 1));
        return new(new("milling.rest"), rest);
    }

    // For these constant sections the core floor layer is either present everywhere
    // or absent everywhere. Never infer that from a few empty samples alone.
    internal bool CanSkipRaster(SdfContinuumRegion rest, double diameter)
    {
        if (roughZ != floor || roughWall > diameter) return false;
        var core = area.Center;
        if (area.Island)
        {
            var sign = area.Center.X > area.StockCenter.X ? -1 : 1;
            core = new(area.StockCenter.X + sign * (area.HalfX - diameter / 2), area.Center.Y);
        }
        return rest.Classify(new(core.X, core.Y, ProbeZ)) == ContinuumPointClassification.Outside;
    }

    internal double ProbeZ => (floor + (roughZ > floor ? Math.Min(roughZ, wallZ) : wallZ)) / 2;

    internal StockLevel[] Advance(string kind, double allowance, double[] depths)
    {
        var levels = new List<StockLevel>();
        foreach (var z in depths)
        {
            if (kind == "Rough") (roughZ, roughWall) = (z, allowance);
            else wallZ = z;
            double skin = area.ClearedArea(0) - area.ClearedArea(roughWall);
            var floorVolume = area.ClearedArea(0) * (Math.Min(roughZ, wallZ) - floor);
            var wallVolume = skin * Math.Max(0, wallZ - roughZ);
            levels.Add(new(z, floorVolume, wallVolume));
        }
        return levels.ToArray();
    }

    private static SdfNode Section(MillArea a, double allowance, double from, double to)
    {
        double x = a.Center.X, y = a.Center.Y;
        var loops = new List<SdfProfileEdge[]>();
        if (a.Island)
        {
            var (u,v) = a.StockCenter;
            var (w,h) = (a.HalfX, a.HalfY);
            loops.Add([new SdfProfileLine((u-w,v-h),(u+w,v-h)), new SdfProfileLine((u+w,v-h),(u+w,v+h)),
                new SdfProfileLine((u+w,v+h),(u-w,v+h)), new SdfProfileLine((u-w,v+h),(u-w,v-h))]);
            loops.Add([new SdfProfileArc((x,y), a.Radius + allowance, 0, Math.Tau)]);
        }
        else
        {
            double w = a.HalfX - a.Radius, h = a.HalfY - a.Radius, r = a.Radius - allowance;
            const double q = Math.PI / 2;
            loops.Add([new SdfProfileLine((x-w,y-h-r),(x+w,y-h-r)), new SdfProfileArc((x+w,y-h),r,-q,q),
                new SdfProfileLine((x+w+r,y-h),(x+w+r,y+h)), new SdfProfileArc((x+w,y+h),r,0,q),
                new SdfProfileLine((x+w,y+h+r),(x-w,y+h+r)), new SdfProfileArc((x-w,y+h),r,q,q),
                new SdfProfileLine((x-w-r,y+h),(x-w-r,y-h)), new SdfProfileArc((x-w,y-h),r,2*q,q)]);
        }
        return SdfProfileExtrusionNode.TryCreate(loops, from, to)
            ?? throw new InvalidDataException("The stock section exceeds CIR precision. Check work origin and feature sizes.");
    }
}

public sealed record StockLevel(double Z, double FloorVolume, double WallVolume)
{
    public double RemainingVolume => FloorVolume + WallVolume;
}
