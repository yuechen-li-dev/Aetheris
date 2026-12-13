using Aetheris.Kernel.Core.Brep.Queries;

namespace Aetheris.Kernel.Firmament.Drawing;

public static partial class FirmamentDrawingCompiler
{
    private static string EntryName(int axis, bool high) => axis == 0
        ? high ? "RIGHT" : "LEFT"
        : high ? "TOP" : "BOTTOM";

    private static List<(string Id, string Text, string Provenance)> SpecificationLines(
        IReadOnlyList<HoleGroup> groups, IReadOnlyList<DrawingDefinedHoleIr> holes)
    {
        var result = new List<(string, string, string)>();
        foreach (var group in groups)
        {
            var members = holes.Where(h => h.Group == group.Identity).ToArray();
            var source = string.Join("; ", members.SelectMany(h => h.SourceReferences));
            var limits = group.Plus is { } plus && group.Minus is { } minus
                ? $" +{Number(plus)}/-{Number(minus)}" : " (TOL UNSPECIFIED)";
            var section = group.Section;
            var end = members[0].Extent == "THRU" ? "THRU" : $"DEPTH {Number(section!.Depth)}";
            result.Add(("group:" + group.Identity, $"{group.Identity}: {members.Length}X Ø{Number(group.Diameter)}{limits} {end}", source));
            if (section is null) continue;
            var detail = section.Kind switch
            {
                "Counterbore" => $"C'BORE Ø{Number(section.MouthDiameter)} DEPTH {Number(section.RecessDepth)}",
                "Countersink" => $"C'SINK Ø{Number(section.MouthDiameter)} × {Number(section.IncludedAngle!.Value)}°",
                "Drill" => $"FULL DIA, {Number(section.IncludedAngle!.Value)}° POINT",
                "FlatBlind" => "FLAT BOTTOM",
                _ => throw new InvalidOperationException("drawing-definition-incomplete: Unknown hole section.")
            };
            result.Add(("section:" + group.Identity, $"    {detail} FROM {EntryName(group.Axis, section.FromHigh)}", source));
        }
        return result;
    }

    private static List<DrawingProjectedPrimitiveIr> StockOutline(DrawingViewIr view, RectangularPlateDefinition plate)
    {
        var ids = plate.StockEdges.Select(e => $"edge:{e.Value}").ToHashSet();
        return view.Primitives.Where(p => p.SourceEdgeIdentity is { } id && ids.Contains(id)).ToList();
    }

    // In front elevation both drilling axes lie in the sheet plane. Show the two
    // generators of each section, excluding the cylinder's nonphysical parameter seam.
    private static DrawingViewIr FrontSections(DrawingViewIr front, RectangularPlateDefinition plate, string name)
    {
        var primitives = StockOutline(front, plate);
        var seen = new HashSet<(DrawingPoint2, DrawingPoint2)>();
        foreach (var hole in plate.Holes)
        {
            var side = hole.Axis == 0;
            var section = hole.Section;
            var z = side ? plate.Origin.X : plate.Origin.Z;
            var thickness = side ? plate.Angle!.UprightThickness : plate.Angle?.FootThickness ?? plate.Thickness;
            var high = section?.FromHigh ?? true;
            var r = hole.Diameter / 2;
            var outer = hole.EnvelopeDiameter / 2;
            var recess = section?.RecessDepth ?? 0;
            var end = section?.Depth ?? thickness;
            DrawingPoint2 At(double depth, double radial)
            {
                var axial = z + (high ? thickness - depth : depth);
                return new(front.Camera!.OriginX + front.Scale * (side ? axial : hole.X + radial),
                    front.Camera.OriginY - front.Scale * (side ? hole.Y + radial : axial));
            }
            void Segment(DrawingPoint2 a, DrawingPoint2 b)
            {
                if (!seen.Add((a, b))) return;
                primitives.Add(new($"section:{hole.Wall.Value}:{seen.Count}", DrawingPrimitiveKind.Hidden, [a, b], name, 0));
            }
            foreach (var sign in new[] { -1, 1 })
            {
                Segment(At(recess, sign * r), At(end, sign * r));
                if (section?.Kind == "Counterbore")
                {
                    Segment(At(0, sign * outer), At(recess, sign * outer));
                    Segment(At(recess, sign * outer), At(recess, sign * r));
                }
                if (section?.Kind == "Countersink") Segment(At(0, sign * outer), At(recess, sign * r));
                if (section?.Kind == "Drill") Segment(At(end, sign * r), At(end + section.PointDepth, 0));
            }
            if (section?.Kind == "FlatBlind") Segment(At(end, -r), At(end, r));
        }
        return front with { Primitives = primitives };
    }

