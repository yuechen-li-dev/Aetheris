using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>A round boss or a hole in the <c>Modify</c> of a full Revolve. The tool starts in front of the part, or on its construction plane.</summary>
public sealed record RevolveFeature(string Name, bool IsBoss, BoreTool Tool, bool FromCap);

/// <summary>Holes and round bosses on a finished part of revolution, such as the bolt holes of a flange or the outlet of a tee.</summary>
internal static class RevolveModification
{
    private const string Prefix = "firmament-revolve-modify-";

    internal static IReadOnlyList<RevolveFeature> Read(string source, IReadOnlyList<DeclarationSyntax> declarations, string body, bool whole, List<string> diagnostics)
    {
        var result = new List<RevolveFeature>();
        foreach (var modify in declarations.Where(d => d.Type.Name.Text == "Modify"))
        {
            if (modify.Name?.Text != body) { diagnostics.Add($"{Prefix}body:{modify.Name?.Text}: Modify names the Revolve '{body}'."); continue; }
            if (!whole) { diagnostics.Add($"{Prefix}turn:{body}: Holes and bosses need a full turn without wallThickness."); continue; }
            foreach (var statement in modify.Body?.Statements ?? [])
                if (statement is not DeclarationSyntax { Type.Name.Text: "Hole" or "Boss", Name: { } name, Body: not null } item) diagnostics.Add($"{Prefix}feature: A Revolve takes Hole and round Boss features.");
                else if (result.Any(f => f.Name == name.Text)) diagnostics.Add($"{Prefix}duplicate:{name.Text}");
                else if (One(item, name.Text) is { } feature) result.Add(feature);
        }
        return result;

        RevolveFeature? One(DeclarationSyntax item, string name)
        {
            var boss = item.Type.Name.Text == "Boss"; var fields = new FirmamentSyntaxFields(item, diagnostics); var before = diagnostics.Count;
            fields.Take("PatternIdentity"); fields.Take("Role");
            var variant = boss ? "" : FirmamentSyntaxValues.Reference(item.Type.Arguments.FirstOrDefault()?.Value) ?? "";
            var center = FirmamentSyntaxValues.Vector(fields.Take("Center"), "mm", out var at) && at.Length == 2 ? at : null; var diameter = fields.Number("Diameter", "mm");
            var on = fields.Take("On"); var from = FirmamentSyntaxValues.Reference(fields.Take("From")); var end = boss ? null : fields.Take("End");
            BoreRecess? recess = variant switch
            {
                "Counterbore" when fields.Number("CounterboreDiameter", "mm") is { } wide && fields.Number("CounterboreDepth", "mm") is { } deep => new(wide / 2, deep),
                "Countersink" when fields.Number("CountersinkDiameter", "mm") is { } wide && fields.Number("CountersinkAngle", "deg") is { } angle => new(wide / 2, 0, angle * double.Pi / 180),
                _ => null,
            };
            fields.Complete();
            var kind = BoreEnd.ThroughAll; var depth = 0d;
            if (!boss)
            {
                if (FirmamentSyntaxValues.Reference(end) is "ThroughNext") kind = BoreEnd.ThroughNext;
                else if (end is CallSyntax { Target: ReferenceSyntax { Name.Text: "Blind" }, Arguments: [{ Name: null, Value: { } value }] } && FirmamentSyntaxValues.TryMeasure(value, "mm", out depth)) kind = BoreEnd.Blind;
                else if (FirmamentSyntaxValues.Reference(end) is not "ThroughAll") diagnostics.Add($"{Prefix}end:{name}: end is ThroughAll, ThroughNext or Blind(depth).");
                if (variant is not ("Shaft" or "Counterbore" or "Countersink") || variant != "Shaft" && !(recess is { Radius: > 0 } && (recess.Depth > 0 || recess.Angle > 0))) diagnostics.Add($"{Prefix}variant:{name}: Use Hole<Shaft>, or Hole<Counterbore> or Hole<Countersink> with the size of the recess.");
            }
            if (center is null || !(diameter > 0)) diagnostics.Add($"{Prefix}size:{name}: It needs a center in the plane that it starts from, and a diameter.");
            var side = on is null ? null : source.Substring(on.Span.Start, on.Span.Length).Trim();
            if (boss ? from is null || on is not null : (from is null) == (on is null) || side is not (null or "+Z" or "-Z"))
                diagnostics.Add($"{Prefix}start:{name}: " + (boss ? "A round Boss starts with its end at a Construction Plane: from: Front." : "A Hole starts on +Z or -Z, or from a Construction Plane."));
            if (diagnostics.Count > before) return null;
            Point3D mouth; Vector3D axis, radial;
            if (from is not null)
            {
                string? wrong = null, frame = null; ConceptIrPlaneValue? concept = null; ConstructionPlane? plane = null;
                if (PrismaticProfileCompositionParser.ResolveConstructionPlaneTrace(source, from) is not { } trace || !ConceptIrResolver.TryResolvePlane(source, trace, out concept, out wrong, null) || concept is null
                    || !ConstructionPlane.TryTrace($"construction:{from}", concept, $"offset:{item.Span.Start}", out plane, out frame) || plane is null)
                { diagnostics.Add($"{Prefix}plane:{name}: " + (wrong ?? frame ?? $"There is no Construction Plane '{from}'.")); return null; }
                axis = plane.AxisZ.ToVector(); radial = plane.AxisX.ToVector(); mouth = plane.Origin + radial * center![0] + plane.AxisY.ToVector() * center[1];
            }
            else { axis = new(0, 0, side == "+Z" ? -1 : 1); radial = new(1, 0, 0); mouth = new(center![0], center[1], 0); }
            return new(name, boss, new(mouth, Direction3D.Create(axis), Direction3D.Create(radial), diameter / 2, kind, depth, kind == BoreEnd.Blind ? 118 * double.Pi / 180 : null) { Recess = recess }, from is null);
        }
    }

