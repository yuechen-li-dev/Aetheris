using System.Globalization;
using System.IO.Compression;
using System.Text;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

/// <summary>One closed mesh as a 3MF core package. Unlike STL it states its unit, millimetres, and keeps shared vertices.</summary>
public static class ThreeMfExporter
{
    public static byte[] Serialize(TriangleMesh mesh, string name)
    {
        if (!TriangleMeshValidator.TryValidateClosed(mesh, out _, out var failure)) throw new InvalidOperationException(failure);
        static string N(double v) => v.ToString("0.########", CultureInfo.InvariantCulture);
        var title = System.Security.SecurityElement.Escape(new string(name.Where(c => !char.IsControl(c)).ToArray()));
        var model = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<model unit=\"millimeter\" xml:lang=\"en-US\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\">\n");
        model.Append($"<metadata name=\"Title\">{title}</metadata><metadata name=\"Application\">Aetheris</metadata>\n<resources><object id=\"1\" type=\"model\" name=\"{title}\"><mesh><vertices>\n");
        foreach (var p in mesh.Positions) model.Append($"<vertex x=\"{N(p.X)}\" y=\"{N(p.Y)}\" z=\"{N(p.Z)}\"/>\n");
        model.Append("</vertices><triangles>\n");
        var t = mesh.TriangleIndices;
        for (var i = 0; i < t.Count; i += 3) model.Append($"<triangle v1=\"{t[i]}\" v2=\"{t[i + 1]}\" v3=\"{t[i + 2]}\"/>\n");
        // The build volume is the positive octant, so the part is placed there and its own coordinates are kept.
        var low = mesh.Positions.Aggregate((a, b) => new Point3D(System.Math.Min(a.X, b.X), System.Math.Min(a.Y, b.Y), System.Math.Min(a.Z, b.Z)));
        model.Append($"</triangles></mesh></object></resources>\n<build><item objectid=\"1\" transform=\"1 0 0 0 1 0 0 0 1 {N(-low.X)} {N(-low.Y)} {N(-low.Z)}\"/></build>\n</model>\n");
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string content)
            {
                var entry = zip.CreateEntry(path, CompressionLevel.Optimal); entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var stream = entry.Open(); stream.Write(new UTF8Encoding(false).GetBytes(content));
            }
            Add("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\"/></Types>");
            Add("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Target=\"/3D/3dmodel.model\" Id=\"rel0\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\"/></Relationships>");
            Add("3D/3dmodel.model", model.ToString());
        }
        return memory.ToArray();
    }
}
