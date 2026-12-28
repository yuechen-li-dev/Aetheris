using System.Text.Json;
using Aetheris.FreeCad;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Brep.Verification;

namespace Aetheris.Interop;

// Children are local usages, once per definition. Definitions are ordered children first.
internal sealed record Usage(string Name, int Definition, double[] Local);
internal sealed record Component(string Name, string? Sha256, Usage[] Children)
{
    internal string FileName => Name + (Sha256 == null ? ".SLDASM" : ".SLDPRT");
}
internal sealed record AssemblyRequest(string Schema, string Provider, string SourceSha256, Component[] Definitions)
{
    internal const string Protocol = "aetheris.assembly/1";
    internal string Output => Provider == "fusion" ? "assembly.f3d" : Definitions[^1].FileName;
    internal static AssemblyRequest Read(string dir)
    {
        var job = JsonSerializer.Deserialize<AssemblyRequest>(File.ReadAllBytes(Path.Combine(dir,"request.json")), ExchangeFiles.Json);
        if (job is not { Schema: Protocol, Definitions.Length: >= 2 and <= 256 }
            || !ExchangeProfile.All.Any(p => p.Id == job.Provider) || job.Definitions[^1].Sha256 != null
            || job.SourceSha256 != ExchangeFiles.Digest(Path.Combine(dir,"assembly.step")))
            throw new InvalidDataException("Invalid assembly request or changed STEP. Stage the assembly again.");
        var counts = new int[job.Definitions.Length];
        for (int i = 0; i < job.Definitions.Length; ++i)
        {
            var d = job.Definitions[i];
            if (!d.Name.StartsWith($"D{i:D3}_", StringComparison.Ordinal) || d.Name.Length > 72
                || d.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')
                || (d.Sha256 == null) != (d.Children.Length > 0)
                || d.Sha256 != null && d.Sha256 != ExchangeFiles.Digest(Path.Combine(dir, d.Name + ".step")))
                throw new InvalidDataException($"Invalid or changed assembly component {i}.");
            counts[i] = 1;
            foreach (var child in d.Children)
            {
                if (child.Definition < 0 || child.Definition >= i || (counts[i] += counts[child.Definition]) > 4097)
                    throw new InvalidDataException("Expected an acyclic assembly with at most 4096 occurrences.");
                Transform3D.FromRowMajor(child.Local);
            }
        }
        return job;
    }
}
internal sealed record ObservedComponent(string Name, string? NativeSha256, Measurement? Measured, Usage[] Children);
internal sealed record AssemblyReceipt(string Schema, string RequestSha256, string Version, string NativeSha256, ObservedComponent[] Definitions);
public sealed record AssemblyDelivery(string Provider, string HostVersion, NativeDelivery Native, int PartDefinitions,
    int AssemblyDefinitions, int Occurrences, int Solids, double MaxTranslationErrorMm, double MaxRotationElementError,
    string? OcctVersion, string ReportPath);

public static partial class CadExchange
{
    public static bool IsAssemblyJob(string directory)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory,"request.json")));
        return doc.RootElement.GetProperty("schema").GetString() == AssemblyRequest.Protocol;
    }

    public static PreparedJob PrepareAssembly(string directory, ExchangeHost host, string assemblyStep)
    {
        if (host == ExchangeHost.Revit) throw new ArgumentException("Revit receives families of single parts, not assemblies.", nameof(host));
        var read = Step242AssemblyImporter.Import(assemblyStep);
        if (!read.IsSuccess) throw new InvalidDataException(string.Join(" | ", read.Diagnostics.Select(d => d.Message)));
        var tree = read.Value;
        if (tree.Provenance != "SourceAssembly" || tree.Occurrences.Count is < 1 or > 4096)
            throw new InvalidDataException("Supply a structured assembly with 1 to 4096 occurrences.");
        var parts = tree.Definitions.ToDictionary(d => d.StableId);
        var children = tree.Occurrences.ToLookup(o => o.ParentStableId);
        var ids = new Dictionary<string,int>();
        var defs = new List<Component>();
        var profile = ExchangeProfile.All.Single(p => p.Host == host);
        var job = Create(directory, profile);
        var source = Path.Combine(job.Directory, "assembly.step");
        File.WriteAllText(source, assemblyStep);
        Add(tree.RootDefinitionStableId, null, 0);
        Write(job.RequestPath, new AssemblyRequest(AssemblyRequest.Protocol, profile.Id, ExchangeFiles.Digest(source), defs.ToArray()));
        return job with { NativeAssembly = AssemblyRequest.Read(job.Directory).Output };

        int Add(string key, string? occurrence, int depth)
        {
            if (depth > 64) throw new InvalidDataException("Assembly exceeds 64 nested levels.");
            var def = parts[key];
            var usages = children[occurrence].Select(o =>
                new Usage(o.Name, Add(o.DefinitionStableId, o.StableId, depth + 1), o.LocalTransform.ToArray())).ToArray();
            if (ids.TryGetValue(key, out var old))
            {
                if (JsonSerializer.Serialize(usages) != JsonSerializer.Serialize(defs[old].Children))
                    throw new InvalidDataException($"Inconsistent shared placements for {def.Name}.");
                return old;
            }
            var id = defs.Count;
            var label = new string(def.Name.Take(60).Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());
            var name = $"D{id:D3}_{label}";
            string? sha = null;
            if (def.Geometry is { } body)
            {
                var export = Step242Exporter.ExportBody(body, new Step242ExportOptions { BrepExportPreflightMode = BrepExportPreflightMode.Enforce });
                if (!export.IsSuccess) throw new InvalidDataException(name + ": " + string.Join(" | ", export.Diagnostics.Select(d => d.Message)));
                var path = Path.Combine(job.Directory, name + ".step");
                File.WriteAllText(path, export.Value);
                sha = ExchangeFiles.Digest(path);
            }
            defs.Add(new(name, sha, usages));
            ids.Add(key, id);
            return id;
        }
    }
}
