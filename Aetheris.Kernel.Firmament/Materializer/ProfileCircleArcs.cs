namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>A whole-circle outer loop as four exact quarter arcs, the form the Compose arrangement already uses. The rim
/// planners measure and inset a loop span by span, which one closed circle does not give them.</summary>
internal static class ProfileCircleArcs
{
    internal static (ResolvedProfile2D Profile, ProfileBoundaryChamferTarget Target) Split(ResolvedProfile2D profile, ProfileBoundaryChamferTarget target)
    {
        if (target.ChainKind != ProfileBoundaryChamferChainKind.ClosedLoop
            || profile.Loops.SingleOrDefault(loop => loop.Name == target.LoopId) is not { IsOuter: true, Segments: [{ Geometry: LineArcFullCircle2D circle } whole] } loop)
            return (profile, target);
        var arcs = Enumerable.Range(0, 4).Select(i => new ResolvedProfileSegment2D($"{whole.Name}_quarter{i}",
            new LineArcCircularArc2D(circle.Center, circle.Radius, i * Math.PI / 2d, Math.PI / 2d),
            whole.Provenance with { StableId = $"{whole.Provenance.StableId}.quarter{i}" })).ToArray();
        return (profile with { Loops = profile.Loops.Select(l => ReferenceEquals(l, loop) ? l with { Segments = arcs } : l).ToArray() },
            target with { SegmentIds = arcs.Select(arc => arc.Name).ToArray() });
    }
}
