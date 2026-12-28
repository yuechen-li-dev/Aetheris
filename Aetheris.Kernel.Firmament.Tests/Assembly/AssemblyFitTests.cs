using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>A Fit between surfaces: what an Interface allows, held against the built faces at the parts' own tolerance limits.</summary>
[Trait("Suite", "Assembly")]
public sealed class AssemblyFitTests
{
    private static readonly string Example = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures/Canonical/AssemblyInterfaces/press-fit.firmament")).ReplaceLineEndings("\n");

    private static AssemblyM1CompilationResult Compile(params (string From, string To)[] edits)
    {
        var source = Example;
        foreach (var (from, to) in edits) { Assert.Contains(from, source); source = source.Replace(from, to, StringComparison.Ordinal); }
        return new AssemblyM1Pipeline().Compile(source);
    }

    private static string Text(AssemblyM1CompilationResult r) => string.Join("\n", r.Diagnostics.Select(d => $"{d.Severity} {d.Code}: {d.Message}"));

    [Fact]
    public void OneDeclarationPlacesThePinMakesTheContactAndPermitsTheOverlap()
    {
        var built = Compile();
        Assert.True(built.IsSuccess, Text(built));
        Assert.DoesNotContain(built.Diagnostics, d => d.Code == "assembly-solid-overlap");
        var press = built.Ir!.Contacts.Single(c => c.Name == "PinInBracket"); var thread = built.Ir.Contacts.Single(c => c.Name == "ScrewInBracket");
        Assert.Equal((AssemblyContactKind.Pressed, AssemblyContactKind.Threaded), (press.Kind, thread.Kind));
        // Pin 10.02 ±0.004 in bore 10 +0.009 −0.
        Assert.Equal((.02, .007, .024), (press.Fit!.NominalMm, press.Fit.MinimumMm, press.Fit.MaximumMm));
        Assert.Equal(12, press.Fit.EngagementMm, 6);
        Assert.Equal(1, thread.Fit!.NominalMm, 9);
        Assert.Equal(5 * Math.Sqrt(3) / 8, thread.Fit.Limits.MaximumMm, 12);
    }

