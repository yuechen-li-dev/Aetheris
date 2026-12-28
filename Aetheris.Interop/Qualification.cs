using System.Globalization;
using System.Text.Json;
using Aetheris.FreeCad;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Interop;

internal sealed record Measurement(double Volume, double Area, double[] Centroid, double[] Bounds, int Faces);
internal sealed record Translation(int? Index, string? Sha256, string? StepSha256, double MmPerUnit,
    Measurement? Measured, string? Error, int? SaveWarnings = null, string? NativeSha256 = null);
internal sealed record Receipt(string Schema, string RequestSha256, string Version, Translation[] Items);

public sealed record NativeDelivery(string Path, string Sha256);
public sealed record QualifiedPart(string Format, string SourceSha256, string Path, string Ap242Sha256,
    double MmPerUnit, double MaxSampleGapMm)
{
    public NativeDelivery? Native { get; init; }
}
public sealed record ExchangeItem(string Name, QualifiedPart? Part, string? Error);
public sealed record QualifiedJob(string Provider, string HostVersion, string OcctVersion, string ReportPath,
    IReadOnlyList<ExchangeItem> Items);
public sealed record ConvertedPart(string Format, string SourceSha256, string Path, string Ap242Sha256, double MmPerUnit)
{
    public NativeDelivery? Native { get; init; }
}
public sealed record ConversionItem(string Name, ConvertedPart? Part, string? Error);
public sealed record ConversionJob(string Provider, string HostVersion, string ReportPath, IReadOnlyList<ConversionItem> Items);

/// <summary>Independently check a translated connector job. Only passing items have an AP242 artifact.</summary>
public static partial class CadExchange
{
    const double PositionMm = 0.001;
    const double Relative = 0.0002;

    public static async Task<QualifiedJob> QualifyAsync(string dir, CancellationToken cancellation = default)
    {
        var result = await ProcessAsync(dir, true, cancellation);
        return new(result.Provider, result.HostVersion, result.OcctVersion ?? throw new InvalidDataException("Missing OCCT version."), result.ReportPath,
            result.Items.Select(i => new ExchangeItem(i.Name, i.Part is { } p
                ? new QualifiedPart(p.Format, p.SourceSha256, p.Path, p.Ap242Sha256, p.MmPerUnit,
                    i.Gap ?? throw new InvalidDataException("Missing boundary comparison.")) { Native = p.Native }
                : null, i.Error)).ToArray());
    }

    /// <summary>Check host measurements and AP242 round trip without claiming independent OCCT evidence.</summary>
    public static async Task<ConversionJob> ConvertAsync(string dir, CancellationToken cancellation = default)
    {
        var result = await ProcessAsync(dir, false, cancellation);
        return new(result.Provider, result.HostVersion, result.ReportPath,
            result.Items.Select(i => new ConversionItem(i.Name, i.Part, i.Error)).ToArray());
    }

    private sealed record ReviewItem(string Name, ConvertedPart? Part, double? Gap, string? Error);
    private sealed record Review(string Provider, string HostVersion, string? OcctVersion, string ReportPath, IReadOnlyList<ReviewItem> Items);

    private static async Task<Review> ProcessAsync(
        string dir, bool independent, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        dir = Path.GetFullPath(dir);
        var items = new List<ReviewItem>();
        var requestPath = Path.Combine(dir, "request.json");
        using var requestFile = File.OpenRead(requestPath);
        var request = Request.Read(requestPath);
        var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(Path.Combine(dir, request.Provider + ".json")), ExchangeFiles.Json);
        var provider = request.Profile.Name;
        if (receipt is not { Items: not null } || receipt.Schema != request.ReceiptSchema
            || string.IsNullOrWhiteSpace(receipt.Version) || receipt.RequestSha256 != ExchangeFiles.Digest(requestPath)
            || receipt.Items.Length != request.Items.Length || receipt.Items.Where((item, i) => item?.Index != i).Any())
            throw new InvalidDataException($"Missing, stale or mismatched {provider} receipt. Prepare and translate a new job.");

