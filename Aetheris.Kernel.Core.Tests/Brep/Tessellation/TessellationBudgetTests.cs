using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;

namespace Aetheris.Kernel.Core.Tests.Brep.Tessellation;

public sealed class TessellationBudgetTests
{
    /// <summary>A loaded machine makes a face wait for a pool thread; that wait is not the face's own time.</summary>
    [Fact]
    public void WaitingForAPoolThreadDoesNotSpendTheTimeLimit()
    {
        var body = BrepPrimitives.CreateCylinder(2d, 10d).Value;
        Assert.True(BrepDisplayTessellator.Tessellate(body).IsSuccess);
        using var release = new ManualResetEvent(false);
        var blockers = Enumerable.Range(0, 16 * Environment.ProcessorCount).Select(_ => Task.Run(() => release.WaitOne())).ToArray();
        var releaser = new Thread(() => { Thread.Sleep(600); release.Set(); });
        releaser.Start();
        var result = BrepDisplayTessellator.TessellateBounded(body, executionTimeout: TimeSpan.FromMilliseconds(250));
        releaser.Join();
        Task.WaitAll(blockers);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
    }
}
