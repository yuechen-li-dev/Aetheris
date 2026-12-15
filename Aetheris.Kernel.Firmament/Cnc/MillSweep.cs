using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Continuum.Cir;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Geometric witnesses for a rounded rectangle or a disk inside open rectangular stock.
/// Half extents describe the pocket, or the blank for an exterior cut.</summary>
internal sealed record MillArea(LineArcProfileLoop2D Loop, MillPoint Center, double HalfX, double HalfY,
    double Radius, MillPoint StockCenter)
{
    internal bool Island => Loop.IsHole;
    internal double ClearedArea(double allowance) => Island
        ? 4 * HalfX * HalfY - Math.PI * Math.Pow(Radius + allowance, 2)
        : 4 * (HalfX - allowance) * (HalfY - allowance) - (4 - Math.PI) * Math.Pow(Radius - allowance, 2);

    // Positive on the side that may be removed.
    internal double Clearance(MillPoint p)
    {
        if (Island) return Center.Distance(p) - Radius;
        var x = Math.Abs(p.X - Center.X) - HalfX + Radius;
        var y = Math.Abs(p.Y - Center.Y) - HalfY + Radius;
        return Radius - double.Hypot(Math.Max(0, x), Math.Max(0, y)) - Math.Min(0, Math.Max(x, y));
    }

    internal static MillArea Read(Removal region, bool island, Blank blank, double[] origin)
    {
        InvalidDataException Unsupported() => new(island
            ? "Use a single circular island with open rectangular stock around it."
            : "Use an axis-aligned rounded rectangle with four tangent, equal-radius corners and no islands.");
        var shape = region.Region;
        if (shape.Holes.Count != (island ? 1 : 0)) throw Unsupported();
        var source = island ? shape.Holes[0] : shape.Outer;
        var curves = source.Loops.Single().Segments.Select(s => s.Geometry).ToArray();
        if (curves is [LineArcFullCircle2D circle])
            curves = [new LineArcCircularArc2D(circle.Center, circle.Radius, 0, Math.Tau)];
        var arcs = curves.OfType<LineArcCircularArc2D>().ToArray();
        var lines = curves.OfType<LineArcLineSegment2D>().ToArray();
        if (arcs.Length == 0 || lines.Length + arcs.Length != curves.Length) throw Unsupported();
        var r = arcs[0].Radius;
        var minX = arcs.Min(a => a.Center.X);
        var minY = arcs.Min(a => a.Center.Y);
        var spanX = arcs.Max(a => a.Center.X) - minX;
        var spanY = arcs.Max(a => a.Center.Y) - minY;
        var center = new MillPoint(minX + spanX / 2 - origin[0], minY + spanY / 2 - origin[1]);
        if (arcs.Any(a => Math.Abs(a.Radius - r) > 1e-7) ||
            Math.Abs(arcs.Sum(a => Math.Abs(a.SweepAngleRadians)) - Math.Tau) > 1e-7) throw Unsupported();
        if (island)
        {
            if (lines.Length != 0 || spanX > 1e-7 || spanY > 1e-7) throw Unsupported();
            // A single full turn needs at least two arcs for the tangent offset and the SVG consumer.
            curves = Enumerable.Range(0, 4).Select(i => new LineArcCircularArc2D(arcs[0].Center, r,
                i * Math.PI / 2, Math.PI / 2)).ToArray<LineArcProfileCurve2D>();
        }
        else if (arcs.Length != 4 || lines.Length != 4 || spanX <= 0 || spanY <= 0 ||
            arcs.Any(a => Math.Abs(Math.Abs(a.SweepAngleRadians) - Math.PI / 2) > 1e-7) ||
            lines.Any(l => Math.Min(Math.Abs(l.Start.X - l.End.X), Math.Abs(l.Start.Y - l.End.Y)) > 1e-7) ||
            curves.Where((c, i) => !ProfileDraftOffset.IsTangentJunction(c, curves[(i + 1) % curves.Length])).Any())
            throw Unsupported();

        var area = new MillArea(new(curves, island), center, island ? blank.Width / 2 : spanX / 2 + r,
            island ? blank.Depth / 2 : spanY / 2 + r, r, new(-origin[0], -origin[1]));
        if (Math.Abs(area.ClearedArea(0) - region.Area) > 1e-6) throw Unsupported();
        return area;
    }
}

