using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "EdgeFinish")]
public sealed class ChamferM6LoweringTests
{
    [Fact]
    public void RectangularBaseline_UsesSameTypedLoweringBoundary()
    {
        var request = new AirTopFaceBoundaryChamferCompileRequest("Base", "Base.TopBreak", "TopBreak", 10, 8, 6, "+Z", "Boundary", "Chamfer", 1, new AirSourceSpan(0, 1, "test"));
        var ok = AirTopFaceBoundaryChamferCompiler.Lower(request);
        var invalid = AirTopFaceBoundaryChamferCompiler.Lower(request with { Distance = 4 });
        Assert.True(ok.IsSuccess);
        Assert.Equal(3, ok.Value!.Profiles.Count);
        Assert.Equal(ChamferLoweringErrorKind.DistanceTooLarge, invalid.Error!.Kind);
    }
}
