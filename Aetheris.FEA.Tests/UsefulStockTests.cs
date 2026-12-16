using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.FEA.Abaqus;

namespace Aetheris.FEA.Tests;

public class UsefulStockTests
{
    static string Fixture(string name)
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        while(dir!=null && !File.Exists(Path.Combine(dir.FullName,"Aetheris.slnx"))) dir=dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName,"fixtures","Canonical","FEA",name+".firmament"));
    }

    static LinearElasticAnalysisIr Bind(string source)
    {
        var c=FirmamentAnalysisCompiler.Compile(source);
        Assert.True(c.IsSuccess,string.Join("\n",c.Diagnostics));
        return c.Analysis!;
    }

    [Theory]
    [InlineData("400N, 0N",400,0)]
    [InlineData("-300N, 200N",-300,200)]
    public void DistributedBearingAndBackingBalanceAtTheAuthoredBore(string vector,double x,double y)
    {
        var a=Bind(Fixture("pin-plate").Replace("400N, 0N",vector));
        Assert.Equal(2,a.Body.Openings.Count);
        var region=a.Body.ContinuumRegion;
        Assert.False(region.Contains(new(.075,.025,.005)));
        Assert.False(region.Contains(new(.035,.030,.005)));
        Assert.True(region.Contains(new(.050,.025,.005)));
        var r=LinearElasticSolver.Solve(a);
        Assert.True(r.IsSuccess,string.Join("\n",r.Diagnostics));
        var load=Assert.Single(r.BoundaryLoads!);
        Assert.Equal(x,load.IntegratedResultant.X,8);
        Assert.Equal(y,load.IntegratedResultant.Y,8);
        Assert.Equal(.075*y-.025*x,load.IntegratedMoment.Z,8);
        Assert.Equal(Math.PI*.01*.01,load.IntegratedArea,10);
        Assert.True(load.QuadraturePoints>100);
        Assert.True(r.Equilibrium.ResidualNewton.Length<1e-4);
        Assert.True(r.Equilibrium.Moment!.ResidualNewtonMeters.Length<1e-5);
        Assert.Equal(BoundaryEnforcementKind.ElasticFoundation,Assert.Single(r.NumericalLowering!.BoundaryEnforcements).Enforcement);
        Assert.Throws<NotSupportedException>(()=>AbaqusInpExporter.Export(a));
    }

    [Theory]
    [InlineData("Plate.Pin","Plate.Typo")]
    [InlineData("400N, 0N, 0N","0N, 0N, 200N")]
    [InlineData("0.01mm","0mm")]
    [InlineData("-15mm, 5mm","10mm, 0mm")]
    [InlineData("Diameter: 10mm","Diameter: 80mm")]
    public void InvalidOpeningOrSupportRejects(string before,string after)
        => Assert.False(FirmamentAnalysisCompiler.Compile(Fixture("pin-plate").Replace(before,after)).IsSuccess);

    [Fact]
    public void UniformFoundationAddsItsExactComplianceToTheAxialPatch()
    {
        var a=Bind(Fixture("cantilever").Replace("Fixed Root","Foundation Root")
            .Replace("Components: [X, Y, Z]","Pressure: 1MPa\n Compression: 0.01mm")
            .Replace("0N, -100N, 0N","100N, 0N, 0N")
            .Replace("Material: Standard.Materials.Aluminum.6061_T6","Material Control { YoungsModulus: 70GPa\n PoissonRatio: 0 }"));
        var r=LinearElasticSolver.Solve(a);
        Assert.True(r.IsSuccess,string.Join("\n",r.Diagnostics));
        double compression=100/(.02*.02*1e11);
        double stretch=100*.12/(.02*.02*70e9);
        Assert.Equal(compression+stretch,r.MaximumDisplacementMeters,11);
    }

    [Fact]
    public void SlotFollowsTheProfileAndRotation()
    {
        var src=Fixture("slotted-strap");
        var a=Bind(src);
        var b=Bind(src.Replace("Vector2(1, 0)","Vector2(0, 1)"));
        Assert.False(a.Body.ContinuumRegion.Contains(new(.082,.030,.004)));
        Assert.True(b.Body.ContinuumRegion.Contains(new(.082,.030,.004)));
        Assert.False(b.Body.ContinuumRegion.Contains(new(.060,.052,.004)));
        Assert.True(a.Body.ContinuumRegion.Contains(new(.083,.039,.004)));
        Assert.True(LinearElasticSolver.Solve(a).IsSuccess);
    }

    [Theory]
    [InlineData("1, 0")]
    [InlineData("0, 1")]
    public void LayeredSlotUsesTheMaterialSideOfGridAlignedWalls(string direction)
    {
        var source=Fixture("slotted-strap").Replace("Vector2(1, 0)",$"Vector2({direction})")
            .Replace("Lattice: [24, 12, 2]","Mode: LayeredPlate\n MasterGrid: [24, 12]\n MaxSubdivisionDepth: 2")
            .Replace("500N, 0N, 0N","0N, 0N, 50N");
        var r=LinearElasticSolver.Solve(Bind(source));
        Assert.True(r.IsSuccess,string.Join("\n",r.Diagnostics));
        Assert.True(r.LayeredPlate!.RelativeAreaError<1e-8);
        Assert.Equal(1440,r.LayeredPlate.Rim.Count);
        Assert.All(r.LayeredPlate.Rim,s=>Assert.Equal("Relief",s.Opening));
        Assert.False(FirmamentAnalysisCompiler.Compile(source.Replace("units: mm","units: cm")).IsSuccess);
        Assert.False(FirmamentAnalysisCompiler.Compile(source.Replace($"Vector2({direction})","Vector2(1, 1)")).IsSuccess);
    }

    [Fact]
    public void LayeredPlateReportsBothFreeRims()
    {
        var source=Fixture("layered-plate").Replace("Hole<Shaft> Opening","""
            Hole<Shaft> Extra {
                on: +Z
                center: Point2(30mm, 0mm)
                diameter: 4mm
                end: ThroughAll
            }
            Hole<Shaft> Opening
            """).Replace("MaxSubdivisionDepth: 4","MaxSubdivisionDepth: 2");
        var r=LinearElasticSolver.Solve(Bind(source));
        Assert.True(r.IsSuccess,string.Join("\n",r.Diagnostics));
        Assert.True(r.LayeredPlate!.RelativeAreaError<1e-8);
        Assert.Equal(1440,r.LayeredPlate.Rim.Count(s=>s.Opening=="Extra"));
        Assert.Equal(1440,r.LayeredPlate.Rim.Count(s=>s.Opening=="Opening"));
    }

    [Fact, Trait("Category","Slow")]
    public void FoldedChannelUsesBoundedFactorAndStillReportsMomentError()
    {
        var a=Bind(Fixture("ExperimentalShell/native-u-channel").Replace("[2, 2]","[4, 4]"));
        var result=LinearElasticSolver.Solve(a,new(RelativeResidualTolerance:1e-8,MaximumIterations:10000));
        Assert.True(result.IsSuccess,string.Join("\n",result.Diagnostics));
        Assert.Contains("skyline",result.ExperimentalShell!.Solver!.Preconditioner);
        Assert.True(result.Solver.Iterations<10);
        Assert.Contains(result.Diagnostics,d=>d.Code=="fea-moment-imbalance");
    }
}
