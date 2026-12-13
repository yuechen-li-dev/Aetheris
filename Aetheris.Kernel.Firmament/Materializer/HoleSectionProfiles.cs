namespace Aetheris.Kernel.Firmament.Materializer;

internal sealed class HoleSectionProfiles(string source, string kind)
{
    public static IReadOnlyList<LineArcProfileCurve2D> Rectangle(double halfW, double halfD) =>
    [
        new LineArcLineSegment2D((-halfW, -halfD), (halfW, -halfD)),
        new LineArcLineSegment2D((halfW, -halfD), (halfW, halfD)),
        new LineArcLineSegment2D((halfW, halfD), (-halfW, halfD)),
        new LineArcLineSegment2D((-halfW, halfD), (-halfW, -halfD)),
    ];

    public ResolvedProfile2D Profile(string name, string segmentPrefix, params LineArcProfileCurve2D[] curves) => Profile(name, segmentPrefix, (IReadOnlyList<LineArcProfileCurve2D>)curves);

    public ResolvedProfile2D Profile(string name, string segmentPrefix, IReadOnlyList<LineArcProfileCurve2D> curves)
    {
        string[] sides = ["Bottom", "Right", "Top", "Left"];
        var segments = curves.Select((curve, index) =>
        {
            var segmentName = curves.Count == 4 ? sides[index] : segmentPrefix;
            return new ResolvedProfileSegment2D(segmentName, curve,
                new ProfileSegmentProvenance($"profile:{name}.Outer.{segmentName}", $"{source}:{name}", source, kind, "XY"));
        }).ToArray();
        return new ResolvedProfile2D(name, "XY", [new ResolvedProfileLoop2D("Outer", true, segments)]);
    }
}
