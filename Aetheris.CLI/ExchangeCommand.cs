using System.Security.Cryptography;
using System.Text.Json;
using Aetheris.Interop;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.CLI;

internal static class ExchangeCommand
{
    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions options)
    {
        const string usage = """
            Usage: aetheris exchange prepare NEW_JOB_DIR NATIVE_FILE... [--json]
                   aetheris exchange out solidworks|fusion NEW_JOB_DIR PART.firmament|PART.step|ASSEMBLY.firmasm [--mates] [--json]
                   aetheris exchange out solidworks|fusion NEW_JOB_DIR ASSEMBLY.firmasm --planetary CARRIER [--json]
                   aetheris exchange out revit NEW_JOB_DIR PART.firmament|PART.step... [--json]
                   aetheris exchange receive-solidworks NEW_JOB_DIR PART.step CAPTURE.json [--json]
                   aetheris exchange convert JOB_DIR [--json]
                   aetheris exchange qualify JOB_DIR [--json]
            Revit receives one family. Every part becomes one of its types, also when one file names several parts of a Template.
            --mates transfers fixed, revolute and prismatic joints between top-level parts.
            --planetary grounds the ring and drives the sun. Specify the carrier part path relative to the root.
            Convert checks part round trips or reopened assembly poses. Qualify adds FreeCAD measurements.
            """;
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            CommandHelp.Write(args.Length == 0 ? stderr : stdout, usage, "Exchange parts and assemblies with a licensed CAD host.",
                "aetheris exchange prepare new-job plate.x_t --json");
            return args.Length == 0 ? 1 : 0;
        }
        if (args[0] == "prepare") return InteropCommand.Run(args, stdout, stderr, options);
        if (args[^1] == "--json") args = args[..^1];
        try
        {
            if (args is ["out", "revit", var family, _, ..]) return SendFamily(family, args[3..]);
            if (args is ["convert" or "qualify", var saved] && FamilyExchange.IsFamilyJob(saved))
            {
                var check = FamilyExchange.Check(saved);
                return Write(check.Passed, check);
            }
            var carrier = args is ["out", _, _, _, "--planetary", var part] ? part : null;
            bool mates = args is ["out", _, _, _, "--mates"];
            if (carrier != null) args = args[..^2];
            else if (mates) args = args[..^1];
            if (args is ["out", var provider, var destination, var input])
            {
                var profile = ExchangeProfile.All.SingleOrDefault(p => p.Id == provider)
                    ?? throw new ArgumentException("Choose solidworks, fusion or revit.");
                var job = mates || carrier != null ? PrepareMechanism(destination, profile.Host, input, carrier) : PrepareStatic(destination, profile.Host, input);
                return Write(true, new { job.Directory, job.RequestPath, provider,
                    next = profile.Instructions, expected = job.NativeAssembly ?? "0." + profile.NativeExtension,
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

        int SendFamily(string directory, string[] inputs)
        {
            var parts = inputs.SelectMany(FamilyParts).ToArray();
            // One Template names the family. Loose parts have only the first one's name to offer.
            var template = parts.Select(p => p.Template).Distinct().ToArray() is [{ Length: > 0 } only] ? only : parts[0].Part.Name;
            var job = FamilyExchange.Prepare(directory, template, [.. parts.Select(p => p.Part)]);
            return Write(true, new { job.Directory, job.RequestPath, provider = "revit", family = template, types = parts.Select(p => p.Part.Name),
                warnings = parts.SelectMany(p => FamilyExchange.ShortEdges(p.Part.Name, p.Part.StepText)),
                next = ExchangeProfile.Revit.Instructions, expected = "family." + ExchangeProfile.Revit.NativeExtension,
                afterTranslation = $"aetheris exchange convert \"{job.Directory}\" --json" });
        }

        int Write(bool success, object job)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new { success, job }, options));
            return success ? 0 : 1;
        }
    }

    private static PreparedJob PrepareStatic(string dir, ExchangeHost host, string input)
    {
        var (text, assembly) = ReadInput(input);
        return assembly ? CadExchange.PrepareAssembly(dir, host, text)
            : CadExchange.PrepareOutbound(dir, host, input, text);
    }

    private static PreparedJob PrepareMechanism(string dir, ExchangeHost host, string input, string? carrier)
    {
        // Keep the solved placement, joint frames and verification poses from one compilation.
        var path = Path.GetFullPath(input);
        var result = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".firmasm" => new FirmamentAssemblyDocumentCompiler().CompileFile(path).Compilation,
            ".firmament" => new AssemblyM1Pipeline().CompileFile(path),
            _ => throw new ArgumentException("Native mates require a Firmament assembly. STEP supplies a pose only.")
        };
        if (!result.IsSuccess || result.Ir is not { } ir)
            throw new InvalidDataException(string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        if (carrier != null || ir.Planetary != null)
        {
            carrier ??= string.Join(".", ir.Instances.Single(i => i.StableId == ir.Planetary!.Carrier).Path.Segments.Skip(1));
            var plan = PlanetaryExchange.Plan(ir, carrier);
            var step = AssemblyIrAp242Exporter.Export(result);
            if (!step.IsSuccess) throw new InvalidDataException(string.Join(" | ", step.Diagnostics.Select(d => d.Message)));
            return CadExchange.PrepareAssembly(dir, host, step.Value, plan);
        }
        var instances = ir.Instances.ToDictionary(x => x.StableId);
        var root = ir.RootInstanceStableId;
        if (ir.Mates.Any(m => m.GearResult != null))
            throw new InvalidDataException("For a fixed-ring stage use --planetary CARRIER. Omit --mates to transfer the assembled pose.");
        if (ir.Closures.Any(c => c.Kind != "SliderCrank") || ir.Springs.Count != 0 || ir.Instances.Any(x => x.StableId != root &&
                (x.ParentStableId != root || x.Kind != AssemblyInstanceKind.Part)))
            throw new InvalidDataException("Native mates require top-level parts without springs. Only SliderCrank closures are supported. Omit --mates for a static assembly.");
        string Name(string id) => instances[id].Path.Segments.Last();
        var joints = new List<ExchangeJoint>();
        var derived = ir.Closures.SelectMany(c => c.DerivedJoints).ToHashSet();
        var basis = Transform3D.FromRowMajor(instances[root].ResolvedTransform!.Matrix).Inverse();
        foreach (var joint in (ir.Joints ?? []).Concat(ir.FrameDependencies))
        {
            if (joint.ParentOccurrenceId == root && joint.Family == MechanicalInterfaceFamily.Fixed) continue;
            if (joint.ParentOccurrenceId == root || joint.Family is not (MechanicalInterfaceFamily.Fixed or
                    MechanicalInterfaceFamily.Revolute or MechanicalInterfaceFamily.Prismatic))
                throw new InvalidDataException($"{joint.Name}: use a physical base part and a Fixed, Revolute or Prismatic interface.");
            var frame = Transform3D.FromRowMajor(joint.ParentLocalFrame.Matrix)
                * Transform3D.FromRowMajor(instances[joint.ParentOccurrenceId].ResolvedTransform!.Matrix) * basis;
            double step = derived.Contains(joint.Name) ? 0 : joint.Family switch
            {
                MechanicalInterfaceFamily.Revolute => 15,
                MechanicalInterfaceFamily.Prismatic => 2,
                _ => 0
            };
            Dictionary<string,double[]>? expected = null;
            if (step != 0)
            {
                var moved = AssemblyKinematics.Evaluate(ir, new Dictionary<string,double> { [joint.Name] = joint.DefaultState + step });
                if (!moved.IsSuccess) throw new InvalidDataException(string.Join(" | ", moved.Diagnostics.Select(d => d.Message)));
                expected = moved.Instances.Where(x => x.StableId != root).ToDictionary(x => Name(x.StableId),
                    x => (Transform3D.FromRowMajor(x.ResolvedTransform!.Matrix) * basis).ToRowMajor());
            }
            joints.Add(new(joint.Name, joint.Family.ToString(), Name(joint.ParentOccurrenceId), Name(joint.ChildOccurrenceId),
                frame.ToRowMajor(), step, expected));
        }
        foreach (var closure in ir.Closures)
        {
            // The wrist joins the rod to the sliding part along the crank axis.
            // Only the crank is commanded. The native solver must close the loop.
            var frame = joints.Single(j => j.Name == closure.CrankJoint).Frame.ToArray();
            var slider = joints.Single(j => j.Name == closure.SliderJoint);
            var wrist = closure.WristLocal;
            var origin = (Transform3D.FromRowMajor(instances[closure.WristOccurrenceId].ResolvedTransform!.Matrix) * basis)
                .Apply(new Point3D(wrist[0], wrist[1], wrist[2]));
            (frame[12], frame[13], frame[14]) = (origin.X, origin.Y, origin.Z);
            joints.Add(new(closure.Name, "Wrist", Name(closure.WristOccurrenceId), slider.Child, frame, 0, null));
        }
        if (joints.Count == 0) throw new InvalidDataException("No part-to-part joints. Add an interface or omit --mates.");
        var export = AssemblyIrAp242Exporter.Export(result);
        if (!export.IsSuccess) throw new InvalidDataException(string.Join(" | ", export.Diagnostics.Select(d => d.Message)));
        return CadExchange.PrepareAssembly(dir, host, export.Value, joints.ToArray());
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

    private static IEnumerable<(string Template, FamilyPart Part)> FamilyParts(string input)
    {
        if (Path.GetExtension(input).ToLowerInvariant() == ".firmament" && PartFamily.Read(File.ReadAllText(input)) is { Count: > 0 } members)
            return members.Select(m => (m.Template, new FamilyPart(m.Name, BuildPart(m.Source, Path.GetDirectoryName(Path.GetFullPath(input))!, m.Name), [.. m.Values.Select(Shown)])));
        return [("", new FamilyPart(Path.GetFileNameWithoutExtension(input), OnePart(input), []))];

        static string OnePart(string input) => ReadInput(input) is (var step, false) ? step
            : throw new ArgumentException($"{Path.GetFileName(input)} is an assembly. A family type is one part.");
        static string BuildPart(string source, string directory, string name)
        {
            var built = FirmamentBuildAndExport.CompileSource(source, directory);
            return built.IsSuccess ? built.Value.StepText : throw new InvalidDataException($"{name}: " + string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        }
        static FamilyValue Shown(PartFamilyValue v) => v.Number is not { } number ? v.Text is "true" or "false"
                ? new(v.Name, FamilyValueKind.YesNo, v.Text == "true" ? 1 : 0) : new(v.Name, FamilyValueKind.Text, 0, v.Text ?? "")
            : new(v.Name, v.Type switch { "Length" => FamilyValueKind.Length, "Angle" => FamilyValueKind.Angle, "Int" => FamilyValueKind.Integer, _ => FamilyValueKind.Number }, number);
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
