using System.Text.Json;
using Aetheris.Interop;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.CLI.Tests;

/// <summary>The whole Revit exchange with a stand-in for Revit, which can also get things wrong.</summary>
public sealed class RevitFamilyTests
{
    private const string Brackets = """
        Template<width: Length = 80mm, bore: Length = 8mm tol 0.1mm, holes: Int = 1>
        Model Bracket {
            units: mm
            Box Body { size: [width, 30mm, 8mm] }
            Modify Body { Hole<Shaft> Mount { on: +Z center: Point2(5mm, 0mm) diameter: bore end: ThroughAll } }
        }
        Model Bracket80 = Bracket<>
        Model Bracket120 = Bracket<width: 120mm, bore: 10mm>
        """;

    /// <summary>Works in feet like Revit. The "family" is a list of the parts it was given; reading it back tessellates them.</summary>
    private sealed class StandIn(string fault = "") : IFamilyHost
    {
        private const double Foot = 304.8;
        public FamilyOrder? Order { get; private set; }
        public string Version => "stand-in";
        public double MmPerUnit => fault == "millimetres" ? 1 : Foot;

        public void Write(string path, FamilyOrder order)
        {
            if (fault == "refusal") throw new InvalidOperationException("Revit could not convert the shape.");
            Order = order;
            File.WriteAllText(path, JsonSerializer.Serialize(order.Types.ToDictionary(t => t.Name, t => File.ReadAllText(t.StepPath))));
        }

