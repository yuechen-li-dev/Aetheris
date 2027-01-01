using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Geometry.Curves;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>The deliberately conservative semantic admission rule for Blind DrillPoint holes.</summary>
public enum BlindDrillClearancePolicy { FullRadiusThroughTotalDepth }

/// <summary>Classification of the full-radius transverse blind clearance corridor.</summary>
public enum BlindDrillToolCorridorClassification
{
    CorridorProven, MouthUnsupported, ShaftBoundaryCrossing, ShaftVoidIntersection,
    ConeBoundaryCrossing, ConeVoidIntersection, TipOutsideMaterial,
    FullRadiusTipClearanceFailed, InnerVoidIntersection, DisconnectedHostCorridor, TangentialAmbiguity, Unsupported
}

public enum SectionRectangleCorridorClassification { FullyContained, CrossesOuterBoundary, IntersectsInnerVoid, Tangential, Ambiguous, UnsupportedBoundary }

public sealed record SectionRectangleCorridorProof(
    double ZFrom, double ZTo, double AxisFrom, double AxisTo, double CrossFrom, double CrossTo,
    string ToolPart, SectionRectangleCorridorClassification Classification, IReadOnlyList<string> Provenance,
    string Detail);

public sealed record BlindDrillToolCorridorEvidence(
    string HoleId, string HostId, string ConstructionPlaneId, double[] Mouth, double[] Axis,
    double Radius, double ShaftDepth, double TipLength, double TotalDepth, double PointAngle,
    IReadOnlyList<SectionRectangleCorridorProof> ShaftSliceProofs,
    IReadOnlyList<SectionRectangleCorridorProof> ConeSliceProofs,
    BlindDrillClearancePolicy ValidationPolicy,
    double? RemainingWall, BlindDrillToolCorridorClassification Classification,
    IReadOnlyList<string> Diagnostics, IReadOnlyList<string> Provenance);

/// <summary>
/// Bounded transverse (+/-X, +/-Y) blind-drill proof. At each world-Z slab it
/// proves the full shaft-radius cylindrical clearance envelope in the slab's
/// native XY material region. The actual B-rep remains a shaft plus conical
/// DrillPoint; this clearance cylinder is a visible, deliberate semantic
/// superset through TotalDepth.
/// </summary>
internal static class TransverseBlindDrillToolCorridor
{
    private const double Tol = 1e-8;
    private const double EntryInset = 1e-5;

