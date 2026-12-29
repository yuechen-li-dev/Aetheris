using static Aetheris.Kernel.Firmament.Assembly.AssemblyPullSweep;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record AssemblySupportCheck(string? Removed, string Status, string Part, string[] Supports,
    double? MarginMm, string Message);
public sealed record AssemblySupportReport(string? Gravity, IReadOnlyList<AssemblySupportCheck> States,
    AssemblySupportCheck? Failure);

/// <summary>Static screening on rigid homogeneous solids under a common gravity.
/// Frictionless horizontal patches carry compression only. One admissible set of
/// reactions is sufficient. Failure after a nonunique split is inconclusive.</summary>
internal sealed class AssemblySupport
{
    private const double Eps = 1e-8;
    private readonly record struct Bearing(Part On, Point Position);
    private readonly record struct Load(double Weight, double XMoment, double YMoment, bool Split = false)
    {
        internal Point Center => new(XMoment/Weight, YMoment/Weight, 0);
        internal Load Add(double force, Point p, bool split) =>
            new(Weight+force, XMoment+force*p.X, YMoment+force*p.Y, Split || split);
    }
    private readonly Dictionary<Part, Load> weights = [];
    private readonly Dictionary<Part, Bearing[]> bearings = [];
    private readonly string anchor;
    private readonly Budget budget;

    internal AssemblySupport(Part[] parts, string anchor, int gravity, Budget budget)
    {
        this.anchor = anchor;
        this.budget = budget;
        int axis = gravity/2, up = gravity%2 == 0 ? -1 : 1;
        var origin = parts.Single(p => p.Item.Path == anchor).Vertices[0].Project(axis);
        Point Local(Point p)
        {
            var q = p.Project(axis);
            return new(q.X-origin.X, q.Y-origin.Y, q.Z-origin.Z);
        }

        var tops = new List<(Part Owner, Face Face)>();
        var seats = new List<(Part Owner, Face Face)>();
        foreach (var part in parts)
        {
            // Signed tetrahedra about a nearby point, including holes. The sign
            // also accounts for a reversed mesh or a reflected occurrence.
            var reference = Local(part.Vertices[0]);
            double volume = 0, x = 0, y = 0;
            var planes = new List<(Face Face, int Sign)>();
            for (int i = 0; i < part.Indices.Length; i += 3)
            {
                budget.Spend();
                var a = Local(part.Vertices[part.Indices[i]]);
                var b = Local(part.Vertices[part.Indices[i+1]]);
                var c = Local(part.Vertices[part.Indices[i+2]]);
                var v = (a.Z-reference.Z)*Cross(reference,b,c) + (b.Z-reference.Z)*Cross(reference,c,a)
                    + (c.Z-reference.Z)*Cross(reference,a,b);
                volume += v;
                x += v*(a.X+b.X+c.X+reference.X)/4;
                y += v*(a.Y+b.Y+c.Y+reference.Y)/4;
                if (Math.Abs(a.Z-b.Z) > Eps || Math.Abs(a.Z-c.Z) > Eps) continue;
                var area = Cross(a,b,c);
                if (area != 0) planes.Add((area > 0 ? new(a,b,c) : new(a,c,b), Math.Sign(area)));
            }
            if (!double.IsFinite(volume) || Math.Abs(volume) < 1e-12 || !double.IsFinite(x) || !double.IsFinite(y))
                throw new Unresolved($"Cannot establish the mass center of {part.Item.Path}.");
            int sign = Math.Sign(volume);
            weights[part] = new(Math.Abs(volume), sign*x, sign*y);
            foreach (var plane in planes)
            {
                if (plane.Sign == sign*up) tops.Add((part,plane.Face));
                else if (part.Item.Path != anchor) seats.Add((part,plane.Face));
            }
        }

        // Coincident plane alone is insufficient. Intersect actual triangles,
        // so holes, slots and concave seats contribute no imaginary contacts.
        tops.Sort((a,b) => a.Face.A.Z.CompareTo(b.Face.A.Z));
        var patches = new Dictionary<(Part,Part), List<Bearing>>();
        Span<Point> polygon = stackalloc Point[8];
        int first = 0;
        foreach (var (owner, seat) in seats.OrderBy(s => s.Face.A.Z))
        {
            while (first < tops.Count && tops[first].Face.A.Z < seat.A.Z-Eps) first++;
            for (int j = first; j < tops.Count && tops[j].Face.A.Z <= seat.A.Z+Eps; j++)
            {
                budget.Spend();
                var (on, top) = tops[j];
                if (owner == on || seat.X1 <= top.X0 || top.X1 <= seat.X0 || seat.Y1 <= top.Y0 || top.Y1 <= seat.Y0) continue;
                int n = Intersect(seat,top,Eps,polygon);
                if (n == 0) continue;
                if (!patches.TryGetValue((owner,on),out var points)) patches[(owner,on)] = points = [];
                for (int k = 0; k < n; k++) points.Add(new(on,polygon[k]));
            }
        }
        foreach (var part in parts)
            bearings[part] = patches.Where(p => p.Key.Item1 == part).SelectMany(p => Hull(p.Value)).ToArray();
    }

