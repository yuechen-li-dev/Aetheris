using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "EdgeFinish")]
public sealed class SelectorBundleTests
{
    private static string Source() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
        "../../../../fixtures/Canonical/Selection/keyed-bore-bundle.firmament"));

    [Theory]
    [InlineData("Left", -15, false)]
    [InlineData("Right", 15, false)]
    [InlineData("Right", 15, true)]
    public void EntryFilletAndStepPmiFollowTheKeyedBundle(string side, double x, bool reorder)
    {
        var source = Source().Replace("BoreSide = Left", "BoreSide = " + side, StringComparison.Ordinal);
        if (reorder)
        {
            const string left = "left => MountSpec { center: Point2(-15mm, 0mm) }";
            const string right = "right => MountSpec { center: Point2(15mm, 0mm) }";
            const string row = "REORDERED_ROW";
            source = source.Replace(left, row, StringComparison.Ordinal).Replace(right, left, StringComparison.Ordinal)
                .Replace(row, right, StringComparison.Ordinal);
            // Exercise selection set operations and named role selections on the reordered rows.
            source = source.Replace("    Modify Plate {", """
                Selection entry = AllOf(bore.Entry, AnyOf(mounts.left.Entry, mounts.right.Entry))
                Selection walls = AnyOf(mounts.left.Wall, mounts.right.Wall)
                Selection wall = Except(walls, Except(walls, bore.Wall))
                Modify Plate {
            """, StringComparison.Ordinal).Replace("target: bore.Entry", "target: entry", StringComparison.Ordinal)
                .Replace("target: bore.Wall", "target: wall", StringComparison.Ordinal);
        }

        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var step = built.Value.StepText;
        var imported = Step242Importer.ImportBody(step);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
        Assert.True(FirmamentManifoldChecker.IsManifold(imported.Value));
        Assert.True(BrepExportPreflight.Validate(imported.Value).IsValid);
        var rolls = imported.Value.Geometry.Surfaces.Select(entry => entry.Value.Torus).OfType<Aetheris.Kernel.Core.Geometry.Surfaces.TorusSurface>().ToArray();
        Assert.NotEmpty(rolls);
        Assert.All(rolls, torus =>
        {
            Assert.Equal(x, torus.Center.X, 8);
            Assert.Equal(0.5, torus.MinorRadius, 8);
            Assert.Equal(3.5, torus.MajorRadius, 8);
            Assert.Equal(7.5, torus.Center.Z, 8);
        });

        var inspected = Step242SemanticPmiInspector.Inspect(step);
        Assert.True(inspected.Success);
        var dimension = Assert.Single(inspected.Items, item => item.AuthoredName == "BoreDiameter");
        Assert.Equal(6, dimension.Value);
        Assert.NotEmpty(dimension.GeometricFaceEntityIds);
        var document = Step242SubsetParser.Parse(step).Value;
        var entities = document.Entities.ToDictionary(entity => entity.Id);
        foreach (var faceId in dimension.GeometricFaceEntityIds)
        {
            var support = Step242SubsetDecoder.ReadReference(entities[faceId], 2, "face surface").Value.TargetId;
            var cylinder = Step242SubsetDecoder.ReadCylindricalSurface(document, entities[support]);
            Assert.True(cylinder.IsSuccess);
            Assert.Equal(x, cylinder.Value.Origin.X, 8);
            Assert.Equal(3, cylinder.Value.Radius, 8);
        }
    }

    [Fact]
    public void ADeletedKeyPointsAtTheAuthoredMatchArm()
    {
        var source = Source().Replace("left => MountSpec", "spare => MountSpec", StringComparison.Ordinal);
        var result = FirmamentV2Parser.Parse(source);
        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.SyntaxDiagnostics, d => d.Code == "firmament-selector-unknown-member");
        var span = Assert.IsType<FirmamentV2SourceSpan>(diagnostic.SourceSpan);
        Assert.Equal("mounts.left", source.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("Right => mounts.right.Wall", "firmament-selector-match")]
    [InlineData("Right => mounts.right.Entry", "firmament-selector-match")]
    [InlineData("", "firmament-selector-match")]
    public void MatchChecksAllArmsBeforeChoosingOne(string replacement, string code)
    {
        var result = FirmamentV2Parser.Parse(Source().Replace("Right => mounts.right", replacement, StringComparison.Ordinal));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.SyntaxDiagnostics, diagnostic => diagnostic.Code == code);
    }

    [Theory]
    [InlineData("AnyOf(bore.Entry, mounts.right.Entry)", "firmament-selector-fillet")]
    [InlineData("AllOf(bore.Entry, mounts.right.Entry)", "firmament-selector-fillet")]
    [InlineData("AnyOf(bore.Entry, mounts.right.Wall)", "firmament-selector-set-kind")]
    public void EntryConsumerRejectsMultipleEmptyAndMixedSelections(string target, string code)
    {
        var source = Source().Replace("target: bore.Entry", "target: " + target, StringComparison.Ordinal);
        var result = FirmamentV2Parser.Parse(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.SyntaxDiagnostics, diagnostic => diagnostic.Code == code);
    }
}
