using System.Buffers.Binary;
using System.Text.Json;
using System.Numerics;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class AssemblyGlbExportTests
{
    [Fact]
    public void SharedMeshesHierarchySharpNormalsAndWorldFramesSurviveBinaryLowering()
    {
        var compilation = Compile("two-link-arm-usd.firmament");
        var pose = AssemblyKinematics.Evaluate(compilation.Ir!, new Dictionary<string, double> { ["Shoulder"] = 35, ["Elbow"] = 65 });
        var mesh = AssemblyDisplayMeshExporter.Export(compilation, pose: pose);
        var bytes = AssemblyGlbExporter.Serialize(mesh);
        Assert.Equal(bytes, AssemblyGlbExporter.Serialize(mesh));
        var (json, binary) = Read(bytes); using var document = json;
        var root = json.RootElement;
        Assert.Equal(mesh.Definitions.Count, root.GetProperty("meshes").GetArrayLength());
        Assert.Equal(mesh.Occurrences.Count + 1, root.GetProperty("nodes").GetArrayLength());
        var nodes = root.GetProperty("nodes").EnumerateArray().ToArray();
        var byName = nodes.Select((n, i) => (n, i)).ToDictionary(p => p.n.GetProperty("name").GetString()!, p => p.i);
        double[] World(int index)
        {
            var local = nodes[index].GetProperty("matrix").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            var parent = Enumerable.Range(0, nodes.Length).Where(i => nodes[i].TryGetProperty("children", out var c) && c.EnumerateArray().Any(v => v.GetInt32() == index)).ToArray();
            return parent.Length == 0 ? local : Multiply(local, World(Assert.Single(parent)));
        }
        foreach (var o in mesh.Occurrences)
        {
            var world = World(byName[o.Path]);
            var source = Transform3D.FromRowMajor(o.Transform).Apply(new Point3D(11, 22, 33));
            var p = new[] { 11d, 22, 33, 1 };
            var actual = Enumerable.Range(0, 3).Select(c => Enumerable.Range(0, 4).Sum(r => p[r] * world[r * 4 + c])).ToArray();
            Assert.Equal(source.X * .001, actual[0], 10); Assert.Equal(source.Z * .001, actual[1], 10); Assert.Equal(-source.Y * .001, actual[2], 10);
        }
        foreach (var (d, index) in mesh.Definitions.OrderBy(d => d.Id, StringComparer.Ordinal).Select((d, i) => (d, i)))
        {
            var attributes = root.GetProperty("meshes")[index].GetProperty("primitives")[0].GetProperty("attributes");
            foreach (var (name, source) in new[] { ("POSITION", d.Positions), ("NORMAL", d.Normals) })
            {
                var accessor = root.GetProperty("accessors")[attributes.GetProperty(name).GetInt32()];
                var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
                var offset = view.GetProperty("byteOffset").GetInt32();
                Assert.Equal(source.Length / 3, accessor.GetProperty("count").GetInt32());
                for (var i = 0; i < source.Length; i++) Assert.Equal((float)source[i], BitConverter.ToSingle(binary, offset + i * 4));
            }
        }
    }

    [Fact]
    public void PbrAndTextureBytesAreEmbeddedWithExplicitUvs()
    {
        var mesh = Triangle();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a3ioAAAAASUVORK5CYII=");
        var appearance = new AssemblyGlbAppearance(new(.2,.3,.4,.6,.7), [0,0,1,0,0,1], png, "image/png");
        var (json, binary) = Read(AssemblyGlbExporter.Serialize(mesh, new Dictionary<string, AssemblyGlbAppearance> { ["triangle"] = appearance }));
        using var document = json; var root = json.RootElement;
        var image = root.GetProperty("images")[0]; Assert.False(image.TryGetProperty("uri", out _));
        var view = root.GetProperty("bufferViews")[image.GetProperty("bufferView").GetInt32()];
        Assert.Equal(png, binary.Skip(view.GetProperty("byteOffset").GetInt32()).Take(view.GetProperty("byteLength").GetInt32()));
        var pbr = root.GetProperty("materials")[0].GetProperty("pbrMetallicRoughness");
        Assert.Equal(.6, pbr.GetProperty("metallicFactor").GetDouble()); Assert.Equal(.7, pbr.GetProperty("roughnessFactor").GetDouble());
        Assert.Equal(.2, pbr.GetProperty("baseColorFactor")[0].GetDouble());
        Assert.False(root.GetProperty("buffers")[0].TryGetProperty("uri", out _));
    }

    [Fact]
    public void PlanetaryPreviewPlansPreserveEveryFaceAndDoNotReplaceTheExportMesh()
    {
        using var session = new FirmamentCompilationSession();
        var compilation = session.CompileFile(FirmamentCorpusHarness.ResolveFixtureFullPath(
            "fixtures/Canonical/AssemblyInterfaces/planetary-engagement.firmament"));
        var preview = session.ExportDisplayMesh(compilation, planPrisms: true);
        var export = session.ExportDisplayMesh(compilation);
        Assert.Equal(3, preview.Definitions.Count);
        foreach (var plan in preview.Definitions)
        {
            var original = export.Definitions.Single(d => d.Id == plan.Id);
            Assert.Null(original.Prism);
            Assert.NotNull(plan.Prism);
            Assert.Equal(original.Ranges!.Select(r => r.FaceId).Order(), plan.Ranges!.Select(r => r.FaceId).Order());
            Assert.Equal(plan.Prism.Columns.Length / 4, plan.Ranges!.Skip(2).Sum(r => r.TriangleCount / 2 + 1));
            // A straight rim edge may gain a sample in the full mesh; the plan's caps are meshed alone and keep the rim.
            Assert.InRange(plan.Ranges!.Sum(r => r.TriangleCount * 3) / (double)original.Indices.Length, 0.98, 1.0);
        }
    }

    [Fact]
    public void PlanetaryGlbHasClosedOutwardWheelsAndRoundAnnulus()
    {
        var compilation = Compile("planetary-engagement.firmament");
        Assert.True(compilation.IsSuccess, string.Join("\n", compilation.Diagnostics));
        var (json, bytes) = Read(AssemblyGlbExporter.Export(compilation));
        using var document = json;
        var root = json.RootElement;
        var wheels = root.GetProperty("nodes").EnumerateArray().Where(n => n.TryGetProperty("mesh", out _)).ToArray();
        Assert.Equal(5, wheels.Length);
        var meshes = wheels.Select(n => n.GetProperty("mesh").GetInt32()).Distinct().ToArray();
        Assert.Equal(3, meshes.Length);
        var rims = 0;
        foreach (var mesh in meshes)
        {
            var primitive = Assert.Single(root.GetProperty("meshes")[mesh].GetProperty("primitives").EnumerateArray());
            var attributes = primitive.GetProperty("attributes");
            var positions = Vectors(attributes.GetProperty("POSITION"));
            var normals = Vectors(attributes.GetProperty("NORMAL"));
            var (start, count) = Accessor(primitive.GetProperty("indices"), 5125);
            var indices = Enumerable.Range(0, count).Select(i => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(start + i * 4))).ToArray();
            // Hard edges split normals. Require identical exported float positions across
            // seams, without rounding or a distance-based weld that could hide cracks.
            var vertices = positions.Distinct().Select((point, id) => (point, id)).ToDictionary(p => p.point, p => p.id);
            var edges = new HashSet<(int, int)>();
            double volume6 = 0;
            for (var i = 0; i < indices.Length; i += 3)
            {
                var ia = indices[i]; var ib = indices[i + 1]; var ic = indices[i + 2];
                var a = positions[ia]; var b = positions[ib]; var c = positions[ic];
                var cross = Vector3.Cross(b - a, c - a);
                Assert.True(Vector3.Dot(cross, normals[ia] + normals[ib] + normals[ic]) > 0, $"Mesh {mesh}, triangle {i / 3} has zero area or inverted normals");
                // Every tooth is a straight extrusion. Its flank normals must stay
                // perpendicular to the shaft even at the involute base circle.
                if (a.Z != b.Z || b.Z != c.Z)
                    Assert.InRange(float.Abs(Vector3.Normalize(cross).Z), 0, 1e-5f);
                volume6 += Vector3.Dot(a, cross);
                Add(a, b); Add(b, c); Add(c, a);
            }
            Assert.True(volume6 > 0);
            foreach (var (from, to) in edges)
                Assert.True(edges.Contains((to, from)), $"Mesh {mesh} is open at {from}->{to}");

            // Worst chord error, including the wraparound interval, on the 138 mm OD.
            var angles = vertices.Keys.Where(p => double.Abs(double.Hypot(p.X, p.Y) - 69) < 1e-5)
                .Select(p => double.Atan2(p.Y, p.X)).Distinct().Order().ToArray();
            if (angles.Length == 0) continue;
            rims++;
            var gap = angles.Zip(angles.Skip(1).Append(angles[0] + double.Tau), (a, b) => b - a).Max();
            Assert.InRange(69 * (1 - double.Cos(gap / 2)), 0, .01001);

            void Add(Vector3 from, Vector3 to) =>
                Assert.True(edges.Add((vertices[from], vertices[to])), $"Mesh {mesh} repeats directed edge {from}->{to}");
        }
        Assert.Equal(1, rims);

        (int Start, int Count) Accessor(JsonElement id, int type)
        {
            var accessor = root.GetProperty("accessors")[id.GetInt32()];
            Assert.Equal(type, accessor.GetProperty("componentType").GetInt32());
            var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
            var offset = accessor.TryGetProperty("byteOffset", out var local) ? local.GetInt32() : 0;
            return (view.GetProperty("byteOffset").GetInt32() + offset, accessor.GetProperty("count").GetInt32());
        }

        Vector3[] Vectors(JsonElement id)
        {
            var (start, count) = Accessor(id, 5126);
            float At(int index) => BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(start + index * 4));
            return Enumerable.Range(0, count).Select(i => new Vector3(At(3 * i), At(3 * i + 1), At(3 * i + 2))).ToArray();
        }
    }

    [Fact]
    public void InvalidHierarchyUnitsNormalsIndicesAndAppearanceFailExplicitly()
    {
        var mesh = Triangle(); var d = mesh.Definitions[0]; var o = mesh.Occurrences[0];
        Assert.Throws<InvalidOperationException>(() => AssemblyGlbExporter.Serialize(mesh with { Units = "m" }));
        Assert.Throws<InvalidOperationException>(() => AssemblyGlbExporter.Serialize(mesh with { Occurrences = [o with { ParentId = o.Id }] }));
        Assert.Throws<InvalidOperationException>(() => AssemblyGlbExporter.Serialize(mesh with { Occurrences = [o with { ParentId = "missing" }] }));
        Assert.Throws<InvalidOperationException>(() => AssemblyGlbExporter.Serialize(mesh with { Definitions = [d with { Indices = [0,1,3] }] }));
        Assert.Throws<InvalidOperationException>(() => AssemblyGlbExporter.Serialize(mesh with { Definitions = [d with { Normals = new double[9] }] }));
        Assert.Throws<InvalidOperationException>(() => AssemblyGlbExporter.Serialize(mesh, new Dictionary<string, AssemblyGlbAppearance> { ["missing"] = new() }));
        Assert.Throws<InvalidOperationException>(() => AssemblyGlbExporter.Serialize(mesh, new Dictionary<string, AssemblyGlbAppearance> { ["triangle"] = new(new(Roughness: double.NaN)) }));
        Assert.Throws<InvalidOperationException>(() => AssemblyGlbExporter.Serialize(mesh, new Dictionary<string, AssemblyGlbAppearance> { ["triangle"] = new(BaseColorTexture: [1,2,3], TextureMimeType: "image/png") }));
    }

    [Trait("Category", "Slow")]
    [Theory]
    [InlineData("IndustrialAtlas/atlas-industrial.firmament")]
    [InlineData("GuitarX0/guitar.firmasm")]
    public void PresentationWitnessUsesRealDisplayPath(string path)
    {
        var fullPath = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/AssemblyInterfaces/" + path);
        var compilation = path.EndsWith(".firmasm", StringComparison.Ordinal)
            ? new FirmamentAssemblyDocumentCompiler().CompileFile(fullPath).Compilation : new AssemblyM1Pipeline().CompileFile(fullPath);
        Assert.True(compilation.IsSuccess, string.Join("\n", compilation.Diagnostics));
        var display = AssemblyDisplayMeshExporter.Export(compilation);
        var (json, _) = Read(AssemblyGlbExporter.Serialize(display)); using var document = json;
        Assert.Equal(display.Definitions.Count, json.RootElement.GetProperty("meshes").GetArrayLength());
        Assert.Equal(display.Occurrences.Count + 1, json.RootElement.GetProperty("nodes").GetArrayLength());
        Assert.True(display.Definitions.Count > 20); Assert.True(display.Occurrences.Count > 50);
    }

    [Fact]
    public void IndustrialExportPreservesSourceOwnedOccurrenceMaterials()
    {
        var compilation = Compile("IndustrialAtlas/atlas-industrial.firmament");
        Assert.True(compilation.IsSuccess, string.Join("\n", compilation.Diagnostics));
        var (json, _) = Read(AssemblyGlbExporter.Export(compilation));
        using var document = json;
        var root = document.RootElement;
        foreach (var instance in compilation.Ir!.Instances.Where(instance => instance.Kind == AssemblyInstanceKind.Part))
        {
            var node = root.GetProperty("nodes").EnumerateArray().Single(node => node.GetProperty("name").GetString() == instance.Path.ToString());
            var mesh = root.GetProperty("meshes")[node.GetProperty("mesh").GetInt32()];
            var material = root.GetProperty("materials")[mesh.GetProperty("primitives")[0].GetProperty("material").GetInt32()];
            var pbr = material.GetProperty("pbrMetallicRoughness");
            Assert.Equal(instance.Appearance!.Preview.Red, pbr.GetProperty("baseColorFactor")[0].GetDouble());
            Assert.Equal(instance.Appearance.Preview.Metallic, pbr.GetProperty("metallicFactor").GetDouble());
            Assert.Equal(instance.Appearance.Preview.Roughness, pbr.GetProperty("roughnessFactor").GetDouble());
        }
    }

    private static AssemblyM1CompilationResult Compile(string path) => new AssemblyM1Pipeline().CompileFile(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/AssemblyInterfaces/" + path));
    private static AssemblyDisplayMeshDocument Triangle() => new("aetheris/assembly-display-mesh/1", "Triangle", "mm",
        [new("d", "triangle", [0,0,0,10,0,0,0,10,0], [0,0,1,0,0,1,0,0,1], [0,1,2])],
        [new("o", "Triangle", null, "d", Transform3D.Identity.ToRowMajor())]);
    private static (JsonDocument, byte[]) Read(byte[] bytes)
    {
        Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal((uint)bytes.Length, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
        var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));
        Assert.Equal(0, length % 4); Assert.Equal(0x4E4F534Au, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)));
        Assert.Equal(0x004E4942u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24 + length)));
        return (JsonDocument.Parse(bytes.AsMemory(20, length)), bytes[(28 + length)..]);
    }
    private static double[] Multiply(double[] a, double[] b) => Enumerable.Range(0, 16).Select(i => Enumerable.Range(0, 4).Sum(k => a[i / 4 * 4 + k] * b[k * 4 + i % 4])).ToArray();
}
