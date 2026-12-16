using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Interchange;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Core.Tests.Brep.Interchange;

public sealed class BrepUsdaTests
{
    public static TheoryData<string> Primitives => ["box", "cylinder", "torus", "sphere"];

    [Theory]
    [MemberData(nameof(Primitives))]
    public void PrimitivesReloadBitForBitAndExportTheSameStep(string kind)
    {
        var body = Primitive(kind);
        var columns = BrepColumnCodec.Encode(body);
        var text = BrepUsda.Write(columns, new BrepUsdaHeader("test", kind));
        Assert.Equal(text, BrepUsda.Write(BrepColumnCodec.Encode(body), new BrepUsdaHeader("test", kind)));

        var document = BrepUsda.Read(text);
        var reloaded = BrepColumnCodec.Decode(document.Columns);
        AssertSameBits(columns, BrepColumnCodec.Encode(reloaded));
        Assert.Equal(Step242Exporter.ExportBody(body).Value, Step242Exporter.ExportBody(reloaded).Value);
        Assert.Equal("1.0", document.Header.FormatVersion);
        Assert.Equal(kind, document.Header.SourceName);
    }

    [Fact]
    public void ChangedGeometryIsRefusedByTheContentHash()
    {
        var text = Write(Primitive("box"));
        var line = text.Split('\n').First(l => l.Contains("aetheris:brep:vertexPoints"));
        // Move the first vertex coordinate by one unit.
        var first = System.Text.RegularExpressions.Regex.Match(line, @"\[(-?[0-9.Ee+-]+),");
        var moved = double.Parse(first.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1d;
        var tampered = text.Replace(line, line.Replace(first.Value, $"[{moved.ToString("R", System.Globalization.CultureInfo.InvariantCulture)},", StringComparison.Ordinal));
        Assert.NotEqual(text, tampered);
        var error = Assert.Throws<InvalidDataException>(() => BrepUsda.Read(tampered));
        Assert.StartsWith("usd-brep-content-mismatch:", error.Message);
    }

    [Fact]
    public void ReorderedAttributesAndWhitespaceStillRead()
    {
        var text = Write(Primitive("cylinder"));
        var lines = text.Split('\n').ToList();
        var edges = lines.FindIndex(l => l.Contains("aetheris:brep:edgeIds"));
        var faces = lines.FindIndex(l => l.Contains("aetheris:brep:faceIds"));
        (lines[edges], lines[faces]) = (lines[faces], lines[edges]);
        var reordered = string.Join("\n", lines.Select(l => l.StartsWith("        custom", StringComparison.Ordinal) ? "\t\t" + l.TrimStart() : l));
        Assert.Equal(BrepUsda.Read(text).ContentSha256, BrepUsda.Read(reordered).ContentSha256);
    }

    [Fact]
    public void BinaryLayersAndOtherMajorVersionsAreRefusedByName()
    {
        Assert.StartsWith("usd-binary-unsupported:", Assert.Throws<InvalidDataException>(() => BrepUsda.Read("PXR-USDC....")).Message);
        var future = Write(Primitive("box")).Replace("string formatVersion = \"1.0\"", "string formatVersion = \"2.0\"", StringComparison.Ordinal);
        Assert.StartsWith("usd-brep-version-unsupported:", Assert.Throws<InvalidDataException>(() => BrepUsda.Read(future)).Message);
    }

    [Fact]
    public void ANewerMinorVersionReadsAndSkipsAttributesItDoesNotKnow()
    {
        var text = Write(Primitive("box"))
            .Replace("string formatVersion = \"1.0\"", "string formatVersion = \"1.4\"", StringComparison.Ordinal)
            .Replace("    def Scope \"AetherisBrep\"\n    {\n", "    def Scope \"AetherisBrep\"\n    {\n        custom token[] aetheris:brep:laterHint = [\"a\", \"b\"]\n", StringComparison.Ordinal);
        var document = BrepUsda.Read(text);
        Assert.Equal("1.4", document.Header.FormatVersion);
        Assert.Equal(6, BrepColumnCodec.Decode(document.Columns).Topology.Faces.Count());
    }

    [Fact]
    public void ADirectionThatIsNotUnitLengthIsAnInvalidFile()
    {
        var columns = BrepColumnCodec.Encode(Primitive("box"));
        var doubles = columns.Doubles("surfaceDoubles");
        // The first surface record starts with its origin; the normal follows.
        var copy = new BrepColumns();
        foreach (var name in columns.Names)
        {
            switch (columns.TypeOf(name))
            {
                case ColumnType.Int: copy.Set(name, columns.Ints(name)); break;
                case ColumnType.Double: copy.Set(name, name == "surfaceDoubles" ? [.. doubles[..3], doubles[3] * 2, doubles[4] * 2, doubles[5] * 2, .. doubles[6..]] : columns.Doubles(name)); break;
                default: copy.Set(name, columns.Strings(name)); break;
            }
        }
        Assert.StartsWith("usd-brep-invalid:", Assert.Throws<InvalidDataException>(() => BrepColumnCodec.Decode(copy)).Message);
    }

    [Fact]
    public void ParserReadsTheConstructsOtherExportersWrite()
    {
        const string layer = """"
            #usda 1.0
            (
                defaultPrim = "Scene"
                doc = """A layer
            comment spanning lines"""
                metersPerUnit = 0.001
            )
            class Scope "Definitions" {
                def Xform "D_0" {
                    custom string aetheris:definitionIdentity = "scene-box:7000:100:3000"
                    def Mesh "Mesh" (prepend apiSchemas = ["MaterialBindingAPI"]) {
                        uniform token subdivisionScheme = "none"
                        point3f[] points = [(0, 0, 0), (0, 100, 0)]
                        normal3f[] normals = [(0, 0, -1), (0, 0, -1)] (interpolation = "vertex")
                        rel material:binding = </Looks/M_0>
                        double3 xformOp:translate.timeSamples = { 0: (0, 0, 0), 1: (1, 0, 0) }
                    }
                }
            }
            over "Scene" { }
            """";
        var parsed = UsdaParser.Parse(layer);
        Assert.Equal("Scene", parsed.Metadata["defaultPrim"]);
        var mesh = parsed.Prims[0].Children[0].Children[0];
        Assert.Equal("Mesh", mesh.Type);
        Assert.Equal(["subdivisionScheme", "points", "normals"], mesh.Attributes.Select(a => a.Name));
        Assert.Equal(2, ((List<object?>)mesh.Attributes[1].Value!).Count);
        Assert.Equal("over", parsed.Prims[1].Specifier);
    }

    [Fact]
    public void StoredExportInputsReproduceNonDefaultOptions()
    {
        var body = Primitive("cylinder");
        var options = new Step242ExportOptions
        {
            ProductName = "Bracket", ProductId = "BR-7", ProductDescription = "line one\nline \"two\"",
            DistanceAccuracyMillimetres = 0.0001, EmitFullCircleTrimmedCurves = true, EmitQualifiedPcurves = false,
            BrepExportPreflightMode = BrepExportPreflightMode.Disabled,
            HeaderMetadata = Step242HeaderMetadata.Deterministic with { Author = "Shop", Organization = "Aetheris" }
        };
        foreach (IReadOnlyList<Step242SemanticPmi>? pmi in new[] { null, Array.Empty<Step242SemanticPmi>() })
        {
            var columns = BrepColumnCodec.Encode(body);
            StepExportInputsCodec.Encode(columns, new StoredStepExport(pmi, options));
            var document = BrepUsda.Read(BrepUsda.Write(columns, new BrepUsdaHeader("test", "cylinder")));
            var inputs = StepExportInputsCodec.Decode(document.Columns)!;
            Assert.Equal(pmi is null, inputs.SemanticPmi is null);
            var direct = Step242Exporter.ExportBody(body, pmi, options);
            Assert.True(direct.IsSuccess, string.Join("\n", direct.Diagnostics.Select(d => d.Message)));
            Assert.Equal(direct.Value, inputs.Export(BrepColumnCodec.Decode(document.Columns)).Value);
        }
    }

    private static string Write(BrepBody body) => BrepUsda.Write(BrepColumnCodec.Encode(body), new BrepUsdaHeader("test", "part"));

    private static BrepBody Primitive(string kind) => (kind switch
    {
        "box" => BrepPrimitives.CreateBox(4d, 6d, 8d),
        "cylinder" => BrepPrimitives.CreateCylinder(3d, 10d),
        "torus" => BrepPrimitives.CreateTorus(10d, 2d),
        _ => BrepPrimitives.CreateSphere(5d)
    }).Value;

    private static void AssertSameBits(BrepColumns expected, BrepColumns actual)
    {
        Assert.Equal(expected.Names, actual.Names);
        foreach (var name in expected.Names)
        {
            switch (expected.TypeOf(name))
            {
                case ColumnType.Int: Assert.Equal(expected.Ints(name), actual.Ints(name)); break;
                case ColumnType.Double:
                    Assert.Equal(expected.Doubles(name).Select(BitConverter.DoubleToInt64Bits), actual.Doubles(name).Select(BitConverter.DoubleToInt64Bits)); break;
                default: Assert.Equal(expected.Strings(name), actual.Strings(name)); break;
            }
        }
    }
}