        public IReadOnlyDictionary<string, HostSolid> Read(string path, IReadOnlyList<string> types)
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
            if (fault == "crossed types") (saved[types[0]], saved[types[1]]) = (saved[types[1]], saved[types[0]]);
            if (fault == "lost type") saved.Remove(types[1]);
            if (fault == "hole filled") saved[types[0]] = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(80, 30, 8).Value).Value;
            return saved.ToDictionary(p => p.Key, p => Solid(Step242Importer.ImportBody(p.Value).Value));
        }

        private HostSolid Solid(BrepBody body)
        {
            var move = fault switch { "moved" => new Vector3D(0.002, 0, 0), "hole filled" => new Vector3D(0, 0, 4), _ => Vector3D.Zero };
            var size = fault == "wrong unit" ? 25.4 : Foot;
            double[] At(Point3D p) => [(p.X * (fault == "mirrored" ? -1 : 1) + move.X) / size, (p.Y + move.Y) / size, (p.Z + move.Z) / size];
            Assert.True(BrepBoundaryVolume.TryEvaluate(body, body.Topology.Faces.Select(f => f.Id), out var mass, out _));
            var mesh = BrepDisplayTessellator.Tessellate(body).Value;
            var corners = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var p) ? p : default).ToArray();
            return new(mass.Volume / (size * size * size) * (fault == "hollow" ? 0.9 : 1.001), [.. corners.Select(At)], [.. mesh.EdgePolylines.SelectMany(e => e.Points).Select(At)],
                [.. mesh.FacePatches.GroupBy(f => f.FaceId).Select(f => f.SelectMany(x => x.Positions).Select(At).ToArray())]);
        }
    }

    private static (int Exit, JsonElement Job, string Text) Cli(params string[] args)
    {
        var output = new StringWriter();
        var exit = CliRunner.Run([.. args, "--json"], output, output);
        var reply = JsonDocument.Parse(output.ToString()).RootElement;
        return (exit, reply.TryGetProperty("job", out var job) ? job : default, output.ToString());
    }

    private static void InJob(Action<string, string> test)
    {
        var work = Directory.CreateTempSubdirectory("revit-family-");
        try
        {
            var source = Path.Combine(work.FullName, "brackets.firmament");
            File.WriteAllText(source, Brackets);
            var job = Path.Combine(work.FullName, "job");
            var sent = Cli("exchange", "out", "revit", job, source);
            Assert.True(sent.Exit == 0, sent.Text);
            test(job, sent.Text);
        }
        finally { work.Delete(true); }
    }

    [Fact]
    public void EveryNamedPartBecomesATypeWithItsValues() => InJob((job, sent) =>
    {
        Assert.Contains("\"Bracket80\"", sent);
        Assert.Contains("not run this job yet", Cli("exchange", "convert", job).Text);
        var revit = new StandIn();
        FamilyExchange.Translate(Path.Combine(job, "request.json"), revit);
        Assert.Equal("Bracket", revit.Order!.Family);
        Assert.Equal(["Bracket80", "Bracket120"], revit.Order.Types.Select(t => t.Name));
        Assert.Equal([new("width", FamilyValueKind.Length, 120), new("bore", FamilyValueKind.Length, 10), new FamilyValue("holes", FamilyValueKind.Integer, 1)], revit.Order.Types[1].Values);
        var check = Cli("exchange", "convert", job);
        Assert.True(check.Exit == 0, check.Text);
        Assert.All(check.Job.GetProperty("types").EnumerateArray(), t => Assert.InRange(t.GetProperty("worstGapMm").GetDouble(), 0, 1e-6));
        Assert.Throws<IOException>(() => FamilyExchange.Translate(Path.Combine(job, "request.json"), revit));
        File.AppendAllText(Path.Combine(job, "family.rfa"), " ");
        Assert.Contains("changed after Revit saved it", Cli("exchange", "convert", job).Text);
    });

    [Theory]
    [InlineData("crossed types", "mm away from the part")]
    [InlineData("lost type", "no such type")]
    [InlineData("hole filled", "a cylinder face of the part is missing")]
    [InlineData("moved", "mm away from the part")]
    [InlineData("mirrored", "mm away from the part")]
    [InlineData("wrong unit", "mm away from the part")]
    [InlineData("hollow", "its volume is")]
    [InlineData("millimetres", "Revit works in feet")]
    [InlineData("refusal", "could not convert the shape")]
    public void AWrongFamilyIsNotPassedOn(string fault, string expected) => InJob((job, _) =>
    {
        try { FamilyExchange.Translate(Path.Combine(job, "request.json"), new StandIn(fault)); }
        catch (InvalidOperationException) when (fault == "refusal") { }
        var check = Cli("exchange", "convert", job);
        Assert.Equal(1, check.Exit);
        Assert.Contains(expected, check.Text);
    });

    // Cones, tori, spheres and fitted surfaces, as one family of loose parts.
    [Fact]
    [Trait("Category", "Slow")]
    public void CurvedPartsCompareToo()
    {
        var work = Directory.CreateTempSubdirectory("revit-curved-");
        try
        {
            string[] parts = [.. new[] { "UniformRounding/frustum-rounded", "UniformRounding/ell-rounded", "Fillet/BrepBench/ball-and-post", "Decompile/ctc-05-turned-stack" }
                .Select(p => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures/Regression", p + ".firmament")))];
            var job = Path.Combine(work.FullName, "job");
            var sent = Cli(["exchange", "out", "revit", job, .. parts]);
            Assert.True(sent.Exit == 0, sent.Text);
            FamilyExchange.Translate(Path.Combine(job, "request.json"), new StandIn());
            var check = Cli("exchange", "convert", job);
            Assert.True(check.Exit == 0, check.Text);
        }
        finally { work.Delete(true); }
    }

    [Fact]
    public void ShortEdgesAndBadNamesAreSaidBeforeRevitRuns()
    {
        var thin = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(20, 10, 0.5).Value).Value;
        Assert.Contains("4 edges shorter than 0.8 mm", Assert.Single(FamilyExchange.ShortEdges("Shim", thin)));
        Assert.Empty(FamilyExchange.ShortEdges("Block", Step242Exporter.ExportBody(BrepPrimitives.CreateBox(20, 10, 5).Value).Value));
        var job = Path.Combine(Path.GetTempPath(), "never-" + Guid.NewGuid().ToString("N"));
        Assert.Contains("cannot be a name in Revit", Assert.Throws<ArgumentException>(() => FamilyExchange.Prepare(job, "Shims", [new("a:b", thin, [])])).Message);
        Assert.Contains("Two parts are named", Assert.Throws<ArgumentException>(() => FamilyExchange.Prepare(job, "Shims", [new("A", thin, []), new("a", thin, [])])).Message);
        Assert.False(Directory.Exists(job));
    }
}
