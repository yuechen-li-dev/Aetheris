using Aetheris.Kernel.Core.Numerics;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>Convert overlapping coaxial tools into disjoint intervals of the final bore.</summary>
public static class ProfileStackExtrudePlanAdapter
{
    public static bool TryFromHoleRecoveryPlan(HoleRecoveryPlan plan, out ProfileStackExtrudeSpec? spec, out IReadOnlyList<string> diagnostics)
    {
        spec = null;
        var messages = new List<string>();
        diagnostics = messages;
        bool Reject(string issue)
        {
            messages.Add($"profile-stack rejected: {plan.HoleKind}: {issue}");
            return false;
        }

        var tol = ToleranceContext.Default.Linear;
        var spans = plan.ProfileStack;
        var expected = (plan.HoleKind, plan.DepthKind) switch
        {
            (HoleKind.Through, HoleDepthKind.Through) or (HoleKind.Blind, HoleDepthKind.Blind) => 1,
            (HoleKind.Counterbore or HoleKind.Countersink or HoleKind.ChamferedEntry,
                HoleDepthKind.ThroughWithEntryRelief or HoleDepthKind.BlindWithEntryRelief) => 2,
            (HoleKind.Stepped, HoleDepthKind.ThroughWithEntryRelief) => 3,
            _ => 0
        };
        if (plan.HostKind != HoleHostKind.RectangularBox || plan.Axis != HoleAxisKind.Z ||
            expected == 0 || spans.Count != expected)
            return Reject("expected a rectangular host, Z axis and matching segment count and depth kind.");
        if (!HoleProfileSegmentPlacementValidator.TryValidate(plan, out var issues))
            return Reject(string.Join(", ", issues));

        if (!double.IsFinite(plan.ToolTranslation.Z) || !double.IsFinite(plan.HostTranslation.Z) ||
            !double.IsFinite(plan.ThroughLength) || plan.ThroughLength <= tol)
            return Reject("invalid axial placement or tool length.");

        var low = plan.HostTranslation.Z - plan.HostSizeZ / 2;
        var high = plan.HostTranslation.Z + plan.HostSizeZ / 2;
        var shaft = spans[^1];
        var through = plan.DepthKind is HoleDepthKind.Through or HoleDepthKind.ThroughWithEntryRelief;
        if (shaft.IsThrough != through || shaft.SegmentKind != HoleProfileSegmentKind.Cylindrical)
            return Reject("the last segment must be the matching cylindrical shaft.");
        var entry = spans[0].AnchorSide;
        var top = entry == HoleTierAnchorSide.Top;
        var conical = plan.HoleKind is HoleKind.Countersink or HoleKind.ChamferedEntry;
        var layers = new List<ProfileStackLayer>();
        var cursor = top ? high : low;

        // Segments are ordered from the widest mouth to the shaft. Each new
        // tier starts at the preceding floor, even when the tool spans overlap.
        for (var i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            if (!(double.IsFinite(s.ZMin) && double.IsFinite(s.ZMax) &&
                  double.IsFinite(s.RadiusStart) && double.IsFinite(s.RadiusEnd) &&
                  s.RadiusStart > tol && s.RadiusEnd > tol))
                return Reject($"segment {i} requires finite coordinates and positive radii.");
            if (s.IsThrough && i != spans.Count - 1)
                return Reject("only the last segment may be through.");
            var cone = conical && i == 0;
            if (cone)
            {
                if (s.SegmentKind != HoleProfileSegmentKind.Conical ||
                    Math.Abs(s.RadiusEnd - shaft.RadiusStart) > tol)
                    return Reject("the conical entry must meet the shaft radius.");
            }
            else if (s.SegmentKind != HoleProfileSegmentKind.Cylindrical || Math.Abs(s.RadiusStart - s.RadiusEnd) > tol)
                return Reject($"segment {i} must be cylindrical.");
            if (i > 0 && !(spans[i - 1].RadiusStart > s.RadiusStart + tol))
                return Reject("radii must decrease from the entry to the shaft.");

            if (!s.IsThrough && (s.AnchorSide != entry || !double.IsFinite(s.DepthFromAnchor) ||
                Math.Abs((top ? s.ZMax - high : s.ZMin - low)) > tol ||
                Math.Abs(s.DepthFromAnchor - (s.ZMax - s.ZMin)) > tol ||
                s.ZMin < low - tol || s.ZMax > high + tol ||
                (top ? s.ZMin <= low + tol : s.ZMax >= high - tol)))
                return Reject($"segment {i} must start at the same entry face and stop inside the stock.");

            var stop = s.IsThrough ? (top ? low : high) : (top ? s.ZMin : s.ZMax);
            var (from, to) = top ? (stop, cursor) : (cursor, stop);
            if (!(to - from > tol)) return Reject($"segment {i} leaves no positive axial interval.");
            var role = cone ? "cone" : i == spans.Count - 1 ? "shaft" : $"tier-{i}";
            layers.Add(new(from, to, top ? s.RadiusEnd : s.RadiusStart, role, [],
                cone ? (top ? s.RadiusStart : s.RadiusEnd) : null));
            cursor = stop;
        }

        if (!through)
            layers.Add(top ? new(low, cursor, null, "solid", []) : new(cursor, high, null, "solid", []));
        layers.Sort((a, b) => a.ZMin.CompareTo(b.ZMin));
        messages.Add($"profile-stack: {plan.HoleKind}, entry={entry}, layers={layers.Count}.");
        spec = new(plan.HostSizeX, plan.HostSizeY, low, high, layers, [],
            plan.ToolTranslation.X - plan.HostTranslation.X, plan.ToolTranslation.Y - plan.HostTranslation.Y);
        return true;
    }
}