    public static BlindDrillToolCorridorEvidence Prove(AirHoleFeature feature, PrismaticSectionStackConstruction stack, AirConstructionPlaneHolePlacement placement,
        ConstructionPlane? topEntryFrame = null)
    {
        var diagnostics = new List<string>(); var mouth = placement.WorldMouthCenter; var axis = placement.AxisZ.ToVector();
        if (feature.Termination is not AirHoleTermination.DrillPoint point || feature.EndCondition is AirHoleEndCondition.ThroughAll)
            return Fail("BlindDrillToolCorridorRequiresBlindDrillPoint", BlindDrillToolCorridorClassification.Unsupported);
        if (topEntryFrame is null && !SignedTransverse(axis, placement)) return Fail("BlindDrillToolCorridorOrientationUnsupported: admitted axes are signed world +/-X and +/-Y.", BlindDrillToolCorridorClassification.Unsupported);
        var tip = feature.Shaft.Radius / Math.Tan(point.PointAngleDegrees * Math.PI / 360d);
        var shaft = feature.EndCondition switch
        {
            AirHoleEndCondition.ShaftDepth d => d.Value,
            AirHoleEndCondition.TotalDepth d => d.Value - tip,
            _ => double.NaN
        };
        if (!double.IsFinite(shaft) || shaft < -Tol || tip <= Tol)
            return Fail("BlindDrillToolCorridorDepthInvalid", BlindDrillToolCorridorClassification.Unsupported);

        var total = shaft + tip; var radius = feature.Shaft.Radius;
        if (topEntryFrame is not null)
        {
            if (shaft <= Tol || !double.IsFinite(total))
                return Fail("BlindDrillToolCorridorDepthInvalid: a top drill must leave a positive cylindrical shaft.", BlindDrillToolCorridorClassification.Unsupported);
            var local = topEntryFrame.ToLocal(mouth);
            var bottom = local.Z - total;
            // Include a small interval beyond the tip so contact with the bottom
            // never passes as a blind cut. Every crossed slab must clear the disk.
            var clearanceBottom = bottom - 2d * Tol;
            if (stack.Feature.Roof is { BandBase: { } roofBase } roof && local.Z > roofBase && clearanceBottom < roof.Top
                && !roof.InFlatStrip(local.Y, radius + EntryInset))
                return Fail("BlindDrillToolCorridorAxialRoofStrip: the tool disk must clear the edge of the milled strip.", BlindDrillToolCorridorClassification.Unsupported);
            var axialSlabs = stack.Slabs.Where(s => s.To > clearanceBottom && s.From < local.Z - Tol)
                .OrderBy(s => s.From).ToArray();
            if (!Covers(axialSlabs, clearanceBottom, local.Z))
                return Fail("BlindDrillToolCorridorAxialNoFloor: the drill point would reach or cross a free surface.", BlindDrillToolCorridorClassification.DisconnectedHostCorridor);
            foreach (var slab in axialSlabs)
                if (slab.UpperRegionSet is not null)
                {
                    // Walls that lean move past the tool on its way down. The square round the disk has to clear all they sweep.
                    var (from, to) = (Math.Max(slab.From, clearanceBottom), Math.Min(slab.To, local.Z));
                    if (slab.MaterialRegions.Count != 1)
                        return Fail("BlindDrillToolCorridorAxialVaryingSection: the drilled height has separate islands with leaning walls.", BlindDrillToolCorridorClassification.Unsupported);
                    var proof = QueryRectangle(slab, from, to, local.X - radius, local.X + radius, local.Y - radius, local.Y + radius, xAxis: true);
                    if (proof.Classification != SectionRectangleCorridorClassification.FullyContained)
                        return Fail($"BlindDrillToolCorridorAxialInterference: a leaning wall comes within the drill between {from:0.###} and {to:0.###} ({proof.Detail}).",
                            BlindDrillToolCorridorClassification.FullRadiusTipClearanceFailed);
                }
                else if (!slab.MaterialRegions.Any(region => PrismaticSectionStackHoleTraversal.CheckDisk(
                    region, (local.X, local.Y), radius, slab.From, slab.To).Classification == SectionStackFootprintClassification.InsideMaterial))
                    return Fail($"BlindDrillToolCorridorAxialInterference: interval=[{slab.From:R},{slab.To:R}].", BlindDrillToolCorridorClassification.FullRadiusTipClearanceFailed);
            return new(feature.FeatureId, stack.Feature.Name, placement.ConstructionPlaneId, [mouth.X, mouth.Y, mouth.Z],
                [axis.X, axis.Y, axis.Z], radius, shaft, tip, total, point.PointAngleDegrees, [], [],
                BlindDrillClearancePolicy.FullRadiusThroughTotalDepth, null, BlindDrillToolCorridorClassification.CorridorProven, [],
                ["PrismaticSectionStackConstruction", "AxialDiskClearance", "FullRadiusThroughTotalDepth"]);
        }
        var radialZMin = mouth.Z - radius; var radialZMax = mouth.Z + radius;
        if (DraftedSectionStack.HasVaryingSections(stack.Feature) &&
            (!stack.Feature.Placement.TryResolveConstructionPlane(out var frame, out _) || frame is null
             || frame.Origin != default || frame.AxisX != ConstructionPlane.WorldXY.AxisX || frame.AxisY != ConstructionPlane.WorldXY.AxisY
             || stack.PlanarWorkspaceScale != 1d))
            return Fail("BlindDrillToolCorridorVaryingFrameUnsupported: varying side-drilled stacks must use the world XY frame.", BlindDrillToolCorridorClassification.Unsupported);
        if (stack.Feature.Roof is { BandBase: { } bandBase } roofAtSide && radialZMax >= bandBase - Tol && radialZMin <= roofAtSide.Top + Tol)
            return Fail("BlindDrillToolCorridorTransverseRoofUnsupported: the side drill overlaps the crown interval.", BlindDrillToolCorridorClassification.Unsupported);
        var slabs = stack.Slabs.Where(s => s.To > radialZMin + Tol && s.From < radialZMax - Tol).OrderBy(s => s.From).ToArray();
        if (!Covers(slabs, radialZMin, radialZMax)) return Fail("DisconnectedHostCorridor: host material slabs do not cover the tool Z support.", BlindDrillToolCorridorClassification.DisconnectedHostCorridor);

        var positive = axis.X > 0d || axis.Y > 0d; var xAxis = Math.Abs(axis.X) > .5d;
        var axialMouth = xAxis ? mouth.X : mouth.Y; var crossCenter = xAxis ? mouth.Y : mouth.X;
        var shaftEnd = axialMouth + (positive ? shaft : -shaft); var tipEnd = axialMouth + (positive ? total : -total);
        var clearanceProofs = new List<SectionRectangleCorridorProof>();
        foreach (var slab in slabs)
        {
            var z0 = Math.Max(slab.From, radialZMin); var z1 = Math.Min(slab.To, radialZMax);
            var maxChord = Chord(radius, Math.Abs(NearestTo(mouth.Z, z0, z1) - mouth.Z));
            // Exclude only the declared mouth boundary from the interior query;
            // closure supplies the exact circular Mouth support separately in a
            // host-integrated plan. No alternative mouth is searched for here.
            var insideMouth = axialMouth + (positive ? EntryInset : -EntryInset);
            clearanceProofs.Add(QueryRectangle(slab, z0, z1, insideMouth, tipEnd,
                crossCenter - maxChord, crossCenter + maxChord, xAxis));
        }

        var classification = Classify(clearanceProofs, diagnostics);
        double? remaining = null;
        // The physical RemainingWall is direction-specific distance beyond the
        // tip and needs host-boundary correspondence. This proof does not invent
        // it from a slab or an arbitrary nearest boundary.
        if (classification == BlindDrillToolCorridorClassification.CorridorProven)
            diagnostics.Add("RemainingWallRequiresHostBoundaryCorrespondence: corridor is proven but no final host boundary distance was inferred.");
        return new(feature.FeatureId, feature.TargetBodyId ?? stack.Feature.Name, placement.ConstructionPlaneId,
            [mouth.X, mouth.Y, mouth.Z], [axis.X, axis.Y, axis.Z], radius, shaft, tip, total, point.PointAngleDegrees,
            clearanceProofs, [], BlindDrillClearancePolicy.FullRadiusThroughTotalDepth, remaining, classification, diagnostics,
            ["PrismaticSectionStackConstruction", "ProfileArrangement2D", "TransverseYZorXZChord", "FullRadiusThroughTotalDepth", "NoConeEnvelopeAcceptance", "NoTessellation"]);

        BlindDrillToolCorridorEvidence Fail(string diagnostic, BlindDrillToolCorridorClassification kind)
        {
            diagnostics.Add(diagnostic);
            return new(feature.FeatureId, feature.TargetBodyId ?? stack.Feature.Name, placement.ConstructionPlaneId,
                [mouth.X, mouth.Y, mouth.Z], [axis.X, axis.Y, axis.Z], feature.Shaft.Radius, 0d, 0d, 0d,
                feature.Termination is AirHoleTermination.DrillPoint p ? p.PointAngleDegrees : 0d, [], [], BlindDrillClearancePolicy.FullRadiusThroughTotalDepth, null, kind, diagnostics,
                ["PrismaticSectionStackConstruction", "NoBoxIntervalFallback"]);
        }
    }

