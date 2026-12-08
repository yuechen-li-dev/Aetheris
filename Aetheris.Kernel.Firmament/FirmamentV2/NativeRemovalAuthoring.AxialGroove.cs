using Aetheris.Kernel.Core.Geometry.Planar;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static partial class NativeRemovalAuthoring
{
    private static string? RestoreAxialGroove(string source, DeclarationSyntax compose, IReadOnlyList<string> targets)
    {
        if (Field(compose, "Axis") is null) return null;
        var faces = compose.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Face").ToArray();
        var start = GrooveStart(faces.Select(f => f.Name?.Text).ToArray(), targets);
        if (start < 0) return null;

        var before = faces[start - 1];
        var after = faces[start + targets.Count];
        var support = FirmamentSyntaxValues.Reference(Field(before, "Trace"));
        if (support is null || support != FirmamentSyntaxValues.Reference(Field(after, "Trace"))
            || Field(before, "To") is not { } originalEnd || Field(after, "To") is not { } restoredEnd) return null;

        // Rejoin the two intervals on the same Concept support before binding the final Compose.
        var restored = faces.Skip(start).Take(targets.Count + 1).Aggregate(source, (text, face) => Mask(text, face.Span));
        var end = source.Substring(restoredEnd.Span.Start, restoredEnd.Span.Length);
        return restored.Remove(originalEnd.Span.Start, originalEnd.Span.Length).Insert(originalEnd.Span.Start, end);

        static ExpressionSyntax? Field(DeclarationSyntax declaration, string name) => declaration.Body?.Statements
            .OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, name))?.Value;
    }

    private static string? ValidateAxialGroove(Request request, BoundaryMeridianPlan starting, BoundaryMeridianPlan? remaining)
    {
        const double tolerance = 1e-7;
        var start = GrooveStart(starting.Spans.Select(span => span.Name).ToArray(), request.Targets);
        if (start < 0 || remaining is null || starting.Frame != remaining.Frame)
            return "The groove must bind to a contiguous axial face trace in the same Compose frame.";
        var before = starting.Spans[start - 1];
        var after = starting.Spans[start + request.Targets.Count];
        if (before.Support != after.Support || before.Geometry is not PlanarLine below || after.Geometry is not PlanarLine above
            || below.End.Y <= below.Start.Y || above.End.Y <= above.Start.Y || above.Start.Y - below.End.Y <= tolerance)
            return "The groove needs an increasing axial interval between two traces of the same cylindrical or conical support.";

        var points = new List<(double X, double Y)>();
        foreach (var span in starting.Spans.Skip(start).Take(request.Targets.Count))
        {
            if (span.Geometry is not PlanarLine line || line.End.Y + tolerance < line.Start.Y)
                return "The groove trace must advance along the stock axis with straight meridian spans.";
            points.Add(line.Start);
            points.Add(line.End);
        }
        var stock = new PlanarLine(below.Start, above.End);
        double Recess((double X, double Y) point) =>
            double.Lerp(stock.Start.X, stock.End.X, (point.Y - stock.Start.Y) / (stock.End.Y - stock.Start.Y)) - point.X;
        if (points.Any(point => Recess(point) < -tolerance) || !points.Any(point => Recess(point) > tolerance))
            return "The selected traces must form a recess inside the continued stock surface.";

        var expected = starting.Spans.Take(start - 1).Append(before with { Geometry = stock })
            .Concat(starting.Spans.Skip(start + request.Targets.Count + 1));
        return expected.SequenceEqual(remaining.Spans) ? null : "Restoring the stock interval changes another axial trace.";
    }

    private static int GrooveStart(IReadOnlyList<string?> names, IReadOnlyList<string> targets)
    {
        for (var i = 1; i + targets.Count < names.Count; i++)
            if (names.Skip(i).Take(targets.Count).ToHashSet(StringComparer.Ordinal).SetEquals(targets)) return i;
        return -1;
    }
}