    [Theory]
    [InlineData("radius: 5.01mm", "radius: 5.02mm", "fit-out-of-range", "0.027 to 0.044")]
    [InlineData("Pmi { Dimension Diameter { target: Wall; tolerance: PlusMinus(0.004mm, 0.004mm) } }", "", "tolerance-missing", "Pinned.Pin.Shank.Wall")]
    [InlineData("Engagement >= 10mm", "Engagement >= 13mm", "engagement-short", "is 12 mm in")]
    [InlineData("diameter: 5mm;", "diameter: 5.6mm;", "fit-out-of-range", "Drill Ø4.9175 to Ø5.4587")]
    [InlineData("interference 0.005mm..0.035mm", "clearance 0.005mm..0.035mm", "fit-out-of-range", "mm of clearance on diameter")]
    [InlineData("interference 0.005mm..0.035mm", "interference 0.035mm", "assembly-fit-limit-invalid", "takes a range on diameter")]
    [InlineData("interference 0.005mm..0.035mm", "", "assembly-fit-limit-missing", "states what it allows")]
    [InlineData("Region SeatWall; }", "Region SeatWall; Region TapWall; }", "assembly-fit-region-missing", "as Bore.SeatWall")]
    public void WhatDoesNotConformIsRefusedWithTheNumbers(string from, string to, string code, string says)
    {
        var built = Compile((from, to));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Severity == AssemblyDiagnosticSeverity.Error && d.Code.EndsWith(code, StringComparison.Ordinal) && d.Message.Contains(says, StringComparison.Ordinal));
    }

    [Fact]
    public void APortWithNoCylinderCannotTakeTheRole() =>
        Assert.Contains("lacks: CylinderCapable", Text(Compile(("z [0,0,1]; Region Wall; } }\n}\nTemplate<L: Length> Struct Screw", "z [0,0,1]; } }\n}\nTemplate<L: Length> Struct Screw"))));

    [Fact]
    public void AnInchRangeIsTheSameRange() => Assert.Equal((.00508, .03556), Compile(("interference 0.005mm..0.035mm", "interference 0.0002in..0.0014in"))
        .Ir!.Contacts.Where(c => c.Kind == AssemblyContactKind.Pressed).Select(c => (c.Fit!.Limits.MinimumMm, c.Fit.Limits.MaximumMm)).Single());

    [Fact]
    public void AReusedSubassemblyKeepsItsFit()
    {
        var at = Example.IndexOf("Assembly Pinned {", StringComparison.Ordinal);
        var unit = Example[at..].Replace("Assembly Pinned {", "Subassembly Pinned {", StringComparison.Ordinal);
        unit = unit[..unit.LastIndexOf('}')] + "    expose { DatumFrame Base = Bracket.Dowel.Frame; }\n}\n";
        AssemblyM1CompilationResult Twice(string source) => new AssemblyM1Pipeline().Compile(source + """
            Assembly Two {
                <Assembly Two>
                    <Assembly Left = Pinned> Placement { from: Base; to: World; } </Assembly>
                    <Assembly Right = Pinned> Placement { from: Base; to: World; translateLocal: [100mm, 0mm, 0mm]; } </Assembly>
                </Assembly>
                anchor: Two;
            }
            """);
        var built = Twice(Example[..at] + unit);
        Assert.True(built.IsSuccess, Text(built));
        Assert.Equal(["Two.Left.PinInBracket", "Two.Left.ScrewInBracket", "Two.Right.PinInBracket", "Two.Right.ScrewInBracket"], built.Ir!.Contacts.Select(c => c.Name).Order());
        Assert.DoesNotContain(built.Diagnostics, d => d.Code == "assembly-solid-overlap");
        Assert.Contains("assembly-contact-fit-out-of-range", Text(Twice((Example[..at] + unit).Replace("radius: 5.01mm", "radius: 5.02mm"))));
    }

    [Fact]
    public void AClearancePolicyIsEnforced()
    {
        const string source = """
            Interface Slip {
                Role Pin requires AxisCapable, DimensionalCapable;
                Role Bore requires AxisCapable, DimensionalCapable;
                Lower AxisCoincident Pin.Axis Bore.Axis;
                Fit Pin.Diameter inside Bore.Diameter;
                ClearancePolicy Minimum 0.05mm Maximum 0.15mm;
            }
            Template<L: Length> Struct Pin { Box Body { size: [5mm, 5mm, L] } expose { Semantic Shank { Axis Axis = [0,0,0] -> [0,0,1]; Dimension Diameter = 9.9mm tol 0.02mm; } } }
            Template<L: Length> Struct Plate { Box Body { size: [20mm, 20mm, L] } expose { Semantic Seat { Axis Axis = [0,0,40] -> [0,0,1]; Dimension Diameter = 10mm tol 0.02mm; } } }
            Assembly M {
                <Assembly M> <Part Plate = Plate<L:12mm>></Part> <Part Pin = Pin<L:24mm>></Part> </Assembly>
                anchor: M.Plate.Seat;
                Mate Slide: Slip { Pin: M.Pin.Shank; Bore: M.Plate.Seat; }
            }
            """;
        Assert.DoesNotContain("fit-out-of-range", Text(new AssemblyM1Pipeline().Compile(source)));
        Assert.Contains("Error assembly-fit-out-of-range: Mate 'Slide': clearance is 0.06 to 0.14 mm", Text(new AssemblyM1Pipeline().Compile(source.Replace("Maximum 0.15mm", "Maximum 0.1mm"))));
    }

    [Fact]
    public void ADimensionTakesARoundFaceAndReadsItsSize()
    {
        const string pin = """
            Model Pin {
                units: mm
                Circle2 Outline { center: [0mm, 0mm]; radius: 5.01mm }
                Profile Section { Loop Outer { Outline |> TraceLoop } }
                Extrude Body { profile: Section; from: 0mm; to: 24mm }
                Region Wall { faces: [Body.Side("profile:Section.Outer.Outline_Curve")] }
                Pmi { Dimension Diameter { target: Wall; tolerance: PlusMinus(0.004mm, 0.003mm) } }
            }
            """;
        var built = FirmamentBuildAndExport.CompileSource(pin);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var size = Assert.Single(Step242SemanticPmiInspector.Inspect(built.Value.StepText).Items, i => i.Kind == "Dimension");
        Assert.Equal(("diameter", 10.02, .004, .003), (size.DimensionKind, size.Value, size.TolerancePlus, size.ToleranceMinus));
        Assert.Single(size.GeometricFaceEntityIds);
        Assert.Contains("measures one cylinder", string.Join("\n", FirmamentBuildAndExport.CompileSource(pin.Replace("target: Wall", "target: face(Body.Top)")).Diagnostics.Select(d => d.Message)));
    }
}
