using System.Text.Json;
using Aetheris.FreeCad;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Interop;

[Flags]
public enum CadCapabilities
{
    None = 0, Inspection = 1, Distance = 2, Clearance = 4, Section = 8,
    BooleanMeasurement = 16, SampledBoundaryComparison = 32, PointLocation = 64, StlInspection = 128
}

public enum CadBoolean { Common, Cut, Fuse }
public enum ClearanceKind { Separated, WithinTolerance, Interference }
public enum PointLocation { Inside, Boundary, Outside }

public sealed record CadProvider(string Name, string HostVersion, string KernelVersion, CadCapabilities Capabilities);
public sealed record CadBounds(Point3D Min, Point3D Max);
public sealed record ShapeInspection(bool Empty, bool Valid, bool Closed, int Solids, int Shells, int Faces,
    int Edges, int Vertices, double AreaMm2, double? VolumeMm3, Point3D? Centroid, CadBounds? Bounds);
public sealed record StlInspection(bool Solid, bool Consistent, int Triangles, double VolumeMm3, double SignedVolumeMm3);
public sealed record ClosestPair(Point3D First, Point3D Second);
public sealed record CadDistance(double DistanceMm, IReadOnlyList<ClosestPair> Witnesses);
public sealed record CadClearance(ClearanceKind Kind, CadDistance Separation, double CommonVolumeMm3, double ToleranceMm);
public sealed record SectionWire(double LengthMm, bool Closed);
public sealed record CadSection(int Edges, int Vertices, IReadOnlyList<SectionWire> Wires);
public sealed record BoundarySamples(double MaxMm, int FaceSamples, int EdgeSamples);
public sealed record BoundaryComparison(BoundarySamples Forward, BoundarySamples Reverse);
public sealed record SurfaceHit(int Face, string Surface, Point3D Point, double U, double V, Vector3D? Normal);
public sealed record PointQuery(PointLocation Location, double DistanceToBoundaryMm, IReadOnlyList<SurfaceHit> Hits);

/// <summary>One serialized, disposable OCCT worker. A cancelled in-flight operation terminates the session.</summary>
public sealed class OpenCascadeSession : ISolidPairQuery
{
    private readonly FreeCadClient worker;
    public OpenCascadeSession(string? python = null) => worker = new(python);
    public void Dispose() => worker.Dispose();

    /// <summary>Check the actual placed bodies, including occurrence transforms and edits.</summary>
    public SolidPairMeasurement Measure(BrepBody first, BrepBody second)
    {
        var folder = Directory.CreateTempSubdirectory("aetheris-occt-");
        try
        {
            var a = Stage(first, "first.step");
            var b = Stage(second, "second.step");
            // The compiler is synchronous and may run under a UI synchronization context.
            return Task.Run(async () =>
            {
                var provider = await ProviderAsync();
                var check = await ClearanceAsync(a.Shape, b.Shape);
                var pair = check.Separation.Witnesses.FirstOrDefault();
                return new SolidPairMeasurement(check.Separation.DistanceMm, check.CommonVolumeMm3, pair?.First, pair?.Second,
                    provider.HostVersion, provider.KernelVersion, a.Hash, b.Hash);
            }).GetAwaiter().GetResult();
        }
        finally { folder.Delete(recursive: true); }

        (CadShape Shape, string Hash) Stage(BrepBody body, string file)
        {
            var step = Step242Exporter.ExportBody(body, new Step242ExportOptions
            {
                BrepExportPreflightMode = BrepExportPreflightMode.Enforce
            });
            if (!step.IsSuccess) throw new InvalidDataException($"Cannot transfer {file}: " +
                string.Join(" | ", step.Diagnostics.Select(d => d.Message)));
            var path = Path.Combine(folder.FullName, file);
            File.WriteAllText(path, step.Value);
            var hash = ExchangeFiles.Digest(path);
            return (CadShape.Step(path, hash), hash);
        }
    }

    public async Task<CadProvider> ProviderAsync(CancellationToken cancellation = default)
    {
        var r = await worker.QueryAsync(new { op = "version" }, cancellation);
        return new("FreeCAD", string.Join(".", r.GetProperty("freecad").EnumerateArray().Select(v => v.GetString())),
            r.GetProperty("occt").GetString()!, CadCapabilities.Inspection | CadCapabilities.Distance |
            CadCapabilities.Clearance | CadCapabilities.Section | CadCapabilities.BooleanMeasurement |
            CadCapabilities.SampledBoundaryComparison | CadCapabilities.PointLocation | CadCapabilities.StlInspection);
    }

    public async Task<ShapeInspection> InspectAsync(CadShape shape, CancellationToken cancellation = default) =>
        Inspect(await worker.QueryAsync(new { op = "inspect", a = shape.Spec }, cancellation));

    public async Task<StlInspection> InspectStlAsync(string path, CancellationToken cancellation = default)
    {
        var r = await worker.QueryAsync(new { op = "mesh", path = Path.GetFullPath(path) }, cancellation);
        return new(Flag(r, "solid"), Flag(r, "consistent"), Count(r, "triangles"), Number(r, "volume"), Number(r, "signedVolume"));
    }

