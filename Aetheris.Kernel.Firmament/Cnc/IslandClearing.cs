namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>First-depth contact for a repeated constant-section island. One degree per
/// ray on the advancing semicircle. This is a geometric indicator, not a force model.</summary>
internal sealed class ContactProbe(SweptStock stock, double radius, double z)
{
    private static readonly (double Forward,double Left)[] Rays = Enumerable.Range(0,180).Select(i =>
        Math.SinCos((i+.5)*Math.PI/180)).ToArray();
    private int budget = 250_000;

    private readonly double[] distanceByContact = new double[181];
    internal int P95
    {
        get
        {
            double remaining = .95*distanceByContact.Sum();
            for (int i = 0; i <= 180; i++)
                if ((remaining -= distanceByContact[i]) <= 0) return i;
            return 180;
        }
    }

    internal void Advance(IEnumerable<MillMove> moves)
    {
        Span<double> volume = stackalloc double[1];
        foreach (var m in moves) stock.Subtract(new(m,z,z,radius),volume);
    }

    internal int Peak(IEnumerable<MillMove> moves, bool commit)
    {
        int peak = 0;
        Span<double> volume = stackalloc double[1];
        foreach (var move in moves)
        {
            double length = move.Length;
            if (length < 1e-9) continue;
            double samples = Math.Ceiling(length / (stock.Pitch*2));
            if (samples > budget) throw new InvalidDataException("Contact probe budget exceeded. Use the standard roughing plan.");
            int n = (int)samples;
            budget -= n;
            var dx = (move.End.X-move.Start.X)/length;
            var dy = (move.End.Y-move.Start.Y)/length;
            var center = move.Center.GetValueOrDefault();
            double r = move.Start.Distance(center);
            double start = Math.Atan2(move.Start.Y-center.Y,move.Start.X-center.X);
            for (int j = 0; j < n; j++)
            {
                var t = (j+.5)/n;
                double x = double.Lerp(move.Start.X,move.End.X,t);
                double y = double.Lerp(move.Start.Y,move.End.Y,t);
                if (move.Center != null)
                {
                    var (sin,cos) = Math.SinCos(start+t*move.Sweep);
                    x = center.X+r*cos;
                    y = center.Y+r*sin;
                    dx = -sin*Math.Sign(move.Sweep);
                    dy = cos*Math.Sign(move.Sweep);
                }
                int contact = 0;
                foreach (var (forward,left) in Rays)
                    if (stock.MaterialAt(x+radius*(forward*dx-left*dy),y+radius*(forward*dy+left*dx),z))
                        contact++;
                peak = Math.Max(peak,contact);
                if (commit) distanceByContact[contact] += length/n;
            }
            if (commit) stock.Subtract(new(move,z,z,radius),volume);
        }
        return peak;
    }
}

internal enum HubReserve { None, Tapered, HalfTaper }

