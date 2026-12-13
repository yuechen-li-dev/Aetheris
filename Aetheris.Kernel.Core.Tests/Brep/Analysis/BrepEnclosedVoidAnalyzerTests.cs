using Aetheris.Kernel.Core.Brep.Analysis;

namespace Aetheris.Kernel.Core.Tests.Brep.Analysis;

public sealed class BrepEnclosedVoidAnalyzerTests
{
    [Fact]
    public void EnclosedSphereIsAVoid()
    {
        var body = TestStock.Import("sphere-cavity");
        var facts = BrepEnclosedVoidAnalyzer.Analyze(body);
        Assert.True(facts.HasEnclosedVoids);
        Assert.Equal(1, facts.EnclosedVoidCount);
        Assert.Equal(Assert.Single(body.ShellRepresentation!.InnerShellIds), Assert.Single(facts.EnclosedVoidShellIds));
    }

    [Theory]
    [InlineData("offset-bore")]
    [InlineData("tapered-bore")]
    [InlineData("slotted-plate")]
    public void ThroughOpeningIsNotAnEnclosedVoid(string stock)
    {
        var facts = BrepEnclosedVoidAnalyzer.Analyze(TestStock.Import(stock));
        Assert.False(facts.HasEnclosedVoids);
        Assert.Equal(0, facts.EnclosedVoidCount);
        Assert.Empty(facts.EnclosedVoidShellIds);
    }
}
