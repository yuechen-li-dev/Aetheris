using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Aetheris.FreeCad;

namespace Aetheris.Connectors;

internal sealed record Asset(string Name, string Format, string? Sha256);
internal sealed record Request(string Schema, string Provider, bool Sample, Asset[] Items);

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    internal static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public static async Task<int> Main(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["discover"]:
                    Console.WriteLine(JsonSerializer.Serialize(await Discover(), Json));
                    return 0;
                case ["prepare", var job, _, ..]:
                    Prepare(job, args[2..]);
                    return 0;
                case ["sample", var sample]:
                    Prepare(sample, [], "smt");
                    return 0;
                case ["sample", var target, "smt" or "sat"]:
                    Prepare(target, [], args[2]);
                    return 0;
                case ["qualify", var folder]:
                    return await Qualification.Run(Path.GetFullPath(folder));
                default:
                    Console.Error.WriteLine("Usage: discover | sample NEW_DIR [smt|sat] | prepare NEW_DIR FILE.sat [FILE.smt ...] | qualify JOB_DIR");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    static async Task<object> Discover()
    {
        var hosts = new List<string>();
        var configured = Environment.GetEnvironmentVariable("AETHERIS_FUSION_EXE");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) hosts.Add(configured);
        if (OperatingSystem.IsWindows())
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Autodesk", "webdeploy", "production");
            if (Directory.Exists(root))
                hosts.AddRange(Directory.EnumerateDirectories(root).Select(dir => Path.Combine(dir, "Fusion360.exe")).Where(File.Exists));
        }
        // Look up registration only. Discovery must not launch a CAD session.
        var solidWorks = OperatingSystem.IsWindows()
            && Type.GetTypeFromProgID("SldWorks.Application", throwOnError: false) != null;
        object check;
        try
        {
            using var client = new FreeCadClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            check = new { available = true, version = await client.QueryAsync(new { op = "version" }, timeout.Token) };
        }
        catch (Exception ex) { check = new { available = false, reason = ex.Message }; }
        return new
        {
            schema = "aetheris.connectors/1",
            connectors = new object[] {
                new { id = "aetheris", mode = "in-process", reads = new[]{"step","stp"}, writes = "AP242", lane = "ExactBRep" },
                new { id = "fusion", mode = "interactive-script", reads = new[]{"sat","smt"}, writes = "STEP",
                    detection = hosts.Count == 0 ? "not detected" : "installation only",
                    installations = hosts.Distinct().Select(path => new {path, version=FileVersionInfo.GetVersionInfo(path).ProductVersion}),
                    limitation = "One solid per file. Check the job receipt for actual host capabilities and translation results." },
                new { id = "solidworks", mode = "unimplemented", comRegistered = solidWorks,
                    limitation = "No Parasolid conversion available in this build." }
            },
            freeCad = check
        };
    }

    static void Prepare(string path, string[] files, string? sampleFormat = null)
    {
        var dir = Path.GetFullPath(path);
        if (Path.Exists(dir)) throw new IOException("Choose a new job directory. Existing jobs are never overwritten.");
        if (files.Length > 64) throw new ArgumentException("Prepare at most 64 files per batch.");
        bool sample = sampleFormat != null;
        var items = sampleFormat is { } format ? new Asset[] { new($"plate.{format}", format, null) } :
            files.Select(file =>
            {
                var ext = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
                if (ext is not ("sat" or "smt")) throw new ArgumentException("Fusion exchange accepts .sat and .smt only. Supply STEP directly to Aetheris.");
                if (!File.Exists(file) || new FileInfo(file).Length == 0) throw new IOException($"Missing or empty input: {file}");
                return new Asset(Path.GetFileName(file), ext, Digest(file));
            }).ToArray();
        Directory.CreateDirectory(dir);
        var script = Path.Combine(AppContext.BaseDirectory, "AetherisExchange");
        for (int i = 0; i < files.Length; i++)
        {
            var copy = Path.Combine(dir, $"{i}.{items[i].Format}");
            File.Copy(files[i], copy);
            if (Digest(copy) != items[i].Sha256)
                throw new IOException($"Input changed during preparation: {items[i].Name}. Prepare a fresh job.");
        }
        var request = new Request("aetheris.exchange/1", "fusion", sample, items);
        File.WriteAllText(Path.Combine(dir, "request.json"), JsonSerializer.Serialize(request, Json));
        Console.WriteLine($"Run AetherisExchange in Fusion (script folder: {script}).\nChoose {Path.Combine(dir, "request.json")}\nThen run qualify \"{dir}\".");
    }
}
