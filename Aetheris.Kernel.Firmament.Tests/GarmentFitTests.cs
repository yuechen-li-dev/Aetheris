using System.Collections.Immutable;
using System.Numerics;
using Aetheris.Cloth3D;
using Aetheris.Kernel.Firmament.Garment;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Experimental")]
public sealed class GarmentFitTests
{
    // A circle skirt for a round waist of 120 mm radius that widens to hips of 180 mm.
    private const string Skirt = """
        schema Garment
        Feature HalfRing(waist: Length, length: Length) -> Profile {
          let inner: Length = waist / 6.283185307179586;
          let outer: Length = inner + length;
          Point2 centre { position: [0mm, 0mm] }
          Point2 waistRight { position: [inner, 0mm] }
          Point2 waistLeft { position: [-inner, 0mm] }
          Point2 hemLeft { position: [-outer, 0mm] }
          Point2 hemRight { position: [outer, 0mm] }
          Circle2 waistLine { center: centre; radius: inner; }
          Circle2 hemLine { center: centre; radius: outer; }
          Line2 rightSide { from: hemRight; to: waistRight }
          Line2 leftSide { from: waistLeft; to: hemLeft }
          return Profile {
            Loop Outer {
              Segment Left { trace: leftSide; from: waistLeft; to: hemLeft }
              Segment Hem { trace: hemLine; from: hemLeft; to: hemRight; sweep: CounterClockwise }
              Segment Right { trace: rightSide; from: hemRight; to: waistRight }
              Segment Waist { trace: waistLine; from: waistRight; to: waistLeft; sweep: Clockwise }
            }
          }
        }
        Feature half = HalfRing(waist: 790mm, length: 300mm);
        Garment Skirt {
          meshSize: 40mm;
          Fabric cloth { kind: Cotton; }
          Panel front { profile: half; origin: Point3(0mm, 190mm, 1080mm); u: [1, 0, 0]; v: [0, 0, 1]; }
          Panel back { profile: half; origin: Point3(0mm, -190mm, 1080mm); u: [-1, 0, 0]; v: [0, 0, 1]; }
          Interface<Stitch> right { a: front.edges.Right; b: back.edges.Left; orientation: Reversed; }
          Interface<Stitch> left { a: front.edges.Left; b: back.edges.Right; orientation: Reversed; }
          STAY
        }
        """;

    [Fact]
    public void ACircleSkirtHangsFromItsWaistTapeWithoutCrossingItself()
    {
        var fit = Fit(Skirt.Replace("STAY", "Stay waist { edges: [front.edges.Waist, back.edges.Waist]; }"));
        Assert.Empty(fit.Report.Problems);
        Assert.Equal(0, fit.Report.SelfCrossings);
        Assert.Equal(0, fit.Report.SkinThroughMm);
        Assert.InRange(WaistHeight(fit), .97f, 1.08f);
        // One sheet: every seam vertex exists once.
        Assert.Equal(fit.Garment.Cloth.Definition.Positions.Length - fit.Garment.Seams.Sum(seam => seam.Pairs.Length), fit.Mesh.VertexCount);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void WithoutATapeTheBiasCutWaistStretchesOverTheHips()
    {
        var taped = Fit(Skirt.Replace("STAY", "Stay waist { edges: [front.edges.Waist, back.edges.Waist]; }"));
        var raw = Fit(Skirt.Replace("STAY", ""));
        Assert.True(WaistHeight(raw) < WaistHeight(taped) - .02f, $"{WaistHeight(raw)} against {WaistHeight(taped)}");
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void TheSameGarmentGivesTheSameClothAndTheSamePicture()
    {
        string source = Skirt.Replace("STAY", "Stay waist { edges: [front.edges.Waist, back.edges.Waist]; }");
        var settings = new GarmentFitSettings { SettleSeconds = .3f };
        var first = Fit(source, settings);
        var second = Fit(source, settings);
        Assert.Equal(first.Positions, second.Positions);
        var (positions, triangles) = Dummy();
        var body = new GarmentSheetBody(positions, triangles);
        byte[] picture = GarmentSheet.Png(first, body, Surface());
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, picture[..4]);
        Assert.Equal(picture, GarmentSheet.Png(second, body, Surface()));
        Assert.Equal("laid out", first.Stages[0].Name);
        Assert.NotEmpty(GarmentSheet.FilmStrip(first, body));
    }

    [Fact]
    public void AGarmentThatDoesNotFitSaysWhyInWords()
    {
        var problems = new GarmentFitReport { SkinThroughMm = 4, SkinThroughTriangles = 3, SelfCrossings = 2, SeamGapBeforeClosingMm = 80, Still = false }.Problems;
        Assert.Equal(4, problems.Count);
        Assert.Contains("Skin shows through in 3 places", problems[0]);
        Assert.Contains("laid-out frame", problems[2]);
    }

    [Fact]
    public void UnknownFabricNamesTheOnesThatExist()
    {
        var result = GarmentCompiler.Compile(Skirt.Replace("STAY", "").Replace("kind: Cotton", "kind: Chainmail"));
        var problem = Assert.Single(result.Diagnostics);
        Assert.Equal("garment-fabric-unknown", problem.Code);
        Assert.Contains("Linen", problem.Message);
    }

    private static GarmentFit Fit(string source, GarmentFitSettings? settings = null)
    {
        var compiled = GarmentCompiler.Compile(source);
        Assert.True(compiled.IsSuccess, string.Join("; ", compiled.Diagnostics));
        return GarmentFitting.Fit(compiled.Garment!, Surface(), compiled.Garment!.Source.Cloth, settings);
    }

    private static float WaistHeight(GarmentFit fit)
    {
        return fit.Garment.Panels.SelectMany(panel => panel.Edges["Waist"]).Average(vertex => fit.Positions[fit.SheetVertexOfPattern[vertex]].Z);
    }

    private static ClothTriangleBody3D Surface()
    {
        var (positions, triangles) = Dummy();
        return new(positions.ToImmutableArray(), triangles.ToImmutableArray());
    }

    /// <summary>A turned dress form: narrow waist at one metre, wider hips below.</summary>
    private static (Vector3[] Positions, int[] Triangles) Dummy()
    {
        (float Z, float R)[] profile = [(1.3f, .001f), (1.29f, .1f), (1.2f, .15f), (1.05f, .12f), (.98f, .125f), (.85f, .18f), (.75f, .18f), (.55f, .15f), (.4f, .1f), (.39f, .001f)];
        const int around = 32;
        var positions = profile.SelectMany(ring => Enumerable.Range(0, around).Select(i =>
            new Vector3(ring.R * MathF.Cos(i * MathF.Tau / around), ring.R * MathF.Sin(i * MathF.Tau / around), ring.Z))).ToArray();
        var triangles = new List<int>();
        for (int ring = 0; ring + 1 < profile.Length; ring++)
        {
            for (int i = 0; i < around; i++)
            {
                int a = ring * around + i, b = ring * around + (i + 1) % around, c = a + around, d = b + around;
                triangles.AddRange([a, c, b, b, c, d]);
            }
        }
        return (positions, [.. triangles]);
    }
}
