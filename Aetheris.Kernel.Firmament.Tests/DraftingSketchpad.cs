using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Drafting;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Draws test sheets the way a drafter would: lines, circles and dimensions, away from the origin.</summary>
internal sealed class DraftingSketchpad(double x = 100, double y = 50)
{
    public const double Across = 0, Up = Math.PI / 2;
    public static readonly double Quarter = Math.Tan(Math.PI / 8);
    public List<Stroke> Strokes = []; public List<Ring> Rings = []; public List<Size> Sizes = []; public List<Frame> Frames = [];
    public double Unit = 1;
    private int _id;
    private string Id() => (++_id).ToString();
    public P2 At(double a, double b) => new(x + a, y + b);

    public DraftingSketchpad Line(double a, double b, double c, double d, double bulge = 0) { Strokes.Add(new(Id(), At(a, b), At(c, d), bulge)); return this; }
    public DraftingSketchpad Closed(params (double X, double Y)[] p) { for (var i = 0; i < p.Length; i++) Line(p[i].X, p[i].Y, p[(i + 1) % p.Length].X, p[(i + 1) % p.Length].Y); return this; }
    public DraftingSketchpad Circle(double a, double b, double r) { Rings.Add(new(Id(), At(a, b), r)); return this; }
    public DraftingSketchpad Dim(double angle, double a, double b, double c, double d, string text = "", double? plus = null, double? minus = null, double factor = 1, bool basic = false)
    { Sizes.Add(new(Id(), SizeKind.Linear, At(a, b), At(c, d), angle, text, plus, minus, factor, basic)); return this; }
    public DraftingSketchpad Dia(double a, double b, double r, string text = "", double? plus = null, double? minus = null) { Sizes.Add(new(Id(), SizeKind.Diameter, At(a, b), At(a + r, b), 0, text, plus, minus)); return this; }
    public DraftingSketchpad Rad(double a, double b, double r, string text = "") { Sizes.Add(new(Id(), SizeKind.Radius, At(a, b), At(a - r, b), 0, text)); return this; }
    public DraftingSketchpad Mark(string text, double a, double b) { Frames.Add(new(Id(), text, At(a, b))); return this; }

    public Sheet Sheet => new(Strokes, Rings, Sizes, Frames, Unit);
    public DraftedPart Make(double thickness = 10, char? general = null, char? back = null) => DraftedPart.Build(Sheet, new("test part", thickness, general, back));

    public static double Volume(DraftedPart part) { Assert.True(part.Built, string.Join("\n", part.Errors) + "\n" + part.Draft.Source); return Exact(part.Step!); }
    public static double Volume(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source); Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        return Exact(built.Value.StepText);
    }
    /// <summary>Measured on the file another program would open, not on the body in memory.</summary>
    private static double Exact(string step)
    {
        var read = Step242Importer.ImportBody(step); Assert.True(read.IsSuccess);
        Assert.True(BrepBoundaryVolume.TryVolume(read.Value, read.Value.Topology.Faces.Select(f => f.Id), out var volume, out _, out var reason), reason);
        return volume;
    }
}
