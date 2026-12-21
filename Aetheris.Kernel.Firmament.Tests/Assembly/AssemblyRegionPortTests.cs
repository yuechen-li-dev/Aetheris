using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>A part publishes face Regions with <c>expose { Region Name; }</c>: by name at parse, bound to exact faces once its body exists.</summary>
[Trait("Suite", "Assembly")]
public sealed class AssemblyRegionPortTests
{
    private const string Part = """
        Template<H: Length> Struct Post {
            Circle2 Outline { center: [0mm,0mm]; radius: 4mm }
            Profile P { Loop Outer { Outline |> TraceLoop } }
            Extrude Body { profile: P; from: 0mm; to: H }
            Region TopFace { faces: [Body.face(+Z)] }
            Region Shank { faces: [Body.Side("profile:P.Outer.Outline_Curve")] }
            Region Everything { faces: [TopFace, Shank, Body.face(-Z)] }
            expose {
                Region TopFace; Region Shank; Region Everything;
                Semantic Top { DatumFrame Frame = [0mm,0mm,H] x [1,0,0] y [0,1,0] z [0,0,1]; }
                Semantic Bottom { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; }
            }
        }
        Template<D: Length> Struct Plate {
            Box Body { size: [40mm, 20mm, 10mm] }
            Modify Body {
                Hole<Counterbore> Bolt { on: +Z; center: Point2(10mm,0mm); diameter: D; counterboreDiameter: 12mm; counterboreDepth: 3mm; end: ThroughAll }
                Hole<Shaft> Pin { on: +Z; center: Point2(-10mm,0mm); diameter: 5mm; end: ThroughAll }
            }
            Region TopFace { faces: [Body.face(+Z)] }
            Region PinBore { feature: Body.Pin }
            Region BoltBore { feature: Body.Bolt }
            expose { Region TopFace; Region PinBore; Region BoltBore; Semantic Base { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
        }
        Interface Touch { Role A requires BoundaryRegionCapable; Role B requires BoundaryRegionCapable; }

        """;

    private static AssemblyM1CompilationResult Compile(string assembly, string part = Part) => new AssemblyM1Pipeline().Compile(part + assembly);

    private static string[] Errors(AssemblyM1CompilationResult r) =>
        r.Diagnostics.Where(d => d.Severity == AssemblyDiagnosticSeverity.Error).Select(d => d.Code).Distinct().Order().ToArray();

    private static SemanticValue Find(AssemblyIr ir, string path, out AssemblyInstanceIr owner)
    {
        owner = ir.Instances.Where(i => path.StartsWith(i.Path + ".", StringComparison.Ordinal)).MaxBy(i => i.Path.Segments.Count)!;
        var value = owner.SemanticRoot;
        foreach (var segment in path[(owner.Path.ToString().Length + 1)..].Split('.')) value = value.ExposedMembers[segment];
        return value;
    }

