using System.Text.Json;
using System.Text.Json.Serialization;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using static Aetheris.Interop.ExchangeFiles;

namespace Aetheris.Interop;

[JsonConverter(typeof(JsonStringEnumConverter<FamilyValueKind>))]
public enum FamilyValueKind { Length, Angle, Number, Integer, YesNo, Text }

/// <summary>A value shown on a family type. Lengths are millimetres, angles degrees, yes is 1.</summary>
public sealed record FamilyValue(string Name, FamilyValueKind Kind, double Number, string? Text = null);

/// <summary>One part to become one type of a family.</summary>
public sealed record FamilyPart(string Name, string StepText, IReadOnlyList<FamilyValue> Values);

/// <summary>What a host is asked to build: every type with its STEP file.</summary>
public sealed record FamilyOrder(string Family, IReadOnlyList<FamilyOrderType> Types);
public sealed record FamilyOrderType(string Name, string StepPath, IReadOnlyList<FamilyValue> Values);

/// <summary>
/// One type as the host reads it back, in the host's own unit of length. Points are exact, unlike a host's centroid or area, which
/// it may only estimate. Every entry of <see cref="Faces"/> holds points inside or on the edge of one face.
/// </summary>
public sealed record HostSolid(double Volume, double[][] Corners, double[][] EdgePoints, double[][][] Faces);

/// <summary>A CAD program that makes a family from STEP files. The add-in implements this and nothing else.</summary>
public interface IFamilyHost
{
    string Version { get; }
    double MmPerUnit { get; }
    /// <summary>Build the family and save it to a path that does not exist yet.</summary>
    void Write(string path, FamilyOrder order);
    /// <summary>Open the saved file afresh, switch to each type in turn and read the one solid it shows.</summary>
    IReadOnlyDictionary<string, HostSolid> Read(string path, IReadOnlyList<string> types);
}

public sealed record FamilyTypeCheck(string Name, double? WorstGapMm, string? Error);
public sealed record FamilyCheck(string Family, string HostVersion, string Path, string Sha256, string ReportPath, IReadOnlyList<FamilyTypeCheck> Types)
{
    public bool Passed => Types.All(t => t.Error == null);
}

/// <summary>Sends parts to a host as the types of one family, and checks the family it saved against the parts that were sent.</summary>
public static class FamilyExchange
{
    private const string RequestSchema = "aetheris.family/1", ReceiptSchema = "aetheris.family-receipt/1";
    private const double PositionMm = 0.001;
    // A host may tessellate a curved solid to find its volume. Points settle the shape; the volume settles inside from outside.
    private const double VolumeShare = 0.005;
    /// <summary>Revit refuses curves shorter than about 0.0026 ft unless told otherwise.</summary>
    public const double ShortEdgeMm = 0.8;
    private const string Forbidden = "\\:{}[]|;<>?`~";

    private sealed record Type(string Name, string Sha256, IReadOnlyList<FamilyValue> Values);
    private sealed record Request(string Schema, string Provider, string Family, Type[] Types);
    private sealed record ReceiptType(string Name, HostSolid? Solid);
    private sealed record Receipt(string Schema, string RequestSha256, string Version, double MmPerUnit, string? FamilySha256, ReceiptType[] Types, string? Error);

    private static string Input(string dir, int index) => Path.Combine(dir, $"{index}.input.step");
    private static string Output(string dir) => Path.Combine(dir, "family." + ExchangeProfile.Revit.NativeExtension);
    private static string ReceiptPath(string dir) => Path.Combine(dir, ExchangeProfile.Revit.Id + ".json");

