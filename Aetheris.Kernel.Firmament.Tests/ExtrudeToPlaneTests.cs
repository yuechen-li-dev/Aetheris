using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>An Extrude's from and to may name a Plane of a layout. The walls run up to it, however it is turned.</summary>
[Trait("Suite", "Profile")]
public sealed class ExtrudeToPlaneTests
{
    private const string Square = "Rect2 O { center: [0mm,0mm]; size: [40mm,40mm] }", Rounded = "RoundedRect2 O { center: [0mm,0mm]; size: [40mm,40mm]; radius: 6mm }", Round = "Circle2 O { center: [0mm,0mm]; radius: 20mm }\n  Circle2 I { center: [0mm,0mm]; radius: 17mm }";

    private static string Tube(string shape, string start, string end, string at = "200mm", string from = "Ends.A", string more = "") => $$"""
        Model M {
          units: mm
          {{shape}}
          Profile S { Loop Outer { O |> TraceLoop } Loop Inner { {{(shape == Round ? "I |> TraceLoop" : "O |> TraceLoop |> Inset(3mm, Round)")}} } }
          Concept Struct Ends {
            Plane A { origin: [0mm,0mm,0mm]; normal: {{start}} }
            Plane B { origin: [0mm,0mm,{{at}}]; normal: {{end}} }
          }
          Extrude Body { profile: S; from: {{from}}; to: Ends.B }
          {{more}}
        }
        """;

    [Theory]
    [InlineData(Square, 444d, SurfaceGeometryKind.Plane)]
    [InlineData(Rounded, 444d - (4 - Math.PI) * 27, SurfaceGeometryKind.Cylinder)]
    [InlineData(Round, Math.PI * 111, SurfaceGeometryKind.Cylinder)]
    public void ACutLeavesTheSectionTimesTheLengthOfTheAxis(string shape, double area, SurfaceGeometryKind walls)
    {
        // The section is centred on the axis, so what a cut takes from one side it leaves on the other.
        var built = FirmamentBuildAndExport.CompileSource(Tube(shape, "[0.2,0.3,1]", "[0.5,-0.7,1]"));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var body = Step242Importer.ImportBody(built.Value.StepText).Value;
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass));
        Assert.Equal(area * 200, mass.AbsoluteVolume, 0.02);
        Assert.Contains(body.Topology.Faces, f => body.TryGetFaceSurfaceGeometry(f.Id, out var s) && s!.Kind == walls);
        // Every vertex lies on one of the two planes.
        Assert.All(body.Topology.Vertices, v =>
        {
            Assert.True(body.TryGetVertexPoint(v.Id, out var p));
            Assert.Equal(0d, Math.Min(Math.Abs(0.2 * p.X + 0.3 * p.Y + p.Z), Math.Abs(0.5 * p.X - 0.7 * p.Y + p.Z - 200)), 1e-9);
        });
        Assert.Equal(shape == Round ? 4 : shape == Rounded ? 16 : 0, built.Value.StepText.Split("ELLIPSE(").Length - 1);
    }

    [Fact]
    public void ASquarePlaneIsTheSameAsItsHeight()
    {
        var byHeight = FirmamentBuildAndExport.CompileSource(Tube(Square, "[0,0,1]", "[0,0,1]").Replace("from: Ends.A; to: Ends.B", "from: 0mm; to: 200mm"));
        Assert.Equal(byHeight.Value.StepText, FirmamentBuildAndExport.CompileSource(Tube(Square, "[0,0,1]", "[0,0,-1]")).Value.StepText);
    }

    [Theory]
    [InlineData("[-1,0,1]", "[1,0,1]", "30mm", "Ends.A", "", "profile-extrusion-ends-cross")]
    [InlineData("[0,0,1]", "[1,0,0]", "30mm", "Ends.A", "", "profile-extrusion-end-parallel")]
    [InlineData("[0,0,1]", "[0,0,1]", "30mm", "Ends.Nowhere", "", "profile-extrusion-end-unresolved")]
    [InlineData("[0,0,1]", "[1,0,2]", "90mm", "Ends.A", "Modify Body { Hole<Shaft> H { on: +Z; center: Point2(0mm, 18.5mm); diameter: 1mm; end: Blind(5mm) } }", "profile-extrusion-end-unsupported")]
    public void WhatCannotBeCutSaysWhy(string start, string end, string at, string from, string more, string code)
    {
        var built = FirmamentBuildAndExport.CompileSource(Tube(Square, start, end, at, from, more));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => (d.Source + d.Message).Contains(code, StringComparison.Ordinal));
    }
}