    private static BlindDrillToolCorridorClassification Classify(IReadOnlyList<SectionRectangleCorridorProof> proofs, List<string> diagnostics)
    {
        var failure = proofs.FirstOrDefault(x => x.Classification != SectionRectangleCorridorClassification.FullyContained);
        if (failure is null) return BlindDrillToolCorridorClassification.CorridorProven;
        diagnostics.Add($"ToolCorridorFailure: part={failure.ToolPart}; z=[{failure.ZFrom:R},{failure.ZTo:R}]; axial=[{failure.AxisFrom:R},{failure.AxisTo:R}]; cross=[{failure.CrossFrom:R},{failure.CrossTo:R}]; detail={failure.Detail}.");
        return failure.Classification switch
        {
            SectionRectangleCorridorClassification.IntersectsInnerVoid => BlindDrillToolCorridorClassification.InnerVoidIntersection,
            SectionRectangleCorridorClassification.CrossesOuterBoundary => BlindDrillToolCorridorClassification.FullRadiusTipClearanceFailed,
            SectionRectangleCorridorClassification.Tangential => BlindDrillToolCorridorClassification.TangentialAmbiguity,
            _ => BlindDrillToolCorridorClassification.Unsupported
        };
    }

    private static SectionRectangleCorridorProof QueryRectangle(PrismaticSectionSlab slab, double z0, double z1, double a, double b, double c, double d, bool xAxis)
    {
        var xmin = xAxis ? Math.Min(a, b) : Math.Min(c, d); var xmax = xAxis ? Math.Max(a, b) : Math.Max(c, d);
        var ymin = xAxis ? Math.Min(c, d) : Math.Min(a, b); var ymax = xAxis ? Math.Max(c, d) : Math.Max(a, b);
        var region = slab.Region;
        if (slab.UpperRegionSet is { } upper)
        {
            var atStart = (z0 - slab.From) / (slab.To - slab.From);
            var atEnd = (z1 - slab.From) / (slab.To - slab.From);
            if (VaryingSection(region.Outer, upper[0].Outer, out var outerAtStart) is { } outerFailure) return outerFailure;
            var holes = new List<ResolvedProfile2D>(region.Holes.Count);
            foreach (var (lowerHole, upperHole) in region.Holes.Zip(upper[0].Holes))
            {
                if (VaryingSection(lowerHole, upperHole, out var holeAtStart) is { } holeFailure) return holeFailure;
                holes.Add(holeAtStart!);
            }
            region = region with { Outer = outerAtStart!, Holes = holes };

            SectionRectangleCorridorProof? VaryingSection(ResolvedProfile2D lower, ResolvedProfile2D higher, out ResolvedProfile2D? section)
            {
                section = null;
                var segments = new List<ResolvedProfileSegment2D>();
                foreach (var (below, above) in lower.Loops[0].Segments.Zip(higher.Loops[0].Segments))
                {
                    if (below.Geometry == above.Geometry && below.Geometry is LineArcLineSegment2D or LineArcCircularArc2D)
                    { segments.Add(below); continue; }
                    if (below.Geometry is not LineArcLineSegment2D l || above.Geometry is not LineArcLineSegment2D u)
                        return Proof(SectionRectangleCorridorClassification.UnsupportedBoundary, "varying-curved-wall");

                    var lowStart = Interpolate(l.Start, u.Start, atStart);
                    var lowEnd = Interpolate(l.End, u.End, atStart);
                    var highStart = Interpolate(l.Start, u.Start, atEnd);
                    var highEnd = Interpolate(l.End, u.End, atEnd);
                    // The whole planar wall over the tool's Z interval projects inside this box.
                    // If it clears the corridor, containment at z0 holds throughout the interval.
                    var ends = new[] { lowStart, lowEnd, highStart, highEnd };
                    if (ends.Min(p => p.X) <= xmax + Tol && ends.Max(p => p.X) >= xmin - Tol
                        && ends.Min(p => p.Y) <= ymax + Tol && ends.Max(p => p.Y) >= ymin - Tol && !PassesBeside(ends))
                        return Proof(SectionRectangleCorridorClassification.Ambiguous, "moving-wall-bounds-overlap-corridor");
                    segments.Add(below with { Geometry = new LineArcLineSegment2D(lowStart, lowEnd) });
                }
                section = lower with { Loops = [lower.Loops[0] with { Segments = segments }] };
                return null;
            }
        }
        var corners = new[] { (xmin, ymin), (xmax, ymin), (xmax, ymax), (xmin, ymax) };
        var outer = corners.Select(p => ProfileArrangementBuilder.PointInProfile(region.Outer, p)).ToArray();
        if (outer.Any(x => x == ArrangementPointLocation.OnBoundary)) return Proof(SectionRectangleCorridorClassification.Tangential, "outer-corner-on-boundary");
        if (outer.Any(x => x != ArrangementPointLocation.Inside)) return Proof(SectionRectangleCorridorClassification.CrossesOuterBoundary, "outer-corner-outside");
        foreach (var hole in region.Holes)
        {
            var locations = corners.Select(p => ProfileArrangementBuilder.PointInProfile(hole, p)).ToArray();
            if (locations.Any(x => x is ArrangementPointLocation.Inside or ArrangementPointLocation.OnBoundary)) return Proof(SectionRectangleCorridorClassification.IntersectsInnerVoid, "corner-in-inner-void");
        }
        foreach (var curve in Curves(region.Outer)) if (IntersectsOrLiesInside(curve, xmin, xmax, ymin, ymax, out var tangent)) return Proof(tangent ? SectionRectangleCorridorClassification.Tangential : SectionRectangleCorridorClassification.CrossesOuterBoundary, "outer-boundary-intersects-corridor");
        foreach (var hole in region.Holes)
            foreach (var curve in Curves(hole)) if (IntersectsOrLiesInside(curve, xmin, xmax, ymin, ymax, out var tangent)) return Proof(tangent ? SectionRectangleCorridorClassification.Tangential : SectionRectangleCorridorClassification.IntersectsInnerVoid, "inner-void-intersects-corridor");
        return Proof(SectionRectangleCorridorClassification.FullyContained, slab.UpperRegionSet is null
            ? "exact-line-arc-boundary-clear" : "section-and-moving-wall-bounds-clear");

        SectionRectangleCorridorProof Proof(SectionRectangleCorridorClassification classification, string detail) =>
            new(z0, z1, a, b, c, d, "FullRadiusClearance", classification, region.Provenance, detail);

        // A slanted wall's box reaches far past the wall. Across its own direction it sweeps a strip.
        bool PassesBeside((double X, double Y)[] wall)
        {
            var (nx, ny) = (wall[1].Y - wall[0].Y, wall[0].X - wall[1].X); var length = Math.Sqrt(nx * nx + ny * ny);
            if (length <= Tol) return false;
            double Across((double X, double Y) p) => (p.X * nx + p.Y * ny) / length;
            var tool = new[] { (X: xmin, Y: ymin), (xmax, ymin), (xmax, ymax), (xmin, ymax) }.Select(Across).ToArray(); var swept = wall.Select(Across).ToArray();
            return tool.Min() > swept.Max() + Tol || tool.Max() < swept.Min() - Tol;
        }

        static (double X, double Y) Interpolate((double X, double Y) lower, (double X, double Y) upper, double t) =>
            (double.Lerp(lower.X, upper.X, t), double.Lerp(lower.Y, upper.Y, t));
    }

