using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>An edit of an imported hole keeps the requirements the source part came with.</summary>
[Trait("Suite", "Import")]
public sealed class ImportedHoleSourcePmiTests
{
    private const string Plain = "\"#764\", \"#765\"", Sized = "\"#855\", \"#856\"";
    private static readonly string Root = FindRoot();
    private static readonly string Ctc01 = Lf(File.ReadAllText(Path.Combine(Root, "testdata/step242/nist/CTC/nist_ctc_01_asme1_ap242-e1.stp")));

    private static string FindRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent!;
        return root.FullName;
    }
    private static string Lf(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    // Both holes are 25 mm through the same 50 mm plate: #764/#765 at (-160, 45), #855/#856 at the given place.
    private static KernelResult<FirmamentStepExportResult> Edit(string step, string faces, (double X, double Y) from, string edit, string extra = "", string rest = "")
    {
        // WithLocation inserts a raw string with the checkout's line endings. Match textSha256.
        var pin = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Lf(step)))).ToLowerInvariant();
        FormattableString box = $"min: Point3({from.X - 15}mm, {from.Y - 15}mm, -50mm); max: Point3({from.X + 15}mm, {from.Y + 15}mm, 0mm)";
        return FirmamentBuildAndExport.CompileSource($$"""
            Model Edited {
                units: mm
                InlineStep Source { path: "input.step"; textSha256: "{{pin}}"; importTolerance: 0.01mm; {{extra}} }
                Recognize Source { Region H { kind: HoleShaft; stepFaceEntities: [{{faces}}] } }
                {{edit}} { {{(edit.StartsWith("Remove", StringComparison.Ordinal) ? "" : FormattableString.Invariant($"on: Source.Face(\"#861\"); center: Point3({from.X}mm, {from.Y + 1}mm, 0mm); diameter: 25mm; end: ThroughAll;"))}}
                    within: { {{FormattableString.Invariant(box)}} } }
                {{rest}}
            }
            """, "", new Dictionary<string, string> { ["input.step"] = step });
    }
    private static (double X, double Y) Centre(int face)
    {
        var body = Step242Importer.ImportBody(Ctc01).Value;
        var wall = Surface(body, body.Bindings.FaceBindings.Single(b => b.SourceStepEntityId == face).FaceId).Cylinder!.Value;
        return (System.Math.Round(wall.Origin.X, 6), System.Math.Round(wall.Origin.Y, 6));
    }
    private static SurfaceGeometry Surface(BrepBody body, FaceId face) => body.TryGetFaceSurfaceGeometry(face, out var surface) ? surface! : throw new InvalidOperationException($"Face {face.Value} has no surface.");
    private static string Messages(KernelResult<FirmamentStepExportResult> build) => string.Join(" | ", build.Diagnostics.Select(d => d.Message));
    // Everything a requirement says, without the entity numbers.
    private static string[] Requirements(string step) => Step242SemanticPmiInspector.Inspect(step).Items
        .Select(i => FormattableString.Invariant($"{i.Kind} {i.Value} faces:{i.GeometricFaceEntityIds.Count}")).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void MovingAnUnannotatedHoleKeepsEverySourceRequirement()
    {
        var build = Edit(Ctc01, Plain, (-160, 45), "Replace Source.H with Hole<Shaft> H");
        Assert.True(build.IsSuccess, Messages(build));
        var after = Requirements(build.Value.StepText).ToList();
        foreach (var requirement in Requirements(Ctc01)) Assert.True(after.Remove(requirement), requirement);
        // The moved hole had no size of its own, so it gets a nominal one.
        Assert.Equal("Diameter 25 faces:2", Assert.Single(after));
        Assert.False(build.Value.ImportedHoleRevision!.SourceSemanticsExcluded);
        Assert.True(build.Value.ImportedHoleRevision.SourcePmi!.Records > 0);
        Assert.Empty(build.Value.ImportedHoleRevision.SourcePmi.OnEditedFeature);
        Assert.DoesNotContain("firmament-source-pmi", Messages(build));
    }

    [Fact]
    public void ASizeOnTheMovedHoleFollowsIt()
    {
        var at = Centre(855);
        var build = Edit(Ctc01, Sized, at, "Replace Source.H with Hole<Shaft> H");
        Assert.True(build.IsSuccess, Messages(build));
        Assert.Equal(Requirements(Ctc01), Requirements(build.Value.StepText)); // no second, generated diameter
        Assert.Contains("firmament-source-pmi-governs-edit: 1 source requirement(s) on H", Messages(build));
        var body = Step242Importer.ImportBody(build.Value.StepText).Value;
        var walls = Step242SemanticPmiInspector.Inspect(build.Value.StepText).Items.SelectMany(i => i.GeometricFaceEntityIds)
            .Select(id => Surface(body, body.Bindings.FaceBindings.Single(b => b.SourceStepEntityId == id).FaceId).Cylinder?.Origin).ToArray();
        Assert.Equal(2, walls.OfType<Core.Math.Point3D>().Count(p => System.Math.Abs(p.X - at.X) < 1e-6 && System.Math.Abs(p.Y - at.Y - 1) < 1e-6));
    }

    [Fact]
    public void PatternToleranceAndDatumFixtureIsCarried()
    {
        var directory = Path.Combine(Root, "fixtures/Regression/InlineStep/production");
        var build = FirmamentBuildAndExport.CompileSource(File.ReadAllText(Path.Combine(directory, "ctc03-annotated-hole-move.firmament")), directory);
        Assert.True(build.IsSuccess, Messages(build));
        Assert.Contains("firmament-source-pmi-datum-moved", Messages(build));
        Assert.Contains(build.Value.ImportedHoleRevision!.SourcePmi!.OnEditedFeature, c => c.Consequence == "governs-successor" && c.Kind.EndsWith("_TOLERANCE", StringComparison.Ordinal));
        var source = File.ReadAllText(Directory.GetFiles(Path.Combine(Root, "testdata/step242/nist/CTC"), "nist_ctc_03*.stp").Single());
        Assert.Equal(Requirements(source), Requirements(build.Value.StepText));
    }

    // CTC-01 has no location dimension, so one is added from the hole to a side face.
    private static string WithLocation(int plane) => Ctc01.Insert(Ctc01.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
        #9001=SHAPE_ASPECT('','DIMENSION',#4269,.F.);
        #9002=SHAPE_ASPECT('','DIMENSION',#4269,.F.);
        #9003=GEOMETRIC_ITEM_SPECIFIC_USAGE('','GDT',#9001,#643,#764);
        #9004=GEOMETRIC_ITEM_SPECIFIC_USAGE('','GDT',#9002,#643,#{plane});
        #9005=DIMENSIONAL_LOCATION('linear distance','',#9002,#9001);

        """);

    [Fact]
    public void AMoveThatChangesALocationDimensionIsRefusedWithBothValues()
    {
        var body = Step242Importer.ImportBody(Ctc01).Value;
        int Side(Func<Core.Math.Direction3D, bool> facing) => body.Bindings.FaceBindings.First(b => Surface(body, b.FaceId).Plane is { } p && facing(p.Normal)).SourceStepEntityId!.Value;
        // The hole moves 1 mm along Y: its distance from a face square to X stays, from one square to Y does not.
        var along = Edit(WithLocation(Side(n => System.Math.Abs(n.X) > 1 - 1e-12)), Plain, (-160, 45), "Replace Source.H with Hole<Shaft> H");
        Assert.True(along.IsSuccess, Messages(along));
        Assert.Equal("location-unchanged", Assert.Single(along.Value.ImportedHoleRevision!.SourcePmi!.OnEditedFeature).Consequence);
        Assert.Contains("DIMENSIONAL_LOCATION(", along.Value.StepText);

        var across = Edit(WithLocation(Side(n => System.Math.Abs(n.Y) > 1 - 1e-12)), Plain, (-160, 45), "Replace Source.H with Hole<Shaft> H");
        Assert.False(across.IsSuccess);
        Assert.Matches(@"pmi-edit-contradicts-source: Source dimensional location #9005 'linear distance' measures to the edited feature: it was [\d.]+ mm and would become [\d.]+ mm", Messages(across));
        Assert.Contains("geometryOnly: true", Messages(across));
        Assert.True(Edit(WithLocation(Side(n => System.Math.Abs(n.Y) > 1 - 1e-12)), Plain, (-160, 45), "Replace Source.H with Hole<Shaft> H", "geometryOnly: true").IsSuccess);
    }

    [Fact]
    public void RemovingAHoleKeepsTheOtherRequirementsAndRefusesToOrphanItsOwn()
    {
        var removed = Edit(Ctc01, Plain, (-160, 45), "Remove Source.H");
        Assert.True(removed.IsSuccess, Messages(removed));
        Assert.Equal(Requirements(Ctc01), Requirements(removed.Value.StepText));
        Assert.NotNull(removed.Value.ImportedHoleRemoval!.SourcePmi);

        var orphaned = Edit(Ctc01, Sized, Centre(855), "Remove Source.H");
        Assert.False(orphaned.IsSuccess);
        Assert.Contains("applies to the feature being removed", Messages(orphaned));
    }

    [Fact]
    public void GeometryOnlyStillExcludesEverything()
    {
        var build = Edit(Ctc01, Plain, (-160, 45), "Replace Source.H with Hole<Shaft> H", "geometryOnly: true");
        Assert.True(build.IsSuccess, Messages(build));
        Assert.Equal("Diameter 25 faces:2", Assert.Single(Requirements(build.Value.StepText)));
        Assert.Contains(build.Diagnostics, d => d.Severity == KernelDiagnosticSeverity.Warning && d.Message.StartsWith("firmament-inline-step-source-semantics-excluded", StringComparison.Ordinal));
    }
}
