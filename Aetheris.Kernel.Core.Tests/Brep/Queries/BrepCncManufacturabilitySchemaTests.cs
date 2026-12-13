using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Tests.Brep.Queries;

public sealed class BrepCncManufacturabilitySchemaTests
{
    [Fact]
    public void Evaluate_PassingCanonicalBody_ReturnsPassWithoutIssues()
    {
        var body = BrepPrimitives.CreateBox(4, 3, 2).Value;

        var result = BrepCncManufacturabilitySchema.Evaluate(body, new CncManufacturabilitySchemaInput(0.25d, 0.5d));

        Assert.True(result.IsPass);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Evaluate_LShapedInternalSharpCorner_ViolatesMinimumToolRadius()
    {
        var body = TestStock.LShape();

        var result = BrepCncManufacturabilitySchema.Evaluate(body, new CncManufacturabilitySchemaInput(0.75d, 0.5d));

        Assert.False(result.IsPass);
        var violation = Assert.Single(result.Issues, issue => issue.Kind == CncManufacturabilityIssueKind.Violation && issue.RuleId == CncManufacturabilityRuleIds.MinimumInternalCornerRadius);
        Assert.Equal(0d, violation.MeasuredValue);
        Assert.Equal(0.75d, violation.RequiredThreshold);
        Assert.StartsWith("edge:", violation.Location, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_ThinWall_ViolatesMinimumWallThickness()
    {
        var body = BrepPrimitives.CreateBox(8, .5, 2).Value;

        var result = BrepCncManufacturabilitySchema.Evaluate(body, new CncManufacturabilitySchemaInput(0.25d, 1d));

        Assert.False(result.IsPass);
        Assert.Contains(result.Issues, issue =>
            issue.Kind == CncManufacturabilityIssueKind.Violation
            && issue.RuleId == CncManufacturabilityRuleIds.MinimumWallThickness
            && issue.MeasuredValue.HasValue
            && issue.MeasuredValue.Value < 1d);
    }

    [Fact]
    public void Evaluate_NonPlanarBody_ReturnsExplicitUnsupportedDiagnostic()
    {
        var sphere = BrepPrimitives.CreateSphere(2d).Value;

        var result = BrepCncManufacturabilitySchema.Evaluate(sphere, new CncManufacturabilitySchemaInput(0.5d, 1d));

        Assert.False(result.IsPass);
        Assert.Contains(result.Issues, issue =>
            issue.Kind == CncManufacturabilityIssueKind.Unsupported
            && issue.RuleId == CncManufacturabilityRuleIds.MinimumWallThickness
            && issue.Message.Contains("planar", StringComparison.OrdinalIgnoreCase));
    }
}
