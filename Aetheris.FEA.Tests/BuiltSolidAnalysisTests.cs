using Aetheris.Continuum.Cir;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Geometry;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Tests;

/// <summary>Solids other than boxes and perforated plates: how they are read, and which conditions their faces take.</summary>
public sealed class BuiltSolidAnalysisTests
{
    private static FirmamentAnalysisCompilation Compile(string body, string conditions) => FirmamentAnalysisCompiler.Compile($$"""
        Model Part {
            units: mm
            {{body}}
            Analysis LinearElastic Load {
                Body: Solid
                Material: Standard.Materials.Steel.ASTM_A36
                {{conditions}}
                Results: [Displacement, Stress, ReactionForce]
            }
        }
        """);

    private const string Clamp = "Fixed Root { Region: Solid.face(-Z); Components: [X, Y, Z] }";
    private const string Push = "Force End { Region: Solid.face(+Z); Vector: [10N, 0N, 0N] }";

    private const string Tube = """
        Concept Struct layout on XY {
            Circle2 rim { center: [0mm, 0mm]; radius: 10mm }
            Circle2 bore { center: [0mm, 0mm]; radius: 6mm }
        }
        Profile section using layout { Loop Outer { rim |> TraceLoop } Loop Inner { bore |> TraceLoop } }
        Extrude Solid { profile: section; from: 0mm; to: 10mm }
        Region Bore { faces: [Solid.Side("profile:section.Inner.bore_Curve")] }
        """;

    // These tests read areas, forces and diagnostics, which do not wait on a fine grid.
    private static LinearElasticAnalysisResult SolveCoarsely(FirmamentAnalysisCompilation c)
    {
        var bounds = c.Analysis!.Body.ContinuumRegion.Bounds;
        return LinearElasticSolver.Solve(c.Analysis with { Lattice = new(bounds, 8, 8, 4) });
    }

    private static string Text(FirmamentAnalysisCompilation c) => string.Join("; ", c.Diagnostics.Select(d => d.Code + ": " + d.Message));

    [Theory]
    [InlineData("Cylinder Solid { radius: 5mm; height: 20mm }")]
    [InlineData("Torus Solid { MajorRadius: 12mm; MinorRadius: 3mm }")]
    [InlineData("Sphere Solid { radius: 7mm }")]
    [InlineData("Cone Solid { bottomRadius: 8mm; topRadius: 3mm; height: 12mm }")]
    public void ARoundSolidIsReadByItsExactSurfaces(string body)
    {
        var compiled = Compile(body, body.StartsWith("Cyl") || body.StartsWith("Cone") ? Clamp + Push : "Fixed Root { Region: Solid.face(#1) }" + Push.Replace("face(+Z)", "face(#1)"));
        var region = compiled.Analysis?.Body.ContinuumRegion;
        // A body with no flat face still has a region; build one directly from the exported part.
        if (region is null)
        {
            var step = Aetheris.Kernel.Firmament.FirmamentBuildAndExport.CompileSource($"Model Part {{ units: mm; {body} }}");
            Assert.True(step.IsSuccess, string.Join("; ", step.Diagnostics.Select(d => d.Message)));
            region = new ImportedBrepAnalysisRegion(new("part"), Aetheris.Kernel.Core.Step242.Step242Importer.ImportBody(step.Value.StepText).Value);
        }
        var b = region.Bounds; var size = b.Max - b.Min; var middle = b.Min + size * .5;
        var random = new Random(7);
        for (var i = 0; i < 4000; i++)
        {
            var p = new Point3D(b.Min.X + size.X * random.NextDouble(), b.Min.Y + size.Y * random.NextDouble(), b.Min.Z + size.Z * random.NextDouble());
            // A sphere and a torus are built about the origin; the others stand on their base.
            var d = (p - (body[0] is 'T' or 'S' ? Point3D.Origin : middle)) * 1000;
            var flat = size.X < size.Y * .9 ? 0 : size.Y < size.X * .9 ? 1 : 2;        // the torus lies in the plane across its thin side
            double h = flat == 0 ? d.X : flat == 1 ? d.Y : d.Z, r = Math.Sqrt(d.LengthSquared - h * h);
            var inside = body[..2] switch
            {
                "Cy" => Math.Sqrt(d.X * d.X + d.Y * d.Y) - 5,
                "To" => Math.Sqrt((r - 12) * (r - 12) + h * h) - 3,
                "Sp" => d.Length - 7,
                _ => Math.Sqrt(d.X * d.X + d.Y * d.Y) - (8 - 5 * (p.Z - b.Min.Z) * 1000 / 12),
            };
            if (Math.Abs(inside) > 1e-6) Assert.Equal(inside < 0, region.Contains(p));
        }
        Assert.Equal(ContinuumPointClassification.Outside, region.Classify(b.Max + size));
    }

    [Fact]
    public void TheSlowerQueryIsAskedLittle()
    {
        var region = Assert.IsType<ImportedBrepAnalysisRegion>(Compile("Cylinder Solid { radius: 5mm; height: 20mm }", Clamp + Push).Analysis!.Body.ContinuumRegion);
        var before = region.SlowQueries;
        var b = region.Bounds; var size = b.Max - b.Min;
        for (var i = 0; i < 100_000; i++) region.Classify(new(b.Min.X + size.X * (i % 50 + .5) / 50, b.Min.Y + size.Y * (i / 50 % 50 + .5) / 50, b.Min.Z + size.Z * (i / 2500 + .5) / 40));
        Assert.InRange(region.SlowQueries - before, 0, 60_000);
        // A box clear of every face is wholly in or out.
        Assert.Equal(ContinuumBoundsClassification.Inside, region.ClassifyBounds(new(new(-.001, -.001, .008), new(.001, .001, .010))));
        Assert.Equal(ContinuumBoundsClassification.Outside, region.ClassifyBounds(new(new(.0045, .0045, .008), new(.005, .005, .009))));
        Assert.Equal(ContinuumBoundsClassification.Cut, region.ClassifyBounds(new(new(.004, -.001, .008), new(.006, .001, .010))));
    }