    private static Bearing[] Hull(IEnumerable<Bearing> points)
    {
        var sorted = points.OrderBy(p => p.Position.X).ThenBy(p => p.Position.Y)
            .ThenBy(p => p.On.Item.Path,StringComparer.Ordinal).DistinctBy(p => (p.Position.X,p.Position.Y)).ToArray();
        if (sorted.Length < 3) return [];
        var hull = new List<Bearing>();
        void Append(Bearing p, int start)
        {
            while (hull.Count >= start+2 && Cross(hull[^2].Position,hull[^1].Position,p.Position) <= 0)
                hull.RemoveAt(hull.Count-1);
            hull.Add(p);
        }
        foreach (var p in sorted) Append(p,0);
        int lower = hull.Count-1;
        for (int i = sorted.Length-2; i >= 0; i--) Append(sorted[i],lower);
        hull.RemoveAt(hull.Count-1);
        return hull.ToArray();
    }

    internal AssemblySupportCheck? Check(List<Part> remaining, Part? removed)
    {
        string? path = removed?.Item.Path;
        string state = path == null ? "Initial assembly" : $"Removing {path}";
        var loads = remaining.Where(p => p != removed).ToDictionary(p => p, p => weights[p]);
        var pending = loads.Keys.Where(p => p.Item.Path != anchor).ToList();
        AssemblySupportCheck? limiting = null;
        while (pending.Count > 0)
        {
            // Resolve loads from the top down. A support receives the actual
            // force and first moments carried by the parts above it.
            var loaded = pending.SelectMany(p => bearings[p]).Select(b => b.On).ToHashSet();
            var part = pending.FirstOrDefault(p => !loaded.Contains(p));
            if (part == null) return new(path,"Unresolved",pending[0].Item.Path,[],null,
                $"{state}: cyclic contacts around {pending[0].Item.Path}. Check a simpler supported stack.");
            pending.Remove(part);
            var name = part.Item.Path;
            var points = bearings[part].Where(b => loads.ContainsKey(b.On)).ToArray();
            var on = points.Select(b => b.On.Item.Path).Distinct().Order(StringComparer.Ordinal).ToArray();
            foreach (var _ in points) budget.Spend();
            var polygon = Hull(points);
            string fix = path == null ? "Check gravity and the bearing faces." : $"Remove {name} first or add a support.";
            if (polygon.Length < 3) return new(path,"Blocked",name,on,null,
                $"{state}: {name} has no load-bearing seat under gravity. {fix}");
            var load = loads[part];
            var center = load.Center;
            double margin = double.PositiveInfinity;
            for (int i = 0; i < polygon.Length; i++)
            {
                var a = polygon[i].Position;
                var b = polygon[(i+1)%polygon.Length].Position;
                margin = Math.Min(margin, Cross(a,b,center)/double.Hypot(b.X-a.X,b.Y-a.Y));
            }
            if (!double.IsFinite(margin)) throw new Unresolved($"Cannot resolve the support margin of {name}.");
            if (margin <= Eps)
            {
                var outcome = load.Split ? "Unresolved" : "Blocked";
                var why = load.Split ? "Cannot verify the load split" : "Tipping risk";
                return new(path,outcome,name,on,margin,FormattableString.Invariant(
                    $"{state}: {why} for {name} on {string.Join(", ",on)}. Support margin {margin:G5} mm. {fix}"));
            }
            if (limiting == null || margin < limiting.MarginMm)
                limiting = new(path,"Clear",name,on,margin,FormattableString.Invariant(
                    $"{state}: {name} has the smallest support margin ({margin:G5} mm)."));

            if (on.Length == 1)
            {
                var support = polygon[0].On;
                loads[support] = loads[support].Add(load.Weight, center, load.Split);
                continue;
            }
            // Split through the mean of the real bearing points and an edge
            // of the hull. The mean reaction is shared equally by the points.
            // This avoids arbitrarily loading opposite corners on symmetric seats.
            var mean = new Point(points.Average(p => p.Position.X),points.Average(p => p.Position.Y),0);
            bool balanced = false;
            for (int i = 0; i < polygon.Length; i++)
            {
                var b = polygon[i]; var c = polygon[(i+1)%polygon.Length];
                double u = Cross(b.Position,c.Position,center), v = Cross(c.Position,mean,center),
                    w = Cross(mean,b.Position,center);
                if (u < 0 || v < 0 || w < 0 || u+v+w <= 0) continue;
                void Transfer(Bearing p, double weight)
                {
                    if (weight > 0) loads[p.On] = loads[p.On].Add(load.Weight*(weight/(u+v+w)),p.Position,true);
                }
                foreach (var p in points) Transfer(p,u/points.Length);
                Transfer(b,v); Transfer(c,w);
                balanced = true;
                break;
            }
            if (!balanced) throw new Unresolved($"Cannot resolve shared loads under {name}.");
        }
        return limiting;
    }
}
