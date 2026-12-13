using Aetheris.Firmament.FrictionLab.CIRLab;

namespace Aetheris.FrictionLab.Tests.CIRLab;

public class ProfileStackExtrudeLabTests
{
    [Fact]
    public void EveryScenarioProducesASingleManifoldStepBody()
    {
        var scenarios = ProfileStackExtrudeLab.Run().Scenarios;
        Assert.Equal(4, scenarios.Count);
        Assert.All(scenarios, result =>
        {
            Assert.True(result.Success, string.Join(" | ", result.Diagnostics));
            Assert.NotNull(result.Body);
            Assert.Contains("MANIFOLD_SOLID_BREP", result.StepMarkers);
            Assert.Contains("CYLINDRICAL_SURFACE", result.StepMarkers);
            Assert.False(result.HasBrepWithVoids);
        });
    }

    [Fact] public void ProfileStackExtrude_RoleMetadataIncludesExpectedSteppedFaces(){var r=ProfileStackExtrudeLab.Run().Scenarios.Single(s=>s.Scenario=="stepped-hole");Assert.Contains(r.SemanticRoles,x=>x.StartsWith("InnerWall_Radius2"));Assert.Contains(r.SemanticRoles,x=>x.Contains("Shoulder_R2"));}
    [Fact] public void ProfileStackExtrude_DeterministicOutput(){var a=ProfileStackExtrudeLab.Run();var b=ProfileStackExtrudeLab.Run();Assert.Equal(string.Join(";",a.Scenarios.Select(x=>$"{x.Scenario}:{x.Status}")),string.Join(";",b.Scenarios.Select(x=>$"{x.Scenario}:{x.Status}")));}
    [Fact] public void ProfileStackExtrude_ReportIsDecisionGrade(){var r=ProfileStackExtrudeLab.Run();Assert.False(string.IsNullOrWhiteSpace(r.Recommendation));Assert.NotEmpty(r.BoundaryNotes);}    
}
