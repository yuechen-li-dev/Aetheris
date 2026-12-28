using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Continuum.Cir;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Nominal level balances and the incremental CIR roughing stock for one +Z feature.</summary>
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
        target = Section(area, floor, top);
    }

    internal SweptStock Initial(double pitch) => new(new SdfContinuumRegion(new("milling.target"),target), pitch);
    internal SweptStock? RoughStock { get; set; }

    // For these constant sections the core floor layer is either present everywhere
    // or absent everywhere. Never infer that from a few empty samples alone.
    internal bool CanSkipRaster(IContinuumRegion rest, double diameter)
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
            if (kind is "Rough" or "BulkFloor") (roughZ, roughWall) = (z, allowance);
            else wallZ = z;
            double skin = area.ClearedArea(0) - area.ClearedArea(roughWall);
            var floorVolume = area.ClearedArea(0) * (Math.Min(roughZ, wallZ) - floor);
            var wallVolume = skin * Math.Max(0, wallZ - roughZ);
            levels.Add(new(z, floorVolume, wallVolume));
        }
        return levels.ToArray();
    }

    private static SdfNode Section(MillArea a, double from, double to)
    {
        double x = a.Center.X, y = a.Center.Y;
        var loops = new List<SdfProfileEdge[]>();
        if (a.Island)
        {
            var (u,v) = a.StockCenter;
            var (w,h) = (a.HalfX, a.HalfY);
            loops.Add([new SdfProfileLine((u-w,v-h),(u+w,v-h)), new SdfProfileLine((u+w,v-h),(u+w,v+h)),
                new SdfProfileLine((u+w,v+h),(u-w,v+h)), new SdfProfileLine((u-w,v+h),(u-w,v-h))]);
            if (a.Rectangle is { } b)
                loops.Add([new SdfProfileLine((b.X0,b.Y0),(b.X1,b.Y0)), new SdfProfileLine((b.X1,b.Y0),(b.X1,b.Y1)),
                    new SdfProfileLine((b.X1,b.Y1),(b.X0,b.Y1)), new SdfProfileLine((b.X0,b.Y1),(b.X0,b.Y0))]);
            else loops.Add([new SdfProfileArc((x,y), a.Radius, 0, Math.Tau)]);
        }
        else
        {
            double w = a.HalfX - a.Radius, h = a.HalfY - a.Radius, r = a.Radius;
            const double q = Math.PI / 2;
            SdfProfileEdge[] outline=[new SdfProfileLine((x-w,y-h-r),(x+w,y-h-r)), new SdfProfileArc((x+w,y-h),r,-q,q),
                new SdfProfileLine((x+w+r,y-h),(x+w+r,y+h)), new SdfProfileArc((x+w,y+h),r,0,q),
                new SdfProfileLine((x+w,y+h+r),(x-w,y+h+r)), new SdfProfileArc((x-w,y+h),r,q,q),
                new SdfProfileLine((x-w-r,y+h),(x-w-r,y-h)), new SdfProfileArc((x-w,y-h),r,2*q,q)];
            // A slot loses one pair of straight runs and a disk loses both.
            loops.Add(outline.Where(e=>e is not SdfProfileLine line || line.Start!=line.End).ToArray());
        }
        return SdfProfileExtrusionNode.TryCreate(loops, from, to)
            ?? throw new InvalidDataException("The stock section exceeds CIR precision. Check work origin and feature sizes.");
    }
}

public sealed record StockLevel(double Z, double FloorVolume, double WallVolume)
{
    public double RemainingVolume => FloorVolume + WallVolume;
}
