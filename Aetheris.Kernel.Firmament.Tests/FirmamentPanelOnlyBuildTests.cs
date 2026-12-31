using Xunit;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class FirmamentPanelOnlyBuildTests
{
    [Fact]
    public void PanelOnlyBuildCreatesAnOpenSheetWithoutInventingMaterial()
    {
        var result = FirmamentBuildAndExport.CompileSource("""
            Model PanelOnly {
              Units: mm;
              Panel P { Surface: HyperbolicParaboloid { Width: 40mm; Depth: 30mm; Rise: 6mm; } }
            }
            """);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        Assert.Equal("Sheet",result.Value.ExportedBodyCategory);
        Assert.Null(result.Value.RuntimeBody);
        var step = result.Value.StepText;
        Assert.Contains("MANIFOLD_SURFACE_SHAPE_REPRESENTATION", step);
        Assert.Contains("SHELL_BASED_SURFACE_MODEL", step);
        Assert.Contains("OPEN_SHELL", step);
        Assert.Contains("PCURVE(", step);
        Assert.DoesNotContain("CLOSED_SHELL", step);
        Assert.DoesNotContain("MANIFOLD_SOLID_BREP", step);
    }
}
