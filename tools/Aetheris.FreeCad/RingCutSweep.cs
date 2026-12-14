using System.Text.Json;
using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.FreeCad;

internal static class RingCutSweep
{
    private sealed record Measures(double Volume, int Faces, int Euler, double Lift, double MeshVolume, int Triangles);

    internal static async Task Run(FreeCadClient client)
    {
        Console.Error.WriteLine(await client.QueryAsync(new { op = "version" }));
        var folder = Directory.CreateDirectory("artifacts/local/cir-cut/sweep").FullName;
        var rows = new (bool Valid, string Row)[31];
        await Parallel.ForEachAsync(Enumerable.Range(0, rows.Length), new ParallelOptions { MaxDegreeOfParallelism = 3 },
            async (degrees, _) =>
            {
                try { rows[degrees] = await Check(client, folder, degrees); }
                catch (Exception e)
                {
                    rows[degrees] = (false, JsonSerializer.Serialize(new { degrees, valid = false, error = e.Message }));
                }
                Console.Error.WriteLine($"{degrees} degrees: {rows[degrees].Valid}");
            });
        foreach (var row in rows) Console.WriteLine(row.Row);
        if (rows.Any(r => !r.Valid)) throw new InvalidDataException("Subtraction failed. Inspect rows with valid=false.");
    }

    private static async Task<(bool, string)> Check(FreeCadClient client, string folder, int degrees)
    {
        var tilt = Math.PI / 2 - degrees * Math.PI / 180;
        var center = new Vector3D(0, .43, .1);
        var axis = new Vector3D(Math.Sin(tilt), 0, Math.Cos(tilt));
        var root = new SdfSubtractNode(new SdfTorusNode(6, 2), new SdfTransformNode(new SdfCylinderNode(.82, 24),
            Transform3D.CreateRotationY(tilt) * Transform3D.CreateTranslation(center)));
        var result = CirRingSubtraction.Build(root);
        if (!result.IsSuccess) throw new InvalidDataException(string.Join(", ", result.Diagnostics));
        var path = Path.Combine(folder, $"tilt-{degrees:D2}");
        var original = Evaluate(result.Value, path + ".stl");
        var text = Step242Exporter.ExportBody(result.Value);
        if (!text.IsSuccess) throw new InvalidDataException(string.Join(", ", text.Diagnostics));
        File.WriteAllText(path + ".step", text.Value);
        var imported = Step242Importer.ImportBody(File.ReadAllText(path + ".step"));
        if (!imported.IsSuccess) throw new InvalidDataException(string.Join(", ", imported.Diagnostics));
        var roundTrip = Evaluate(imported.Value, path + "-roundtrip.stl");

        static double[] XYZ(Vector3D p) => [p.X, p.Y, p.Z];
        var stock = new { kind = "torus", major = 6, minor = 2 };
        var cutter = new { kind = "cylinder", radius = .82, height = 24, @base = XYZ(center - axis * 12), axis = XYZ(axis) };
        var reference = await client.QueryAsync(new { op = "cut", a = stock, b = cutter, ringCut = true });
        var common = await client.QueryAsync(new { op = "common", a = stock, b = cutter });
        var step = await client.QueryAsync(new { op = "inspect", a = new { kind = "step", path = path + ".step" }, ringCut = true });
        var stl = await client.QueryAsync(new { op = "mesh", path = path + ".stl" });
        var second = await client.QueryAsync(new { op = "mesh", path = path + "-roundtrip.stl" });
        static bool Solid(JsonElement r) => r.GetProperty("valid").GetBoolean() &&
            r.GetProperty("closed").GetBoolean() && r.GetProperty("solids").GetInt32() == 1;
        static bool MeshMatches(JsonElement r, Measures m) => r.GetProperty("solid").GetBoolean() &&
            r.GetProperty("consistent").GetBoolean() && r.GetProperty("triangles").GetInt32() == m.Triangles &&
            Math.Abs(r.GetProperty("signedVolume").GetDouble() - m.MeshVolume) < 1e-6;
        var volume = reference.GetProperty("boundaryVolume").GetDouble();
        var removed = 48 * Math.PI * Math.PI - original.Volume;
        var commonVolume = common.GetProperty("empty").GetBoolean() ? 0 : common.GetProperty("volume").GetDouble();
        // Retain the default OCCT mass properties too. Their integration error
        // is visible in cut + common even when the boundary curves agree.
        var defaultMassDelta = original.Volume - reference.GetProperty("volume").GetDouble();
        var defaultStepDelta = original.Volume - step.GetProperty("volume").GetDouble();
        var valid = Solid(reference) && Solid(step) && MeshMatches(stl, original) && MeshMatches(second, roundTrip) &&
            original.Euler == roundTrip.Euler && original.Faces == roundTrip.Faces &&
            original.Euler == reference.GetProperty("euler").GetInt32() &&
            original.Euler == step.GetProperty("euler").GetInt32() &&
            Math.Abs(original.Volume - roundTrip.Volume) < 1e-5 &&
            reference.GetProperty("openings").GetInt32() == step.GetProperty("openings").GetInt32() &&
            Math.Abs(removed - commonVolume) <= Math.Min(.002, Math.Abs(removed) * .001 + 1e-8) &&
            Math.Abs(original.Volume - volume) < 1e-5 &&
            Math.Abs(original.Volume - step.GetProperty("boundaryVolume").GetDouble()) < 1e-5 &&
            Math.Abs(original.MeshVolume - volume) < .01 * volume && Math.Abs(roundTrip.MeshVolume - volume) < .01 * volume;
        return (valid, JsonSerializer.Serialize(new { degrees, valid, original, roundTrip, reference, step, stl, second, commonVolume, defaultMassDelta, defaultStepDelta }));
    }

    private static Measures Evaluate(BrepBody body, string path)
    {
        var graph = body.Topology;
        var topology = TopologyGraphValidator.Validate(graph);
        var lifts = BrepPcurveValidator.Validate(body, 1e-6, requireEveryCoedge: true, samples: 129);
        if (!topology.IsSuccess || !lifts.IsValid || !BrepExportPreflight.Validate(body).IsValid ||
            graph.Coedges.GroupBy(c => c.EdgeId).Any(g => g.Count() != 2 || g.First().IsReversed == g.Last().IsReversed))
            throw new InvalidDataException($"Invalid BRep or pcurves for {path}");
        if (!BrepBoundaryVolume.TryVolume(body, graph.Faces.Select(f => f.Id), out var volume, out _, out var reason))
            throw new InvalidDataException(reason);
        if (!DisplayClosedMesh.TryBuild(body, out var mesh, out var failure)) throw new InvalidDataException(failure);
        BinaryStlExporter.Export(path, mesh, out var report);
        var euler = graph.Vertices.Count() - graph.Edges.Count() + graph.Faces.Sum(f => 2 - f.LoopIds.Count);
        if (!report.IsConnected || !report.IsWatertight || !report.IsOutwardOriented ||
            euler != report.VertexCount - report.TriangleCount / 2)
            throw new InvalidDataException($"Mesh and solid topology differ for {path}");
        return new(volume, graph.Faces.Count(), euler, lifts.MaximumReconstructionDeviation, report.SignedVolume, report.TriangleCount);
    }
}
