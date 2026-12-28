using System.Text.Json;
using System.Security.Cryptography;

using static Aetheris.Interop.ExchangeFiles;

namespace Aetheris.Interop;

internal sealed record Asset(string Name, string Format, string? Sha256);
internal sealed record Request(string Schema, string Provider, bool Sample, Asset[] Items, string? SeedSha256 = null,
    string Direction = "in")
{
    public static Request Read(string path)
    {
        var request = JsonSerializer.Deserialize<Request>(File.ReadAllBytes(path), ExchangeFiles.Json);
        if (request is { Schema: "aetheris.exchange/2", Sample: false, SeedSha256: null, Items: [{ Sha256.Length: 64 } item] }
            && ExchangeProfile.All.Any(p => p.Id == request.Provider)
            && (request.Direction == "out" && item.Format == "ap242"
                || request.Direction == "document" && request.Provider == "solidworks" && item.Format == "ap214"))
            return request;
        if (request is not { Schema: "aetheris.exchange/1", Direction: "in", Items.Length: >= 1 and <= 64 }
            || ExchangeProfile.All.SingleOrDefault(p => p.Id == request.Provider) is not { } profile
            || request.Items.Any(a => a == null || !profile.Formats.Contains(a.Format) || (!request.Sample && a.Sha256?.Length != 64))
            || (profile.SeededSample && request.Sample
                && (request.SeedSha256?.Length != 64 || !request.Items.Select(a => a.Format).SequenceEqual(profile.Formats))))
            throw new InvalidDataException("Invalid exchange request or mixed providers. Prepare a new job.");
        return request;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public ExchangeProfile Profile => ExchangeProfile.All.Single(p => p.Id == Provider);
    internal string Input(int index) => Direction == "out" ? "0.input.step" :
        Direction == "document" ? "0.step" : $"{index}.{Items[index].Format}";
    internal string ReceiptSchema => $"aetheris.{Provider}/" + (Direction == "in" ? "1" : "2");
}

internal static class ExchangeFiles
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    internal static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}

public enum ExchangeHost { Fusion, SolidWorks, Revit }
public sealed record ExchangeProfile(ExchangeHost Host, string Id, string Name, string Mode,
    IReadOnlyList<string> Formats, double? ApiMmPerUnit, bool SeededSample, string Instructions)
{
    public static ExchangeProfile Fusion { get; } = new(ExchangeHost.Fusion, "fusion", "Fusion", "interactive-script",
        Array.AsReadOnly(["sat", "smt"]), null, false, "Run AetherisExchange in Fusion and choose the request file.")
        { NativeExtension = "f3d", OutboundMmPerUnit = 10 };
    public static ExchangeProfile SolidWorks { get; } = new(ExchangeHost.SolidWorks, "solidworks", "SOLIDWORKS", "running-session",
        Array.AsReadOnly(["x_t", "x_b"]), 1000, true, "Run the SOLIDWORKS connector with translate-solidworks and this job directory.")
        { NativeExtension = "SLDPRT", OutboundMmPerUnit = 1000 };
    /// <summary>Receives families only. It returns points of the parts it reopened, not STEP: see <see cref="FamilyExchange"/>.</summary>
    public static ExchangeProfile Revit { get; } = new(ExchangeHost.Revit, "revit", "Revit", "add-in",
        Array.AsReadOnly(Array.Empty<string>()), null, false, "In Revit run Add-Ins > External Tools > Aetheris family and choose the request file.")
        { NativeExtension = "rfa", OutboundMmPerUnit = 304.8 };
    public static IReadOnlyList<ExchangeProfile> All { get; } = Array.AsReadOnly([Fusion, SolidWorks, Revit]);
    // Match the file name written by the host for replay on case-sensitive systems.
    public string NativeExtension { get; private init; } = "";
    public double OutboundMmPerUnit { get; private init; }
}
public sealed record PreparedJob(ExchangeHost Host, string Directory, string RequestPath)
{
    public string? NativeAssembly { get; init; }
}

public static partial class CadExchange
{
    /// <summary>Stage copies of 1–64 inputs for one translator. Never launches a CAD application.</summary>
    public static PreparedJob Prepare(string directory, params string[] files)
    {
        if (files.Length == 0) throw new ArgumentException("Supply at least one native CAD file.", nameof(files));
        return PrepareJob(directory, files, null, null);
    }

    internal static PreparedJob PrepareJob(string path, string[] files, string? sampleFormat, string? seed)
    {
        var dir = Path.GetFullPath(path);
        if (Path.Exists(dir)) throw new IOException("Choose a new job directory. Existing jobs are never overwritten.");
        if (files.Length > 64) throw new ArgumentException("Prepare at most 64 files per batch.");
        if (seed != null && (Path.GetExtension(seed).ToLowerInvariant() is not (".step" or ".stp")
            || !File.Exists(seed) || new FileInfo(seed).Length == 0))
            throw new ArgumentException("Supply a nonempty, single-solid STEP as the Parasolid sample.");
        Asset[] items = seed != null ? [new("part.x_t", "x_t", null), new("part.x_b", "x_b", null)] :
            sampleFormat is { } format ? [new($"plate.{format}", format, null)] :
            files.Select(file =>
            {
                var ext = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
                if (!ExchangeProfile.All.Any(p => p.Formats.Contains(ext)))
                    throw new ArgumentException("Fusion exchange accepts .sat and .smt only. Use .x_t or .x_b for SOLIDWORKS. Supply STEP directly to Aetheris.");
                if (!File.Exists(file) || new FileInfo(file).Length == 0) throw new IOException($"Missing or empty input: {file}");
                return new Asset(Path.GetFileName(file), ext, Digest(file));
            }).ToArray();
        var providers = items.Select(a => ExchangeProfile.All.Single(p => p.Formats.Contains(a.Format))).Distinct().ToArray();
        if (providers.Length != 1) throw new ArgumentException("Prepare Fusion and SOLIDWORKS files in separate jobs.");
        var request = new Request("aetheris.exchange/1", providers.Single().Id, sampleFormat != null || seed != null,
            items, seed == null ? null : Digest(seed));
        Directory.CreateDirectory(dir);
        if (seed != null) File.Copy(seed, Path.Combine(dir, "seed.step"));
        for (int i = 0; i < files.Length; i++)
        {
            var copy = Path.Combine(dir, $"{i}.{items[i].Format}");
            File.Copy(files[i], copy);
            if (Digest(copy) != items[i].Sha256)
                throw new IOException($"Input changed during preparation: {items[i].Name}. Prepare a fresh job.");
        }

        File.WriteAllText(Path.Combine(dir, "request.json"), JsonSerializer.Serialize(request, Json));
        return new(request.Profile.Host,
            dir, Path.Combine(dir, "request.json"));
    }
}
