namespace Aetheris.Kernel.Firmament.Drafting;

internal sealed class Edge
{
    public required P2 From, To;
    public double Bulge;
    public string Id = "", Name = "";
    /// <summary>A round that replaces the corner where the next edge begins, and the arc it came from.</summary>
    public (double Radius, P2 Center, string Id)? Round;
    /// <summary>Name of the parameter that sets the round's radius.</summary>
    public string? RoundSize;
    public bool Straight => Bulge == 0;
    public P2 Along => (To - From) * (1 / (To - From).Length);

    public P2 Center
    {
        get
        {
            // Half chord over the tangent of half the angle, to the left of the chord for a positive bulge.
            var chord = To - From; var k = (1 - Bulge * Bulge) / (4 * Bulge);
            return (From + To) * 0.5 + new P2(-chord.Y, chord.X) * k;
        }
    }
    public double Radius => (From - Center).Length;
    /// <summary>Direction of travel at either end.</summary>
    public P2 Tangent(bool atStart)
    {
        if (Straight) return Along;
        var spoke = (atStart ? From : To) - Center;
        var turn = Bulge > 0 ? new P2(-spoke.Y, spoke.X) : new P2(spoke.Y, -spoke.X);
        return turn * (1 / turn.Length);
    }
}

internal sealed class Outline
{
    public required List<Edge> Edges;
    public string Name = "Outer";

    public double Area
    {
        get
        {
            var sum = 0d;
            foreach (var e in Edges)
            {
                sum += P2.Cross(e.From, e.To) / 2;
                if (e.Straight) continue;
                var angle = 4 * Math.Atan(e.Bulge);
                sum += e.Radius * e.Radius * (angle - Math.Sin(angle)) / 2;
            }
            return sum;
        }
    }

    /// <summary>Points along the outline, close enough to tell inside from outside.</summary>
    public IEnumerable<P2> Walk()
    {
        foreach (var e in Edges)
        {
            yield return e.From;
            if (e.Straight) continue;
            var angle = 4 * Math.Atan(e.Bulge); var spoke = e.From - e.Center;
            for (var i = 1; i < 32; i++)
            {
                var (s, c) = Math.SinCos(angle * i / 32);
                yield return e.Center + new P2(spoke.X * c - spoke.Y * s, spoke.X * s + spoke.Y * c);
            }
        }
    }

    public bool Contains(P2 p)
    {
        var points = Walk().ToArray(); var inside = false;
        for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
            if (points[i].Y > p.Y != points[j].Y > p.Y
                && p.X < (points[j].X - points[i].X) * (p.Y - points[i].Y) / (points[j].Y - points[i].Y) + points[i].X) inside = !inside;
        return inside;
    }

    public void Reverse()
    {
        Edges.Reverse();
        foreach (var e in Edges) { (e.From, e.To) = (e.To, e.From); e.Bulge = -e.Bulge; }
    }

    /// <summary>Join loose lines and arcs end to end. Ends within <paramref name="join"/> are the same point; a wider gap is refused, never closed.</summary>
    public static List<Outline> Chain(IEnumerable<Stroke> strokes, double join, List<Finding> findings, Func<P2, string> show)
    {
        var points = new List<P2>(); var ends = new List<List<int>>(); var edges = new List<Edge>();
        int At(P2 p)
        {
            for (var i = 0; i < points.Count; i++) if ((points[i] - p).Length <= join) return i;
            points.Add(p); ends.Add([]); return points.Count - 1;
        }
        foreach (var s in strokes)
        {
            var (a, b) = (At(s.From), At(s.To));
            if (a == b) { findings.Add(new(FindingKind.Refused, $"A line at {show(s.From)} has no length.", s.Id)); continue; }
            ends[a].Add(edges.Count); ends[b].Add(edges.Count);
            edges.Add(new() { From = points[a], To = points[b], Bulge = s.Bulge, Id = s.Id });
        }
        for (var i = 0; i < points.Count; i++)
        {
            if (ends[i].Count == 2) continue;
            var ids = ends[i].Select(e => edges[e].Id).Distinct().ToArray();
            if (ends[i].Count > 2) { findings.Add(new(FindingKind.Refused, $"{ends[i].Count} lines meet at {show(points[i])}. An outline passes through a point once.", ids)); continue; }
            var gap = Enumerable.Range(0, points.Count).Where(j => j != i && ends[j].Count == 1)
                .Select(j => (points[j] - points[i]).Length).DefaultIfEmpty(double.NaN).Min();
            findings.Add(new(FindingKind.Refused, $"The outline is open at {show(points[i])}" + (double.IsNaN(gap) ? "." : $"; the nearest loose end is {DraftText.Number(gap)} mm away."), ids));
        }
        if (findings.Any(f => f.Kind == FindingKind.Refused)) return [];

        var used = new bool[edges.Count]; var loops = new List<Outline>();
        for (var first = 0; first < edges.Count; first++)
        {
            if (used[first]) continue;
            var loop = new Outline { Edges = [edges[first]] }; used[first] = true;
            for (var at = loop.Edges[0].To; at != loop.Edges[0].From;)
            {
                var next = ends[points.IndexOf(at)].First(e => !used[e]); used[next] = true;
                var edge = edges[next];
                if (edge.From != at) { (edge.From, edge.To) = (edge.To, edge.From); edge.Bulge = -edge.Bulge; }
                loop.Edges.Add(edge); at = edge.To;
            }
            if (loop.Area < 0) loop.Reverse();
            loops.Add(loop);
        }
        return loops;
    }

    /// <summary>Put corners back where an arc rounds two straight edges: the corner carries the dimensions and the arc becomes its radius.</summary>
    public void RestoreCorners()
    {
        for (var i = 0; i < Edges.Count && Edges.Count > 3; i++)
        {
            var arc = Edges[i]; if (arc.Straight) continue;
            var before = Edges[(i + Edges.Count - 1) % Edges.Count]; var after = Edges[(i + 1) % Edges.Count];
            if (!before.Straight || !after.Straight || before.Round is not null) continue;
            // Many programs write four decimals. The arc then misses its tangent by about as much, over its radius.
            var slack = Math.Clamp(2e-4 / arc.Radius, 1e-6, 1e-3);
            if ((before.Along - arc.Tangent(true)).Length > slack || (after.Along - arc.Tangent(false)).Length > slack) continue;
            var turn = P2.Cross(before.Along, after.Along); if (Math.Abs(turn) < 1e-6) continue;
            var corner = before.From + before.Along * (P2.Cross(after.From - before.From, after.Along) / turn);
            if (P2.Dot(corner - before.To, before.Along) < 0) continue; // more than half a turn: a lobe, not a rounded corner
            before.Round = (arc.Radius, arc.Center, arc.Id); before.To = corner; after.From = corner;
            Edges.RemoveAt(i--);
        }
    }
}
