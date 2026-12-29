using System.Globalization;
using System.Numerics;
using System.Security;
using System.Text;
using System.Text.Json;
using Aetheris.Cloth3D;
using Aetheris.Humanoid;

namespace Aetheris.Kernel.Firmament.Garment;

public static class GarmentExport
{
    /// <summary>A fitted garment as one sheet, Z up in metres, grouped by panel. Texture coordinates are the flat
    /// cut in metres, so a woven texture runs along the real grain at its real size.</summary>
    public static string Obj(GarmentFit fit)
    {
        var text = new StringBuilder("# Aetheris fitted garment, metres, Z up\n");
        foreach (var p in fit.Positions)
        {
            text.Append(CultureInfo.InvariantCulture, $"v {p.X:0.000000} {p.Y:0.000000} {p.Z:0.000000}\n");
        }
        foreach (var at in fit.Garment.Cloth.Definition.Coordinates)
        {
            text.Append(CultureInfo.InvariantCulture, $"vt {at.X:0.000000} {at.Y:0.000000}\n");
        }
        var cut = fit.Garment.Cloth.Definition.Indices;
        for (int t = 0; t < fit.Mesh.Triangles.Count; t += 3)
        {
            if (t == 0 || fit.PanelOfTriangle[t / 3] != fit.PanelOfTriangle[t / 3 - 1])
            {
                text.Append("g ").Append(fit.Garment.Panels[fit.PanelOfTriangle[t / 3]].Name).Append('\n');
            }
            text.Append(CultureInfo.InvariantCulture, $"f {fit.Mesh.Triangles[t] + 1}/{cut[t] + 1} {fit.Mesh.Triangles[t + 1] + 1}/{cut[t + 1] + 1} {fit.Mesh.Triangles[t + 2] + 1}/{cut[t + 2] + 1}\n");
        }
        return text.ToString();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        IncludeFields = true,
    };

    public static string Artifact(CompiledGarment garment, ClothSnapshot3D? settled = null)
    {
        if (settled is not null)
        {
            ClothState3D.ValidateSnapshot(garment.Cloth, settled);
        }
        return JsonSerializer.Serialize(new
        {
            schema = "aetheris.garment.v1",
            units = "m",
            upAxis = "Z",
            sourceHash = garment.Source.SourceHash,
            sourceIdentity = garment.Source.SourceIdentity,
            figureFits = garment.Source.FigureFits,
            posing = garment.Source.Posing,
            transition = garment.Source.Transition,
            contentKey = garment.Cloth.ContentKey,
            definition = garment.Cloth.Definition,
            panels = garment.Panels,
            seams = garment.Source.Stitches,
            settled,
        }, JsonOptions);
    }

    public static string Obj(CompiledGarment garment, ClothSnapshot3D? settled = null)
    {
        if (settled is not null)
        {
            ClothState3D.ValidateSnapshot(garment.Cloth, settled);
        }
        var positions = settled?.Positions ?? garment.Cloth.Definition.InitialPositions;
        var result = new StringBuilder("# Aetheris garment; metres; Z up; source=" + garment.Source.SourceHash + "\n");
        foreach (var point in positions)
        {
            result.AppendLine(FormattableString.Invariant($"v {point.X:R} {point.Y:R} {point.Z:R}"));
        }
        foreach (var point in garment.Cloth.Definition.Coordinates)
        {
            result.AppendLine(FormattableString.Invariant($"vt {point.X:R} {point.Y:R}"));
        }
        foreach (var panel in garment.Panels)
        {
            result.AppendLine("g " + panel.Identity.Replace('.', '_'));
            for (int face = panel.IndexStart; face < panel.IndexStart + panel.IndexCount; face += 3)
            {
                int a = garment.Cloth.Definition.Indices[face] + 1;
                int b = garment.Cloth.Definition.Indices[face + 1] + 1;
                int c = garment.Cloth.Definition.Indices[face + 2] + 1;
                result.AppendLine($"f {a}/{a} {b}/{b} {c}/{c}");
            }
        }
        return result.ToString();
    }

    public static string BodyObj(HumanoidGameplayBody body,
        IReadOnlyList<Aetheris.Kernel.Core.Math.Point3D>? positions = null)
    {
        var result = new StringBuilder("# Antonia gameplay body; metres; Z up. Preserve its source attribution.\n");
        foreach (var point in positions ?? body.Surface.Vertices.Select(vertex => vertex.Position).ToArray())
        {
            result.AppendLine(FormattableString.Invariant($"v {point.X / 1000:R} {point.Y / 1000:R} {point.Z / 1000:R}"));
        }
        foreach (var face in body.Surface.Faces)
        {
            result.AppendLine($"f {face.A + 1} {face.B + 1} {face.C + 1}");
        }
        return result.ToString();
    }

    public static string PatternsSvg(CompiledGarment garment)
    {
        return GarmentPatternPreview.Svg(garment.Source);
    }

    public static string Usd(CompiledGarment garment, ClothSnapshot3D? settled = null)
    {
        if (settled is not null)
        {
            ClothState3D.ValidateSnapshot(garment.Cloth, settled);
        }
        var positions = settled?.Positions ?? garment.Cloth.Definition.InitialPositions;
        var result = new StringBuilder("#usda 1.0\n(\n    upAxis = \"Z\"\n    metersPerUnit = 1\n)\n");
        result.AppendLine("def Xform \"Garment\" {\n    custom string sourceHash = \"" + garment.Source.SourceHash + "\"");
        foreach (var panel in garment.Panels)
        {
            result.AppendLine("    def Mesh \"" + panel.Identity.Replace('.', '_') + "\" {");
            result.AppendLine("        uniform token subdivisionScheme = \"none\"\n        uniform bool doubleSided = true");
            result.AppendLine("        point3f[] points = [" + string.Join(", ", positions.Skip(panel.VertexStart).Take(panel.VertexCount).Select(Point)) + "]");
            result.AppendLine("        int[] faceVertexCounts = [" + string.Join(", ", Enumerable.Repeat(3, panel.IndexCount / 3)) + "]");
            result.AppendLine("        int[] faceVertexIndices = [" + string.Join(", ", garment.Cloth.Definition.Indices.Skip(panel.IndexStart).Take(panel.IndexCount).Select(index => index - panel.VertexStart)) + "]");
            result.AppendLine("        color3f[] primvars:displayColor = [(0.1, 0.22, 0.38)]\n    }");
        }
        result.AppendLine("}");
        return result.ToString();
    }

    private static string Point(Vector3 point) => FormattableString.Invariant($"({point.X:R}, {point.Y:R}, {point.Z:R})");
    private static string Escape(string value) => SecurityElement.Escape(value) ?? "";
}
