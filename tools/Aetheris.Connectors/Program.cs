using System.Diagnostics;
using Aetheris.Interop;
using static Aetheris.Interop.ExchangeFiles;
using System.Text.Json;
using Aetheris.FreeCad;

namespace Aetheris.Connectors;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => Run(args).GetAwaiter().GetResult();

    static async Task<int> Run(string[] args)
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
                case ["sample", var pair, "parasolid", var seed]:
                    Prepare(pair, [], seed: seed);
                    return 0;
                case ["translate-solidworks", var translate]:
                    SolidWorks.Translate(Path.GetFullPath(translate));
                    return 0;
                case ["solidworks", var input]:
                    var jobPath = Path.GetFullPath(input);
                    SolidWorks.Translate(jobPath);
                    return await Qualify(jobPath);
                case ["qualify", var folder]:
                    return await Qualify(Path.GetFullPath(folder));
                default:
                    Console.Error.WriteLine("Usage: discover | sample NEW_DIR [smt|sat|parasolid FILE.step] | prepare NEW_DIR FILE... | translate-solidworks JOB_DIR | solidworks JOB_DIR | qualify JOB_DIR");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(Environment.GetEnvironmentVariable("AETHERIS_CONNECTOR_TRACE") == "1" ? ex.ToString() : ex.Message);
            return 1;
        }
    }

    static async Task<int> Qualify(string path)
    {
        if (CadExchange.IsAssemblyJob(path))
        {
            var assembly = await CadExchange.VerifyAssemblyAsync(path, true);
            Console.WriteLine(assembly.ReportPath);
            return 0;
        }
        var job = await CadExchange.QualifyAsync(path);
        foreach (var item in job.Items)
            if (item.Part is { } part) Console.WriteLine($"PASS {item.Name} -> {part.Path}");
            else Console.Error.WriteLine($"FAIL {item.Name}: {item.Error}");
        Console.WriteLine(job.ReportPath);
        return job.Items.All(i => i.Part != null) ? 0 : 1;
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
        var solidWorks = SolidWorks.Discover();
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
                new { ExchangeProfile.Fusion.Id, ExchangeProfile.Fusion.Mode, reads = ExchangeProfile.Fusion.Formats, writes = "STEP",
                    detection = hosts.Count == 0 ? "not detected" : "installation only",
                    installations = hosts.Distinct().Select(path => new {path, version=FileVersionInfo.GetVersionInfo(path).ProductVersion}),
                    limitation = "One solid per file. Check the job receipt for actual host capabilities and translation results." },
                solidWorks
            },
            freeCad = check
        };
    }

    static void Prepare(string path, string[] files, string? sampleFormat = null, string? seed = null)
    {
        var job = CadExchange.PrepareJob(path, files, sampleFormat, seed);
        var dir = job.Directory;
        var script = Path.Combine(AppContext.BaseDirectory, "AetherisExchange");
        if (job.Host == ExchangeHost.SolidWorks)
            Console.WriteLine($"Open one SOLIDWORKS session and leave it idle, then run solidworks \"{dir}\" to translate and qualify.");
        else
            Console.WriteLine($"Run AetherisExchange in Fusion (script folder: {script}).\nChoose {Path.Combine(dir, "request.json")}\nThen run qualify \"{dir}\".");
    }
}
