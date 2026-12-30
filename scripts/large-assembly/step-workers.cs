#:project ../../Aetheris.Kernel.Core/Aetheris.Kernel.Core.csproj
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Core.Step242;

// A shared read-only index for native workers, then the isolated browser-worker
// input path as an independent replay. Compare the entire re-export per solid.
if (args.Length < 1) throw new ArgumentException("step-workers.cs <assembly.step> [degrees...]");
var clock = Stopwatch.StartNew();
var source = File.ReadAllText(args[0]);
if (args.ElementAtOrDefault(1) == "--workspace")
{
    var imported = Step242AssemblyImporter.ImportForWorkspace(source);
    Console.WriteLine($"workspace degree={KernelParallel.MaxDegree} elapsed={clock.ElapsedMilliseconds} success={imported.IsSuccess}");
    if (!imported.IsSuccess)
    {
        foreach (var d in imported.Diagnostics.Take(3)) Console.WriteLine($"{d.Source}: {d.Message}");
        return;
    }
    var graph = imported.Value;
    var summary = System.Text.Json.JsonSerializer.Serialize(new
    {
        graph.Occurrences,
        definitions = graph.Definitions.Select(d => new { d.StableId, d.RigidRootEntityId, d.GeometrySha256,
            faces = d.Geometry?.Topology.Faces.Count(), vertices = d.Geometry?.Topology.Vertices.Count() })
    });
    Console.WriteLine($"definitions={graph.Definitions.Count} occurrences={graph.Occurrences.Count} digest={Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(summary)))}");
    return;
}
var index = Step242AssemblyImporter.OpenInspection(source).Value;
var parts = index.Parts.Where(p => p.Root != null).OrderByDescending(p => p.Faces).ToArray();
// KernelParallel measures its first item serially. Give it a cheap probe.
if (parts.Length > 1) (parts[0], parts[^1]) = (parts[^1], parts[0]);
Console.WriteLine($"index ms={clock.ElapsedMilliseconds} solids={parts.Length} omitted={index.Parts.Count - parts.Length}");
var degrees = args.Length > 1 ? args.Skip(1).Select(int.Parse).ToArray() : [1, 2, 4, 8];
string[]? baseline = null;
foreach (var degree in degrees.Append(0))
{
    var isolated = degree == 0;
    KernelParallel.MaxDegree = isolated ? degrees.Max() : degree;
    clock.Restart();
    var digests = KernelParallel.Map(parts, p =>
    {
        var body = isolated ? index.Packet(p.Id).Materialize() : index.Materialize(p.Id);
        if (!body.IsSuccess) throw new InvalidOperationException(p.Id + " " + string.Join(" ", body.Diagnostics.Select(d => d.Message)));
        var step = Step242Exporter.ExportBody(body.Value);
        if (!step.IsSuccess) throw new InvalidOperationException("Export failed " + p.Id);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(step.Value)));
    });
    baseline ??= digests;
    var mismatches = parts.Where((p,i) => digests[i] != baseline[i]).ToArray();
    Console.WriteLine($"degree={KernelParallel.MaxDegree} isolated={isolated} import+export ms={clock.ElapsedMilliseconds} mismatch={mismatches.Length}");
    if (mismatches.Length > 0) throw new InvalidOperationException(string.Join(", ", mismatches.Select(p => p.Id)));
}