/// <summary>Check analytic wall clearance and independently sample the swept disk union.
/// The coverage grid is a diagnostic, not a continuous coverage certificate.</summary>
internal static class MillSweep
{
    internal static SweepCheck Check(MillArea area, List<MillMove[]> chains, double radius, double allowance, bool fill,
        IContinuumRegion? rest, double probeZ, MillStage? previous)
    {
        var moves = chains.SelectMany(c => c).ToArray();
        // Pockets are convex: straight segments attain minimum clearance at an endpoint.
        // Island arcs can also roll around the evolving outer corners.
        double Closest(MillMove m)
        {
            if (m.Center is { } c)
            {
                var r = c.Distance(m.Start);
                if (area.Island) return ArcDistance(m,area.Center) - area.Radius;
                var dx = Math.Abs(c.X - area.Center.X) - (area.HalfX - area.Radius);
                var dy = Math.Abs(c.Y - area.Center.Y) - (area.HalfY - area.Radius);
                return area.Radius - r - double.Hypot(dx, dy);
            }
            return area.Island ? LineDistance(m, area.Center) - area.Radius :
                Math.Min(area.Clearance(m.Start), area.Clearance(m.End));
        }
        var clearance = moves.Min(Closest) - radius;
        if (!double.IsFinite(clearance) || clearance < allowance - 1e-6)
            throw new InvalidDataException($"Swept cutter violates the requested wall clearance by {allowance - clearance:0.######} mm.");
        if (Math.Abs(clearance) < 1e-9) clearance = 0;
        if (!fill) return new(clearance, 0, 0, 0);

        var origin = area.Island ? area.StockCenter : area.Center;
        double x0 = origin.X - area.HalfX, y0 = origin.Y - area.HalfY;
        var pitch = Math.Max(Math.Min(0.2, radius / 5), Math.Max(area.HalfX, area.HalfY) / 512);
        int nx = (int)Math.Ceiling(2 * area.HalfX / pitch), ny = (int)Math.Ceiling(2 * area.HalfY / pitch);
        // Re-sweep the rougher at the finishing pitch. A nominally empty CIR cell
        // is never sufficient evidence to leave out a physical cutter pass.
        var swept = Raster(moves, radius);
        var prior = previous == null ? null : Raster(previous.Chains.SelectMany(c => c), previous.Diameter / 2);
        int samples = 0, missed = 0, cleared = 0;
        for (int y = 0; y < ny; y++)
        for (int x = 0; x < nx; x++)
        {
            var p = Point(x, y);
            if (p.X > x0 + 2 * area.HalfX || p.Y > y0 + 2 * area.HalfY || area.Clearance(p) < allowance) continue;
            samples++;
            var index = y * nx + x;
            if (prior != null && prior[index] && rest!.Classify(new(p.X, p.Y, probeZ), 0) == ContinuumPointClassification.Outside)
                cleared++;
            else if (!swept[index]) missed++;
        }
        if (missed != 0 || samples == 0)
            throw new InvalidDataException($"Sweep coverage failed ({missed} misses in {samples} samples). Check the region and reduce step-over.");
        return new(clearance, pitch, samples, missed) { PreviouslyCleared = cleared };

        MillPoint Point(int x, int y) => new(x0 + (x + 0.5) * pitch, y0 + (y + 0.5) * pitch);

        bool[] Raster(IEnumerable<MillMove> strokes, double radius)
        {
            var swept = new bool[nx * ny];
            foreach (var m in strokes)
            {
                var arcR = m.Center?.Distance(m.Start) ?? 0;
                double start = m.Center is { } c ? Math.Atan2(m.Start.Y - c.Y, m.Start.X - c.X) : 0;
                double xMin = m.Center?.X - arcR ?? Math.Min(m.Start.X, m.End.X);
                double xMax = m.Center?.X + arcR ?? Math.Max(m.Start.X, m.End.X);
                double yMin = m.Center?.Y - arcR ?? Math.Min(m.Start.Y, m.End.Y);
                double yMax = m.Center?.Y + arcR ?? Math.Max(m.Start.Y, m.End.Y);
                int x1 = Math.Max(0, (int)Math.Floor((xMin - radius - x0) / pitch));
                int y1 = Math.Max(0, (int)Math.Floor((yMin - radius - y0) / pitch));
                int x2 = Math.Min(nx - 1, (int)Math.Ceiling((xMax + radius - x0) / pitch));
                int y2 = Math.Min(ny - 1, (int)Math.Ceiling((yMax + radius - y0) / pitch));
                for (int y = y1; y <= y2; y++)
                for (int x = x1; x <= x2; x++)
                {
                    if (swept[y * nx + x]) continue;
                    var point = Point(x, y);
                    if (m.Center is not { } center)
                        swept[y * nx + x] = LineDistance(m, point) <= radius + 1e-7;
                    else
                    {
                        swept[y * nx + x] = ArcDistance(m,point,start,arcR) <= radius + 1e-7;
                    }
                }
            }
            return swept;
        }
    }

    internal static double ArcDistance(MillMove m, MillPoint point)
    {
        var c = m.Center!.Value;
        return ArcDistance(m,point,Math.Atan2(m.Start.Y-c.Y,m.Start.X-c.X),m.Start.Distance(c));
    }

    private static double ArcDistance(MillMove m, MillPoint point, double start, double radius)
    {
        var c = m.Center!.Value;
        var a = Math.Atan2(point.Y-c.Y,point.X-c.X);
        var turn = ((a-start)*Math.Sign(m.Sweep)+Math.Tau)%Math.Tau;
        return turn <= Math.Abs(m.Sweep) ? Math.Abs(point.Distance(c)-radius)
            : Math.Min(point.Distance(m.Start),point.Distance(m.End));
    }

    internal static double LineDistance(MillMove m, MillPoint p)
    {
        double x = m.End.X - m.Start.X, y = m.End.Y - m.Start.Y;
        var length2 = x * x + y * y;
        var t = length2 == 0 ? 0 : Math.Clamp(((p.X - m.Start.X) * x + (p.Y - m.Start.Y) * y) / length2, 0, 1);
        return double.Hypot(p.X - m.Start.X - t * x, p.Y - m.Start.Y - t * y);
    }
}
