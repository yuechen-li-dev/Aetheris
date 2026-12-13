using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Drawing;

public static partial class FirmamentDrawingCompiler
{
    private sealed record BasicFrame(string Primary, string X, string Y, double X0, double Y0);
    private sealed record BasicAxis(BasicFrame Frame, string Id, string Control, double X, double Y, double Diameter);

    // Derive theoretically exact axis locations only for a fully bound orthogonal datum system.
    // Distances come from the final analytic surfaces. The mesh is only for drawing the background.
    private static List<BasicAxis> PlanBasicLocations(BrepBody body, IReadOnlyList<Step242SemanticPmiInspectionItem> items,
        IReadOnlyDictionary<int, FaceId> faceMap, IReadOnlyDictionary<int, string> controls)
    {
        var result = new List<BasicAxis>();
        foreach (var position in items.Where(i => controls.ContainsKey(i.EntityId)))
        {
            if (position.DatumReferences is not [var primary, var second, var third]
                || position.DatumReferenceFrames.Any(f => f.Labels.Count != 1 || f.Modifiers.Count != 0 || !f.PresentationSupported)
                || Plane(primary) is not (2, _) || Plane(second) is not { } b || Plane(third) is not { } c
                || (b.Axis, c.Axis) is not ((0, 1) or (1, 0))) continue;

            var frame = b.Axis == 0 ? new BasicFrame(primary, second, third, b.Offset, c.Offset)
                : new BasicFrame(primary, third, second, c.Offset, b.Offset);
            var axes = new HashSet<(double X, double Y, double Diameter)>();
            foreach (var entity in position.GeometricFaceEntityIds)
            {
                if (!faceMap.TryGetValue(entity, out var id) || body.GetFaceSurface(id).Cylinder is not { } cylinder
                    || Math.Abs(cylinder.Axis.ToVector().X) > 1e-10 || Math.Abs(cylinder.Axis.ToVector().Y) > 1e-10)
                {
                    axes.Clear();
                    break;
                }
                // A through bore can have several axial wall patches. Never turn these into a pattern.
                axes.Add((cylinder.Origin.X, cylinder.Origin.Y, 2 * cylinder.Radius));
            }
            if (axes.Count == 0 || (position.Quantity is { } count && axes.Count != count)
                || axes.DistinctBy(a => (a.X, a.Y)).Count() != axes.Count) continue;
            foreach (var a in axes.OrderBy(a => a.Y).ThenBy(a => a.X))
                result.Add(new(frame, $"H{result.Count + 1}", controls[position.EntityId], a.X, a.Y, a.Diameter));
        }
        return result;

        (int Axis, double Offset)? Plane(string label)
        {
            var matches = items.Where(i => i.Kind == "Datum" && i.Name == label).ToArray();
            if (matches.Length != 1) return null;
            (int Axis, double Offset)? support = null;
            foreach (var entity in matches[0].GeometricFaceEntityIds)
            {
                if (!faceMap.TryGetValue(entity, out var id) || body.GetFaceSurface(id).Plane is not { } plane) return null;
                var n = plane.Normal.ToVector();
                double[] normal = [n.X, n.Y, n.Z];
                double[] origin = [plane.Origin.X, plane.Origin.Y, plane.Origin.Z];
                var axis = Array.FindIndex(normal, v => Math.Abs(v) > 1e-10);
                if (axis < 0 || normal.Count(v => Math.Abs(v) > 1e-10) != 1
                    || support is { } other && (axis != other.Axis || Math.Abs(origin[axis] - other.Offset) > 1e-9)) return null;
                support = (axis, origin[axis]);
            }
            return support;
        }
    }