/// <summary>Work around the outside of a convex stock front. Each quadrant follows
/// the common supporting lines of the next stock corner and the protected disk.
/// Advancing a single side at a time joins the laps without radial plunges.</summary>
internal static class IslandClearing
{
    internal static (MillMove[] Moves,int Reductions) Generate(MillArea area, double radius,
        double wall, double step, ContactProbe? probe, HubReserve reserve)
    {
        var o = area.Center;
        double disk = area.Radius+wall;
        double[] sides = [area.HalfX+area.StockCenter.X-o.X,area.HalfY+area.StockCenter.Y-o.Y,
            area.HalfX-area.StockCenter.X+o.X,area.HalfY-area.StockCenter.Y+o.Y];
        if (!(step > 0 && step <= radius) || sides.Min() <= disk+2*radius)
            throw new InvalidDataException("Use an open island with radial increments no larger than the tool radius.");
        var path = new List<MillMove>();
        int reductions = 0;
        int target = (int)Math.Ceiling(Math.Acos(1-step/radius)*180/Math.PI);
        // Start on the side furthest from the hub. It needs the most insets.
        bool taper = reserve != HubReserve.None;
        int first = taper ? Array.IndexOf(sides,sides.Max()) : 1;
        var limits = (double[])sides.Clone();
        // Across the extra insets on the long axis, reserve at most a tool
        // radius of stock. Keep the radial advance within a quarter step.
        double slope = radius/Math.Max(4*radius,sides.Max()-sides.Min());
        if (reserve == HubReserve.HalfTaper) slope /= 2;
        var cursor = first switch
        {
            0 => new MillPoint(o.X+sides[0]-step+radius,o.Y-sides[3]-radius-1),
            1 => new MillPoint(o.X+sides[0]+radius+1,o.Y+sides[1]-step+radius),
            2 => new MillPoint(o.X-sides[2]+step-radius,o.Y+sides[1]+radius+1),
            _ => new MillPoint(o.X-sides[2]-radius-1,o.Y-sides[3]+step-radius)
        };
        sides[first] -= step;
        double entry = disk;
        for (int k = first; k < first+4096; k++)
        {
            int i = k%4, j = (k+1)%4;
            // The two quarters on either side of an axis share a tangent disk.
            // Leave a shrinking band for the next lap instead of retracing the
            // finished rim. Both adjacent corners must still reach the disk
            // even after the following side advances by its full step.
            double exit = Support(j,sides[i]);
            double delta = Math.Min(step,sides[j]);
            var section = Corner(i,sides[i],sides[j]-delta,cursor,entry,exit);
            if (probe != null && delta > 1e-6)
            {
                // Look ahead down the outgoing side. Try the largest permitted
                // advance first. Keep the longest tested step meeting the target.
                int best = Measure(section,delta);
                double trial = delta;
                // Keep a degree in reserve for contact sampling on the tapered path.
                for (int attempt = 0; best > target+(taper ? 1 : 2) && attempt < 6; attempt++)
                {
                    trial *= .9;
                    var proposed = Corner(i,sides[i],sides[j]-trial,cursor,entry,exit);
                    int peak = Measure(proposed,trial);
                    if (peak >= best) continue;
                    best = peak;
                    delta = trial;
                    section = proposed;
                }
                if (delta < Math.Min(step,sides[j])) reductions++;

                int Measure(List<MillMove> moves,double width)
                {
                    int next = (j+1)%4;
                    var preview = Corner(j,sides[j]-width,Math.Max(0,sides[next]-step),moves[^1].End,
                        exit,Support(next,sides[j]-width));
                    // Once a side touches the hub the next straight is a tangent
                    // after an arc. Including only the arc misses the peak.
                    int lookAhead = preview[0].Center == o ? 2 : 1;
                    return probe.Peak(moves.Concat(preview.Take(lookAhead)),false);
                }
            }
            sides[j] -= delta;
            entry = exit;
            probe?.Advance(section);
            path.AddRange(section);
            cursor = path[^1].End;
            // The exact compensated circle replaces any trailing hub arcs.
            if (Enumerable.Range(0,4).All(a => double.Hypot(sides[a],sides[(a+1)%4]) <= disk))
            {
                while (path[^1].Center == o) path.RemoveAt(path.Count-1);
                if (Math.Abs(path[^1].End.Distance(o)-disk-radius) > 1e-7)
                    throw new InvalidDataException("The spiral did not reach the compensated rim.");
                return (path.ToArray(),reductions);
            }
        }
        throw new InvalidDataException("Island clearing exceeded 4096 turns. Increase the step-over.");

        double Support(int side,double previous)
        {
            if (!taper || side%2 == first%2) return disk;
            double remaining = Math.Min(previous,sides[(side+1)%4]-step)-disk;
            return Math.Min(limits[side]-step,disk+Math.Max(0,remaining)*slope);
        }

        List<MillMove> Corner(int quadrant,double u,double v,MillPoint from,double startDisk,double endDisk)
        {
            // Rotate the local outward normal from (1,0) to (0,1).
            MillPoint Point(double x,double y) => quadrant switch
            {
                0 => new(o.X+x,o.Y+y), 1 => new(o.X-y,o.Y+x),
                2 => new(o.X-x,o.Y-y), _ => new(o.X+y,o.Y-x)
            };
            var result = new List<MillMove>();
            double d = double.Hypot(u,v), turn = Math.PI/2;
            double mid = Math.Atan2(v,u);
            double Half(double r) => d > r ? Math.Acos(r/d) : 0;
            double a = Math.Max(0,mid-Half(startDisk)), b = Math.Min(turn,mid+Half(endDisk));
            if (b-a < 1e-8) Arc(0,turn,false);
            else
            {
                Arc(0,a,false);
                Arc(a,b,true);
                Arc(b,turn,false);
            }
            return result;

            void Arc(double start,double end,bool corner)
            {
                if (end-start < 1e-9) return;
                double size = corner ? radius : (start == 0 ? startDisk : endDisk)+radius;
                double x = corner ? u : 0, y = corner ? v : 0;
                MillPoint At(double angle) => Point(x+size*Math.Cos(angle),y+size*Math.Sin(angle));
                var p = At(start);
                if (from.Distance(p)>1e-8) result.Add(new(from,p));
                else p = from;
                from = At(end);
                result.Add(new(p,from,Point(x,y),end-start));
            }
        }
    }
}
