using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// A feature cut into or grown on one flat face of the finished Compose, after its edge finishes: it reads the solid as
/// it stands, so the face may lean, and may be a face an earlier one of these made (a hole in the end of a boss).
/// Applied in source order.
/// </summary>
internal abstract record PrismaticFaceFeature(string Name, string Kind)
{
    internal abstract BrepBody Apply(BrepBody body, double? footRadius);

    internal KernelResult<BrepBody> TryApply(BrepBody body, double? footRadius)
    {
        try { return KernelResult<BrepBody>.Success(Apply(body, footRadius)); }
        catch (ArgumentException error)
        {
            return KernelResult<BrepBody>.Failure([new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
                $"compose-{Kind.ToLowerInvariant()}-unfit:{Name}: {error.Message}", "FirmamentV2.ProfileComposition")]);
        }
    }

    /// <summary>A square groove along a closed tangent outline, its floor <paramref name="Depth"/> below the face.</summary>
    internal sealed record Channel(string Name, PlaneSurface Face, PlanarClosedBand Band, double Depth) : PrismaticFaceFeature(Name, "Groove")
    {
        internal override BrepBody Apply(BrepBody body, double? footRadius) => BrepImportedEdgeFinish.CutClosedChannel(body, Face, Band, Depth);
    }

    /// <summary>A boss drawn on a plane at its flat end that grows along the plane's normal to operation <paramref name="To"/>.</summary>
    internal sealed record WallBoss(string Name, string To, PlaneSurface End, IReadOnlyList<BrepImportedEdgeFinish.BossSide> Outline, double Draft)
        : PrismaticFaceFeature(Name, "Boss")
    {
        internal override BrepBody Apply(BrepBody body, double? footRadius) => BrepImportedEdgeFinish.GrowDraftedBoss(body, End, Outline, Draft, footRadius ?? 0);

        internal bool IsFoot(JunctionFilletRoute.Finish.Between finish) => !finish.Left.Role && !finish.Right.Role
            && (finish.Left.Name == Name && finish.Right.Name == To || finish.Right.Name == Name && finish.Left.Name == To);
    }

    /// <summary>A bore of several diameters along one axis, right through the wall.</summary>
    internal sealed record SteppedBore(string Name, Point3D Mouth, Direction3D Axis, IReadOnlyList<(double Radius, double Depth)> Steps, double Last)
        : PrismaticFaceFeature(Name, "Hole")
    {
        internal override BrepBody Apply(BrepBody body, double? footRadius) => BrepImportedEdgeFinish.BoreThroughSteps(body, Mouth, Axis, Steps, Last);
    }

    /// <summary>A round flat at a plane: what stands in front of it within the diameter is cut away.</summary>
    internal sealed record Spotface(string Name, Point3D Floor, Direction3D Into, double Radius) : PrismaticFaceFeature(Name, "Hole")
    {
        internal override BrepBody Apply(BrepBody body, double? footRadius) => BrepImportedEdgeFinish.CutSpotface(body, Floor, Into, Radius);
    }

    /// <summary>Whether the declaration is one of these rather than a feature of the section stack.</summary>
    internal static bool Claims(DeclarationSyntax declaration) => declaration.Type.Name.Text switch
    {
        "Groove" => true,
        "Boss" => Has(declaration, "From"),
        "Hole" => Variant(declaration) is "Stepped" or "Spotface",
        _ => false,
    };

    internal static PrismaticFaceFeature? Bind(DeclarationSyntax declaration, string source, IReadOnlyDictionary<string, ResolvedProfile2D> profiles,
        IReadOnlyList<PrismaticProfileOperation> operations, ConstructionPlane frame, FirmamentCompileTimeValues? values, List<string> diagnostics)
    {
        var name = declaration.Name?.Text ?? "";
        var fields = new FirmamentSyntaxFields(declaration, diagnostics);
        PrismaticFaceFeature? Refuse(string message) { diagnostics.Add($"compose-{declaration.Type.Name.Text.ToLowerInvariant()}-invalid:{name}: {message}"); return null; }
        ConstructionPlane? Plane(string? named)
        {
            if (named is null) { Refuse("from names the Construction Plane it starts on."); return null; }
            if (ConceptIrResolver.TryResolveConstructionPlane(source, named, out var plane, out var problem, values)) return plane;
            Refuse(problem ?? $"'{named}' is not a Construction Plane.");
            return null;
        }
        switch (declaration.Type.Name.Text)
        {
            case "Groove":
            {
                var on = fields.Take("On") is CallSyntax { Target: ReferenceSyntax { Name.Text: "face" }, Arguments.Count: 1 } call
                    ? FirmamentSyntaxValues.Reference(call.Arguments[0].Value)?.Split('.') : null;
                var path = fields.Reference("Path")?.Split('.');
                var (width, depth) = (fields.Number("Width", "mm"), fields.Number("Depth", "mm"));
                fields.Complete();
                if (Variant(declaration) != "Rectangular" || on is not [var owner, "Top" or "Bottom"] || path is not [var outline, var loop]
                    || !(width > 0) || !(depth > 0) || !double.IsFinite(width + depth))
                    return Refuse("On a Compose, use Groove<Rectangular> with on: face(Operation.Top) or face(Operation.Bottom), path: a closed Profile loop such as Seal.Outer, a width and a depth.");
                if (operations.Where(o => o.Name == owner && o.Intent != PrismaticProfileIntent.Remove).ToArray() is not [var operation])
                    return Refuse($"'{owner}' is not material of this Compose.");
                if (profiles.GetValueOrDefault(outline)?.Loops.SingleOrDefault(l => l.Name == loop) is not { } traced)
                    return Refuse($"'{outline}.{loop}' is not a Profile loop.");
                // Seen from outside a bottom face the outline is mirrored: its frame keeps X and turns Y over.
                var top = on[1] == "Top";
                var chain = traced.Segments.Select(s => top ? s.Geometry : Mirrored(s.Geometry)).ToArray();
                if (ClosedGrooveBand.Plan(name, top ? chain : [.. chain.Reverse().Select(Backward)], width, diagnostics) is not { } band) return null;
                var origin = frame.ToWorld((0d, 0d), top ? operation.To : operation.From);
                return new Channel(name, new(origin, top ? frame.AxisZ : Opposite(frame.AxisZ), frame.AxisX), band, depth);
            }
            case "Boss":
            {
                var end = Plane(fields.Reference("From"));
                var (to, profile) = (fields.Reference("To"), fields.Reference("Profile"));
                var draft = fields.Take("Draft") is { } authored ? FirmamentSyntaxValues.TryMeasure(authored, "deg", out var degrees) ? degrees : double.NaN : 0;
                fields.Complete();
                if (end is null) return null;
                if (to is null || operations.All(o => o.Name != to || o.Intent == PrismaticProfileIntent.Remove))
                    return Refuse("to names the Base or Add the boss grows to.");
                if (!(draft >= 0 && draft < 45)) return Refuse("draft is an angle from 0 up to 45 degrees; the boss widens toward the body.");
                if (profile is null || profiles.GetValueOrDefault(profile) is not { Loops: [{ IsOuter: true, Segments: var segments }] } drawn)
                    return Refuse("profile names one closed outline, drawn in the plane's own X and Y.");
                if (drawn.EffectiveConstructionPlane is var own && (own.Origin != ConstructionPlane.WorldXY.Origin || own.AxisZ != ConstructionPlane.WorldXY.AxisZ))
                    return Refuse("Draw the profile on XY; the plane named by from places it.");
                // The plane looks into the material, the boss's flat end out of it: Y turns over and the outline runs back.
                var sides = segments.Select(s => s.Geometry).Reverse().SelectMany(Sides).ToArray();
                return new WallBoss(name, to, new(end.Origin, Opposite(end.AxisZ), end.AxisX), sides, draft * Math.PI / 180);
            }
            case "Hole" when Variant(declaration) == "Spotface":
            {
                var plane = Plane(fields.Reference("From"));
                var centred = fields.Vector("Center", "mm", out var center) && center.Length == 2;
                var diameter = fields.Number("Diameter", "mm");
                fields.Take("PatternIdentity");
                fields.Complete();
                if (plane is null) return null;
                if (!centred || !(diameter > 0)) return Refuse("Give from (the plane of its floor, looking into the material), center and diameter.");
                return new Spotface(name, plane.ToWorld((center[0], center[1])), plane.AxisZ, diameter / 2);
            }
            default:
            {
                var plane = Plane(fields.Reference("From"));
                var centred = fields.Vector("Center", "mm", out var center) && center.Length == 2;
                var authored = fields.Take("Steps") as SequenceSyntax;
                fields.Take("PatternIdentity");
                fields.Complete();
                if (plane is null) return null;
                var steps = new List<(double Radius, double Depth)>(); double? last = null;
                foreach (var (item, i) in (authored?.Items ?? []).Select((item, i) => (item.Value, i)))
                {
                    if (item is not SequenceSyntax { Items: [var size, var reach] } || !FirmamentSyntaxValues.TryMeasure(size.Value, "mm", out var diameter) || !(diameter > 0)) { last = null; break; }
                    if (i == authored!.Items.Count - 1) { last = FirmamentSyntaxValues.Reference(reach.Value) == "Through" ? diameter / 2 : null; break; }
                    if (!FirmamentSyntaxValues.TryMeasure(reach.Value, "mm", out var depth) || !(depth > 0)) break;
                    steps.Add((diameter / 2, depth));
                }
                if (!centred || last is not { } through)
                    return Refuse("Give from, center and steps from the mouth inward, such as steps: [[40mm, 8mm], [20mm, 30mm], [32mm, Through]].");
                return new SteppedBore(name, plane.ToWorld((center[0], center[1])), plane.AxisZ, steps, through);
            }
        }
    }

    private static IEnumerable<BrepImportedEdgeFinish.BossSide> Sides(LineArcProfileCurve2D curve)
    {
        switch (curve)
        {
            case LineArcLineSegment2D line:
                yield return new BrepImportedEdgeFinish.BossSide.Straight((line.End.X, -line.End.Y), (line.Start.X, -line.Start.Y));
                break;
            case LineArcCircularArc2D arc:
                yield return new BrepImportedEdgeFinish.BossSide.Curved((arc.Center.X, -arc.Center.Y), arc.Radius, arc.Radius, 0, -arc.StartAngleRadians - arc.SweepAngleRadians, arc.SweepAngleRadians);
                break;
            case LineArcFullCircle2D circle:
                for (var half = 0; half < 2; half++)
                    yield return new BrepImportedEdgeFinish.BossSide.Curved((circle.Center.X, -circle.Center.Y), circle.Radius, circle.Radius, 0, half * Math.PI, Math.PI);
                break;
            case LineArcFullEllipse2D ellipse:
                for (var half = 0; half < 2; half++)
                    yield return new BrepImportedEdgeFinish.BossSide.Curved((ellipse.Center.X, -ellipse.Center.Y), ellipse.MajorRadius, ellipse.MinorRadius, -ellipse.RotationRadians, half * Math.PI, Math.PI);
                break;
        }
    }

    private static LineArcProfileCurve2D Mirrored(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => new LineArcLineSegment2D((line.Start.X, -line.Start.Y), (line.End.X, -line.End.Y)),
        LineArcCircularArc2D arc => new LineArcCircularArc2D((arc.Center.X, -arc.Center.Y), arc.Radius, -arc.StartAngleRadians, -arc.SweepAngleRadians),
        _ => curve,
    };

    private static LineArcProfileCurve2D Backward(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => new LineArcLineSegment2D(line.End, line.Start),
        LineArcCircularArc2D arc => arc with { StartAngleRadians = arc.StartAngleRadians + arc.SweepAngleRadians, SweepAngleRadians = -arc.SweepAngleRadians },
        _ => curve,
    };

    private static Direction3D Opposite(Direction3D direction) => Direction3D.Create(-direction.ToVector());

    private static string? Variant(DeclarationSyntax declaration) => FirmamentSyntaxValues.Reference(declaration.Type.Arguments.FirstOrDefault()?.Value);

    private static bool Has(DeclarationSyntax declaration, string field) =>
        declaration.Body?.Statements.OfType<FieldSyntax>().Any(f => FirmamentSyntaxFields.SameField(f.Name.Text, field)) == true;
}
