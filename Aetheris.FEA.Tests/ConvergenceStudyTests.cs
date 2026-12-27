using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;

namespace Aetheris.FEA.Tests;

public sealed class ConvergenceStudyTests
{
    static string Fixture(string name)
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        while(dir!=null && !File.Exists(Path.Combine(dir.FullName,"Aetheris.slnx"))) dir=dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName,"fixtures","Canonical","FEA",name+".firmament"));
    }

    static LinearElasticAnalysisIr Bind(string source)
    {
        var compiled=FirmamentAnalysisCompiler.Compile(source);
        Assert.True(compiled.IsSuccess,string.Join("\n",compiled.Diagnostics));
        return compiled.Analysis!;
    }

    [Fact]
    public void AxialPatchInterpolatesSignedDisplacementAndNormalStressAtTheSameMaterialPoint()
    {
        var beam=Bind(Fixture("cantilever").Replace("0N, -100N, 0N","-100N, 0N, 0N")
            .Replace("Material: Standard.Materials.Aluminum.6061_T6","Material Control { YoungsModulus: 70GPa\n PoissonRatio: 0 }")
            .Replace("[12, 2, 2]","[4, 2, 2]"));
        var (_,study)=ConvergenceStudy.Solve(beam,new(),new([
            new("mid",new(.051,.012,.011),DisplacementComponent.X),
            new("outside",new(.121,.01,.01),DisplacementComponent.X)]));
        var q=study!.Quantities.ToDictionary(x=>x.Name);
        Assert.Equal(4,study.Runs.Count);
        Assert.Equal("converged",q["probe.mid"].Status);
        Assert.Equal(-.051*250000/70e9,q["probe.mid"].Value!.Value,12);
        Assert.Equal("converged",q["normal.mid"].Status);
        Assert.Equal(-250000,q["normal.mid"].Value!.Value,2);
        Assert.Equal(250000,q["vonMises.mid"].Value!.Value,2);
        Assert.Null(q["yieldFactor.mid"].Value);
        Assert.Equal(-100,q["section.force.X"].Value!.Value,6);
        Assert.Equal(100,q["reaction.Root.X"].Value!.Value,5);
        Assert.Equal("unresolved",q["probe.outside"].Status);
        Assert.Null(q["probe.outside"].Value);
        Assert.Null(q["normal.outside"].Value);
    }

    [Fact]
    public void PlateSeparatesMotionFromUnderresolvedStressAndNeverSnapsIntoMaterial()
    {
        var a=Bind(Fixture("layered-plate").Replace("9.5mm","9.9mm").Replace("[40, 16]","[12, 6]").Replace("Depth: 4","Depth: 0"));
        var (_,study)=ConvergenceStudy.Solve(a,new(RelativeResidualTolerance:1e-8,MaximumIterations:15000),new([
            new("tip",new(.1,.02,.001),DisplacementComponent.Z),
            new("void",new(.05,.0299,.001),DisplacementComponent.Z)],MaxRefinements:3));
        Assert.Equal(6,study!.Runs.Count);
        Assert.Contains("shift",study.Runs[^1].Kind);
        Assert.Equal(3,study.Runs[^1].RimSplits);
        var q=study.Quantities.ToDictionary(x=>x.Name);
        Assert.Equal("converged",q["tipZ"].Status);
        Assert.True(q["probe.tip"].Value>0);
        Assert.Null(q["probe.void"].Value);
        Assert.Equal("unresolved",q["rimPeak"].Status);
        Assert.Contains("ligament",q["rimPeak"].Reason);
        Assert.Equal("unresolved",q["yieldFactor"].Status);
        Assert.Equal(-.08,q["section.moment.Y"].Value!.Value,8);
    }

    [Fact]
    public void OnlyEligibleTransverseStockCanSwitchWithConsent()
    {
        string source=Fixture("cantilever").Replace("[120mm, 20mm, 20mm]","[120mm, 20mm, 2mm]").Replace("0N, -100N, 0N","0N, 0N, -1N");
        var a=Bind(source);
        Assert.Same(a,AnalysisStrategy.Select(a,false).Analysis);
        var auto=AnalysisStrategy.Select(a,true);
        Assert.Equal(AnalysisMode.LayeredPlate,auto.Analysis.Mode);
        Assert.Same(a.Loads,auto.Analysis.Loads);
        Assert.Same(a.Constraints,auto.Analysis.Constraints);
        Assert.Equal(3,auto.Decision.Candidates.Count);
        var axial=Bind(source.Replace("0N, 0N, -1N","-1N, 0N, 0N"));
        Assert.Same(axial,AnalysisStrategy.Select(axial,true).Analysis);
        var shell=Bind(Fixture("ExperimentalShell/native-l-bracket"));
        Assert.Same(shell,AnalysisStrategy.Select(shell,true).Analysis);
    }

    [Fact]
    public void CannotQualifyAFailedSolveOrCompareDuplicateProbes()
    {
        var a=Bind(Fixture("cantilever"));
        var p=new DisplacementProbe("tip",new(.12,.01,.01),DisplacementComponent.X);
        Assert.Throws<ArgumentException>(()=>ConvergenceStudy.Solve(a,new(),new([p,p])));
        // Zero iterations fail with any preconditioner; an exact factor converges in one.
        var (response,study)=ConvergenceStudy.Solve(a,new(MaximumIterations:0),new([]));
        Assert.False(response.IsSuccess);
        Assert.Null(study);
    }
}
