using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class AssemblyM2InteropTests
{
    [Fact]
    public void NestedSphericalShellsPreserveMaterialVolumeAndPlacements()
    {
        var imported = BooleanAssembly("nested-shells", out var step);
        Assert.Contains("ORIENTED_CLOSED_SHELL($,*,", step, StringComparison.Ordinal);
        Assert.Equal(3, imported.Occurrences.Count);
        var centers = imported.Occurrences.Select(occurrence =>
        {
            var body = Assert.IsType<BrepBody>(imported.Definitions.Single(item => item.StableId == occurrence.DefinitionStableId).Geometry);
            Assert.True(BrepBoundaryVolume.TryEvaluate(body, body.Topology.Faces.Select(face => face.Id), out var mass, out var reason), reason);
            Assert.Null(occurrence.ParentStableId);
            var origin = occurrence.LocalTransform;
            var spheres = body.Topology.Faces.Select(face => body.GetFaceSurface(face.Id).Sphere!.Value).Select(sphere =>
                (sphere.Radius, sphere.Center + new Vector3D(origin[12], origin[13], origin[14])));
            return (mass.Volume, Spheres: spheres.ToArray());
        }).ToArray();
        Assert.Equal(2714.336052701581d, centers.Sum(part => part.Volume), 8);
        Assert.Equal([(10d, new Point3D(0d, 0d, 0d)), (8d, new Point3D(1d, 0d, 0d)),
            (6d, new Point3D(1d, 1d, 0d)), (4d, new Point3D(1d, 1d, 1d)), (2d, new Point3D(1d, 1.5d, 1.5d))],
            centers.SelectMany(part => part.Spheres).OrderByDescending(sphere => sphere.Radius).ToArray());
    }

    [Fact]
    public void LinkedToriReimportAsTwoPlacementsOfOneExactDefinition()
    {
        var imported = BooleanAssembly("linked-tori", out _);
        var definition = Assert.Single(imported.Definitions, item => item.Geometry is not null);
        Assert.Equal(2, imported.Occurrences.Count);
        Assert.All(imported.Occurrences, occurrence => Assert.Equal(definition.StableId, occurrence.DefinitionStableId));
        var body = definition.Geometry!;
        var torus = body.GetFaceSurface(Assert.Single(body.Topology.Faces).Id).Torus!.Value;
        Assert.Equal((3d, 0.5d), (torus.MajorRadius, torus.MinorRadius));
        Assert.All(imported.Occurrences, occurrence => Assert.Null(occurrence.ParentStableId));
        var horizontal = imported.Occurrences.Single(occurrence => occurrence.Name == "Horizontal").LocalTransform;
        var vertical = imported.Occurrences.Single(occurrence => occurrence.Name == "Vertical").LocalTransform;
        Assert.Equal((0d, 0d, 1d), (horizontal[4], horizontal[5], horizontal[6]));
        Assert.Equal((0d, 1d, 0d), (vertical[4], vertical[5], vertical[6]));
        Assert.Equal((0d, 0d, 0d), (horizontal[12], horizontal[13], horizontal[14]));
        Assert.Equal((3d, 0d, 0d), (vertical[12], vertical[13], vertical[14]));
    }

    private static Step242ProductStructure BooleanAssembly(string fixture, out string step)
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Boolean/BrepBench/{fixture}.firmament");
        var compiled = new AssemblyM1Pipeline().CompileFile(path);
        Assert.True(compiled.IsSuccess, string.Join(" | ", compiled.Diagnostics.Select(item => item.Message)));
        var exported = AssemblyIrAp242Exporter.Export(compiled);
        Assert.True(exported.IsSuccess, string.Join(" | ", exported.Diagnostics.Select(item => item.Message)));
        step = exported.Value;
        var imported = Step242AssemblyImporter.Import(step);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(item => item.Message)));
        return imported.Value;
    }

    [Theory]
    [InlineData("cone-tip-on-a-ball-aslant", -0.3d, 6d, 5d, 8d, true)]
    [InlineData("wide-cone-tip-on-a-block-aslant", 0.3d, 3d, 3d, 3d, false)]
    public void FixedMateConeTipContactSurvivesAp242RoundTrip(string fixture, double axisY, double axisZ,
        double radius, double height, bool sphericalHost)
    {
        const double tolerance = 1e-8;
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Assembly/{fixture}.firmament");
        var compiled = new AssemblyM1Pipeline().CompileFile(path);
        Assert.True(compiled.IsSuccess, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        var contact = Assert.Single(compiled.Ir!.Mates, mate => mate.InterfaceStableId == "interface:ApexContact");
        Assert.Equal("SeatCone", contact.Name);
        var exported = AssemblyIrAp242Exporter.Export(compiled);
        Assert.True(exported.IsSuccess, string.Join(" | ", exported.Diagnostics.Select(d => d.Message)));
        Assert.DoesNotContain("=PCURVE(", exported.Value, StringComparison.Ordinal);

        var imported = Step242AssemblyImporter.Import(exported.Value);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        Assert.Equal(2, imported.Value.Occurrences.Count);
        var (cone, conePose) = Part("LeaningCone");
        var (host, hostPose) = Part("Host");

        var coneFaces = cone.Topology.Faces.Select(face =>
        {
            Assert.True(cone.TryGetFaceSurfaceGeometry(face.Id, out var geometry));
            return geometry!;
        }).ToArray();
        var conical = Assert.Single(coneFaces, surface => surface.Cone.HasValue).Cone!.Value;
        var basePlane = Assert.Single(coneFaces, surface => surface.Plane.HasValue).Plane!.Value;
        var axis = conePose.Apply(conical.Axis).ToVector();
        var expectedAxis = Direction3D.Create(new Vector3D(1d, axisY, axisZ)).ToVector();
        var apex = conePose.Apply(conical.Apex);
        var baseCenter = conePose.Apply(basePlane.Origin);
        Assert.InRange((axis - expectedAxis).Length, 0d, tolerance);
        Assert.InRange((apex - Point3D.Origin).Length, 0d, tolerance);
        Assert.Contains(cone.Topology.Vertices, vertex => cone.TryGetVertexPoint(vertex.Id, out var localPoint)
            && (conePose.Apply(localPoint) - apex).Length <= tolerance);
        Assert.InRange((baseCenter - apex - axis * height).Length, 0d, tolerance);
        var rim = Assert.Single(cone.Topology.Edges, edge =>
            cone.TryGetEdgeCurveGeometry(edge.Id, out var curve) && curve?.Circle3 is not null);
        Assert.True(cone.TryGetEdgeCurveGeometry(rim.Id, out var rimGeometry));
        Assert.Equal(radius, rimGeometry!.Circle3!.Value.Radius, 8);

        if (sphericalHost)
        {
            var face = Assert.Single(host.Topology.Faces);
            Assert.True(host.TryGetFaceSurfaceGeometry(face.Id, out var geometry));
            var sphere = geometry!.Sphere!.Value;
            var northPole = hostPose.Apply(sphere.Center) + new Vector3D(0d, 0d, sphere.Radius);
            Assert.InRange((northPole - apex).Length, 0d, tolerance);
        }
        else
        {
            var vertices = host.Topology.Vertices.Select(vertex =>
            {
                Assert.True(host.TryGetVertexPoint(vertex.Id, out var localPoint));
                return hostPose.Apply(localPoint);
            }).ToArray();
            var topCenter = new Point3D((vertices.Min(p => p.X) + vertices.Max(p => p.X)) / 2d,
                (vertices.Min(p => p.Y) + vertices.Max(p => p.Y)) / 2d, vertices.Max(p => p.Z));
            Assert.InRange((topCenter - apex).Length, 0d, tolerance);
        }

        // A cone is the convex hull of its tip and base disk. The whole base
        // clears the host's tangent plane, so the only shared point is the tip.
        Assert.True(baseCenter.Z - radius * double.Hypot(axis.X, axis.Y) > tolerance);

        (BrepBody Body, Transform3D Pose) Part(string name)
        {
            var occurrence = Assert.Single(imported.Value.Occurrences, item => item.Name == name);
            var definition = Assert.Single(imported.Value.Definitions, item => item.StableId == occurrence.DefinitionStableId);
            var body = Assert.IsType<BrepBody>(definition.Geometry);
            Assert.Single(body.Topology.Bodies);
            Assert.Single(body.Topology.Shells);
            return (body, Transform3D.FromRowMajor(occurrence.LocalTransform));
        }
    }

    [Fact]
    public void FirmasmProfile_LegacyOcctFixtureMigratesThroughOrdinaryParserWithExplicitAuthority()
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Compatibility/Firmasm/LegacyAssembly/examples/occt-as1/as1-assembly.firmasm");
        var result = new FirmamentAssemblyDocumentCompiler().CompileFile(path);

        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Compilation.Diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));
        Assert.Equal(FirmamentDocumentProfile.Assembly, result.Profile);
        Assert.True(result.MigratedLegacyJson);
        Assert.Contains("Assembly occt_as1_flattened", result.EffectiveFirmamentSource, StringComparison.Ordinal);
        Assert.Equal(18, result.Compilation.Geometry!.Artifact.Instances.Count);
        Assert.All(result.Compilation.Ir!.Instances.Where(instance => instance.Kind == AssemblyInstanceKind.Part), instance => Assert.Equal(PlacementAuthority.LegacyExplicit, instance.PlacementAuthority));
        Assert.Empty(result.Compilation.Ir.Mates);
    }

    [Fact]
    public void HistoricalOcctStep_EmitsCurrentComponentPackageThatRecompiles()
    {
        var source = FirmamentCorpusHarness.ResolveFixtureFullPath("testdata/step242/OCCT/as1.step");
        var output = TempDirectory();
        try
        {
            var package = Step242FirmasmPackageImporter.Import(source, output);
            Assert.True(package.IsSuccess, string.Join(Environment.NewLine, package.Diagnostics.Select(diagnostic => diagnostic.Message)));
            Assert.Equal(5, package.Value.Components.Count);
            Assert.Equal(27, package.Value.ProductStructure.Occurrences.Count);
            Assert.DoesNotContain("\"manifest\"", File.ReadAllText(package.Value.FirmasmPath), StringComparison.Ordinal);

            var compiled = new FirmamentAssemblyDocumentCompiler().CompileFile(package.Value.FirmasmPath);
            Assert.True(compiled.IsSuccess, string.Join(Environment.NewLine, compiled.Compilation.Diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));
            Assert.Equal(18, compiled.Compilation.Geometry!.Artifact.Instances.Count);
            Assert.All(compiled.Compilation.Ir!.Instances.Where(instance => instance.Kind == AssemblyInstanceKind.Part), instance => Assert.Equal(PlacementAuthority.ImportedOccurrence, instance.PlacementAuthority));
            Assert.Empty(compiled.Compilation.Ir.Mates);
        }
        finally { Directory.Delete(output, true); }
    }

    [Fact]
    public void AssemblyIr_NativeAp242RoundTripPreservesOccurrencesDefinitionsAndTransforms()
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Compatibility/Firmasm/LegacyAssembly/examples/occt-as1/as1-assembly.firmasm");
        var compiled = new FirmamentAssemblyDocumentCompiler().CompileFile(path).Compilation;
        var exported = AssemblyIrAp242Exporter.Export(compiled);
        Assert.True(exported.IsSuccess, string.Join(Environment.NewLine, exported.Diagnostics.Select(diagnostic => diagnostic.Message)));

        var imported = Step242AssemblyImporter.Import(exported.Value);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal(18, imported.Value.Occurrences.Count);
        Assert.Equal(5, imported.Value.Definitions.Count(definition => definition.Geometry is not null));
        Assert.Equal(compiled.Ir!.Instances.Single(instance => instance.Path.ToString().EndsWith("part_004_plate_inst_001", StringComparison.Ordinal)).ResolvedTransform!.Matrix[12],
            imported.Value.Occurrences.Single(occurrence => occurrence.Name == "part_004_plate_inst_001").LocalTransform[12], 8);
    }

    [Fact]
    public void TemplateAssembly_Ap242RoundTripPreservesNestedReuseAndComposedTransforms()
    {
        var path = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/Assembly/bearing-module-family-with-legacy-placement.firmament");
        var compiled = new AssemblyM1Pipeline().CompileFile(path);
        Assert.True(compiled.IsSuccess, string.Join(Environment.NewLine, compiled.Diagnostics.Select(item => item.Code + ": " + item.Message)));
        var exported = AssemblyIrAp242Exporter.Export(compiled);
        Assert.True(exported.IsSuccess, string.Join(Environment.NewLine, exported.Diagnostics.Select(item => item.Message)));

        var imported = Step242AssemblyImporter.Import(exported.Value);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(item => item.Message)));
        Assert.Equal(11, imported.Value.Occurrences.Count);
        var assemblyDefinition = Assert.Single(imported.Value.Definitions, item => item.Geometry is null && item.Name.StartsWith("BearingModule<", StringComparison.Ordinal));
        Assert.Null(assemblyDefinition.Geometry);
        Assert.Equal(3, imported.Value.Definitions.Count(item => item.Geometry is not null));
        Assert.Equal(2, imported.Value.Occurrences.Count(item => item.DefinitionStableId == assemblyDefinition.StableId));

        var leftShaft = imported.Value.Occurrences.Single(item => item.Name == "Shaft" && item.ParentStableId!.Contains("LeftModule", StringComparison.Ordinal));
        var rightShaft = imported.Value.Occurrences.Single(item => item.Name == "Shaft" && item.ParentStableId!.Contains("RightModule", StringComparison.Ordinal));
        Assert.Equal(10, leftShaft.LocalTransform[14], 8);
        Assert.Equal(leftShaft.DefinitionStableId, rightShaft.DefinitionStableId);
        Assert.NotEqual(leftShaft.StableId, rightShaft.StableId);
    }

    [Fact]
    public void FirmasmProfile_RequiresExactlyOneRootAssembly()
    {
        Assert.Contains(FirmamentAssemblyDocumentCompiler.ValidateProfile("Record X { }", FirmamentDocumentProfile.Assembly), diagnostic => diagnostic.Code == "assembly-profile-no-root");
        Assert.Contains(FirmamentAssemblyDocumentCompiler.ValidateProfile("Assembly A { }\nAssembly B { }", FirmamentDocumentProfile.Assembly), diagnostic => diagnostic.Code == "assembly-profile-multiple-roots");
        Assert.Empty(FirmamentAssemblyDocumentCompiler.ValidateProfile("Assembly A { }", FirmamentDocumentProfile.Assembly));
        Assert.Empty(FirmamentAssemblyDocumentCompiler.ValidateProfile("Template < Spec: X >\nAssembly Reusable { }\nAssembly Root { }", FirmamentDocumentProfile.Assembly));
        Assert.Empty(FirmamentAssemblyDocumentCompiler.ValidateProfile("Assembly A { }\nAssembly B { }", FirmamentDocumentProfile.General));
    }

    [Fact]
    public void FirmasmProfile_CompilesRecordsTablesPartTemplatesAndOneTemplateAssemblyDefinition()
    {
        var source = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/Assembly/bearing-module-family-with-legacy-placement.firmament");
        var temporary = Path.Combine(Path.GetTempPath(), "aetheris-m3-" + Guid.NewGuid().ToString("N") + ".firmasm");
        try
        {
            File.Copy(source, temporary);
            var result = new FirmamentAssemblyDocumentCompiler().CompileFile(temporary);
            Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Compilation.Diagnostics.Select(item => item.Code + ": " + item.Message)));
            Assert.Equal(FirmamentDocumentProfile.Assembly, result.Profile);
            Assert.Single(result.Compilation.Ir!.AssemblyDefinitions!);
        }
        finally { File.Delete(temporary); }
    }

    private static string TempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "aetheris-m2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path); return path;
    }
}
