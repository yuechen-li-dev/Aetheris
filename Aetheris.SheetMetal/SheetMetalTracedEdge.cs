using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.SheetMetal;

public sealed record SheetMetalTracedEdge(string Region, SemanticEdgeTraceIr Program,
    IReadOnlyList<SemanticProfileDeltaExposure> Exposures, double MaximumInset)
{
    internal SemanticEdgeTraceIr ForOuterTraversal(double length)
    {
        var span = Program.Width;
        var anchor = Program.Anchor.Kind switch
        {
            SemanticEdgeAnchorKind.FromStart => Program.Anchor with { Kind = SemanticEdgeAnchorKind.FromEnd },
            SemanticEdgeAnchorKind.FromEnd => Program.Anchor with { Kind = SemanticEdgeAnchorKind.FromStart },
            _ => Program.Anchor with { Offset = length - Program.Anchor.Offset },
        };
        // The flange's oriented outer loop traverses from the end of the
        // authored carrier to its start. Positive V stays toward the root.
        (double X, double Y) Reflect((double X, double Y) p) => (span - p.X, p.Y);
        var segments = Program.Segments.Reverse().Select(segment => segment with
        {
            Geometry = segment.Geometry switch
            {
                LineArcLineSegment2D line => new LineArcLineSegment2D(Reflect(line.End), Reflect(line.Start)),
                LineArcCircularArc2D arc => new LineArcCircularArc2D(Reflect(arc.Center), arc.Radius,
                    Math.PI - (arc.StartAngleRadians + arc.SweepAngleRadians), arc.SweepAngleRadians),
                _ => throw new InvalidOperationException("An edge trace requires line or circular arc segments."),
            },
        }).ToArray();
        return Program with { Anchor = anchor, Segments = segments };
    }
}

internal static class SheetMetalEdgeTraceParser
{
    private const double Tolerance = 1e-8;