    private static DrawingPageIr BasicLocationSheet(string name, DrawingMetadataIr metadata, string status,
        int page, DrawingViewIr top, BasicAxis[] axes)
    {
        var frame = axes[0].Frame;
        string[] columns = ["AXIS", "POS ID", "Ø NOM", $"X FROM {frame.X}", $"Y FROM {frame.Y}"];
        var rows = axes.Select(a => (IReadOnlyList<string>)new[] { a.Id, a.Control, Number(a.Diameter),
            Number(a.X - frame.X0), Number(a.Y - frame.Y0) }).ToArray();
        var widths = MinimumColumnWidths(columns, rows);
        var width = Math.Max(116, Math.Ceiling(widths.Sum()));
        if (width > 170) throw new InvalidOperationException("drawing-layout-impossible: Basic coordinates exceed the available table width.");
        var table = new DrawingTableIr("BASIC AXIS LOCATIONS (mm)", columns, rows, name,
            "Signed distances from associated datum planes to analytic axes. POS ID identifies the position control.",
            DrawingTableKind.BasicLocations, new(285 - width, 43, width, 7 * (rows.Length + 1)), new(page, "B5"))
            { ColumnWidths = FitColumns(widths, width) };
        var slot = new DrawingRect(12, 25, 268 - width, 128);
        var tags = new List<DrawingAnnotationIr>();
        DrawingViewIr Arrange(double margin, out bool clear)
        {
            var scaled = AtScale(top, StandardScale(Math.Min((slot.Width - 2 * margin) / top.GeometryBounds.Width,
                (slot.Height - 2 * margin - 2) / top.GeometryBounds.Height) * top.Scale));
            var placed = Translate(scaled, slot.Center.X - scaled.GeometryBounds.Center.X, slot.Center.Y - scaled.GeometryBounds.Center.Y)
                with { Viewport = slot, Location = new(page, "B2") };
            tags.Clear();
            return MarkBasicAxes(placed, name, axes, tags, out clear);
        }

        var view = Arrange(8, out var clear);
        if (!clear)
        {
            // A dense pattern may have no free paper beside its centres. Reserve a balloon ring
            // and move the entire set together so no leader has to cross a local tag.
            view = Arrange(22, out _);
            var anchors = tags.ToDictionary(t => t.SemanticReference, t => t.ProjectedAnchor, StringComparer.Ordinal);
            var requests = tags.Select(t => new DrawingBalloonLayout.Request(t.SemanticReference,
                t.EngineeringDisplay, t.Kind, t.Provenance, false, null)).ToArray();
            var layout = DrawingBalloonLayout.Place(view with { SemanticAnchors = anchors }, requests, [table.Bounds], []);
            if (layout.Diagnostics.Count == 0 && layout.Annotations.Count == axes.Length)
                tags = layout.Annotations.ToList();
        }
        string[] notes = [$"X AND Y ARE BASIC. PRIMARY DATUM {frame.Primary}.",
            $"X POSITIVE RIGHT FROM {frame.X}. Y POSITIVE UP FROM {frame.Y}.",
            "POS ID REFERS TO THE POSITION CONTROL IN THE PMI TABLES.",
            "NOMINAL DIAMETERS IDENTIFY AXES. SEE SIZE CONTROLS FOR LIMITS."];
        var scheme = Zones(297, 210);
        var fields = new Dictionary<string, string> { ["Product"] = name, ["Units"] = "mm", ["Scale"] = DrawingScaleText.Ratio(view.Scale),
            ["View"] = "BASIC LOCATIONS", ["Sheet"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture), ["Status"] = status };
        return new(page, DrawingPageOrientation.Landscape, 297, 210, new(12, 20, 273, 145),
            [view], tags, [table], notes, scheme,
            DrawingTitleBlockLayout.Create(metadata, fields, 297, 210, new(page, "D5")),
            LocateNotes(notes, page, scheme, DrawingTitleBlockLayout.NotesArea(297, 210)));
    }

    private static DrawingViewIr MarkBasicAxes(DrawingViewIr view, string name, IReadOnlyList<BasicAxis> axes, List<DrawingAnnotationIr> tags, out bool clear)
    {
        var camera = view.Camera!;
        var primitives = view.Primitives.ToList();
        var centers = new List<(BasicAxis Axis, DrawingPoint2 Point, double Radius)>();
        foreach (var axis in axes)
        {
            var point = new DrawingPoint2(
                camera.OriginX + view.Scale * (axis.X * camera.Right[0] + axis.Y * camera.Right[1]),
                camera.OriginY - view.Scale * (axis.X * camera.Up[0] + axis.Y * camera.Up[1]));
            var r = axis.Diameter * view.Scale / 2 + 1;
            primitives.Add(new($"center:{axis.Id}:x", DrawingPrimitiveKind.CenterMark, [point with { X = point.X - r }, point with { X = point.X + r }], name, 0));
            primitives.Add(new($"center:{axis.Id}:y", DrawingPrimitiveKind.CenterMark, [point with { Y = point.Y - r }, point with { Y = point.Y + r }], name, 0));
            centers.Add((axis, point, r));
        }
        view = view with { Primitives = primitives };
        clear = true;
        foreach (var (axis, point, r) in centers)
            clear &= AddAxisTag(view, tags, axis.Id, point, r, $"Position {axis.Control}, basic axis {axis.Id}");
        return view;
    }
}
