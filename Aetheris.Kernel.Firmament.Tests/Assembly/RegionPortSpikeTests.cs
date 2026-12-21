using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>Spike 3 of docs/development/proposals/fea-named-regions-and-assembly-analysis.md: can a named face Region
/// behave as an Assembly port? There is no Region syntax yet, so the authored port is a placeholder Semantic and the
/// part materializer supplies the Region bound to exact faces, which is the order a real Region would arrive in: its
/// name at parse, its faces only once the body exists.</summary>
[Trait("Suite", "Assembly")]
public sealed class RegionPortSpikeTests
{
    private const string Part = """
        Template<H: Length> Struct Post {
            Circle2 Outline { center: [0mm,0mm] radius: 4mm }
            Profile P { Loop Outer { Outline |> TraceLoop } }
            Extrude Body { profile: P from: 0mm to: H }
            expose {
                Semantic Top { DatumFrame Frame = [0mm,0mm,H] x [1,0,0] y [0,1,0] z [0,0,1]; }
                Semantic Bottom { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; }
                Semantic TopFace { DatumFrame Placeholder = [0mm,0mm,H] x [1,0,0] y [0,1,0] z [0,0,1]; }
                Semantic Wall { DatumFrame Placeholder = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; }
            }
        }
        Interface Touch { Role A requires BoundaryRegionCapable; Role B requires BoundaryRegionCapable; }

        """;