    private static IEnumerable<LineArcProfileCurve2D> Curves(ResolvedProfile2D profile) => profile.Loops.Single().Segments.Select(x => x.Geometry);
    private static bool IntersectsOrLiesInside(LineArcProfileCurve2D curve, double xmin, double xmax, double ymin, double ymax, out bool tangent)
    {
        tangent = false;
        foreach (var p in Candidates(curve)) if (p.X > xmin + Tol && p.X < xmax - Tol && p.Y > ymin + Tol && p.Y < ymax - Tol) return true;
        foreach (var edge in new[] { ((xmin, ymin), (xmax, ymin)), ((xmax, ymin), (xmax, ymax)), ((xmax, ymax), (xmin, ymax)), ((xmin, ymax), (xmin, ymin)) })
            if (Intersects(curve, edge.Item1, edge.Item2, out var isTangent)) { tangent |= isTangent; return true; }
        return false;
    }

    private static IEnumerable<(double X, double Y)> Candidates(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => [line.Start, line.End],
        LineArcCircularArc2D arc => new[] { arc.StartAngleRadians, arc.StartAngleRadians + arc.SweepAngleRadians, 0d, Math.PI / 2d, Math.PI, 3d * Math.PI / 2d }
            .Where(angle => OnArc(arc, angle)).Select(angle => (arc.Center.X + arc.Radius * Math.Cos(angle), arc.Center.Y + arc.Radius * Math.Sin(angle))),
        _ => []
    };