    /// <summary>The port's faces in world space, read through the world query and checked against the placed occurrence body.</summary>
    private static SurfaceGeometry[] World(AssemblyM1CompilationResult r, string path)
    {
        Assert.True(r.IsSuccess, string.Join("\n", r.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var port = Find(r.Ir!, path, out var owner);
        Assert.True(port.Capabilities.Supports<BoundaryRegionCapability>());
        var region = Assert.IsType<ExactBrepRegionBinding>(AssemblyWorldQuery.Resolve(r.Ir!, port.StableIdentity));
        while (port.TryBinding<AssemblyExposedSemanticBinding>(out var alias)) (owner, port) = AssemblyWorldQuery.ExposedTarget(r.Ir!.Instances, owner, alias!);
        var placed = r.Geometry!.InstanceBodies[owner.StableId];
        return region.Faces.Select(face =>
        {
            Assert.True(region.Body.TryGetFaceSurfaceGeometry(face, out var queried)); Assert.True(placed.TryGetFaceSurfaceGeometry(face, out var occurrence));
            Assert.Equal(occurrence!.Kind, queried!.Kind);
            if (occurrence.Plane is { } plane) Assert.Equal(0, (plane.Origin - queried.Plane!.Value.Origin).Length, 9);
            return queried;
        }).ToArray();
    }

    [Fact]
    public void PublishedRegions_BindToTheirFacesInEveryOccurrence()
    {
        var r = Compile("""
            Assembly Direct {
                <Assembly Direct>
                    <Part Base = Post<H:14mm>> Placement { from: Origin; to: World; } </Part>
                    <Part Same = Post<H:14mm>> Placement { from: Bottom.Frame; to: Direct.Base.Top.Frame; } </Part>
                    <Part Short = Post<H:6mm>> Placement { from: Bottom.Frame; to: Direct.Same.Top.Frame; } </Part>
                </Assembly>
                anchor: Direct;
            }
            """);
        Assert.Equal(new[] { 14d, 28, 34 }, new[] { "Base", "Same", "Short" }.Select(n => double.Round(World(r, $"Direct.{n}.TopFace").Single().Plane!.Value.Origin.Z, 9)));
        Assert.Equal(4, World(r, "Direct.Short.Shank").Single().Cylinder!.Value.Radius, 12);
        Assert.Equal(3, World(r, "Direct.Same.Everything").Length);
        string Identity(string n) => Find(r.Ir!, $"Direct.{n}.TopFace", out _).Bindings.OfType<ExactBrepRegionBinding>().Single().RegionStableId;
        Assert.Equal(Identity("Base"), Identity("Same"));
        Assert.NotEqual(Identity("Base"), Identity("Short"));
    }

    [Fact]
    public void FeatureRegions_AreTheFacesTheFeatureMade()
    {
        var r = Compile("Assembly One { <Assembly One> <Part P = Plate<D:6mm>> Placement { from: Base.Frame; to: World; translateLocal: [100mm,0mm,0mm]; } </Part> </Assembly> anchor: One; }");
        Assert.Equal([2.5], World(r, "One.P.PinBore").Select(g => g.Cylinder!.Value.Radius));
        Assert.Equal(90, World(r, "One.P.PinBore").Single().Cylinder!.Value.Origin.X, 9);
        var bolt = World(r, "One.P.BoltBore");   // shaft, counterbore wall and shoulder
        Assert.Equal([3d, 6], bolt.Where(g => g.Cylinder is not null).Select(g => g.Cylinder!.Value.Radius).Order());
        Assert.Single(bolt, g => g.Plane is not null);
        Assert.Single(World(r, "One.P.TopFace"));
    }

    [Fact]
    public void PatternEntriesAndNestedSubassemblies_KeepTheCapabilityAndTheFaces()
    {
        var r = Compile("""
            Linear Sites Row { keys: [L, M, R]; start: [0mm,0mm,0mm]; step: [0mm,30mm,0mm]; }
            Subassembly Unit {
                <Assembly Unit> <Part Post = Post<H:14mm>> Placement { from: Bottom.Frame; to: World; } </Part> </Assembly>
                anchor: Unit;
                expose { DatumFrame Mount = Post.Bottom.Frame; Region Pad = Post.TopFace; }
            }
            Subassembly Pair {
                <Assembly Pair> <Assembly Inner = Unit> Placement { from: Mount; to: World; translateLocal: [0mm,0mm,3mm]; } </Assembly> </Assembly>
                anchor: Pair;
                expose { Region Pad = Inner.Pad; }
            }
            Assembly Many {
                <Assembly Many>
                    Pattern Posts over Row { site => <Part P = Post<H:14mm>> Placement { from: Bottom.Frame; to: World; translateLocal: [site.X,site.Y,site.Z]; } </Part> }
                    <Assembly U = Unit> Placement { from: Mount; to: World; translateLocal: [20mm,0mm,3mm]; } </Assembly>
                    <Assembly N = Pair> Placement ImportedOccurrence = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,100,1]; </Assembly>
                </Assembly>
                anchor: Many;
            }
            """);
        Assert.Equal(new[] { 0d, 30, 60 }, new[] { "L", "M", "R" }.Select(k => double.Round(World(r, $"Many.Posts.{k}.P.Shank").Single().Cylinder!.Value.Origin.Y, 9)));
        Assert.Equal(17, World(r, "Many.U.Pad").Single().Plane!.Value.Origin.Z, 9);
        Assert.Equal(117, World(r, "Many.N.Pad").Single().Plane!.Value.Origin.Z, 9);
    }

    [Fact]
    public void ARoleCanRequireARegion()
    {
        const string pair = """
            Assembly Pair {
                <Assembly Pair>
                    <Part Base = Post<H:14mm>> Placement { from: Origin; to: World; } </Part>
                    <Part Upper = Post<H:6mm>></Part>
                </Assembly>
                anchor: Pair;
                Mate Seat: Touch { A: Pair.Base.TopFace; B: Pair.Upper.PORT; }
            }
            """;
        Assert.Equal("valid", Compile(pair.Replace("PORT", "Shank")).Ir!.Mates.Single(m => m.Name == "Seat").ValidationStatus);
        Assert.Contains("assembly-role-capability-mismatch", Errors(Compile(pair.Replace("PORT", "Top"))));
    }

    [Fact]
    public void ASessionReusesARegionWithTheBodyItBelongsTo()
    {
        const string one = "Assembly One { <Assembly One> <Part A = Post<H:14mm>> Placement { from: Bottom.Frame; to: World; } </Part> <Part B = Plate<D:6mm>> Placement { from: Base.Frame; to: World; translateLocal: [60mm,0mm,0mm]; } </Part> </Assembly> anchor: One; }";
        using var session = new FirmamentCompilationSession();
        var first = session.Compile(Part + one);
        var second = session.Compile(Part + one.Replace("60mm", "70mm"));
        Assert.True(first.IsSuccess);
        Assert.Equal(2, second.Reuse!.ReusedDefinitions);
        Assert.Equal(60, World(second, "One.B.PinBore").Single().Cylinder!.Value.Origin.X, 9);
        var region = Find(second.Ir!, "One.B.PinBore", out var owner).Bindings.OfType<ExactBrepRegionBinding>().Single();
        Assert.Same(second.Geometry!.DefinitionBodies[owner.DefinitionIdentity], region.Body);
    }

    [Theory]
    [InlineData("Region TopFace; Region Shank; Region Everything;", "Region Missing;", "assembly-port-region-unknown")]
    [InlineData("Region Shank { faces: [Body.Side(\"profile:P.Outer.Outline_Curve\")] }", "Region Shank { faces: [Body.Side(\"profile:P.Outer.Nope\")] }", "assembly-port-region-empty")]
    [InlineData("Region Everything;\n", "Region Everything; Region TopFace;\n", "assembly-port-duplicate-name")]
    [InlineData("Region Everything;\n", "Region Everything; Note Lost;\n", "assembly-port-publication-unknown")]
    public void PublicationErrorsNameTheRegion(string from, string to, string code)
    {
        Assert.Contains(from, Part);
        var r = Compile("Assembly One { <Assembly One> <Part A = Post<H:14mm>> Placement { from: Bottom.Frame; to: World; } </Part> </Assembly> anchor: One; }", Part.Replace(from, to));
        Assert.False(r.IsSuccess);
        Assert.Contains(code, Errors(r));
        if (code == "assembly-port-region-empty") Assert.Contains(r.Diagnostics, d => d.Message.Contains("It reports Body.Side(\"profile:P.Outer.Outline_Curve\")", StringComparison.Ordinal));
    }

    [Fact]
    public void ModulePartsPublishRegions_AndSiblingPartsMayReuseAName()
    {
        const string parts = """
            Struct Shaft {
                Struct Stock { Circle2 Outline { center: [0mm,0mm]; radius: 5mm } Profile P { Loop Outer { Outline |> TraceLoop } } Extrude Body { profile: P; from: 0mm; to: 30mm } }
                Region Face { faces: [Body.Side("profile:P.Outer.Outline_Curve")] }
                expose { Region Face; Semantic Mount { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
            }
            """;
        const string block = "Struct Block { Box Body { size: [20mm,20mm,8mm] } Region Face { faces: [Body.face(+Z)] } expose { Semantic Mount { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } Region Face; } }";
        const string root = """
            Inventory Record Parts { shaft: Part = Firmament("shaft").Shaft; block: Part = Firmament("block").Block }
            Assembly Two {
                <Assembly Two>
                    <Part S = Parts.shaft> Placement { from: Mount.Frame; to: World; } </Part>
                    <Part B = Parts.block> Placement { from: Mount.Frame; to: World; translateLocal: [50mm,0mm,2mm]; } </Part>
                </Assembly>
                anchor: Two;
            }
            """;
        var r = new AssemblyM1Pipeline().CompileProject(new("root.firmasm", [new("root.firmasm", root), new("shaft.firmament", parts), new("block.firmament", block)]));
        Assert.Equal(5, World(r, "Two.S.Face").Single().Cylinder!.Value.Radius, 9);
        Assert.Equal(1, World(r, "Two.B.Face").Single().Plane!.Value.Normal.ToVector().Z, 9);
    }

    [Fact]
    public void ABoreDrawnInTheProfileIsNameable_AndRegionsLeaveTheStepFileAlone()
    {
        const string ring = """
            Template<R: Length> Struct Ring {
                Rect2 O { center: [0mm,0mm]; size: [40mm,20mm] }
                Circle2 H { center: [0mm,0mm]; radius: R }
                Profile Q { Loop Outer { O |> TraceLoop } Loop Eye { H |> TraceLoop } }
                Extrude Body { profile: Q; from: 0mm; to: 8mm }
                Region Bore { faces: [Body.Side("profile:Q.Eye.H_Curve")] }
                Region East { faces: [Body.Side("profile:Q.Outer.Right")] }
                expose { Region Bore; Region East; Semantic Mount { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
            }
            """;
        const string one = "\nAssembly One { <Assembly One> <Part A = Ring<R:4mm>> Placement { from: Mount.Frame; to: World; } </Part> </Assembly> anchor: One; }";
        var named = Compile(one, ring);
        Assert.Equal(4, World(named, "One.A.Bore").Single().Cylinder!.Value.Radius, 12);
        Assert.Equal(20, World(named, "One.A.East").Single().Plane!.Value.Origin.X, 9);
        var plain = Compile(one, string.Join("\n", ring.Split('\n').Where(l => !l.TrimStart().StartsWith("Region", StringComparison.Ordinal))).Replace("Region Bore; Region East; ", ""));
        Assert.True(plain.IsSuccess);
        static string Step(AssemblyM1CompilationResult r) => Core.Step242.Step242Exporter.ExportBody(r.Geometry!.InstanceBodies.Values.Single()).Value;
        Assert.Equal(Step(plain), Step(named));
    }
}