    private static AssemblyM1CompilationResult Compile(string assembly)
    {
        var plain = new AssemblyM1Pipeline().Compile(Part.Replace("Interface Touch { Role A requires BoundaryRegionCapable; Role B requires BoundaryRegionCapable; }", "")
            + System.Text.RegularExpressions.Regex.Replace(assembly, @"Mate \w+: Touch \{[^}]*\}", ""));
        Assert.True(plain.IsSuccess, string.Join("\n", plain.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var bodies = plain.Geometry!.DefinitionBodies;
        return new AssemblyM1Pipeline().Compile(Part + assembly, domainMaterializer: (name, _, source, _) =>
        {
            if (!bodies.TryGetValue(name, out var body)) return null;
            FaceId[] Faces(Func<SurfaceGeometry, bool> match) => body.Topology.Faces.Where(f => body.TryGetFaceSurfaceGeometry(f.Id, out var g) && match(g!)).Select(f => f.Id).ToArray();
            var height = body.Topology.Vertices.Max(v => body.TryGetVertexPoint(v.Id, out var p) ? p.Z : 0);
            SemanticValue Region(string region, FaceId[] faces) => new($"region:{name}:{region}", new("BoundaryRegion"),
                [new BoundaryRegionCapability(), new ExactGeometryCapability(), new AnalysisRegionCapability()],
                [new ExactBrepRegionBinding(body, faces, $"region:{name}:{region}")], authoredSourceSpan: SemanticSourceSpan.Generated(source), exposedName: region);
            return new(body, name, [], [
                Region("TopFace", Faces(g => g.Plane is { } p && double.Abs(p.Origin.Z - height) < 1e-9)),
                Region("Wall", Faces(g => g.Cylinder is not null))]);
        });
    }

    private static SemanticValue Find(AssemblyIr ir, string path)
    {
        var owner = ir.Instances.Where(i => path.StartsWith(i.Path + ".", StringComparison.Ordinal)).MaxBy(i => i.Path.Segments.Count)!;
        var value = owner.SemanticRoot;
        foreach (var segment in path[(owner.Path.ToString().Length + 1)..].Split('.')) value = value.ExposedMembers[segment];
        return value;
    }

    /// <summary>The occurrence that owns a port and the port itself, following Subassembly aliases.</summary>
    private static (AssemblyInstanceIr Owner, SemanticValue Value) Target(AssemblyIr ir, string path)
    {
        var owner = ir.Instances.Where(i => path.StartsWith(i.Path + ".", StringComparison.Ordinal)).MaxBy(i => i.Path.Segments.Count)!;
        var value = Find(ir, path);
        while (value.TryBinding<AssemblyExposedSemanticBinding>(out var alias)) (owner, value) = AssemblyWorldQuery.ExposedTarget(ir.Instances, owner, alias!);
        return (owner, value);
    }

    /// <summary>A Region's faces in world space: its definition FaceIds, read on the placed occurrence body.</summary>
    private static SurfaceGeometry[] WorldFaces(AssemblyM1CompilationResult r, string path)
    {
        var (owner, value) = Target(r.Ir!, path);
        Assert.True(value.TryBinding<ExactBrepRegionBinding>(out var region));
        var world = r.Geometry!.InstanceBodies[owner.StableId];
        Assert.Same(region!.Body.Topology, world.Topology);   // placement shares topology, so FaceIds carry over
        return region.Faces.Select(f => world.TryGetFaceSurfaceGeometry(f, out var g) ? g! : throw new InvalidOperationException()).ToArray();
    }

    private static string[] Errors(AssemblyM1CompilationResult r) => r.Diagnostics.Where(d => d.Severity == AssemblyDiagnosticSeverity.Error).Select(d => d.Code).Order().ToArray();

    [Fact]
    public void PartRegion_SurvivesPlacementAndTemplateSpecialization()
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
        Assert.Empty(Errors(r));
        Assert.Equal(new[] { 14d, 28, 34 }, new[] { "Base", "Same", "Short" }.Select(n => double.Round(WorldFaces(r, $"Direct.{n}.TopFace").Single().Plane!.Value.Origin.Z, 9)));
        Assert.All(WorldFaces(r, "Direct.Short.Wall"), g => Assert.Equal(4, g.Cylinder!.Value.Radius, 12));
        // One region identity per specialization; occurrences differ only by path.
        string Identity(string n) => Target(r.Ir!, $"Direct.{n}.TopFace").Value.Bindings.OfType<ExactBrepRegionBinding>().Single().RegionStableId;
        Assert.Equal(Identity("Base"), Identity("Same"));
        Assert.NotEqual(Identity("Base"), Identity("Short"));
    }

    [Fact]
    public void PatternEntryRegion_IsAddressableByEntryKey()
    {
        var r = Compile("""
            Linear Sites Row { keys: [L, M, R]; start: [0mm,0mm,0mm]; step: [0mm,30mm,0mm]; }
            Assembly Many {
                <Assembly Many>
                    Pattern Posts over Row { site => <Part P = Post<H:14mm>> Placement { from: Bottom.Frame; to: World; translateLocal: [site.X,site.Y,site.Z]; } </Part> }
                </Assembly>
                anchor: Many;
            }
            """);
        Assert.Empty(Errors(r));
        Assert.Equal(new[] { 0d, 30, 60 }, new[] { "L", "M", "R" }.Select(k => double.Round(WorldFaces(r, $"Many.Posts.{k}.P.Wall").First().Cylinder!.Value.Origin.Y, 9)));
    }

    /// <summary>The finding for milestone A1. A Subassembly's public ports are resolved at parse, so an alias keeps the
    /// capabilities the port had then. The alias still leads to the right faces; a Region port only has to declare
    /// BoundaryRegionCapable when it is published, with its faces bound later.</summary>
    [Fact]
    public void SubassemblyAlias_ReachesTheFacesButKeepsTheParseTimeCapabilities()
    {
        var r = Compile("""
            Subassembly Unit {
                <Assembly Unit>
                    <Part Post = Post<H:14mm>> Placement { from: Bottom.Frame; to: World; } </Part>
                </Assembly>
                anchor: Unit;
                expose { DatumFrame Mount = Post.Bottom.Frame; Semantic Pad = Post.TopFace; }
            }
            Assembly Nested {
                <Assembly Nested>
                    <Assembly U = Unit> Placement { from: Mount; to: World; translateLocal: [20mm,0mm,3mm]; } </Assembly>
                </Assembly>
                anchor: Nested;
            }
            """);
        Assert.Empty(Errors(r));
        Assert.Equal(17, WorldFaces(r, "Nested.U.Pad").Single().Plane!.Value.Origin.Z, 9);
        bool Capable(string path) => Find(r.Ir!, path).Capabilities.Supports<BoundaryRegionCapability>();
        Assert.True(Capable("Nested.U.Post.TopFace"));
        Assert.False(Capable("Nested.U.Pad"));
    }

    /// <summary>The finding for milestone B1. A role can require a Region today, but every Mate counts as a placement
    /// driver even when its Interface lowers nothing, so a contact cannot be a Mate.</summary>
    [Fact]
    public void RegionRoleBinds_ButANonPlacingMateStillClaimsPlacement()
    {
        var r = Compile("""
            Assembly Pair {
                <Assembly Pair>
                    <Part Base = Post<H:14mm>> Placement { from: Origin; to: World; } </Part>
                    <Part Upper = Post<H:6mm>> Placement { from: Bottom.Frame; to: Pair.Base.Top.Frame; } </Part>
                </Assembly>
                anchor: Pair;
                Mate Seat: Touch { A: Pair.Base.TopFace; B: Pair.Upper.Wall; }
            }
            """);
        Assert.Equal("valid", r.Ir!.Mates.Single(m => m.Name == "Seat").ValidationStatus);
        Assert.Equal(["assembly-placement-authority-conflict"], Errors(r));
    }
}