        var run = Directory.CreateDirectory(Path.Combine(dir, $"check-{Guid.NewGuid():N}")).FullName;
        using var client = independent ? new FreeCadClient() : null;
        JsonElement? version = client == null ? null : await client.QueryAsync(new { op = "version" }, cancellation);
        var results = new List<object>();
        var failures = 0;
        for (int i = 0; i < request.Items.Length; ++i)
        {
            var asset = request.Items[i];
            var translation = receipt.Items[i];
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var (evidence, part, gap) = await Check(client, dir, run, i, asset, translation, request, cancellation);
                results.Add(new { index = i, asset, translation, passed = true, evidence });
                items.Add(new(asset.Name, part, gap, null));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ++failures;
                results.Add(new { index = i, asset, translation, passed = false, error = ex.Message });
                items.Add(new(asset.Name, null, null, ex.Message));
            }
        }
        var report = new
        {
            schema = independent ? "aetheris.qualification/1" : "aetheris.conversion/1",
            checks = independent ? "HostMeasurements+AP242RoundTrip+OCCT" : "HostMeasurements+AP242RoundTrip",
            receipt.RequestSha256,
            request.Provider,
            request.Direction,
            hostVersion = receipt.Version,
            fusion = request.Provider == "fusion" ? receipt.Version : null,
            request.SeedSha256,
            freeCad = version,
            limits = new { positionMm = PositionMm, relative = Relative },
            passed = failures == 0,
            items = results
        };
        var path = Path.Combine(run, "report.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, ExchangeFiles.Json));
        return new(request.Provider, receipt.Version, version?.GetProperty("occt").GetString(), path, items);
    }

    static async Task<(object, ConvertedPart, double?)> Check(FreeCadClient? client, string dir, string run, int index, Asset asset,
        Translation item, Request request, CancellationToken cancellation)
    {
        if (item.Error != null) throw new InvalidDataException(item.Error);
        if (item.Measured is not { Centroid.Length: 3, Bounds.Length: 6 } measured
            || !double.IsFinite(item.MmPerUnit) || item.MmPerUnit <= 0)
            throw new InvalidDataException("Expected translated geometry, measurements and explicit units.");
        var source = Path.Combine(dir, request.Input(index));
        var step = Path.Combine(dir, $"{index}.step");
        if ((!request.Sample && item.Sha256 != asset.Sha256) || ExchangeFiles.Digest(source) != item.Sha256
            || ExchangeFiles.Digest(step) != item.StepSha256)
            throw new InvalidDataException("Input or STEP digest mismatch. Prepare and translate a new job.");
        string? seed = null;
        NativeDelivery? native = null;
        if (request.Direction == "out")
        {
            var path = Path.Combine(dir, "0." + request.Profile.NativeExtension);
            if (item.MmPerUnit != request.Profile.OutboundMmPerUnit || item.SaveWarnings is > 0)
                throw new InvalidDataException("Unexpected host API units or native save warning. Check the host receipt.");
            if (item.NativeSha256 == null || new FileInfo(path).Length == 0 || ExchangeFiles.Digest(path) != item.NativeSha256)
                throw new InvalidDataException("Native delivery digest mismatch. Run a new outbound job.");
            native = new(path, item.NativeSha256);
            seed = source;
            Import(File.ReadAllText(source), measured);
        }
        else if (request.Profile.ApiMmPerUnit is double apiScale)
        {
            if (item.MmPerUnit != apiScale) throw new InvalidDataException($"Expected {request.Profile.Name} API measurements at {apiScale} mm per unit.");
            if (request.Sample)
            {
                seed = Path.Combine(dir, "seed.step");
                if (ExchangeFiles.Digest(seed) != request.SeedSha256) throw new InvalidDataException("STEP seed digest mismatch.");
            }
        }
        else if (request.Profile == ExchangeProfile.Fusion)
        {
            var units = File.ReadLines(source).Skip(2).FirstOrDefault()?.Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!double.TryParse(units, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)
                || scale != item.MmPerUnit)
                throw new InvalidDataException("Fusion receipt units disagree with the SAT/SMT header.");
        }
        else throw new InvalidDataException($"No unit policy for {request.Provider}.");
        if (request.Sample && request.Profile == ExchangeProfile.Fusion)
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
        JsonElement? original = null, reloaded = null, boundaries = null;
        double? maxGap = null;
        if (client != null)
        {
            original = await Inspect(client, step, measured, cancellation);
            reloaded = await Inspect(client, candidate, measured, cancellation);
            var comparison = await CompareBoundaries(client, step, candidate, cancellation);
            boundaries = comparison;
            maxGap = Math.Max(comparison.GetProperty("forward").GetProperty("maxMm").GetDouble(),
                comparison.GetProperty("reverse").GetProperty("maxMm").GetDouble());
        }
        var seedCheck = seed == null || client == null ? null : new
        {
            shape = await Inspect(client, seed, measured, cancellation),
            boundaries = await CompareBoundaries(client, seed, candidate, cancellation)
        };
        if (ExchangeFiles.Digest(step) != item.StepSha256 || ExchangeFiles.Digest(source) != item.Sha256
            || native != null && ExchangeFiles.Digest(native.Path) != native.Sha256
            || request.Sample && seed != null && ExchangeFiles.Digest(seed) != request.SeedSha256)
            throw new InvalidDataException("Files changed during qualification. Prepare a new job.");
        var output = request.Direction == "document" ? "part.step" : $"{index}.ap242.step";
        var sha256 = ExchangeFiles.Digest(candidate);
        File.Move(candidate, Path.Combine(run, output));
        if (seedCheck != null && maxGap.HasValue)
            maxGap = Math.Max(maxGap.Value, Math.Max(seedCheck.boundaries.GetProperty("forward").GetProperty("maxMm").GetDouble(),
                seedCheck.boundaries.GetProperty("reverse").GetProperty("maxMm").GetDouble()));
        return (new { output, sha256, before, after, original, reloaded, boundaries, seedCheck, native },
            new(asset.Format, item.Sha256!, Path.Combine(run, output), sha256, item.MmPerUnit) { Native = native }, maxGap);
    }

    static async Task<JsonElement> CompareBoundaries(FreeCadClient client, string step, string candidate, CancellationToken cancellation)
    {
        var boundaries = await client.QueryAsync(new
        {
            op = "compareBoundaries",
            a = new { kind = "step", path = step },
            b = new { kind = "step", path = candidate }
        }, cancellation);
        foreach (string direction in new[] { "forward", "reverse" })
        {
            var gap = boundaries.GetProperty(direction).GetProperty("maxMm").GetDouble();
            if (!double.IsFinite(gap) || gap > PositionMm)
                throw new InvalidDataException($"FreeCAD {direction} boundary gap {gap} mm exceeds {PositionMm} mm.");
        }
        return boundaries;
    }

    internal static (BrepBody, object) Import(string text, Measurement? measured)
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
        if (measured != null) Compare("Aetheris", measured, p.Volume, p.Area, centroid);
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

    static async Task<JsonElement> Inspect(FreeCadClient client, string path, Measurement measured, CancellationToken cancellation)
    {
        var shape = await client.QueryAsync(new { op = "inspect", tightBounds = true,
            a = new { kind = "step", path = Path.GetFullPath(path) } }, cancellation);
        if (shape.GetProperty("empty").GetBoolean() || !shape.GetProperty("valid").GetBoolean()
            || !shape.GetProperty("closed").GetBoolean() || shape.GetProperty("solids").GetInt32() != 1)
            throw new InvalidDataException("FreeCAD expected one valid closed solid.");
        Compare("FreeCAD", measured, shape.GetProperty("volume").GetDouble(), shape.GetProperty("area").GetDouble(),
            shape.GetProperty("centroid").Deserialize<double[]>()!, shape.GetProperty("bounds").Deserialize<double[]>()!);
        return shape;
    }
}
