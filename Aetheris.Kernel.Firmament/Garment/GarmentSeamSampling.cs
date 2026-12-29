namespace Aetheris.Kernel.Firmament.Garment;

/// <summary>Chooses matching boundary samples for the two sides of every seam before either panel is meshed.
/// The sides may differ in length (that is ease) and in how many curves they are drawn with.</summary>
internal static class GarmentSeamSampling
{
    private sealed record Side(string Panel, IReadOnlyList<(string Name, double From, double To)> Spans, double LengthMm);

    public static Dictionary<string, Dictionary<string, double[]>> Plan(GarmentSource source)
    {
        var plan = new Dictionary<string, Dictionary<string, double[]>>(StringComparer.Ordinal);
        foreach (var seam in source.Stitches)
        {
            if (Resolve(source, seam.A) is not { } a || Resolve(source, seam.B) is not { } b)
            {
                continue; // The compiler reports unknown references in its own words.
            }
            double mesh = source.MeshSize * 1000d;
            double longest = Math.Max(a.LengthMm, b.LengthMm);
            // Every corner of either side is a sample on both. Corners that nearly coincide become one.
            var corners = a.Spans.Skip(1).Select(span => (A: span.From, B: double.NaN))
                .Concat(b.Spans.Skip(1).Select(span => (A: double.NaN, B: seam.Reversed ? 1 - span.From : span.From)))
                .OrderBy(corner => double.IsNaN(corner.A) ? corner.B : corner.A).ToList();
            var nodes = new List<(double A, double B)> { (0, 0) };
            for (int i = 0; i < corners.Count; i++)
            {
                var here = corners[i];
                if (i + 1 < corners.Count && double.IsNaN(here.A) != double.IsNaN(corners[i + 1].A))
                {
                    var next = corners[i + 1];
                    double at = double.IsNaN(here.A) ? here.B : here.A;
                    double after = double.IsNaN(next.A) ? next.B : next.A;
                    if ((after - at) * longest < mesh * .3)
                    {
                        nodes.Add(double.IsNaN(here.A) ? (next.A, here.B) : (here.A, next.B));
                        i++;
                        continue;
                    }
                }
                double single = double.IsNaN(here.A) ? here.B : here.A;
                nodes.Add((single, single));
            }
            nodes.Add((1, 1));
            var full = new List<(double A, double B)> { nodes[0] };
            for (int i = 1; i < nodes.Count; i++)
            {
                double length = Math.Max((nodes[i].A - nodes[i - 1].A) * a.LengthMm, (nodes[i].B - nodes[i - 1].B) * b.LengthMm);
                int count = Math.Clamp((int)Math.Ceiling(length / (mesh * .9)), nodes.Count == 2 ? 2 : 1, 4096);
                for (int part = 1; part <= count; part++)
                {
                    double t = (double)part / count;
                    full.Add((nodes[i - 1].A + (nodes[i].A - nodes[i - 1].A) * t, nodes[i - 1].B + (nodes[i].B - nodes[i - 1].B) * t));
                }
            }
            Assign(a, full.Select(node => node.A).ToArray());
            Assign(b, seam.Reversed ? full.Select(node => 1 - node.B).Reverse().ToArray() : full.Select(node => node.B).ToArray());
        }
        return plan;

        void Assign(Side side, double[] fractions)
        {
            if (!plan.TryGetValue(side.Panel, out var spans))
            {
                plan.Add(side.Panel, spans = new(StringComparer.Ordinal));
            }
            foreach (var (name, from, to) in side.Spans)
            {
                var inside = fractions.Where(f => f > from + 1e-9 && f < to - 1e-9).Select(f => (f - from) / (to - from));
                spans[name] = [0, .. inside, 1];
            }
        }
    }

    private static Side? Resolve(GarmentSource source, string reference)
    {
        int separator = reference.IndexOf(".edges.", StringComparison.Ordinal);
        if (separator < 1)
        {
            return null;
        }
        string panelName = reference[..separator];
        string edge = reference[(separator + 7)..];
        var panel = source.Panels.SingleOrDefault(candidate => candidate.Name == panelName || candidate.Identity == panelName);
        if (panel is null || panel.Profile.Loops.Count != 1)
        {
            return null;
        }
        var segments = panel.Profile.Loops[0].Segments.ToDictionary(segment => segment.Name, StringComparer.Ordinal);
        var names = new List<string>();
        if (!Expand(edge, 0))
        {
            return null;
        }
        double[] lengths = names.Select(name => GarmentPatternInspection.CurveLength(segments[name].Geometry)).ToArray();
        double total = lengths.Sum();
        var spans = new List<(string, double, double)>();
        double at = 0;
        for (int i = 0; i < names.Count; i++)
        {
            spans.Add((names[i], at / total, i + 1 == names.Count ? 1 : (at + lengths[i]) / total));
            at += lengths[i];
        }
        return new(panel.Identity, spans, total);

        bool Expand(string name, int depth)
        {
            if (segments.ContainsKey(name))
            {
                names.Add(name);
                return true;
            }
            var edit = (panel.Profile.BoundaryEdits ?? []).FirstOrDefault(candidate => candidate.Name == name);
            return edit is not null && depth < 16 && edit.Descendants.All(descendant => Expand(descendant, depth + 1));
        }
    }
}