    [Fact]
    public void PressureInABoreHasTheBoresAreaAndNoResultant()
    {
        var compiled = Compile(Tube, Clamp + "Pressure Inside { Region: Bore; Value: 1MPa }");
        Assert.True(compiled.IsSuccess, Text(compiled));
        var result = SolveCoarsely(compiled);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        // However many faces the bore has.
        Assert.InRange(result.BoundaryLoads!.Sum(l => l.ExactArea) / (2 * Math.PI * .006 * .010), 1 - 1e-9, 1 + 1e-9);
        Assert.InRange(result.BoundaryLoads!.Aggregate(Vector3D.Zero, (sum, l) => sum + l.IntegratedResultant).Length, 0, 1e-6);
    }

    [Fact]
    public void ADrilledAndSideDrilledStockIsAnalysedAsItsBrep()
    {
        var compiled = Compile("""
            Concept Struct layout on XY {
                Polygon2<Explicit> outline { points: [[-15mm, -10mm], [15mm, -10mm], [15mm, 10mm], [-15mm, 10mm]] }
            }
            Profile section using layout { Loop Outer { outline |> TraceLoop } }
            Extrude Solid { profile: section; from: 0mm; to: 10mm }
            Modify Solid { Hole<Shaft> Cross { On: face(Solid.Side("profile:section.Outer.Vertex1_Vertex2")); Center: Point2(15mm, 5mm); Diameter: 4mm; End: ThroughAll } }
            """, Clamp + Push);
        Assert.True(compiled.IsSuccess, Text(compiled));
        var region = compiled.Analysis!.Body.ContinuumRegion;
        Assert.False(region.Contains(new(0, .005, .005)));
        Assert.True(region.Contains(new(0, .0071, .005)));
        var result = LinearElasticSolver.Solve(compiled.Analysis!);
        Assert.InRange(result.Leaves.Sum(l => l.Volume) / ((30 * 20 * 10 - Math.PI * 4 * 30) * 1e-9), .999, 1.001);
    }

    [Fact]
    public void AMomentIsAPureCouple()
    {
        // The tractions on the end add up to the couple and to no force.
        var compiled = Compile("Box Solid { size: [20mm, 20mm, 60mm] }", "Fixed Root { Region: Solid.face(-Z); Components: [Z] } Fixed Edge { Region: Solid.face(-X); Components: [X] } Fixed Side { Region: Solid.face(-Y); Components: [Y] } Moment Bend { Region: Solid.face(+Z); Vector: [0Nm, 1000Nmm, 0Nm] }");
        Assert.True(compiled.IsSuccess, Text(compiled));
        Assert.Equal(1, compiled.Analysis!.Loads.Single().VectorSi.Y, 12);
        var result = LinearElasticSolver.Solve(compiled.Analysis!, new(CellOrder: SolidCellOrder.Quadratic));
        var load = Assert.Single(result.BoundaryLoads!);
        Assert.InRange(load.IntegratedResultant.Length, 0, 1e-9);
        Assert.InRange((load.IntegratedMoment - new Vector3D(0, 1, 0)).Length, 0, 1e-9);
    }

    [Theory]
    [InlineData("Fixed Root { Region: Solid.face(-Z) } Moment Twist { Region: Solid.face(+Z); Vector: [0N, 0N, 1N] }", "fea-invalid-load")]
    [InlineData("Fixed Root { Region: Solid.face(-X) } Force End { Region: Solid.face(+Z); Vector: [1N, 0N, 0N] }", "fea-boundary-region-unresolved")]
    public void AConditionTheSolidCannotTakeSaysWhy(string conditions, string code)
    {
        var compiled = Compile("Cylinder Solid { radius: 5mm; height: 20mm }", conditions);
        var codes = compiled.Diagnostics.Select(d => d.Code).Concat(compiled.Analysis is { } a ? LinearElasticSolver.Solve(a).Diagnostics.Select(d => d.Code) : []);
        Assert.Contains(code, codes);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ACurvedFaceIsHeldInAllDirectionsOrNone()
    {
        var compiled = Compile(Tube,
            "Fixed Pin { Region: Bore; Components: [X, Y] } Fixed Slide { Region: Solid.face(-Z); Components: [Z] } Force End { Region: Solid.face(+Z); Vector: [10N, 0N, 0N] }");
        Assert.True(compiled.IsSuccess, Text(compiled));
        Assert.Contains(SolveCoarsely(compiled).Diagnostics, d => d.Code == "fea-curved-partial-restraint");
        var held = Compile(Tube,
            "Fixed Pin { Region: Bore; Components: [X, Y, Z] } Force End { Region: Solid.face(+Z); Vector: [10N, 0N, 0N] }");
        var result = SolveCoarsely(held);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.InRange((result.Equilibrium.ReactionForceNewton + new Vector3D(10, 0, 0)).Length, 0, 1e-4);
    }
}
