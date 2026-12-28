using System.Security.Cryptography;
using System.Text.Json;
using Aetheris.Interop;
using Aetheris.Kernel.Firmament;

namespace Aetheris.CLI;

internal static class ExchangeCommand
{
    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions options)
    {
        const string usage = """
            Usage: aetheris exchange prepare NEW_JOB_DIR NATIVE_FILE... [--json]
                   aetheris exchange out solidworks|fusion NEW_JOB_DIR PART.firmament|PART.step|ASSEMBLY.firmasm [--json]
                   aetheris exchange receive-solidworks NEW_JOB_DIR PART.step CAPTURE.json [--json]
                   aetheris exchange convert JOB_DIR [--json]
                   aetheris exchange qualify JOB_DIR [--json]
            Convert checks host measurements and the AP242 round trip. Qualify also requires FreeCAD.
            """;
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            CommandHelp.Write(args.Length == 0 ? stderr : stdout, usage, "Exchange native parts with a licensed CAD host.",
                "aetheris exchange prepare new-job plate.x_t --json");
            return args.Length == 0 ? 1 : 0;
        }
        if (args[0] == "prepare") return InteropCommand.Run(args, stdout, stderr, options);
        if (args[^1] == "--json") args = args[..^1];
        try
        {
            if (args is ["out", var provider, var destination, var input])
            {
                var profile = ExchangeProfile.All.SingleOrDefault(p => p.Id == provider)
                    ?? throw new ArgumentException("Choose solidworks or fusion.");
                var (text, assembly) = ReadInput(input);
                var job = assembly ? CadExchange.PrepareAssembly(destination, profile.Host, text)
                    : CadExchange.PrepareOutbound(destination, profile.Host, input, text);
                return Write(true, new { job.Directory, job.RequestPath, provider,
                    next = profile.Instructions, expected = assembly ? job.NativeAssembly : "0." + profile.NativeExtension,
                    afterTranslation = $"aetheris exchange qualify \"{job.Directory}\" --json" });
            }
            if (args is ["convert" or "qualify", var folder] && CadExchange.IsAssemblyJob(folder))
                return Write(true, CadExchange.VerifyAssemblyAsync(folder, args[0] == "qualify").GetAwaiter().GetResult());
            if (args is ["qualify", var dir])
            {
                var job = Task.Run(() => CadExchange.QualifyAsync(dir)).GetAwaiter().GetResult();
                return Write(job.Items.All(i => i.Part != null), job);
            }
            var path = args switch
            {
                ["convert", var directory] => directory,
                ["receive-solidworks", var directory, var step, var capture] =>
                    CadExchange.ReceiveSolidWorks(directory, step, capture).Directory,
                _ => throw new ArgumentException(usage)
            };
            var conversion = Task.Run(() => CadExchange.ConvertAsync(path)).GetAwaiter().GetResult();
            var parts = conversion.Items.Select(Publish).ToArray();
            return Write(parts.All(p => p.Error == null), new { conversion.Provider, conversion.HostVersion,
                conversion.ReportPath, checks = "HostMeasurements+AP242RoundTrip", items = parts });
        }
        catch (Exception error)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new { success = false, diagnostics = new[] {
                new { code = "exchange-failed", message = error.Message } } }, options));
            return 1;
        }

        int Write(bool success, object job)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new { success, job }, options));
            return success ? 0 : 1;
        }
    }

    private static (string Step, bool Assembly) ReadInput(string input)
    {
        var extension = Path.GetExtension(input).ToLowerInvariant();
        if (extension is ".step" or ".stp") return (File.ReadAllText(input), false);
        if (extension is not (".firmament" or ".firmasm")) throw new ArgumentException("Supply a .firmasm assembly or a .firmament, .step or .stp part.");
        var scratch = Directory.CreateTempSubdirectory("aetheris-out-");
        try
        {
            var path = Path.Combine(scratch.FullName, "part.step");
            using var log = new StringWriter();
            using var errors = new StringWriter();
            if (CliRunner.Run(["build", Path.GetFullPath(input), "--output", path, "--json"], log, errors) != 0)
                throw new InvalidDataException(log.ToString() + errors);
            using var build = JsonDocument.Parse(log.ToString());
            return (File.ReadAllText(path), build.RootElement.TryGetProperty("occurrenceCount", out _));
        }
        finally { scratch.Delete(true); }
    }

    private sealed record Publication(string Name, ConvertedPart? Part, string? Source, object? Features, string? Error);

    private static Publication Publish(ConversionItem item)
    {
        if (item.Part is not { } part) return new(item.Name, null, null, null, item.Error);
        try
        {
            var bytes = File.ReadAllBytes(part.Path);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != part.Ap242Sha256)
                throw new InvalidDataException("AP242 changed before publication. Convert again.");
            var check = FirmamentImportedFeatures.Inspect(System.Text.Encoding.UTF8.GetString(bytes));
            if (!check.IsSuccess) throw new InvalidDataException(string.Join(" | ", check.Diagnostics.Select(d => d.Message)));
            var inspection = check.Value;
            var source = Path.ChangeExtension(part.Path, ".firmament");
            var text = $$"""
                Model Imported {
                    units: mm
                    InlineStep part { path: "{{Path.GetFileName(part.Path)}}" textSha256: "{{inspection.SourceHash}}" }
                }
                """;
            var features = new
            {
                admission = "InspectionOnly",
                holes = inspection.Discovery,
                blends = inspection.RecognizeBlends().Where(r => r.Blend != null).Select(r =>
                    new { face = r.Face.Value, kind = r.Blend!.Hypothesis.Section.ToString(),
                        sizeMm = r.Blend.Size, secondSizeMm = r.Blend.SecondSize, residualMm = r.Blend.Residual }).ToArray()
            };
            using var file = new FileStream(source, FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(file);
            writer.WriteLine(text);
            return new(item.Name, part, source, features, null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new(item.Name, part, null, null, error.Message);
        }
    }
}