    public async Task<CadDistance> DistanceAsync(CadShape first, CadShape second, CancellationToken cancellation = default) =>
        Distance(await Pair("distance", first, second, cancellation));

    /// <summary>Measure overlap as well as proximity. A positive common volume dominates distance even for containment.</summary>
    public async Task<CadClearance> ClearanceAsync(CadShape first, CadShape second, double toleranceMm = 1e-7,
        CancellationToken cancellation = default)
    {
        if (!double.IsFinite(toleranceMm) || toleranceMm < 0) throw new ArgumentOutOfRangeException(nameof(toleranceMm));
        var r = await Pair("clearance", first, second, cancellation);
        var distance = Distance(r);
        var volume = Number(r, "commonVolume");
        var kind = volume > 0 ? ClearanceKind.Interference :
            distance.DistanceMm <= toleranceMm ? ClearanceKind.WithinTolerance : ClearanceKind.Separated;
        return new(kind, distance, volume, toleranceMm);
    }

    /// <summary>Measure OCCT's result without replacing or mutating either operand.</summary>
    public async Task<ShapeInspection> MeasureBooleanAsync(CadBoolean operation, CadShape first, CadShape second,
        CancellationToken cancellation = default) =>
        Inspect(await Pair(operation switch
        {
            CadBoolean.Common => "common", CadBoolean.Cut => "cut", CadBoolean.Fuse => "fuse",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        }, first, second, cancellation));

    public async Task<CadSection> SectionAsync(CadShape first, CadShape second, CancellationToken cancellation = default)
    {
        var r = await Pair("section", first, second, cancellation);
        return new(Count(r, "edges"), Count(r, "vertices"), r.GetProperty("wires").EnumerateArray()
            .Select(w => new SectionWire(Number(w, "length"), Flag(w, "closed"))).ToArray());
    }

    public async Task<BoundaryComparison> CompareBoundariesAsync(CadShape first, CadShape second,
        CancellationToken cancellation = default)
    {
        var r = await Pair("compareBoundaries", first, second, cancellation);
        static BoundarySamples Samples(JsonElement s) => new(Number(s, "maxMm"), Count(s, "faceSamples"), Count(s, "edgeSamples"));
        return new(Samples(r.GetProperty("forward")), Samples(r.GetProperty("reverse")));
    }

    /// <summary>Classify against one solid and project onto the nearest trimmed faces. Face numbers are local to this read.</summary>
    public async Task<PointQuery> LocateAsync(CadShape shape, Point3D point, double toleranceMm = 1e-7,
        CancellationToken cancellation = default)
    {
        if (!double.IsFinite(toleranceMm) || toleranceMm <= 0) throw new ArgumentOutOfRangeException(nameof(toleranceMm));
        var r = await worker.QueryAsync(new { op = "locate", a = shape.Spec, point = CadShape.XYZ(point), tolerance = toleranceMm }, cancellation);
        var hits = r.GetProperty("hits").EnumerateArray().Select(h =>
        {
            var normal = h.GetProperty("normal");
            return new SurfaceHit(Count(h, "face"), h.GetProperty("surface").GetString()!, Point(h.GetProperty("point")),
                Number(h, "u"), Number(h, "v"), normal.ValueKind == JsonValueKind.Null ? null :
                    new Vector3D(normal[0].GetDouble(), normal[1].GetDouble(), normal[2].GetDouble()));
        }).ToArray();
        return new(Enum.Parse<PointLocation>(r.GetProperty("location").GetString()!), Number(r, "distance"), hits);
    }

    private Task<JsonElement> Pair(string op, CadShape first, CadShape second, CancellationToken cancellation) =>
        worker.QueryAsync(new { op, a = first.Spec, b = second.Spec }, cancellation);

    private static CadDistance Distance(JsonElement r) => new(Number(r, "distance"),
        r.GetProperty("closest").EnumerateArray().Select(pair => new ClosestPair(Point(pair[0]), Point(pair[1]))).ToArray());

    private static ShapeInspection Inspect(JsonElement r)
    {
        if (Flag(r, "empty")) return new(true, false, false, 0, 0, 0, 0, 0, 0, null, null, null);
        var bounds = r.GetProperty("bounds");
        var centroid = r.GetProperty("centroid");
        return new(false, Flag(r, "valid"), Flag(r, "closed"), Count(r, "solids"), Count(r, "shells"),
            Count(r, "faces"), Count(r, "edges"), Count(r, "vertices"), Number(r, "area"),
            r.GetProperty("volume").ValueKind == JsonValueKind.Null ? null : Number(r, "volume"),
            centroid.ValueKind == JsonValueKind.Null ? null : Point(centroid), new(Point(bounds), Point(bounds, 3)));
    }

    private static Point3D Point(JsonElement r, int i = 0) => new(r[i].GetDouble(), r[i + 1].GetDouble(), r[i + 2].GetDouble());
    private static int Count(JsonElement r, string name) => r.GetProperty(name).GetInt32();
    private static bool Flag(JsonElement r, string name) => r.GetProperty(name).GetBoolean();
    private static double Number(JsonElement r, string name) => r.GetProperty(name).GetDouble();
}