    internal static IReadOnlyList<SheetMetalTracedEdge> Parse(FirmamentDomainBinding binding, List<string> errors)
    {
        var root = binding.Document.Statements.OfType<DeclarationSyntax>().ToArray();
        var edits = root.Concat(root.Where(d => d.Type.Name.Text == "SheetMetal" ||
                d.Type.Name.Text == "Struct" && d.Modifiers.Any(m => m.Name.Text == "Concept"))
            .SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? []))
            .Where(d => d.Type.Name.Text == "EdgeProfile");
        var paths = new Dictionary<string, ResolvedConceptPath2D>(StringComparer.Ordinal);
        var result = new List<SheetMetalTracedEdge>();
        foreach (var edit in edits)
        {
            var target = FirmamentSyntaxValues.Reference(edit.Target);
            if (target?.Split('.') is not [var region, var edge] || !edge.Equals("Outer", StringComparison.OrdinalIgnoreCase) ||
                !PlainHeader(edit) || edit.Body is null ||
                edit.Body.Statements.Count == 0)
            {
                errors.Add("EdgeProfile requires a flange Outer edge and one or more named Replace edits.");
                continue;
            }
            foreach (var statement in edit.Body.Statements)
            {
                if (statement is not DeclarationSyntax { Type.Name.Text: "Replace", Name.Text: { } name, Body: not null } replace ||
                    !PlainHeader(replace))
                {
                    errors.Add($"EdgeProfile '{target}' requires named Replace blocks.");
                    continue;
                }
                var fields = new FirmamentSyntaxFields(replace, errors, bind: binding.Nominal);
                var anchorValue = fields.Take("Anchor");
                var traceName = fields.Reference("Trace");
                var expose = fields.Take("Expose");
                fields.Complete();
                if (!SemanticProfileDeltaParser.TryParseAnchor(anchorValue, out var anchor) ||
                    !double.IsFinite(anchor.Offset) || traceName is null)
                {
                    errors.Add($"Replace '{target}.{name}' requires Anchor and a named Path in Trace.");
                    continue;
                }
                if (!paths.TryGetValue(traceName, out var path))
                {
                    path = binding.ResolvePath(traceName, out var diagnostics);
                    if (path is null || diagnostics.Count != 0)
                    {
                        errors.Add($"Trace '{traceName}' for '{target}.{name}' could not be resolved: {string.Join(", ", diagnostics)}.");
                        continue;
                    }
                    paths.Add(traceName, path);
                }
                var compiled = Compile(region, name, anchor, path, expose, errors);
                if (compiled is not null) result.Add(compiled);
            }
        }
        return result;
    }

    private static bool PlainHeader(DeclarationSyntax declaration) =>
        declaration.Type.Arguments.Count == 0 && declaration.Modifiers.Count == 0 && declaration.Parameters.Count == 0 &&
        declaration.Annotation is null && declaration.Initializer is null && declaration.ResultType is null &&
        declaration.Clauses.Count == 0;

    private static SheetMetalTracedEdge? Compile(string region, string name, SemanticEdgeAnchorIr anchor,
        ResolvedConceptPath2D path, ExpressionSyntax? expose, List<string> errors)
    {
        var id = $"{region}.{name}";
        SheetMetalTracedEdge? Fail(string message)
        {
            errors.Add($"Trace '{id}' {message}");
            return null;
        }

        if (path.Segments.Count == 0 || path.Segments.Any(s => s.Geometry is not (LineArcLineSegment2D or LineArcCircularArc2D)) ||
            path.Segments.Select(s => s.Name).Distinct(StringComparer.Ordinal).Count() != path.Segments.Count)
            return Fail("requires a nonempty chain of uniquely named line and circular arc spans.");

        var first = Start(path.Segments[0].Geometry);
        var last = End(path.Segments[^1].Geometry);
        var span = last.X - first.X;
        if (Math.Abs(first.Y) > Tolerance || Math.Abs(last.Y) > Tolerance || !double.IsFinite(span) || !(span > Tolerance))
            return Fail("must advance along U and begin and end on V = 0.");

        (double X, double Y) Local((double X, double Y) p) => (p.X - first.X, p.Y);
        var segments = new List<ResolvedConceptPathSegment2D>();
        var previous = first;
        var minimum = 0d;
        var maximum = 0d;
        var verticalDirection = 0;
        foreach (var segment in path.Segments)
        {
            var start = Start(segment.Geometry);
            var end = End(segment.Geometry);
            if (!(Math.Abs(start.X - previous.X) <= Tolerance && Math.Abs(start.Y - previous.Y) <= Tolerance &&
                end.X >= start.X - Tolerance && double.IsFinite(end.X) && double.IsFinite(end.Y)))
                return Fail("must be connected and monotone along U.");
            if (Math.Abs(end.X - start.X) <= Tolerance)
            {
                var direction = Math.Sign(end.Y - start.Y);
                if (segment.Geometry is not LineArcLineSegment2D || direction == 0 ||
                    verticalDirection != 0 && direction != verticalDirection)
                    return Fail("must not retrace a vertical step.");
                verticalDirection = direction;
            }
            else verticalDirection = 0;
            minimum = Math.Min(minimum, end.Y);
            maximum = Math.Max(maximum, end.Y);
            if (segment.Geometry is LineArcCircularArc2D arc)
            {
                if (VisitsInterior(arc, 0d) || VisitsInterior(arc, Math.PI))
                    return Fail($"arc '{segment.Name}' folds back along U.");
                if (VisitsInterior(arc, -Math.PI / 2d)) minimum = Math.Min(minimum, arc.Center.Y - arc.Radius);
                if (VisitsInterior(arc, Math.PI / 2d)) maximum = Math.Max(maximum, arc.Center.Y + arc.Radius);
                segments.Add(segment with { Geometry = arc with { Center = Local(arc.Center) } });
            }
            else segments.Add(segment with { Geometry = new LineArcLineSegment2D(Local(start), Local(end)) });
            previous = end;
        }
        if (!(Math.Max(maximum, -minimum) > Tolerance))
            return Fail("must depart from the carrier.");

        var exposures = new List<SemanticProfileDeltaExposure>();
        if (expose is not null)
        {
            if (expose is not SequenceSyntax { Kind: SequenceKind.List } list)
                return Fail("requires Expose to be a list of named spans.");
            foreach (var item in list.Items)
            {
                var segmentName = FirmamentSyntaxValues.Reference(item.Value);
                var publicName = item.Name?.Text ?? segmentName;
                if (publicName is null || publicName.Contains('.') || item.Default is not null ||
                    segments.FirstOrDefault(s => s.Name == segmentName)?.Geometry is not LineArcLineSegment2D line ||
                    Math.Abs(line.Start.Y - line.End.Y) > Tolerance ||
                    line.Start.Y <= Tolerance || line.End.X - line.Start.X <= Tolerance)
                    return Fail($"exposure '{publicName}' must name a straight, positive inset span parallel to the carrier.");
                if (exposures.Any(e => e.Path == publicName))
                    return Fail($"exposes '{publicName}' more than once.");
                exposures.Add(new(publicName, $"{id}.{segmentName}", line.Start.X, line.End.X, line.Start.Y,
                    ["FlangeAttachable", "BendAttachable", "FeatureAttachable", "StableSemanticIdentity"]));
            }
        }
        return new(region, new(name, id, anchor, span, Math.Max(maximum, -minimum), segments, $"EdgeProfile {region}.Outer Replace {name}"),
            exposures, maximum);
    }

    private static bool VisitsInterior(LineArcCircularArc2D arc, double angle)
    {
        var directed = Math.Sign(arc.SweepAngleRadians) * (angle - arc.StartAngleRadians);
        var distance = ((directed % Math.Tau) + Math.Tau) % Math.Tau;
        return distance > Tolerance && distance < Math.Abs(arc.SweepAngleRadians) - Tolerance;
    }

    private static (double X, double Y) Start(LineArcProfileCurve2D curve) =>
        curve is LineArcLineSegment2D line ? line.Start : EndOfArc((LineArcCircularArc2D)curve, false);

    private static (double X, double Y) End(LineArcProfileCurve2D curve) =>
        curve is LineArcLineSegment2D line ? line.End : EndOfArc((LineArcCircularArc2D)curve, true);

    private static (double X, double Y) EndOfArc(LineArcCircularArc2D arc, bool end)
    {
        var angle = arc.StartAngleRadians + (end ? arc.SweepAngleRadians : 0d);
        return (arc.Center.X + arc.Radius * Math.Cos(angle), arc.Center.Y + arc.Radius * Math.Sin(angle));
    }
}
