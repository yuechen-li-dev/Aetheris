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
/// <summary>One independent rolling constraint between two shafts in a moving assembly.</summary>
public sealed record ExchangeGearMesh(string First, string Second, int FirstTeeth, int SecondTeeth, bool Internal);
/// <summary>Signed joint turns per driver turn, and the physical mesh used by shaft-based solvers.</summary>
public sealed record ExchangeRatio(string Driver, int Relative, int Denominator, ExchangeGearMesh Mesh);
/// <summary>Frame in assembly mm, Z along the axis. Probe delta in degrees or mm from the exported pose.</summary>
public sealed record ExchangeJoint(string Name, string Kind, string Parent, string Child, double[] Frame,
    double Delta, Dictionary<string,double[]>? Expected, ExchangeRatio? Ratio = null);
internal sealed record JointEvidence(string Name, string Kind, Dictionary<string,double[]>? Observed);
internal sealed record AssemblyRequest(string Schema, string Provider, string SourceSha256, Component[] Definitions,
    ExchangeJoint[]? Joints = null)
{
    internal const string Protocol = "aetheris.assembly/1";
    internal const string Mechanism = "aetheris.assembly/2";
    internal const string Coupled = "aetheris.assembly/3";
    internal string Output => Provider == "fusion" ? "assembly.f3d" : Definitions[^1].FileName;
    internal static AssemblyRequest Read(string dir)
    {
        var job = JsonSerializer.Deserialize<AssemblyRequest>(File.ReadAllBytes(Path.Combine(dir,"request.json")), ExchangeFiles.Json);
        if (job is not { Schema: Protocol or Mechanism or Coupled, Definitions.Length: >= 2 and <= 256 }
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
        if ((job.Schema != Protocol) != (job.Joints != null) ||
            (job.Schema == Coupled) != (job.Joints?.Any(j => j.Ratio != null) == true))
            throw new InvalidDataException("Assembly protocol mismatch.");
        if (job.Joints is { } joints)
        {
            var children = job.Definitions[^1].Children;
            var tree = joints.Where(j => j.Kind != "Wrist").ToArray();
            var names = children.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            if (names.Count != children.Length || tree.Length == 0 || tree.Length >= names.Count ||
                children.Any(c => job.Definitions[c.Definition].Sha256 == null) ||
                joints.DistinctBy(j => j.Name).Count() != joints.Length || tree.DistinctBy(j => j.Child).Count() != tree.Length)
                throw new InvalidDataException("Expected a tree of uniquely named part joints.");
            var drivers = tree.ToDictionary(j => j.Child);
            var derived = new HashSet<string>();
            foreach (var wrist in joints.Where(j => j.Kind == "Wrist"))
            {
                if (!drivers.TryGetValue(wrist.Parent, out var rod) || rod.Kind != "Revolute" ||
                    !drivers.TryGetValue(rod.Parent, out var crank) || crank.Kind != "Revolute" || crank.Expected == null ||
                    !drivers.TryGetValue(wrist.Child, out var slider) || slider.Kind != "Prismatic" ||
                    !derived.Add(rod.Name) || !derived.Add(slider.Name))
                    throw new InvalidDataException($"Invalid slider-crank closure {wrist.Name}.");
            }
            foreach (var j in joints)
            {
                Transform3D.FromRowMajor(j.Frame);
                if (j.Ratio is { } r && (j.Kind != "Revolute" || r.Denominator <= 0 || r.Relative == 0 ||
                    r.Mesh is not { FirstTeeth: > 0, SecondTeeth: > 0 } mesh ||
                    !drivers.TryGetValue(mesh.Second, out var planet) || planet.Kind != "Revolute" ||
                    !joints.TakeWhile(x => x != j).Any(x => x.Name == r.Driver && x.Kind == "Revolute" && x.Expected != null &&
                        mesh.First == (mesh.Internal ? x.Parent : x.Child) &&
                        (mesh.Internal ? planet.Parent : planet.Child) == j.Child)))
                    throw new InvalidDataException($"Invalid rotational coupling for {j.Name}.");
                var passive = j.Kind is "Fixed" or "Wrist" || derived.Contains(j.Name) || j.Ratio != null;
                if (!names.Contains(j.Parent) || !names.Contains(j.Child) || j.Kind is not ("Fixed" or "Revolute" or "Prismatic" or "Wrist")
                    || passive != (j.Expected == null) || passive != (j.Delta == 0)
                    || j.Expected != null && !names.SetEquals(j.Expected.Keys))
                    throw new InvalidDataException($"Invalid native joint {j.Name}.");
                var seen = new HashSet<string>();
                if (j.Expected is { } expected)
                {
                    foreach (var m in expected.Values) Transform3D.FromRowMajor(m);
                    var before = children.Single(c => c.Name == j.Child).Local;
                    if (before.Zip(expected[j.Child]).All(pair => Math.Abs(pair.First - pair.Second) < 1e-10))
                        throw new InvalidDataException($"Motion probe for {j.Name} did not move its child.");
                }
                for (var node = j.Child; drivers.TryGetValue(node, out var link); node = link.Parent)
                    if (!seen.Add(node)) throw new InvalidDataException($"Joint cycle at {node}.");
            }
        }
        return job;
    }
}
internal sealed record ObservedComponent(string Name, string? NativeSha256, Measurement? Measured, Usage[] Children);
internal sealed record AssemblyReceipt(string Schema, string RequestSha256, string Version, string NativeSha256,
    ObservedComponent[] Definitions, JointEvidence[]? Joints = null);
public sealed record AssemblyDelivery(string Provider, string HostVersion, NativeDelivery Native, int PartDefinitions,
    int AssemblyDefinitions, int Occurrences, int Solids, double MaxTranslationErrorMm, double MaxRotationElementError,
    string? OcctVersion, string ReportPath, int NativeJoints = 0, int MotionChecks = 0);

public static partial class CadExchange
{
    public static bool IsAssemblyJob(string directory)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory,"request.json")));
        return doc.RootElement.GetProperty("schema").GetString() is AssemblyRequest.Protocol or AssemblyRequest.Mechanism or AssemblyRequest.Coupled;
    }

    public static PreparedJob PrepareAssembly(string directory, ExchangeHost host, string assemblyStep, ExchangeJoint[]? joints = null)
    {
        if (host == ExchangeHost.Revit) throw new ArgumentException("Revit receives families of single parts, not assemblies.", nameof(host));
        var read = Step242AssemblyImporter.Import(assemblyStep);
        if (!read.IsSuccess) throw new InvalidDataException(string.Join(" | ", read.Diagnostics.Select(d => d.Message)));
        var tree = read.Value;
        if (tree.Provenance != "SourceAssembly" || tree.Occurrences.Count is < 1 or > 4096)
            throw new InvalidDataException("Supply a structured assembly with 1 to 4096 occurrences.");
        var parts = tree.Definitions.ToDictionary(d => d.StableId);
        var children = tree.Occurrences.ToLookup(o => o.ParentStableId);
        bool coupled = joints?.Any(j => j.Ratio != null) == true;
        var ids = new Dictionary<string,int>();
        var defs = new List<Component>();
        var profile = ExchangeProfile.All.Single(p => p.Host == host);
        var job = Create(directory, profile);
        var source = Path.Combine(job.Directory, "assembly.step");
        File.WriteAllText(source, assemblyStep);
        Add(tree.RootDefinitionStableId, null, 0);
        Write(job.RequestPath, new AssemblyRequest(coupled ? AssemblyRequest.Coupled :
            joints == null ? AssemblyRequest.Protocol : AssemblyRequest.Mechanism,
            profile.Id, ExchangeFiles.Digest(source), defs.ToArray(), joints));
        return job with { NativeAssembly = AssemblyRequest.Read(job.Directory).Output };

        // Rigid product groups may contain independently rotating parts. Expose the
        // leaves to the native solver while retaining shared geometry and source paths.
        IEnumerable<Usage> Leaves(string? parent, string prefix, Transform3D frame, int depth)
        {
            if (depth > 64) throw new InvalidDataException("Assembly exceeds 64 nested levels.");
            foreach (var item in children[parent])
            {
                var pose = Transform3D.FromRowMajor(item.LocalTransform) * frame;
                var path = prefix + item.Name;
                if (parts[item.DefinitionStableId].Geometry != null)
                    yield return new(path, Add(item.DefinitionStableId, item.StableId, depth + 1), pose.ToRowMajor());
                else
                    foreach (var leaf in Leaves(item.StableId, path + ".", pose, depth + 1)) yield return leaf;
            }
        }

        int Add(string key, string? occurrence, int depth)
        {
            if (depth > 64) throw new InvalidDataException("Assembly exceeds 64 nested levels.");
            var def = parts[key];
            var usages = coupled && depth == 0 ? Leaves(null, "", Transform3D.Identity, 0).ToArray() : children[occurrence].Select(o =>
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