    /// <summary>The part with its bosses and then its holes, and the names of the faces that they made.</summary>
    internal static KernelResult<(BrepBody Body, SemanticTopologyCorrespondence Names)> Apply(ResolvedRevolve revolve, ResolvedProfileRevolveResult built)
    {
        var (name, body, features) = (revolve.Name, built.Body!, revolve.Features);
        var made = new List<SemanticTopologyDescendant>(); var owners = new Dictionary<FaceId, string>();
        foreach (var feature in features.OrderBy(f => !f.IsBoss).ThenBy(f => f.Tool.End == BoreEnd.ThroughNext).ThenByDescending(f => f.Tool.Radius))
        {
            var tool = feature.Tool; var d = tool.Axis.ToVector();
            // From a cap, the hole starts at the flat face that it meets first.
            if (feature.FromCap && Entry(body, tool) is { } level) tool = tool with { Mouth = tool.Mouth + d * (level - (tool.Mouth - Point3D.Origin).Dot(d)) };
            var cut = feature.IsBoss ? BrepBoreCut.Raise(body, tool, out var obstacle) : BrepBoreCut.Cut(body, tool, out obstacle);
            if (!cut.IsSuccess)
                return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Failure([new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
                    $"{Prefix}{(feature.IsBoss ? "boss" : "hole")}: {feature.Name}: {string.Join(" ", cut.Diagnostics.Select(i => i.Message))}{(obstacle is { } at && owners.TryGetValue(at, out var other) ? $" It meets {other}." : "")}", "FirmamentV2.Revolve")]);
            body = cut.Value.Body; foreach (var wall in cut.Value.Walls) owners[wall] = feature.Name;
            if (!feature.IsBoss) { made.AddRange(BoredFaceHoles.Descendants($"hole:{name}.{feature.Name}", cut.Value)); continue; }
            SemanticTopologyDescendant Of(FaceId face, string port) => new($"boss:{name}.{feature.Name}:{port}", "Face", port == "Wall" ? SemanticTopologyRole.ExtrusionSideFace : SemanticTopologyRole.Unknown,
                port == "Wall" ? $"boss:{name}.{feature.Name}" : $"boss:{name}.{feature.Name}:end", Face: face, FirmamentSelector: $"face({feature.Name}.{port})", Addressability: SemanticTopologyAddressability.DerivedStable);
            made.AddRange(cut.Value.Walls.Select(f => Of(f, "Wall"))); made.AddRange(cut.Value.Floor.Select(f => Of(f, "Top")));
        }
        // Each segment of the meridian made one face.
        foreach (var loop in revolve.Profile.Loops)
            foreach (var segment in loop.Segments)
                if (built.SemanticFaces?.TryGetValue("RevolvedSpan:" + segment.Name, out var face) == true)
                    made.Add(new($"revolve:{name}:{loop.Name}.{segment.Name}", "Face", SemanticTopologyRole.ExtrusionSideFace, $"profile:{revolve.Profile.Name}.{loop.Name}.{segment.Name}", Face: face,
                        FirmamentSelector: $"face({name}.Side(\"profile:{revolve.Profile.Name}.{loop.Name}.{segment.Name}\"))", Addressability: SemanticTopologyAddressability.DerivedStable));
        var live = body.Topology.Faces.Select(f => f.Id).ToHashSet();
        return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Success((body, new(name, made.Where(m => live.Contains(m.Face!.Value)).ToArray(), ["RevolveBRepPlan", "BrepBoreCut"])));
    }

    // Depth of the first flat face, square to the axis, whose outline holds the middle of the hole.
    private static double? Entry(BrepBody body, BoreTool tool)
    {
        var d = tool.Axis.ToVector(); double? best = null; var off = double.Hypot(tool.Mouth.X, tool.Mouth.Y);
        foreach (var face in body.Topology.Faces)
        {
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var surface) || surface?.Plane is not { } plane || double.Abs(plane.Normal.ToVector().Dot(d)) < 1 - 1e-9) continue;
            var rings = face.LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).Select(c => body.GetEdgeCurve(body.Topology.GetCoedge(c).EdgeId).Circle3).Where(c => c is not null && double.Hypot(c.Value.Center.X, c.Value.Center.Y) < 1e-6).Select(c => c!.Value.Radius).ToArray();
            if (rings.Length == 0 || off >= rings.Max() || rings.Min() < rings.Max() && off <= rings.Min()) continue;
            var level = (plane.Origin - Point3D.Origin).Dot(d); if (best is null || level < best) best = level;
        }
        return best;
    }
}
