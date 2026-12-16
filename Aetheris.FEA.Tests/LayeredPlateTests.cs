using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Forge.Host;

namespace Aetheris.FEA.Tests;

public sealed class LayeredPlateTests
{
    static string Source
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir!=null && !File.Exists(Path.Combine(dir.FullName,"Aetheris.slnx"))) dir=dir.Parent;
            return File.ReadAllText(Path.Combine(dir!.FullName,"fixtures","Canonical","FEA","layered-plate.firmament"));
        }
    }

    static string Small => Source.Replace("[40, 16]","[12, 6]").Replace("Depth: 4","Depth: 1")
        .Replace("0mm, 9.5mm","3mm, 4mm");

    static LinearElasticAnalysisIr Compile(string source)
    {
        var c=FirmamentAnalysisCompiler.Compile(source);
        Assert.True(c.IsSuccess,string.Join("\n",c.Diagnostics));
        return c.Analysis!;
    }

    static LinearElasticAnalysisResult Run(string source)
    {
        var result=LinearElasticSolver.Solve(Compile(source));
        Assert.True(result.IsSuccess,string.Join("\n",result.Diagnostics));
        return result;
    }

    [Fact]
    public void NarrowLigamentMatchesIndependentStudyAndPreservesBendingResultants()
    {
        var r=Run(Source);
        var plate=Assert.IsType<LayeredPlateEvidence>(r.LayeredPlate);
        Assert.Null(r.ExperimentalShell);
        Assert.InRange(plate.PeakAbsoluteHoopPascal!.Value,22.834e6,22.837e6);
        Assert.InRange(plate.MeanTipDisplacementMeters!.Value,115.19e-6,115.21e-6);
        Assert.Equal(1440,plate.Rim.Count);
        Assert.InRange(plate.Recovery!.RelativeResidual,0,1e-8);
        Assert.InRange(r.Equilibrium.ResidualNewton.Length,0,1e-6);
        Assert.InRange(r.StrainEnergy!.RelativeResidual,0,1e-7);
        Assert.InRange(plate.ClampMomentNewtonMeter,.159999,.160001);
        Assert.Equal(2*plate.Sections.Count,r.CellFields.Count);
        Assert.True(plate.Rim.Any(s=>s.TopHoopPascal<0) && plate.Rim.Any(s=>s.TopHoopPascal>0));
        Assert.All(plate.Rim,s=>
        {
            Assert.Equal(-s.TopHoopPascal,s.BottomHoopPascal);
            Assert.Equal(1,s.Tangent.Length,12);
            Assert.Equal(2,s.HigherOddHoopPascal.Count);
            // Four Gauss points integrate z times a fifth-order profile exactly.
            double Integrand(double t) => t*(s.LinearTopHoopPascal*t+s.HigherOddHoopPascal[0]*(5*t*t*t-3*t)/2+
                s.HigherOddHoopPascal[1]*(63*Math.Pow(t,5)-70*t*t*t+15*t)/8);
            double integrated=2e-6*(.347854845137454*Integrand(.861136311594053)+.652145154862546*Integrand(.339981043584856));
            Assert.Equal(s.HoopMomentPerWidthNewton,integrated,9);
        });
        Assert.All(r.CellFields,f=>
        {
            Assert.Equal(f.K,f.Section!.NormalizedThickness);
            Assert.Equal("Plate",f.Section.PatchId);
            Assert.Equal((1+f.K)*.001,f.Position.Z,12);
            Assert.Equal(f.StressPascal.XY*1.3/200e9,f.Strain.XY,12);
        });
    }

    [Fact]
    public void RotatedOffsetOpeningTractionAndReversedForceTransformTogether()
    {
        var original=Run(Small);
        var rotated=Run(Small.Replace("100mm, 40mm","40mm, 100mm").Replace("3mm, 4mm","-4mm, 3mm")
            .Replace("face(-X)","face(-Y)").Replace("face(+X)","face(+Y)")
            .Replace("Force Tip","Traction Tip").Replace("0N, 0N, 1.6N","0Pa, 0Pa, -40000Pa"));
        Assert.Equal(-3.2,rotated.Equilibrium.AppliedForceNewton.Z,10);
        Assert.Equal(-2*original.LayeredPlate!.MeanTipDisplacementMeters!.Value,rotated.LayeredPlate!.MeanTipDisplacementMeters!.Value,10);
        Assert.Equal(4*original.StrainEnergy!.AlgebraicJoule,rotated.StrainEnergy!.AlgebraicJoule,10);
        Assert.Equal(.04-original.LayeredPlate.Rim[0].MidpointMeters.Y,rotated.LayeredPlate.Rim[0].MidpointMeters.X,12);
        Assert.Equal(original.LayeredPlate.Rim[0].MidpointMeters.X,rotated.LayeredPlate.Rim[0].MidpointMeters.Y,12);
        foreach(var (a,b) in original.LayeredPlate.Rim.Zip(rotated.LayeredPlate.Rim))
            Assert.InRange(Math.Abs(2*a.TopHoopPascal+b.TopHoopPascal),0,2);
        var old=original.StressFields![0].CauchyStressPascal;
        var turned=rotated.StressFields![0].CauchyStressPascal;
        Assert.InRange(Math.Abs(turned.XX+2*old.YY),0,2);
        Assert.InRange(Math.Abs(turned.XY-2*old.XY),0,2);
    }

    [Fact]
    public void RequestedFieldsControlOutputAndSecondSolve()
    {
        var ir=Compile(Small);
        int solves=0;
        var options=new MechanicsSolveOptions { ObserveSolve=(_,_,_)=>solves++ };
        var displacement=LinearElasticSolver.Solve(ir with { RequestedFields=new HashSet<AnalysisResultField>{AnalysisResultField.Displacement} },options);
        Assert.True(displacement.IsSuccess);
        Assert.Equal(1,solves);
        Assert.NotEmpty(displacement.Displacements);
        Assert.Null(displacement.LayeredPlate!.Recovery);
        Assert.Null(displacement.StrainEnergy);
        Assert.Empty(displacement.StressFields!);
        Assert.Empty(displacement.Reactions);
        foreach (var field in new[]{AnalysisResultField.Stress,AnalysisResultField.Strain})
        {
            solves=0;
            var r=LinearElasticSolver.Solve(ir with { RequestedFields=new HashSet<AnalysisResultField>{field} },options);
            Assert.True(r.IsSuccess);
            Assert.Equal(2,solves);
            Assert.Empty(r.Displacements);
            Assert.Empty(r.CellFields);
            Assert.Equal(field==AnalysisResultField.Stress,r.LayeredPlate!.Rim.Any());
            Assert.Equal(field==AnalysisResultField.Stress,r.StressFields!.Any());
            Assert.Equal(field==AnalysisResultField.Strain,r.StrainFields!.Any());
        }
        var failure=LinearElasticSolver.Solve(ir,new(MaximumIterations:1));
        Assert.False(failure.IsSuccess);
        Assert.Contains(failure.Diagnostics,d=>d.Code=="layered-convergence");
        Assert.Null(failure.LayeredPlate);
    }

    [Theory]
    [InlineData("Order: 5","Order: 4","layered-order")]
    [InlineData("Order: 5","Thickness: 1mm","layered-thickness")]
    [InlineData("Depth: 1","Depth: 5","layered-depth")]
    [InlineData("[12, 6]","[128, 128]","layered-grid")]
    [InlineData("face(-X)","face(-Z)","layered-clamp")]
    [InlineData("[X, Y, Z]","[Z]","layered-clamp")]
    [InlineData("face(+X)","face(+Z)","layered-load")]
    [InlineData("0N, 0N, 1.6N","1N, 0N, 0N","layered-load")]
    public void UnsupportedCasesStopAtBinding(string before,string after,string code)
    {
        var bound=FirmamentAnalysisCompiler.Compile(Small.Replace(before,after));
        Assert.False(bound.IsSuccess);
        Assert.Contains(bound.Diagnostics,d=>d.Code==code);
    }

    [Fact]
    public void ForgeCanSolveUnperforatedPlateFromPositiveEndWithoutAnAbaqusDeck()
    {
        const string source="""
            Template < AppliedForce: float > Model PlateAnalysisTemplate {
                units mm
                solid plate: Box { size: [140, 60, 3] }
                analysis LinearElastic Flex {
                    mode: LayeredPlate
                    body: plate
                    material Steel { youngsModulus: 180GPa
                        poissonRatio: 0.28 }
                    fixed Root { region: plate.face(+X)
                        components: [X, Y, Z] }
                    force Tip { region: plate.face(-X)
                        vector: [0N, 0N, AppliedForce N] }
                    masterGrid: [10, 4]
                    order: 3
                    results: [Displacement, Stress]
                }
            }
            """;
        var template=new ForgeHost().LoadModule("Plate",source).ResolveTemplate("PlateAnalysisTemplate");
        var r=template.Invoke("Plain").Bind("AppliedForce",new ForgeReal(2)).Analyze();
        Assert.True(r.IsSuccess,string.Join("\n",r.Diagnostics));
        Assert.Null(r.Abaqus);
        Assert.Empty(r.NativeResult!.LayeredPlate!.Rim);
        Assert.Null(r.NativeResult.LayeredPlate.PeakAbsoluteHoopPascal);
        Assert.Equal(-1,r.NativeResult.LayeredPlate.SpanDirection.X);
        Assert.NotEmpty(r.NativeResult.StressFields!);
    }
}
