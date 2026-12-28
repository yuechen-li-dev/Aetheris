using System.Globalization;
using System.Text.Json;
using Aetheris.FreeCad;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Connectors;

internal sealed record Measurement(double Volume, double Area, double[] Centroid, double[] Bounds, int Faces);
internal sealed record Translation(int? Index, string? Sha256, string? StepSha256, double MmPerUnit,
    Measurement? Measured, string? Error, int? SaveWarnings = null);
internal sealed record Receipt(string Schema, string RequestSha256, string Version, Translation[] Items);

internal static class Qualification
{
    const double PositionMm = 0.001;
    const double Relative = 0.0002;


    internal static async Task<int> Run(string dir)
    {
        var requestPath = Path.Combine(dir, "request.json");
        using var requestFile = File.OpenRead(requestPath);
        var request = Request.Read(requestPath);
        var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(Path.Combine(dir, request.Provider + ".json")), Program.Json);
        var provider = request.Provider == "fusion" ? "Fusion" : "SOLIDWORKS";
        if (receipt is not { Items: not null } || receipt.Schema != $"aetheris.{request.Provider}/1"
            || string.IsNullOrWhiteSpace(receipt.Version) || receipt.RequestSha256 != Program.Digest(requestPath)
            || receipt.Items.Length != request.Items.Length || receipt.Items.Where((item, i) => item?.Index != i).Any())
            throw new InvalidDataException($"Missing, stale or mismatched {provider} receipt. Prepare and translate a new job.");

        var run = Directory.CreateDirectory(Path.Combine(dir, $"check-{Guid.NewGuid():N}")).FullName;
        using var client = new FreeCadClient();
        var version = await client.QueryAsync(new { op = "version" });
        var results = new List<object>();
        var failures = 0;
        for (int i = 0; i < request.Items.Length; ++i)
        {
            var asset = request.Items[i];
            var translation = receipt.Items[i];
            try
            {
                var evidence = await Check(client, dir, run, i, asset, translation, request);
                results.Add(new { index = i, asset, translation, passed = true, evidence });
                Console.WriteLine($"PASS {asset.Name} -> {Path.Combine(run, $"{i}.ap242.step")}");
            }
            catch (Exception ex)
            {
                ++failures;
                results.Add(new { index = i, asset, translation, passed = false, error = ex.Message });
                Console.Error.WriteLine($"FAIL {asset.Name}: {ex.Message}");
            }
        }
        var report = new
        {
            schema = "aetheris.qualification/1",
            receipt.RequestSha256,
            request.Provider,
            hostVersion = receipt.Version,
            fusion = request.Provider == "fusion" ? receipt.Version : null,
            request.SeedSha256,
            freeCad = version,
            limits = new { positionMm = PositionMm, relative = Relative },
            passed = failures == 0,
            items = results
        };
        var path = Path.Combine(run, "report.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, Program.Json));
        Console.WriteLine(path);
        return failures == 0 ? 0 : 1;
    }

    static async Task<object> Check(FreeCadClient client, string dir, string run, int index, Asset asset,
        Translation item, Request request)
    {
        if (item.Error != null) throw new InvalidDataException(item.Error);
        if (item.Measured is not { Centroid.Length: 3, Bounds.Length: 6 } measured
            || !double.IsFinite(item.MmPerUnit) || item.MmPerUnit <= 0)
            throw new InvalidDataException("Expected translated geometry, measurements and explicit units.");
        var source = Path.Combine(dir, $"{index}.{asset.Format}");
        var step = Path.Combine(dir, $"{index}.step");
        if ((!request.Sample && item.Sha256 != asset.Sha256) || Program.Digest(source) != item.Sha256
            || Program.Digest(step) != item.StepSha256)
            throw new InvalidDataException("Input or STEP digest mismatch. Prepare and translate a new job.");
        string? seed = null;
        if (request.Provider == "solidworks")
        {
            if (item.MmPerUnit != 1000) throw new InvalidDataException("Expected SOLIDWORKS API measurements in metres.");
            if (request.Sample)
            {
                seed = Path.Combine(dir, "seed.step");
                if (Program.Digest(seed) != request.SeedSha256) throw new InvalidDataException("STEP seed digest mismatch.");
            }
        }
        else
        {
            var units = File.ReadLines(source).Skip(2).FirstOrDefault()?.Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!double.TryParse(units, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)
                || scale != item.MmPerUnit)
                throw new InvalidDataException("Fusion receipt units disagree with the SAT/SMT header.");
        }
        if (request.Sample && request.Provider == "fusion")
        {
            var removed = 72 * Math.PI;
            var volume = 8320 - removed;
            var plate = new Measurement(volume, 3136 + 30 * Math.PI, [-6 * removed / volume, -3 * removed / volume, 0],
                [-20, -13, -4, 20, 13, 4], 7);
            Compare("analytic sample", plate, measured.Volume, measured.Area, measured.Centroid, measured.Bounds);
        }

