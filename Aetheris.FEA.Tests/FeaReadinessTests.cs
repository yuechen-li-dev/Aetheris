using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;

namespace Aetheris.FEA.Tests;

public class FeaReadinessTests
{
    static string Fixture(string name="cantilever")
    {
        var here=new DirectoryInfo(AppContext.BaseDirectory);
        while(here!=null && !File.Exists(Path.Combine(here.FullName,"Aetheris.slnx"))) here=here.Parent;
        return File.ReadAllText(Path.Combine(here!.FullName,"fixtures","Canonical","FEA",name+".firmament"));
    }

    static LinearElasticAnalysisIr Bind(string source)
    {
        var bound=FirmamentAnalysisCompiler.Compile(source);
        Assert.True(bound.IsSuccess,string.Join("\n",bound.Diagnostics));
        return bound.Analysis!;
    }

    [Theory]
    [InlineData("[X, Y, Z]","[X]","fea-rigid-body-mode")]
    [InlineData("face(+X)","face(-X)","fea-load-on-restraint")]
    [InlineData("-100N","0N","fea-missing-load")]
    [InlineData("Force Tip","Force Root","fea-duplicate-condition-id")]
    [InlineData("Force Tip","Fixed R2 { Region: Beam.face(-X) }\n Force Tip","fea-duplicate-restraint")]
    [InlineData("Force Tip","Force Tip { Region: Beam.face(+X)\nVector: [0N, -1N, 0N] }\n Force Tip","fea-duplicate-condition-id")]
    public void RejectInvalidSource(string original,string replacement,string code)
    {
        var bound=FirmamentAnalysisCompiler.Compile(Fixture().Replace(original,replacement));
        Assert.False(bound.IsSuccess);
        Assert.Contains(bound.Diagnostics,d=>d.Code==code);
    }

    [Theory]
    [InlineData("40mm")]
    [InlineData("45mm")]
    public void LayeredPlateRequiresAThicknessBelowBothInPlaneSpans(string thickness)
    {
        var source=Fixture("layered-plate").Replace("40mm, 2mm", $"40mm, {thickness}");
        var bound=FirmamentAnalysisCompiler.Compile(source);
        Assert.False(bound.IsSuccess);
        Assert.Contains(bound.Diagnostics,d=>d.Code=="layered-span");
    }

    [Fact]
    public void DetectUnrestrainedRotationBeforePcgEvenWithAllThreeTranslationsRestrained()
    {
        var source=Fixture().Replace("Components: [X, Y, Z]","Components: [Y]").Replace("Force Tip","""
            Fixed Guide {
                Region: Beam.face(-Y)
                Components: [X, Z]
            }
            Force Tip
            """);
        var result=LinearElasticSolver.Solve(Bind(source),new(){ObserveSolve=(_,_,_)=>Assert.Fail("Singular system reached PCG")});
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics,d=>d.Code=="fea-rigid-body-mode");
    }

    [Theory]
    [InlineData("cantilever","Beam",1)]
    [InlineData("ExperimentalShell/flat-cantilever","Plate",2)]
    public void SplittingTheClampPreservesResponseAndReactionOwnership(string fixture,string body,int loadAxis)
    {
        var source=Fixture(fixture);
        var ir=Bind(source.Replace("[X, Y, Z]","[X]").Replace("Force Tip",
            $"Fixed Rest {{ Region: {body}.face(-X)\n Components: [Y, Z] }}\nForce Tip"));
        var result=LinearElasticSolver.Solve(ir);
        var control=LinearElasticSolver.Solve(Bind(source));
        Assert.True(result.IsSuccess,string.Join("\n",result.Diagnostics));
        Assert.True(control.IsSuccess);
        Assert.Equal(control.MaximumDisplacementMeters,result.MaximumDisplacementMeters,12);
        var x=result.Reactions.Single(c=>c.ConstraintId=="Root").ForceNewton;
        var rest=result.Reactions.Single(c=>c.ConstraintId=="Rest").ForceNewton;
        Assert.Equal(0,x.Y);
        Assert.Equal(0,x.Z);
        Assert.Equal(0,rest.X);
        Assert.Equal(loadAxis==1 ? 100 : 10,loadAxis==1 ? rest.Y : rest.Z,5);
        Assert.InRange(result.Equilibrium.ResidualNewton.Length,0,1e-5);
        Assert.InRange(result.Equilibrium.Moment!.ResidualNewtonMeters.Length,0,1e-5);
    }

    [Fact]
    public void PureCoupleNeedsMomentBalanceAndCancellationIsNotAnExcitation()
    {
        var source=Fixture().Replace("face(+X)","face(+Z)").Replace("Results:", """
            Force Opposite {
                Region: Beam.face(-Z)
                Vector: [0N, 100N, 0N]
            }
            Results:
            """);
        var result=LinearElasticSolver.Solve(Bind(source));
        Assert.True(result.IsSuccess,string.Join("\n",result.Diagnostics));
        Assert.InRange(result.Equilibrium.AppliedForceNewton.Length,0,1e-9);
        Assert.Equal(2,result.Equilibrium.Moment!.AppliedNewtonMeters.X,9);
        Assert.InRange(result.Equilibrium.Moment.ResidualNewtonMeters.Length,0,1e-6);
        var cancelled=LinearElasticSolver.Solve(Bind(source.Replace("face(-Z)","face(+Z)")));
        Assert.False(cancelled.IsSuccess);
        Assert.Contains(cancelled.Diagnostics,d=>d.Code=="fea-no-free-load");
    }

    [Fact]
    public void RejectOutOfRangeResponseEvenWithStressOutputDisabled()
    {
        foreach(var source in new[]{Fixture().Replace("-100N","-50000N"),
            Fixture("layered-plate").Replace("1.6N","500N")})
        {
            var ir=Bind(source) with {RequestedFields=new HashSet<AnalysisResultField>{AnalysisResultField.Displacement}};
            var result=LinearElasticSolver.Solve(ir);
            Assert.True(result.Solver.Converged);
            Assert.False(result.IsSuccess);
            Assert.Contains(result.Diagnostics,d=>d.Code=="fea-elastic-range-exceeded");
        }
    }

    [Fact]
    public void ReferenceUsesSignedRemoteStressOnlyForCenteredUniaxialLoad()
    {
        var ir=Bind(Fixture("layered-plate").Replace("9.5mm","0mm").Replace("Mode: LayeredPlate","")
            .Replace("MasterGrid: [40, 16]","Lattice: [12, 6, 2]").Replace("Order: 5","")
            .Replace("MaxSubdivisionDepth: 4",""));
        var bending=LinearElasticSolver.Solve(ir);
        Assert.True(bending.IsSuccess);
        Assert.NotEmpty(bending.StressProbes!);
        Assert.All(bending.StressProbes!,p=>Assert.Null(p.KirschReferencePascal));
        var compression=LinearElasticSolver.Solve(ir with {Loads=[ir.Loads[0] with{VectorSi=new(-100,0,0)}]});
        Assert.True(compression.IsSuccess);
        Assert.Equal(-3*100/(.04*.002),compression.StressProbes!.Single(p=>p.Label=="hole-top").KirschReferencePascal!.Value,6);
    }
}
