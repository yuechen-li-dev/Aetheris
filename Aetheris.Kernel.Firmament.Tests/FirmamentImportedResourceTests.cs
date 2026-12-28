using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Modules;
using System.Security.Cryptography;
using System.Text;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Import")]
public sealed class FirmamentImportedResourceTests
{
    static readonly string Part = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(4, 6, 8).Value).Value;
    const string Tree = "Assembly Machine { <Assembly Machine><Part A = bearing>Placement { from: Origin; to: World; }</Part><Part B = bearing>Placement { from: Origin; to: World; translateLocal: [50mm,0mm,0mm]; }</Part></Assembly> Anchor: Machine; }";
    static void Accepted(AssemblyM1CompilationResult result) => Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
    static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    static string Lock(string root = "main.firmasm", string? part = null) => new FirmamentDependencyLock(root,
        [new("vendor/bearing.step", "step", "sha256-bytes", Hash(part ?? Part))]).ToToml();

    [Theory]
    [InlineData("Parasolid", "x_b", "solidworks")]
    [InlineData("Parasolid", "x_t", "solidworks")]
    [InlineData("Acis", "sat", "fusion")]
    [InlineData("ShapeManager", "smt", "fusion")]
    public void NativePartReplaysFromTextSnapshotAndRejectsBrokenPins(string adapter, string format, string provider)
    {
        var source = $"include bearing: Part = {adapter}(\"vendor/bearing.{format}\"); " + Tree;
        var receipt = new NativeCadReceipt(provider, "1.0", "7.8", provider == "fusion" ? 10 : 1000, 1e-8, Hash(Part));
        var native = new FirmamentLockedDependency("vendor/bearing." + format, format, "sha256-bytes", Hash("original")) { Native = receipt };
        var manifest = new FirmamentDependencyLock("main.firmasm", [native, new(receipt.FileName, "step", "sha256-bytes", Hash(Part))]);
        var toml = manifest.ToToml();
        Assert.Equal(toml, FirmamentDependencyLock.Parse(toml).ToToml());
        Assert.Throws<ArgumentException>(() => FirmamentDependencyLock.Parse(toml.Replace("single-solid-geometry", "unknown")));
        Assert.Throws<ArgumentException>(() => FirmamentDependencyLock.Parse(toml.Replace("version = 2", "version = 1")));
        var documents = new Dictionary<string,string> { ["main.firmasm"] = source, [receipt.FileName] = Part };
        FirmamentDependencyInspection Inspect() => FirmamentDependencies.InspectProject(new("main.firmasm", documents));
        Assert.Contains(Inspect().Diagnostics, d => d.Code == "firmament-cad-unlocked");
        documents[FirmamentDependencyLock.FileName] = toml;
        var result = new AssemblyM1Pipeline().CompileProject(new("main.firmasm", documents));
        Accepted(result);
        Assert.Single(result.Geometry!.DefinitionBodies);
        Assert.Equal(2, result.Geometry.InstanceBodies.Count);
        Assert.Equal(receipt.FileName, Assert.Single(Inspect().StepParts).Path);
        documents[receipt.FileName] += " ";
        Assert.Contains(Inspect().Diagnostics, d => d.Code == "firmament-cad-artifact-invalid");
        documents.Remove(receipt.FileName);
        Assert.Contains(Inspect().Diagnostics, d => d.Code == "firmament-cad-artifact-invalid");
    }

    [Fact]
    public void NativeFileRefreshNeedsMatchingBytesAndCannotRebindSurgery()
    {
        var folder = Directory.CreateTempSubdirectory("firmament-cad-");
        try
        {
            var file = Path.Combine(folder.FullName, "review.firmament");
            var raw = Path.Combine(folder.FullName, "input.x_b");
            var source = "Inventory Record Vendor { cover: Part = Parasolid(\"input.x_b\") } " +
                "Model Review { units: mm InlinePart Source { from: Vendor.cover } }";
            File.WriteAllText(file, source);
            File.WriteAllText(raw, "original");
            var receipt = new NativeCadReceipt("solidworks", "1", "7.8", 1000, 0, Hash(Part));
            var asset = new FirmamentCadAsset("x_b", Hash("original"), receipt, Part);
            var first = FirmamentDependencies.InspectFile(file, false, [asset]);
            Assert.True(first.IsSuccess);
            File.WriteAllText(Path.Combine(folder.FullName, FirmamentDependencyLock.FileName), first.Manifest!.ToToml());
            var step = Path.Combine(folder.FullName, receipt.FileName);
            File.WriteAllText(step, Part);
            Assert.Empty(FirmamentDependencies.VerifyFile(file, true));
            Assert.Equal("Vendor.cover", Assert.Single(first.StepParts).Name);
            var resources = new Dictionary<string,string> { [receipt.FileName] = Part,
                [FirmamentDependencyLock.FileName] = first.Manifest.ToToml() };
            var build = FirmamentBuildAndExport.CompileSource(source, "", resources);
            Assert.True(build.IsSuccess, string.Join(" | ", build.Diagnostics.Select(d => d.Message)));
            File.WriteAllText(raw, "changed");
            Assert.Contains(FirmamentDependencies.VerifyFile(file, true), d => d.Code == "firmament-cad-stale");
            Assert.False(FirmamentDependencies.InspectFile(file, true, [asset]).IsSuccess);
            var revised = asset with { Sha256 = Hash("changed") };
            Assert.Contains(FirmamentDependencies.InspectFile(file, false, [revised]).Diagnostics, d => d.Code == "firmament-lock-update-required");
            Assert.True(FirmamentDependencies.InspectFile(file, true, [revised]).IsSuccess);
            File.WriteAllText(file, source[..^1] + " Recognize Source { } }");
            Assert.Contains(FirmamentDependencies.InspectFile(file, true, [revised]).Diagnostics, d => d.Code == "firmament-lock-rebind-required");
            File.Delete(raw);
            Assert.Contains(FirmamentDependencies.VerifyFile(file, true), d => d.Code == "firmament-cad-source-missing");
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("include item: Part = Parasolid(\"file.sat\");", "firmament-cad-extension-invalid")]
    [InlineData("include item: Assembly = Acis(\"file.sat\");", "firmament-inventory-kind-mismatch")]
    [InlineData("include item: Part = ShapeManager(\"../file.smt\");", "assembly-include-outside-root")]
    public void NativeAdaptersFailClosed(string source, string expected)
    {
        var result = FirmamentDependencies.InspectProject(new("main.firmasm", [new("main.firmasm", source)]));
        Assert.Contains(result.Diagnostics, d => d.Code == expected);
    }

    [Fact]
    public void TypedIncludeAndInventoryUseTheSameSnapshotGeometryAndIdentity()
    {
        const string include = "include bearing: Part = Step(\"vendor/bearing\"); ";
        var parsed = FirmamentSyntaxParser.Parse(include + Tree);
        Assert.True(parsed.IsSuccess);
        Assert.True(FirmamentSyntaxParser.Parse(FirmamentSyntaxWriter.Statements(parsed.Document.Statements)).IsSuccess);
        var shortForm = new AssemblyM1Pipeline().CompileProject(new("main.firmasm", [new("main.firmasm", include + Tree), new("vendor/bearing.step", Part)]));
        Accepted(shortForm);
        var catalog = new AssemblyM1Pipeline().CompileProject(new("main.firmasm", [
            new("main.firmasm", "Inventory Record Components { bearing: Part = Step(\"vendor/bearing\") } " + Tree.Replace("= bearing", "= Components.bearing")), new("vendor/bearing.step", Part)]));
        Accepted(catalog);
        Assert.Single(shortForm.Geometry!.DefinitionBodies);
        Assert.Equal(2, shortForm.Geometry.InstanceBodies.Count);
        Assert.Equal(catalog.Geometry!.DefinitionBodies.Keys, shortForm.Geometry.DefinitionBodies.Keys);
        Assert.Equal(new[] { -2d, -3, -4 }, Assert.Single(shortForm.Geometry.Artifact.Definitions).Metrics.Minimum);
        Assert.Contains(shortForm.Ir!.SourceDependencies!, d => d.Path == "vendor/bearing.step");
    }

    [Fact]
    public void StepAssemblyRetainsHierarchyTransformsAndSharedLeafGeometry()
    {
        var identity = new double[] { 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 };
        var translated = (double[])identity.Clone(); translated[12] = 25;
        var asset = Step242AssemblyExporter.Export(new("Imported", "root", [new("bolt", "Bolt", BrepPrimitives.CreateBox(4,6,8).Value)], [
            new("root", "Root", null, null, identity), new("first", "First", "root", "bolt", identity), new("second", "Second", "root", "bolt", translated)]));
        Assert.True(asset.IsSuccess);
        var source = "include drive: Assembly = Step(\"vendor/drive\"); Assembly Machine { <Assembly Machine><Assembly Unit = drive>Placement { from: Origin; to: World; }</Assembly></Assembly> Anchor: Machine; }";
        var result = new AssemblyM1Pipeline().CompileProject(new("main.firmasm", [new("main.firmasm", source), new("vendor/drive.step", asset.Value)]));
        Accepted(result);
        Assert.Single(result.Geometry!.DefinitionBodies);
        Assert.Equal(2, result.Geometry.InstanceBodies.Count);
        Assert.Contains(result.Ir!.Instances, i => i.Path.ToString() == "Machine.Unit.second" && i.ResolvedTransform!.Matrix[12] == 25);
        Assert.True(AssemblyIrAp242Exporter.Export(result).IsSuccess);
    }

    [Fact]
    public void NestedStepAssemblyPreservesLocalTransformsAndRepeatedGeometry()
    {
        double[] Matrix(double x) => [1,0,0,0,0,1,0,0,0,0,1,0,x,0,0,1];
        var asset = Step242AssemblyExporter.Export(new("Imported", "root", [new("bolt","Bolt",BrepPrimitives.CreateBox(4,6,8).Value)], [
            new("root","Root",null,null,Matrix(0)),new("unitA","Unit","root",null,Matrix(20)), new("unitB","Unit","root",null,Matrix(60)),
            new("boltA","Bolt","unitA","bolt",Matrix(5)),new("boltB","Bolt","unitB","bolt",Matrix(5))]));
        Assert.True(asset.IsSuccess);
        var source = "include drive: Assembly = Step(\"drive\"); Assembly Machine { <Assembly Machine><Assembly Drive = drive>Placement { from: Origin; to: World; }</Assembly></Assembly> Anchor: Machine; }";
        var result = new AssemblyM1Pipeline().CompileProject(new("main.firmasm",[new("main.firmasm",source),new("drive.step",asset.Value)]));
        Accepted(result);
        Assert.Single(result.Geometry!.DefinitionBodies);
        Assert.Equal(2,result.Geometry.InstanceBodies.Count);
        Assert.Contains(result.Ir!.Instances,i => i.Path.ToString().EndsWith("unitA.boltA",StringComparison.Ordinal) && i.ResolvedTransform!.Matrix[12] == 25);
        Assert.Contains(result.Ir.Instances,i => i.Path.ToString().EndsWith("unitB.boltB",StringComparison.Ordinal) && i.ResolvedTransform!.Matrix[12] == 65);
        Assert.True(Step242AssemblyImporter.Import(AssemblyIrAp242Exporter.Export(result).Value).IsSuccess);
    }

    [Fact]
    public void AnnotatedStepKeepsItsAnnotationsUnlessGeometryOnly()
    {
        var annotated = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(4,6,8).Value,
            [new Step242SemanticPmiDatum("Body","plane","A","+Z")]).Value;
        var source = "include bearing: Part = Step(\"vendor/bearing\"); " + Tree;
        AssemblyM1CompilationResult Build(string text) => new AssemblyM1Pipeline().CompileProject(new("main.firmasm",[new("main.firmasm",text),new("vendor/bearing.step",annotated)]));
        var carried = Build(source); Accepted(carried);
        var step = AssemblyIrAp242Exporter.Export(carried); Assert.True(step.IsSuccess);
        // Two occurrences share one product, so the datum is written once.
        Assert.Equal("A", Assert.Single(Step242SemanticPmiInspector.Inspect(step.Value).Items).Name);
        var admitted = Build(source.Replace("Step(\"vendor/bearing\")","Step(\"vendor/bearing\", geometryOnly: true)")); Accepted(admitted);
        Assert.True(Assert.Single(admitted.Ir!.InventoryBindings).GeometryOnly);
        Assert.Empty(Step242SemanticPmiInspector.Inspect(AssemblyIrAp242Exporter.Export(admitted).Value).Items);
    }

    private const string Plate = "Static bore: Length = 8mm tol +0.05mm -0.05mm; Model Plate { units: mm Box Body { size: [60mm, 40mm, 8mm] } Modify Body { Hole<Shaft> Mount { on: +Z center: Point2(0mm, 0mm) diameter: bore end: ThroughAll } } "
        + "Pmi { Datum A { target: face(-Z) } Position Place { target: face(Mount.Wall) tolerance: 0.1mm zone: Cylindrical datumRefs: [A] } } }";
    private static AssemblyM1CompilationResult Plates(string pmi = "") => new AssemblyM1Pipeline().CompileProject(new("main.firmasm",
        [new("main.firmasm", "include bearing: Part = Firmament(\"plate\").Plate; " + Tree.Replace("50mm", "70mm").Replace("Anchor: Machine;", "Anchor: Machine; " + pmi)), new("plate.firmament", Plate)]));
    private static string[] Annotations(string step) => Step242SemanticPmiInspector.Inspect(step).Items.Select(i => $"{i.Kind} {i.AuthoredName ?? i.Name} {i.Value}").Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void AuthoredPartAnnotationsReachTheAssembly()
    {
        var assembly = Plates(); Accepted(assembly);
        var alone = Annotations(FirmamentBuildAndExport.CompileSource(Plate).Value.StepText);
        Assert.Equal(["Datum A ", "Diameter bore 8", "Position Place 0.1"], alone);
        Assert.Equal(alone, Annotations(AssemblyIrAp242Exporter.Export(assembly).Value));
    }

    [Theory]
    [InlineData("bore", "Diameter bore 8")]
    [InlineData("Place", "Position Place 0.1")]
    public void AnAssemblyNoteReplacesThePartAnnotationOfItsNameOnItsTargetOnly(string name, string replaced)
    {
        var one = Plates($"Pmi {{ Note {name} {{ Target: Machine.A; Text: \"AT ASSEMBLY\"; }} }}"); Accepted(one);
        var exported = AssemblyIrAp242Exporter.Export(one); Assert.True(exported.IsSuccess);
        Assert.Contains(exported.Diagnostics, d => d.Message.StartsWith("assembly-pmi-overrides-part") && d.Message.Contains($"'{name}'") && d.Message.Contains("'Machine.A'"));
        // Machine.B keeps its own, so the plate is now two products and only one of them has it.
        var found = Annotations(exported.Value);
        Assert.Single(found, replaced);
        Assert.Equal(2, found.Count(f => f == "Datum A "));
        Assert.Single(found, $"Annotation {name} ");

        var every = Plates($"Pmi {{ Note {name} {{ Target: Machine.A; Text: \"X\"; }} }}".Replace("Machine.A", "Machine")); Accepted(every);
        Assert.Contains(replaced, Annotations(AssemblyIrAp242Exporter.Export(every).Value)); // a note on the assembly is not on the part
    }

    [Fact]
    public void AnAssemblyNoteCannotReplaceADatum()
    {
        var result = Plates("Pmi { Note A { Target: Machine.A; Text: \"X\"; } }"); Accepted(result);
        var refused = AssemblyIrAp242Exporter.Export(result);
        Assert.False(refused.IsSuccess);
        Assert.Contains("datum A", Assert.Single(refused.Diagnostics).Message);
    }

    [Fact]
    public void GraphicalOnlyAnnotationsAreRefusedByTheirPart()
    {
        var graphical = Part.Insert(Part.LastIndexOf("ENDSEC;", StringComparison.Ordinal), "#99999=ANNOTATION_OCCURRENCE('',(),$);\n");
        Assert.NotEqual(Part, graphical);
        var result = new AssemblyM1Pipeline().CompileProject(new("main.firmasm",
            [new("main.firmasm", "include bearing: Part = Step(\"vendor/bearing\"); " + Tree), new("vendor/bearing.step", graphical)]));
        Assert.Contains(result.Diagnostics, d => d.Code == "firmament-step-source-pmi-unsupported" && d.Message.Contains("vendor/bearing") && d.Message.Contains("geometryOnly"));
    }

    [Fact]
    public void AssemblyExportKeepsEntityLikeTextInNotes()
    {
        var annotated = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(4, 6, 8).Value, [new Step242SemanticPmiNote("Tap", "Body", "TAP #10-32, 2 PLACES")]).Value;
        var pad = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(1, 1, 1).Value).Value;
        var result = new AssemblyM1Pipeline().CompileProject(new("main.firmasm", [new("main.firmasm",
            "include bearing: Part = Step(\"tap\"); include pad: Part = Step(\"pad\"); " + Tree.Replace("<Part B = bearing>", "<Part B = pad>")),
            new("tap.step", annotated), new("pad.step", pad)])); Accepted(result);
        Assert.Contains("TAP #10-32, 2 PLACES", AssemblyIrAp242Exporter.Export(result).Value);
        // Whichever definition is written second is renumbered.
        var reversed = Step242AssemblyExporter.Export(new("Pair", "root", [new("a", "SIZE #4", BrepPrimitives.CreateBox(1, 1, 1).Value), new("b", "SIZE #6", BrepPrimitives.CreateBox(2, 2, 2).Value)], [
            new("root", "Root", null, null, [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1]), new("x", "X", "root", "a", [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1]), new("y", "Y", "root", "b", [1,0,0,0, 0,1,0,0, 0,0,1,0, 9,0,0,1])]));
        Assert.Contains("'SIZE #6'", reversed.Value);
    }

    [Fact]
    public void SnapshotLockIsOptionalButAnExistingReceiptCannotBeBypassed()
    {
        var source = "include bearing: Part = Step(\"vendor/bearing\"); " + Tree;
        var documents = new Dictionary<string,string> { ["main.firmasm"] = source, ["vendor/bearing.step"] = Part, [FirmamentDependencyLock.FileName] = Lock() };
        Accepted(new AssemblyM1Pipeline().CompileProject(new("main.firmasm", documents)));
        documents["vendor/bearing.step"] = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(5,6,8).Value).Value;
        var changed = new AssemblyM1Pipeline().CompileProject(new("main.firmasm", documents));
        Assert.False(changed.IsSuccess);
        Assert.Contains(changed.Diagnostics, d => d.Code == "firmament-lock-dependency-mismatch");
        documents["vendor/bearing.step"] = Part;
        documents[FirmamentDependencyLock.FileName] = Lock("another.firmasm");
        var wrongRoot = new AssemblyM1Pipeline().CompileProject(new("main.firmasm", documents));
        Assert.False(wrongRoot.IsSuccess);
        Assert.Contains(wrongRoot.Diagnostics, d => d.Code == "firmament-lock-root-mismatch");
        // A real file with the source-only adapter's conventional name is still
        // a real root; special filenames cannot bypass root identity checking.
        var specialName = new AssemblyM1Pipeline().CompileProject(new("__provided_source.firmament",[
            new("__provided_source.firmament",source), new("vendor/bearing.step",Part), new(FirmamentDependencyLock.FileName,Lock("another.firmasm"))]));
        Assert.False(specialName.IsSuccess);
        Assert.Contains(specialName.Diagnostics,d => d.Code == "firmament-lock-root-mismatch");
        documents[FirmamentDependencyLock.FileName] = Lock() + "unexpected = true\n";
        Assert.False(new AssemblyM1Pipeline().CompileProject(new("main.firmasm", documents)).IsSuccess);
    }

    [Fact]
    public void StandaloneRootCanLockAnEmptyDependencySet()
    {
        var empty = new FirmamentDependencyLock("standalone.firmament", []);
        var parsed = FirmamentDependencyLock.Parse(empty.ToToml());
        Assert.Equal(empty.Root,parsed.Root);
        Assert.Empty(parsed.Dependencies);
        var invalid = Lock().Replace("vendor/bearing.step","../outside.step",StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => FirmamentDependencyLock.Parse(invalid));
    }

    [Theory]
    [InlineData("from: bearing")]
    [InlineData("from: Components.bearing")]
    [InlineData("path: \"vendor/bearing.step\"")]
    public void InlineStepUsesLockedResourcesWithoutAuthoredHashes(string binding)
    {
        var prefix = binding.Contains("Components") ? "Inventory Record Components { bearing: Part = Step(\"vendor/bearing\") } "
            : binding.StartsWith("from:") ? "include bearing: Part = Step(\"vendor/bearing\"); " : "";
        var source = prefix + "Model Surgery { units: mm InlineStep Source { " + binding + "; geometryOnly: true } }";
        var resources = new Dictionary<string,string> { ["vendor/bearing.step"] = Part, [FirmamentDependencyLock.FileName] = Lock("surgery.firmament") };
        var result = FirmamentBuildAndExport.CompileSource(source, "", resources);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        Assert.Null(result.Value.ImportedHoleRevision);
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess);
        Assert.Equal(6, imported.Value.Topology.Faces.Count());
        Assert.Equal(12, imported.Value.Topology.Edges.Count());
        var vertices = imported.Value.Topology.Vertices.Select(v =>
        { Assert.True(imported.Value.TryGetVertexPoint(v.Id,out var point)); return point; }).ToArray();
        Assert.Equal(new[]{-2d,-3,-4},new[]{vertices.Min(p=>p.X),vertices.Min(p=>p.Y),vertices.Min(p=>p.Z)});
        Assert.Equal(new[]{2d,3,4},new[]{vertices.Max(p=>p.X),vertices.Max(p=>p.Y),vertices.Max(p=>p.Z)});
        resources["vendor/bearing.step"] = Part + "\n";
        Assert.False(FirmamentBuildAndExport.CompileSource(source, "", resources).IsSuccess);
    }

    [Fact]
    public void ImportMetadataBindsOrdinaryRecordsAndDoesNotAlterGeometry()
    {
        const string data = "Record VendorInfo { manufacturer: String revision: String } Static Receipt: VendorInfo { manufacturer: \"Acme\" revision: \"A\" } ";
        var source = data + "Inventory Record Components { bearing: Part = Step(\"vendor/bearing\", metadata: Receipt) } " + Tree.Replace("= bearing", "= Components.bearing");
        AssemblyM1CompilationResult Build(string text) => new AssemblyM1Pipeline().CompileProject(new("main.firmasm", [new("main.firmasm", text), new("vendor/bearing.step", Part)]));
        var before = Build(source); Accepted(before);
        var after = Build(source.Replace("revision: \"A\"", "revision: \"B\"")); Accepted(after);
        var receipt = Assert.Single(before.Ir!.InventoryBindings);
        Assert.Equal("VendorInfo", receipt.MetadataType);
        Assert.Equal("Acme", receipt.Metadata["manufacturer"]);
        Assert.Equal("B", Assert.Single(after.Ir!.InventoryBindings).Metadata["revision"]);
        Assert.Equal(before.Geometry!.Artifact.DeterministicSha256, after.Geometry!.Artifact.DeterministicSha256);
        Assert.False(Build(source.Replace("metadata: Receipt", "metadata: Missing")).IsSuccess);
    }

    [Fact]
    public void NestedReleaseRecordsUseTheOrdinaryTypedBinder()
    {
        var source = "Record Person { name: String role: String } Record ReleaseInfo { author: Person date: Date version: Version description: String } "
            + "Static Designer: Person { name: \"Engineer\" role: \"Designer\" } Static Release: ReleaseInfo { author: Designer date: 2026-10-21 version: 1.0.0 description: \"Review witness\" } "
            + "include bearing: Part = Step(\"vendor/bearing\"); " + Tree.Replace("Assembly Machine {", "Assembly Machine { provenance: Release;");
        var result = new AssemblyM1Pipeline().CompileProject(new("main.firmasm", [new("main.firmasm",source), new("vendor/bearing.step",Part)]));
        Accepted(result);
        Assert.Equal("Engineer", result.Ir!.Annotations!.Release!.Fields["Author"]);
        Assert.Equal("Designer", result.Ir.Annotations.Release.Fields["author.role"]);
        var exported = AssemblyIrAp242Exporter.Export(result);
        Assert.True(exported.IsSuccess);
        Assert.Contains("('Engineer')", exported.Value);
    }
}



