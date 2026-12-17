using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Analysis;

[Flags]
public enum FirmamentIrLevel { None = 0, Feature = 1, Stack = 2, Brep = 4, All = Feature | Stack | Brep }

/// <summary>
/// Plain-text views of the stages between Firmament source and STEP: the bound
/// composition, its normalized section stack and the exact B-rep with its
/// semantic correspondence. The text is for reading and diffing, not parsing.
/// </summary>
public static class FirmamentIrText
{
    public static bool TryParseLevels(string text, out FirmamentIrLevel levels)
    {
        levels = FirmamentIrLevel.None;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var level = part.ToLowerInvariant() switch
            {
                "feature" => FirmamentIrLevel.Feature,
                "stack" => FirmamentIrLevel.Stack,
                "brep" => FirmamentIrLevel.Brep,
                "all" => FirmamentIrLevel.All,
                _ => FirmamentIrLevel.None
            };
            if (level == FirmamentIrLevel.None) return false;
            levels |= level;
        }
        return levels != FirmamentIrLevel.None;
    }

    public static KernelResult<string> Render(string sourceText, string? sourceDirectory, FirmamentIrLevel levels)
    {
        // Inspection admits and builds geometry without claiming its assertions passed.
        var built = FirmamentBuildAndExport.CompileForMeasurement(sourceText, sourceDirectory);
        if (!built.IsSuccess) return KernelResult<string>.Failure(built.Diagnostics);
        var result = built.Value;
        var text = new StringBuilder();
        var composition = result.RuntimeComposition;
        if ((levels & (FirmamentIrLevel.Feature | FirmamentIrLevel.Stack)) != 0 && composition?.Feature is null)
            text.Append("# No section stack: this part is built without a bound composition")
                .Append(result.ExportedFeatureKind is { } kind ? $" ({kind})" : "").Append(".\n\n");
        if (composition?.Feature is { } feature)
        {
            if (levels.HasFlag(FirmamentIrLevel.Feature)) Feature(text, feature);
            if (levels.HasFlag(FirmamentIrLevel.Stack))
            {
                var stack = PrismaticSectionStackCompiler.Normalize(composition, out var diagnostics);
                if (stack is null) text.Append("stack: not normalized\n").AppendJoin("", diagnostics.Select(d => $"  ! {d}\n")).Append('\n');
                else Stack(text, stack);
            }
        }
        if (levels.HasFlag(FirmamentIrLevel.Brep))
        {
            if (result.RuntimeBody is { } body) Brep(text, body, result.RuntimeCorrespondence);
            else text.Append("brep: this route keeps no in-memory body; inspect its STEP with aetheris analyze.\n");
        }
        return KernelResult<string>.Success(text.ToString().TrimEnd() + "\n");
    }

    /// <summary>The brep view of a body that did not come from a compile, such as one read from USD.</summary>
    public static string RenderBrep(BrepBody body, SemanticTopologyCorrespondence? correspondence)
    {
        var text = new StringBuilder();
        Brep(text, body, correspondence);
        return text.ToString();
    }

    private static void Feature(StringBuilder text, PrismaticProfileCompositionFeature feature)
    {
        text.Append($"feature {feature.Name} frame={feature.Frame} axis={feature.Axis} {{\n");
        foreach (var op in feature.Operations)
        {
            text.Append($"  op {op.Name}: {op.Intent} profile={op.ProfileReference} z=[{F(op.From)}, {F(op.To)}] role={op.SemanticRole}");
            if (op.SemanticFeatureKind is { } kind) text.Append($" feature={kind} id={op.SemanticFeatureId}");
            if (op.Diameter is { } d) text.Append($" d={F(d)}");
            text.Append('\n');
        }
        // Typed feature lists grow as the language does; print whichever are present.
        foreach (var property in feature.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.Name is not ("Operations" or "CriticalLevels" or "AllSlotProfiles") && typeof(IEnumerable).IsAssignableFrom(p.PropertyType) && p.PropertyType != typeof(string))
                     .OrderBy(p => p.Name, StringComparer.Ordinal))
            foreach (var item in (IEnumerable?)property.GetValue(feature) ?? Array.Empty<object>())
                text.Append($"  {Camel(property.Name)} {Record(item)}\n");
        if (feature.Hollow is { } hollow) text.Append($"  hollow {Record(hollow)}\n");
        text.Append($"  criticalLevels [{string.Join(", ", feature.CriticalLevels.Select(F))}]\n}}\n\n");
    }

    private static void Stack(StringBuilder text, PrismaticSectionStackConstruction stack)
    {
        text.Append($"stack {stack.Feature.Name} volume={F(stack.AnalyticVolume)} {{\n");
        foreach (var slab in stack.Slabs)
        {
            text.Append($"  slab z=[{F(slab.From)}, {F(slab.To)}] ops=[{string.Join(", ", slab.ActiveOperations)}]")
                .Append(slab.UpperRegionSet is null ? "" : " drafted").Append(" {\n");
            foreach (var region in slab.MaterialRegions) Region(text, region, "    ");
            if (slab.UpperRegionSet is { } upper)
                foreach (var region in upper) Region(text, region, "    at top: ");
            text.Append("  }\n");
        }
        foreach (var transition in stack.Transitions)
            text.Append($"  transition z={F(transition.Level)} up={transition.UpwardRegions.Count} down={transition.DownwardRegions.Count}\n");
        foreach (var diagnostic in stack.Diagnostics) text.Append($"  ! {diagnostic}\n");
        text.Append("}\n\n");
    }

    private static void Region(StringBuilder text, PrismaticSectionRegion region, string indent)
    {
        text.Append($"{indent}region {Profile(region.Outer)}\n");
        foreach (var hole in region.Holes) text.Append($"{indent}  minus {Profile(hole)}\n");
    }

    private static string Profile(ResolvedProfile2D profile) =>
        string.Join(" ", profile.Loops.Select(loop => $"{(loop.IsOuter ? "outer" : "inner")}({string.Join("; ", loop.Segments.Select(s => Record(s.Geometry)))})"));

    private static void Brep(StringBuilder text, BrepBody body, SemanticTopologyCorrespondence? correspondence)
    {
        var topology = body.Topology;
        var bindings = body.Bindings;
        var names = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var d in correspondence?.Descendants.Where(d => !d.IsTopologyAlias) ?? [])
        {
            var label = d.FirmamentSelector is { Length: > 0 } selector ? $"{selector} ({d.Role})" : $"{d.SourceStableId} {d.Role}";
            foreach (object? id in new object?[] { d.Face, d.Edge, d.Loop, d.Vertex })
                if (id is not null && (names.TryGetValue(Id(id), out var list) ? list : names[Id(id)] = []) is { } labels && !labels.Contains(label))
                    labels.Add(label);
        }
        string Named(object id) => names.TryGetValue(Id(id), out var l) ? "   # " + string.Join("; ", l) : "";

        text.Append($"brep {correspondence?.BodyStableId ?? "body"} {{\n");
        foreach (var (id, surface) in body.Geometry.Surfaces) text.Append($"  surface {Id(id)} = {surface.Kind} {Payload(surface)}\n");
        foreach (var (id, curve) in body.Geometry.Curves) text.Append($"  curve {Id(id)} = {curve.Kind} {Payload(curve)}\n");
        foreach (var vertex in topology.Vertices)
            text.Append($"  vertex {Id(vertex.Id)} = {(body.TryGetVertexPoint(vertex.Id, out var p) ? $"({F(p.X)}, {F(p.Y)}, {F(p.Z)})" : "unbound")}{Named(vertex.Id)}\n");
        foreach (var edge in topology.Edges)
        {
            text.Append($"  edge {Id(edge.Id)} : {Id(edge.StartVertexId)} -> {Id(edge.EndVertexId)}");
            if (bindings.TryGetEdgeBinding(edge.Id, out var binding))
                text.Append($" on {Id(binding.CurveGeometryId)}")
                    .Append(binding.TrimInterval is { } t ? $" t=[{F(t.Start)}, {F(t.End)}]" : "")
                    .Append(binding.OrientedEdgeSense ? "" : " reversed");
            else text.Append(" unbound");
            text.Append(Named(edge.Id)).Append('\n');
        }
        foreach (var solid in topology.Bodies)
        {
            text.Append($"  {Id(solid.Id)} {{\n");
            foreach (var shell in solid.ShellIds.Select(topology.GetShell))
            {
                text.Append($"    {Id(shell.Id)} {{\n");
                foreach (var face in shell.FaceIds.Select(topology.GetFace))
                {
                    var on = bindings.TryGetFaceBinding(face.Id, out var fb)
                        ? $"on {Id(fb.SurfaceGeometryId)} {(fb.Orientation.IsAlignedWithSurface ? "same-sense" : "opposed")}" : "unbound";
                    text.Append($"      face {Id(face.Id)} {on} {{{Named(face.Id)}\n");
                    foreach (var loop in face.LoopIds.Select(topology.GetLoop))
                    {
                        var role = bindings.TryGetFaceBoundaryRoleBinding(loop.Id, out var rb) ? $" [{rb.Role}]" : "";
                        var uses = loop.Kind == Aetheris.Kernel.Core.Topology.LoopKind.Vertex
                            ? $"vertex {Id(loop.VertexLoopVertexId!.Value)}"
                            : string.Join(" ", loop.CoedgeIds.Select(topology.GetCoedge).Select(c => (c.IsReversed ? "-" : "+") + Id(c.EdgeId)));
                        text.Append($"        loop {Id(loop.Id)}{role}: {uses}{Named(loop.Id)}\n");
                    }
                    text.Append("      }\n");
                }
                text.Append("    }\n");
            }
            text.Append("  }\n");
        }
        text.Append($"  # {topology.Faces.Count()} faces, {topology.Edges.Count()} edges, {topology.Vertices.Count()} vertices; ")
            .Append($"pcurves on {bindings.PcurveBindings.Count()} of {topology.Coedges.Count()} coedges\n}}\n");
    }

    private static string Id(object id)
    {
        var value = id.GetType().GetProperty("Value")?.GetValue(id);
        var prefix = id.GetType().Name switch
        {
            "VertexId" => "v", "EdgeId" => "e", "LoopId" => "loop", "FaceId" => "f", "ShellId" => "shell",
            "BodyId" => "body", "CurveGeometryId" => "c", "SurfaceGeometryId" => "s", var other => other
        };
        return prefix + value;
    }

    // A geometry record holds one active payload; print its defining values.
    private static string Payload(object geometry)
    {
        foreach (var property in geometry.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (property.Name is not ("Kind" or "EqualityContract" or "UnsupportedKind") && property.GetValue(geometry) is { } value && value is not bool)
                return Fields(value);
        return "";
    }

    private static string Record(object value) => $"{Short(value.GetType().Name)} {{ {Fields(value)} }}";

    private static string Fields(object value) => string.Join(" ", value.GetType()
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.Name != "EqualityContract" && p.GetIndexParameters().Length == 0)
        .Select(p => (p.Name, Value: p.GetValue(value)))
        .Where(f => f.Value is not null && !(f.Value is string { Length: 0 }) && !(f.Value is ICollection { Count: 0 }))
        .Select(f => $"{Camel(f.Name)}={Scalar(f.Value!)}"));

    private static string Scalar(object value) => value switch
    {
        double d => F(d),
        float f => F(f),
        string s => s,
        bool b => b ? "true" : "false",
        Enum e => e.ToString(),
        IFormattable n when value.GetType().IsPrimitive => n.ToString(null, CultureInfo.InvariantCulture),
        _ when Triple(value) is { } t => t,
        _ when Pair(value) is { } p => p,
        ICollection c => $"[{c.Count}]",
        _ => Short(value.GetType().Name)
    };

    private static string? Triple(object value)
    {
        var t = value.GetType();
        return t.GetProperty("X")?.GetValue(value) is double x && t.GetProperty("Y")?.GetValue(value) is double y && t.GetProperty("Z")?.GetValue(value) is double z
            ? $"({F(x)}, {F(y)}, {F(z)})" : null;
    }

    private static string? Pair(object value)
    {
        if (value is System.Runtime.CompilerServices.ITuple { Length: 2 } tuple && tuple[0] is double a && tuple[1] is double b)
            return $"({F(a)}, {F(b)})";
        var t = value.GetType();
        return t.GetProperty("X")?.GetValue(value) is double x && t.GetProperty("Y")?.GetValue(value) is double y ? $"({F(x)}, {F(y)})" : null;
    }

    private static string Short(string typeName) => typeName.Replace("Prismatic", "").Replace("LineArc", "").Replace("2D", "")
        .Replace("Feature", "").Replace("Surface", "").Replace("Curve", "");

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private static string F(double value)
    {
        var rounded = Math.Round(value, 9);
        return (rounded == 0 ? 0 : rounded).ToString("0.#########", CultureInfo.InvariantCulture);
    }
}
