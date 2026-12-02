using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>Projects a bounded YZ crown onto an XY Add before constructing any solid topology.</summary>
internal sealed record PrismaticCylindricalRoof(string Owner, double Station, double Top, double MinY, double MaxY,
    double FlatMinY, double FlatMaxY, (double Y, double Z) Center, double Radius, ResolvedProfile2D Footprint)
{
    internal const double Tolerance = 1e-6;
    private static readonly Direction3D AlongX = Direction3D.Create(new Vector3D(1, 0, 0));
    private static readonly Direction3D AlongY = Direction3D.Create(new Vector3D(0, 1, 0));
    private static readonly Direction3D Up = Direction3D.Create(new Vector3D(0, 0, 1));

    // With pockets, arrange the bridge up to the milled plane so the cuts can use their true Z levels.
    // The flat strip stays fixed while the shoulder bands compress towards the cylindrical roof.
    internal double? BandBase { get; init; }
    internal double CapStation => BandBase.HasValue ? Top : Station;
    internal bool AffectsStation(double z) => z == CapStation || BandBase is { } start && z > start && z < Top;
    internal bool InFlatStrip(double y, double margin = 0d) => y >= FlatMinY + margin - Tolerance && y <= FlatMaxY - margin + Tolerance;
    private double Fraction(double z) => BandBase is { } start ? (z - start) / (Top - start) : 1d;
    private bool HorizontalAt(double y) => InFlatStrip(y) || BandBase.HasValue && (y <= MinY || y >= MaxY);

    internal IEnumerable<(double X, double Y)> SeamPoints(LineArcProfileCurve2D curve)
    {
        // Split the continuing vertical walls at the same Y bands as the roof. Beyond the shoulder the seam
        // stays at the compressed shoulder level, so the wall remains continuous through the bridge junction.
        var (minX, maxX) = curve switch
        {
            LineArcLineSegment2D line => (Math.Min(line.Start.X, line.End.X), Math.Max(line.Start.X, line.End.X)),
            LineArcCircularArc2D arc => (arc.Center.X - arc.Radius, arc.Center.X + arc.Radius),
            _ => (0d, 0d),
        };
        if (curve is not (LineArcLineSegment2D or LineArcCircularArc2D)) yield break;
        foreach (var y in new[] { MinY, FlatMinY, FlatMaxY, MaxY })
            foreach (var hit in ProfileArrangementBuilder.IntersectBounded(curve, new LineArcLineSegment2D((minX - 1, y), (maxX + 1, y))).Intersections)
                yield return hit.Point;
    }

    internal bool FitsPocket(ResolvedProfile2D profile)
    {
        if (profile.Loops is not [{ IsOuter: true, Segments: var segments }]) return false;
        return segments.All(segment => segment.Geometry switch
        {
            LineArcLineSegment2D line => InFlatStrip(line.Start.Y, Tolerance * 2) && InFlatStrip(line.End.Y, Tolerance * 2),
            LineArcCircularArc2D arc => ArcInside(arc),
            _ => false,
        });

        bool ArcInside(LineArcCircularArc2D arc)
        {
            var end = arc.StartAngleRadians + arc.SweepAngleRadians;
            var lo = Math.Min(arc.StartAngleRadians, end);
            var hi = Math.Max(arc.StartAngleRadians, end);
            if (!InFlatStrip(OnArc(arc, 0).Y, Tolerance * 2) || !InFlatStrip(OnArc(arc, 1).Y, Tolerance * 2)) return false;
            for (var angle = Math.PI / 2 + Math.Ceiling((lo - Math.PI / 2) / Math.PI) * Math.PI; angle < hi; angle += Math.PI)
                if (!InFlatStrip(arc.Center.Y + arc.Radius * Math.Sin(angle), Tolerance * 2)) return false;
            return true;
        }
    }

    internal static PrismaticCylindricalRoof? FromProfiles(string owner, ResolvedProfile2D footprint,
        ResolvedProfile2D section, double station)
    {
        var frame = section.EffectiveConstructionPlane;
        if (frame.AxisX != AlongY || frame.AxisY != Up || frame.AxisZ != AlongX || frame.Origin != default
            || footprint.Loops is not [{ IsOuter: true, Segments: { Count: 4 } footprintEdges }]
            || section.Loops is not [{ IsOuter: true, Segments: { Count: 4 } sectionEdges }]) return null;

        var perimeter = footprintEdges.Select(s => s.Geometry).OfType<LineArcLineSegment2D>().ToArray();
        if (perimeter.Length != 4 || perimeter.Any(l => !Near(l.Start.X, l.End.X) && !Near(l.Start.Y, l.End.Y))) return null;
        var min = perimeter.Min(l => l.Start.Y);
        var max = perimeter.Max(l => l.Start.Y);
        var lines = sectionEdges.Select(s => s.Geometry).OfType<LineArcLineSegment2D>().OrderBy(l => l.Start.Y).ToArray();
        var arcs = sectionEdges.Select(s => s.Geometry).OfType<LineArcCircularArc2D>().ToArray();
        if (lines is not [var floor, var flat] || arcs is not [var first, var second]
            || !Near(floor.Start.Y, station) || !Near(floor.End.Y, station)
            || !Near(Math.Min(floor.Start.X, floor.End.X), min) || !Near(Math.Max(floor.Start.X, floor.End.X), max)
            || !Near(flat.Start.Y, flat.End.Y) || flat.Start.Y <= station + Tolerance
            || !Near(first.Center.X, second.Center.X) || !Near(first.Center.Y, second.Center.Y) || !Near(first.Radius, second.Radius)
            || first.Center.Y >= station - Tolerance) return null;

        var flatMin = Math.Min(flat.Start.X, flat.End.X);
        var flatMax = Math.Max(flat.Start.X, flat.End.X);
        if (flatMin <= min + Tolerance || flatMax >= max - Tolerance || flatMax <= flatMin + Tolerance
            || first.Center.X <= flatMin || first.Center.X >= flatMax
            || arcs.Any(a => Math.Abs(a.SweepAngleRadians) >= Math.PI / 2)) return null;

        // The endpoints and short arcs fix a single-valued upper semicircle on each shoulder.
        return new(owner, station, flat.Start.Y, min, max, flatMin, flatMax,
            (first.Center.X, first.Center.Y), first.Radius, footprint);
    }

    internal sealed record Patch(PrismaticSectionRegion Region, SurfaceGeometry Surface);

    internal IReadOnlyList<Patch>? Partition(PrismaticSectionStackConstruction stack, List<string> diagnostics)
    {
        var section = stack.Transitions.SingleOrDefault(t => t.Level == CapStation);
        var next = stack.Feature.CriticalLevels.FirstOrDefault(z => z > CapStation, double.PositiveInfinity);
        var roofPockets = (stack.Feature.Pockets ?? []).Where(p => p.SupportFace == Owner + ".Top").Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        bool UnrelatedStation(PrismaticProfileOperation o) => o.Name != Owner && !roofPockets.Contains(o.Name)
            && (AffectsStation(o.From) || AffectsStation(o.To));
        if (section is null || section.UpwardRegions.Count == 0 || section.DownwardRegions.Count > 0
            || Top >= next - Tolerance || stack.PlanarWorkspaceScale != 1d || stack.VariableOuterIntervals is { Count: > 0 }
            || stack.Feature.Operations.Any(UnrelatedStation)
            || stack.Feature.Operations.Any(o => (o.DraftRadians != 0d || o.LoopDraft is not null || o.Transition is not null)
                && o.From <= CapStation && (BandBase is { } bandBase ? o.To > bandBase : o.To >= Station))
            || stack.Feature.CountersinkHoles is { Count: > 0 })
        {
            diagnostics.Add($"compose-roof-station-unsupported:{Owner}: The roof needs its own upward transition with vertical adjacent walls and clearance below the next station.");
            return null;
        }

        var outside = ProfileArrangementBuilder.Difference(stack.Feature.Frame, section.UpwardRegions,
            [new(Footprint, [], [Owner])], $"roof:{Owner}:outside");
        static bool HasOtherCurves(IEnumerable<PrismaticSectionRegion> regions) => regions.SelectMany(r => r.Holes.Prepend(r.Outer))
            .SelectMany(p => p.Loops).SelectMany(l => l.Segments)
            .Any(s => s.Geometry is not (LineArcLineSegment2D or LineArcCircularArc2D));
        if (outside.Arrangement.Diagnostics.Count != 0 || outside.MaterialRegions.Count != 0
            || HasOtherCurves(section.UpwardRegions))
        {
            diagnostics.Add($"compose-roof-footprint-unsupported:{Owner}: All exposed caps at the roof station must use lines and circular arcs inside its footprint.");
            return null;
        }
        if (BandBase.HasValue && stack.Slabs.Any(s => HasOtherCurves(s.MaterialRegions) || HasOtherCurves(s.UpperRegions)))
        {
            diagnostics.Add($"compose-roof-pocket-wall-unsupported:{Owner}: A roof pocket needs a line-and-arc stack.");
            return null;
        }

        var x = Footprint.Loops[0].Segments.Select(s => ((LineArcLineSegment2D)s.Geometry).Start.X).ToArray();
        var wall = SurfaceGeometry.FromCylinder(new CylinderSurface(new Point3D(0, Center.Y, Center.Z), AlongX, Radius, Up));
        var flat = SurfaceGeometry.FromPlane(new PlaneSurface(new Point3D(0, 0, Top), Up, AlongX));
        var patches = new List<Patch>();
        foreach (var (min, max, surface) in new[] { (MinY, FlatMinY, wall), (FlatMinY, FlatMaxY, flat), (FlatMaxY, MaxY, wall) })
        {
            var strip = Strip(x.Min() - 1d, x.Max() + 1d, min, max);
            var result = ProfileArrangementBuilder.Intersection(stack.Feature.Frame, [section.UpwardRegions, [strip]], $"roof:{Owner}:strip");
            diagnostics.AddRange(result.Arrangement.Diagnostics);
            if (result.Arrangement.Diagnostics.Count != 0) return null;
            patches.AddRange(result.MaterialRegions.Select(region => new Patch(region, surface)));
        }
        if (patches.Count > 0) return patches;
        diagnostics.Add($"compose-roof-empty:{Owner}: No roof boundary remains exposed.");
        return null;

        PrismaticSectionRegion Strip(double minX, double maxX, double lowY, double highY)
        {
            (double X, double Y)[] corners = [(minX, lowY), (maxX, lowY), (maxX, highY), (minX, highY)];
            var segments = corners.Select((p, i) => new ResolvedProfileSegment2D($"Band{i}", new LineArcLineSegment2D(p, corners[(i + 1) % 4]),
                new($"roof:{Owner}:band{i}", Owner, string.Empty, "roof-band", "XY"))).ToArray();
            return new(new ResolvedProfile2D(Owner, "XY", [new("Outer", true, segments)]), [], [Owner]);
        }
    }

    internal double Height(double y, double station)
    {
        var height = InFlatStrip(y) ? Top : CylinderHeight(BandBase.HasValue ? Math.Clamp(y, MinY, MaxY) : y);
        return BandBase.HasValue ? station + Fraction(station) * (height - Top) : height;
    }

    private double CylinderHeight(double y)
        => Center.Z + Math.Sqrt(Radius * Radius - (y - Center.Y) * (y - Center.Y));

    internal (CurveGeometry Curve, ParameterInterval Trim, bool Sense)? Lift(LineArcProfileCurve2D profile,
        (double X, double Y) mid, Point3D start, Point3D end, double station)
    {
        var fraction = Fraction(station);
        var centerZ = BandBase.HasValue ? station + fraction * (Center.Z - Top) : Center.Z;
        if (profile is LineArcLineSegment2D && Near(start.Z, end.Z)) return Line(start, end);
        if (profile is LineArcLineSegment2D && Near(start.X, end.X))
        {
            var center = new Point3D(start.X, Center.Y, centerZ);
            var a = Math.Atan2((start.Z - centerZ) / fraction, start.Y - Center.Y);
            var b = Math.Atan2((end.Z - centerZ) / fraction, end.Y - Center.Y);
            var curve = fraction == 1d ? CurveGeometry.FromCircle(new Circle3Curve(center, AlongX, Radius, AlongY))
                : CurveGeometry.FromEllipse(new Ellipse3Curve(center, AlongX, Radius, Radius * fraction, AlongY));
            return (curve,
                new ParameterInterval(Math.Min(a, b), Math.Max(a, b)), a < b);
        }
        if (profile is LineArcCircularArc2D arc && HorizontalAt(mid.Y))
        {
            var from = arc.StartAngleRadians;
            var to = from + arc.SweepAngleRadians;
            return (CurveGeometry.FromCircle(new Circle3Curve(new Point3D(arc.Center.X, arc.Center.Y, start.Z), Up, arc.Radius, AlongX)),
                new ParameterInterval(Math.Min(from, to), Math.Max(from, to)), from < to);
        }

        // Hermite error is bounded using the fourth derivative of the lifted trim.
        // Circle derivatives contribute their angle sweep to each successive derivative.
        var distance = mid.Y < FlatMinY ? Math.Abs(MinY - Center.Y) : Math.Abs(MaxY - Center.Y);
        var root = Math.Sqrt(Radius * Radius - distance * distance);
        var r2 = Radius * Radius;
        var h1 = distance / root;
        var h2 = r2 / Math.Pow(root, 3);
        var h3 = 3 * r2 * distance / Math.Pow(root, 5);
        var h4 = 3 * r2 * (r2 + 4 * distance * distance) / Math.Pow(root, 7);
        var y1 = Math.Abs(end.Y - start.Y);
        double y2 = 0d, y3 = 0d, y4 = 0d;
        if (profile is LineArcCircularArc2D curved)
        {
            var sweep = Math.Abs(curved.SweepAngleRadians);
            y1 = curved.Radius * sweep;
            y2 = y1 * sweep;
            y3 = y2 * sweep;
            y4 = y3 * sweep;
        }
        var bound = y4 * (1 + h1) + h2 * (4 * y1 * y3 + 3 * y2 * y2)
            + 6 * h3 * y1 * y1 * y2 + h4 * Math.Pow(y1, 4);
        var spanCount = Math.Ceiling(Math.Pow(bound / (384 * 1e-8), 0.25));
        if (!double.IsFinite(spanCount) || spanCount > 1024 || profile is not (LineArcLineSegment2D or LineArcCircularArc2D)) return null;
        var interval = new ParameterInterval(0, 1);
        var spline = BoundaryComposePlanner.FitBoundaryTrim(interval, start, end, Math.Max(1, (int)spanCount), Sample);
        return (CurveGeometry.FromBSpline(spline), interval, true);

        (Point3D Point, Vector3D Tangent) Sample(double t)
        {
            var (x, y, dx, dy) = profile is LineArcCircularArc2D circle ? OnArc(circle, t)
                : (start.X + t * (end.X - start.X), start.Y + t * (end.Y - start.Y), end.X - start.X, end.Y - start.Y);
            var z = CylinderHeight(y);
            return (new(x, y, centerZ + fraction * (z - Center.Z)), new(dx, dy, -fraction * (y - Center.Y) * dy / (z - Center.Z)));
        }
    }

    internal static (double X, double Y, double Dx, double Dy) OnArc(LineArcCircularArc2D arc, double t)
    {
        var angle = arc.StartAngleRadians + t * arc.SweepAngleRadians;
        var x = arc.Radius * Math.Cos(angle);
        var y = arc.Radius * Math.Sin(angle);
        return (arc.Center.X + x, arc.Center.Y + y, -y * arc.SweepAngleRadians, x * arc.SweepAngleRadians);
    }

    private static (CurveGeometry, ParameterInterval, bool) Line(Point3D start, Point3D end)
    {
        var delta = end - start;
        return (CurveGeometry.FromLine(new Line3Curve(start, Direction3D.FromNonzeroDisplacement(delta))), new ParameterInterval(0, delta.Length), true);
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) <= Tolerance;
}