        var (body, before) = Import(File.ReadAllText(step), measured);
        var export = Step242Exporter.ExportBody(body, new Step242ExportOptions
        {
            BrepExportPreflightMode = BrepExportPreflightMode.Enforce
        });
        if (!export.IsSuccess) throw new InvalidDataException("AP242 export: " +
            string.Join(" | ", export.Diagnostics.Select(d => d.Message)));
        var (_, after) = Import(export.Value, measured);
        var candidate = Path.Combine(run, $"{index}.candidate.step");
        File.WriteAllText(candidate, export.Value);
        var original = await Inspect(client, step, measured);
        var reloaded = await Inspect(client, candidate, measured);
        var boundaries = await CompareBoundaries(client, step, candidate);
        var seedCheck = seed == null ? null : new
        {
            shape = await Inspect(client, seed, measured),
            boundaries = await CompareBoundaries(client, seed, candidate)
        };
        if (Program.Digest(step) != item.StepSha256 || Program.Digest(source) != item.Sha256
            || seed != null && Program.Digest(seed) != request.SeedSha256)
            throw new InvalidDataException("Files changed during qualification. Prepare a new job.");
        var output = $"{index}.ap242.step";
        var sha256 = Program.Digest(candidate);
        File.Move(candidate, Path.Combine(run, output));
        return new { output, sha256, before, after, original, reloaded, boundaries, seedCheck };
    }

    static async Task<JsonElement> CompareBoundaries(FreeCadClient client, string step, string candidate)
    {
        var boundaries = await client.QueryAsync(new
        {
            op = "compareBoundaries",
            a = new { kind = "step", path = step },
            b = new { kind = "step", path = candidate }
        });
        foreach (string direction in new[] { "forward", "reverse" })
        {
            var gap = boundaries.GetProperty(direction).GetProperty("maxMm").GetDouble();
            if (!double.IsFinite(gap) || gap > PositionMm)
                throw new InvalidDataException($"FreeCAD {direction} boundary gap {gap} mm exceeds {PositionMm} mm.");
        }
        return boundaries;
    }

    static (BrepBody, object) Import(string text, Measurement measured)
    {
        var result = ImportOrchestrator.CreateDefault().Import(new ImportRequest(text,
            new ImportPolicy(PreferredLane: ImportLaneKind.ExactBRep)));
        if (!result.BodyResult.IsSuccess) throw new InvalidDataException("STEP import: " +
            string.Join(" | ", result.BodyResult.Diagnostics.Select(d => d.Message)));
        if (result.Lane != ImportLaneKind.ExactBRep || result.RepresentationTruth != ImportRepresentationTruthKind.ExactBRep)
            throw new InvalidDataException($"Requires exact B-rep. Received {result.Lane}/{result.RepresentationTruth}.");
        var body = result.BodyResult.Value;
        if (!BrepBoundaryVolume.TryEvaluate(body, body.Topology.Faces.Select(f => f.Id), out var p, out var reason))
            throw new InvalidDataException($"Boundary measurement unavailable: {reason}");
        double[] centroid = [p.Centroid.X, p.Centroid.Y, p.Centroid.Z];
        Compare("Aetheris", measured, p.Volume, p.Area, centroid);
        return (body, new
        {
            p.Volume,
            p.Area,
            centroid,
            p.ErrorEstimate,
            faces = body.Topology.Faces.Count(),
            diagnostics = result.BodyResult.Diagnostics.Select(d => d.Message)
        });
    }

    static void Compare(string stage, Measurement expected, double volume, double area, double[] centroid,
        double[]? bounds = null)
    {
        static bool Near(double a, double b, double limit) =>
            double.IsFinite(a) && double.IsFinite(b) && Math.Abs(a - b) <= limit;
        static bool Points(double[] a, double[] b, int length) =>
            a?.Length == length && b?.Length == length && a.Zip(b).All(p => Near(p.First, p.Second, PositionMm));
        if (expected.Faces <= 0 || expected.Volume <= 0 || expected.Area <= 0 || volume <= 0 || area <= 0
            || !Near(expected.Volume, volume, Relative * expected.Volume)
            || !Near(expected.Area, area, Relative * expected.Area))
            throw new InvalidDataException($"{stage} volume/area mismatch. Expected {expected.Volume}/{expected.Area}, got {volume}/{area}.");
        if (!Points(expected.Centroid, centroid, 3))
            throw new InvalidDataException($"{stage} centroid mismatch. Check orientation and feature placement.");
        if (bounds != null && !Points(expected.Bounds, bounds, 6))
            throw new InvalidDataException($"{stage} bounds mismatch. Check units, origin and surface extents.");
    }

    static async Task<JsonElement> Inspect(FreeCadClient client, string path, Measurement measured)
    {
        var shape = await client.InspectStepAsync(path);
        if (shape.GetProperty("empty").GetBoolean() || !shape.GetProperty("valid").GetBoolean()
            || !shape.GetProperty("closed").GetBoolean() || shape.GetProperty("solids").GetInt32() != 1)
            throw new InvalidDataException("FreeCAD expected one valid closed solid.");
        Compare("FreeCAD", measured, shape.GetProperty("volume").GetDouble(), shape.GetProperty("area").GetDouble(),
            shape.GetProperty("centroid").Deserialize<double[]>()!, shape.GetProperty("bounds").Deserialize<double[]>()!);
        return shape;
    }
}