    private static DrawingViewIr HoleView(DrawingViewIr view, RectangularPlateDefinition plate, string name,
        IReadOnlyList<DrawingDefinedHoleIr> all, List<DrawingAnnotationIr> annotations)
    {
        var primitives = StockOutline(view, plate);
        var holes = all.Where(h => h.View == view.Identity).ToArray();
        DrawingPoint2 Center(DrawingDefinedHoleIr h) => new(view.GeometryBounds.X + h.X * view.Scale, view.GeometryBounds.Bottom - h.Y * view.Scale);
        foreach (var hole in holes)
        {
            var point = Center(hole);
            var r = (hole.MouthDiameter ?? hole.Diameter) * view.Scale / 2;
            void Rim(string id, double radius, bool hidden)
            {
                var points = Enumerable.Range(0, 97).Select(i => new DrawingPoint2(
                    point.X + radius * Math.Cos(i * Math.PI / 48), point.Y + radius * Math.Sin(i * Math.PI / 48))).ToArray();
                primitives.Add(new($"rim:{hole.Identity}:{id}", hidden ? DrawingPrimitiveKind.Hidden : DrawingPrimitiveKind.Visible, points, name, 0));
            }
            var reverse = hole.EntryFace is "BOTTOM" or "LEFT";
            Rim("shaft", hole.Diameter * view.Scale / 2, reverse && hole.Extent == "BLIND");
            if (hole.MouthDiameter > hole.Diameter) Rim("mouth", r, reverse);
            primitives.Add(new($"center:{hole.Identity}:x", DrawingPrimitiveKind.CenterMark, [new(point.X - r - 1, point.Y), new(point.X + r + 1, point.Y)], name, 0));
            primitives.Add(new($"center:{hole.Identity}:y", DrawingPrimitiveKind.CenterMark, [new(point.X, point.Y - r - 1), new(point.X, point.Y + r + 1)], name, 0));
        }
        view = view with { Primitives = primitives };
        foreach (var hole in holes)
        {
            var point = Center(hole);
            var r = (hole.MouthDiameter ?? hole.Diameter) * view.Scale / 2;
            var provenance = $"Coordinate schedule: {hole.X:R}, {hole.Y:R}; {string.Join("; ", hole.SourceReferences)}";
            AddAxisTag(view, annotations, hole.Identity, point, r, provenance);
        }
        return view;
    }

    private static bool AddAxisTag(DrawingViewIr view, List<DrawingAnnotationIr> annotations, string identity,
        DrawingPoint2 point, double r, string provenance)
    {
        // A hole's tag sits at one of its four diagonals: the first clear of the part's edges, its own and other
        // holes' center marks and the tags already placed, so a hole near an edge or a neighbour still gets one.
        var width = DrawingInterFont.Load().MeasureMillimetres(identity, 3.2) + 3;
        DrawingPoint2[] spots = [new(point.X + r + 1.5, point.Y - r - 5), new(point.X + r + 1.5, point.Y + r - 1),
            new(point.X - r - 1.5 - width, point.Y - r - 5), new(point.X - r - 1.5 - width, point.Y + r - 1),
            new(point.X - width / 2, point.Y - r - 8), new(point.X - width / 2, point.Y + r + 2)];
        // A counterbore lip or a concentric boss may occupy the first ring of spots.
        // Search outwards in paper space, retaining the nearest collision-free tag.
        var tag = Enumerable.Range(0, 4).SelectMany(step => spots.Select(at => new DrawingPoint2(
                at.X + Math.Sign(at.X + width / 2 - point.X) * step * 2,
                at.Y + Math.Sign(at.Y + 3 - point.Y) * step * 2)))
            .Select(at => DefinedLabel(identity, view.Identity, identity, at, [], point, provenance))
            .FirstOrDefault(label => DrawingAnnotationLayout.Contains(view.Viewport, label.SelectedCandidate.Body)
                && !DrawingAnnotationLayout.CollidesModel(label.SelectedCandidate.Body, view)
                && !annotations.Any(a => DrawingAnnotationLayout.Pad(a.SelectedCandidate.Body).Intersects(label.SelectedCandidate.Body)));
        // Retain the failed candidate for the final layout audit unless the caller can replan the view.
        annotations.Add(tag ?? DefinedLabel(identity, view.Identity, identity, spots[0], [], point, provenance));
        return tag is not null;
    }
}
