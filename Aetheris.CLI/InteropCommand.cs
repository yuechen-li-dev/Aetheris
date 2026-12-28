using System.Globalization;
using System.Text.Json;
using Aetheris.Interop;
using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.CLI;

internal static class InteropCommand
{
    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions options)
    {
        const string usage = """
            Usage: aetheris interop version | inspect A | locate A X Y Z | distance|clearance|section|compare|common|cut|fuse A B [--json]
                   aetheris interop prepare NEW_JOB_DIR NATIVE_FILE... [--json]
            Each query operand is a STEP path or a locked Inventory Part such as review.firmament#Supplier.bearing.
            Coordinates and distances are in mm. Results are JSON. Geometry queries require FreeCAD.
            """;
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            CommandHelp.Write(args.Length == 0 ? stderr : stdout, usage, "Measure geometry independently with Open CASCADE.",
                "aetheris interop clearance plate.step pin.step --json");
            return args.Length == 0 ? 1 : 0;
        }
        if (args[^1] == "--json") args = args[..^1];
        try
        {
            if (args is ["prepare", var directory, _, ..])
            {
                var job = CadExchange.Prepare(directory, args[2..]);
                var next = job.Host == ExchangeHost.Fusion
                    ? "Run AetherisExchange in Fusion and choose the request file."
                    : "Run the SOLIDWORKS connector with the solidworks command and this job directory.";
                stdout.WriteLine(JsonSerializer.Serialize(new { success = true, job, next,
                    afterTranslation = $"aetheris lock <root> --exchange \"{job.Directory}\" --json" }, options));
                return 0;
            }
            if (args is not (["version"] or ["inspect", _] or ["locate", _, _, _, _]
                or ["distance" or "clearance" or "section" or "compare" or "common" or "cut" or "fuse", _, _]))
                throw new ArgumentException(usage);
            var a = args.Length > 1 ? Operand(args[1]) : null;
            var b = args.Length == 3 ? Operand(args[2]) : null;
            var reply = Task.Run(async () =>
            {
                using var session = new OpenCascadeSession();
                var provider = await session.ProviderAsync();
                object result = args[0] switch
                {
                    "version" => provider,
                    "inspect" => await session.InspectAsync(a!),
                    "locate" => await session.LocateAsync(a!, new(Mm(args[2]), Mm(args[3]), Mm(args[4]))),
                    "distance" => await session.DistanceAsync(a!, b!),
                    "clearance" => await session.ClearanceAsync(a!, b!),
                    "section" => await session.SectionAsync(a!, b!),
                    "compare" => await session.CompareBoundariesAsync(a!, b!),
                    _ => await session.MeasureBooleanAsync(Enum.Parse<CadBoolean>(args[0], true), a!, b!)
                };
                return new { success = true, query = args[0], provider, result };
            }).GetAwaiter().GetResult();
            stdout.WriteLine(JsonSerializer.Serialize(reply, options));
            return 0;
        }
        catch (Exception error)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new { success = false, query = args.FirstOrDefault(),
                diagnostics = new[] { new { code = args.FirstOrDefault() == "prepare" ? "interop-prepare-failed" : "interop-query-failed", message = error.Message } } }, options));
            return 1;
        }
    }

    static double Mm(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    static CadShape Operand(string input)
    {
        var split = input.LastIndexOf('#');
        if (split < 0)
        {
            if (!Aetheris.Kernel.Firmament.Assembly.FirmamentProjectSnapshot.IsStepAsset(input))
                throw new ArgumentException("Use a STEP file or lock native CAD first and select root.firmament#Catalog.member.");
            return CadShape.Step(input);
        }
        var root = input[..split];
        var name = input[(split + 1)..];
        var diagnostics = FirmamentDependencies.VerifyFile(root, requireLock: true);
        if (diagnostics.Count > 0) throw new InvalidDataException(string.Join(" | ", diagnostics.Select(d => d.Message)));
        var inspected = FirmamentDependencies.InspectFile(root);
        if (!inspected.IsSuccess) throw new InvalidDataException(string.Join(" | ", inspected.Diagnostics.Select(d => d.Message)));
        var matches = inspected.StepParts.Where(p => p.Name == name).ToArray();
        if (matches.Length != 1) throw new InvalidDataException($"Expected one imported Part named '{name}'. Available: " +
            string.Join(", ", inspected.StepParts.Select(p => p.Name)));
        return CadShape.Step(matches[0].Path, matches[0].Sha256);
    }
}
