using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Garment;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Experimental")]
public sealed class GarmentAuthoringTests
{
    [Fact]
    public void ExcessivePanelFillReturnsAnOwnedBudgetDiagnostic()
    {
        const string source = """
            schema Garment
            Rect2 blank { center: [0mm, 0mm]; size: [20000mm, 20000mm]; }
            Profile cut { from: blank; }
            Garment test {
              meshSize: 20mm;
              Fabric cotton { thickness: 2mm; arealDensity: 0.2; }
              Panel sheet { profile: cut; origin: [0mm, 0mm, 0mm]; }
            }
            """;
        var result = GarmentCompiler.Compile(source, "budget.firmament");
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "garment-mesh-budget"
            && diagnostic.SourceIdentity == "budget.firmament");
    }

    [Theory]
    [InlineData("shorts", 4, 8)]
    [InlineData("skirt", 2, 2)]
    public void RealGarmentsCompileThroughSharedRecipesAndRetainRestPatterns(string name, int panels, int seams)
    {
        var first = Compile(name);
        var second = Compile(name);
        Assert.Equal(panels, first.Panels.Length);
        Assert.Equal(seams, first.Source.Stitches.Length);
        Assert.NotEmpty(first.Source.Features);
        Assert.Equal("Profile", first.Source.Features[0].ReturnType);
        Assert.Equal(first.Cut.ContentKey, second.Cut.ContentKey);
        Assert.Equal(first.Cut.Indices.ToArray(), second.Cut.Indices.ToArray());
        Assert.All(first.Seams, seam => Assert.All(seam.Pairs, pair => Assert.NotEqual(pair.A, pair.B)));
        Assert.NotEmpty(first.Stays);
    }

    [Fact]
    public void RemeshingKeepsSemanticEdgesAndMatchesBothSidesOfEverySeam()
    {
        var coarse = Compile("shorts");
        var fine = GarmentCompiler.Compile(Source("shorts").Replace("meshSize: 20mm", "meshSize: 14mm"));
        Assert.True(fine.IsSuccess, string.Join("; ", fine.Diagnostics));
        Assert.True(fine.Garment!.Cut.Positions.Length > coarse.Cut.Positions.Length);
        Assert.Equal(coarse.Source.Stitches.ToArray(), fine.Garment.Source.Stitches.ToArray());
        Assert.All(coarse.Panels, panel => Assert.Equal(panel.Edges.Keys.Order(), fine.Garment.Panels.Single(p => p.Identity == panel.Identity).Edges.Keys.Order()));
        Assert.All(fine.Garment.Seams.Zip(coarse.Seams), pair => Assert.True(pair.First.Pairs.Length > pair.Second.Pairs.Length));
    }

    [Theory]
    [InlineData("schema Garment", "schema Mechanical", "firmament-schema-mismatch")]
    [InlineData("schema Garment", "", "garment-schema-required")]
    [InlineData("profile: skirtCut", "profile: missing", "garment-profile-invalid")]
    [InlineData("panels.front.edges.Left", "panels.front.edges.missing", "garment-stitch-edge-unknown")]
    [InlineData("orientation: Reversed", "orientation: Twisted", "garment-stitch-orientation")]
    [InlineData("panels.back.edges.Top]", "panels.back.edges.missing]", "garment-stay-edge-unknown")]
    [InlineData("length: 0.62", "length: 4", "garment-stay-properties")]
    [InlineData("grain: [0, 1]", "grain: [0, 2]", "garment-grain-invalid")]
    [InlineData("v: [0, 0, 1]", "v: [0, 0, 2]", "garment-panel-frame-invalid")]
    [InlineData("meshSize: 20mm", "meshSize: 1mm", "garment-mesh-budget")]
    [InlineData("pose: fitting", "pose: Walk", "humanoid-pose-reference")]
    [InlineData("front => SidePlacement", "front: SidePlacement", "firmament-v2-static-set-entry")]
    public void InvalidAuthoringStopsWithAnOwnedDiagnostic(string before, string after, string code)
    {
        var compiled = GarmentCompiler.Compile(Source("skirt").Replace(before, after));
        Assert.False(compiled.IsSuccess);
        Assert.Contains(compiled.Diagnostics, diagnostic => diagnostic.Code.StartsWith(code, StringComparison.Ordinal));
    }

    [Fact]
    public void FormatterPreservesAuthoredNamesAndProducesTheSameGarment()
    {
        string source = Source("skirt");
        string historical = source.Replace("meshSize:", "MeshSize:").Replace("profile:", "Profile:")
            .Replace("origin: side.origin;", "Origin: side.origin;").Replace("orientation:", "Orientation:");
        var preferred = FirmamentSourceSpelling.Prefer(historical);
        Assert.Contains("Interface<Stitch> leftSide", preferred);
        Assert.Contains("panels.front.edges.Left", preferred);
        Assert.Contains("meshSize:", preferred);
        preferred = FirmamentLanguageAnalysisService.Format(historical, "skirt.firmament", "1").Text;
        var formatted = GarmentCompiler.Compile(preferred);
        Assert.True(formatted.IsSuccess, string.Join("; ", formatted.Diagnostics) + "\n" + preferred);
        Assert.Equal(GarmentCompiler.Compile(source).Garment!.Cut.ContentKey, formatted.Garment!.Cut.ContentKey);
        Assert.Empty(FirmamentLanguageAnalysisService.Analyze(source, "skirt.firmament", "1").Diagnostics);
    }

    [Fact]
    public void GeneratedGarmentEntryAndNestedCompletionUseTheOwnerSchemas()
    {
        string source = FirmamentSemanticSchemas.Get("Garment")!.Entry!;
        var compiled = GarmentCompiler.Compile(source);
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics));
        string panel = "schema Garment\nGarment Outfit { Panel front {\n ";
        var fields = FirmamentLanguageService.Complete(panel, "draft.firmament", "1", panel.Length);
        Assert.Equal("Panel", fields.Context);
        Assert.Contains(fields.Fields, field => field.Name == "Profile");
        string seam = "schema Garment\nGarment Outfit { Interface<Stitch> side {\n orientation: ";
        var choices = FirmamentLanguageService.Complete(seam, "draft.firmament", "1", seam.Length);
        Assert.Equal("Value", choices.Context);
        Assert.Contains("Reversed", choices.Values!);
        string root = "schema Garment\nGarment Outfit {\n ";
        var entries = FirmamentLanguageService.Complete(root, "draft.firmament", "1", root.Length);
        Assert.Contains(entries.Entries!, entry => entry.Name == "Panel");
    }

    private static CompiledGarment Compile(string name)
    {
        var result = GarmentCompiler.Compile(Source(name));
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics));
        return result.Garment!;
    }

    private static string Source(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Aetheris.slnx")))
        {
            root = root.Parent;
        }
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "fixtures", "Canonical", "Garment", name + ".firmament"));
    }
}