    private static bool Intersects(LineArcProfileCurve2D curve, (double X, double Y) a, (double X, double Y) b, out bool tangent)
    {
        tangent = false;
        if (curve is LineArcLineSegment2D line)
        {
            var r = (X: line.End.X - line.Start.X, Y: line.End.Y - line.Start.Y); var s = (X: b.X - a.X, Y: b.Y - a.Y); var cross = Cross(r, s);
            if (Math.Abs(cross) <= Tol) { tangent = Math.Abs(Cross((a.X - line.Start.X, a.Y - line.Start.Y), r)) <= Tol; return tangent; }
            var t = Cross((a.X - line.Start.X, a.Y - line.Start.Y), s) / cross; var u = Cross((a.X - line.Start.X, a.Y - line.Start.Y), r) / cross;
            return t >= -Tol && t <= 1d + Tol && u >= -Tol && u <= 1d + Tol;
        }
        if (curve is not LineArcCircularArc2D arc) return false;
        var dx = b.X - a.X; var dy = b.Y - a.Y; var fx = a.X - arc.Center.X; var fy = a.Y - arc.Center.Y;
        var aa = dx * dx + dy * dy; var bb = 2d * (fx * dx + fy * dy); var cc = fx * fx + fy * fy - arc.Radius * arc.Radius; var discriminant = bb * bb - 4d * aa * cc;
        if (discriminant < -Tol) return false; tangent = Math.Abs(discriminant) <= Tol; var root = Math.Sqrt(Math.Max(0d, discriminant));
        foreach (var t in root <= Tol ? new[] { -bb / (2d * aa) } : new[] { (-bb - root) / (2d * aa), (-bb + root) / (2d * aa) })
            if (t >= -Tol && t <= 1d + Tol && OnArc(arc, Math.Atan2(a.Y + t * dy - arc.Center.Y, a.X + t * dx - arc.Center.X))) return true;
        return false;
    }

