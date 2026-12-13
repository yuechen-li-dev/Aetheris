using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Core.Tests.Step242;

public sealed class StepLoopOrientationTests
{
    [Fact]
    public void ExtrudedBoxCapsWindAboutTheirOutwardNormals()
        => AssertEachEdgeUsedOnceEachWay(Step242Exporter.ExportBody(BrepPrimitives.CreateBox(80, 50, 25).Value).Value);

    [Fact]
    public void ThroughHoleExportsConsistentRimsAndSeam()
    {
        var body = Brep.TestStock.DrilledPlate(40, 30, 6, 4);
        var step = Step242Exporter.ExportBody(body);
        Assert.True(step.IsSuccess);
        AssertEachEdgeUsedOnceEachWay(step.Value);
        Assert.DoesNotContain(step.Diagnostics, d => d.Message.StartsWith("step-export-face-normal-inverted", StringComparison.Ordinal));
    }

    private static void AssertEachEdgeUsedOnceEachWay(string step)
    {
        var uses = Regex.Matches(step, @"ORIENTED_EDGE\(\$,\$,\$,#(\d+),\.(T|F)\.\)")
            .GroupBy(m => m.Groups[1].Value, m => m.Groups[2].Value);
        Assert.NotEmpty(uses);
        Assert.All(uses, edge => Assert.Equal(["F", "T"], edge.Order(StringComparer.Ordinal)));
    }
}