    public static PreparedJob Prepare(string directory, string family, IReadOnlyList<FamilyPart> parts)
    {
        if (parts.Count is 0 or > 64) throw new ArgumentException("Send 1 to 64 parts as the types of one family.");
        foreach (var name in parts.Select(p => p.Name).Append(family).Concat(parts.SelectMany(p => p.Values.Select(v => v.Name))))
            if (string.IsNullOrWhiteSpace(name) || name.Any(c => Forbidden.Contains(c) || char.IsControl(c)))
                throw new ArgumentException($"'{name}' cannot be a name in Revit. Leave out {string.Join(" ", Forbidden.ToCharArray())}");
        if (parts.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new ArgumentException($"Two parts are named '{twice.Key}'. Every type of a family needs its own name.");
        foreach (var value in parts.SelectMany(p => p.Values).GroupBy(v => v.Name).Where(g => g.Select(v => v.Kind).Distinct().Count() > 1))
            throw new ArgumentException($"'{value.Key}' is a {value.First().Kind} on one part and a {value.Last().Kind} on another. A family parameter has one kind.");
        var texts = parts.Select(p => Normal(p)).ToArray();
        var dir = Path.GetFullPath(directory);
        if (Path.Exists(dir)) throw new IOException("Choose a new job directory. Existing jobs are never overwritten.");
        Directory.CreateDirectory(dir);
        for (var i = 0; i < parts.Count; i++) File.WriteAllText(Input(dir, i), texts[i]);
        var path = Path.Combine(dir, "request.json");
        Write(path, new Request(RequestSchema, ExchangeProfile.Revit.Id, family, [.. parts.Select((p, i) => new Type(p.Name, Digest(Input(dir, i)), p.Values))]));
        return new(ExchangeHost.Revit, dir, path);

        static string Normal(FamilyPart part)
        {
            var (body, _) = CadExchange.Import(part.StepText, null);
            var step = Step242Exporter.ExportBody(body, new Step242ExportOptions { BrepExportPreflightMode = BrepExportPreflightMode.Enforce });
            return step.IsSuccess ? step.Value : throw new InvalidDataException($"{part.Name}: " + string.Join(" | ", step.Diagnostics.Select(d => d.Message)));
        }
    }

    /// <summary>Edges a host may refuse as too short, as messages that say where they are.</summary>
    public static IReadOnlyList<string> ShortEdges(string name, string stepText)
    {
        var (body, _) = CadExchange.Import(stepText, null);
        var found = body.Bindings.EdgeBindings.Select<EdgeGeometryBinding, (double Length, Point3D Middle)>(b =>
        {
            var curve = body.Geometry.GetCurve(b.CurveGeometryId);
            if (b.TrimInterval is not { } trim) return (double.PositiveInfinity, default);
            var points = Enumerable.Range(0, 33).Select(i => BrepExportPreflight.Evaluate(curve, trim.Start + (trim.End - trim.Start) * i / 32)).ToArray();
            if (points.Any(p => p is null)) return (double.PositiveInfinity, default);
            return (points.Zip(points.Skip(1)).Sum(p => (p.Second!.Value - p.First!.Value).Length), points[16]!.Value);
        }).Where(e => e.Length is > 1e-6 and < ShortEdgeMm).OrderBy(e => e.Length).ToArray();
        if (found.Length == 0) return [];
        var shortest = found[0];
        return [FormattableString.Invariant($"{name} has {found.Length} edge{(found.Length == 1 ? "" : "s")} shorter than {ShortEdgeMm} mm, which Revit may refuse. The shortest is {shortest.Length:0.###} mm, near ({shortest.Middle.X:0.##}, {shortest.Middle.Y:0.##}, {shortest.Middle.Z:0.##}).")];
    }

    /// <summary>Run by the add-in: build the family, open it again and write down what is in it. Check the job afterwards.</summary>
    public static void Translate(string requestPath, IFamilyHost host)
    {
        var (dir, request) = Open(requestPath);
        if (File.Exists(ReceiptPath(dir)) || File.Exists(Output(dir))) throw new IOException("This job has already run. Prepare a new one.");
        for (var i = 0; i < request.Types.Length; i++)
            if (Digest(Input(dir, i)) != request.Types[i].Sha256) throw new InvalidDataException($"{request.Types[i].Name} changed after it was prepared. Prepare a new job.");
        string? hash = null;
        ReceiptType[] read = [];
        try
        {
            host.Write(Output(dir), new(request.Family, [.. request.Types.Select((t, i) => new FamilyOrderType(t.Name, Input(dir, i), t.Values))]));
            hash = Digest(Output(dir));
            var solids = host.Read(Output(dir), [.. request.Types.Select(t => t.Name)]);
            if (Digest(Output(dir)) != hash) throw new InvalidDataException("The family changed while it was being read back.");
            read = [.. request.Types.Select(t => new ReceiptType(t.Name, solids.GetValueOrDefault(t.Name)))];
        }
        catch (Exception error)
        {
            // Leave the reason with the job, so that the check repeats it instead of finding nothing.
            Write(ReceiptPath(dir), new Receipt(ReceiptSchema, Digest(requestPath), host.Version, host.MmPerUnit, hash, read, error.Message));
            throw;
        }
        Write(ReceiptPath(dir), new Receipt(ReceiptSchema, Digest(requestPath), host.Version, host.MmPerUnit, hash, read, null));
    }

    public static bool IsFamilyJob(string directory)
    {
        try { return JsonSerializer.Deserialize<Request>(File.ReadAllBytes(Path.Combine(directory, "request.json")), Json)?.Schema == RequestSchema; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Compare every type of the saved family with the part that was sent for it.</summary>
    public static FamilyCheck Check(string directory)
    {
        var requestPath = Path.Combine(Path.GetFullPath(directory), "request.json");
        var (dir, request) = Open(requestPath);
        if (!File.Exists(ReceiptPath(dir))) throw new InvalidDataException("Revit has not run this job yet. " + ExchangeProfile.Revit.Instructions);
        var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(ReceiptPath(dir)), Json);
        if (receipt is not { Schema: ReceiptSchema, Types: not null } || receipt.RequestSha256 != Digest(requestPath) || string.IsNullOrWhiteSpace(receipt.Version))
            throw new InvalidDataException("The receipt is not for this job. Prepare a new one.");
        if (receipt.Error != null) throw new InvalidDataException($"Revit could not make the family: {receipt.Error}");
        if (receipt.MmPerUnit != ExchangeProfile.Revit.OutboundMmPerUnit) throw new InvalidDataException($"Revit works in feet, {ExchangeProfile.Revit.OutboundMmPerUnit} mm each, but the receipt says {receipt.MmPerUnit} mm.");
        if (!File.Exists(Output(dir)) || Digest(Output(dir)) != receipt.FamilySha256) throw new InvalidDataException("The family changed after Revit saved it. Prepare a new job.");
        var types = request.Types.Select((type, i) =>
        {
            try
            {
                if (Digest(Input(dir, i)) != type.Sha256) throw new InvalidDataException("the staged part changed. Prepare a new job.");
                var solid = receipt.Types.SingleOrDefault(t => t.Name == type.Name)?.Solid ?? throw new InvalidDataException("the family has no such type.");
                return new FamilyTypeCheck(type.Name, Compare(File.ReadAllText(Input(dir, i)), solid, receipt.MmPerUnit), null);
            }
            catch (InvalidDataException error) { return new FamilyTypeCheck(type.Name, null, error.Message); }
        }).ToArray();
        var report = Path.Combine(dir, $"check-{Guid.NewGuid():N}.json");
        Write(report, new { schema = "aetheris.family-check/1", checks = "PointsOfReopenedFamily+Volume", request.Family, hostVersion = receipt.Version,
            receipt.FamilySha256, limits = new { positionMm = PositionMm, volumeShare = VolumeShare, minimumEdgeMm = ShortEdgeMm }, passed = types.All(t => t.Error == null), types });
        return new(request.Family, receipt.Version, Output(dir), receipt.FamilySha256!, report, types);
    }

    /// <summary>The worst distance between the two shapes at the points compared, in mm; throws when they differ.</summary>
    private static double Compare(string stepText, HostSolid solid, double unit)
    {
        var (body, _) = CadExchange.Import(stepText, null);
        if (!BrepBoundaryVolume.TryEvaluate(body, body.Topology.Faces.Select(f => f.Id), out var measured, out var why)) throw new InvalidDataException($"the part could not be measured: {why}");
        var mass = measured.Volume;
        Point3D[] Points(double[][]? list) => [.. (list ?? []).Select(p => p is { Length: 3 } && p.All(double.IsFinite)
            ? new Point3D(p[0] * unit, p[1] * unit, p[2] * unit) : throw new InvalidDataException("the receipt holds a point that is not a point."))];
        var faces = body.Topology.Faces.Select(f => body.GetFaceSurface(f.Id)).OrderBy(f => f.BSplineSurfaceWithKnots is null ? 0 : 1).ToArray();
        var worst = 0d;

        // Each face of the family lies on one of ours, and each of ours has one lying on it.
        var met = new bool[faces.Length];
        foreach (var face in solid.Faces ?? [])
        {
            var points = Points(face);
            if (points.Length < 3) throw new InvalidDataException("a face came back with too few points to compare.");
            // Most of our faces are nowhere near this one; leave each as soon as it is farther off than the best so far.
            var best = double.PositiveInfinity;
            var gaps = faces.Select(surface =>
            {
                var far = 0d;
                foreach (var p in points) { far = double.Max(far, Distance(surface, p)); if (far > PositionMm && far >= best) break; }
                best = double.Min(best, far);
                return far;
            }).ToArray();
            if (gaps.Min() is var gap && gap > PositionMm) throw new InvalidDataException(FormattableString.Invariant($"a face near {Say(points[0])} is {gap:0.####} mm away from the part."));
            worst = double.Max(worst, gap);
            for (var i = 0; i < faces.Length; i++) met[i] |= gaps[i] <= PositionMm;
        }
        if (Array.IndexOf(met, false) is >= 0 and var missing)
            throw new InvalidDataException($"a {faces[missing].Kind.ToString().ToLowerInvariant()} face of the part is missing.");

        foreach (var point in Points(solid.EdgePoints))
        {
            var gap = double.PositiveInfinity;
            foreach (var surface in faces) if ((gap = double.Min(gap, Distance(surface, point))) <= PositionMm) break;
            if (gap > PositionMm) throw new InvalidDataException(FormattableString.Invariant($"an edge near {Say(point)} is {gap:0.####} mm away from the part."));
            worst = double.Max(worst, gap);
        }

        // Corners must be there exactly. The end of a seam is not a corner: every program puts its seams where it likes.
        var corners = Points(solid.Corners);
        foreach (var corner in Corners(body))
        {
            var gap = corners.Length == 0 ? double.PositiveInfinity : corners.Min(p => (p - corner).Length);
            if (gap > PositionMm) throw new InvalidDataException(FormattableString.Invariant($"the corner at {Say(corner)} is missing or moved{(double.IsFinite(gap) ? $" by {gap:0.####} mm" : "")}."));
            worst = double.Max(worst, gap);
        }
        var volume = solid.Volume * unit * unit * unit;
        if (!(double.Abs(volume - mass) <= VolumeShare * mass)) throw new InvalidDataException(FormattableString.Invariant($"its volume is {volume:0.###} mm³ and should be {mass:0.###} mm³."));
        return worst;
    }

    private static string Say(Point3D p) => FormattableString.Invariant($"({p.X:0.###}, {p.Y:0.###}, {p.Z:0.###})");

    private static double Distance(SurfaceGeometry surface, Point3D point)
    {
        if (surface.BSplineSurfaceWithKnots is { } spline) return BrepPcurveRecovery.ProjectSplinePoint(spline, point, null, 1e-7).Residual;
        var gap = BrepExportPreflight.SurfaceDeviation(surface, point, out var supported);
        return supported ? gap : throw new InvalidDataException($"a {surface.Kind} face cannot be compared yet.");
    }

    private static IEnumerable<Point3D> Corners(BrepBody body)
    {
        var faces = new Dictionary<Aetheris.Kernel.Core.Topology.VertexId, HashSet<int>>();
        foreach (var face in body.Topology.Faces)
            foreach (var edge in face.LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).Select(c => body.Topology.GetEdge(body.Topology.GetCoedge(c).EdgeId)))
                foreach (var vertex in new[] { edge.StartVertexId, edge.EndVertexId })
                    (faces.TryGetValue(vertex, out var set) ? set : faces[vertex] = []).Add(face.Id.Value);
        foreach (var (vertex, around) in faces)
            if (around.Count > 2 && body.TryGetVertexPoint(vertex, out var point)) yield return point;
    }

    private static (string Directory, Request Request) Open(string requestPath)
    {
        var path = Path.GetFullPath(requestPath);
        var request = JsonSerializer.Deserialize<Request>(File.ReadAllBytes(path), Json);
        if (request is not { Schema: RequestSchema, Provider: "revit", Types.Length: >= 1 and <= 64 } || Path.GetFileName(path) != "request.json")
            throw new InvalidDataException("Choose the request.json of an Aetheris family job.");
        return (Path.GetDirectoryName(path)!, request);
    }

    private static void Write(string path, object value)
    {
        using var stream = File.Open(path, FileMode.CreateNew);
        JsonSerializer.Serialize(stream, value, Json);
    }
}