    private static bool OnArc(LineArcCircularArc2D arc, double angle)
    {
        var delta = angle - arc.StartAngleRadians;
        if (arc.SweepAngleRadians >= 0d) while (delta < 0d) delta += 2d * Math.PI; else while (delta > 0d) delta -= 2d * Math.PI;
        var t = delta / arc.SweepAngleRadians; return t >= -Tol && t <= 1d + Tol;
    }
    private static bool Covers(IReadOnlyList<PrismaticSectionSlab> slabs, double from, double to)
    {
        var current = from; foreach (var slab in slabs) { if (slab.From > current + Tol) return false; current = Math.Max(current, slab.To); } return current >= to - Tol;
    }
    private static bool SignedTransverse(Aetheris.Kernel.Core.Math.Vector3D axis, AirConstructionPlaneHolePlacement placement)
    {
        var values = new[] { Math.Abs(axis.X), Math.Abs(axis.Y), Math.Abs(axis.Z) };
        return values.Count(x => Math.Abs(x - 1d) <= Tol) == 1 && values.Count(x => x <= Tol) == 2 && Math.Abs(axis.Z) <= Tol;
    }
    private static double NearestTo(double value, double low, double high) => Math.Clamp(value, low, high);
    private static double Chord(double radius, double zDistance) => Math.Sqrt(Math.Max(0d, radius * radius - zDistance * zDistance));
    private static double Cross((double X, double Y) a, (double X, double Y) b) => a.X * b.Y - a.Y * b.X;
}
