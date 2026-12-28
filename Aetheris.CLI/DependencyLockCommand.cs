using System.Text;
using Aetheris.Interop;
using System.Text.Json;
using Aetheris.Kernel.Firmament.Modules;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.CLI;

internal static class DependencyLockCommand
{
    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions options)
    {
        const string usage = "Usage: aetheris lock <root.firmament|root.firmasm> [--update] [--exchange <translated-job-dir>]... [--json]";
        if (args.Length == 0 || args[0] is "--help" or "-h")
        { CommandHelp.Write(args.Length == 0 ? stderr : stdout, usage, "Lock local dependencies. Use --update to refresh changed pins and --exchange to qualify a translated Fusion or SOLIDWORKS job with FreeCAD.", "aetheris lock assembly.firmasm --update --json"); return args.Length == 0 ? 1 : 0; }
        var json = args.Contains("--json");
        var jobs = new List<string>();
        for (var i = 1; i < args.Length; ++i)
        {
            if (args[i] is "--update" or "--json") continue;
            if (args[i] == "--exchange" && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                jobs.Add(args[++i]);
            else { stderr.WriteLine(usage); return 1; }
        }
        if (Directory.Exists(args[0]))
        {
            // A lock belongs to one root document, so a folder is ambiguous.
            var roots = Directory.EnumerateFiles(args[0]).Where(f => f.EndsWith(".firmament", StringComparison.Ordinal) || f.EndsWith(".firmasm", StringComparison.Ordinal))
                .Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
            stderr.WriteLine($"aetheris lock takes the root document, not a folder: '{args[0]}'.");
            stderr.WriteLine(roots.Length == 0 ? "No .firmament or .firmasm files are in that folder."
                : "Lock the document you build, for example: aetheris lock " + Quote(Path.Combine(args[0], roots[0]!)) + " --update. Candidates: " + string.Join(", ", roots) + ".");
            return 1;
        }
        // Let the CLI's shared source-file diagnostic handle a missing root before launching a worker.
        if (!File.Exists(args[0])) throw new FileNotFoundException("Missing root document.", args[0]);
        var assets = new List<FirmamentCadAsset>();
        FirmamentDependencyInspection inspected;
        try
        {
            foreach (var job in jobs)
            {
                var result = Task.Run(() => CadExchange.QualifyAsync(job)).GetAwaiter().GetResult();
                foreach (var item in result.Items)
                {
                    if (item.Part is not { } part) throw new InvalidDataException($"{item.Name}: {item.Error}");
                    if (part.Format is "ap242" or "ap214") throw new InvalidDataException("Use a native inbound job for Inventory. Open document captures and outbound checks separately.");
                    assets.Add(new(part.Format, part.SourceSha256, new(result.Provider, result.HostVersion,
                        result.OcctVersion, part.MmPerUnit, part.MaxSampleGapMm, part.Ap242Sha256), File.ReadAllText(part.Path)));
                }
            }
            inspected = FirmamentDependencies.InspectFile(args[0], args.Contains("--update"), assets);
            if (inspected.IsSuccess && jobs.Count > 0)
            {
                var used = inspected.Manifest!.Dependencies.Where(d => d.Native != null).ToArray();
                var matched = assets.Where(a => used.Any(d => d.Format == a.Format && d.Sha256 == a.Sha256)).ToArray();
                if (matched.Length == 0) throw new InvalidDataException("No connector input matches a native dependency by format and SHA-256.");
                foreach (var asset in matched.DistinctBy(a => a.Receipt.FileName))
                    Publish(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, asset);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException
            or ArgumentException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            inspected = new(null, [], [new("firmament-lock-resolution-failed", ex.Message)]);
        }
        if (!inspected.IsSuccess)
        {
            var diagnostics = Present(inspected.Diagnostics, args[0]);
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new { success = false, diagnostics }, options));
            else Write(diagnostics, stderr);
            return 1;
        }
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, FirmamentDependencyLock.FileName);
        // Inspect the complete graph before replacing the receipt; compilation never writes here.
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, inspected.Manifest!.ToToml(), new UTF8Encoding(false)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        if (json) stdout.WriteLine(JsonSerializer.Serialize(new { success = true, path, dependencies = inspected.Manifest!.Dependencies, parts = inspected.StepParts }, options));
        else stdout.WriteLine("Locked dependencies: " + path);
        return 0;
    }

    private static void Publish(string directory, FirmamentCadAsset asset)
    {
        var path = Path.Combine(directory, asset.Receipt.FileName);
        if (File.Exists(path))
        {
            using var stream = File.OpenRead(path);
            if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)) != asset.Receipt.Ap242Sha256)
                throw new InvalidDataException($"Modified AP242 file '{path}'. Restore or move it before resolving.");
            return;
        }
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, asset.Ap242, new UTF8Encoding(false)); File.Move(temporary, path); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static bool Verify(string source, bool required, bool json, TextWriter stdout, TextWriter stderr, JsonSerializerOptions options, string command)
    {
        var diagnostics = Present(FirmamentDependencies.VerifyFile(source, required), source);
        if (diagnostics.Count == 0) return true;
        if (json) stdout.WriteLine(command == "validate"
            ? JsonSerializer.Serialize(new { command, success = false, status = "invalid", diagnostics,
                firmamentV2Validation = new { status = "invalid", validationLevel = "Rejected", diagnostics } }, options)
            : JsonSerializer.Serialize(new { command, success = false, status = "invalid", diagnostics }, options));
        else Write(diagnostics, stderr);
        return false;
    }

    internal static IReadOnlyList<FirmamentV2ValidationDiagnostic> Present(IEnumerable<AssemblyDiagnostic> diagnostics, string source) => diagnostics.Select(d =>
    {
        var file = d.SourceSpan?.Source ?? source;
        var span = d.SourceSpan is {} s ? new FirmamentV2SourceSpan(s.Start,s.Length) : null;
        int? line = null, column = null;
        if (span is not null && File.Exists(file))
        {
            var prefix = File.ReadAllText(file); prefix = prefix[..Math.Min(span.Start,prefix.Length)];
            line = 1 + prefix.Count(c => c == '\n'); column = prefix.Length - prefix.LastIndexOf('\n');
        }
        var message = d.Message;
        if (d.Code is "firmament-lock-update-required" or "firmament-lock-dependency-mismatch")
            message += $" After review, run aetheris lock {Quote(source)} --update.";
        else if (d.Code == "firmament-lock-required")
            message += $". Create it with aetheris lock {Quote(source)}.";
        else if (d.Code == "firmament-lock-root-mismatch")
            message += " Build that root, or give this root a folder of its own.";
        return new FirmamentV2ValidationDiagnostic(d.Code,d.Severity.ToString().ToLowerInvariant(),message)
        { SourceFile = file, SourceSpan = span, Line = line, Column = column, Stage = "Dependency binding", IsOriginalSource = true, LocationNote = d.LocationNote };
    }).ToArray();

    static string Quote(string path) => path.Any(char.IsWhiteSpace) ? $"\"{path}\"" : path;

    static void Write(IEnumerable<FirmamentV2ValidationDiagnostic> diagnostics, TextWriter writer)
    {
        foreach (var d in diagnostics) writer.WriteLine($"{d.SourceFile}:{d.Line?.ToString() ?? "?"}:{d.Column?.ToString() ?? "?"}: {d.Severity} {d.Code}: {d.Message}");
    }
}
