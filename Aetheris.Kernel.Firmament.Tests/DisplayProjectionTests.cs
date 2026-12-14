using System.Text.Json;
using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Scene;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class DisplayProjectionTests
{
    private static string PathFor(string relative) => FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/"+relative);
    [Fact]
    public void ConcaveTraceKeepsTheInnerLoopAndBothCaps()
    {
        var part = FirmamentBuildAndExport.CompileSource(File.ReadAllText(PathFor("Learn/02-bracket-profile.firmament"))).Value;
        var field = Assert.IsType<FirmamentCirRetention>(part.Cir);
        Assert.False(field.RuntimeRootIsExportedPrimitive);
        Assert.NotNull(CirShaderArtifactProvider.Resolve(field).Artifact);
        Assert.Equal("profile-aggregate-uses-prepared-mesh", CirShaderArtifactProvider.ResolveAggregate(field).Reason);
        var root = field.RuntimeRoot!;
        Assert.Equal(3, root.Evaluate(new(7.5, 30, 3)), 8);
        Assert.Equal(3, root.Evaluate(new(7.5, 30, 0)), 8);
        Assert.Equal(0, root.Evaluate(new(10.5, 30, 6)), 8);
        Assert.True(root.Evaluate(new(3, 30, 3)) < 0);
        Assert.True(root.Evaluate(new(22, 22, 3)) > 0);
        Assert.True(root.Evaluate(new(22, 7, 3)) < 0);
        var mesh = BrepDisplayTessellator.Tessellate(part.RuntimeBody!).Value;
        Assert.NotEmpty(mesh.FacePatches);
        foreach (var p in mesh.FacePatches.SelectMany(patch => patch.Positions))
            Assert.InRange(Math.Abs(root.Evaluate(p)), 0, 1e-6);
    }

    [Fact]
    public void StagedRoundsMatchAnalyticDistanceAcrossTangentJoins()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/AuthoringConvenience/round-stages.firmament");
        var field = FirmamentBuildAndExport.CompileSource(source).Value.Cir!;
        Assert.NotNull(CirShaderArtifactProvider.Resolve(field).Artifact);
        var root = field.RuntimeRoot!;
        var resized = FirmamentBuildAndExport.CompileSource(source.Replace("Round(5mm)", "Round(3mm)")).Value.Cir!;
        var binding = CirShaderArtifactProvider.Resolve(resized);
        Assert.True(binding.CacheHit);
        Assert.Equal(CirShaderArtifactProvider.Resolve(field).Artifact!.ShaderId, binding.Artifact!.ShaderId);
        Assert.NotEqual(field.StructuralIdentity, resized.StructuralIdentity);
        Assert.NotEqual(root.Evaluate(new(29, 14, 2)), resized.RuntimeRoot!.Evaluate(new(29, 14, 2)));
        var tape = SdfTapeLowerer.Lower(root);
        for (var x = -32; x <= 32; x++)
        for (var y = -17; y <= 17; y++)
        {
            var u = Math.Max(Math.Abs(x) - 25, 0);
            var v = Math.Max(Math.Abs(y) - 10, 0);
            var expected = Math.Max(-2, Math.Sqrt(u * u + v * v) - 5);
            var p = new Point3D(x, y, 2);
            Assert.Equal(expected, root.Evaluate(p), 8);
            Assert.Equal(expected, tape.Evaluate(p), 8);
            var interval = tape.EvaluateInterval(new(p, new(x + 1, y + 1, 3)));
            Assert.InRange(expected, interval.MinValue, interval.MaxValue);
        }
    }

    [Fact]
    public void ClockwiseMajorArcAndChordUseOnlyTheirTrimmedSpans()
    {
        var prism = SdfProfileExtrusionNode.TryCreate([[new SdfProfileArc((0, 0), 5, 0, -1.5 * Math.PI),
            new SdfProfileLine((0, 5), (5, 0))]], -5, 5)!;
        Assert.Equal(-5 / Math.Sqrt(2), prism.Evaluate(new(0, 0, 0)), 8);
        Assert.Equal(1 / Math.Sqrt(2), prism.Evaluate(new(3, 3, 0)), 8);
        Assert.Equal(1, prism.Evaluate(new(-6, 0, 0)), 8);
        Assert.Null(SdfProfileExtrusionNode.TryCreate([[new SdfProfileArc((0, 0), 5, 0, Math.PI)]], 0, 1));
        Assert.Null(SdfProfileExtrusionNode.TryCreate(Enumerable.Range(0, 9).Select(i =>
            new SdfProfileEdge[] { new SdfProfileArc((i * 12, 0), 5, 0, Math.Tau) }), 0, 1));
    }

    [Theory]
    [InlineData("Boundary2/closed-ellipse-extrusion.firmament")]
    [InlineData("Mold/drafted-cover.firmament")]
    public void UnsupportedSectionsKeepTheirMesh(string fixture)
    {
        // Compile the part without any downstream mold tooling declaration.
        var source = File.ReadAllText(PathFor(fixture)).Split("Mold CoverTool")[0];
        var part = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(part.IsSuccess, string.Join("\n", part.Diagnostics));
        Assert.Null(part.Value.Cir);
    }

    [Fact]
    public void DrilledStockRequiresCompleteFinalBoundaryAndDoesNotGrantVolumeAuthority()
    {
        var part = FirmamentBuildAndExport.CompileSource(File.ReadAllText(PathFor("Features/Holes/through-hole.firmament"))).Value;
        var field = Assert.IsType<FirmamentCirRetention>(part.Cir);
        Assert.False(field.RuntimeRootIsExportedPrimitive);
        Assert.False(Continuum.Backends.Sdf.BrepSdfVolumeLowering.TryLower(part.RuntimeBody!, out _, out _));
        Assert.Equal("cir-qualified", field.Qualification);
        Assert.NotNull(CirShaderArtifactProvider.Resolve(field).Artifact);
        var mid = (field.MinimumMm![2] + field.MaximumMm![2]) / 2;
        Assert.True(field.RuntimeRoot!.Evaluate(new(0, 0, mid)) > 0);
        Assert.True(field.RuntimeRoot.Evaluate(new(10, 0, mid)) < 0);
        Assert.True(field.RuntimeRoot.Evaluate(new(0, 0, field.MaximumMm[2])) > 0);
        var pattern = FirmamentBuildAndExport.CompileSource(File.ReadAllText(PathFor("Patterns/four-hole-pattern.firmament"))).Value;
        var multiple = Assert.IsType<FirmamentCirRetention>(pattern.Cir);
        Assert.NotEqual(field.StructuralIdentity, multiple.StructuralIdentity);
        Assert.NotEqual(CirShaderArtifactProvider.Resolve(field).Artifact!.ShaderId,
            CirShaderArtifactProvider.Resolve(multiple).Artifact!.ShaderId);
        foreach (var x in new[] { -30, 30 })
        foreach (var y in new[] { -15, 15 })
            Assert.True(multiple.RuntimeRoot!.Evaluate(new(x, y, 4)) > 0);
        Assert.True(multiple.RuntimeRoot!.Evaluate(new(0, 0, 4)) < 0);
        var blind = FirmamentBuildAndExport.CompileSource(File.ReadAllText(PathFor("Features/Holes/blind-hole.firmament"))).Value;
        Assert.Null(blind.Cir);
    }

    [Theory]
    [InlineData("Basics/box.firmament")]
    [InlineData("Basics/cylinder.firmament")]
    [InlineData("DisplayProjection/sphere.firmament")]
    [InlineData("DisplayProjection/cone.firmament")]
    [InlineData("DisplayProjection/torus.firmament")]
    public void V2RetainsQualifiedEvaluableCirBesideBrepAndSerializesOnlySafeMetadata(string fixture)
    {
        var source = File.ReadAllText(PathFor(fixture));
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        Assert.NotNull(built.Value.RuntimeBody);
        var cir = Assert.IsType<FirmamentCirRetention>(built.Value.Cir);
        Assert.Equal("cir-qualified", cir.Qualification);
        Assert.NotNull(cir.RuntimeRoot);
        Assert.Equal(cir.DefinitionId, FirmamentBuildAndExport.CompileSource(source).Value.Cir!.DefinitionId);
        Assert.Contains("function Field", cir.FieldSource);
        Assert.DoesNotContain("RuntimeRoot", JsonSerializer.Serialize(cir));
        Assert.DoesNotContain("RuntimeBody", JsonSerializer.Serialize(built.Value));
        var outside = new Point3D(cir.MaximumMm![0]+100, cir.MaximumMm[1]+100, cir.MaximumMm[2]+100);
        Assert.True(cir.RuntimeRoot!.Evaluate(outside)>0);
        var shader = CirShaderArtifactProvider.Resolve(cir);
        Assert.Equal("shader-artifact-bound", shader.Status);
        Assert.NotNull(shader.Artifact);
        Assert.Equal(cir.StructuralIdentity, shader.Artifact.SourceIdentity);
        Assert.Contains("@fragment", shader.Artifact.Wgsl);
        var compatibility = CirShaderArtifactProvider.Resolve(cir, forceTexture: true).Artifact!;
        Assert.Collection(compatibility.Bindings,
            b => Assert.Equal(new DisplayShaderBinding(0, 0, "uniform", 32), b),
            b => Assert.Equal(new DisplayShaderBinding(0, 1, "rgba32float", cir.Parameters!.Count * 4), b),
            b => Assert.Equal(new DisplayShaderBinding(0, 2, "non-filtering", 0), b));
        if (CirShaderArtifactProvider.SupportsExtendedMaterials)
        {
            Assert.NotEqual(compatibility.ShaderId, shader.Artifact.ShaderId);
            Assert.Equal(compatibility.SourceIdentity, shader.Artifact.SourceIdentity);
            Assert.Equal(new DisplayShaderBinding(0, 0, "uniform", 32 + cir.Parameters!.Count * 4),
                Assert.Single(shader.Artifact.Bindings));
            Assert.DoesNotContain("textureSample", shader.Artifact.Wgsl);
            Assert.Contains("textureSample", compatibility.Wgsl);
        }
        else
            Assert.Equal(compatibility.ShaderId, shader.Artifact.ShaderId);
        Assert.Equal(shader.Artifact.ShaderId, CirShaderArtifactProvider.Resolve(cir).Artifact!.ShaderId);
        Assert.True(CirShaderArtifactProvider.Resolve(cir).CacheHit);
        var roundtrip = JsonSerializer.Deserialize<DisplayShaderArtifact>(JsonSerializer.Serialize(shader.Artifact))!;
        Assert.Equal(shader.Artifact.ShaderId, roundtrip.ShaderId);
        Assert.Equal(shader.Artifact.Wgsl, roundtrip.Wgsl);
    }

    [Fact]
    public void PrimitiveMirrorRetainsItsEvaluableRootWithoutSerializingAst()
    {
        var compilation = FirmamentCorpusHarness.Compile(FirmamentCorpusHarness.ReadFixtureText("fixtures/Compatibility/LegacyV1/Examples/cylinder_basic.firmament"));
        Assert.True(compilation.Compilation.IsSuccess);
        var mirror = compilation.Compilation.Value.PrimitiveExecutionResult!.NativeGeometryState.CirMirror;
        Assert.NotNull(mirror.RuntimeRoot);
        Assert.DoesNotContain("RuntimeRoot", JsonSerializer.Serialize(mirror));
        var retained = FirmamentCirRetention.FromRoot(mirror.RuntimeRoot, "compatibility-csg-test");
        Assert.Equal("cir-qualified",retained.Qualification);
        Assert.Equal("shader-artifact-bound",CirShaderArtifactProvider.Resolve(retained).Status);
        var normal = FirmamentBuildAndExport.CompileSource(FirmamentCorpusHarness.ReadFixtureText("fixtures/Compatibility/LegacyV1/Examples/cylinder_basic.firmament"));
        Assert.False(normal.IsSuccess);
        Assert.Contains(normal.Diagnostics,d=>d.Message.StartsWith("firmament-v2-source-required",StringComparison.Ordinal));
    }

    [Fact]
    public void HouseProjectsTheSameOwnedEnvironmentMaterialsAndCamerasFromSnapshot()
    {
        var root = PathFor("Scene/WarmModernHouse/house.firmament");
        var documents = Directory.GetFiles(Path.GetDirectoryName(root)!, "*.firmament")
            .ToDictionary(p => Path.GetFileName(p), File.ReadAllText);
        using var session = new FirmamentSceneSession();
        var result = session.CompileProject(new("house.firmament", documents!));
        Assert.True(result.IsSuccess, string.Join("\n",result.Diagnostics));
        var compiled = result.Scene!;
        var display = DisplayProjection.Project(compiled);
        Assert.Equal(94,display.Definitions.Count);
        Assert.Equal(254,display.Occurrences.Count);
        Assert.Equal(3,display.Cameras.Count);
        Assert.Equal(compiled.MinimumMm, display.MinimumMm);
        Assert.Equal(compiled.Appearances.Count, display.Occurrences.Count(o=>o.Material is not null));
        Assert.Contains(display.Occurrences,o=>o.Kind=="WindowFinish" && o.Material?.Opacity<1);
        Assert.Contains(display.Occurrences,o=>o.Kind=="EnvironmentPanel");
        Assert.Throws<ArgumentException>(()=>DisplayProjection.Project(compiled,["main.notABoundary"]));
        var repeated = session.CompileProject(new("house.firmament", documents!));
        Assert.Equal(0,repeated.Scene!.Performance.RebuiltEngineeringDefinitions);
        Assert.Equal(display.Occurrences.Select(o=>o.Id), repeated.Scene.Display.Occurrences.Select(o=>o.Id));
        var changedDocuments = new Dictionary<string,string>(documents!)
        { ["house.firmament"] = documents["house.firmament"].Replace("[.55, .35, .18]", "[.25, .35, .18]")
            .Replace("[2500mm, 1450mm]", "[2600mm, 1450mm]")
            .Replace("[8.1m, .65m, 1.65m]", "[8.2m, .65m, 1.65m]") };
        var edited = session.CompileProject(new("house.firmament",changedDocuments));
        Assert.True(edited.IsSuccess, string.Join("\n",edited.Diagnostics));
        var next = DisplayProjection.Project(edited.Scene!);
        Assert.Equal(0,edited.Scene!.Performance.RebuiltEngineeringDefinitions);
        Assert.Equal(display.Definitions.Select(d=>d.GeometryRevision),next.Definitions.Select(d=>d.GeometryRevision));
        Assert.NotEqual(display.Occurrences.Single(o=>o.Path=="WarmModernHouse.main.floor.panel0").Material!.BaseColor[0],
            next.Occurrences.Single(o=>o.Path=="WarmModernHouse.main.floor.panel0").Material!.BaseColor[0]);
        Assert.NotEqual(display.Occurrences.Single(o=>o.Path=="WarmModernHouse.living").Transform[12],next.Occurrences.Single(o=>o.Path=="WarmModernHouse.living").Transform[12]);
        Assert.NotEqual(display.Cameras.Single(c=>c.Name=="Hero").Transform[12], next.Cameras.Single(c=>c.Name=="Hero").Transform[12]);
    }

    [Fact]
    public void MissingSnapshotDependencyNeverFallsBackToDisk()
    {
        var source = File.ReadAllText(PathFor("Scene/WarmModernHouse/house.firmament"));
        using var session = new FirmamentSceneSession();
        var result = session.CompileProject(new("house.firmament", new Dictionary<string,string>{{"house.firmament",source}}));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics,d=>d.Code=="scene-assembly-file-missing");
    }

    [Fact]
    public void DimensionEditKeepsShaderCodeButChangesItsValuesAndRejectsCorruptTransport()
    {
        var source = File.ReadAllText(PathFor("Basics/cylinder.firmament"));
        var first = FirmamentBuildAndExport.CompileSource(source).Value.Cir!;
        var changed = FirmamentBuildAndExport.CompileSource(source.Replace("12mm", "14mm")).Value.Cir!;
        Assert.Equal(first.FieldSource, changed.FieldSource);
        Assert.NotEqual(first.StructuralIdentity, changed.StructuralIdentity);
        Assert.Contains(12f, first.Parameters!);
        Assert.Contains(14f, changed.Parameters!);
        var original = CirShaderArtifactProvider.Resolve(first).Artifact!;
        var edited = CirShaderArtifactProvider.Resolve(changed);
        Assert.True(edited.CacheHit);
        Assert.Equal(0, edited.GenerationMilliseconds);
        Assert.Equal(original.ShaderId, edited.Artifact!.ShaderId);
        Assert.Equal(original.Wgsl, edited.Artifact.Wgsl);
        Assert.Equal(changed.StructuralIdentity, edited.Artifact.SourceIdentity);
        Assert.Null(CirShaderArtifactProvider.Resolve(first with { Parameters = changed.Parameters }).Artifact);
        Assert.Null(CirShaderArtifactProvider.Resolve(first with { Parameters = null }).Artifact);
        Assert.Equal(CirShaderArtifactProvider.Resolve(first).Artifact!.ShaderId, CirShaderArtifactProvider.Resolve(first with { DefinitionId = "another-definition" }).Artifact!.ShaderId);
        var failure = CirShaderArtifactProvider.Resolve(first with { FieldSource = "corrupt" });
        Assert.Null(failure.Artifact);
        Assert.Equal("shader-artifact-generation-failed", failure.Status);
    }

    [Fact]
    public void NormalAssemblySharesBoundArtifactAcrossOccurrencesAndKeepsMeshFallback()
    {
        var compilation = new AssemblyM1Pipeline().CompileFile(PathFor("DisplayProjection/mixed.firmament"));
        Assert.True(compilation.IsSuccess, string.Join("\n",compilation.Diagnostics));
        var display = AssemblyDisplayMeshExporter.Export(compilation);
        Assert.Contains(display.Definitions, d=>d.Shader?.Artifact is not null);
        Assert.Contains(display.Definitions, d=>d.DisplayPath=="mesh");
        var field = Assert.Single(display.Definitions, d=>d.Shader?.Artifact is not null);
        Assert.Equal(2,display.Occurrences.Count(o=>o.DefinitionId==field.Id));
        Assert.NotEmpty(field.Edges);
        Assert.All(field.Ranges!,range=>Assert.Null(range.SemanticEntityId));
        Assert.Contains(display.Occurrences,o=>o.Material?.Metallic==.7);
    }

    [Fact]
    public void SceneMaterialAndPlacementEditsReuseAutomaticShaderArtifact()
    {
        var root = PathFor("DisplayProjection/scene.firmament");
        var assembly = File.ReadAllText(PathFor("DisplayProjection/mixed.firmament"));
        var documents = new Dictionary<string,string> { ["scene.firmament"]=File.ReadAllText(root), ["mixed.firmament"]=assembly };
        using var session = new FirmamentSceneSession();
        var first = session.CompileProject(new("scene.firmament",documents));
        Assert.True(first.IsSuccess,string.Join("\n",first.Diagnostics));
        var display = DisplayProjection.Project(first.Scene!);
        var shader = Assert.Single(display.Definitions,d=>d.Shader?.Artifact is not null).Shader!.Artifact!;
        documents["mixed.firmament"] = assembly.Replace("[.55,.18,.06]","[.1,.5,.2]");
        documents["scene.firmament"] = documents["scene.firmament"].Replace("[0mm,0mm,0mm]","[10mm,0mm,0mm]");
        var edited = session.CompileProject(new("scene.firmament",documents));
        Assert.True(edited.IsSuccess,string.Join("\n",edited.Diagnostics));
        var next = DisplayProjection.Project(edited.Scene!);
        var retained = Assert.Single(next.Definitions,d=>d.Shader?.Artifact is not null).Shader!;
        Assert.Equal(shader.ShaderId,retained.Artifact!.ShaderId);
        Assert.True(retained.CacheHit);
        Assert.Contains(next.Occurrences,o=>o.Material?.BaseColor[0]==.1);
        Assert.NotEqual(display.Occurrences.Last().Transform[12],next.Occurrences.Last().Transform[12]);
    }
}
