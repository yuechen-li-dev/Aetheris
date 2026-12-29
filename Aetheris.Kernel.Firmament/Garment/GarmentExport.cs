using System.Globalization;
using System.Numerics;
using System.Text;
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
        foreach (var at in fit.Garment.Cut.Coordinates)
        {
            text.Append(CultureInfo.InvariantCulture, $"vt {at.X:0.000000} {at.Y:0.000000}\n");
        }
        var cut = fit.Garment.Cut.Indices;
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

    /// <summary>The fitted garment as one mesh, metres, Z up, with the flat cut as its texture coordinates.</summary>
    public static string Usd(GarmentFit fit)
    {
        var cut = fit.Garment.Cut;
        var text = new StringBuilder("#usda 1.0\n(\n    defaultPrim = \"Garment\"\n    upAxis = \"Z\"\n    metersPerUnit = 1\n)\n");
        text.Append("def Mesh \"Garment\" {\n    uniform token subdivisionScheme = \"none\"\n    uniform bool doubleSided = true\n");
        text.Append("    point3f[] points = [").AppendJoin(", ", fit.Positions.Select(p =>
            FormattableString.Invariant($"({p.X:0.000000}, {p.Y:0.000000}, {p.Z:0.000000})"))).Append("]\n");
        text.Append("    int[] faceVertexCounts = [").AppendJoin(", ", Enumerable.Repeat(3, fit.Mesh.Triangles.Count / 3)).Append("]\n");
        text.Append("    int[] faceVertexIndices = [").AppendJoin(", ", fit.Mesh.Triangles).Append("]\n");
        text.Append("    texCoord2f[] primvars:st = [").AppendJoin(", ", cut.Indices.Select(index =>
            FormattableString.Invariant($"({cut.Coordinates[index].X:0.000000}, {cut.Coordinates[index].Y:0.000000})"))).Append("] (\n        interpolation = \"faceVarying\"\n    )\n");
        for (int p = 0; p < fit.Garment.Panels.Length; p++)
        {
            var panel = fit.Garment.Panels[p];
            text.Append("    def GeomSubset \"").Append(panel.Identity.Replace('.', '_')).Append("\" {\n        uniform token elementType = \"face\"\n        uniform token familyName = \"panel\"\n        int[] indices = [")
                .AppendJoin(", ", Enumerable.Range(panel.IndexStart / 3, panel.IndexCount / 3)).Append("]\n    }\n");
        }
        return text.Append("}\n").ToString();
    }
}
