using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using System.Text.RegularExpressions;

namespace Aetheris.Kernel.Core.Tests.Step242;

public sealed class Step242AssemblyProductStructureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LinkedBrep_PreservesLocalSolidAndPlacedChildren(bool reverse)
    {
        double[] identity = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1];
        double[] moved = [1,0,0,0, 0,1,0,0, 0,0,1,0, 7,0,0,1];
        var source = Step242AssemblyExporter.Export(new("Root", "root",
            [new("base", "Base", BrepPrimitives.CreateBox(3,4,5).Value),
             new("pin", "Pin", BrepPrimitives.CreateBox(1,1,1).Value)], [
            new("root", "Root", null, null, identity),
            new("base-use", "Carrier", "root", "base", identity),
            new("pin-use", "Peg", "base-use", "pin", moved)
        ])).Value;
        var last = Regex.Matches(source, @"#(\d+)=").Max(m => int.Parse(m.Groups[1].Value));
        // Keep each shape frame. Move only its geometry into a related representation.
        var linked = Regex.Replace(source, @"#(\d+)=SHAPE_REPRESENTATION\(([^\r\n]*?),\((#\d+)\),(#\d+)\);", match =>
        {
            var frame = int.Parse(match.Groups[1].Value);
            var solid = ++last;
            var pair = reverse ? $"#{solid},#{frame}" : $"#{frame},#{solid}";
            return $"#{frame}=SHAPE_REPRESENTATION({match.Groups[2].Value},(),{match.Groups[4].Value});\r\n" +
                $"#{solid}=ADVANCED_BREP_SHAPE_REPRESENTATION('',({match.Groups[3].Value}),{match.Groups[4].Value});\r\n" +
                $"#{++last}=SHAPE_REPRESENTATION_RELATIONSHIP('','',{pair});";
        });
        Assert.NotEqual(source, linked);
        linked = linked.Insert(linked.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"#{++last}=SHELL_BASED_SURFACE_MODEL('',());\r\n");
        var imported = Step242AssemblyImporter.ImportForWorkspace(linked);
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Diagnostics.Select(d => d.Message)));
        Assert.Contains(imported.Diagnostics, d => d.Source == "Importer.Assembly.SurfaceModelsNotImported");
        var structure = imported.Value;
        Assert.Equal(2, structure.Definitions.Count(d => d.Geometry is not null));
        Assert.Null(structure.Definitions.Single(d => d.StableId == "base").Geometry);
        var children = structure.Occurrences.Where(o => o.ParentStableId == "base-use").ToArray();
        Assert.Equal(2, children.Length);
        Assert.Equal(identity, children.Single(o => o.DefinitionStableId.StartsWith("base/body:", StringComparison.Ordinal)).LocalTransform);
        Assert.Equal(moved, children.Single(o => o.DefinitionStableId == "pin").LocalTransform);

        var inspection = Step242AssemblyImporter.OpenInspection(linked);
        Assert.True(inspection.IsSuccess);
        Assert.Equal(2, inspection.Value.Parts.Count);
        Assert.Equal(3, inspection.Value.Occurrences.Count);
        Assert.Equal(moved, inspection.Value.Occurrences.Single(o => o.DefinitionStableId == "pin").LocalTransform);
        foreach (var part in inspection.Value.Parts)
        {
            Assert.Equal(6, part.Faces);
            Assert.Equal(12 * 6, part.Lines.Length);
            Assert.Equal(6, inspection.Value.Materialize(part.Id).Value.Topology.Faces.Count());
            var packet = inspection.Value.Packet(part.Id);
            Assert.DoesNotContain("PRODUCT_DEFINITION", packet.Entities);
            Assert.Equal(6, packet.Materialize().Value.Topology.Faces.Count());
        }
    }

    [Fact]
    public void ProductWithTwoRigidRoots_PromotesBodiesUnderEachRepeatedOccurrence()
    {
        var body = BrepPrimitives.CreateBox(2, 3, 4).Value;
        double[] identity = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1];
        double[] moved = [1,0,0,0, 0,1,0,0, 0,0,1,0, 20,0,0,1];
        var exported = Step242AssemblyExporter.Export(new("Root", "root", [new("multi", "Multi", body)], [
            new("root", "Root", null, null, identity),
            new("first", "First", "root", "multi", identity),
            new("second", "Second", "root", "multi", moved)
        ])).Value;
        var rigidRoot = Regex.Match(exported, @"#(?<id>\d+)=MANIFOLD_SOLID_BREP\('[^']*',#(?<shell>\d+)\);");
        Assert.True(rigidRoot.Success);
        var maxId = Regex.Matches(exported, @"#(?<id>\d+)=").Select(match => int.Parse(match.Groups["id"].Value)).Max();
        var representation = Regex.Match(exported, $@"#\d+=SHAPE_REPRESENTATION\([^\r\n]*\(#{rigidRoot.Groups["id"].Value}\)[^\r\n]*;");
        Assert.True(representation.Success);
        exported = exported.Replace(representation.Value,
            representation.Value.Replace($"(#{rigidRoot.Groups["id"].Value})", $"(#{rigidRoot.Groups["id"].Value},#{maxId + 1})", StringComparison.Ordinal), StringComparison.Ordinal);
        exported = exported.Insert(exported.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#{maxId + 1}=MANIFOLD_SOLID_BREP('Additional',#{rigidRoot.Groups["shell"].Value});\r\n");

        var imported = Step242AssemblyImporter.Import(exported);

        Assert.True(imported.IsSuccess, string.Join("; ", imported.Diagnostics.Select(item => item.Message)));
        Assert.Equal(2, imported.Value.Definitions.Count(item => item.Geometry is not null));
        Assert.Equal(4, imported.Value.Occurrences.Count(item => item.DefinitionStableId.StartsWith("multi/body:", StringComparison.Ordinal)));
        Assert.Equal(2, imported.Value.Occurrences.Count(item => item.DefinitionStableId == "multi"));
        Assert.All(imported.Value.Occurrences.Where(item => item.DefinitionStableId.StartsWith("multi/body:", StringComparison.Ordinal)),
            occurrence => Assert.Contains(imported.Value.Occurrences, parent => parent.StableId == occurrence.ParentStableId));
        Assert.Equal(2, imported.Value.Occurrences.Where(item => item.DefinitionStableId.StartsWith("multi/body:", StringComparison.Ordinal))
            .Select(item => item.DefinitionStableId).Distinct().Count());
    }

    [Fact]
    public void InspectionReuseRequiresTheEntireOrderedGraphEvenWhenTheChordsMatch()
    {
        var step = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(2, 3, 4).Value).Value;
        var end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        var data = step[(step.IndexOf("DATA;", StringComparison.Ordinal) + 5)..end];
        string Copy(int offset) => Regex.Replace(data, @"#(\d+)", m => $"#{offset + int.Parse(m.Groups[1].Value)}");
        // Flip a face sense in a third graph. Endpoints, outlines, names and face counts stay identical.
        var changed = new Regex(@"(ADVANCED_FACE\([^\r\n;]*,)\.([TF])\.\)").Replace(Copy(20000),
            m => m.Groups[1].Value + (m.Groups[2].Value == "T" ? ".F.)" : ".T.)"), 1);
        Assert.NotEqual(Copy(20000), changed);
        var index = Step242AssemblyImporter.OpenInspection(step.Insert(end, Copy(10000) + changed)).Value;
        var parts = index.Parts.OrderBy(p => p.Root).ToArray();
        Assert.Equal(3, parts.Length);
        Assert.Equal(parts[0].Lines, parts[2].Lines);
        Assert.Null(parts[0].EquivalentTo);
        Assert.Equal(parts[0].Id, parts[1].EquivalentTo);
        Assert.Null(parts[2].EquivalentTo);
        Assert.NotEqual(index.Packet(parts[0].Id).Root, index.Packet(parts[1].Id).Root);
        Assert.True(index.Packet(parts[1].Id).Materialize().IsSuccess);
    }

    [Fact]
    public void IsolatedPacketsPreserveSourceUnitsAndStableBodyOrder()
    {
        var step = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(2, 3, 4).Value).Value
            .Replace("SI_UNIT(.MILLI.,.METRE.)", "SI_UNIT($,.METRE.)", StringComparison.Ordinal);
        var shell = Regex.Match(step, @"MANIFOLD_SOLID_BREP\('[^']*',#(?<shell>\d+)\)").Groups["shell"].Value;
        var extra = $"#90003=MANIFOLD_SOLID_BREP('Third',#{shell});\n#90002=MANIFOLD_SOLID_BREP('Second',#{shell});\n";
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), extra);
        var assembly = Step242AssemblyImporter.Import(step).Value;
        Assert.Equal("Second", assembly.Definitions[1].Name);
        Assert.Equal("Third", assembly.Definitions[2].Name);
        var index = Step242AssemblyImporter.OpenInspection(step).Value;
        foreach (var definition in assembly.Definitions)
        {
            var packet = index.Packet(definition.StableId);
            Assert.Equal(1000d, packet.MillimetresPerUnit);
            Assert.Equal(definition.RigidRootEntityId, packet.Root);
            Assert.Equal(Step242Exporter.ExportBody(definition.Geometry!).Value,
                Step242Exporter.ExportBody(packet.Materialize().Value).Value);
        }
        var invalid = step.Replace($"'Second',#{shell}", "'Second',#98765", StringComparison.Ordinal)
            .Replace($"'Third',#{shell}", "'Third',#98766", StringComparison.Ordinal);
        var refused = Step242AssemblyImporter.Import(invalid);
        Assert.False(refused.IsSuccess);
        Assert.Contains("#90002", refused.Diagnostics[0].Message);
    }

    [Fact]
    public void FlatMultipleRigidRoots_RecoversSyntheticAssemblyWithoutUnion()
    {
        var step = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(2, 3, 4).Value).Value;
        var root = Regex.Match(step, @"MANIFOLD_SOLID_BREP\('[^']*',#(?<shell>\d+)\)");
        Assert.True(root.Success);
        var maxId = Regex.Matches(step, @"#(?<id>\d+)=").Select(match => int.Parse(match.Groups["id"].Value)).Max();
        var second = $"#{maxId + 1}=MANIFOLD_SOLID_BREP('Second',#{root.Groups["shell"].Value});\r\n";
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), second);

        var imported = Step242AssemblyImporter.Import(step);

        Assert.True(imported.IsSuccess, string.Join("; ", imported.Diagnostics.Select(item => item.Message)));
        Assert.Equal("RecoveredMultiBodyAssembly", imported.Value.Provenance);
        Assert.Equal(2, imported.Value.Definitions.Count);
        Assert.Equal(2, imported.Value.Occurrences.Count);
        Assert.Contains(imported.Value.Definitions, definition => definition.Name == "Second");
        Assert.All(imported.Value.Definitions, definition => Assert.NotNull(definition.Geometry));
        Assert.All(imported.Value.Definitions, definition => Assert.Single(definition.Geometry!.Topology.Bodies));
        Assert.False(Step242Importer.ImportBody(step).IsSuccess);
    }

    [Fact]
    public void RepeatedProductLabels_KeepDefinitionReferencesAndGeometryDistinct()
    {
        var small = BrepPrimitives.CreateBox(2, 2, 2).Value;
        var large = BrepPrimitives.CreateBox(4, 2, 2).Value;
        double[] identity = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1];
        var step = Step242AssemblyExporter.Export(new("Root", "root",
            [new("def:small", "Body", small), new("def:large", "Body", large)], [
                new("root", "Root", null, null, identity),
                new("first", "First", "root", "def:small", identity),
                new("second", "Second", "root", "def:large", identity)
            ])).Value;
        step = step.Replace("PRODUCT('def:small',", "PRODUCT('Body',", StringComparison.Ordinal)
            .Replace("PRODUCT('def:large',", "PRODUCT('Body',", StringComparison.Ordinal);
        Assert.Equal(2, Count(step, "PRODUCT('Body',"));

        var imported = Step242AssemblyImporter.Import(step);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(item => item.Message)));
        var parts = imported.Value.Definitions.Where(item => item.Geometry is not null)
            .ToDictionary(item => item.StableId, StringComparer.Ordinal);
        var first = parts[imported.Value.Occurrences.Single(item => item.StableId == "first").DefinitionStableId];
        var second = parts[imported.Value.Occurrences.Single(item => item.StableId == "second").DefinitionStableId];
        Assert.Equal(2, parts.Count);
        Assert.Equal("Body", first.Name);
        Assert.Equal("Body", second.Name);
        Assert.NotEqual(first.ProductDefinitionEntityId, second.ProductDefinitionEntityId);
        Assert.NotEqual(first.GeometrySha256, second.GeometrySha256);
    }

    [Fact]
    public void MissingOccurrenceTransform_FailsWithIdentifiedOccurrence()
    {
        var body = BrepPrimitives.CreateBox(1, 1, 1).Value;
        double[] identity = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1];
        var exported = Step242AssemblyExporter.Export(new("Root", "root", [new("part", "Part", body)], [
            new("root", "Root", null, null, identity), new("child", "Child", "root", "part", identity)
        ])).Value;
        var broken = exported.Replace("CONTEXT_DEPENDENT_SHAPE_REPRESENTATION(", "UNSUPPORTED_CONTEXT_SHAPE(", StringComparison.Ordinal);

        var imported = Step242AssemblyImporter.Import(broken);

        Assert.False(imported.IsSuccess);
        Assert.Contains(imported.Diagnostics, diagnostic => diagnostic.Source == "Importer.Assembly.MissingOccurrenceTransform"
            && diagnostic.Message.Contains("child", StringComparison.Ordinal));
    }

    [Fact]
    public void RepeatedDefinition_RoundTripsOccurrencesTransformsAndExactGeometry()
    {
        var body = BrepPrimitives.CreateBox(4, 6, 8).Value;
        var identity = new double[] { 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 };
        var translated = new double[] { 1,0,0,0, 0,1,0,0, 0,0,1,0, 25,5,0,1 };
        var model = new Step242AssemblyExportModel("BoltArray", "root", [new("def:bolt", "Bolt", body)], [
            new("root", "BoltArray", null, null, identity),
            new("bolt-1", "Bolt 1", "root", "def:bolt", identity),
            new("bolt-2", "Bolt 2", "root", "def:bolt", translated)
        ]);

        var first = Step242AssemblyExporter.Export(model);
        var second = Step242AssemblyExporter.Export(model);

        Assert.True(first.IsSuccess, string.Join(Environment.NewLine, first.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal(first.Value, second.Value);
        Assert.EndsWith("\r\n", first.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", first.Value.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(1, Count(first.Value, "MANIFOLD_SOLID_BREP("));
        Assert.Equal(2, Count(first.Value, "NEXT_ASSEMBLY_USAGE_OCCURRENCE("));

        var imported = Step242AssemblyImporter.Import(first.Value);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal("root", imported.Value.RootDefinitionStableId);
        Assert.Equal(2, imported.Value.Occurrences.Count);
        Assert.Single(imported.Value.Definitions, definition => definition.StableId == "def:bolt" && definition.Geometry is not null);
        Assert.Equal(25, imported.Value.Occurrences.Single(occurrence => occurrence.StableId == "bolt-2").LocalTransform[12], 8);

        // AP242 occurrence transforms relate the child representation to its parent.
        // A parent-first relationship appears correct to Aetheris' own importer but causes
        // standards-compliant CAD viewers to apply the inverse translation.
        var childRepresentation = imported.Value.Definitions.Single(definition => definition.StableId == "def:bolt").RepresentationEntityId;
        var parentRepresentation = imported.Value.Definitions.Single(definition => definition.StableId == "root").RepresentationEntityId;
        Assert.Contains($"(REPRESENTATION_RELATIONSHIP('bolt-2','',#{childRepresentation},#{parentRepresentation})REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION(#", first.Value, StringComparison.Ordinal);
        Assert.Contains("SHAPE_REPRESENTATION_RELATIONSHIP())", first.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void NestedHierarchy_IsNotFlattened()
    {
        var body = BrepPrimitives.CreateBox(1, 1, 1).Value;
        var identity = new double[] { 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 };
        var model = new Step242AssemblyExportModel("Nested", "root", [new("def:part", "Part", body)], [
            new("root", "Root", null, null, identity),
            new("sub", "SubA", "root", null, identity),
            new("part", "Part1", "sub", "def:part", identity)
        ]);

        var export = Step242AssemblyExporter.Export(model);
        Assert.True(export.IsSuccess);
        var imported = Step242AssemblyImporter.Import(export.Value);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal("sub", imported.Value.Occurrences.Single(occurrence => occurrence.StableId == "part").ParentStableId);
    }

    [Fact]
    public void HistoricalOcctAs1_PreservesExplicitProductStructureAndDefinitionReuse()
    {
        var path = Path.Combine(RepositoryRoot(), "testdata", "step242", "OCCT", "as1.step");
        var imported = Step242AssemblyImporter.Import(File.ReadAllText(path));

        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(diagnostic => $"{diagnostic.Source}: {diagnostic.Message}")));
        Assert.Equal(27, imported.Value.Occurrences.Count);
        Assert.Equal(5, imported.Value.Definitions.Count(definition => definition.Geometry is not null));
        Assert.Equal(18, imported.Value.Occurrences.Count(occurrence => imported.Value.Definitions.Single(definition => definition.StableId == occurrence.DefinitionStableId).Geometry is not null));
        Assert.Contains(imported.Value.Occurrences, occurrence => occurrence.ParentStableId is not null);
    }

    private static int Count(string source, string value) => (source.Length - source.Replace(value, string.Empty, StringComparison.Ordinal).Length) / value.Length;

    private static string RepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Aetheris.slnx"))) current = current.Parent;
        return current?.FullName ?? throw new DirectoryNotFoundException("Could not locate Aetheris repository root.");
    }
}
